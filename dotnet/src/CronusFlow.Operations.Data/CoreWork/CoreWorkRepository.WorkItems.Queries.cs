using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace CronusFlow.Operations.Data;

internal sealed partial class CoreWorkRepository
{
    public IReadOnlyList<WorkItemRecord> ListWorkItems(string organizationId, WorkItemFilter? filter = null)
    {
        RequireOrganization(organizationId);
        filter ??= new WorkItemFilter();
        RequirePage(filter.Limit, filter.Offset);
        var status = NormalizeOptionalWorkItemStatus(filter.Status);
        var assigneeType = string.IsNullOrWhiteSpace(filter.AssigneeType)
            ? null
            : filter.AssigneeType.Trim().ToLowerInvariant();
        if (assigneeType is not null && !WorkItemAssigneeTypes.IsValid(assigneeType))
        {
            throw new OperationsValidationException("assigneeType must be person, team or queue.");
        }

        var queueId = OptionalIdentifier(filter.QueueId, "queueId");
        var operationId = OptionalIdentifier(filter.OperationId, "operationId");
        var assigneeId = OptionalIdentifier(filter.AssigneeId, "assigneeId");
        if (assigneeId is not null && assigneeType is null)
        {
            throw new OperationsValidationException("assigneeType is required when assigneeId is supplied.");
        }

        lock (_gate)
        {
            using var context = Open(organizationId);
            IQueryable<WorkItemEntity> query = context.WorkItems.AsNoTracking()
                .Where(item => item.OrganizationId == organizationId);
            if (queueId is not null)
            {
                query = query.Where(item => item.QueueId == queueId);
            }

            if (operationId is not null)
            {
                query = query.Where(item => item.OperationId == operationId);
            }

            if (status is not null)
            {
                query = query.Where(item => item.Status == status);
            }

            if (assigneeType is not null)
            {
                query = query.Where(item => item.AssigneeType == assigneeType);
            }

            if (assigneeId is not null)
            {
                query = query.Where(item => item.AssigneeId == assigneeId);
            }

            if (filter.DueBefore is not null)
            {
                var dueBefore = Timestamp(filter.DueBefore.Value);
                query = query.Where(item => item.DueAt != null && string.Compare(item.DueAt, dueBefore) < 0);
            }

            if (filter.DueAfter is not null)
            {
                var dueAfter = Timestamp(filter.DueAfter.Value);
                query = query.Where(item => item.DueAt != null && string.Compare(item.DueAt, dueAfter) >= 0);
            }

            return query
                .OrderByDescending(item => item.UpdatedAt)
                .ThenBy(item => item.WorkItemId)
                .Skip(filter.Offset)
                .Take(filter.Limit)
                .ToList()
                .Select(ReadWorkItem)
                .ToArray();
        }
    }

    public WorkItemRecord? GetWorkItem(string organizationId, string workItemId)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(workItemId, "workItemId");
        lock (_gate)
        {
            using var context = Open(organizationId);
            return ReadWorkItemRow(context, organizationId, workItemId);
        }
    }

    public IReadOnlyList<WorkItemDependencyRecord> ListWorkItemDependencies(
        string organizationId,
        string workItemId)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(workItemId, "workItemId");
        lock (_gate)
        {
            using var context = Open(organizationId);
            return context.WorkItemDependencies.AsNoTracking()
                .Where(item => item.OrganizationId == organizationId && item.WorkItemId == workItemId)
                .OrderBy(item => item.DependsOnWorkItemId)
                .ToList()
                .Select(item => new WorkItemDependencyRecord(
                    item.OrganizationId,
                    item.WorkItemId,
                    item.DependsOnWorkItemId,
                    item.CreatedByUserId,
                    ParseTimestamp(item.CreatedAt)))
                .ToArray();
        }
    }

    public IReadOnlyList<WorkItemEventRecord> ListWorkItemEvents(
        string organizationId,
        string workItemId)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(workItemId, "workItemId");
        lock (_gate)
        {
            using var context = Open(organizationId);
            return context.WorkItemEvents.AsNoTracking()
                .Where(item => item.OrganizationId == organizationId && item.WorkItemId == workItemId)
                .OrderBy(item => item.Sequence)
                .ToList()
                .Select(item => new WorkItemEventRecord(
                    item.Sequence ?? 0,
                    item.EventId,
                    item.OrganizationId,
                    item.WorkItemId,
                    item.OperationId,
                    item.EventType,
                    item.ActorType,
                    item.ActorId,
                    item.SummaryCode,
                    item.MetadataJson,
                    ParseTimestamp(item.OccurredAt)))
                .ToArray();
        }
    }

    public WorkItemChangeResult CreateWorkItem(
        string organizationId,
        WorkItemCreateInput input,
        OperationsActor actor,
        DateTimeOffset now,
        bool writeBusinessEvent = true)
    {
        ArgumentNullException.ThrowIfNull(input);
        RequireOrganization(organizationId);
        var kind = NormalizeKind(input.Kind);
        var title = RequireWorkItemTitle(input.Title);
        var description = OptionalText(input.Description, 4000, "description");
        var priority = NormalizeWorkItemPriority(input.Priority);
        var operationId = OptionalIdentifier(input.OperationId, "operationId");
        var queueId = OptionalIdentifier(input.QueueId, "queueId");
        var criteria = NormalizeCompletionCriteria(input.CompletionCriteria);
        var dependencyIds = NormalizeDependencyIds(input.DependsOnWorkItemIds);
        var workItemId = OperationsIds.NewWorkItem();
        lock (_gate)
        {
            using var context = Open(organizationId);
            using var transaction = context.Database.BeginTransaction();
            if (operationId is not null
                && !context.Operations.Any(item => item.OrganizationId == organizationId && item.OperationId == operationId))
            {
                throw new OperationsValidationException("operationId was not found in the organization.");
            }

            if (queueId is not null)
            {
                EnsureQueueAvailable(context, organizationId, queueId);
            }

            EnsureDependenciesExist(context, organizationId, dependencyIds, workItemId);
            var criteriaJson = JsonSerializer.Serialize(criteria, OperationsJson.Options);
            var entity = new WorkItemEntity
            {
                WorkItemId = workItemId,
                OrganizationId = organizationId,
                OperationId = operationId,
                QueueId = queueId,
                Kind = kind,
                Title = title,
                Description = description,
                Status = WorkItemStates.Open,
                Priority = priority,
                DueAt = input.DueAt is null ? null : Timestamp(input.DueAt.Value),
                CompletionCriteriaJson = criteriaJson,
                Version = 1,
                CreatedAt = Timestamp(now),
                UpdatedAt = Timestamp(now),
            };
            context.WorkItems.Add(entity);
            foreach (var dependencyId in dependencyIds)
            {
                InsertDependencyRow(context, organizationId, workItemId, dependencyId, actor.Id, now);
            }

            var current = ReadWorkItemFromEntity(entity);
            var metadata = new Dictionary<string, object?>
            {
                ["workItemId"] = workItemId,
                ["kind"] = kind,
                ["state"] = current.Status,
            };
            if (operationId is not null)
            {
                metadata["operationId"] = operationId;
            }

            if (queueId is not null)
            {
                metadata["queueId"] = queueId;
            }

            var eventId = InsertWorkItemEvent(
                context, organizationId, workItemId, operationId, "work_item.created", actor, "work_item.created", metadata, now);
            var timelineId = InsertWorkItemTimeline(
                context, organizationId, workItemId, operationId, "work_item.created", actor, metadata, now, null, writeBusinessEvent);
            SaveChanges(context);
            transaction.Commit();
            return new WorkItemChangeResult(current, current, [], null, current.Status, timelineId, eventId, true);
        }
    }

    public WorkItemChangeResult? UpdateWorkItem(
        string organizationId,
        string workItemId,
        WorkItemUpdateInput input,
        DateTimeOffset? expectedUpdatedAt,
        int? expectedVersion,
        OperationsActor actor,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(input);
        RequireOrganization(organizationId);
        RequireIdentifier(workItemId, "workItemId");
        lock (_gate)
        {
            using var context = Open(organizationId);
            using var transaction = context.Database.BeginTransaction();
            var entity = context.WorkItems.SingleOrDefault(
                item => item.OrganizationId == organizationId && item.WorkItemId == workItemId);
            if (entity is null)
            {
                return null;
            }

            var current = ReadWorkItem(entity);
            EnsureExpectedWorkItem(current, expectedUpdatedAt, expectedVersion);
            EnsureWorkItemMutable(current);
            var changedFields = new List<string>();
            var kind = current.Kind;
            if (input.Kind is not null)
            {
                var value = NormalizeKind(input.Kind);
                if (!string.Equals(value, kind, StringComparison.Ordinal))
                {
                    kind = value;
                    changedFields.Add("kind");
                }
            }

            var title = current.Title;
            if (input.Title is not null)
            {
                var value = RequireWorkItemTitle(input.Title);
                if (!string.Equals(value, title, StringComparison.Ordinal))
                {
                    title = value;
                    changedFields.Add("title");
                }
            }

            var description = current.Description;
            if (input.Description is not null)
            {
                var value = OptionalText(input.Description, 4000, "description");
                if (!string.Equals(value, description, StringComparison.Ordinal))
                {
                    description = value;
                    changedFields.Add("description");
                }
            }

            var priority = current.Priority;
            if (input.Priority is not null)
            {
                var value = NormalizeWorkItemPriority(input.Priority);
                if (!string.Equals(value, priority, StringComparison.Ordinal))
                {
                    priority = value;
                    changedFields.Add("priority");
                }
            }

            var queueId = current.QueueId;
            if (input.QueueSpecified)
            {
                var value = OptionalIdentifier(input.QueueId, "queueId");
                if (value is not null)
                {
                    EnsureQueueAvailable(context, organizationId, value);
                }

                if (!string.Equals(value, queueId, StringComparison.Ordinal))
                {
                    queueId = value;
                    changedFields.Add("queueId");
                }
            }

            var dueAt = current.DueAt;
            if (input.DueAtSpecified && input.DueAt != dueAt)
            {
                dueAt = input.DueAt;
                changedFields.Add("dueAt");
            }

            var criteria = current.CompletionCriteria;
            if (input.CompletionCriteria is not null)
            {
                var value = NormalizeCompletionCriteria(input.CompletionCriteria);
                if (!value.SequenceEqual(criteria, StringComparer.Ordinal))
                {
                    criteria = value;
                    changedFields.Add("completionCriteria");
                }
            }

            var dependencyIds = currentDependencies(context, organizationId, workItemId).ToList();
            var dependencyChanged = false;
            if (input.DependenciesSpecified)
            {
                var requested = NormalizeDependencyIds(input.DependsOnWorkItemIds);
                ValidateDependencySet(context, organizationId, workItemId, requested);
                if (!requested.SequenceEqual(dependencyIds, StringComparer.Ordinal))
                {
                    dependencyIds = requested.ToList();
                    dependencyChanged = true;
                    changedFields.Add("dependsOnWorkItemIds");
                }
            }

            if (changedFields.Count == 0)
            {
                transaction.Commit();
                return new WorkItemChangeResult(
                    current, current, [], current.Status, current.Status, null, null, false);
            }

            entity.Kind = kind;
            entity.Title = title;
            entity.Description = description;
            entity.Priority = priority;
            entity.QueueId = queueId;
            entity.DueAt = Timestamp(dueAt);
            entity.CompletionCriteriaJson = JsonSerializer.Serialize(criteria, OperationsJson.Options);
            entity.Version = current.Version + 1;
            entity.UpdatedAt = Timestamp(now);
            if (dependencyChanged)
            {
                ReplaceDependencies(context, organizationId, workItemId, dependencyIds, actor.Id, now);
            }

            var updated = ReadWorkItemFromEntity(entity);
            var metadata = new Dictionary<string, object?> { ["changedFields"] = changedFields };
            var eventId = InsertWorkItemEvent(
                context, organizationId, workItemId, current.OperationId, "work_item.updated", actor, "work_item.updated", metadata, now);
            var timelineId = InsertWorkItemTimeline(
                context, organizationId, workItemId, current.OperationId, "work_item.updated", actor, metadata, now);
            SaveChanges(context);
            transaction.Commit();
            return new WorkItemChangeResult(
                current, updated, changedFields, current.Status, updated.Status, timelineId, eventId, true);
        }
    }

    public void RestoreWorkItem(WorkItemRecord previous, string? timelineId, string? eventId)
    {
        ArgumentNullException.ThrowIfNull(previous);
        lock (_gate)
        {
            using var context = Open(previous.OrganizationId);
            var entity = context.WorkItems.SingleOrDefault(
                item => item.OrganizationId == previous.OrganizationId && item.WorkItemId == previous.WorkItemId);
            if (entity is not null)
            {
                ApplyWorkItem(entity, previous);
            }

            if (eventId is not null)
            {
                DeleteWorkItemEvent(context, previous.OrganizationId, eventId);
            }

            if (timelineId is not null)
            {
                DeleteTimeline(context, previous.OrganizationId, timelineId);
            }

            SaveChanges(context);
        }
    }

    public void DeleteWorkItemForRollback(string organizationId, string workItemId)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(workItemId, "workItemId");
        lock (_gate)
        {
            using var context = Open(organizationId);
            context.WorkItemDependencies.RemoveRange(context.WorkItemDependencies.Where(
                item => item.OrganizationId == organizationId
                    && (item.WorkItemId == workItemId || item.DependsOnWorkItemId == workItemId)));
            context.WorkItemEvents.RemoveRange(context.WorkItemEvents.Where(
                item => item.OrganizationId == organizationId && item.WorkItemId == workItemId));
            context.WorkItemDecisions.RemoveRange(context.WorkItemDecisions.Where(
                item => item.OrganizationId == organizationId && item.WorkItemId == workItemId));
            context.OperationTimelines.RemoveRange(context.OperationTimelines.Where(
                item => item.OrganizationId == organizationId
                    && item.EntityId == workItemId
                    && item.EntityType == "work_item"));
            var workItem = context.WorkItems.SingleOrDefault(
                item => item.OrganizationId == organizationId && item.WorkItemId == workItemId);
            if (workItem is not null)
            {
                context.WorkItems.Remove(workItem);
            }

            SaveChanges(context);
        }
    }

}
