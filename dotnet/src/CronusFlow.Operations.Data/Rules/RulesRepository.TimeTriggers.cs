using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace CronusFlow.Operations.Data;

internal sealed partial class RulesRepository
{
    public IReadOnlyList<ClaimedTimeTriggerRecord> ClaimDueTimeTriggers(
        string leaseOwner,
        DateTimeOffset leaseExpiresAt,
        DateTimeOffset now,
        int limit = 20)
    {
        RequireIdentifier(leaseOwner, "leaseOwner");
        var bounded = Math.Clamp(limit, 1, 100);
        var claimed = new List<ClaimedTimeTriggerRecord>();
        lock (_gate)
        {
            using var context = CreateContext(trusted: true);
            using var tx = context.Database.BeginTransaction();
            var nowText = Timestamp(now);
            var candidates = context.Triggers.AsNoTracking()
                .Where(item => item.Kind == RuleTriggerKinds.Time && item.Enabled == 1)
                .ToList()
                .Where(item =>
                    ((item.Status is TriggerStatuses.Scheduled or TriggerStatuses.Failed)
                        && item.NextDueAt is not null
                        && string.Compare(item.NextDueAt, nowText, StringComparison.Ordinal) <= 0)
                    || ((item.Status is TriggerStatuses.Due or TriggerStatuses.Running)
                        && item.LeaseExpiresAt is not null
                        && string.Compare(item.LeaseExpiresAt, nowText, StringComparison.Ordinal) <= 0))
                .OrderBy(item => item.Status is TriggerStatuses.Due or TriggerStatuses.Running
                    ? item.ClaimedScheduledFor : item.NextDueAt, StringComparer.Ordinal)
                .ThenBy(item => item.OrganizationId).ThenBy(item => item.TriggerId)
                .Take(bounded)
                .Select(item => new { item.OrganizationId, item.TriggerId })
                .ToList();

            foreach (var candidate in candidates)
            {
                var trigger = ReadTriggerById(context, candidate.OrganizationId, candidate.TriggerId!);
                if (trigger is null || !trigger.Enabled
                    || !string.Equals(trigger.Kind, RuleTriggerKinds.Time, StringComparison.Ordinal))
                {
                    continue;
                }

                if (trigger.Status is TriggerStatuses.Due or TriggerStatuses.Running)
                {
                    if (trigger.LeaseExpiresAt is null || trigger.LeaseExpiresAt > now)
                    {
                        continue;
                    }

                    if (trigger.ClaimedScheduledFor is null)
                    {
                        ResetOrphanTrigger(context, trigger, now);
                        continue;
                    }

                    var reclaimed = ReclaimExistingSlot(
                        context, trigger, trigger.ClaimedScheduledFor.Value,
                        leaseOwner, leaseExpiresAt, now, isRetry: false);
                    if (reclaimed is not null)
                    {
                        claimed.Add(reclaimed);
                    }

                    continue;
                }

                if (trigger.NextDueAt is null || trigger.NextDueAt > now)
                {
                    continue;
                }

                if (string.Equals(trigger.Status, TriggerStatuses.Failed, StringComparison.Ordinal)
                    && trigger.ClaimedScheduledFor is not null)
                {
                    var retried = ReclaimExistingSlot(
                        context, trigger, trigger.ClaimedScheduledFor.Value,
                        leaseOwner, leaseExpiresAt, now, isRetry: true);
                    if (retried is not null)
                    {
                        claimed.Add(retried);
                    }

                    continue;
                }

                var next = ClaimNewSlot(
                    context, trigger, leaseOwner, leaseExpiresAt, now);
                if (next is not null)
                {
                    claimed.Add(next);
                }
            }

            context.SaveChanges();
            tx.Commit();
        }

        return claimed;
    }

    public bool StartClaimedTimeTrigger(
        string organizationId,
        string triggerId,
        string leaseToken,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(triggerId, "triggerId");
        RequireIdentifier(leaseToken, "leaseToken");
        lock (_gate)
        {
            using var context = CreateContext(organizationId);
            using var tx = context.Database.BeginTransaction();
            var entity = context.Triggers.SingleOrDefault(item =>
                item.OrganizationId == organizationId && item.TriggerId == triggerId
                && item.Kind == RuleTriggerKinds.Time && item.Enabled == 1
                && item.Status == TriggerStatuses.Due
                && item.LeaseToken == leaseToken
                && item.LeaseExpiresAt != null);
            if (entity is null || ParseTimestamp(entity.LeaseExpiresAt!) <= now)
            {
                return false;
            }

            entity.Status = TriggerStatuses.Running;
            entity.UpdatedAt = Timestamp(now);
            context.SaveChanges();
            tx.Commit();
            return true;
        }
    }

    private ClaimedTimeTriggerRecord? ClaimNewSlot(
        OperationsDbContext context,
        RuleTriggerRecord trigger,
        string leaseOwner,
        DateTimeOffset leaseExpiresAt,
        DateTimeOffset now)
    {
        var definition = trigger.Definition;
        var policy = trigger.CatchUpPolicy;
        var remaining = 0;
        DateTimeOffset slot;
        DateTimeOffset? nextDue;
        if (!RuleTimeSchedules.IsRecurring(definition))
        {
            slot = trigger.NextDueAt!.Value;
            nextDue = null;
        }
        else if (trigger.CatchUpRemaining > 0)
        {
            slot = trigger.NextDueAt!.Value;
            remaining = Math.Max(0, trigger.CatchUpRemaining - 1);
            nextDue = remaining > 0
                ? RuleTimeSchedules.NextRecurringSlot(definition, slot)
                : NextFutureSlot(definition, slot, now);
        }
        else
        {
            var limit = Math.Clamp(trigger.CatchUpLimit, 1, 100);
            var plan = PlanDueSlots(definition, trigger.NextDueAt!.Value, now, limit);
            if (plan is null)
            {
                return null;
            }

            if (string.Equals(policy, TriggerCatchUpPolicies.Skip, StringComparison.Ordinal))
            {
                RecordSkippedSlotRange(
                    context, trigger, policy, plan.First, plan.Latest, plan.TotalCount, now);
                AdvanceTriggerWithoutFire(
                    context, trigger, NextFutureSlot(definition, plan.Latest, now)!.Value, now);
                return null;
            }

            if (string.Equals(policy, TriggerCatchUpPolicies.All, StringComparison.Ordinal))
            {
                var evaluate = (int)Math.Min(plan.TotalCount, limit);
                if (plan.TotalCount > evaluate)
                {
                    var lastEvaluated = plan.Oldest[evaluate - 1];
                    var firstSkipped = RuleTimeSchedules.NextRecurringSlot(definition, lastEvaluated)!.Value;
                    RecordSkippedSlotRange(
                        context, trigger, policy, firstSkipped, plan.Latest,
                        plan.TotalCount - evaluate, now);
                }

                slot = plan.Oldest[0];
                remaining = evaluate - 1;
                nextDue = evaluate > 1
                    ? plan.Oldest[1]
                    : NextFutureSlot(definition, plan.Latest, now);
            }
            else
            {
                if (plan.TotalCount > 1)
                {
                    RecordSkippedSlotRange(
                        context, trigger, policy, plan.First, plan.Previous!.Value,
                        plan.TotalCount - 1, now);
                }

                slot = plan.Latest;
                nextDue = RuleTimeSchedules.NextRecurringSlot(definition, slot);
            }
        }

        var canonical = RuleTimeSchedules.Canonical(slot);
        var existingFire = ReadTriggerFire(context, trigger.TriggerId, canonical);
        if (existingFire is not null
            && !string.Equals(existingFire.Status, "claimed", StringComparison.Ordinal))
        {
            FinalizeExistingFire(context, trigger, existingFire, nextDue, now);
            return null;
        }

        var parts = LoadRuleVersionParts(
            context, trigger.OrganizationId, trigger.RuleId, trigger.RuleVersion);
        var token = Guid.NewGuid().ToString("N");
        var runKey = $"trigger:{trigger.TriggerId}:{canonical}";
        var run = context.RuleRuns.SingleOrDefault(item =>
            item.OrganizationId == trigger.OrganizationId && item.RuleId == trigger.RuleId
            && item.RuleVersion == trigger.RuleVersion && item.TriggerOrEventKey == runKey);
        if (run is null)
        {
            run = new RuleRunEntity
            {
                RuleRunId = OperationsIds.NewRuleRun(),
                OrganizationId = trigger.OrganizationId,
                RuleId = trigger.RuleId,
                RuleVersion = trigger.RuleVersion,
                TriggerId = trigger.TriggerId,
                TriggerOrEventKey = runKey,
                StateReadAt = Timestamp(now),
                Status = RuleRunStatuses.Running,
                ActionResultsJson = "[]",
                AttemptCount = 1,
                AutomationIdentityId = parts.AutomationIdentityId,
                ClaimOwner = leaseOwner,
                LeaseToken = token,
                LeaseExpiresAt = Timestamp(leaseExpiresAt),
                CreatedAt = Timestamp(now),
                UpdatedAt = Timestamp(now),
            };
            context.RuleRuns.Add(run);
            context.SaveChanges();
        }
        else if (run.Status is RuleRunStatuses.Succeeded or RuleRunStatuses.NotMatched or RuleRunStatuses.Failed)
        {
            var fireExisting = ReadTriggerFire(context, trigger.TriggerId, canonical);
            if (fireExisting is not null)
            {
                FinalizeExistingFire(context, trigger, fireExisting, nextDue, now);
                return null;
            }
        }

        var runRecord = ToRuleRun(run, []);
        var fire = new TriggerFireEntity
        {
            TriggerFireId = OperationsIds.NewTriggerFire(),
            OrganizationId = trigger.OrganizationId,
            TriggerId = trigger.TriggerId,
            ScheduledFor = canonical,
            Status = "claimed",
            RuleRunId = run.RuleRunId,
            LeaseToken = token,
            CreatedAt = Timestamp(now),
            UpdatedAt = Timestamp(now),
        };
        context.TriggerFires.Add(fire);
        var entity = context.Triggers.Single(item =>
            item.OrganizationId == trigger.OrganizationId && item.TriggerId == trigger.TriggerId);
        if (entity.Enabled != 1 || entity.Status is not (TriggerStatuses.Scheduled or TriggerStatuses.Failed))
        {
            return null;
        }

        entity.Status = TriggerStatuses.Due;
        entity.NextDueAt = TimestampOrNull(nextDue);
        entity.ClaimedBy = leaseOwner;
        entity.ClaimedAt = Timestamp(now);
        entity.ClaimedScheduledFor = canonical;
        entity.LeaseToken = token;
        entity.LeaseExpiresAt = Timestamp(leaseExpiresAt);
        entity.AttemptCount = 0;
        entity.FailureCode = null;
        entity.CatchUpRemaining = remaining;
        entity.UpdatedAt = Timestamp(now);
        context.SaveChanges();
        var updated = ReadTriggerById(context, trigger.OrganizationId, trigger.TriggerId);
        return updated is null ? null : new ClaimedTimeTriggerRecord(runRecord, updated);
    }

    private ClaimedTimeTriggerRecord? ReclaimExistingSlot(
        OperationsDbContext context,
        RuleTriggerRecord trigger,
        DateTimeOffset slot,
        string leaseOwner,
        DateTimeOffset leaseExpiresAt,
        DateTimeOffset now,
        bool isRetry)
    {
        var canonical = RuleTimeSchedules.Canonical(slot);
        var fire = ReadTriggerFire(context, trigger.TriggerId, canonical);
        var runKey = $"trigger:{trigger.TriggerId}:{canonical}";
        var run = fire?.RuleRunId is not null
            ? ReadRuleRunById(context, fire.RuleRunId, false)
            : ReadRuleRunByKey(
                context, trigger.OrganizationId, trigger.RuleId, trigger.RuleVersion, runKey);
        if (run is null)
        {
            ResetOrphanTrigger(context, trigger, now);
            return null;
        }

        if (run.Status is RuleRunStatuses.Succeeded or RuleRunStatuses.NotMatched)
        {
            if (fire is null)
            {
                fire = InsertFireForRun(context, trigger, canonical, run, now);
            }

            if (string.Equals(run.Outcome, "reference_skipped", StringComparison.Ordinal)
                && run.FailureCode is not null)
            {
                FinalizeReferenceSkipInTransaction(context, trigger, fire, run.FailureCode, now);
            }
            else
            {
                FinalizeSuccessInTransaction(context, trigger, fire, run, now);
            }

            return null;
        }

        if (string.Equals(run.Status, RuleRunStatuses.Failed, StringComparison.Ordinal) && !isRetry)
        {
            if (fire is null)
            {
                fire = InsertFireForRun(context, trigger, canonical, run, now);
            }

            var runFailure = run.FailureCode ?? "action.failed";
            if (runFailure is "reference.missing" or "reference.changed")
            {
                FinalizeReferenceSkipInTransaction(context, trigger, fire, runFailure, now);
                return null;
            }

            FinalizeFailureInTransaction(
                context, trigger, fire, run, runFailure,
                retryable: !string.Equals(run.FailureCode, "action.denied", StringComparison.Ordinal),
                now);
            return null;
        }

        var token = Guid.NewGuid().ToString("N");
        var runEntity = context.RuleRuns.Single(item => item.RuleRunId == run.RuleRunId);
        runEntity.Status = RuleRunStatuses.Running;
        runEntity.ClaimOwner = leaseOwner;
        runEntity.LeaseToken = token;
        runEntity.LeaseExpiresAt = Timestamp(leaseExpiresAt);
        runEntity.AttemptCount += 1;
        runEntity.UpdatedAt = Timestamp(now);
        var fireRow = context.TriggerFires.SingleOrDefault(item =>
            item.OrganizationId == trigger.OrganizationId && item.TriggerId == trigger.TriggerId
            && item.ScheduledFor == canonical);
        if (fireRow is not null)
        {
            fireRow.Status = "claimed";
            fireRow.LeaseToken = token;
            fireRow.UpdatedAt = Timestamp(now);
        }

        var entity = context.Triggers.Single(item =>
            item.OrganizationId == trigger.OrganizationId && item.TriggerId == trigger.TriggerId);
        entity.Status = TriggerStatuses.Due;
        entity.NextDueAt = null;
        entity.ClaimedBy = leaseOwner;
        entity.ClaimedAt = Timestamp(now);
        entity.LeaseToken = token;
        entity.LeaseExpiresAt = Timestamp(leaseExpiresAt);
        entity.UpdatedAt = Timestamp(now);
        context.SaveChanges();
        var updated = ReadTriggerById(context, trigger.OrganizationId, trigger.TriggerId);
        var claimedRun = ReadRuleRunById(context, run.RuleRunId, false);
        return updated is null || claimedRun is null
            ? null
            : new ClaimedTimeTriggerRecord(claimedRun, updated);
    }

    private static void ResetOrphanTrigger(
        OperationsDbContext context,
        RuleTriggerRecord trigger,
        DateTimeOffset now)
    {
        var entity = context.Triggers.SingleOrDefault(item =>
            item.OrganizationId == trigger.OrganizationId && item.TriggerId == trigger.TriggerId);
        if (entity is null)
        {
            return;
        }

        entity.Status = entity.Enabled == 1 ? TriggerStatuses.Scheduled : TriggerStatuses.Disabled;
        entity.ClaimedBy = null;
        entity.ClaimedAt = null;
        entity.ClaimedScheduledFor = null;
        entity.LeaseToken = null;
        entity.LeaseExpiresAt = null;
        entity.UpdatedAt = Timestamp(now);
    }

    private static DateTimeOffset? NextFutureSlot(
        RuleTriggerDefinition definition,
        DateTimeOffset from,
        DateTimeOffset now)
    {
        if (definition.IntervalSeconds is null)
        {
            return RuleTimeSchedules.IsRecurring(definition)
                ? RuleTimeSchedules.NextWeekly(now, definition, inclusive: false)
                : null;
        }

        var interval = definition.IntervalSeconds.Value;
        var start = from.ToUniversalTime();
        if (start > now)
        {
            return start;
        }

        var steps = (long)Math.Floor((now - start).TotalSeconds / interval) + 1;
        return start.AddSeconds(steps * interval);
    }

    private static DueSlotPlan? PlanDueSlots(
        RuleTriggerDefinition definition,
        DateTimeOffset firstDue,
        DateTimeOffset now,
        int oldestLimit)
    {
        var first = firstDue.ToUniversalTime();
        if (first > now)
        {
            return null;
        }

        if (definition.IntervalSeconds is { } interval)
        {
            var intervalTicks = TimeSpan.FromSeconds(interval).Ticks;
            var total = (now - first).Ticks / intervalTicks + 1;
            var latest = first.AddTicks(intervalTicks * (total - 1));
            var previous = total > 1 ? latest.Subtract(TimeSpan.FromSeconds(interval)) : (DateTimeOffset?)null;
            var oldestCount = (int)Math.Min(total, Math.Max(0, oldestLimit));
            var oldest = new List<DateTimeOffset>(oldestCount);
            for (var index = 0; index < oldestCount; index++)
            {
                oldest.Add(first.AddTicks(intervalTicks * index));
            }

            return new DueSlotPlan(first, latest, previous, total, oldest);
        }

        long weeklyCount = 0;
        var weeklyOldest = new List<DateTimeOffset>();
        DateTimeOffset? weeklyLatest = null;
        DateTimeOffset? previousWeekly = null;
        DateTimeOffset? current = first;
        while (current is not null && current.Value <= now)
        {
            weeklyCount++;
            if (weeklyOldest.Count < oldestLimit)
            {
                weeklyOldest.Add(current.Value);
            }

            previousWeekly = weeklyLatest;
            weeklyLatest = current.Value;
            current = RuleTimeSchedules.NextRecurringSlot(definition, current.Value);
        }

        return weeklyLatest is null || weeklyCount == 0
            ? null
            : new DueSlotPlan(first, weeklyLatest.Value, weeklyCount > 1 ? previousWeekly : null,
                weeklyCount, weeklyOldest);
    }

    public RuleTriggerRecord? CompleteTimeTriggerSuccess(
        string organizationId,
        string triggerId,
        string leaseToken,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(triggerId, "triggerId");
        RequireIdentifier(leaseToken, "leaseToken");
        lock (_gate)
        {
            using var context = CreateContext(organizationId);
            using var tx = context.Database.BeginTransaction();
            var trigger = ReadTriggerById(context, organizationId, triggerId);
            if (!CanComplete(trigger, leaseToken, now))
            {
                return null;
            }

            var fire = FindFireByRunOrSlot(context, organizationId, trigger!, null);
            var run = fire?.RuleRunId is null ? null : ReadRuleRunById(context, fire.RuleRunId, false);
            if (fire is null || run is null
                || run.Status is not (RuleRunStatuses.Succeeded or RuleRunStatuses.NotMatched))
            {
                return null;
            }

            FinalizeSuccessInTransaction(context, trigger!, fire, run, now);
            context.SaveChanges();
            var updated = ReadTriggerById(context, organizationId, triggerId);
            tx.Commit();
            return updated;
        }
    }

    public RuleTriggerRecord? CompleteTimeTriggerFailure(
        string organizationId,
        string triggerId,
        string leaseToken,
        string failureCode,
        bool retryable,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(triggerId, "triggerId");
        RequireIdentifier(leaseToken, "leaseToken");
        lock (_gate)
        {
            using var context = CreateContext(organizationId);
            using var tx = context.Database.BeginTransaction();
            var trigger = ReadTriggerById(context, organizationId, triggerId);
            if (!CanComplete(trigger, leaseToken, now))
            {
                return null;
            }

            var fire = FindFireByRunOrSlot(context, organizationId, trigger!, null);
            var run = fire?.RuleRunId is null ? null : ReadRuleRunById(context, fire.RuleRunId, false);
            if (fire is null || run is null)
            {
                return null;
            }

            FinalizeFailureInTransaction(context, trigger!, fire, run, failureCode, retryable, now);
            context.SaveChanges();
            var updated = ReadTriggerById(context, organizationId, triggerId);
            tx.Commit();
            return updated;
        }
    }

    public RuleTriggerRecord? CompleteTimeTriggerReferenceSkipped(
        string organizationId,
        string triggerId,
        string leaseToken,
        string failureCode,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(triggerId, "triggerId");
        RequireIdentifier(leaseToken, "leaseToken");
        lock (_gate)
        {
            using var context = CreateContext(organizationId);
            using var tx = context.Database.BeginTransaction();
            var trigger = ReadTriggerById(context, organizationId, triggerId);
            if (!CanComplete(trigger, leaseToken, now))
            {
                return null;
            }

            var fire = FindFireByRunOrSlot(context, organizationId, trigger!, null);
            if (fire is null)
            {
                return null;
            }

            FinalizeReferenceSkipInTransaction(context, trigger!, fire, failureCode, now);
            context.SaveChanges();
            var updated = ReadTriggerById(context, organizationId, triggerId);
            tx.Commit();
            return updated;
        }
    }

    private static bool CanComplete(RuleTriggerRecord? trigger, string leaseToken, DateTimeOffset now) =>
        trigger is not null
        && trigger.Status is TriggerStatuses.Due or TriggerStatuses.Running
        && string.Equals(trigger.LeaseToken, leaseToken, StringComparison.Ordinal)
        && trigger.LeaseExpiresAt is not null
        && trigger.LeaseExpiresAt > now;

    private static void FinalizeExistingFire(
        OperationsDbContext context,
        RuleTriggerRecord trigger,
        TriggerFireRecord fire,
        DateTimeOffset? nextDue,
        DateTimeOffset now)
    {
        var run = fire.RuleRunId is null ? null : ReadRuleRunById(context, fire.RuleRunId, false);
        var entity = context.Triggers.Single(item =>
            item.OrganizationId == trigger.OrganizationId && item.TriggerId == trigger.TriggerId);
        if (run is not null
            && run.Status is RuleRunStatuses.Succeeded or RuleRunStatuses.NotMatched)
        {
            entity.Status = RuleTimeSchedules.IsRecurring(trigger.Definition)
                ? TriggerStatuses.Scheduled
                : TriggerStatuses.Succeeded;
            entity.NextDueAt = TimestampOrNull(nextDue);
            entity.LastFiredAt = Timestamp(now);
            entity.LastOutcome = run.Outcome ?? "succeeded";
            entity.FailureCode = null;
            entity.AttemptCount = 0;
            entity.ClaimedBy = null;
            entity.ClaimedAt = null;
            entity.ClaimedScheduledFor = null;
            entity.LeaseToken = null;
            entity.LeaseExpiresAt = null;
            entity.UpdatedAt = Timestamp(now);
            return;
        }

        entity.Status = TriggerStatuses.Failed;
        entity.NextDueAt = null;
        entity.FailureCode = fire.FailureCode ?? "slot.already_resolved";
        entity.LastOutcome = "failed";
        entity.ClaimedBy = null;
        entity.ClaimedAt = null;
        entity.ClaimedScheduledFor = fire.ScheduledFor;
        entity.LeaseToken = null;
        entity.LeaseExpiresAt = null;
        entity.UpdatedAt = Timestamp(now);
    }

    private static TriggerFireRecord InsertFireForRun(
        OperationsDbContext context,
        RuleTriggerRecord trigger,
        string canonical,
        RuleRunRecord run,
        DateTimeOffset now)
    {
        var existing = context.TriggerFires.SingleOrDefault(item =>
            item.TriggerId == trigger.TriggerId && item.ScheduledFor == canonical);
        if (existing is null)
        {
            existing = new TriggerFireEntity
            {
                TriggerFireId = OperationsIds.NewTriggerFire(),
                OrganizationId = trigger.OrganizationId,
                TriggerId = trigger.TriggerId,
                ScheduledFor = canonical,
                Status = "claimed",
                RuleRunId = run.RuleRunId,
                CreatedAt = Timestamp(now),
                UpdatedAt = Timestamp(now),
            };
            context.TriggerFires.Add(existing);
            context.SaveChanges();
        }

        return ToTriggerFire(existing);
    }

    private static void FinalizeSuccessInTransaction(
        OperationsDbContext context,
        RuleTriggerRecord trigger,
        TriggerFireRecord fire,
        RuleRunRecord run,
        DateTimeOffset now)
    {
        var status = string.Equals(run.Status, RuleRunStatuses.Succeeded, StringComparison.Ordinal)
            ? "succeeded" : "not_matched";
        var fireEntity = context.TriggerFires.Single(item =>
            item.OrganizationId == trigger.OrganizationId && item.TriggerFireId == fire.TriggerFireId);
        fireEntity.Status = status;
        fireEntity.Outcome = run.Outcome;
        fireEntity.FailureCode = null;
        fireEntity.LeaseToken = null;
        fireEntity.UpdatedAt = Timestamp(now);

        var recurring = RuleTimeSchedules.IsRecurring(trigger.Definition);
        var nextDue = recurring
            ? trigger.NextDueAt
                ?? RuleTimeSchedules.NextRecurringSlot(trigger.Definition, ParseTimestamp(fire.ScheduledFor))
            : null;
        var entity = context.Triggers.Single(item =>
            item.OrganizationId == trigger.OrganizationId && item.TriggerId == trigger.TriggerId);
        entity.Status = recurring ? TriggerStatuses.Scheduled : TriggerStatuses.Succeeded;
        entity.NextDueAt = TimestampOrNull(nextDue);
        entity.LastFiredAt = Timestamp(now);
        entity.LastOutcome = run.Outcome ?? "succeeded";
        entity.FailureCode = null;
        entity.AttemptCount = 0;
        entity.ClaimedBy = null;
        entity.ClaimedAt = null;
        entity.ClaimedScheduledFor = null;
        entity.LeaseToken = null;
        entity.LeaseExpiresAt = null;
        entity.UpdatedAt = Timestamp(now);
        InsertBusinessEvent(
            context, trigger.OrganizationId, "trigger.fired", "trigger", trigger.TriggerId,
            BusinessEventSources.Internal, run.RuleRunId,
            $"trigger:{trigger.TriggerId}:{fire.ScheduledFor}:trigger.fired",
            JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                ["ruleRunId"] = run.RuleRunId,
                ["outcome"] = run.Outcome ?? "succeeded",
            }, OperationsJson.Options),
            now, now);
    }

    private static void FinalizeReferenceSkipInTransaction(
        OperationsDbContext context,
        RuleTriggerRecord trigger,
        TriggerFireRecord fire,
        string failureCode,
        DateTimeOffset now)
    {
        var fireEntity = context.TriggerFires.Single(item =>
            item.OrganizationId == trigger.OrganizationId && item.TriggerFireId == fire.TriggerFireId);
        fireEntity.Status = "skipped";
        fireEntity.Outcome = "reference_skipped";
        fireEntity.FailureCode = failureCode;
        fireEntity.LeaseToken = null;
        fireEntity.UpdatedAt = Timestamp(now);
        var entity = context.Triggers.Single(item =>
            item.OrganizationId == trigger.OrganizationId && item.TriggerId == trigger.TriggerId);
        entity.Status = TriggerStatuses.Cancelled;
        entity.NextDueAt = null;
        entity.LastOutcome = "skipped";
        entity.FailureCode = failureCode;
        entity.AttemptCount = 0;
        entity.ClaimedBy = null;
        entity.ClaimedAt = null;
        entity.ClaimedScheduledFor = null;
        entity.LeaseToken = null;
        entity.LeaseExpiresAt = null;
        entity.UpdatedAt = Timestamp(now);
    }

    private static void FinalizeFailureInTransaction(
        OperationsDbContext context,
        RuleTriggerRecord trigger,
        TriggerFireRecord fire,
        RuleRunRecord run,
        string failureCode,
        bool retryable,
        DateTimeOffset now)
    {
        var fireEntity = context.TriggerFires.Single(item =>
            item.OrganizationId == trigger.OrganizationId && item.TriggerFireId == fire.TriggerFireId);
        fireEntity.Status = "failed";
        fireEntity.Outcome = "failed";
        fireEntity.FailureCode = failureCode;
        fireEntity.LeaseToken = null;
        fireEntity.UpdatedAt = Timestamp(now);
        var attempts = trigger.AttemptCount + 1;
        var canRetry = retryable && attempts < trigger.RetryMaxAttempts;
        DateTimeOffset? nextDue = null;
        if (canRetry)
        {
            var backoff = trigger.RetryBaseSeconds * (long)Math.Pow(2, Math.Min(attempts - 1, 10));
            backoff = Math.Min(backoff, RuleTimeSchedules.MaxRetryBackoffSeconds);
            nextDue = now.AddSeconds(backoff);
        }

        var entity = context.Triggers.Single(item =>
            item.OrganizationId == trigger.OrganizationId && item.TriggerId == trigger.TriggerId);
        entity.Status = TriggerStatuses.Failed;
        entity.NextDueAt = TimestampOrNull(nextDue);
        entity.LastFiredAt = Timestamp(now);
        entity.LastOutcome = "failed";
        entity.FailureCode = failureCode;
        entity.AttemptCount = attempts;
        entity.ClaimedBy = null;
        entity.ClaimedAt = null;
        entity.ClaimedScheduledFor = fire.ScheduledFor;
        entity.LeaseToken = null;
        entity.LeaseExpiresAt = null;
        entity.UpdatedAt = Timestamp(now);
        if (attempts == 1)
        {
            InsertBusinessEvent(
                context, trigger.OrganizationId, "trigger.failed", "trigger", trigger.TriggerId,
                BusinessEventSources.Internal, run.RuleRunId,
                $"trigger:{trigger.TriggerId}:{fire.ScheduledFor}:trigger.failed",
                JsonSerializer.Serialize(new Dictionary<string, object?>
                {
                    ["ruleRunId"] = run.RuleRunId,
                    ["reasonCode"] = failureCode,
                }, OperationsJson.Options),
                now, now);
        }
    }

    private static void RecordSkippedSlotRange(
        OperationsDbContext context,
        RuleTriggerRecord trigger,
        string policy,
        DateTimeOffset first,
        DateTimeOffset last,
        long count,
        DateTimeOffset now)
    {
        if (count <= 0)
        {
            return;
        }

        var payload = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["policy"] = policy,
            ["skippedCount"] = count,
            ["firstSkippedFor"] = RuleTimeSchedules.Canonical(first),
            ["lastSkippedFor"] = RuleTimeSchedules.Canonical(last),
        }, OperationsJson.Options);
        InsertBusinessEvent(
            context, trigger.OrganizationId, "trigger.slot_skipped", "trigger", trigger.TriggerId,
            BusinessEventSources.Internal, null,
            $"trigger:{trigger.TriggerId}:{RuleTimeSchedules.Canonical(last)}:trigger.slot_skipped",
            payload, now, now);
        var entity = context.Triggers.Single(item =>
            item.OrganizationId == trigger.OrganizationId && item.TriggerId == trigger.TriggerId);
        entity.LastSkippedCount = (int)Math.Min(count, int.MaxValue);
        entity.LastSkippedFirstFor = Timestamp(first);
        entity.LastSkippedLastFor = Timestamp(last);
        entity.UpdatedAt = Timestamp(now);
    }

    private static void AdvanceTriggerWithoutFire(
        OperationsDbContext context,
        RuleTriggerRecord trigger,
        DateTimeOffset nextDue,
        DateTimeOffset now)
    {
        var entity = context.Triggers.Single(item =>
            item.OrganizationId == trigger.OrganizationId && item.TriggerId == trigger.TriggerId);
        entity.NextDueAt = Timestamp(nextDue);
        entity.UpdatedAt = Timestamp(now);
    }

    private sealed record DueSlotPlan(
        DateTimeOffset First,
        DateTimeOffset Latest,
        DateTimeOffset? Previous,
        long TotalCount,
        IReadOnlyList<DateTimeOffset> Oldest);
}
