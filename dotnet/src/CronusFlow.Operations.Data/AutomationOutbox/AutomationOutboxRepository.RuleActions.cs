using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace CronusFlow.Operations.Data;

internal sealed partial class AutomationOutboxRepository
{
    public RuleRunActionBatchResult? ApplyRuleRunActions(
        string organizationId,
        string ruleRunId,
        string leaseToken,
        string automationIdentityId,
        string ruleId,
        int ruleVersion,
        IReadOnlyList<RuleRunActionRequest> actions,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(ruleRunId, "ruleRunId");
        RequireIdentifier(leaseToken, "leaseToken");
        RequireIdentifier(automationIdentityId, "automationIdentityId");
        RequireIdentifier(ruleId, "ruleId");
        ArgumentNullException.ThrowIfNull(actions);

        using var context = CreateOrgContext(organizationId);
        using var transaction = context.Database.BeginTransaction();
        var current = context.RuleRuns
            .AsNoTracking()
            .SingleOrDefault(item => item.OrganizationId == organizationId && item.RuleRunId == ruleRunId);
        if (current is null
            || current.Status != RuleRunStatuses.Running
            || !string.Equals(current.LeaseToken, leaseToken, StringComparison.Ordinal)
            || current.LeaseExpiresAt is null
            || ParseTimestamp(current.LeaseExpiresAt) <= now)
        {
            return null;
        }

        var outcomes = new List<RuleRunActionOutcomeRecord>();
        foreach (var action in actions)
        {
            try
            {
                outcomes.Add(ApplyRuleActionInTransaction(
                    context,
                    organizationId,
                    ruleRunId,
                    ruleId,
                    automationIdentityId,
                    action,
                    now));
                context.SaveChanges();
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (DbUpdateConcurrencyException)
            {
                var isConflict = true;
                var failed = new RuleRunActionOutcomeRecord(
                    action.Index,
                    action.Kind,
                    "failed",
                    ResultCode: "precondition.failed");
                return new RuleRunActionBatchResult(
                    false,
                    isConflict ? "action.conflict" : "action.failed",
                    action.Kind,
                    ResultString(action.Target, "operationId"),
                    outcomes.Append(failed).ToArray());
            }
            catch (Exception exception)
            {
                var isConflict = exception is OperationsConflictException
                    or OperationsPreconditionFailedException;
                var code = exception switch
                {
                    OperationsValidationException validation => validation.Code,
                    OperationsConflictException conflict => conflict.Code,
                    OperationsPreconditionFailedException => "precondition.failed",
                    _ => "action.failed",
                };
                var failed = new RuleRunActionOutcomeRecord(
                    action.Index,
                    action.Kind,
                    "failed",
                    ResultCode: code);
                return new RuleRunActionBatchResult(
                    false,
                    isConflict ? "action.conflict" : "action.failed",
                    action.Kind,
                    ResultString(action.Target, "operationId"),
                    outcomes.Append(failed).ToArray());
            }
        }

        context.RuleRunActions.RemoveRange(
            context.RuleRunActions.Where(item =>
                item.OrganizationId == organizationId && item.RuleRunId == ruleRunId));
        var summaries = new List<Dictionary<string, object?>>();
        foreach (var outcome in outcomes)
        {
            context.RuleRunActions.Add(new RuleRunActionEntity
            {
                RuleRunActionId = OperationsIds.NewRuleRunAction(),
                OrganizationId = organizationId,
                RuleRunId = ruleRunId,
                ActionIndex = outcome.Index,
                ActionKind = outcome.ActionKind,
                Status = outcome.Status,
                TargetType = outcome.TargetType,
                TargetId = outcome.TargetId,
                ResultCode = outcome.ResultCode,
                ResultJson = outcome.ResultJson,
                CreatedAt = Timestamp(now),
                UpdatedAt = Timestamp(now),
            });
            summaries.Add(new Dictionary<string, object?>
            {
                ["index"] = outcome.Index,
                ["actionKind"] = outcome.ActionKind,
                ["status"] = outcome.Status,
                ["targetType"] = outcome.TargetType,
                ["targetId"] = outcome.TargetId,
                ["resultCode"] = outcome.ResultCode,
            });
        }

        var run = context.RuleRuns.Single(item =>
            item.OrganizationId == organizationId && item.RuleRunId == ruleRunId);
        run.Status = RuleRunStatuses.Succeeded;
        run.Outcome = "actions_applied";
        run.FailureCode = null;
        run.ActionResultsJson = JsonSerializer.Serialize(summaries, OperationsJson.Options);
        run.StateReadAt = Timestamp(now);
        run.ClaimOwner = null;
        run.LeaseToken = null;
        run.LeaseExpiresAt = null;
        run.UpdatedAt = Timestamp(now);
        context.SaveChanges();
        transaction.Commit();
        return new RuleRunActionBatchResult(true, null, null, null, outcomes);
    }

    private RuleRunActionOutcomeRecord ApplyRuleActionInTransaction(
        OperationsDbContext context,
        string org,
        string ruleRunId,
        string ruleId,
        string identityId,
        RuleRunActionRequest action,
        DateTimeOffset now)
    {
        var actor = new OperationsActor("service", identityId);
        var state = new RuleActionState(TargetTypeForAction(action.Kind));
        switch (action.Kind)
        {
            case "work_item.create":
            case "work_item.update":
            case "work_item.set_priority":
            case "work_item.set_due":
            case "work_item.transition":
            case "work_item.assign":
                ApplyRuleActionWorkItems(context, org, actor, action, state, now);
                break;
            case "operation.transition":
                ApplyRuleActionOperation(context, org, actor, action, state, now);
                break;
            case "record.update":
            case "record.transition":
                ApplyRuleActionRecord(context, org, actor, action, state, now);
                break;
            case "commitment.create":
            case "commitment.change_due":
            case "commitment.fulfill":
            case "commitment.cancel":
                ApplyRuleActionCommitment(context, org, actor, action, state, now);
                break;
            case "event.emit":
                ApplyRuleActionEvent(context, org, ruleRunId, ruleId, action, state, now);
                break;
            case "workflow.run.request":
                ApplyRuleActionWorkflow(context, org, ruleRunId, identityId, action, state, now);
                break;
            case "reservation.request":
                ApplyRuleActionReservation(context, org, actor, action, state, now);
                break;
            case RuleCatalogue.ReportGenerateAction:
                ApplyRuleActionReport(context, org, ruleRunId, ruleId, action, state, now);
                break;
            default:
                throw new OperationsValidationException("action.unknown");
        }

        var resultJson = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["targetType"] = state.TargetType,
            ["targetId"] = state.TargetId,
            ["operationId"] = state.OperationId,
            ["workItemId"] = state.WorkItemId,
            ["projectId"] = state.ProjectId,
            ["outboxId"] = state.OutboxId,
            ["reservationSetId"] = state.ReservationSetId,
        }, OperationsJson.Options);
        return new RuleRunActionOutcomeRecord(
            action.Index,
            action.Kind,
            "succeeded",
            state.TargetType,
            state.TargetId,
            state.ResultCode,
            resultJson);
    }

    private sealed class RuleActionState(string targetType)
    {
        public string TargetType { get; set; } = targetType;
        public string? TargetId { get; set; }
        public string? OperationId { get; set; }
        public string? WorkItemId { get; set; }
        public string? ProjectId { get; set; }
        public string? OutboxId { get; set; }
        public string? ReservationSetId { get; set; }
        public string ResultCode { get; set; } = "succeeded";
    }

    private static string TargetTypeForAction(string kind) => kind switch
    {
        "work_item.create" or "work_item.update" or "work_item.transition"
            or "work_item.assign" or "work_item.set_priority"
            or "work_item.set_due" => "work_item",
        "operation.transition" => "operation",
        "record.update" or "record.transition" => "record",
        "commitment.create" or "commitment.change_due"
            or "commitment.fulfill" or "commitment.cancel" => "commitment",
        "workflow.run.request" => "outbox",
        "event.emit" => "event",
        "reservation.request" => "reservation",
        RuleCatalogue.ReportGenerateAction => "report_outbox",
        _ => "rule",
    };

    private static void ApplyRuleActionWorkItems(
        OperationsDbContext context,
        string org,
        OperationsActor actor,
        RuleRunActionRequest action,
        RuleActionState state,
        DateTimeOffset now)
    {
        var fields = action.Fields;
        var target = action.Target;
        switch (action.Kind)
        {
            case "work_item.create":
            {
                var kind = NormalizeKind(PlannedString(fields, "kind"));
                var priority = NormalizeWorkItemPriority(PlannedString(fields, "priority"));
                var operationId = OptionalIdentifier(PlannedString(target, "operationId"), "operationId");
                var queueId = OptionalIdentifier(PlannedString(target, "queueId"), "queueId");
                if (operationId is not null
                    && !context.Operations.Any(item =>
                        item.OrganizationId == org && item.OperationId == operationId))
                {
                    throw new OperationsValidationException("target.missing");
                }

                if (queueId is not null)
                {
                    EnsureQueueAvailable(context, org, queueId);
                }

                var id = OperationsIds.NewWorkItem();
                context.WorkItems.Add(new WorkItemEntity
                {
                    WorkItemId = id,
                    OrganizationId = org,
                    OperationId = operationId,
                    QueueId = queueId,
                    Kind = kind,
                    Title = "Rule-created work item",
                    Description = null,
                    Status = WorkItemStates.Open,
                    Priority = priority,
                    AssigneeType = null,
                    AssigneeId = null,
                    DueAt = PlannedTimestamp(fields, "dueAt") is { } due ? Timestamp(due) : null,
                    CompletionCriteriaJson = "[]",
                    BlockedReasonCode = null,
                    CancellationReasonCode = null,
                    Version = 1,
                    CreatedAt = Timestamp(now),
                    UpdatedAt = Timestamp(now),
                    CompletedAt = null,
                    CancelledAt = null,
                });
                var metadata = new Dictionary<string, object?>
                {
                    ["workItemId"] = id,
                    ["kind"] = kind,
                    ["state"] = WorkItemStates.Open,
                };
                InsertWorkItemAudit(
                    context, org, id, operationId, "work_item.created", actor, metadata, now);
                state.WorkItemId = id;
                state.OperationId = operationId;
                state.TargetId = id;
                break;
            }
            case "work_item.update":
            case "work_item.set_priority":
            case "work_item.set_due":
            {
                var workItemId = RequiredString(target, "workItemId");
                var current = context.WorkItems.SingleOrDefault(item =>
                    item.OrganizationId == org && item.WorkItemId == workItemId)
                    ?? throw new OperationsValidationException("target.missing");
                if (WorkItemStates.IsTerminal(current.Status))
                {
                    throw new OperationsConflictException("A terminal work item cannot be updated.");
                }

                var changed = new List<string>();
                var priority = current.Priority;
                if (action.Kind is "work_item.set_priority" or "work_item.update")
                {
                    var next = NormalizeWorkItemPriority(
                        PlannedString(fields, "priority") ?? current.Priority);
                    if (!string.Equals(next, priority, StringComparison.Ordinal))
                    {
                        priority = next;
                        changed.Add("priority");
                    }
                }

                var queueId = current.QueueId;
                if (action.Kind == "work_item.update"
                    && fields.ValueKind == JsonValueKind.Object
                    && fields.TryGetProperty("queueId", out var queueElement))
                {
                    var next = OptionalIdentifier(
                        queueElement.ValueKind == JsonValueKind.String
                            ? queueElement.GetString() : null, "queueId");
                    if (next is not null)
                    {
                        EnsureQueueAvailable(context, org, next);
                    }

                    if (!string.Equals(next, queueId, StringComparison.Ordinal))
                    {
                        queueId = next;
                        changed.Add("queueId");
                    }
                }

                var dueAt = current.DueAt;
                if (action.Kind == "work_item.set_due"
                    || (action.Kind == "work_item.update"
                        && fields.ValueKind == JsonValueKind.Object
                        && fields.TryGetProperty("dueAt", out _)))
                {
                    var next = PlannedTimestamp(fields, "dueAt");
                    var nextText = next is null ? null : Timestamp(next.Value);
                    if (!string.Equals(nextText, dueAt, StringComparison.Ordinal))
                    {
                        dueAt = nextText;
                        changed.Add("dueAt");
                    }
                }

                current.Priority = priority;
                current.QueueId = queueId;
                current.DueAt = dueAt;
                current.Version++;
                current.UpdatedAt = Timestamp(now);
                var metadata = new Dictionary<string, object?> { ["changedFields"] = changed };
                InsertWorkItemAudit(
                    context, org, workItemId, current.OperationId, "work_item.updated",
                    actor, metadata, now);
                state.WorkItemId = workItemId;
                state.OperationId = current.OperationId;
                state.TargetId = workItemId;
                break;
            }
            case "work_item.transition":
            {
                var workItemId = RequiredString(target, "workItemId");
                var current = context.WorkItems.SingleOrDefault(item =>
                    item.OrganizationId == org && item.WorkItemId == workItemId)
                    ?? throw new OperationsValidationException("target.missing");
                var next = NormalizeRequiredWorkItemStatus(
                    PlannedString(fields, "targetStatus"), "status");
                if (next is WorkItemStates.Done or WorkItemStates.Cancelled
                    or WorkItemStates.WaitingForDecision)
                {
                    throw new OperationsValidationException("transition.target-invalid");
                }

                if (WorkItemStates.IsTerminal(current.Status))
                {
                    throw new OperationsConflictException("terminal");
                }

                if (!WorkItemStates.CanTransition(current.Status, next))
                {
                    throw new OperationsConflictException("transition.invalid");
                }

                var reasonCode = OptionalIdentifier(
                    PlannedString(fields, "blockedReasonCode"), "blockedReasonCode");
                var dependencyIds = context.WorkItemDependencies
                    .Where(item => item.OrganizationId == org && item.WorkItemId == workItemId)
                    .Select(item => item.DependsOnWorkItemId)
                    .ToList();
                if (next == WorkItemStates.Blocked
                    && reasonCode is null
                    && dependencyIds.Count == 0)
                {
                    throw new OperationsValidationException("blockedReasonCode is required.");
                }

                if (current.Status == WorkItemStates.Blocked
                    && dependencyIds.Count > 0)
                {
                    var incomplete = context.WorkItems.Any(item =>
                        item.OrganizationId == org
                        && dependencyIds.Contains(item.WorkItemId!)
                        && item.Status != WorkItemStates.Done);
                    if (incomplete)
                    {
                        throw new OperationsConflictException("Work item dependencies are not complete.");
                    }
                }

                if (next == WorkItemStates.Assigned && current.AssigneeType is null)
                {
                    throw new OperationsValidationException("assignee is required.");
                }

                UpdateWorkItemState(
                    context, org, current, next,
                    next == WorkItemStates.Blocked ? reasonCode : null, null,
                    actor, "work_item.status_changed",
                    new Dictionary<string, object?>
                    {
                        ["priorStatus"] = current.Status,
                        ["status"] = next,
                    },
                    now);
                state.WorkItemId = workItemId;
                state.OperationId = current.OperationId;
                state.TargetId = workItemId;
                break;
            }
            case "work_item.assign":
            {
                var workItemId = RequiredString(target, "workItemId");
                var current = context.WorkItems.SingleOrDefault(item =>
                    item.OrganizationId == org && item.WorkItemId == workItemId)
                    ?? throw new OperationsValidationException("target.missing");
                if (WorkItemStates.IsTerminal(current.Status))
                {
                    throw new OperationsConflictException("terminal");
                }

                if (current.AssigneeType is not null)
                {
                    throw new OperationsConflictException("already.assigned");
                }

                if (current.Status is not (WorkItemStates.Open or WorkItemStates.Assigned))
                {
                    throw new OperationsConflictException("assign.state");
                }

                var type = NormalizeAssigneeType(PlannedString(fields, "assigneeType"));
                var id = RequireAssigneeId(PlannedString(fields, "assigneeId"));
                EnsureAssigneeTarget(context, org, type, id);
                UpdateWorkItemAssignment(
                    context, org, current, type, id, WorkItemStates.Assigned,
                    actor, "work_item.assigned",
                    new Dictionary<string, object?>
                    {
                        ["workItemId"] = current.WorkItemId,
                        ["assigneeType"] = type,
                        ["assigneeId"] = id,
                        ["priorState"] = current.Status,
                        ["newState"] = WorkItemStates.Assigned,
                    },
                    now);
                state.WorkItemId = workItemId;
                state.OperationId = current.OperationId;
                state.TargetId = workItemId;
                break;
            }
        }
    }

    private static void EnsureQueueAvailable(
        OperationsDbContext context,
        string org,
        string queueId)
    {
        var queue = context.Queues.AsNoTracking().SingleOrDefault(item =>
            item.OrganizationId == org && item.QueueId == queueId)
            ?? throw new OperationsValidationException(
                "queueId was not found in the organization.");
        if (!string.Equals(queue.Status, DirectoryStates.Active, StringComparison.Ordinal))
        {
            throw new OperationsConflictException("The queue is disabled.");
        }
    }

    private static void EnsureAssigneeTarget(
        OperationsDbContext context,
        string org,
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
                .SingleOrDefault(item => item.OrganizationId == org && item.TeamId == assigneeId)?.Status;
        }
        else
        {
            status = context.Queues.AsNoTracking()
                .SingleOrDefault(item => item.OrganizationId == org && item.QueueId == assigneeId)?.Status;
        }

        if (status is null)
        {
            throw new OperationsValidationException(
                $"assigneeId '{assigneeId}' was not found in the organization.");
        }

        if (!string.Equals(status, DirectoryStates.Active, StringComparison.Ordinal))
        {
            throw new OperationsConflictException(
                $"The {assigneeType} assignee is disabled.");
        }
    }

    private static void UpdateWorkItemState(
        OperationsDbContext context,
        string org,
        WorkItemEntity current,
        string targetStatus,
        string? blockedReasonCode,
        string? cancellationReasonCode,
        OperationsActor actor,
        string eventType,
        Dictionary<string, object?> metadata,
        DateTimeOffset now)
    {
        current.Status = targetStatus;
        if (targetStatus == WorkItemStates.Open)
        {
            current.AssigneeType = null;
            current.AssigneeId = null;
        }

        current.BlockedReasonCode = blockedReasonCode;
        current.CancellationReasonCode = cancellationReasonCode;
        current.Version++;
        current.UpdatedAt = Timestamp(now);
        if (targetStatus == WorkItemStates.Done)
        {
            current.CompletedAt = Timestamp(now);
        }

        if (targetStatus == WorkItemStates.Cancelled)
        {
            current.CancelledAt = Timestamp(now);
        }

        InsertWorkItemAudit(
            context, org, current.WorkItemId!, current.OperationId,
            eventType, actor, metadata, now);
    }

    private static void UpdateWorkItemAssignment(
        OperationsDbContext context,
        string org,
        WorkItemEntity current,
        string assigneeType,
        string assigneeId,
        string targetStatus,
        OperationsActor actor,
        string eventType,
        Dictionary<string, object?> metadata,
        DateTimeOffset now)
    {
        current.AssigneeType = assigneeType;
        current.AssigneeId = assigneeId;
        current.Status = targetStatus;
        current.Version++;
        current.UpdatedAt = Timestamp(now);
        InsertWorkItemAudit(
            context, org, current.WorkItemId!, current.OperationId,
            eventType, actor, metadata, now);
    }
}
