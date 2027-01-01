using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace CronusFlow.Operations.Data;

internal sealed partial class RulesRepository
{
    public RelativeReferenceResolution? ResolveRelativeReference(string organizationId, RuleRecord rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        var definition = rule.Trigger.Definition;
        if (!RuleTimeSchedules.IsRelative(definition))
        {
            return null;
        }

        RequireOrganization(organizationId);
        using var context = CreateContext(organizationId);
        return ResolveRelativeReference(
            context, organizationId, definition, rule.Actions, rule.Conditions);
    }

    private RelativeReferenceResolution? ResolveRelativeReference(
        OperationsDbContext context,
        string organizationId,
        RuleTriggerDefinition definition,
        IReadOnlyList<RuleActionDefinition> actions,
        IReadOnlyList<RuleConditionDefinition> conditions)
    {
        if (definition.Reference is null
            || !TryResolveRelativeTarget(definition, actions, conditions, out var subjectType, out var targetId))
        {
            return null;
        }

        if (string.Equals(subjectType, "work_item", StringComparison.Ordinal))
        {
            var item = context.WorkItems.AsNoTracking().SingleOrDefault(row =>
                row.OrganizationId == organizationId && row.WorkItemId == targetId);
            if (item is null)
            {
                return null;
            }

            return new RelativeReferenceResolution(
                ParseTimestampOrNull(item.DueAt),
                "work_item",
                targetId,
                item.OperationId);
        }

        var commitment = context.Commitments.AsNoTracking().SingleOrDefault(row =>
            row.OrganizationId == organizationId && row.CommitmentId == targetId);
        if (commitment is null)
        {
            return null;
        }

        var instant = definition.Reference switch
        {
            "commitment.service_window_start" => ParseTimestampOrNull(commitment.ServiceWindowStart),
            "commitment.service_window_end" => ParseTimestampOrNull(commitment.ServiceWindowEnd),
            _ => ParseTimestampOrNull(commitment.DueAt),
        };
        return new RelativeReferenceResolution(instant, "commitment", targetId, commitment.OperationId);
    }

    private static bool TryResolveRelativeTarget(
        RuleTriggerDefinition definition,
        IReadOnlyList<RuleActionDefinition> actions,
        IReadOnlyList<RuleConditionDefinition> conditions,
        out string subjectType,
        out string targetId)
    {
        subjectType = definition.Reference!.StartsWith("work_item.", StringComparison.Ordinal)
            ? "work_item"
            : "commitment";
        targetId = definition.ReferenceId ?? string.Empty;
        if (!string.IsNullOrWhiteSpace(targetId))
        {
            return true;
        }

        var key = subjectType == "work_item" ? "workItemId" : "commitmentId";
        foreach (var action in actions)
        {
            if (action.Target is not null
                && action.Target.TryGetValue(key, out var value)
                && value.ValueKind == JsonValueKind.String
                && !string.IsNullOrWhiteSpace(value.GetString()))
            {
                targetId = value.GetString()!.Trim();
                return true;
            }
        }

        var path = $"{subjectType}.id";
        foreach (var condition in conditions)
        {
            if (string.Equals(condition.Path, path, StringComparison.Ordinal)
                && string.Equals(condition.Operator, "==", StringComparison.Ordinal)
                && condition.Value is { ValueKind: JsonValueKind.String } value
                && !string.IsNullOrWhiteSpace(value.GetString()))
            {
                targetId = value.GetString()!.Trim();
                return true;
            }
        }

        targetId = string.Empty;
        return false;
    }

    private void InitializeTriggerSchedule(
        OperationsDbContext context,
        TriggerEntity trigger,
        RuleTriggerDefinition definition,
        IReadOnlyList<RuleActionDefinition> actions,
        IReadOnlyList<RuleConditionDefinition> conditions,
        bool enabled,
        DateTimeOffset now)
    {
        if (!string.Equals(definition.Kind, RuleTriggerKinds.Time, StringComparison.Ordinal))
        {
            trigger.Status = enabled ? TriggerStatuses.Scheduled : TriggerStatuses.Disabled;
            trigger.NextDueAt = null;
            trigger.LeaseToken = null;
            trigger.LeaseExpiresAt = null;
            trigger.UpdatedAt = Timestamp(now);
            return;
        }

        if (!enabled)
        {
            trigger.Status = TriggerStatuses.Disabled;
            trigger.NextDueAt = null;
            trigger.ClaimedBy = null;
            trigger.ClaimedAt = null;
            trigger.ClaimedScheduledFor = null;
            trigger.LeaseToken = null;
            trigger.LeaseExpiresAt = null;
            trigger.CatchUpRemaining = 0;
            trigger.UpdatedAt = Timestamp(now);
            return;
        }

        DateTimeOffset? nextDue;
        DateTimeOffset? referenceAt = null;
        string? failureCode = null;
        if (RuleTimeSchedules.IsRelative(definition))
        {
            var resolved = ResolveRelativeReference(
                context, trigger.OrganizationId, definition, actions, conditions);
            if (resolved?.Instant is { } instant)
            {
                referenceAt = instant;
                nextDue = instant.AddSeconds(definition.OffsetSeconds!.Value);
            }
            else
            {
                nextDue = null;
                failureCode = "reference.missing";
            }
        }
        else
        {
            nextDue = RuleTimeSchedules.InitialDue(definition, now);
            if (nextDue is null)
            {
                failureCode = "schedule.invalid";
            }
        }

        trigger.Status = failureCode is null ? TriggerStatuses.Scheduled : TriggerStatuses.Failed;
        trigger.NextDueAt = TimestampOrNull(nextDue);
        trigger.ScheduledReferenceAt = TimestampOrNull(referenceAt);
        trigger.LastOutcome = failureCode is null ? null : "failed";
        trigger.FailureCode = failureCode;
        trigger.AttemptCount = 0;
        trigger.ClaimedBy = null;
        trigger.ClaimedAt = null;
        trigger.ClaimedScheduledFor = null;
        trigger.LeaseToken = null;
        trigger.LeaseExpiresAt = null;
        trigger.CatchUpRemaining = 0;
        trigger.UpdatedAt = Timestamp(now);
        if (failureCode is not null)
        {
            InsertBusinessEvent(
                context,
                trigger.OrganizationId,
                "trigger.failed",
                "trigger",
                trigger.TriggerId!,
                BusinessEventSources.Internal,
                null,
                $"trigger:{trigger.TriggerId}:{RuleTimeSchedules.Canonical(now)}:trigger.failed",
                JsonSerializer.Serialize(
                    new Dictionary<string, object?> { ["reasonCode"] = failureCode },
                    OperationsJson.Options),
                now,
                now);
        }
    }

    public TriggerFireRecord? GetTriggerFire(
        string organizationId,
        string triggerId,
        DateTimeOffset scheduledFor)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(triggerId, "triggerId");
        using var context = CreateContext(organizationId);
        return ReadTriggerFire(context, triggerId, RuleTimeSchedules.Canonical(scheduledFor));
    }

    private static TriggerFireRecord? ReadTriggerFire(
        OperationsDbContext context,
        string triggerId,
        string canonicalScheduledFor)
    {
        var row = context.TriggerFires.AsNoTracking().SingleOrDefault(item =>
            item.TriggerId == triggerId && item.ScheduledFor == canonicalScheduledFor);
        return row is null ? null : ToTriggerFire(row);
    }

    private static TriggerFireRecord ToTriggerFire(TriggerFireEntity row) =>
        new(
            row.TriggerFireId!,
            row.OrganizationId,
            row.TriggerId,
            row.ScheduledFor,
            row.Status,
            row.RuleRunId,
            row.LeaseToken,
            row.FailureCode,
            row.Outcome,
            ParseTimestamp(row.CreatedAt),
            ParseTimestamp(row.UpdatedAt));

    private static TriggerFireRecord? FindFireByRunOrSlot(
        OperationsDbContext context,
        string organizationId,
        RuleTriggerRecord trigger,
        string? runId)
    {
        var slot = trigger.ClaimedScheduledFor is { } claimed
            ? RuleTimeSchedules.Canonical(claimed)
            : null;
        var row = context.TriggerFires.AsNoTracking()
            .Where(item => item.OrganizationId == organizationId
                && item.TriggerId == trigger.TriggerId
                && (runId == null || item.RuleRunId == runId)
                && (slot == null || item.ScheduledFor == slot))
            .OrderByDescending(item => item.CreatedAt)
            .FirstOrDefault();
        return row is null ? null : ToTriggerFire(row);
    }

    private static RuleVersionParts LoadRuleVersionParts(
        OperationsDbContext context,
        string organizationId,
        string ruleId,
        int ruleVersion)
    {
        var row = context.RuleVersions.AsNoTracking().SingleOrDefault(item =>
            item.OrganizationId == organizationId && item.RuleId == ruleId
            && item.Version == ruleVersion)
            ?? throw new OperationsConflictException("The pinned rule version is missing.");
        var definition = JsonSerializer.Deserialize<RuleTriggerDefinition>(
                row.TriggerJson, RuleJson.Options)
            ?? throw new OperationsConflictException("The pinned rule trigger is invalid.");
        var conditions = JsonSerializer.Deserialize<List<RuleConditionDefinition>>(
                row.ConditionsJson, RuleJson.Options) ?? [];
        var actions = JsonSerializer.Deserialize<List<RuleActionDefinition>>(
                row.ActionsJson, RuleJson.Options) ?? [];
        return new RuleVersionParts(definition, actions, conditions, row.AutomationIdentityId);
    }

    private sealed record RuleVersionParts(
        RuleTriggerDefinition Definition,
        IReadOnlyList<RuleActionDefinition> Actions,
        IReadOnlyList<RuleConditionDefinition> Conditions,
        string AutomationIdentityId);

    public RuleTriggerRecord? SetTriggerRuntimeSettings(
        string organizationId,
        string triggerId,
        TriggerRuntimeSettingsInput input,
        DateTimeOffset? expectedUpdatedAt,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(triggerId, "triggerId");
        ArgumentNullException.ThrowIfNull(input);
        lock (_gate)
        {
            using var context = CreateContext(organizationId);
            var current = ReadTriggerById(context, organizationId, triggerId);
            if (current is null)
            {
                return null;
            }

            if (!string.Equals(current.Kind, RuleTriggerKinds.Time, StringComparison.Ordinal))
            {
                throw new OperationsValidationException(
                    "Runtime schedule settings apply only to time triggers.",
                    "operations.trigger-invalid");
            }

            EnsureUpdatedAt(current.UpdatedAt, expectedUpdatedAt);
            var policy = current.CatchUpPolicy;
            if (input.CatchUpPolicy is not null)
            {
                var clean = input.CatchUpPolicy.Trim();
                if (!TriggerCatchUpPolicies.IsValid(clean))
                {
                    throw new OperationsValidationException(
                        "catchUpPolicy must be latest, skip or all.",
                        "operations.trigger-invalid");
                }

                policy = clean;
            }

            var limit = current.CatchUpLimit;
            if (input.CatchUpLimit is not null)
            {
                if (input.CatchUpLimit < 1 || input.CatchUpLimit > 100)
                {
                    throw new OperationsValidationException(
                        "catchUpLimit must be between 1 and 100.",
                        "operations.trigger-invalid");
                }

                limit = input.CatchUpLimit.Value;
            }

            var maxAttempts = current.RetryMaxAttempts;
            if (input.RetryMaxAttempts is not null)
            {
                if (input.RetryMaxAttempts < 1 || input.RetryMaxAttempts > 10)
                {
                    throw new OperationsValidationException(
                        "retryMaxAttempts must be between 1 and 10.",
                        "operations.trigger-invalid");
                }

                maxAttempts = input.RetryMaxAttempts.Value;
            }

            var baseSeconds = current.RetryBaseSeconds;
            if (input.RetryBaseSeconds is not null)
            {
                if (input.RetryBaseSeconds < 1 || input.RetryBaseSeconds > 300)
                {
                    throw new OperationsValidationException(
                        "retryBaseSeconds must be between 1 and 300.",
                        "operations.trigger-invalid");
                }

                baseSeconds = input.RetryBaseSeconds.Value;
            }

            var entity = context.Triggers.Single(item =>
                item.OrganizationId == organizationId && item.TriggerId == triggerId);
            entity.CatchUpPolicy = policy;
            entity.CatchUpLimit = limit;
            entity.RetryMaxAttempts = maxAttempts;
            entity.RetryBaseSeconds = baseSeconds;
            entity.UpdatedAt = Timestamp(now);
            context.SaveChanges();
            return ReadTriggerById(context, organizationId, triggerId);
        }
    }

    public RuleTriggerRecord? RetryTimeTrigger(string organizationId, string triggerId, DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(triggerId, "triggerId");
        lock (_gate)
        {
            using var context = CreateContext(organizationId);
            var current = ReadTriggerById(context, organizationId, triggerId);
            if (current is null)
            {
                return null;
            }

            if (!string.Equals(current.Kind, RuleTriggerKinds.Time, StringComparison.Ordinal))
            {
                throw new OperationsValidationException(
                    "Only a time trigger can be retried.", "operations.trigger-invalid");
            }

            if (!string.Equals(current.Status, TriggerStatuses.Failed, StringComparison.Ordinal))
            {
                return null;
            }

            var entity = context.Triggers.Single(item =>
                item.OrganizationId == organizationId && item.TriggerId == triggerId);
            if (current.ClaimedScheduledFor is null)
            {
                var parts = LoadRuleVersionParts(
                    context, organizationId, current.RuleId, current.RuleVersion);
                InitializeTriggerSchedule(
                    context, entity, parts.Definition, parts.Actions, parts.Conditions, true, now);
            }
            else
            {
                entity.NextDueAt = Timestamp(now);
                entity.UpdatedAt = Timestamp(now);
            }

            context.SaveChanges();
            return ReadTriggerById(context, organizationId, triggerId);
        }
    }

    public void RestoreTriggerRuntimeState(
        string organizationId,
        string triggerId,
        RuleTriggerRecord previous)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(triggerId, "triggerId");
        ArgumentNullException.ThrowIfNull(previous);
        lock (_gate)
        {
            using var context = CreateContext(organizationId);
            var entity = context.Triggers.SingleOrDefault(item =>
                item.OrganizationId == organizationId && item.TriggerId == triggerId);
            if (entity is null)
            {
                return;
            }

            entity.Enabled = previous.Enabled ? 1 : 0;
            entity.Status = previous.Status;
            entity.NextDueAt = TimestampOrNull(previous.NextDueAt);
            entity.LastFiredAt = TimestampOrNull(previous.LastFiredAt);
            entity.CatchUpPolicy = previous.CatchUpPolicy;
            entity.CatchUpLimit = previous.CatchUpLimit;
            entity.RetryMaxAttempts = previous.RetryMaxAttempts;
            entity.RetryBaseSeconds = previous.RetryBaseSeconds;
            entity.ClaimedBy = previous.ClaimedBy;
            entity.ClaimedAt = TimestampOrNull(previous.ClaimedAt);
            entity.ClaimedScheduledFor = TimestampOrNull(previous.ClaimedScheduledFor);
            entity.LeaseToken = previous.LeaseToken;
            entity.LeaseExpiresAt = TimestampOrNull(previous.LeaseExpiresAt);
            entity.AttemptCount = previous.AttemptCount;
            entity.FailureCode = previous.FailureCode;
            entity.LastOutcome = previous.LastOutcome;
            entity.ScheduledReferenceAt = TimestampOrNull(previous.ScheduledReferenceAt);
            entity.LastSkippedCount = previous.LastSkippedCount;
            entity.LastSkippedFirstFor = TimestampOrNull(previous.LastSkippedFirstFor);
            entity.LastSkippedLastFor = TimestampOrNull(previous.LastSkippedLastFor);
            entity.CatchUpRemaining = previous.CatchUpRemaining;
            entity.UpdatedAt = Timestamp(previous.UpdatedAt);
            context.SaveChanges();
        }
    }
}
