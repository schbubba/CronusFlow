using Microsoft.EntityFrameworkCore;

namespace CronusFlow.Operations.Data;

internal sealed partial class RulesRepository
{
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

    private sealed record DueSlotPlan(
        DateTimeOffset First,
        DateTimeOffset Latest,
        DateTimeOffset? Previous,
        long TotalCount,
        IReadOnlyList<DateTimeOffset> Oldest);
}
