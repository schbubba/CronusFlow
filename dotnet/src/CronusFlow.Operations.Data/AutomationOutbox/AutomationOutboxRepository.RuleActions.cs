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

    private static void ApplyRuleActionOperation(
        OperationsDbContext context,
        string org,
        OperationsActor actor,
        RuleRunActionRequest action,
        RuleActionState state,
        DateTimeOffset now)
    {
        var operationId = RequiredString(action.Target, "operationId");
        var current = context.Operations.SingleOrDefault(item =>
            item.OrganizationId == org && item.OperationId == operationId)
            ?? throw new OperationsValidationException("target.missing");
        if (OperationPriorities.IsTerminal(current.State))
        {
            throw new OperationsConflictException("terminal");
        }

        var next = PlannedString(action.Fields, "targetState")?.Trim() ?? string.Empty;
        if (!OperationsDefinitionValidator.IsSafeToken(next, 64))
        {
            throw new OperationsValidationException("state is required.");
        }

        if (next is OperationStates.Closed or OperationStates.Cancelled)
        {
            throw new OperationsConflictException("state.invalid");
        }

        var definitionEntity = context.OperationTypeVersions
            .AsNoTracking()
            .SingleOrDefault(item =>
                item.OrganizationId == org
                && item.TypeKey == current.OperationTypeKey
                && item.Version == current.OperationTypeVersion)
            ?? throw new InvalidOperationException("The operation definition version is missing.");
        var definition = JsonSerializer.Deserialize<OperationTypeDefinitionSchema>(
            definitionEntity.SchemaJson, OperationsJson.Options)
            ?? throw new InvalidOperationException("Stored operation type schema is invalid.");
        if (!definition.States.Contains(next, StringComparer.Ordinal))
        {
            throw new OperationsValidationException("state is not declared by the operation type.");
        }

        if (!definition.Transitions.TryGetValue(current.State, out var allowed)
            || !allowed.Contains(next, StringComparer.Ordinal))
        {
            throw new OperationsConflictException("transition.invalid");
        }

        var priorState = current.State;
        current.State = next;
        current.UpdatedAt = Timestamp(now);
        InsertTimeline(
            context, org, operationId, "operation", operationId,
            "operation.state_changed", actor, "operation.updated",
            new Dictionary<string, object?>
            {
                ["priorState"] = priorState,
                ["newState"] = next,
            },
            now);
        state.OperationId = operationId;
        state.TargetId = operationId;
    }

    private static void ApplyRuleActionRecord(
        OperationsDbContext context,
        string org,
        OperationsActor actor,
        RuleRunActionRequest action,
        RuleActionState state,
        DateTimeOffset now)
    {
        var recordId = RequiredString(action.Target, "recordId");
        var current = context.Records.SingleOrDefault(item =>
            item.OrganizationId == org && item.RecordId == recordId)
            ?? throw new OperationsValidationException("target.missing");
        var definitionEntity = context.RecordTypeVersions
            .AsNoTracking()
            .SingleOrDefault(item =>
                item.OrganizationId == org
                && item.TypeKey == current.RecordTypeKey
                && item.Version == current.RecordTypeVersion)
            ?? throw new InvalidOperationException("The record type version is missing.");
        if (!string.Equals(
                definitionEntity.State, OperationsDefinitionStates.Published, StringComparison.Ordinal))
        {
            throw new OperationsConflictException("definition.disabled");
        }

        var definition = JsonSerializer.Deserialize<RecordTypeDefinitionSchema>(
            definitionEntity.SchemaJson, OperationsJson.Options)
            ?? throw new InvalidOperationException("Stored record type schema is invalid.");
        var fieldsJson = current.FieldsJson;
        var nextState = current.State;
        if (action.Kind == "record.update")
        {
            if (action.Fields.ValueKind != JsonValueKind.Object
                || !action.Fields.EnumerateObject().Any())
            {
                throw new OperationsValidationException("action.invalid-fields");
            }

            fieldsJson = OperationsPayloadValidator.Validate(
                definition.Fields, action.Fields, "data").Json;
        }
        else
        {
            var next = PlannedString(action.Fields, "targetState");
            if (string.IsNullOrWhiteSpace(next)
                || !definition.States.Contains(next, StringComparer.Ordinal))
            {
                throw new OperationsValidationException("state is not declared by the record type.");
            }

            if (!string.Equals(next, current.State, StringComparison.Ordinal))
            {
                if (!definition.Transitions.TryGetValue(current.State, out var allowed)
                    || !allowed.Contains(next, StringComparer.Ordinal))
                {
                    throw new OperationsConflictException("transition.invalid");
                }

                nextState = next;
            }
        }

        current.State = nextState;
        current.FieldsJson = fieldsJson;
        current.UpdatedAt = Timestamp(now);
        InsertTimeline(
            context, org, current.OperationId, "record", recordId,
            "record.updated", actor, "record.updated",
            new Dictionary<string, object?> { ["changedFields"] = new[] { "fields" } },
            now);
        state.OperationId = current.OperationId;
        state.TargetType = "record";
        state.TargetId = recordId;
    }

    private static void ApplyRuleActionCommitment(
        OperationsDbContext context,
        string org,
        OperationsActor actor,
        RuleRunActionRequest action,
        RuleActionState state,
        DateTimeOffset now)
    {
        var fields = action.Fields;
        switch (action.Kind)
        {
            case "commitment.create":
            {
                var operationId = RequiredString(action.Target, "operationId");
                if (!context.Operations.Any(item =>
                    item.OrganizationId == org && item.OperationId == operationId))
                {
                    throw new OperationsValidationException("target.missing");
                }

                var kind = PlannedString(fields, "kind")?.Trim() ?? string.Empty;
                if (!OperationsDefinitionValidator.IsSafeToken(kind, 64))
                {
                    throw new OperationsValidationException("kind is required.");
                }

                var dueAt = PlannedTimestamp(fields, "dueAt")
                    ?? throw new OperationsValidationException("action.invalid-fields");
                var zone = RequireTimeZone(PlannedString(fields, "timeZone"));
                var party = OptionalIdentifier(
                    PlannedString(fields, "responsiblePartyId"), "responsiblePartyId");
                if (party is not null
                    && !context.Parties.Any(item =>
                        item.OrganizationId == org && item.PartyId == party))
                {
                    throw new OperationsValidationException("responsiblePartyId was not found.");
                }

                var id = OperationsIds.NewCommitment();
                context.Commitments.Add(new CommitmentEntity
                {
                    CommitmentId = id,
                    OrganizationId = org,
                    OperationId = operationId,
                    Kind = kind,
                    Title = "Rule commitment",
                    DueAt = Timestamp(dueAt),
                    ServiceWindowStart = null,
                    ServiceWindowEnd = null,
                    TimeZone = zone,
                    ResponsiblePartyId = party,
                    State = CommitmentStates.Promised,
                    CreatedAt = Timestamp(now),
                    UpdatedAt = Timestamp(now),
                    FulfilledAt = null,
                    CancelledAt = null,
                    CancellationReasonCode = null,
                });
                InsertTimeline(
                    context, org, operationId, "commitment", id,
                    "commitment.created", actor, "commitment.created",
                    new Dictionary<string, object?>
                    {
                        ["kind"] = kind,
                        ["state"] = CommitmentStates.Promised,
                    },
                    now);
                state.OperationId = operationId;
                state.TargetType = "commitment";
                state.TargetId = id;
                break;
            }
            case "commitment.change_due":
            case "commitment.fulfill":
            case "commitment.cancel":
            {
                var commitmentId = RequiredString(action.Target, "commitmentId");
                var current = context.Commitments.SingleOrDefault(item =>
                    item.OrganizationId == org && item.CommitmentId == commitmentId)
                    ?? throw new OperationsValidationException("target.missing");
                if (CommitmentStates.IsTerminal(current.State))
                {
                    throw new OperationsConflictException("terminal");
                }

                switch (action.Kind)
                {
                    case "commitment.change_due":
                    {
                        var dueAt = PlannedTimestamp(fields, "dueAt");
                        var (cleanDue, _, _) = NormalizeCommitmentDue(dueAt, null, null);
                        var zone = PlannedString(fields, "timeZone") is { } requestedZone
                            ? RequireTimeZone(requestedZone) : current.TimeZone;
                        current.DueAt = cleanDue is null ? null : Timestamp(cleanDue.Value);
                        current.TimeZone = zone;
                        current.UpdatedAt = Timestamp(now);
                        InsertTimeline(
                            context, org, current.OperationId, "commitment", commitmentId,
                            "commitment.due_changed", actor, "commitment.due_changed",
                            new Dictionary<string, object?> { ["changedFields"] = new[] { "dueAt" } },
                            now);
                        break;
                    }
                    case "commitment.fulfill":
                    {
                        var priorState = current.State;
                        current.State = CommitmentStates.Fulfilled;
                        current.FulfilledAt = Timestamp(now);
                        current.UpdatedAt = Timestamp(now);
                        InsertTimeline(
                            context, org, current.OperationId, "commitment", commitmentId,
                            "commitment.fulfilled", actor, "commitment.fulfilled",
                            new Dictionary<string, object?>
                            {
                                ["priorState"] = priorState,
                                ["state"] = CommitmentStates.Fulfilled,
                            },
                            now);
                        break;
                    }
                    default:
                    {
                        var priorState = current.State;
                        var reason = PlannedString(fields, "reasonCode");
                        current.State = CommitmentStates.Cancelled;
                        current.CancelledAt = Timestamp(now);
                        current.CancellationReasonCode = reason;
                        current.UpdatedAt = Timestamp(now);
                        InsertTimeline(
                            context, org, current.OperationId, "commitment", commitmentId,
                            "commitment.cancelled", actor, "commitment.cancelled",
                            new Dictionary<string, object?>
                            {
                                ["priorState"] = priorState,
                                ["state"] = CommitmentStates.Cancelled,
                            },
                            now);
                        break;
                    }
                }

                state.OperationId = current.OperationId;
                state.TargetType = "commitment";
                state.TargetId = commitmentId;
                break;
            }
        }
    }

    private void ApplyRuleActionEvent(
        OperationsDbContext context,
        string org,
        string ruleRunId,
        string ruleId,
        RuleRunActionRequest action,
        RuleActionState state,
        DateTimeOffset now)
    {
        var fields = action.Fields;
        var subjectType = RequiredString(fields, "subjectType");
        var subjectId = RequiredString(fields, "subjectId");
        RequireEventReference(subjectType, "subjectType");
        RequireEventReference(subjectId, "subjectId");
        var conditionKey = RequiredString(fields, "conditionKey");
        var attentionType = RequiredString(fields, "attentionType");
        var severity = RequiredString(fields, "severity");
        RequireEventReference(conditionKey, "conditionKey");
        RequireEventReference(attentionType, "attentionType");
        if (!RuleNotificationValues.IsValidSeverity(severity))
        {
            throw new OperationsValidationException("severity is invalid.");
        }

        var eventKey = $"notif:{conditionKey}:{subjectType}:{subjectId}";
        if (eventKey.Length > 256)
        {
            throw new OperationsValidationException("event key is too long.");
        }

        var payloadJson = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["conditionKey"] = conditionKey,
            ["attentionType"] = attentionType,
            ["severity"] = severity,
            ["ruleId"] = ruleId,
            ["ruleRunId"] = ruleRunId,
        }, OperationsJson.Options);
        var notificationEventId = InsertBusinessEvent(
            context, org, "notification.requested", subjectType, subjectId,
            BusinessEventSources.Internal, ruleRunId, eventKey, payloadJson, now);
        if (notificationEventId is not null)
        {
            QueueNotificationActions(
                context, org, ruleId, notificationEventId, eventKey,
                subjectType, subjectId, payloadJson, now);
        }

        state.TargetType = subjectType;
        state.TargetId = subjectId;
        state.OperationId = ResultString(action.Target, "operationId");
    }

    private static void QueueNotificationActions(
        OperationsDbContext context,
        string organizationId,
        string ruleId,
        string? businessEventId,
        string eventKey,
        string subjectType,
        string subjectId,
        string notificationPayloadJson,
        DateTimeOffset now)
    {
        var connections = context.IntegrationConnections
            .AsNoTracking()
            .Where(item => item.OrganizationId == organizationId && item.Status == "active")
            .OrderBy(item => item.ConnectionId)
            .ToList();
        foreach (var connection in connections)
        {
            var grant = context.IntegrationConnectionGrants
                .AsNoTracking()
                .Where(item =>
                    item.OrganizationId == organizationId
                    && item.ConnectionId == connection.ConnectionId
                    && item.GranteeType == IntegrationGranteeTypes.Rule
                    && item.GranteeId == ruleId
                    && item.Status == IntegrationGrantStatuses.Active)
                .ToList()
                .FirstOrDefault(item => OperationsInclude(item.OperationsJson, IntegrationActionOperations.NotificationDeliver));
            if (grant is null)
            {
                continue;
            }

            var idempotencyKey = $"notif:{eventKey}";
            if (idempotencyKey.Length > 200)
            {
                var hash = Convert.ToHexString(
                    System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(eventKey)))
                    .ToLowerInvariant();
                idempotencyKey = $"notif:{hash[..32]}";
            }

            if (context.IntegrationActionOutboxes.Any(item =>
                item.OrganizationId == organizationId && item.IdempotencyKey == idempotencyKey))
            {
                continue;
            }

            var actionId = OperationsIds.NewIntegrationAction();
            var targetJson = JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                ["subjectType"] = subjectType,
                ["subjectId"] = subjectId,
            }, OperationsJson.Options);
            context.IntegrationActionOutboxes.Add(new IntegrationActionOutboxEntity
            {
                OrganizationId = organizationId,
                ActionId = actionId,
                ConnectionId = connection.ConnectionId,
                Operation = IntegrationActionOperations.NotificationDeliver,
                RuleId = ruleId,
                SourceEventId = businessEventId,
                SourceType = "business_event",
                SourceId = subjectId,
                TargetJson = targetJson,
                RequestJson = notificationPayloadJson,
                IdempotencyKey = idempotencyKey,
                Status = IntegrationActionStatuses.Pending,
                Attempts = 0,
                TimeoutSeconds = 15,
                LeaseOwner = null,
                LeaseExpiresAt = null,
                NextAttemptAt = Timestamp(now),
                LastErrorCode = null,
                LastError = null,
                ExternalId = null,
                ExternalFreshnessAt = null,
                ResponseJson = null,
                ExceptionWorkItemId = null,
                CreatedAt = Timestamp(now),
                UpdatedAt = Timestamp(now),
                CompletedAt = null,
            });
        }
    }

    private static bool OperationsInclude(string operationsJson, string operation)
    {
        try
        {
            var values = JsonSerializer.Deserialize<string[]>(operationsJson, OperationsJson.Options);
            return values is not null && values.Contains(operation, StringComparer.Ordinal);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static void ApplyRuleActionWorkflow(
        OperationsDbContext context,
        string org,
        string ruleRunId,
        string identityId,
        RuleRunActionRequest action,
        RuleActionState state,
        DateTimeOffset now)
    {
        var fields = action.Fields;
        var projectId = RequiredString(action.Target, "projectId");
        var workflowId = RequiredString(fields, "workflowId");
        var workflowVersion = RequiredString(fields, "workflowVersion");
        var inputsJson = action.Inputs.ValueKind == JsonValueKind.Object
            ? action.Inputs.GetRawText() : "{}";
        var requestKey = $"rule:{ruleRunId}:{action.Index}";
        var existing = context.OperationsOutboxes
            .AsNoTracking()
            .SingleOrDefault(item => item.OrganizationId == org && item.RequestKey == requestKey);
        string outboxId;
        if (existing is not null)
        {
            outboxId = existing.OutboxId;
        }
        else
        {
            outboxId = OperationsIds.NewOutboxRequest();
            context.OperationsOutboxes.Add(new OperationsOutboxEntity
            {
                OrganizationId = org,
                OutboxId = outboxId,
                SourceType = "operation",
                SourceId = ruleRunId,
                OperationId = OptionalIdentifier(PlannedString(action.Target, "operationId"), "operationId"),
                WorkItemId = OptionalIdentifier(PlannedString(action.Target, "workItemId"), "workItemId"),
                ProjectId = projectId,
                WorkflowId = workflowId,
                WorkflowVersion = workflowVersion,
                InputsJson = inputsJson,
                Provider = null,
                Model = null,
                ConnectionsJson = null,
                RequestKey = requestKey,
                ActorType = "service",
                ActorId = identityId,
                ActorName = identityId,
                ActorUserId = null,
                ActorServiceIdentityId = identityId,
                ActorAgentId = null,
                ActorScopesJson = "[\"read\",\"run\"]",
                Status = OperationsOutboxStatuses.Pending,
                Attempts = 0,
                LeaseOwner = null,
                LeaseExpiresAt = null,
                NextAttemptAt = Timestamp(now),
                LastError = null,
                RunId = null,
                CreatedAt = Timestamp(now),
                UpdatedAt = Timestamp(now),
                DispatchedAt = null,
            });
        }

        state.ProjectId = projectId;
        state.OutboxId = outboxId;
        state.TargetType = "outbox";
        state.TargetId = outboxId;
    }

    private static void ApplyRuleActionReservation(
        OperationsDbContext context,
        string org,
        OperationsActor actor,
        RuleRunActionRequest action,
        RuleActionState state,
        DateTimeOffset now)
    {
        var resourceId = RequiredString(action.Target, "resourceId");
        var startAt = PlannedTimestamp(action.Fields, "startAt")
            ?? throw new OperationsValidationException("action.invalid-fields");
        var endAt = PlannedTimestamp(action.Fields, "endAt")
            ?? throw new OperationsValidationException("action.invalid-fields");
        var quantity = PlannedInteger(action.Fields, "quantity", 1, 1, 100000);
        var holdMinutes = PlannedInteger(action.Fields, "holdMinutes", 15, 1, 10080);
        var operationId = OptionalIdentifier(
            PlannedString(action.Target, "operationId"), "operationId");
        var commitmentId = OptionalIdentifier(
            PlannedString(action.Target, "commitmentId"), "commitmentId");
        var workItemId = OptionalIdentifier(
            PlannedString(action.Target, "workItemId"), "workItemId");
        var nowUtc = now.ToUniversalTime();
        if (startAt >= endAt)
        {
            throw new OperationsValidationException("Reservation end must be after start.");
        }

        if (endAt - startAt > TimeSpan.FromDays(366))
        {
            throw new OperationsValidationException("A reservation must not exceed 366 days.");
        }

        if (operationId is not null
            && !context.Operations.Any(item => item.OrganizationId == org && item.OperationId == operationId))
        {
            throw new OperationsNotFoundException("operation", operationId);
        }

        if (commitmentId is not null
            && !context.Commitments.Any(item => item.OrganizationId == org && item.CommitmentId == commitmentId))
        {
            throw new OperationsNotFoundException("commitment", commitmentId);
        }

        if (workItemId is not null
            && !context.WorkItems.Any(item => item.OrganizationId == org && item.WorkItemId == workItemId))
        {
            throw new OperationsNotFoundException("work_item", workItemId);
        }

        var resource = context.Resources.AsNoTracking().SingleOrDefault(item =>
            item.OrganizationId == org && item.ResourceId == resourceId)
            ?? throw new OperationsNotFoundException("resource", resourceId);
        if (resource.Status != OperationsResourceStatuses.Active)
        {
            throw new OperationsValidationException(
                $"Resource '{resourceId}' is disabled and cannot be reserved.");
        }

        if (quantity < 1 || quantity > resource.Capacity)
        {
            throw new OperationsValidationException(
                $"quantity must be between 1 and the capacity of resource '{resourceId}'.");
        }

        var blockedStart = startAt.ToUniversalTime().AddSeconds(-resource.SetupBufferSeconds);
        var blockedEnd = endAt.ToUniversalTime().AddSeconds(resource.TeardownBufferSeconds);
        var competing = context.Reservations
            .AsNoTracking()
            .Where(item =>
                item.OrganizationId == org
                && item.ResourceId == resourceId
                && (item.Status == OperationsReservationStatuses.Held
                    || item.Status == OperationsReservationStatuses.Confirmed)
                && string.Compare(item.BlockedStartAt, Timestamp(blockedEnd)) < 0
                && string.Compare(item.BlockedEndAt, Timestamp(blockedStart)) > 0)
            .ToList();
        if (competing.Sum(item => item.Quantity) + quantity > resource.Capacity)
        {
            throw new OperationsReservationConflictException(
                resourceId, competing.Select(item => item.ReservationId!).ToArray());
        }

        var setId = OperationsIds.NewReservationSet();
        var holdExpiresAt = nowUtc.AddMinutes(holdMinutes);
        var reservedId = OperationsIds.NewReservation();
        context.ReservationSets.Add(new ReservationSetEntity
        {
            ReservationSetId = setId,
            OrganizationId = org,
            Status = OperationsReservationStatuses.Held,
            Version = 1,
            OperationId = operationId,
            CommitmentId = commitmentId,
            WorkItemId = workItemId,
            HoldExpiresAt = Timestamp(holdExpiresAt),
            CreatedAt = Timestamp(nowUtc),
            UpdatedAt = Timestamp(nowUtc),
            CancelledAt = null,
            FulfilledAt = null,
            NoShowAt = null,
        });
        context.Reservations.Add(new ReservationEntity
        {
            ReservationId = reservedId,
            OrganizationId = org,
            ReservationSetId = setId,
            ResourceId = resourceId,
            ResourceTypeId = resource.ResourceTypeId,
            OperationId = operationId,
            CommitmentId = commitmentId,
            WorkItemId = workItemId,
            Quantity = quantity,
            StartAt = Timestamp(startAt.ToUniversalTime()),
            EndAt = Timestamp(endAt.ToUniversalTime()),
            BlockedStartAt = Timestamp(blockedStart),
            BlockedEndAt = Timestamp(blockedEnd),
            Status = OperationsReservationStatuses.Held,
            Version = 1,
            HoldExpiresAt = Timestamp(holdExpiresAt),
            SetupBufferSeconds = resource.SetupBufferSeconds,
            TeardownBufferSeconds = resource.TeardownBufferSeconds,
            MinGapSeconds = resource.MinGapSeconds,
            CreatedAt = Timestamp(nowUtc),
            UpdatedAt = Timestamp(nowUtc),
        });
        InsertTimeline(
            context, org, operationId, "reservation", setId,
            "reservation.created", actor, "reservation.created",
            new Dictionary<string, object?>
            {
                ["reservationSetId"] = setId,
                ["reservationId"] = reservedId,
                ["resourceId"] = resourceId,
                ["status"] = OperationsReservationStatuses.Held,
            },
            nowUtc);
        state.ReservationSetId = setId;
        state.OperationId = operationId;
        state.WorkItemId = workItemId;
        state.TargetType = "reservation";
        state.TargetId = setId;
    }

    private static void ApplyRuleActionReport(
        OperationsDbContext context,
        string org,
        string ruleRunId,
        string ruleId,
        RuleRunActionRequest action,
        RuleActionState state,
        DateTimeOffset now)
    {
        var fields = action.Fields;
        var projectId = PlannedString(action.Target, "projectId");
        var reportKey = RequireReportField(fields, "reportKey");
        var definitionVersion = RequireReportInteger(fields, "definitionVersion");
        var templateKey = RequireReportField(fields, "templateKey");
        var templateVersion = RequireReportInteger(fields, "templateVersion");
        var format = RequireReportField(fields, "format");
        if (format is not ("xlsx" or "docx" or "pdf"))
        {
            throw new OperationsValidationException("report.format.invalid");
        }

        var timeZone = PlannedString(fields, "timeZone");
        var locale = PlannedString(fields, "locale");
        var parameters = new Dictionary<string, string?>(StringComparer.Ordinal);
        if (action.Inputs.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in action.Inputs.EnumerateObject())
            {
                parameters[property.Name] = property.Value.ValueKind switch
                {
                    JsonValueKind.String => property.Value.GetString(),
                    JsonValueKind.Number => property.Value.GetRawText(),
                    JsonValueKind.True => "true",
                    JsonValueKind.False => "false",
                    _ => throw new OperationsValidationException(
                        "actions[].inputs must contain scalar literals for report.generate."),
                };
            }
        }

        var run = context.RuleRuns.AsNoTracking().SingleOrDefault(item =>
            item.OrganizationId == org && item.RuleRunId == ruleRunId && item.RuleId == ruleId)
            ?? throw new OperationsValidationException("rule.missing");
        var ruleVersion = run.RuleVersion;
        var versionRow = context.RuleVersions.AsNoTracking().SingleOrDefault(item =>
            item.OrganizationId == org && item.RuleId == ruleId && item.Version == ruleVersion);
        var authorityUserId = versionRow?.ReportingAuthorityUserId;
        if (string.IsNullOrWhiteSpace(authorityUserId)
            || authorityUserId.StartsWith("svc_", StringComparison.Ordinal)
            || authorityUserId.StartsWith("agent_", StringComparison.Ordinal))
        {
            throw new OperationsValidationException(
                "The report rule has no active human reporting authority.",
                "report.generation.forbidden");
        }

        var triggeredAt = ResolveReportTriggeredAt(context, org, ruleRunId, now);
        var requestKey = $"rule:{ruleRunId}:{action.Index}";
        var existing = context.OperationsReportOutboxes.AsNoTracking().SingleOrDefault(item =>
            item.OrganizationId == org && item.RequestKey == requestKey);
        string outboxId;
        if (existing is not null)
        {
            outboxId = existing.OutboxId;
        }
        else
        {
            outboxId = OperationsIds.NewReportOutbox();
            context.OperationsReportOutboxes.Add(new OperationsReportOutboxEntity
            {
                OrganizationId = org,
                OutboxId = outboxId,
                RuleRunId = ruleRunId,
                RuleId = ruleId,
                RuleVersion = ruleVersion,
                ActionIndex = action.Index,
                RequestKey = requestKey,
                ProjectId = projectId,
                ReportKey = reportKey,
                DefinitionVersion = definitionVersion,
                TemplateKey = templateKey,
                TemplateVersion = templateVersion,
                Format = format,
                ParametersJson = JsonSerializer.Serialize(parameters, OperationsJson.Options),
                TimeZone = timeZone,
                Locale = locale,
                TriggeredAt = Timestamp(triggeredAt),
                AuthorityUserId = authorityUserId,
                Status = OperationsOutboxStatuses.Pending,
                Attempts = 0,
                LeaseOwner = null,
                LeaseExpiresAt = null,
                NextAttemptAt = Timestamp(now),
                LastErrorCode = null,
                GenerationId = null,
                CreatedAt = Timestamp(now),
                UpdatedAt = Timestamp(now),
                DispatchedAt = null,
            });
        }

        state.ProjectId = projectId;
        state.OutboxId = outboxId;
        state.TargetType = "report_outbox";
        state.TargetId = outboxId;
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
