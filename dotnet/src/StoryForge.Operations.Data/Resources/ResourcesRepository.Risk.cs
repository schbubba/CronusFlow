using Microsoft.EntityFrameworkCore;

namespace StoryForge.Operations.Data;

internal sealed partial class ResourcesRepository
{
    public IReadOnlyList<CommitmentRiskPolicyRecord> ListCommitmentRiskPolicies(string organizationId)
    {
        RequireOrganization(organizationId);
        lock (_gate)
        {
            using var context = OrganizationContext(organizationId);
            return LoadRiskPolicies(context, organizationId)
                .Values
                .OrderBy(item => item.OperationTypeKey ?? string.Empty, StringComparer.Ordinal)
                .ToArray();
        }
    }

    public OperationsRiskPolicyViewRecord GetRiskPolicyView(string organizationId)
    {
        RequireOrganization(organizationId);
        lock (_gate)
        {
            using var context = OrganizationContext(organizationId);
            var policies = LoadRiskPolicies(context, organizationId);
            var defaultPolicy = policies.TryGetValue("*", out var value)
                ? value
                : new CommitmentRiskPolicyRecord(
                    organizationId, null, 0, false, DateTimeOffset.UnixEpoch);
            var overrides = policies.Values
                .Where(item => item.OperationTypeKey is not null)
                .OrderBy(item => item.OperationTypeKey, StringComparer.Ordinal)
                .ToArray();
            return new OperationsRiskPolicyViewRecord(defaultPolicy, overrides);
        }
    }

    public CommitmentRiskPolicyChangeResult UpsertCommitmentRiskPolicy(
        string organizationId,
        string? operationTypeKey,
        int atRiskLeadSeconds,
        bool requireIncompleteWork,
        OperationsActor actor,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        ArgumentNullException.ThrowIfNull(actor);
        var cleanTypeKey = string.IsNullOrWhiteSpace(operationTypeKey) ? null : operationTypeKey.Trim();
        if (cleanTypeKey is not null && !OperationsDefinitionValidator.IsSafeToken(cleanTypeKey, 64))
        {
            throw new OperationsValidationException("operationTypeKey must be a safe identifier.");
        }

        if (atRiskLeadSeconds is < 0 or > 2_592_000)
        {
            throw new OperationsValidationException(
                "atRiskLeadSeconds must be between 0 and 2592000.");
        }

        lock (_gate)
        {
            using var context = OrganizationContext(organizationId);
            using var transaction = context.Database.BeginTransaction();
            if (cleanTypeKey is not null && !context.OperationTypeVersions.Any(item =>
                    item.OrganizationId == organizationId && item.TypeKey == cleanTypeKey))
            {
                throw new OperationsValidationException(
                    $"operationTypeKey '{cleanTypeKey}' was not found in the organization.");
            }

            var storedKey = cleanTypeKey ?? "*";
            var entity = context.CommitmentRiskPolicies.SingleOrDefault(item =>
                item.OrganizationId == organizationId && item.OperationTypeKey == storedKey);
            var previous = entity is null ? null : ToRiskPolicyRecord(entity);
            var current = new CommitmentRiskPolicyRecord(
                organizationId, cleanTypeKey, atRiskLeadSeconds, requireIncompleteWork,
                now.ToUniversalTime());
            if (previous is not null
                && previous.AtRiskLeadSeconds == atRiskLeadSeconds
                && previous.RequireIncompleteWork == requireIncompleteWork)
            {
                return new CommitmentRiskPolicyChangeResult(previous, previous, [], false);
            }

            if (entity is null)
            {
                context.CommitmentRiskPolicies.Add(new CommitmentRiskPolicyEntity
                {
                    OrganizationId = organizationId,
                    OperationTypeKey = storedKey,
                    AtRiskLeadSeconds = atRiskLeadSeconds,
                    RequireIncompleteWork = requireIncompleteWork ? 1 : 0,
                    UpdatedAt = Timestamp(now),
                });
            }
            else
            {
                entity.AtRiskLeadSeconds = atRiskLeadSeconds;
                entity.RequireIncompleteWork = requireIncompleteWork ? 1 : 0;
                entity.UpdatedAt = Timestamp(now);
            }

            SaveChanges(context);
            transaction.Commit();
            var changed = new List<string>();
            if (previous is null || previous.AtRiskLeadSeconds != atRiskLeadSeconds) changed.Add("atRiskLeadSeconds");
            if (previous is null || previous.RequireIncompleteWork != requireIncompleteWork) changed.Add("requireIncompleteWork");
            return new CommitmentRiskPolicyChangeResult(previous, current, changed, true);
        }
    }

    public void RestoreCommitmentRiskPolicy(
        string organizationId,
        string? operationTypeKey,
        CommitmentRiskPolicyRecord? previous)
    {
        RequireOrganization(organizationId);
        var storedKey = string.IsNullOrWhiteSpace(operationTypeKey) ? "*" : operationTypeKey.Trim();
        lock (_gate)
        {
            using var context = TrustedContext();
            using var transaction = context.Database.BeginTransaction();
            var entity = context.CommitmentRiskPolicies.SingleOrDefault(item =>
                item.OrganizationId == organizationId && item.OperationTypeKey == storedKey);
            if (previous is null)
            {
                if (entity is not null) context.CommitmentRiskPolicies.Remove(entity);
            }
            else if (entity is null)
            {
                context.CommitmentRiskPolicies.Add(new CommitmentRiskPolicyEntity
                {
                    OrganizationId = organizationId,
                    OperationTypeKey = storedKey,
                    AtRiskLeadSeconds = previous.AtRiskLeadSeconds,
                    RequireIncompleteWork = previous.RequireIncompleteWork ? 1 : 0,
                    UpdatedAt = Timestamp(previous.UpdatedAt),
                });
            }
            else
            {
                entity.AtRiskLeadSeconds = previous.AtRiskLeadSeconds;
                entity.RequireIncompleteWork = previous.RequireIncompleteWork ? 1 : 0;
                entity.UpdatedAt = Timestamp(previous.UpdatedAt);
            }

            SaveChanges(context);
            transaction.Commit();
        }
    }

    public CommitmentRiskEvaluationResult EvaluateCommitmentRisk(DateTimeOffset now)
    {
        var evaluatedAt = now.ToUniversalTime();
        lock (_gate)
        {
            using var context = TrustedContext();
            using var transaction = context.Database.BeginTransaction();
            var commitmentEntities = context.Commitments
                .Where(item => item.State != "fulfilled" && item.State != "cancelled" && item.State != "breached")
                .ToList();
            var operations = context.Operations.AsNoTracking()
                .Select(item => new { item.OrganizationId, item.OperationId, item.OperationTypeKey })
                .ToList()
                .ToDictionary(item => (item.OrganizationId, item.OperationId!), item => item.OperationTypeKey);
            var rows = commitmentEntities
                .Where(item => operations.ContainsKey((item.OrganizationId, item.OperationId)))
                .OrderBy(item => item.OrganizationId).ThenBy(item => item.CommitmentId)
                .Select(item => (Commitment: ToCommitmentRecord(item), OperationTypeKey: operations[(item.OrganizationId, item.OperationId)], Entity: item))
                .ToList();
            var organizations = rows.Select(item => item.Commitment.OrganizationId)
                .Distinct(StringComparer.Ordinal).ToArray();
            var calendarsByOrg = new Dictionary<string, Dictionary<string, OperationsCalendarRecord>>(StringComparer.Ordinal);
            var policiesByOrg = new Dictionary<string, Dictionary<string, CommitmentRiskPolicyRecord>>(StringComparer.Ordinal);
            foreach (var organizationId in organizations)
            {
                calendarsByOrg[organizationId] = LoadAllCalendars(context, organizationId);
                policiesByOrg[organizationId] = LoadRiskPolicies(context, organizationId);
            }

            var breachesRecorded = 0;
            var atRiskRecorded = 0;
            var existingBreaches = context.CommitmentBreaches.AsNoTracking().Select(item => item.CommitmentId!).ToHashSet(StringComparer.Ordinal);
            foreach (var (commitment, operationTypeKey, entity) in rows)
            {
                var calendars = calendarsByOrg[commitment.OrganizationId];
                OperationsCalendarRecord? calendar = null;
                if (commitment.CalendarId is not null)
                {
                    calendars.TryGetValue(commitment.CalendarId, out calendar);
                }

                var (referenceAt, breachAt) = CommitmentRiskInstants(commitment, calendar);
                if (breachAt is not null && evaluatedAt >= breachAt.Value)
                {
                    var reason = commitment.ServiceWindowEnd is not null ? "service_window_ended" : "deadline_passed";
                    if (existingBreaches.Add(commitment.CommitmentId))
                    {
                        context.CommitmentBreaches.Add(new CommitmentBreachEntity
                        {
                            CommitmentId = commitment.CommitmentId,
                            OrganizationId = commitment.OrganizationId,
                            OperationId = commitment.OperationId,
                            DueAt = Timestamp(breachAt.Value),
                            BreachedAt = Timestamp(evaluatedAt),
                            ReasonCode = reason,
                            ConditionKey = $"commitment.breached:{commitment.CommitmentId}",
                            CreatedAt = Timestamp(evaluatedAt),
                        });
                        entity.State = CommitmentStates.Breached;
                        entity.UpdatedAt = Timestamp(evaluatedAt);
                        var breachedCommitment = commitment with
                        {
                            State = CommitmentStates.Breached,
                            UpdatedAt = evaluatedAt,
                        };
                        ContextAddRiskEvent(
                            context, breachedCommitment, "commitment.breached", "breached",
                            reason, breachAt.Value, $"commitment.breached:{commitment.CommitmentId}", evaluatedAt);
                        breachesRecorded++;
                    }

                    continue;
                }

                var policy = EffectivePolicy(
                    policiesByOrg[commitment.OrganizationId], commitment.OrganizationId, operationTypeKey);
                var hasIncompleteWork = policy.RequireIncompleteWork
                    && HasIncompleteWork(context, commitment.OrganizationId, commitment.OperationId);
                var atRiskReason = CommitmentAtRiskReason(
                    commitment, calendar, policy, hasIncompleteWork, evaluatedAt, out var riskReference);
                if (atRiskReason is not null && riskReference is not null)
                {
                    var conditionKey = $"commitment.at_risk:{commitment.CommitmentId}:{atRiskReason}:{riskReference.Value.ToUnixTimeSeconds()}";
                    if (ContextAddRiskEvent(
                            context, commitment, "commitment.at_risk", "at_risk", atRiskReason,
                            riskReference.Value, conditionKey, evaluatedAt))
                    {
                        atRiskRecorded++;
                    }
                }
            }

            SaveChanges(context);
            transaction.Commit();
            return new CommitmentRiskEvaluationResult(organizations.Length, breachesRecorded, atRiskRecorded);
        }
    }

    public AtRiskViewRecord GetAtRiskView(string organizationId, DateTimeOffset asOf)
    {
        RequireOrganization(organizationId);
        var instant = asOf.ToUniversalTime();
        lock (_gate)
        {
            using var context = OrganizationContext(organizationId);
            var calendars = LoadAllCalendars(context, organizationId);
            var policies = LoadRiskPolicies(context, organizationId);
            var operationTypes = context.Operations.AsNoTracking()
                .Where(item => item.OrganizationId == organizationId)
                .ToList()
                .ToDictionary(item => item.OperationId!, item => item.OperationTypeKey, StringComparer.Ordinal);
            var commitments = context.Commitments.AsNoTracking()
                .Where(item => item.OrganizationId == organizationId)
                .OrderBy(item => item.CommitmentId)
                .ToList()
                .Select(ToCommitmentRecord)
                .ToDictionary(item => item.CommitmentId, StringComparer.Ordinal);
            var breached = context.CommitmentBreaches.AsNoTracking()
                .Where(item => item.OrganizationId == organizationId)
                .ToList()
                .Select(item => new CommitmentBreachRecord(
                    item.CommitmentId!, item.OrganizationId, item.OperationId,
                    ParseTimestamp(item.DueAt), ParseTimestamp(item.BreachedAt),
                    item.ReasonCode, item.ConditionKey))
                .ToDictionary(item => item.CommitmentId, StringComparer.Ordinal);
            var items = new List<CommitmentRiskItemRecord>();
            foreach (var breach in breached.Values)
            {
                if (breach.BreachedAt > instant || !commitments.TryGetValue(breach.CommitmentId, out var commitment))
                {
                    continue;
                }

                items.Add(new CommitmentRiskItemRecord(
                    commitment with { BreachedAt = breach.BreachedAt },
                    operationTypes.GetValueOrDefault(commitment.OperationId, string.Empty),
                    "breached", breach.ReasonCode, breach.DueAt, breach.DueAt, breach.DueAt, breach.BreachedAt));
            }

            foreach (var commitment in commitments.Values)
            {
                var hasStoredBreach = breached.TryGetValue(commitment.CommitmentId, out var storedBreach);
                if (hasStoredBreach && storedBreach!.BreachedAt <= instant) continue;
                if (string.Equals(commitment.State, CommitmentStates.Breached, StringComparison.Ordinal))
                {
                    if (!hasStoredBreach) continue;
                }
                else if (CommitmentStates.IsTerminal(commitment.State))
                {
                    continue;
                }
                var calendar = commitment.CalendarId is not null && calendars.TryGetValue(commitment.CalendarId, out var c) ? c : null;
                var (referenceAt, breachAt) = CommitmentRiskInstants(commitment, calendar);
                var operationTypeKey = operationTypes.GetValueOrDefault(commitment.OperationId, string.Empty);
                if (breachAt is not null && instant >= breachAt.Value)
                {
                    items.Add(new CommitmentRiskItemRecord(
                        commitment, operationTypeKey, "breached",
                        commitment.ServiceWindowEnd is not null ? "service_window_ended" : "deadline_passed",
                        EffectiveCommitmentDue(commitment, calendar), referenceAt, breachAt, breachAt));
                    continue;
                }

                var policy = EffectivePolicy(policies, organizationId, operationTypeKey);
                var hasIncompleteWork = policy.RequireIncompleteWork
                    && HasIncompleteWork(context, organizationId, commitment.OperationId);
                var reason = CommitmentAtRiskReason(
                    commitment, calendar, policy, hasIncompleteWork, instant, out var riskReference);
                if (reason is null || riskReference is null) continue;
                items.Add(new CommitmentRiskItemRecord(
                    commitment, operationTypeKey, "at_risk", reason,
                    EffectiveCommitmentDue(commitment, calendar), riskReference, breachAt, null));
            }

            var zone = ReadOrganizationTimeZone(context, organizationId)?.TimeZone ?? OperationsTimeZones.Default;
            return new AtRiskViewRecord(
                instant, zone,
                items.OrderBy(item => item.ReferenceAt ?? item.BreachedAt ?? DateTimeOffset.MaxValue)
                    .ThenBy(item => item.Commitment.CommitmentId, StringComparer.Ordinal).ToArray());
        }
    }

    public BottleneckViewRecord GetBottleneckView(string organizationId, DateTimeOffset asOf)
    {
        RequireOrganization(organizationId);
        var instant = asOf.ToUniversalTime();
        lock (_gate)
        {
            using var context = OrganizationContext(organizationId);
            var queues = context.Queues.AsNoTracking()
                .Where(item => item.OrganizationId == organizationId && item.Status == "active")
                .ToList()
                .Select(item => (QueueId: item.QueueId!, Name: item.Name))
                .OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(item => item.QueueId, StringComparer.Ordinal)
                .ToList();
            var openByQueue = new Dictionary<string, int>(StringComparer.Ordinal);
            var overdueByQueue = new Dictionary<string, int>(StringComparer.Ordinal);
            var oldestByQueue = new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal);
            var openTotal = 0;
            var overdueTotal = 0;
            var upcomingTotal = 0;
            DateTimeOffset? oldestOverall = null;
            var upcomingEnd = instant.AddHours(24);
            var workItems = context.WorkItems.AsNoTracking()
                .Where(item => item.OrganizationId == organizationId && item.Status != "done" && item.Status != "cancelled")
                .OrderBy(item => item.WorkItemId)
                .ToList();
            foreach (var item in workItems)
            {
                var queueId = item.QueueId;
                var dueAt = ParseNullableTimestamp(item.DueAt);
                var createdAt = ParseTimestamp(item.CreatedAt);
                openTotal++;
                if (queueId is not null) openByQueue[queueId] = openByQueue.GetValueOrDefault(queueId) + 1;
                if (dueAt is not null && dueAt.Value < instant)
                {
                    overdueTotal++;
                    if (queueId is not null) overdueByQueue[queueId] = overdueByQueue.GetValueOrDefault(queueId) + 1;
                }
                else if (dueAt is not null && dueAt.Value >= instant && dueAt.Value < upcomingEnd)
                {
                    upcomingTotal++;
                }

                if (queueId is not null && (!oldestByQueue.TryGetValue(queueId, out var oldest) || createdAt < oldest))
                {
                    oldestByQueue[queueId] = createdAt;
                }

                if (oldestOverall is null || createdAt < oldestOverall.Value) oldestOverall = createdAt;
            }

            var waitingByQueue = new Dictionary<string, int>(StringComparer.Ordinal);
            var openDecisions = 0;
            var workQueue = context.WorkItems.AsNoTracking()
                .Where(item => item.OrganizationId == organizationId)
                .ToList()
                .ToDictionary(item => item.WorkItemId!, item => item.QueueId, StringComparer.Ordinal);
            var openDecisionRows = context.WorkItemDecisions.AsNoTracking()
                .Where(item => item.OrganizationId == organizationId && item.Status == "open")
                .ToList();
            foreach (var decision in openDecisionRows)
            {
                openDecisions++;
                if (workQueue.TryGetValue(decision.WorkItemId, out var queueId) && queueId is not null)
                {
                    waitingByQueue[queueId] = waitingByQueue.GetValueOrDefault(queueId) + 1;
                }
            }

            var overdueCommitments = 0;
            var calendars = LoadAllCalendars(context, organizationId);
            var commitments = context.Commitments.AsNoTracking()
                .Where(item => item.OrganizationId == organizationId
                    && item.State != "fulfilled" && item.State != "cancelled")
                .ToList()
                .Select(ToCommitmentRecord);
            foreach (var commitment in commitments)
            {
                var calendar = commitment.CalendarId is not null && calendars.TryGetValue(commitment.CalendarId, out var c) ? c : null;
                var (_, breachAt) = CommitmentRiskInstants(commitment, calendar);
                if (breachAt is not null && breachAt.Value < instant) overdueCommitments++;
            }

            var queueRows = queues.Select(queue =>
            {
                var hasOldest = oldestByQueue.TryGetValue(queue.QueueId, out var oldest);
                return new QueueBottleneckRecord(
                    queue.QueueId, queue.Name, openByQueue.GetValueOrDefault(queue.QueueId),
                    overdueByQueue.GetValueOrDefault(queue.QueueId),
                    waitingByQueue.GetValueOrDefault(queue.QueueId),
                    hasOldest ? AgeSeconds(instant, oldest) : 0, hasOldest ? oldest : null);
            }).ToArray();
            return new BottleneckViewRecord(
                instant, ReadOrganizationTimeZone(context, organizationId)?.TimeZone ?? OperationsTimeZones.Default,
                upcomingEnd, oldestOverall is null ? 0 : AgeSeconds(instant, oldestOverall.Value),
                oldestOverall, openTotal, overdueTotal, upcomingTotal, overdueCommitments,
                openDecisions, queueRows);
        }
    }

    private static long AgeSeconds(DateTimeOffset asOf, DateTimeOffset created) =>
        Math.Max(0L, (long)(asOf - created).TotalSeconds);

    private static Dictionary<string, OperationsCalendarRecord> LoadAllCalendars(
        OperationsDbContext context,
        string organizationId) =>
        context.Calendars.AsNoTracking()
            .Where(item => item.OrganizationId == organizationId)
            .ToList()
            .Select(ToCalendarRecord)
            .ToDictionary(item => item.CalendarId, StringComparer.Ordinal);

    private static Dictionary<string, CommitmentRiskPolicyRecord> LoadRiskPolicies(
        OperationsDbContext context,
        string organizationId) =>
        context.CommitmentRiskPolicies.AsNoTracking()
            .Where(item => item.OrganizationId == organizationId)
            .ToList()
            .ToDictionary(item => item.OperationTypeKey, ToRiskPolicyRecord, StringComparer.Ordinal);

    private static CommitmentRiskPolicyRecord ToRiskPolicyRecord(CommitmentRiskPolicyEntity entity) =>
        new(
            entity.OrganizationId,
            entity.OperationTypeKey == "*" ? null : entity.OperationTypeKey,
            entity.AtRiskLeadSeconds,
            entity.RequireIncompleteWork != 0,
            ParseTimestamp(entity.UpdatedAt));

    private static CommitmentRiskPolicyRecord EffectivePolicy(
        IReadOnlyDictionary<string, CommitmentRiskPolicyRecord> policies,
        string organizationId,
        string? operationTypeKey)
    {
        if (operationTypeKey is not null && policies.TryGetValue(operationTypeKey, out var specific)) return specific;
        return policies.TryGetValue("*", out var fallback)
            ? fallback
            : new CommitmentRiskPolicyRecord(organizationId, null, 0, false, DateTimeOffset.UnixEpoch);
    }

    private static bool HasIncompleteWork(
        OperationsDbContext context,
        string organizationId,
        string operationId) =>
        context.WorkItems.AsNoTracking().Any(item =>
            item.OrganizationId == organizationId && item.OperationId == operationId
            && item.Status != "done" && item.Status != "cancelled");

    private static string? CommitmentAtRiskReason(
        CommitmentRecord commitment,
        OperationsCalendarRecord? calendar,
        CommitmentRiskPolicyRecord policy,
        bool hasIncompleteWork,
        DateTimeOffset asOf,
        out DateTimeOffset? referenceAt)
    {
        referenceAt = null;
        if (commitment.ServiceWindowStart is not null
            && commitment.ServiceWindowEnd is not null
            && calendar is not null
            && !OperationsCalendarResolver.IsWindowWithinOpenHours(
                calendar, commitment.ServiceWindowStart.Value, commitment.ServiceWindowEnd.Value))
        {
            referenceAt = commitment.ServiceWindowStart;
            return "calendar_conflict";
        }

        var (riskReference, _) = CommitmentRiskInstants(commitment, calendar);
        if (policy.AtRiskLeadSeconds <= 0
            || riskReference is null
            || riskReference.Value <= asOf
            || riskReference.Value - asOf > TimeSpan.FromSeconds(policy.AtRiskLeadSeconds)
            || (policy.RequireIncompleteWork && !hasIncompleteWork))
        {
            return null;
        }

        referenceAt = riskReference;
        return "deadline_approaching";
    }

    private static bool ContextAddRiskEvent(
        OperationsDbContext context,
        CommitmentRecord commitment,
        string eventType,
        string riskStatus,
        string reasonCode,
        DateTimeOffset referenceAt,
        string conditionKey,
        DateTimeOffset now)
    {
        if (context.BusinessEvents.Any(item =>
                item.OrganizationId == commitment.OrganizationId && item.EventKey == conditionKey)
            || context.BusinessEvents.Local.Any(item =>
                item.OrganizationId == commitment.OrganizationId && item.EventKey == conditionKey))
        {
            return false;
        }

        var metadata = new Dictionary<string, object?>
        {
            ["commitmentId"] = commitment.CommitmentId,
            ["operationId"] = commitment.OperationId,
            ["kind"] = commitment.Kind,
            ["state"] = commitment.State,
            ["riskStatus"] = riskStatus,
            ["reasonCode"] = reasonCode,
            ["referenceAt"] = referenceAt.ToUniversalTime().ToString("O", System.Globalization.CultureInfo.InvariantCulture),
            ["conditionKey"] = conditionKey,
        };
        InsertTimeline(
            context, commitment.OrganizationId, commitment.OperationId,
            "commitment", commitment.CommitmentId, eventType,
            new OperationsActor("system", null), eventType, metadata, now,
            businessEventKey: conditionKey, businessSubjectType: "commitment",
            businessSubjectId: commitment.CommitmentId,
            businessSource: BusinessEventSources.System, businessPayload: metadata);
        return true;
    }
}
