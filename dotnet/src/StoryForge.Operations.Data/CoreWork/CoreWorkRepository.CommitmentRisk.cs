using System.Globalization;
using Microsoft.EntityFrameworkCore;

namespace StoryForge.Operations.Data;

internal sealed partial class CoreWorkRepository
{
    public IReadOnlyList<CommitmentRiskPolicyRecord> ListCommitmentRiskPolicies(string organizationId)
    {
        RequireOrganization(organizationId);
        lock (_gate)
        {
            using var context = Open(organizationId);
            return LoadRiskPolicies(context, organizationId)
                .Values.OrderBy(item => item.OperationTypeKey ?? string.Empty).ToArray();
        }
    }

    public OperationsRiskPolicyViewRecord GetRiskPolicyView(string organizationId)
    {
        RequireOrganization(organizationId);
        lock (_gate)
        {
            using var context = Open(organizationId);
            var policies = LoadRiskPolicies(context, organizationId);
            var defaultPolicy = policies.TryGetValue("*", out var value)
                ? value
                : new CommitmentRiskPolicyRecord(organizationId, null, 0, false, DateTimeOffset.UnixEpoch);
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
            throw new OperationsValidationException("atRiskLeadSeconds must be between 0 and 2592000.");
        }

        lock (_gate)
        {
            using var context = Open(organizationId);
            using var transaction = context.Database.BeginTransaction();
            if (cleanTypeKey is not null
                && !context.OperationTypeVersions.AsNoTracking().Any(item =>
                    item.OrganizationId == organizationId && item.TypeKey == cleanTypeKey))
            {
                throw new OperationsValidationException(
                    $"operationTypeKey '{cleanTypeKey}' was not found in the organization.");
            }

            var storedKey = cleanTypeKey ?? "*";
            var entity = context.CommitmentRiskPolicies.SingleOrDefault(item =>
                item.OrganizationId == organizationId && item.OperationTypeKey == storedKey);
            var previous = entity is null ? null : ReadRiskPolicy(entity, storedKey);
            var current = new CommitmentRiskPolicyRecord(
                organizationId, cleanTypeKey, atRiskLeadSeconds, requireIncompleteWork, now.ToUniversalTime());
            if (previous is not null
                && previous.AtRiskLeadSeconds == atRiskLeadSeconds
                && previous.RequireIncompleteWork == requireIncompleteWork)
            {
                transaction.Commit();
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

            var changed = new List<string>();
            if (previous is null || previous.AtRiskLeadSeconds != atRiskLeadSeconds) changed.Add("atRiskLeadSeconds");
            if (previous is null || previous.RequireIncompleteWork != requireIncompleteWork) changed.Add("requireIncompleteWork");
            SaveChanges(context);
            transaction.Commit();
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
            using var context = Open(organizationId);
            var entity = context.CommitmentRiskPolicies.SingleOrDefault(item =>
                item.OrganizationId == organizationId && item.OperationTypeKey == storedKey);
            if (previous is null)
            {
                if (entity is not null)
                {
                    context.CommitmentRiskPolicies.Remove(entity);
                }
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
        }
    }

    public CommitmentRiskEvaluationResult EvaluateCommitmentRisk(DateTimeOffset now)
    {
        var evaluatedAt = now.ToUniversalTime();
        lock (_gate)
        {
            using var context = OpenTrusted();
            using var transaction = context.Database.BeginTransaction();
            var operationTypes = context.Operations.AsNoTracking()
                .Select(item => new { item.OrganizationId, item.OperationId, item.OperationTypeKey })
                .ToList()
                .ToDictionary(item => (item.OrganizationId, item.OperationId), item => item.OperationTypeKey);
            var rows = context.Commitments
                .Where(item => item.State != CommitmentStates.Fulfilled
                    && item.State != CommitmentStates.Cancelled
                    && item.State != CommitmentStates.Breached)
                .OrderBy(item => item.OrganizationId)
                .ThenBy(item => item.CommitmentId)
                .ToList();
            var organizations = rows.Select(item => item.OrganizationId).Distinct(StringComparer.Ordinal).ToArray();
            var calendarsByOrg = new Dictionary<string, Dictionary<string, OperationsCalendarRecord>>(StringComparer.Ordinal);
            var policiesByOrg = new Dictionary<string, Dictionary<string, CommitmentRiskPolicyRecord>>(StringComparer.Ordinal);
            foreach (var organizationId in organizations)
            {
                calendarsByOrg[organizationId] = LoadAllCalendars(context, organizationId);
                policiesByOrg[organizationId] = LoadRiskPolicies(context, organizationId);
            }

            var breachesRecorded = 0;
            var atRiskRecorded = 0;
            foreach (var entity in rows)
            {
                var commitment = ReadCommitment(entity);
                var operationTypeKey = operationTypes.GetValueOrDefault((commitment.OrganizationId, commitment.OperationId)) ?? string.Empty;
                var calendars = calendarsByOrg[commitment.OrganizationId];
                OperationsCalendarRecord? calendar = null;
                if (commitment.CalendarId is not null)
                {
                    calendars.TryGetValue(commitment.CalendarId, out calendar);
                }

                var (referenceAt, breachAt) = CommitmentRiskInstants(commitment, calendar);
                if (breachAt is not null && evaluatedAt >= breachAt.Value)
                {
                    var reason = commitment.ServiceWindowEnd is not null
                        ? "service_window_ended"
                        : "deadline_passed";
                    var existing = context.CommitmentBreaches.Any(item => item.CommitmentId == commitment.CommitmentId);
                    if (!existing)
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
                        if (!string.Equals(commitment.State, CommitmentStates.Breached, StringComparison.Ordinal))
                        {
                            entity.State = CommitmentStates.Breached;
                            entity.UpdatedAt = Timestamp(evaluatedAt);
                        }

                        var breachedCommitment = commitment with
                        {
                            State = CommitmentStates.Breached,
                            UpdatedAt = evaluatedAt,
                        };
                        RecordRiskEventIfNew(
                            context,
                            breachedCommitment,
                            "commitment.breached",
                            "breached",
                            reason,
                            breachAt.Value,
                            $"commitment.breached:{commitment.CommitmentId}",
                            evaluatedAt);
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
                    if (RecordRiskEventIfNew(
                            context,
                            commitment,
                            "commitment.at_risk",
                            "at_risk",
                            atRiskReason,
                            riskReference.Value,
                            conditionKey,
                            evaluatedAt))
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
            using var context = Open(organizationId);
            var calendars = LoadAllCalendars(context, organizationId);
            var policies = LoadRiskPolicies(context, organizationId);
            var operationTypes = context.Operations.AsNoTracking()
                .Where(item => item.OrganizationId == organizationId)
                .Select(item => new { item.OperationId, item.OperationTypeKey })
                .ToList()
                .ToDictionary(item => item.OperationId!, item => item.OperationTypeKey, StringComparer.Ordinal);
            var commitments = context.Commitments.AsNoTracking()
                .Where(item => item.OrganizationId == organizationId)
                .OrderBy(item => item.CommitmentId)
                .ToList()
                .Select(ReadCommitment)
                .ToDictionary(item => item.CommitmentId, StringComparer.Ordinal);
            var breached = context.CommitmentBreaches.AsNoTracking()
                .Where(item => item.OrganizationId == organizationId)
                .ToList()
                .Select(item => new CommitmentBreachRecord(
                    item.CommitmentId!,
                    item.OrganizationId,
                    item.OperationId,
                    ParseTimestamp(item.DueAt),
                    ParseTimestamp(item.BreachedAt),
                    item.ReasonCode,
                    item.ConditionKey))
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
                    "breached",
                    breach.ReasonCode,
                    breach.DueAt,
                    breach.DueAt,
                    breach.DueAt,
                    breach.BreachedAt));
            }

            foreach (var commitment in commitments.Values)
            {
                var hasStoredBreach = breached.TryGetValue(commitment.CommitmentId, out var storedBreach);
                if (hasStoredBreach && storedBreach!.BreachedAt <= instant)
                {
                    continue;
                }

                if (string.Equals(commitment.State, CommitmentStates.Breached, StringComparison.Ordinal))
                {
                    if (!hasStoredBreach)
                    {
                        continue;
                    }
                }
                else if (CommitmentStates.IsTerminal(commitment.State))
                {
                    continue;
                }

                var calendar = commitment.CalendarId is not null
                    && calendars.TryGetValue(commitment.CalendarId, out var value)
                        ? value
                        : null;
                var (referenceAt, breachAt) = CommitmentRiskInstants(commitment, calendar);
                var operationTypeKey = operationTypes.GetValueOrDefault(commitment.OperationId, string.Empty);
                if (breachAt is not null && instant >= breachAt.Value)
                {
                    items.Add(new CommitmentRiskItemRecord(
                        commitment,
                        operationTypeKey,
                        "breached",
                        commitment.ServiceWindowEnd is not null ? "service_window_ended" : "deadline_passed",
                        EffectiveCommitmentDue(commitment, calendar),
                        referenceAt,
                        breachAt,
                        breachAt));
                    continue;
                }

                var policy = EffectivePolicy(policies, organizationId, operationTypeKey);
                var hasIncompleteWork = policy.RequireIncompleteWork
                    && HasIncompleteWork(context, organizationId, commitment.OperationId);
                var reason = CommitmentAtRiskReason(
                    commitment, calendar, policy, hasIncompleteWork, instant, out var riskReference);
                if (reason is null || riskReference is null)
                {
                    continue;
                }

                items.Add(new CommitmentRiskItemRecord(
                    commitment,
                    operationTypeKey,
                    "at_risk",
                    reason,
                    EffectiveCommitmentDue(commitment, calendar),
                    riskReference,
                    breachAt,
                    null));
            }

            return new AtRiskViewRecord(
                instant,
                ReadOrganizationTimeZone(context, organizationId)?.TimeZone ?? OperationsTimeZones.Default,
                items
                    .OrderBy(item => item.ReferenceAt ?? item.BreachedAt ?? DateTimeOffset.MaxValue)
                    .ThenBy(item => item.Commitment.CommitmentId, StringComparer.Ordinal)
                    .ToArray());
        }
    }

    private static Dictionary<string, CommitmentRiskPolicyRecord> LoadRiskPolicies(
        OperationsDbContext context,
        string organizationId)
    {
        var result = new Dictionary<string, CommitmentRiskPolicyRecord>(StringComparer.Ordinal);
        foreach (var row in context.CommitmentRiskPolicies.AsNoTracking()
                     .Where(item => item.OrganizationId == organizationId).ToList())
        {
            result[row.OperationTypeKey] = ReadRiskPolicy(row, row.OperationTypeKey);
        }

        return result;
    }

    private static CommitmentRiskPolicyRecord ReadRiskPolicy(CommitmentRiskPolicyEntity row, string storedKey) =>
        new(
            row.OrganizationId,
            storedKey == "*" ? null : row.OperationTypeKey,
            row.AtRiskLeadSeconds,
            row.RequireIncompleteWork == 1,
            ParseTimestamp(row.UpdatedAt));

    private static CommitmentRiskPolicyRecord EffectivePolicy(
        IReadOnlyDictionary<string, CommitmentRiskPolicyRecord> policies,
        string organizationId,
        string? operationTypeKey)
    {
        if (operationTypeKey is not null && policies.TryGetValue(operationTypeKey, out var specific))
        {
            return specific;
        }

        return policies.TryGetValue("*", out var fallback)
            ? fallback
            : new CommitmentRiskPolicyRecord(organizationId, null, 0, false, DateTimeOffset.UnixEpoch);
    }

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

    private static bool RecordRiskEventIfNew(
        OperationsDbContext context,
        CommitmentRecord commitment,
        string eventType,
        string riskStatus,
        string reasonCode,
        DateTimeOffset referenceAt,
        string conditionKey,
        DateTimeOffset now)
    {
        if (context.BusinessEvents.AsNoTracking().Any(item =>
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
            ["referenceAt"] = referenceAt.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
            ["conditionKey"] = conditionKey,
        };
        InsertTimeline(
            context,
            commitment.OrganizationId,
            commitment.OperationId,
            "commitment",
            commitment.CommitmentId,
            eventType,
            new OperationsActor("system", null),
            eventType,
            metadata,
            now,
            businessEventKey: conditionKey,
            businessSubjectType: "commitment",
            businessSubjectId: commitment.CommitmentId,
            businessSource: BusinessEventSources.System,
            businessPayload: metadata);
        return true;
    }

    private static bool HasIncompleteWork(OperationsDbContext context, string organizationId, string operationId) =>
        context.WorkItems.AsNoTracking().Any(item =>
            item.OrganizationId == organizationId
            && item.OperationId == operationId
            && item.Status != WorkItemStates.Done
            && item.Status != WorkItemStates.Cancelled);
}
