using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace CronusFlow.Operations.Data;

internal sealed partial class CoreWorkRepository
{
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
