using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using CronusFlow.Data;

namespace CronusFlow.Operations.Data;

internal sealed partial class RulesRepository
{
    private static RuleRunActionRecord ToAction(RuleRunActionEntity row) =>
        new(
            row.RuleRunActionId!,
            row.RuleRunId,
            row.ActionIndex,
            row.ActionKind,
            row.Status,
            row.TargetType,
            row.TargetId,
            row.ResultCode,
            row.ResultJson,
            ParseTimestamp(row.CreatedAt),
            ParseTimestamp(row.UpdatedAt));

    private static RuleRunRecord ToRuleRun(RuleRunEntity row, IReadOnlyList<RuleRunActionRecord> actions) =>
        new(
            row.RuleRunId!,
            row.OrganizationId,
            row.RuleId,
            row.RuleVersion,
            row.TriggerId,
            row.EventId,
            row.EventSequence,
            row.TriggerOrEventKey,
            ParseTimestamp(row.StateReadAt),
            row.Status,
            row.Outcome,
            row.ActionResultsJson,
            row.AttemptCount,
            row.FailureCode,
            row.AutomationIdentityId,
            row.ClaimOwner,
            row.LeaseToken,
            ParseTimestampOrNull(row.LeaseExpiresAt),
            row.ExceptionWorkItemId,
            ParseTimestamp(row.CreatedAt),
            ParseTimestamp(row.UpdatedAt),
            actions);

    private static IReadOnlyList<RuleRunActionRecord> ReadRuleRunActions(
        OperationsDbContext context,
        string organizationId,
        string ruleRunId) =>
        context.RuleRunActions.AsNoTracking()
            .Where(item => item.OrganizationId == organizationId && item.RuleRunId == ruleRunId)
            .OrderBy(item => item.ActionIndex)
            .ToList()
            .Select(ToAction)
            .ToArray();

    private static RuleRunRecord? ReadRuleRunForOrganization(
        OperationsDbContext context,
        string organizationId,
        string ruleRunId,
        bool includeActions)
    {
        var row = context.RuleRuns.AsNoTracking().SingleOrDefault(item =>
            item.OrganizationId == organizationId && item.RuleRunId == ruleRunId);
        return row is null
            ? null
            : ToRuleRun(row, includeActions
                ? ReadRuleRunActions(context, organizationId, ruleRunId)
                : []);
    }

    private static RuleRunRecord? ReadRuleRunById(
        OperationsDbContext context,
        string ruleRunId,
        bool includeActions)
    {
        var row = context.RuleRuns.AsNoTracking().SingleOrDefault(item => item.RuleRunId == ruleRunId);
        return row is null
            ? null
            : ToRuleRun(row, includeActions
                ? ReadRuleRunActions(context, row.OrganizationId, ruleRunId)
                : []);
    }

    private static RuleRunRecord? ReadRuleRunByKey(
        OperationsDbContext context,
        string organizationId,
        string ruleId,
        int ruleVersion,
        string triggerOrEventKey)
    {
        var row = context.RuleRuns.AsNoTracking().SingleOrDefault(item =>
            item.OrganizationId == organizationId && item.RuleId == ruleId
            && item.RuleVersion == ruleVersion && item.TriggerOrEventKey == triggerOrEventKey);
        return row is null ? null : ToRuleRun(row, []);
    }

    public RuleRunRecord? GetRuleRun(string organizationId, string ruleRunId)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(ruleRunId, "ruleRunId");
        using var context = CreateContext(organizationId);
        return ReadRuleRunForOrganization(context, organizationId, ruleRunId, includeActions: true);
    }

    public IReadOnlyList<RuleRunRecord> ListRuleRuns(
        string organizationId,
        string? ruleId = null,
        string? status = null,
        int limit = 50)
    {
        RequireOrganization(organizationId);
        if (ruleId is not null)
        {
            RequireIdentifier(ruleId, "ruleId");
        }

        if (status is not null && !RuleRunStatuses.IsValid(status))
        {
            throw new OperationsValidationException(
                "status must be pending, running, succeeded, not_matched or failed.");
        }

        var bounded = Math.Clamp(limit, 1, 200);
        using var context = CreateContext(organizationId);
        var query = context.RuleRuns.AsNoTracking()
            .Where(item => item.OrganizationId == organizationId);
        if (ruleId is not null) query = query.Where(item => item.RuleId == ruleId);
        if (status is not null) query = query.Where(item => item.Status == status);
        var rows = query.OrderByDescending(item => item.CreatedAt)
            .ThenByDescending(item => item.RuleRunId)
            .Take(bounded)
            .ToList();
        return rows.Select(row => ToRuleRun(
            row, ReadRuleRunActions(context, organizationId, row.RuleRunId!))).ToArray();
    }

    public RuleRunRecord? CompleteRuleRun(
        string organizationId,
        string ruleRunId,
        string leaseToken,
        string status,
        string? outcome,
        string? failureCode,
        string? exceptionWorkItemId,
        IReadOnlyList<RuleRunActionOutcomeRecord> actions,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(ruleRunId, "ruleRunId");
        RequireIdentifier(leaseToken, "leaseToken");
        if (status is not (RuleRunStatuses.Succeeded or RuleRunStatuses.NotMatched or RuleRunStatuses.Failed))
        {
            throw new OperationsValidationException(
                "A completed rule run must be succeeded, not_matched or failed.");
        }

        ArgumentNullException.ThrowIfNull(actions);
        lock (_gate)
        {
            using var context = CreateContext(organizationId);
            using var tx = context.Database.BeginTransaction();
            var current = ReadRuleRunForOrganization(context, organizationId, ruleRunId, false);
            if (current is null
                || current.Status != RuleRunStatuses.Running
                || !string.Equals(current.LeaseToken, leaseToken, StringComparison.Ordinal)
                || current.LeaseExpiresAt is null
                || current.LeaseExpiresAt <= now)
            {
                return null;
            }

            context.RuleRunActions.RemoveRange(context.RuleRunActions.Where(item =>
                item.OrganizationId == organizationId && item.RuleRunId == ruleRunId));
            var summaries = new List<Dictionary<string, object?>>();
            foreach (var action in actions)
            {
                context.RuleRunActions.Add(new RuleRunActionEntity
                {
                    RuleRunActionId = OperationsIds.NewRuleRunAction(),
                    OrganizationId = organizationId,
                    RuleRunId = ruleRunId,
                    ActionIndex = action.Index,
                    ActionKind = action.ActionKind,
                    Status = action.Status,
                    TargetType = action.TargetType,
                    TargetId = action.TargetId,
                    ResultCode = action.ResultCode,
                    ResultJson = action.ResultJson,
                    CreatedAt = Timestamp(now),
                    UpdatedAt = Timestamp(now),
                });
                summaries.Add(new Dictionary<string, object?>
                {
                    ["index"] = action.Index,
                    ["actionKind"] = action.ActionKind,
                    ["status"] = action.Status,
                    ["targetType"] = action.TargetType,
                    ["targetId"] = action.TargetId,
                    ["resultCode"] = action.ResultCode,
                });
            }

            var entity = context.RuleRuns.Single(item =>
                item.OrganizationId == organizationId && item.RuleRunId == ruleRunId);
            entity.Status = status;
            entity.Outcome = outcome;
            entity.FailureCode = failureCode;
            entity.ActionResultsJson = JsonSerializer.Serialize(summaries, OperationsJson.Options);
            entity.StateReadAt = Timestamp(now);
            if (exceptionWorkItemId is not null)
            {
                entity.ExceptionWorkItemId = exceptionWorkItemId;
            }

            entity.ClaimOwner = null;
            entity.LeaseToken = null;
            entity.LeaseExpiresAt = null;
            entity.UpdatedAt = Timestamp(now);
            context.SaveChanges();
            var completed = ReadRuleRunForOrganization(context, organizationId, ruleRunId, true);
            tx.Commit();
            return completed;
        }
    }

    public RuleRunRecord? RetryRuleRun(string organizationId, string ruleRunId, DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(ruleRunId, "ruleRunId");
        lock (_gate)
        {
            using var context = CreateContext(organizationId);
            var entity = context.RuleRuns.SingleOrDefault(item =>
                item.OrganizationId == organizationId && item.RuleRunId == ruleRunId
                && item.Status == RuleRunStatuses.Failed
                && (item.EventId != null || item.TriggerId == null));
            if (entity is null)
            {
                return null;
            }

            entity.Status = RuleRunStatuses.Pending;
            entity.Outcome = null;
            entity.FailureCode = null;
            entity.ClaimOwner = null;
            entity.LeaseToken = Guid.NewGuid().ToString("N");
            entity.LeaseExpiresAt = null;
            entity.UpdatedAt = Timestamp(now);
            context.SaveChanges();
            return ReadRuleRunForOrganization(context, organizationId, ruleRunId, true);
        }
    }

    public bool SetRuleRunExceptionWorkItem(
        string organizationId,
        string ruleRunId,
        string workItemId,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(ruleRunId, "ruleRunId");
        RequireIdentifier(workItemId, "workItemId");
        lock (_gate)
        {
            using var context = CreateContext(organizationId);
            var entity = context.RuleRuns.SingleOrDefault(item =>
                item.OrganizationId == organizationId && item.RuleRunId == ruleRunId
                && item.ExceptionWorkItemId == null);
            if (entity is null)
            {
                return false;
            }

            entity.ExceptionWorkItemId = workItemId;
            entity.UpdatedAt = Timestamp(now);
            context.SaveChanges();
            return true;
        }
    }

    public string? FindRecordOperationId(string organizationId, string recordId)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(recordId, "recordId");
        using var context = CreateContext(organizationId);
        return context.Records.AsNoTracking()
            .Where(item => item.OrganizationId == organizationId && item.RecordId == recordId)
            .Select(item => item.OperationId)
            .SingleOrDefault();
    }

    public string? FindCommitmentOperationId(string organizationId, string commitmentId)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(commitmentId, "commitmentId");
        using var context = CreateContext(organizationId);
        return context.Commitments.AsNoTracking()
            .Where(item => item.OrganizationId == organizationId && item.CommitmentId == commitmentId)
            .Select(item => item.OperationId)
            .SingleOrDefault();
    }

    public AutomationIdentityDesignationRecord? GetAutomationIdentityDesignation(string organizationId)
    {
        RequireOrganization(organizationId);
        using var context = CreateContext(organizationId);
        var row = context.AutomationIdentityDesignations.AsNoTracking().SingleOrDefault(item =>
            item.OrganizationId == organizationId);
        return row is null
            ? null
            : new AutomationIdentityDesignationRecord(
                row.OrganizationId,
                row.ServiceIdentityId,
                row.DesignatedByUserId,
                ParseTimestamp(row.DesignatedAt),
                ParseTimestamp(row.UpdatedAt));
    }

    public AutomationIdentityDesignationRecord SetAutomationIdentityDesignation(
        string organizationId,
        string serviceIdentityId,
        string? designatedByUserId,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(serviceIdentityId, "serviceIdentityId");
        lock (_gate)
        {
            using var context = CreateContext(organizationId);
            var existing = context.AutomationIdentityDesignations.SingleOrDefault(item =>
                item.OrganizationId == organizationId);
            var designatedAt = existing?.DesignatedAt ?? Timestamp(now);
            if (existing is null)
            {
                context.AutomationIdentityDesignations.Add(new AutomationIdentityDesignationEntity
                {
                    OrganizationId = organizationId,
                    ServiceIdentityId = serviceIdentityId,
                    DesignatedByUserId = designatedByUserId,
                    DesignatedAt = designatedAt,
                    UpdatedAt = Timestamp(now),
                });
            }
            else
            {
                existing.ServiceIdentityId = serviceIdentityId;
                existing.DesignatedByUserId = designatedByUserId;
                existing.UpdatedAt = Timestamp(now);
            }

            context.SaveChanges();
            return new AutomationIdentityDesignationRecord(
                organizationId, serviceIdentityId, designatedByUserId,
                ParseTimestamp(designatedAt), now);
        }
    }

    public bool ClearAutomationIdentityDesignation(string organizationId)
    {
        RequireOrganization(organizationId);
        lock (_gate)
        {
            using var context = CreateContext(organizationId);
            var entity = context.AutomationIdentityDesignations.SingleOrDefault(item =>
                item.OrganizationId == organizationId);
            if (entity is null)
            {
                return false;
            }

            context.AutomationIdentityDesignations.Remove(entity);
            context.SaveChanges();
            return true;
        }
    }

    public void RollbackAutomationIdentityDesignation(
        string organizationId,
        AutomationIdentityDesignationRecord? previous)
    {
        RequireOrganization(organizationId);
        lock (_gate)
        {
            using var context = CreateContext(organizationId);
            var existing = context.AutomationIdentityDesignations.SingleOrDefault(item =>
                item.OrganizationId == organizationId);
            if (previous is null)
            {
                if (existing is not null)
                {
                    context.AutomationIdentityDesignations.Remove(existing);
                }
            }
            else if (existing is null)
            {
                context.AutomationIdentityDesignations.Add(new AutomationIdentityDesignationEntity
                {
                    OrganizationId = organizationId,
                    ServiceIdentityId = previous.ServiceIdentityId,
                    DesignatedByUserId = previous.DesignatedByUserId,
                    DesignatedAt = Timestamp(previous.DesignatedAt),
                    UpdatedAt = Timestamp(previous.UpdatedAt),
                });
            }
            else
            {
                existing.ServiceIdentityId = previous.ServiceIdentityId;
                existing.DesignatedByUserId = previous.DesignatedByUserId;
                existing.DesignatedAt = Timestamp(previous.DesignatedAt);
                existing.UpdatedAt = Timestamp(previous.UpdatedAt);
            }

            context.SaveChanges();
        }
    }

    public RuleNotificationEmitResult EmitRuleNotificationEvent(
        string organizationId,
        string subjectType,
        string subjectId,
        string conditionKey,
        string attentionType,
        string severity,
        string ruleId,
        string ruleRunId,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireEventReference(subjectType, "subjectType");
        RequireEventReference(subjectId, "subjectId");
        RequireEventReference(conditionKey, "conditionKey");
        RequireEventReference(attentionType, "attentionType");
        if (!RuleNotificationValues.IsValidSeverity(severity))
        {
            throw new OperationsValidationException("severity must be low, normal, high or urgent.");
        }

        RequireIdentifier(ruleId, "ruleId");
        RequireIdentifier(ruleRunId, "ruleRunId");
        var eventKey = $"notif:{conditionKey}:{subjectType}:{subjectId}";
        if (eventKey.Length > 256)
        {
            throw new OperationsValidationException("The notification event key is too long.");
        }

        var payloadJson = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["conditionKey"] = conditionKey,
            ["attentionType"] = attentionType,
            ["severity"] = severity,
            ["ruleId"] = ruleId,
            ["ruleRunId"] = ruleRunId,
        }, OperationsJson.Options);
        lock (_gate)
        {
            using var context = CreateContext(organizationId);
            using var tx = context.Database.BeginTransaction();
            var eventId = InsertBusinessEvent(
                context, organizationId, "notification.requested", subjectType, subjectId,
                BusinessEventSources.Internal, ruleRunId, eventKey, payloadJson, now);
            tx.Commit();
            return new RuleNotificationEmitResult(eventId, eventId is not null);
        }
    }

    public OutboxRunRequestCreateResult? CreateRuleRunRequest(
        string organizationId,
        string ruleRunId,
        int actionIndex,
        string projectId,
        string workflowId,
        string workflowVersion,
        string inputsJson,
        string serviceIdentityId,
        string? operationId,
        string? workItemId,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(ruleRunId, "ruleRunId");
        var project = RequireRunToken(projectId, "projectId");
        var workflow = RequireRunToken(workflowId, "workflowId");
        var version = RequireRunToken(workflowVersion, "workflowVersion");
        var inputs = NormalizeRunJson(inputsJson, "inputs", allowNull: false)!;
        RequireIdentifier(serviceIdentityId, "serviceIdentityId");
        var op = OptionalIdentifier(operationId, "operationId");
        var work = OptionalIdentifier(workItemId, "workItemId");
        var requestKey = $"rule:{ruleRunId}:{actionIndex}";
        var outboxId = OperationsIds.NewOutboxRequest();
        lock (_gate)
        {
            using var context = OperationsModuleDatabase.CreateDbContext(_databasePath);
            context.UseScope(DataScope.ForOrganizationProject(organizationId, project));
            using var tx = context.Database.BeginTransaction();
            if (!context.RuleRuns.Any(item =>
                    item.OrganizationId == organizationId && item.RuleRunId == ruleRunId))
            {
                return null;
            }

            var existing = context.OperationsOutboxes.AsNoTracking().SingleOrDefault(item =>
                item.OrganizationId == organizationId && item.RequestKey == requestKey);
            if (existing is not null)
            {
                tx.Commit();
                return new OutboxRunRequestCreateResult(ToOutbox(existing), false, null, null);
            }

            var row = new OperationsOutboxEntity
            {
                OrganizationId = organizationId,
                OutboxId = outboxId,
                SourceType = "operation",
                SourceId = ruleRunId,
                OperationId = op,
                WorkItemId = work,
                ProjectId = project,
                WorkflowId = workflow,
                WorkflowVersion = version,
                InputsJson = inputs,
                RequestKey = requestKey,
                ActorType = "service",
                ActorId = serviceIdentityId,
                ActorName = serviceIdentityId,
                ActorServiceIdentityId = serviceIdentityId,
                ActorScopesJson = "[\"read\",\"run\"]",
                Status = OperationsOutboxStatuses.Pending,
                Attempts = 0,
                NextAttemptAt = Timestamp(now),
                CreatedAt = Timestamp(now),
                UpdatedAt = Timestamp(now),
            };
            context.OperationsOutboxes.Add(row);
            context.SaveChanges();
            tx.Commit();
            return new OutboxRunRequestCreateResult(ToOutbox(row), true, null, null);
        }
    }

    private static OutboxRunRequestRecord ToOutbox(OperationsOutboxEntity row) =>
        new(
            row.OrganizationId,
            row.OutboxId,
            row.SourceType,
            row.SourceId,
            row.OperationId,
            row.WorkItemId,
            row.ProjectId,
            row.WorkflowId,
            row.WorkflowVersion,
            row.InputsJson,
            row.Provider,
            row.Model,
            row.ConnectionsJson,
            row.RequestKey,
            row.ActorType,
            row.ActorId,
            row.ActorName,
            row.ActorUserId,
            row.ActorServiceIdentityId,
            row.ActorAgentId,
            row.ActorScopesJson,
            row.Status,
            row.Attempts,
            row.LeaseOwner,
            ParseTimestampOrNull(row.LeaseExpiresAt),
            ParseTimestamp(row.NextAttemptAt),
            row.LastError,
            row.RunId,
            ParseTimestamp(row.CreatedAt),
            ParseTimestamp(row.UpdatedAt),
            ParseTimestampOrNull(row.DispatchedAt));

    public int EnqueueEventRuleRuns(DateTimeOffset now, int maxEventsPerOrganization = 200)
    {
        var limit = Math.Clamp(maxEventsPerOrganization, 1, 1000);
        var enqueued = 0;
        lock (_gate)
        {
            using var context = CreateContext(trusted: true);
            using var tx = context.Database.BeginTransaction();
            var organizations = context.BusinessEvents.AsNoTracking()
                .Select(item => item.OrganizationId).Distinct().OrderBy(item => item).ToList();
            foreach (var organizationId in organizations)
            {
                var cursor = context.RuleEventCursors.AsNoTracking()
                    .SingleOrDefault(item => item.OrganizationId == organizationId);
                var lastSequence = cursor?.LastSequence ?? 0;
                var events = context.BusinessEvents.AsNoTracking()
                    .Where(item => item.OrganizationId == organizationId && item.Sequence > lastSequence)
                    .OrderBy(item => item.Sequence)
                    .Take(limit)
                    .ToList();
                if (events.Count == 0)
                {
                    continue;
                }

                var rules = LoadEnabledEventRules(context, organizationId);
                foreach (var businessEvent in events)
                {
                    var eventRecord = ToBusinessEvent(businessEvent);
                    foreach (var rule in rules)
                    {
                        if (!RuleEventFilterMatches(rule.TriggerDefinition, eventRecord))
                        {
                            continue;
                        }

                        var exists = context.RuleRuns.Any(item =>
                            item.OrganizationId == organizationId
                            && item.RuleId == rule.RuleId
                            && item.RuleVersion == rule.Version
                            && item.TriggerOrEventKey == businessEvent.EventKey);
                        if (exists)
                        {
                            continue;
                        }

                        context.RuleRuns.Add(new RuleRunEntity
                        {
                            RuleRunId = OperationsIds.NewRuleRun(),
                            OrganizationId = organizationId,
                            RuleId = rule.RuleId,
                            RuleVersion = rule.Version,
                            TriggerId = rule.TriggerId,
                            EventId = businessEvent.EventId,
                            EventSequence = businessEvent.Sequence,
                            TriggerOrEventKey = businessEvent.EventKey,
                            StateReadAt = Timestamp(now),
                            Status = RuleRunStatuses.Pending,
                            ActionResultsJson = "[]",
                            AttemptCount = 0,
                            AutomationIdentityId = rule.AutomationIdentityId,
                            CreatedAt = Timestamp(now),
                            UpdatedAt = Timestamp(now),
                        });
                        enqueued++;
                    }
                }

                var nextSequence = events[^1].Sequence ?? 0;
                if (cursor is null)
                {
                    context.RuleEventCursors.Add(new RuleEventCursorEntity
                    {
                        OrganizationId = organizationId,
                        LastSequence = nextSequence,
                        UpdatedAt = Timestamp(now),
                    });
                }
                else
                {
                    context.RuleEventCursors.Attach(cursor);
                    cursor.LastSequence = nextSequence;
                    cursor.UpdatedAt = Timestamp(now);
                }

                context.SaveChanges();
            }

            tx.Commit();
        }

        return enqueued;
    }

    public int RecoverExpiredRuleRuns(DateTimeOffset now)
    {
        lock (_gate)
        {
            using var context = CreateContext(trusted: true);
            using var tx = context.Database.BeginTransaction();
            var nowText = Timestamp(now);
            var rows = context.RuleRuns
                .Where(item => item.Status == RuleRunStatuses.Running
                    && (item.EventId != null || item.TriggerId == null)
                    && item.LeaseExpiresAt != null
                    && string.Compare(item.LeaseExpiresAt, nowText) <= 0)
                .ToList();
            foreach (var row in rows)
            {
                row.Status = RuleRunStatuses.Pending;
                row.ClaimOwner = null;
                row.LeaseToken = Guid.NewGuid().ToString("N");
                row.LeaseExpiresAt = null;
                row.UpdatedAt = nowText;
            }

            context.SaveChanges();
            tx.Commit();
            return rows.Count;
        }
    }

    public IReadOnlyList<RuleRunRecord> ClaimPendingRuleRuns(
        string leaseOwner,
        DateTimeOffset leaseExpiresAt,
        DateTimeOffset now,
        int limit = 20)
    {
        RequireIdentifier(leaseOwner, "leaseOwner");
        var bounded = Math.Clamp(limit, 1, 100);
        lock (_gate)
        {
            using var context = CreateContext(trusted: true);
            using var tx = context.Database.BeginTransaction();
            var rows = context.RuleRuns
                .Where(item => item.Status == RuleRunStatuses.Pending
                    && (item.EventId != null || item.TriggerId == null))
                .OrderBy(item => item.CreatedAt).ThenBy(item => item.RuleRunId)
                .Take(bounded)
                .ToList();
            var claimed = new List<RuleRunRecord>();
            foreach (var row in rows)
            {
                row.Status = RuleRunStatuses.Running;
                row.ClaimOwner = leaseOwner;
                row.LeaseToken = Guid.NewGuid().ToString("N");
                row.LeaseExpiresAt = Timestamp(leaseExpiresAt);
                row.AttemptCount += 1;
                row.UpdatedAt = Timestamp(now);
                context.SaveChanges();
                var record = ReadRuleRunById(context, row.RuleRunId!, false);
                if (record is not null)
                {
                    claimed.Add(record);
                }
            }

            tx.Commit();
            return claimed;
        }
    }

    private static List<EnabledEventRule> LoadEnabledEventRules(
        OperationsDbContext context,
        string organizationId)
    {
        var query =
            from r in context.Rules.AsNoTracking()
            from v in context.RuleVersions.AsNoTracking()
            from t in context.Triggers.AsNoTracking()
            where r.OrganizationId == organizationId && r.Status == RuleStates.Enabled
                && v.OrganizationId == r.OrganizationId
                && v.RuleId == r.RuleId
                && v.Version == r.CurrentVersion
                && t.OrganizationId == r.OrganizationId
                && t.RuleId == r.RuleId
                && t.RuleVersion == r.CurrentVersion
                && t.Kind == RuleTriggerKinds.Event && t.Enabled == 1
            orderby r.RuleId
            select new { r, v, t };
        var rules = new List<EnabledEventRule>();
        foreach (var item in query.ToList())
        {
            RuleTriggerDefinition? trigger = null;
            try
            {
                trigger = JsonSerializer.Deserialize<RuleTriggerDefinition>(
                    item.v.TriggerJson, RuleJson.Options);
            }
            catch (JsonException)
            {
            }

            if (trigger is null
                || !string.Equals(trigger.Kind, RuleTriggerKinds.Event, StringComparison.Ordinal))
            {
                continue;
            }

            rules.Add(new EnabledEventRule(
                item.r.RuleId!, item.r.CurrentVersion, item.t.TriggerId!,
                item.v.AutomationIdentityId, trigger));
        }

        return rules;
    }

    private static bool RuleEventFilterMatches(
        RuleTriggerDefinition trigger,
        BusinessEventRecord businessEvent)
    {
        if (!string.Equals(trigger.EventType, businessEvent.EventType, StringComparison.Ordinal))
        {
            return false;
        }

        if (trigger.Source is not null
            && !string.Equals(trigger.Source, businessEvent.Source, StringComparison.Ordinal))
        {
            return false;
        }

        return trigger.SubjectType is null
            || string.Equals(trigger.SubjectType, businessEvent.SubjectType, StringComparison.Ordinal);
    }

    private sealed record EnabledEventRule(
        string RuleId,
        int Version,
        string TriggerId,
        string AutomationIdentityId,
        RuleTriggerDefinition TriggerDefinition);
}
