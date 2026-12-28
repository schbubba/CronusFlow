namespace StoryForge.Webhooks;

public interface IWebhooksSubscriptionRepository
{
    Task<WebhookSubscriptionRecord> CreateSubscriptionAsync(WebhookSubscriptionRecord record, CancellationToken cancellationToken);
    Task<WebhookSubscriptionRecord?> GetSubscriptionAsync(string organizationId, string subscriptionId, bool includeDeleted, CancellationToken cancellationToken);
    Task<IReadOnlyList<WebhookSubscriptionRecord>> ListSubscriptionsAsync(string organizationId, CancellationToken cancellationToken);
    Task<WebhookSubscriptionRecord?> UpdateSubscriptionAsync(string organizationId, string subscriptionId, WebhookSubscriptionUpdate update, int expectedVersion, DateTimeOffset now, CancellationToken cancellationToken);
    Task<WebhookSubscriptionRecord?> DeleteSubscriptionAsync(string organizationId, string subscriptionId, int expectedVersion, DateTimeOffset now, CancellationToken cancellationToken);
    Task<WebhookSubscriptionRecord?> SetSubscriptionSecretStateAsync(string organizationId, string subscriptionId, DateTimeOffset? secretUpdatedAt, DateTimeOffset now, CancellationToken cancellationToken);
    Task RestoreSubscriptionAsync(WebhookSubscriptionRecord record, CancellationToken cancellationToken);
    Task DeleteSubscriptionForRollbackAsync(string organizationId, string subscriptionId, CancellationToken cancellationToken);
}

public interface IWebhooksDeliveryRepository
{
    Task<WebhookEventCaptureResult> CaptureEventAsync(WebhookEventRecord record, DateTimeOffset now, int retentionDays, CancellationToken cancellationToken);
    Task<WebhookEventRecord?> GetEventAsync(string organizationId, string eventId, CancellationToken cancellationToken);
    Task<WebhookDeliveryRecord?> GetDeliveryAsync(string organizationId, string deliveryId, CancellationToken cancellationToken);
    Task<WebhookDeliveryPageRecord> ListDeliveriesAsync(string organizationId, WebhookDeliveryFilter filter, CancellationToken cancellationToken);
    Task<IReadOnlyList<WebhookDeliveryRecord>> ClaimDueDeliveriesAsync(string leaseOwner, DateTimeOffset leaseExpiresAt, DateTimeOffset now, int limit, CancellationToken cancellationToken);
    Task<bool> CompleteDeliverySuccessAsync(string organizationId, string deliveryId, string leaseOwner, int attempts, int responseStatus, DateTimeOffset now, int retentionDays, CancellationToken cancellationToken);
    Task<bool> ReleaseSuccessfulDeliveryForAuditFailureAsync(string organizationId, string deliveryId, int completedAttempts, int restoredAttempts, int responseStatus, DateTimeOffset now, DateTimeOffset nextAttemptAt, CancellationToken cancellationToken);
    Task<bool> RevertDeliveryRetryForAuditFailureAsync(string organizationId, string deliveryId, int completedAttempts, int restoredAttempts, string errorCode, DateTimeOffset scheduledNextAttemptAt, DateTimeOffset now, DateTimeOffset nextAttemptAt, CancellationToken cancellationToken);
    Task<bool> RevertFailedDeliveryForAuditFailureAsync(string organizationId, string deliveryId, int completedAttempts, int restoredAttempts, string errorCode, int? responseStatus, DateTimeOffset now, DateTimeOffset nextAttemptAt, CancellationToken cancellationToken);
    Task<bool> ScheduleDeliveryRetryAsync(string organizationId, string deliveryId, string leaseOwner, int attempts, string errorCode, string? errorText, int? responseStatus, DateTimeOffset nextAttemptAt, DateTimeOffset now, CancellationToken cancellationToken);
    Task<bool> FailDeliveryAsync(string organizationId, string deliveryId, string leaseOwner, int attempts, string errorCode, string? errorText, int? responseStatus, DateTimeOffset now, int retentionDays, CancellationToken cancellationToken);
    Task<bool> ReleaseDeliveryClaimAsync(string organizationId, string deliveryId, string leaseOwner, string errorCode, string? errorText, DateTimeOffset now, DateTimeOffset nextAttemptAt, CancellationToken cancellationToken);
    Task<WebhookDeliveryUnknownResult?> MarkDeliveryUnknownAsync(string organizationId, string deliveryId, string leaseOwner, int attempts, string reasonCode, string? detail, int? responseStatus, DateTimeOffset now, CancellationToken cancellationToken);
    Task<WebhookDeliveryRecord?> RetryFailedDeliveryAsync(string organizationId, string deliveryId, DateTimeOffset now, int retentionDays, CancellationToken cancellationToken);
    Task<WebhookDeliveryExceptionRecord?> ResolveDeliveryExceptionAsync(string organizationId, string exceptionId, string note, DateTimeOffset now, int retentionDays, CancellationToken cancellationToken);
    Task<WebhookDeliveryExceptionRecord?> GetDeliveryExceptionAsync(string organizationId, string exceptionId, CancellationToken cancellationToken);
    Task<WebhookDeliveryExceptionRecord?> GetDeliveryExceptionByDeliveryAsync(string organizationId, string deliveryId, CancellationToken cancellationToken);
    Task RestoreDeliveryAsync(WebhookDeliveryRecord record, CancellationToken cancellationToken);
    Task RestoreDeliveryExceptionAsync(WebhookDeliveryExceptionRecord record, CancellationToken cancellationToken);
    Task<int> PurgeExpiredAsync(DateTimeOffset now, int retentionDays, int batchSize, CancellationToken cancellationToken);
    Task<long> GetEventCursorAsync(string organizationId, string source, CancellationToken cancellationToken);
    Task SaveEventCursorAsync(string organizationId, string source, long lastSequence, DateTimeOffset now, CancellationToken cancellationToken);
}

public interface IWebhooksInboundRepository
{
    Task<WebhookInboundEndpointRecord> CreateInboundEndpointAsync(WebhookInboundEndpointRecord record, CancellationToken cancellationToken);
    Task<WebhookInboundEndpointRecord?> GetInboundEndpointAsync(string organizationId, string endpointId, bool includeDeleted, CancellationToken cancellationToken);
    Task<IReadOnlyList<WebhookInboundEndpointRecord>> ListInboundEndpointsAsync(string organizationId, CancellationToken cancellationToken);
    Task<WebhookInboundEndpointRecord?> UpdateInboundEndpointAsync(string organizationId, string endpointId, WebhookInboundEndpointUpdate update, int expectedVersion, DateTimeOffset now, CancellationToken cancellationToken);
    Task<WebhookInboundEndpointRecord?> DeleteInboundEndpointAsync(string organizationId, string endpointId, int expectedVersion, DateTimeOffset now, CancellationToken cancellationToken);
    Task<WebhookInboundEndpointRecord?> SetInboundEndpointSecretStateAsync(string organizationId, string endpointId, DateTimeOffset? secretUpdatedAt, DateTimeOffset now, CancellationToken cancellationToken);
    Task RestoreInboundEndpointAsync(WebhookInboundEndpointRecord record, CancellationToken cancellationToken);
    Task DeleteInboundEndpointForRollbackAsync(string organizationId, string endpointId, CancellationToken cancellationToken);
    Task<WebhookInboundEndpointRecord?> FindInboundEndpointAsync(string endpointId, bool includeDeleted, CancellationToken cancellationToken);
    Task<int> CountRecentInboundReceiptsAsync(string organizationId, string endpointId, DateTimeOffset since, CancellationToken cancellationToken);
    Task<WebhookInboundReceiptRecord> RecordInboundRejectedAsync(string organizationId, string endpointId, string? eventId, string reasonCode, string? payloadHash, int? payloadBytes, DateTimeOffset now, int retentionDays, int? rateLimitPerMinute, Action<WebhookInboundReceiptRecord>? beforeCommit, CancellationToken cancellationToken);
    Task<WebhookInboundReceiptRecord?> GetInboundReceiptAsync(string organizationId, string receiptId, CancellationToken cancellationToken);
    Task<WebhookInboundTriggerRecord?> GetInboundTriggerAsync(string organizationId, string triggerId, CancellationToken cancellationToken);
    Task<WebhookInboundReceiptPageRecord> ListInboundReceiptsAsync(string organizationId, WebhookInboundReceiptFilter filter, CancellationToken cancellationToken);
    Task<WebhookInboundTriggerPageRecord> ListInboundTriggersAsync(string organizationId, WebhookInboundTriggerFilter filter, CancellationToken cancellationToken);
    Task<WebhookInboundAcceptResult?> RecordInboundDuplicateOrConflictAsync(string organizationId, string endpointId, string eventId, string payloadHash, int payloadBytes, DateTimeOffset now, int retentionDays, int? rateLimitPerMinute, Action<WebhookInboundAcceptResult>? beforeCommit, CancellationToken cancellationToken);
    Task<WebhookInboundAcceptResult> AcceptInboundEventAsync(string organizationId, string endpointId, string eventId, string payloadHash, int payloadBytes, string mappedInputsJson, string projectId, string workflowId, string workflowVersion, string serviceIdentityId, string requestKey, DateTimeOffset now, int retentionDays, int? rateLimitPerMinute, Action<WebhookInboundAcceptResult>? beforeCommit, CancellationToken cancellationToken);
    Task<WebhookInboundTriggerRecord?> RetryFailedInboundTriggerAsync(string organizationId, string triggerId, DateTimeOffset now, int retentionDays, Action<WebhookInboundTriggerRecord>? beforeCommit, CancellationToken cancellationToken);
    Task<IReadOnlyList<WebhookInboundTriggerRecord>> ClaimDueInboundTriggersAsync(string leaseOwner, DateTimeOffset leaseExpiresAt, DateTimeOffset now, int limit, CancellationToken cancellationToken);
    Task<bool> CompleteInboundTriggerSuccessAsync(string organizationId, string triggerId, string leaseOwner, int attempts, string runId, DateTimeOffset now, int retentionDays, CancellationToken cancellationToken);
    Task<bool> ScheduleInboundTriggerRetryAsync(string organizationId, string triggerId, string leaseOwner, int attempts, string errorCode, string? errorText, DateTimeOffset nextAttemptAt, DateTimeOffset now, CancellationToken cancellationToken);
    Task<bool> FailInboundTriggerAsync(string organizationId, string triggerId, string leaseOwner, int attempts, string errorCode, string? errorText, DateTimeOffset now, int retentionDays, CancellationToken cancellationToken);
    Task<bool> ReleaseInboundTriggerClaimAsync(string organizationId, string triggerId, string leaseOwner, string errorCode, string? errorText, DateTimeOffset now, DateTimeOffset nextAttemptAt, CancellationToken cancellationToken);
    Task<bool> ReleaseSuccessfulInboundTriggerForAuditFailureAsync(string organizationId, string triggerId, int completedAttempts, int restoredAttempts, string runId, DateTimeOffset now, DateTimeOffset nextAttemptAt, CancellationToken cancellationToken);
    Task<bool> RevertInboundTriggerRetryForAuditFailureAsync(string organizationId, string triggerId, int completedAttempts, int restoredAttempts, string errorCode, DateTimeOffset scheduledNextAttemptAt, DateTimeOffset now, DateTimeOffset nextAttemptAt, CancellationToken cancellationToken);
    Task<bool> RevertFailedInboundTriggerForAuditFailureAsync(string organizationId, string triggerId, int completedAttempts, int restoredAttempts, string errorCode, DateTimeOffset now, DateTimeOffset nextAttemptAt, CancellationToken cancellationToken);
}

public interface IWebhooksIdempotencyRepository
{
    Task<WebhookIdempotencyRecord?> GetIdempotencyAsync(string organizationId, string idempotencyKey, CancellationToken cancellationToken);
    Task SaveIdempotencyAsync(WebhookIdempotencyRecord record, CancellationToken cancellationToken);
    Task<int> PurgeIdempotencyBeforeAsync(string organizationId, DateTimeOffset cutoff, CancellationToken cancellationToken);
    Task<int> PurgeAllIdempotencyBeforeAsync(DateTimeOffset cutoff, CancellationToken cancellationToken);
}

public interface IWebhooksReadQueries
{
    Task<WebhookSubscriptionRecord?> GetSubscriptionAsync(string organizationId, string subscriptionId, bool includeDeleted, CancellationToken cancellationToken);
    Task<IReadOnlyList<WebhookSubscriptionRecord>> ListSubscriptionsAsync(string organizationId, CancellationToken cancellationToken);
    Task<WebhookInboundEndpointRecord?> GetInboundEndpointAsync(string organizationId, string endpointId, bool includeDeleted, CancellationToken cancellationToken);
    Task<IReadOnlyList<WebhookInboundEndpointRecord>> ListInboundEndpointsAsync(string organizationId, CancellationToken cancellationToken);
    Task<WebhookDeliveryRecord?> GetDeliveryAsync(string organizationId, string deliveryId, CancellationToken cancellationToken);
    Task<WebhookDeliveryPageRecord> ListDeliveriesAsync(string organizationId, WebhookDeliveryFilter filter, CancellationToken cancellationToken);
    Task<WebhookDeliveryExceptionRecord?> GetDeliveryExceptionAsync(string organizationId, string exceptionId, CancellationToken cancellationToken);
    Task<WebhookDeliveryExceptionRecord?> GetDeliveryExceptionByDeliveryAsync(string organizationId, string deliveryId, CancellationToken cancellationToken);
    Task<WebhookInboundReceiptPageRecord> ListInboundReceiptsAsync(string organizationId, WebhookInboundReceiptFilter filter, CancellationToken cancellationToken);
    Task<WebhookInboundTriggerPageRecord> ListInboundTriggersAsync(string organizationId, WebhookInboundTriggerFilter filter, CancellationToken cancellationToken);
    Task<int> CountRecentInboundReceiptsAsync(string organizationId, string endpointId, DateTimeOffset since, CancellationToken cancellationToken);
    Task<WebhookInboundEndpointRecord?> FindInboundEndpointAsync(string endpointId, bool includeDeleted, CancellationToken cancellationToken);
}

public interface IWebhooksTransactionRunner
{
    Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> operation, CancellationToken cancellationToken);
}
