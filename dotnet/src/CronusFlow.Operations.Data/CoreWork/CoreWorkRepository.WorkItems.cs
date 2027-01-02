using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace CronusFlow.Operations.Data;

internal sealed partial class CoreWorkRepository
{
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

}
