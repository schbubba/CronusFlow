namespace StoryForge.Operations;

/// <summary>EF-free asynchronous contract for Operations events, rules and triggers.</summary>
public interface IRulesOperationsRepository
{
    Task<IReadOnlyList<BusinessEventRecord>> ListBusinessEventsAsync(
        string organizationId,
        string? eventType = null,
        int limit = 200,
        CancellationToken cancellationToken = default);

    Task<RuleRecord?> GetRuleAsync(
        string organizationId,
        string ruleId,
        int? version = null,
        CancellationToken cancellationToken = default);

    Task<RuleDryRunResult?> DryRunRuleAsync(
        string organizationId,
        string ruleId,
        int? version,
        RuleSampleEvent sampleEvent,
        DateTimeOffset? evaluationNow,
        DateTimeOffset now,
        CancellationToken cancellationToken = default);

    Task<RuleRunRecord?> GetRuleRunAsync(
        string organizationId,
        string ruleRunId,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<RuleRunRecord>> ClaimPendingRuleRunsAsync(
        string leaseOwner,
        DateTimeOffset leaseExpiresAt,
        DateTimeOffset now,
        int limit = 20,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ClaimedTimeTriggerRecord>> ClaimDueTimeTriggersAsync(
        string leaseOwner,
        DateTimeOffset leaseExpiresAt,
        DateTimeOffset now,
        int limit = 20,
        CancellationToken cancellationToken = default);

    Task<AutomationIdentityDesignationRecord> SetAutomationIdentityDesignationAsync(
        string organizationId,
        string serviceIdentityId,
        string? designatedByUserId,
        DateTimeOffset now,
        CancellationToken cancellationToken = default);

    Task<RuleNotificationEmitResult> EmitRuleNotificationEventAsync(
        string organizationId,
        string subjectType,
        string subjectId,
        string conditionKey,
        string attentionType,
        string severity,
        string ruleId,
        string ruleRunId,
        DateTimeOffset now,
        CancellationToken cancellationToken = default);
}
