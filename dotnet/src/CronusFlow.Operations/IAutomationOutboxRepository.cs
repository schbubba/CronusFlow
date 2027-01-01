namespace CronusFlow.Operations;

/// <summary>
/// EF-free async contract for Operations automation, run outbox, report outbox,
/// saved views and bounded Phase 7 reads. Implementations live in
/// CronusFlow.Operations.Data and use explicit scopes.
/// </summary>
public interface IAutomationOutboxRepository
{
    Task<RuleRunActionBatchResult?> ApplyRuleRunActionsAsync(
        string organizationId,
        string ruleRunId,
        string leaseToken,
        string automationIdentityId,
        string ruleId,
        int ruleVersion,
        IReadOnlyList<RuleRunActionRequest> actions,
        DateTimeOffset now,
        CancellationToken cancellationToken);

    Task<OutboxRunRequestCreateResult?> CreateWorkItemRunRequestAsync(
        string organizationId,
        string workItemId,
        OutboxRunRequestInput input,
        OperationsActor actor,
        DateTimeOffset now,
        bool deferDispatch,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<OutboxRunRequestRecord>> ClaimDueOutboxRequestsAsync(
        string leaseOwner,
        DateTimeOffset leaseExpiresAt,
        DateTimeOffset now,
        int limit,
        CancellationToken cancellationToken);

    Task<OutboxDispatchCompletion?> CompleteOutboxDispatchAsync(
        string organizationId,
        string outboxId,
        string leaseOwner,
        string runId,
        DateTimeOffset now,
        CancellationToken cancellationToken);

    Task<OutboxDispatchFailure?> FailOutboxDispatchAsync(
        string organizationId,
        string outboxId,
        string leaseOwner,
        string lastError,
        bool retryable,
        int maxAttempts,
        DateTimeOffset? nextAttemptAt,
        DateTimeOffset now,
        CancellationToken cancellationToken);

    Task<RunObservationResult> RecordRunObservedAsync(
        string organizationId,
        string runId,
        long runSequence,
        string? projectId,
        string eventType,
        string? status,
        string? waitingStepId,
        DateTimeOffset occurredAt,
        DateTimeOffset now,
        CancellationToken cancellationToken);

    Task<bool> SyncObservedRunStateAsync(
        string organizationId,
        string runId,
        string? projectId,
        string? status,
        string? waitingStepId,
        long lastSequence,
        DateTimeOffset observedAt,
        CancellationToken cancellationToken);

    Task<ObservedRunStateRecord?> GetObservedRunStateAsync(
        string organizationId,
        string runId,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<ReportOutboxRecord>> ListReportOutboxAsync(
        string organizationId,
        int limit,
        CancellationToken cancellationToken);

    Task<ReportOutboxRecord?> CompleteReportOutboxDispatchAsync(
        string organizationId,
        string outboxId,
        string leaseOwner,
        string generationId,
        DateTimeOffset now,
        CancellationToken cancellationToken);

    Task<ReportOutboxFailure?> FailReportOutboxDispatchAsync(
        string organizationId,
        string outboxId,
        string leaseOwner,
        string errorCode,
        bool retryable,
        int maxAttempts,
        DateTimeOffset nextAttemptAt,
        DateTimeOffset now,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<SavedViewRecord>> ListSavedViewsAsync(
        string organizationId,
        string ownerUserId,
        string? viewType,
        CancellationToken cancellationToken);

    Task<SavedViewRecord> CreateSavedViewAsync(
        string organizationId,
        string ownerUserId,
        SavedViewWriteInput input,
        DateTimeOffset now,
        CancellationToken cancellationToken);

    Task<SavedViewRecord?> UpdateSavedViewAsync(
        string organizationId,
        string viewId,
        string ownerUserId,
        SavedViewWriteInput input,
        DateTimeOffset now,
        CancellationToken cancellationToken);

    Task<bool> DeleteSavedViewAsync(
        string organizationId,
        string viewId,
        string ownerUserId,
        CancellationToken cancellationToken);

    Task<OperationsExportData> ExportPhase7RowsAsync(
        string organizationId,
        string dataset,
        DateTimeOffset? from,
        DateTimeOffset? to,
        int limit,
        CancellationToken cancellationToken);

    Task<OperationsPhase7Metrics> GetPhase7MetricsAsync(
        string organizationId,
        DateTimeOffset asOf,
        DateTimeOffset dayStart,
        DateTimeOffset dayEnd,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<RelatedOperationRecord>> ListRelatedOperationsAsync(
        string organizationId,
        string targetType,
        string targetId,
        CancellationToken cancellationToken);

    Task<ReportScheduleOccurrenceResult> ListReportScheduleOccurrencesAsync(
        ReportScheduleOccurrenceQuery query,
        CancellationToken cancellationToken);
}
