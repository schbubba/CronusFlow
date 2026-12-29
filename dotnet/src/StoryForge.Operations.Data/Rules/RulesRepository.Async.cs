using Microsoft.EntityFrameworkCore;

namespace StoryForge.Operations.Data;

internal sealed partial class RulesRepository
{
    public async Task<IReadOnlyList<BusinessEventRecord>> ListBusinessEventsAsync(
        string organizationId,
        string? eventType = null,
        int limit = 200,
        CancellationToken cancellationToken = default)
    {
        RequireOrganization(organizationId);
        cancellationToken.ThrowIfCancellationRequested();
        var bounded = Math.Clamp(limit, 1, 200);
        using var context = CreateContext(organizationId);
        var query = context.BusinessEvents.AsNoTracking()
            .Where(item => item.OrganizationId == organizationId);
        if (!string.IsNullOrWhiteSpace(eventType))
        {
            var clean = OptionalEventFilter(eventType, "type");
            query = query.Where(item => item.EventType == clean);
        }

        var rows = await query.OrderBy(item => item.Sequence)
            .Take(bounded)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        return rows.Select(ToBusinessEvent).ToArray();
    }

    public async Task<RuleRecord?> GetRuleAsync(
        string organizationId,
        string ruleId,
        int? version = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return await Task.Run(() => GetRule(organizationId, ruleId, version), cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<RuleDryRunResult?> DryRunRuleAsync(
        string organizationId,
        string ruleId,
        int? version,
        RuleSampleEvent sampleEvent,
        DateTimeOffset? evaluationNow,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return await Task.Run(
            () => DryRunRule(organizationId, ruleId, version, sampleEvent, evaluationNow, now),
            cancellationToken).ConfigureAwait(false);
    }

    public async Task<RuleRunRecord?> GetRuleRunAsync(
        string organizationId,
        string ruleRunId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return await Task.Run(() => GetRuleRun(organizationId, ruleRunId), cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<RuleRunRecord>> ClaimPendingRuleRunsAsync(
        string leaseOwner,
        DateTimeOffset leaseExpiresAt,
        DateTimeOffset now,
        int limit = 20,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return await Task.Run(
            () => ClaimPendingRuleRuns(leaseOwner, leaseExpiresAt, now, limit),
            cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<ClaimedTimeTriggerRecord>> ClaimDueTimeTriggersAsync(
        string leaseOwner,
        DateTimeOffset leaseExpiresAt,
        DateTimeOffset now,
        int limit = 20,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return await Task.Run(
            () => ClaimDueTimeTriggers(leaseOwner, leaseExpiresAt, now, limit),
            cancellationToken).ConfigureAwait(false);
    }

    public async Task<AutomationIdentityDesignationRecord> SetAutomationIdentityDesignationAsync(
        string organizationId,
        string serviceIdentityId,
        string? designatedByUserId,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return await Task.Run(
            () => SetAutomationIdentityDesignation(
                organizationId, serviceIdentityId, designatedByUserId, now),
            cancellationToken).ConfigureAwait(false);
    }

    public async Task<RuleNotificationEmitResult> EmitRuleNotificationEventAsync(
        string organizationId,
        string subjectType,
        string subjectId,
        string conditionKey,
        string attentionType,
        string severity,
        string ruleId,
        string ruleRunId,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return await Task.Run(
            () => EmitRuleNotificationEvent(
                organizationId, subjectType, subjectId, conditionKey, attentionType,
                severity, ruleId, ruleRunId, now),
            cancellationToken).ConfigureAwait(false);
    }
}
