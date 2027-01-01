using Microsoft.EntityFrameworkCore;

namespace CronusFlow.Operations.Data;

internal sealed partial class CoreWorkRepository
{
    public IReadOnlyList<WorkItemDecisionRecord> ListWorkItemDecisions(
        string organizationId,
        string workItemId,
        string? status = null)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(workItemId, "workItemId");
        var cleanStatus = NormalizeOptionalDecisionStatus(status);
        lock (_gate)
        {
            using var context = Open(organizationId);
            var query = context.WorkItemDecisions.AsNoTracking()
                .Where(item => item.OrganizationId == organizationId && item.WorkItemId == workItemId);
            if (cleanStatus is not null)
            {
                query = query.Where(item => item.Status == cleanStatus);
            }

            return query.OrderBy(item => item.CreatedAt).ThenBy(item => item.DecisionId)
                .ToList().Select(ReadDecision).ToArray();
        }
    }

    public WorkItemDecisionRecord? GetWorkItemDecision(
        string organizationId,
        string workItemId,
        string decisionId)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(workItemId, "workItemId");
        RequireIdentifier(decisionId, "decisionId");
        lock (_gate)
        {
            using var context = Open(organizationId);
            var row = context.WorkItemDecisions.AsNoTracking().SingleOrDefault(
                item => item.OrganizationId == organizationId
                    && item.WorkItemId == workItemId
                    && item.DecisionId == decisionId);
            return row is null ? null : ReadDecision(row);
        }
    }

    public WorkItemDecisionResult? CreateWorkItemDecision(
        string organizationId,
        string workItemId,
        string? prompt,
        DateTimeOffset? dueAt,
        string? outcome,
        string? note,
        DateTimeOffset? expectedUpdatedAt,
        int? expectedVersion,
        OperationsActor actor,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(actor);
        RequireOrganization(organizationId);
        RequireIdentifier(workItemId, "workItemId");
        RequireHumanActor(actor);
        var cleanPrompt = RequireDecisionPrompt(prompt);
        var cleanNote = OptionalText(note, 4000, "note");
        var cleanOutcome = string.IsNullOrWhiteSpace(outcome) ? null : NormalizeDecisionOutcome(outcome);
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

            var currentWorkItem = ReadWorkItem(entity);
            EnsureExpectedWorkItem(currentWorkItem, expectedUpdatedAt, expectedVersion);
            if (WorkItemStates.IsTerminal(currentWorkItem.Status))
            {
                throw new OperationsConflictException("A terminal work item cannot have a decision.");
            }

            if (ReadOpenDecision(context, organizationId, workItemId) is not null)
            {
                throw new OperationsConflictException("The work item already has an open decision.");
            }

            var targetStatus = cleanOutcome switch
            {
                null => WorkItemStates.WaitingForDecision,
                DecisionOutcomes.Rejected => WorkItemStates.Cancelled,
                DecisionOutcomes.Approved or DecisionOutcomes.ChangeRequested => ApprovedDecisionTarget(currentWorkItem),
                _ => WorkItemStates.WaitingForDecision,
            };
            if (cleanOutcome is null && currentWorkItem.Status == WorkItemStates.WaitingForDecision)
            {
                throw new OperationsConflictException("The work item is already waiting for a decision.");
            }

            if (currentWorkItem.Status != WorkItemStates.WaitingForDecision
                && !WorkItemStates.CanTransition(currentWorkItem.Status, WorkItemStates.WaitingForDecision))
            {
                throw new OperationsConflictException(
                    $"Work item status '{currentWorkItem.Status}' cannot move to a decision state.");
            }

            if (cleanOutcome is not null
                && !WorkItemStates.CanTransition(WorkItemStates.WaitingForDecision, targetStatus))
            {
                throw new OperationsConflictException(
                    $"A waiting work item cannot transition to '{targetStatus}'.");
            }

            if (targetStatus != WorkItemStates.Cancelled)
            {
                EnsureDependenciesSatisfied(context, organizationId, workItemId, "Work item dependencies are not complete.");
            }

            var decisionId = OperationsIds.NewDecision();
            var status = cleanOutcome is null ? DecisionStatuses.Open : DecisionStatuses.Recorded;
            var decisionEntity = new WorkItemDecisionEntity
            {
                DecisionId = decisionId,
                OrganizationId = organizationId,
                WorkItemId = workItemId,
                OperationId = currentWorkItem.OperationId,
                Prompt = cleanPrompt,
                DueAt = Timestamp(dueAt),
                Status = status,
                Outcome = cleanOutcome,
                Note = cleanOutcome is null ? null : cleanNote,
                DeciderUserId = cleanOutcome is null ? null : actor.Id,
                CreatedByUserId = actor.Id,
                CreatedAt = Timestamp(now),
                UpdatedAt = Timestamp(now),
                DecidedAt = cleanOutcome is null ? null : Timestamp(now),
            };
            context.WorkItemDecisions.Add(decisionEntity);
            var decision = ReadDecision(decisionEntity);
            var cancellationReason = targetStatus == WorkItemStates.Cancelled ? "decision_rejected" : null;
            var metadata = new Dictionary<string, object?>
            {
                ["decisionId"] = decisionId,
                ["workItemId"] = workItemId,
                ["status"] = targetStatus,
            };
            if (currentWorkItem.OperationId is not null)
            {
                metadata["operationId"] = currentWorkItem.OperationId;
            }

            if (cleanOutcome is not null)
            {
                metadata["outcome"] = cleanOutcome;
                metadata["deciderUserId"] = actor.Id;
            }

            var eventType = cleanOutcome is null ? "work_item.decision_requested" : "decision.recorded";
            var updatedWorkItem = UpdateWorkItemForDecision(
                context,
                entity,
                currentWorkItem,
                targetStatus,
                cancellationReason,
                actor,
                eventType,
                metadata,
                now,
                out var timelineId,
                out var eventId);
            SaveChanges(context);
            transaction.Commit();
            return new WorkItemDecisionResult(decision, null, currentWorkItem, updatedWorkItem, timelineId, eventId, true);
        }
    }

    public WorkItemDecisionResult? RecordWorkItemDecision(
        string organizationId,
        string workItemId,
        string? decisionId,
        string? outcome,
        string? note,
        DateTimeOffset? expectedUpdatedAt,
        int? expectedVersion,
        OperationsActor actor,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(actor);
        RequireOrganization(organizationId);
        RequireIdentifier(workItemId, "workItemId");
        var cleanDecisionId = OptionalIdentifier(decisionId, "decisionId");
        var cleanOutcome = NormalizeDecisionOutcome(outcome);
        var cleanNote = OptionalText(note, 4000, "note");
        RequireHumanActor(actor);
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

            var currentWorkItem = ReadWorkItem(entity);
            EnsureExpectedWorkItem(currentWorkItem, expectedUpdatedAt, expectedVersion);
            if (WorkItemStates.IsTerminal(currentWorkItem.Status))
            {
                throw new OperationsConflictException("A terminal work item cannot record a decision.");
            }

            WorkItemDecisionEntity? decisionEntity;
            WorkItemDecisionRecord? previousDecision;
            if (cleanDecisionId is not null)
            {
                decisionEntity = context.WorkItemDecisions.SingleOrDefault(
                    item => item.OrganizationId == organizationId
                        && item.WorkItemId == workItemId
                        && item.DecisionId == cleanDecisionId);
                if (decisionEntity is null)
                {
                    throw new OperationsValidationException("decisionId was not found for this work item.");
                }

                previousDecision = ReadDecision(decisionEntity);
            }
            else
            {
                decisionEntity = context.WorkItemDecisions
                    .Where(item => item.OrganizationId == organizationId
                        && item.WorkItemId == workItemId
                        && item.Status == DecisionStatuses.Open)
                    .OrderBy(item => item.CreatedAt)
                    .ThenBy(item => item.DecisionId)
                    .FirstOrDefault();
                previousDecision = decisionEntity is null ? null : ReadDecision(decisionEntity);
            }

            if (previousDecision is null || decisionEntity is null)
            {
                throw new OperationsConflictException("The work item has no open decision to record.");
            }

            if (!string.Equals(previousDecision.Status, DecisionStatuses.Open, StringComparison.Ordinal))
            {
                throw new OperationsConflictException("The decision has already been recorded and is immutable.");
            }

            decisionEntity.Status = DecisionStatuses.Recorded;
            decisionEntity.Outcome = cleanOutcome;
            decisionEntity.Note = cleanNote;
            decisionEntity.DeciderUserId = actor.Id;
            decisionEntity.UpdatedAt = Timestamp(now);
            decisionEntity.DecidedAt = Timestamp(now);
            var recorded = ReadDecision(decisionEntity);
            var targetStatus = currentWorkItem.Status == WorkItemStates.WaitingForDecision
                ? cleanOutcome == DecisionOutcomes.Rejected
                    ? WorkItemStates.Cancelled
                    : ApprovedDecisionTarget(currentWorkItem)
                : currentWorkItem.Status;
            if (currentWorkItem.Status == WorkItemStates.WaitingForDecision
                && !WorkItemStates.CanTransition(currentWorkItem.Status, targetStatus))
            {
                throw new OperationsConflictException(
                    $"Work item status '{currentWorkItem.Status}' cannot transition to '{targetStatus}'.");
            }

            if (targetStatus == WorkItemStates.InProgress)
            {
                EnsureDependenciesSatisfied(context, organizationId, workItemId, "Work item dependencies are not complete.");
            }

            var cancellationReason = targetStatus == WorkItemStates.Cancelled ? "decision_rejected" : null;
            var metadata = new Dictionary<string, object?>
            {
                ["decisionId"] = recorded.DecisionId,
                ["workItemId"] = workItemId,
                ["outcome"] = cleanOutcome,
                ["deciderUserId"] = actor.Id,
                ["status"] = targetStatus,
            };
            if (currentWorkItem.OperationId is not null)
            {
                metadata["operationId"] = currentWorkItem.OperationId;
            }

            var updatedWorkItem = UpdateWorkItemForDecision(
                context,
                entity,
                currentWorkItem,
                targetStatus,
                cancellationReason,
                actor,
                "decision.recorded",
                metadata,
                now,
                out var timelineId,
                out var eventId);
            SaveChanges(context);
            transaction.Commit();
            return new WorkItemDecisionResult(recorded, previousDecision, currentWorkItem, updatedWorkItem, timelineId, eventId, true);
        }
    }

    public void RollbackCreatedRecordedDecision(
        string organizationId,
        string decisionId,
        WorkItemRecord previousWorkItem,
        string? timelineId,
        string? eventId)
    {
        ArgumentNullException.ThrowIfNull(previousWorkItem);
        lock (_gate)
        {
            using var context = Open(organizationId);
            using var transaction = context.Database.BeginTransaction();
            var decision = context.WorkItemDecisions.SingleOrDefault(
                item => item.OrganizationId == organizationId && item.DecisionId == decisionId);
            if (decision is not null)
            {
                context.WorkItemDecisions.Remove(decision);
            }

            RestoreWorkItemState(context, previousWorkItem);
            if (eventId is not null)
            {
                DeleteWorkItemEvent(context, organizationId, eventId);
            }

            if (timelineId is not null)
            {
                DeleteTimeline(context, organizationId, timelineId);
            }

            SaveChanges(context);
            transaction.Commit();
        }
    }

    public void RestoreRecordedDecision(
        WorkItemDecisionRecord previousDecision,
        WorkItemRecord previousWorkItem,
        string? timelineId,
        string? eventId)
    {
        ArgumentNullException.ThrowIfNull(previousDecision);
        ArgumentNullException.ThrowIfNull(previousWorkItem);
        lock (_gate)
        {
            using var context = Open(previousWorkItem.OrganizationId);
            using var transaction = context.Database.BeginTransaction();
            var existing = context.WorkItemDecisions.SingleOrDefault(
                item => item.OrganizationId == previousDecision.OrganizationId
                    && item.DecisionId == previousDecision.DecisionId);
            if (existing is not null)
            {
                context.WorkItemDecisions.Remove(existing);
                context.SaveChanges();
            }

            context.WorkItemDecisions.Add(new WorkItemDecisionEntity
            {
                DecisionId = previousDecision.DecisionId,
                OrganizationId = previousDecision.OrganizationId,
                WorkItemId = previousDecision.WorkItemId,
                OperationId = previousDecision.OperationId,
                Prompt = previousDecision.Prompt,
                DueAt = Timestamp(previousDecision.DueAt),
                Status = previousDecision.Status,
                Outcome = previousDecision.Outcome,
                Note = previousDecision.Note,
                DeciderUserId = previousDecision.DeciderUserId,
                CreatedByUserId = previousDecision.CreatedByUserId,
                CreatedAt = Timestamp(previousDecision.CreatedAt),
                UpdatedAt = Timestamp(previousDecision.UpdatedAt),
                DecidedAt = Timestamp(previousDecision.DecidedAt),
            });
            RestoreWorkItemState(context, previousWorkItem);
            if (eventId is not null)
            {
                DeleteWorkItemEvent(context, previousWorkItem.OrganizationId, eventId);
            }

            if (timelineId is not null)
            {
                DeleteTimeline(context, previousWorkItem.OrganizationId, timelineId);
            }

            SaveChanges(context);
            transaction.Commit();
        }
    }

    private static void RestoreWorkItemState(OperationsDbContext context, WorkItemRecord previousWorkItem)
    {
        var entity = context.WorkItems.SingleOrDefault(
            item => item.OrganizationId == previousWorkItem.OrganizationId
                && item.WorkItemId == previousWorkItem.WorkItemId);
        if (entity is null)
        {
            return;
        }

        entity.Status = previousWorkItem.Status;
        entity.BlockedReasonCode = previousWorkItem.BlockedReasonCode;
        entity.CancellationReasonCode = previousWorkItem.CancellationReasonCode;
        entity.AssigneeType = previousWorkItem.AssigneeType;
        entity.AssigneeId = previousWorkItem.AssigneeId;
        entity.Version = previousWorkItem.Version;
        entity.UpdatedAt = Timestamp(previousWorkItem.UpdatedAt);
        entity.CompletedAt = Timestamp(previousWorkItem.CompletedAt);
        entity.CancelledAt = Timestamp(previousWorkItem.CancelledAt);
    }

    private static string ApprovedDecisionTarget(WorkItemRecord workItem) =>
        string.IsNullOrWhiteSpace(workItem.AssigneeType) || string.IsNullOrWhiteSpace(workItem.AssigneeId)
            ? WorkItemStates.Open
            : WorkItemStates.InProgress;

    private static WorkItemRecord UpdateWorkItemForDecision(
        OperationsDbContext context,
        WorkItemEntity entity,
        WorkItemRecord current,
        string targetStatus,
        string? cancellationReasonCode,
        OperationsActor actor,
        string eventType,
        Dictionary<string, object?> metadata,
        DateTimeOffset now,
        out string timelineId,
        out string eventId)
    {
        entity.Status = targetStatus;
        entity.BlockedReasonCode = null;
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
        eventId = InsertWorkItemEvent(
            context, current.OrganizationId, current.WorkItemId, current.OperationId, eventType, actor, eventType, metadata, now);
        timelineId = InsertWorkItemTimeline(
            context, current.OrganizationId, current.WorkItemId, current.OperationId, eventType, actor, metadata, now);
        return updated;
    }

    private static WorkItemDecisionRecord? ReadOpenDecision(
        OperationsDbContext context,
        string organizationId,
        string workItemId)
    {
        var row = context.WorkItemDecisions.AsNoTracking()
            .Where(item => item.OrganizationId == organizationId
                && item.WorkItemId == workItemId
                && item.Status == DecisionStatuses.Open)
            .OrderBy(item => item.CreatedAt)
            .ThenBy(item => item.DecisionId)
            .FirstOrDefault();
        return row is null ? null : ReadDecision(row);
    }

    private static WorkItemDecisionRecord ReadDecision(WorkItemDecisionEntity row) =>
        new(
            row.DecisionId!,
            row.OrganizationId,
            row.WorkItemId,
            row.OperationId,
            row.Prompt,
            ParseNullableTimestamp(row.DueAt),
            row.Status,
            row.Outcome,
            row.Note,
            row.DeciderUserId,
            row.CreatedByUserId,
            ParseTimestamp(row.CreatedAt),
            ParseTimestamp(row.UpdatedAt),
            ParseNullableTimestamp(row.DecidedAt));

    private static string? NormalizeOptionalDecisionStatus(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var status = value.Trim().ToLowerInvariant();
        if (status is not (DecisionStatuses.Open or DecisionStatuses.Recorded))
        {
            throw new OperationsValidationException("status must be open or recorded.");
        }

        return status;
    }

    private static string RequireDecisionPrompt(string? value)
    {
        var prompt = value?.Trim() ?? string.Empty;
        if (prompt.Length == 0 || prompt.Length > 4000 || prompt.Contains('\0'))
        {
            throw new OperationsValidationException("prompt is required and must be at most 4000 characters.");
        }

        return prompt;
    }

    private static string NormalizeDecisionOutcome(string? value)
    {
        var outcome = value?.Trim().ToLowerInvariant() ?? string.Empty;
        if (!DecisionOutcomes.IsValid(outcome))
        {
            throw new OperationsValidationException("outcome must be approved, rejected or change_requested.");
        }

        return outcome;
    }

    private static void RequireHumanActor(OperationsActor actor)
    {
        if (!string.Equals(actor.Type, "human", StringComparison.Ordinal) || string.IsNullOrWhiteSpace(actor.Id))
        {
            throw new OperationsValidationException("Standalone decisions require a human actor.");
        }
    }
}
