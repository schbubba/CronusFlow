using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace StoryForge.Operations.Data;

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

    public WorkItemChangeResult? TransitionWorkItem(
        string organizationId,
        string workItemId,
        string? targetStatus,
        string? blockedReasonCode,
        DateTimeOffset? expectedUpdatedAt,
        int? expectedVersion,
        OperationsActor actor,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(workItemId, "workItemId");
        var target = NormalizeRequiredWorkItemStatus(targetStatus, "status");
        if (target is WorkItemStates.Done or WorkItemStates.Cancelled)
        {
            throw new OperationsValidationException("Use complete or cancel to end a work item.");
        }

        var reasonCode = OptionalIdentifier(blockedReasonCode, "blockedReasonCode");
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
            if (WorkItemStates.IsTerminal(current.Status))
            {
                throw new OperationsConflictException("A terminal work item cannot transition.");
            }

            if (!WorkItemStates.CanTransition(current.Status, target))
            {
                throw new OperationsConflictException(
                    $"Work item status '{current.Status}' cannot transition to '{target}'.");
            }

            if (target == WorkItemStates.Blocked
                && reasonCode is null
                && currentDependencies(context, organizationId, workItemId).Count == 0)
            {
                throw new OperationsValidationException(
                    "blockedReasonCode or a dependency is required to block a work item.");
            }

            if (current.Status == WorkItemStates.Blocked || target == WorkItemStates.Done)
            {
                EnsureDependenciesSatisfied(context, organizationId, workItemId, "Work item dependencies are not complete.");
            }

            if (target == WorkItemStates.Assigned && current.AssigneeType is null)
            {
                throw new OperationsValidationException(
                    "Assign an assignee before moving a work item to assigned.");
            }

            var updated = UpdateWorkItemState(
                context,
                entity,
                current,
                target,
                target == WorkItemStates.Blocked ? reasonCode : null,
                null,
                actor,
                "work_item.status_changed",
                new Dictionary<string, object?>
                {
                    ["priorStatus"] = current.Status,
                    ["status"] = target,
                },
                now);
            SaveChanges(context);
            transaction.Commit();
            return new WorkItemChangeResult(
                current, updated.Record, ["status"], current.Status, target, updated.TimelineId, updated.EventId, true);
        }
    }

    public WorkItemAssignmentResult? AssignWorkItem(
        string organizationId,
        string workItemId,
        string? assigneeType,
        string? assigneeId,
        DateTimeOffset? expectedUpdatedAt,
        int? expectedVersion,
        OperationsActor actor,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(workItemId, "workItemId");
        var type = NormalizeAssigneeType(assigneeType);
        var id = RequireAssigneeId(assigneeId);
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
            if (WorkItemStates.IsTerminal(current.Status))
            {
                throw new OperationsConflictException("A terminal work item cannot be assigned.");
            }

            if (current.AssigneeType is not null)
            {
                throw new OperationsConflictException("The work item is already assigned. Use reassign.");
            }

            if (current.Status is not (WorkItemStates.Open or WorkItemStates.Assigned))
            {
                throw new OperationsConflictException($"Work item status '{current.Status}' cannot be assigned.");
            }

            EnsureAssigneeTarget(context, organizationId, type, id);
            var updated = UpdateWorkItemAssignment(
                context,
                entity,
                current,
                type,
                id,
                WorkItemStates.Assigned,
                actor,
                "work_item.assigned",
                AssignAuditMetadata(current, type, id, current.Status, WorkItemStates.Assigned),
                now);
            SaveChanges(context);
            transaction.Commit();
            return new WorkItemAssignmentResult(
                current, updated.Current, updated.TimelineId, updated.EventId, true);
        }
    }

    public WorkItemAssignmentResult? ReassignWorkItem(
        string organizationId,
        string workItemId,
        string? assigneeType,
        string? assigneeId,
        DateTimeOffset? expectedUpdatedAt,
        int? expectedVersion,
        OperationsActor actor,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(workItemId, "workItemId");
        var type = NormalizeAssigneeType(assigneeType);
        var id = RequireAssigneeId(assigneeId);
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
            if (WorkItemStates.IsTerminal(current.Status))
            {
                throw new OperationsConflictException("A terminal work item cannot be reassigned.");
            }

            if (current.AssigneeType is null && current.Status == WorkItemStates.Open)
            {
                throw new OperationsValidationException("The work item is not assigned. Use assign.");
            }

            EnsureAssigneeTarget(context, organizationId, type, id);
            var metadata = new Dictionary<string, object?>
            {
                ["workItemId"] = workItemId,
                ["assigneeType"] = type,
                ["assigneeId"] = id,
                ["state"] = current.Status,
            };
            if (current.OperationId is not null)
            {
                metadata["operationId"] = current.OperationId;
            }

            if (current.AssigneeType is not null)
            {
                metadata["priorAssigneeType"] = current.AssigneeType;
            }

            if (current.AssigneeId is not null)
            {
                metadata["priorAssigneeId"] = current.AssigneeId;
            }

            var updated = UpdateWorkItemAssignment(
                context,
                entity,
                current,
                type,
                id,
                current.Status,
                actor,
                "work_item.reassigned",
                metadata,
                now);
            SaveChanges(context);
            transaction.Commit();
            return new WorkItemAssignmentResult(
                current, updated.Current, updated.TimelineId, updated.EventId, false);
        }
    }

    public WorkItemChangeResult? CompleteWorkItem(
        string organizationId,
        string workItemId,
        DateTimeOffset? expectedUpdatedAt,
        int? expectedVersion,
        OperationsActor actor,
        DateTimeOffset now)
    {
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
            if (WorkItemStates.IsTerminal(current.Status))
            {
                throw new OperationsConflictException("A terminal work item cannot be completed.");
            }

            if (current.Status != WorkItemStates.InProgress)
            {
                throw new OperationsConflictException("Only an in-progress work item can be completed.");
            }

            EnsureDependenciesSatisfied(context, organizationId, workItemId, "Work item dependencies are not complete.");
            EnsureCompletionCriteriaSatisfied(context, organizationId, current);
            var metadata = CompleteTimelineMetadata(context, organizationId, current);
            var updated = UpdateWorkItemState(
                context,
                entity,
                current,
                WorkItemStates.Done,
                null,
                null,
                actor,
                "work_item.completed",
                metadata,
                now,
                BuildCompletionEventPayload(metadata));
            SaveChanges(context);
            transaction.Commit();
            return new WorkItemChangeResult(
                current, updated.Record, ["status"], current.Status, WorkItemStates.Done, updated.TimelineId, updated.EventId, true);
        }
    }

    public WorkItemChangeResult? CancelWorkItem(
        string organizationId,
        string workItemId,
        string? reasonCode,
        DateTimeOffset? expectedUpdatedAt,
        int? expectedVersion,
        OperationsActor actor,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(workItemId, "workItemId");
        var cleanReason = RequireSafeToken(reasonCode, "reasonCode", 64);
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
            if (WorkItemStates.IsTerminal(current.Status))
            {
                throw new OperationsConflictException("A terminal work item cannot be cancelled.");
            }

            var metadata = new Dictionary<string, object?>
            {
                ["workItemId"] = workItemId,
                ["priorState"] = current.Status,
                ["state"] = WorkItemStates.Cancelled,
                ["reasonCode"] = cleanReason,
            };
            if (current.OperationId is not null)
            {
                metadata["operationId"] = current.OperationId;
            }

            var updated = UpdateWorkItemState(
                context,
                entity,
                current,
                WorkItemStates.Cancelled,
                null,
                cleanReason,
                actor,
                "work_item.cancelled",
                metadata,
                now);
            SaveChanges(context);
            transaction.Commit();
            return new WorkItemChangeResult(
                current, updated.Record, ["status"], current.Status, WorkItemStates.Cancelled, updated.TimelineId, updated.EventId, true);
        }
    }

    public WorkItemChangeResult? AddWorkItemDependency(
        string organizationId,
        string workItemId,
        string? dependsOnWorkItemId,
        DateTimeOffset? expectedUpdatedAt,
        int? expectedVersion,
        OperationsActor actor,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(workItemId, "workItemId");
        var dependencyId = RequireSafeToken(dependsOnWorkItemId, "dependsOnWorkItemId", 200);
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
            if (WorkItemStates.IsTerminal(current.Status))
            {
                throw new OperationsConflictException("A terminal work item cannot change dependencies.");
            }

            if (string.Equals(workItemId, dependencyId, StringComparison.Ordinal))
            {
                throw new OperationsValidationException("A work item cannot depend on itself.");
            }

            if (!context.WorkItems.Any(item => item.OrganizationId == organizationId && item.WorkItemId == dependencyId))
            {
                throw new OperationsValidationException("dependsOnWorkItemId was not found in the organization.");
            }

            EnsureNoDependencyCycle(context, organizationId, workItemId, dependencyId);
            var existing = currentDependencies(context, organizationId, workItemId);
            if (existing.Contains(dependencyId, StringComparer.Ordinal))
            {
                transaction.Commit();
                return new WorkItemChangeResult(current, current, [], current.Status, current.Status, null, null, false);
            }

            InsertDependencyRow(context, organizationId, workItemId, dependencyId, actor.Id, now);
            var updated = BumpWorkItemForDependencyChange(
                context,
                entity,
                current,
                actor,
                now,
                "work_item.dependency_added",
                new Dictionary<string, object?> { ["dependsOnWorkItemId"] = dependencyId });
            SaveChanges(context);
            transaction.Commit();
            return new WorkItemChangeResult(
                current, updated.Record, ["dependsOnWorkItemIds"], current.Status, current.Status, updated.TimelineId, updated.EventId, true);
        }
    }

    public WorkItemChangeResult? RemoveWorkItemDependency(
        string organizationId,
        string workItemId,
        string dependsOnWorkItemId,
        DateTimeOffset? expectedUpdatedAt,
        int? expectedVersion,
        OperationsActor actor,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(workItemId, "workItemId");
        RequireIdentifier(dependsOnWorkItemId, "dependsOnWorkItemId");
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
            var existing = currentDependencies(context, organizationId, workItemId);
            if (!existing.Contains(dependsOnWorkItemId, StringComparer.Ordinal))
            {
                transaction.Commit();
                return new WorkItemChangeResult(current, current, [], current.Status, current.Status, null, null, false);
            }

            var dependency = context.WorkItemDependencies.SingleOrDefault(
                item => item.OrganizationId == organizationId
                    && item.WorkItemId == workItemId
                    && item.DependsOnWorkItemId == dependsOnWorkItemId);
            if (dependency is not null)
            {
                context.WorkItemDependencies.Remove(dependency);
            }

            var updated = BumpWorkItemForDependencyChange(
                context,
                entity,
                current,
                actor,
                now,
                "work_item.dependency_removed",
                new Dictionary<string, object?> { ["dependsOnWorkItemId"] = dependsOnWorkItemId });
            SaveChanges(context);
            transaction.Commit();
            return new WorkItemChangeResult(
                current, updated.Record, ["dependsOnWorkItemIds"], current.Status, current.Status, updated.TimelineId, updated.EventId, true);
        }
    }

    public WorkItemCompletionReadinessRecord? GetWorkItemCompletionReadiness(string organizationId, string workItemId)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(workItemId, "workItemId");
        lock (_gate)
        {
            using var context = Open(organizationId);
            var current = ReadWorkItemRow(context, organizationId, workItemId);
            if (current is null)
            {
                return null;
            }

            var blockers = new List<string>();
            if (WorkItemStates.IsTerminal(current.Status))
            {
                if (!string.Equals(current.Status, WorkItemStates.Done, StringComparison.Ordinal))
                {
                    blockers.Add("A cancelled work item cannot be completed.");
                }
            }
            else
            {
                if (HasIncompleteDependencies(context, organizationId, workItemId))
                {
                    blockers.Add("Work item dependencies are not complete.");
                }

                blockers.AddRange(CriteriaBlockers(context, organizationId, workItemId, current.OperationId, current.CompletionCriteria));
            }

            return new WorkItemCompletionReadinessRecord(blockers.Count == 0, blockers);
        }
    }

    private static WorkItemRecord ReadWorkItem(WorkItemEntity row) =>
        ReadWorkItemFromEntity(row);

    private static WorkItemRecord ReadWorkItemFromEntity(WorkItemEntity row) =>
        new(
            row.WorkItemId!,
            row.OrganizationId,
            row.OperationId,
            row.QueueId,
            row.Kind,
            row.Title,
            row.Description,
            row.Status,
            row.Priority,
            row.AssigneeType,
            row.AssigneeId,
            ParseNullableTimestamp(row.DueAt),
            ReadCriteria(row.CompletionCriteriaJson),
            row.BlockedReasonCode,
            row.CancellationReasonCode,
            row.Version,
            ParseTimestamp(row.CreatedAt),
            ParseTimestamp(row.UpdatedAt),
            ParseNullableTimestamp(row.CompletedAt),
            ParseNullableTimestamp(row.CancelledAt));

    private static IReadOnlyList<string> ReadCriteria(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<string[]>(json, OperationsJson.Options) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static WorkItemRecord? ReadWorkItemRow(OperationsDbContext context, string organizationId, string workItemId)
    {
        var row = context.WorkItems.AsNoTracking()
            .SingleOrDefault(item => item.OrganizationId == organizationId && item.WorkItemId == workItemId);
        return row is null ? null : ReadWorkItem(row);
    }

    private static void ApplyWorkItem(WorkItemEntity entity, WorkItemRecord record)
    {
        entity.OperationId = record.OperationId;
        entity.QueueId = record.QueueId;
        entity.Kind = record.Kind;
        entity.Title = record.Title;
        entity.Description = record.Description;
        entity.Status = record.Status;
        entity.Priority = record.Priority;
        entity.AssigneeType = record.AssigneeType;
        entity.AssigneeId = record.AssigneeId;
        entity.DueAt = Timestamp(record.DueAt);
        entity.CompletionCriteriaJson = JsonSerializer.Serialize(record.CompletionCriteria, OperationsJson.Options);
        entity.BlockedReasonCode = record.BlockedReasonCode;
        entity.CancellationReasonCode = record.CancellationReasonCode;
        entity.Version = record.Version;
        entity.CreatedAt = Timestamp(record.CreatedAt);
        entity.UpdatedAt = Timestamp(record.UpdatedAt);
        entity.CompletedAt = Timestamp(record.CompletedAt);
        entity.CancelledAt = Timestamp(record.CancelledAt);
    }

    private static (WorkItemRecord Record, string TimelineId, string EventId) UpdateWorkItemState(
        OperationsDbContext context,
        WorkItemEntity entity,
        WorkItemRecord current,
        string targetStatus,
        string? blockedReasonCode,
        string? cancellationReasonCode,
        OperationsActor actor,
        string eventType,
        Dictionary<string, object?> metadata,
        DateTimeOffset now,
        object? businessPayload = null)
    {
        entity.Status = targetStatus;
        if (targetStatus == WorkItemStates.Open)
        {
            entity.AssigneeType = null;
            entity.AssigneeId = null;
        }

        entity.BlockedReasonCode = blockedReasonCode;
        entity.CancellationReasonCode = cancellationReasonCode;
        entity.Version = current.Version + 1;
        entity.UpdatedAt = Timestamp(now);
        if (targetStatus == WorkItemStates.Done)
        {
            entity.CompletedAt = Timestamp(now);
        }

        if (targetStatus == WorkItemStates.Cancelled)
        {
            entity.CancelledAt = Timestamp(now);
        }

        var updated = ReadWorkItemFromEntity(entity);
        var eventId = InsertWorkItemEvent(
            context, current.OrganizationId, current.WorkItemId, current.OperationId, eventType, actor, eventType, metadata, now);
        var timelineId = InsertWorkItemTimeline(
            context,
            current.OrganizationId,
            current.WorkItemId,
            current.OperationId,
            eventType,
            actor,
            metadata,
            now,
            businessPayload);
        return (updated, timelineId, eventId);
    }

    private static WorkItemAssignmentResult UpdateWorkItemAssignment(
        OperationsDbContext context,
        WorkItemEntity entity,
        WorkItemRecord current,
        string assigneeType,
        string assigneeId,
        string targetStatus,
        OperationsActor actor,
        string eventType,
        Dictionary<string, object?> metadata,
        DateTimeOffset now)
    {
        entity.AssigneeType = assigneeType;
        entity.AssigneeId = assigneeId;
        entity.Status = targetStatus;
        entity.Version = current.Version + 1;
        entity.UpdatedAt = Timestamp(now);
        var updated = ReadWorkItemFromEntity(entity);
        var eventId = InsertWorkItemEvent(
            context, current.OrganizationId, current.WorkItemId, current.OperationId, eventType, actor, eventType, metadata, now);
        var timelineMetadata = new Dictionary<string, object?>
        {
            ["assigneeType"] = assigneeType,
            ["assigneeId"] = assigneeId,
            ["status"] = targetStatus,
        };
        if (current.AssigneeType is not null)
        {
            timelineMetadata["priorAssigneeType"] = current.AssigneeType;
            timelineMetadata["priorAssigneeId"] = current.AssigneeId;
        }

        var timelineId = InsertWorkItemTimeline(
            context, current.OrganizationId, current.WorkItemId, current.OperationId, eventType, actor, timelineMetadata, now);
        return new WorkItemAssignmentResult(current, updated, timelineId, eventId, true);
    }

    private static (WorkItemRecord Record, string TimelineId, string EventId) BumpWorkItemForDependencyChange(
        OperationsDbContext context,
        WorkItemEntity entity,
        WorkItemRecord current,
        OperationsActor actor,
        DateTimeOffset now,
        string eventType,
        Dictionary<string, object?> metadata)
    {
        entity.Version = current.Version + 1;
        entity.UpdatedAt = Timestamp(now);
        var updated = ReadWorkItemFromEntity(entity);
        var eventId = InsertWorkItemEvent(
            context, current.OrganizationId, current.WorkItemId, current.OperationId, eventType, actor, eventType, metadata, now);
        var timelineId = InsertWorkItemTimeline(
            context, current.OrganizationId, current.WorkItemId, current.OperationId, eventType, actor, metadata, now);
        return (updated, timelineId, eventId);
    }

    private static string InsertWorkItemEvent(
        OperationsDbContext context,
        string organizationId,
        string workItemId,
        string? operationId,
        string eventType,
        OperationsActor actor,
        string summaryCode,
        object metadata,
        DateTimeOffset now)
    {
        var eventId = OperationsIds.NewWorkItemEvent();
        context.WorkItemEvents.Add(new WorkItemEventEntity
        {
            EventId = eventId,
            OrganizationId = organizationId,
            WorkItemId = workItemId,
            OperationId = operationId,
            EventType = eventType,
            ActorType = actor.Type,
            ActorId = actor.Id,
            SummaryCode = summaryCode,
            MetadataJson = JsonSerializer.Serialize(metadata, OperationsJson.Options),
            OccurredAt = Timestamp(now),
        });
        return eventId;
    }

    private static string InsertWorkItemTimeline(
        OperationsDbContext context,
        string organizationId,
        string workItemId,
        string? operationId,
        string eventType,
        OperationsActor actor,
        object metadata,
        DateTimeOffset now,
        object? businessPayload = null,
        bool writeBusinessEvent = true) =>
        InsertTimeline(
            context,
            organizationId,
            operationId,
            "work_item",
            workItemId,
            eventType,
            actor,
            eventType,
            metadata,
            now,
            businessPayload: businessPayload,
            writeBusinessEvent: writeBusinessEvent);

    private static Dictionary<string, object?> AssignAuditMetadata(
        WorkItemRecord current,
        string assigneeType,
        string assigneeId,
        string priorState,
        string newState)
    {
        var metadata = new Dictionary<string, object?>
        {
            ["workItemId"] = current.WorkItemId,
            ["assigneeType"] = assigneeType,
            ["assigneeId"] = assigneeId,
            ["priorState"] = priorState,
            ["newState"] = newState,
        };
        if (current.OperationId is not null)
        {
            metadata["operationId"] = current.OperationId;
        }

        return metadata;
    }

    private static Dictionary<string, object?> CompleteAuditMetadata(WorkItemRecord current)
    {
        var metadata = new Dictionary<string, object?>
        {
            ["workItemId"] = current.WorkItemId,
            ["criteriaKinds"] = current.CompletionCriteria,
            ["state"] = WorkItemStates.Done,
        };
        if (current.OperationId is not null)
        {
            metadata["operationId"] = current.OperationId;
        }

        return metadata;
    }

    private static void EnsureQueueAvailable(OperationsDbContext context, string organizationId, string queueId)
    {
        var status = context.Queues.AsNoTracking()
            .Where(item => item.OrganizationId == organizationId && item.QueueId == queueId)
            .Select(item => item.Status)
            .SingleOrDefault();
        if (status is null)
        {
            throw new OperationsValidationException("queueId was not found in the organization.");
        }

        if (!string.Equals(status, DirectoryStates.Active, StringComparison.Ordinal))
        {
            throw new OperationsConflictException("The queue is disabled.");
        }
    }

    private static void EnsureAssigneeTarget(
        OperationsDbContext context,
        string organizationId,
        string assigneeType,
        string assigneeId)
    {
        if (assigneeType == WorkItemAssigneeTypes.Person)
        {
            return;
        }

        string? status;
        if (assigneeType == WorkItemAssigneeTypes.Team)
        {
            status = context.Teams.AsNoTracking()
                .Where(item => item.OrganizationId == organizationId && item.TeamId == assigneeId)
                .Select(item => item.Status)
                .SingleOrDefault();
        }
        else
        {
            status = context.Queues.AsNoTracking()
                .Where(item => item.OrganizationId == organizationId && item.QueueId == assigneeId)
                .Select(item => item.Status)
                .SingleOrDefault();
        }

        if (status is null)
        {
            throw new OperationsValidationException(
                $"assigneeId '{assigneeId}' was not found in the organization.");
        }

        if (!string.Equals(status, DirectoryStates.Active, StringComparison.Ordinal))
        {
            throw new OperationsConflictException($"The {assigneeType} assignee is disabled.");
        }
    }

    private static bool WorkItemExists(OperationsDbContext context, string organizationId, string workItemId) =>
        context.WorkItems.Any(item => item.OrganizationId == organizationId && item.WorkItemId == workItemId);

    private static void EnsureDependenciesExist(
        OperationsDbContext context,
        string organizationId,
        IReadOnlyList<string> dependencyIds,
        string workItemId)
    {
        foreach (var dependencyId in dependencyIds)
        {
            if (string.Equals(workItemId, dependencyId, StringComparison.Ordinal))
            {
                throw new OperationsValidationException("A work item cannot depend on itself.");
            }

            if (!WorkItemExists(context, organizationId, dependencyId))
            {
                throw new OperationsValidationException(
                    $"Dependency '{dependencyId}' was not found in the organization.");
            }
        }
    }

    private static void ValidateDependencySet(
        OperationsDbContext context,
        string organizationId,
        string workItemId,
        IReadOnlyList<string> dependencyIds)
    {
        EnsureDependenciesExist(context, organizationId, dependencyIds, workItemId);
        foreach (var dependencyId in dependencyIds)
        {
            EnsureNoDependencyCycle(context, organizationId, workItemId, dependencyId);
        }
    }

    private static void EnsureNoDependencyCycle(
        OperationsDbContext context,
        string organizationId,
        string workItemId,
        string dependencyId)
    {
        var edges = context.WorkItemDependencies.AsNoTracking()
            .Where(item => item.OrganizationId == organizationId)
            .Select(item => new { item.WorkItemId, item.DependsOnWorkItemId })
            .ToList()
            .GroupBy(item => item.WorkItemId, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Select(item => item.DependsOnWorkItemId).ToArray(), StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var stack = new Stack<string>();
        stack.Push(dependencyId);
        while (stack.Count > 0)
        {
            var current = stack.Pop();
            if (!seen.Add(current))
            {
                continue;
            }

            if (string.Equals(current, workItemId, StringComparison.Ordinal))
            {
                throw new OperationsConflictException(
                    "The dependency would create a cycle between work items.");
            }

            if (edges.TryGetValue(current, out var next))
            {
                foreach (var item in next)
                {
                    stack.Push(item);
                }
            }
        }
    }

    private static void EnsureDependenciesSatisfied(
        OperationsDbContext context,
        string organizationId,
        string workItemId,
        string message)
    {
        if (HasIncompleteDependencies(context, organizationId, workItemId))
        {
            throw new OperationsConflictException(message);
        }
    }

    private static bool HasIncompleteDependencies(OperationsDbContext context, string organizationId, string workItemId)
    {
        var dependencyIds = context.WorkItemDependencies.AsNoTracking()
            .Where(item => item.OrganizationId == organizationId && item.WorkItemId == workItemId)
            .Select(item => item.DependsOnWorkItemId)
            .ToList();
        foreach (var dependencyId in dependencyIds)
        {
            var status = context.WorkItems.AsNoTracking()
                .Where(item => item.OrganizationId == organizationId && item.WorkItemId == dependencyId)
                .Select(item => item.Status)
                .SingleOrDefault();
            if (status is null || status != WorkItemStates.Done)
            {
                return true;
            }
        }

        return false;
    }

    private static IReadOnlyList<string> currentDependencies(OperationsDbContext context, string organizationId, string workItemId) =>
        context.WorkItemDependencies.AsNoTracking()
            .Where(item => item.OrganizationId == organizationId && item.WorkItemId == workItemId)
            .OrderBy(item => item.DependsOnWorkItemId)
            .Select(item => item.DependsOnWorkItemId)
            .ToArray();

    private static void InsertDependencyRow(
        OperationsDbContext context,
        string organizationId,
        string workItemId,
        string dependsOnWorkItemId,
        string? createdByUserId,
        DateTimeOffset now)
    {
        if (context.WorkItemDependencies.Local.Any(item => item.OrganizationId == organizationId
                && item.WorkItemId == workItemId
                && item.DependsOnWorkItemId == dependsOnWorkItemId))
        {
            return;
        }

        if (context.WorkItemDependencies.AsNoTracking().Any(item => item.OrganizationId == organizationId
                && item.WorkItemId == workItemId
                && item.DependsOnWorkItemId == dependsOnWorkItemId))
        {
            return;
        }

        context.WorkItemDependencies.Add(new WorkItemDependencyEntity
        {
            OrganizationId = organizationId,
            WorkItemId = workItemId,
            DependsOnWorkItemId = dependsOnWorkItemId,
            CreatedByUserId = createdByUserId,
            CreatedAt = Timestamp(now),
        });
    }

    private static void ReplaceDependencies(
        OperationsDbContext context,
        string organizationId,
        string workItemId,
        IReadOnlyList<string> dependencyIds,
        string? createdByUserId,
        DateTimeOffset now)
    {
        context.WorkItemDependencies.RemoveRange(context.WorkItemDependencies.Where(
            item => item.OrganizationId == organizationId && item.WorkItemId == workItemId));
        foreach (var dependencyId in dependencyIds)
        {
            InsertDependencyRow(context, organizationId, workItemId, dependencyId, createdByUserId, now);
        }
    }

    private static void EnsureCompletionCriteriaSatisfied(
        OperationsDbContext context,
        string organizationId,
        WorkItemRecord current)
    {
        var blockers = CriteriaBlockers(context, organizationId, current.WorkItemId, current.OperationId, current.CompletionCriteria);
        if (blockers.Count > 0)
        {
            throw new OperationsConflictException(blockers[0]);
        }
    }

    private static List<string> CriteriaBlockers(
        OperationsDbContext context,
        string organizationId,
        string workItemId,
        string? operationId,
        IReadOnlyList<string> criteria)
    {
        var blockers = new List<string>();
        if (criteria.Contains(WorkItemCompletionCriteriaKinds.DecisionRecorded, StringComparer.Ordinal))
        {
            var approved = context.WorkItemDecisions.AsNoTracking().Any(item =>
                item.OrganizationId == organizationId
                && item.WorkItemId == workItemId
                && item.Status == DecisionStatuses.Recorded
                && item.Outcome == DecisionOutcomes.Approved);
            if (!approved)
            {
                blockers.Add("An approved recorded decision is required to complete this work item.");
            }
        }

        if (criteria.Contains(WorkItemCompletionCriteriaKinds.LinkedRunSucceeded, StringComparer.Ordinal)
            && !HasSucceededLinkedRun(context, organizationId, workItemId, operationId))
        {
            blockers.Add("A linked successful run is required to complete this work item.");
        }

        if (criteria.Contains(WorkItemCompletionCriteriaKinds.ArtifactEvidence, StringComparer.Ordinal)
            && !HasArtifactEvidence(context, organizationId, workItemId, operationId))
        {
            blockers.Add("A linked artifact reference is required to complete this work item.");
        }

        return blockers;
    }

    private static bool HasSucceededLinkedRun(
        OperationsDbContext context,
        string organizationId,
        string workItemId,
        string? operationId)
    {
        var links = context.OperationLinks.AsNoTracking()
            .Where(item => item.OrganizationId == organizationId
                && item.TargetType == "run"
                && ((item.SourceType == "work_item" && item.SourceId == workItemId)
                    || (operationId != null && item.SourceType == "operation" && item.SourceId == operationId)))
            .Select(item => item.TargetId)
            .ToList();
        return links.Any(runId => context.OperationRunStates.AsNoTracking().Any(item =>
            item.OrganizationId == organizationId && item.RunId == runId && item.Status == "succeeded"));
    }

    private static bool HasArtifactEvidence(
        OperationsDbContext context,
        string organizationId,
        string workItemId,
        string? operationId) =>
        context.OperationLinks.AsNoTracking().Any(item =>
            item.OrganizationId == organizationId
            && item.TargetType == "artifact"
            && ((item.SourceType == "work_item" && item.SourceId == workItemId)
                || (operationId != null && item.SourceType == "operation" && item.SourceId == operationId)));

    private static Dictionary<string, object?> CompleteTimelineMetadata(
        OperationsDbContext context,
        string organizationId,
        WorkItemRecord current)
    {
        var metadata = CompleteAuditMetadata(current);
        var links = context.OperationLinks.AsNoTracking()
            .Where(item => item.OrganizationId == organizationId
                && ((item.SourceType == "work_item" && item.SourceId == current.WorkItemId)
                    || (current.OperationId != null && item.SourceType == "operation" && item.SourceId == current.OperationId)))
            .OrderBy(item => item.CreatedAt)
            .ThenBy(item => item.LinkId)
            .ToList();
        var runIds = links
            .Where(item => item.TargetType == "run")
            .Select(item => item.TargetId)
            .Distinct(StringComparer.Ordinal)
            .Where(runId => context.OperationRunStates.AsNoTracking().Any(item =>
                item.OrganizationId == organizationId && item.RunId == runId && item.Status == "succeeded"))
            .OrderBy(id => id, StringComparer.Ordinal)
            .ToList();
        if (runIds.Count > 0)
        {
            metadata["linkedRunIds"] = runIds;
        }

        var artifacts = links
            .Where(item => item.TargetType == "artifact")
            .Select(item => new Dictionary<string, object?>
            {
                ["linkId"] = item.LinkId,
                ["artifactId"] = item.TargetId,
                ["version"] = item.TargetVersion,
                ["relation"] = item.Relation,
            })
            .ToList();
        if (artifacts.Count > 0)
        {
            metadata["artifactReferences"] = artifacts;
        }

        return metadata;
    }

    private static Dictionary<string, object?> BuildCompletionEventPayload(Dictionary<string, object?> metadata)
    {
        var payload = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var (key, value) in metadata)
        {
            switch (value)
            {
                case List<string> list:
                    payload[key] = list.Take(16).ToArray();
                    break;
                case List<Dictionary<string, object?>> references:
                    var artifactIds = new List<string>();
                    foreach (var reference in references.Take(16))
                    {
                        if (reference.GetValueOrDefault("artifactId") is string artifactId
                            && artifactId.Length <= BusinessEventPayloadValidator.MaxStringLength)
                        {
                            artifactIds.Add(artifactId);
                        }
                    }

                    payload[key] = artifactIds.ToArray();
                    break;
                default:
                    payload[key] = value is string[] array ? array.Take(16).ToArray() : value;
                    break;
            }
        }

        return payload;
    }

    private static void EnsureExpectedWorkItem(
        WorkItemRecord current,
        DateTimeOffset? expectedUpdatedAt,
        int? expectedVersion)
    {
        EnsureExpectedUpdatedAt(current.UpdatedAt, expectedUpdatedAt);
        if (expectedVersion is not null && current.Version != expectedVersion.Value)
        {
            throw new OperationsPreconditionFailedException(
                "The work item changed since it was read. Reload and try again.");
        }
    }

    private static void EnsureWorkItemMutable(WorkItemRecord current)
    {
        if (WorkItemStates.IsTerminal(current.Status))
        {
            throw new OperationsConflictException("A terminal work item cannot be updated.");
        }
    }

    private static string NormalizeKind(string? value)
    {
        var kind = string.IsNullOrWhiteSpace(value) ? "task" : value.Trim().ToLowerInvariant();
        if (!OperationsDefinitionValidator.IsSafeToken(kind, 64))
        {
            throw new OperationsValidationException("kind must be a safe identifier.");
        }

        return kind;
    }

    private static string RequireWorkItemTitle(string? value)
    {
        var title = value?.Trim() ?? string.Empty;
        if (title.Length == 0 || title.Length > 200 || title.Contains('\0'))
        {
            throw new OperationsValidationException("title is required and must be at most 200 characters.");
        }

        return title;
    }

    private static string NormalizeWorkItemPriority(string? value)
    {
        var priority = string.IsNullOrWhiteSpace(value)
            ? WorkItemPriorities.Normal
            : value.Trim().ToLowerInvariant();
        if (!WorkItemPriorities.IsValid(priority))
        {
            throw new OperationsValidationException("priority must be low, normal, high or urgent.");
        }

        return priority;
    }

    private static string NormalizeAssigneeType(string? value)
    {
        var type = value?.Trim().ToLowerInvariant() ?? string.Empty;
        if (!WorkItemAssigneeTypes.IsValid(type))
        {
            throw new OperationsValidationException("assigneeType must be person, team or queue.");
        }

        return type;
    }

    private static string RequireAssigneeId(string? value) =>
        RequireSafeToken(value, "assigneeId", 200);

    private static string NormalizeRequiredWorkItemStatus(string? value, string name)
    {
        var status = value?.Trim().ToLowerInvariant() ?? string.Empty;
        if (!WorkItemStates.IsValid(status))
        {
            throw new OperationsValidationException(
                $"{name} must be open, assigned, in_progress, blocked, waiting_for_decision, done or cancelled.");
        }

        return status;
    }

    private static string? NormalizeOptionalWorkItemStatus(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : NormalizeRequiredWorkItemStatus(value, "status");

    private static IReadOnlyList<string> NormalizeCompletionCriteria(IReadOnlyList<string>? values)
    {
        if (values is null || values.Count == 0)
        {
            return [WorkItemCompletionCriteriaKinds.ManualConfirmation];
        }

        if (values.Count > 20)
        {
            throw new OperationsValidationException("completionCriteria has too many entries.");
        }

        var result = new List<string>();
        foreach (var value in values)
        {
            var clean = value?.Trim().ToLowerInvariant() ?? string.Empty;
            if (!WorkItemCompletionCriteriaKinds.IsValid(clean))
            {
                throw new OperationsValidationException(
                    "completionCriteria supports manual_confirmation, decision_recorded, linked_run_succeeded and artifact_evidence.");
            }

            if (!result.Contains(clean, StringComparer.Ordinal))
            {
                result.Add(clean);
            }
        }

        return result.Count == 0 ? [WorkItemCompletionCriteriaKinds.ManualConfirmation] : result;
    }

    private static IReadOnlyList<string> NormalizeDependencyIds(IReadOnlyList<string>? values)
    {
        if (values is null || values.Count == 0)
        {
            return [];
        }

        if (values.Count > 200)
        {
            throw new OperationsValidationException("dependsOnWorkItemIds has too many entries.");
        }

        var result = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var value in values)
        {
            result.Add(RequireSafeToken(value, "dependsOnWorkItemIds", 200));
        }

        return result.ToArray();
    }
}
