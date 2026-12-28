namespace StoryForge.Webhooks;

/// <summary>
/// Synchronous compatibility contract for existing host, worker and endpoint callers.
/// New code should use the aggregate repository, read-query and transaction contracts.
/// No EF Core or provider type appears here.
/// </summary>
public interface IWebhooksStore
{
    string DatabasePath { get; }
    int SchemaVersion { get; }
    void Initialize();
    IReadOnlyList<WebhookMigrationRecord> AppliedMigrations();
    WebhookSubscriptionRecord CreateSubscription(WebhookSubscriptionRecord record);
    WebhookSubscriptionRecord? GetSubscription(string organizationId, string subscriptionId, bool includeDeleted = false);
    IReadOnlyList<WebhookSubscriptionRecord> ListSubscriptions(string organizationId);
    WebhookSubscriptionRecord? UpdateSubscription(string organizationId, string subscriptionId, WebhookSubscriptionUpdate update, int expectedVersion, DateTimeOffset now);
    WebhookSubscriptionRecord? DeleteSubscription(string organizationId, string subscriptionId, int expectedVersion, DateTimeOffset now);
    WebhookSubscriptionRecord? SetSubscriptionSecretState(string organizationId, string subscriptionId, DateTimeOffset? secretUpdatedAt, DateTimeOffset now);
    void RestoreSubscription(WebhookSubscriptionRecord record);
    void DeleteSubscriptionForRollback(string organizationId, string subscriptionId);
    WebhookInboundEndpointRecord CreateInboundEndpoint(WebhookInboundEndpointRecord record);
    WebhookInboundEndpointRecord? GetInboundEndpoint(string organizationId, string endpointId, bool includeDeleted = false);
    IReadOnlyList<WebhookInboundEndpointRecord> ListInboundEndpoints(string organizationId);
    WebhookInboundEndpointRecord? UpdateInboundEndpoint(string organizationId, string endpointId, WebhookInboundEndpointUpdate update, int expectedVersion, DateTimeOffset now);
    WebhookInboundEndpointRecord? DeleteInboundEndpoint(string organizationId, string endpointId, int expectedVersion, DateTimeOffset now);
    WebhookInboundEndpointRecord? SetInboundEndpointSecretState(string organizationId, string endpointId, DateTimeOffset? secretUpdatedAt, DateTimeOffset now);
    void RestoreInboundEndpoint(WebhookInboundEndpointRecord record);
    void DeleteInboundEndpointForRollback(string organizationId, string endpointId);
    WebhookInboundEndpointRecord? FindInboundEndpoint(string endpointId, bool includeDeleted = false);
    int CountRecentInboundReceipts(string organizationId, string endpointId, DateTimeOffset since);
    WebhookInboundReceiptRecord RecordInboundRejected(string organizationId, string endpointId, string? eventId, string reasonCode, string? payloadHash, int? payloadBytes, DateTimeOffset now, int retentionDays = WebhookRetention.DefaultDays, int? rateLimitPerMinute = null, Action<WebhookInboundReceiptRecord>? beforeCommit = null);
    WebhookInboundReceiptRecord? GetInboundReceipt(string organizationId, string receiptId);
    WebhookInboundTriggerRecord? GetInboundTrigger(string organizationId, string triggerId);
    WebhookInboundReceiptPageRecord ListInboundReceipts(string organizationId, WebhookInboundReceiptFilter? filter = null);
    WebhookInboundTriggerPageRecord ListInboundTriggers(string organizationId, WebhookInboundTriggerFilter? filter = null);
    WebhookInboundAcceptResult? RecordInboundDuplicateOrConflict(string organizationId, string endpointId, string eventId, string payloadHash, int payloadBytes, DateTimeOffset now, int retentionDays = WebhookRetention.DefaultDays, int? rateLimitPerMinute = null, Action<WebhookInboundAcceptResult>? beforeCommit = null);
    WebhookInboundAcceptResult AcceptInboundEvent(string organizationId, string endpointId, string eventId, string payloadHash, int payloadBytes, string mappedInputsJson, string projectId, string workflowId, string workflowVersion, string serviceIdentityId, string requestKey, DateTimeOffset now, int retentionDays = WebhookRetention.DefaultDays, int? rateLimitPerMinute = null, Action<WebhookInboundAcceptResult>? beforeCommit = null);
    WebhookInboundTriggerRecord? RetryFailedInboundTrigger(string organizationId, string triggerId, DateTimeOffset now, int retentionDays = WebhookRetention.DefaultDays, Action<WebhookInboundTriggerRecord>? beforeCommit = null);
    WebhookEventCaptureResult CaptureEvent(WebhookEventRecord record, DateTimeOffset now, int retentionDays);
    WebhookEventRecord? GetEvent(string organizationId, string eventId);
    WebhookDeliveryRecord? GetDelivery(string organizationId, string deliveryId);
    WebhookDeliveryPageRecord ListDeliveries(string organizationId, WebhookDeliveryFilter? filter = null);
    WebhookDeliveryExceptionRecord? GetDeliveryException(string organizationId, string exceptionId);
    WebhookDeliveryExceptionRecord? GetDeliveryExceptionByDelivery(string organizationId, string deliveryId);
    IReadOnlyList<WebhookDeliveryRecord> ClaimDueDeliveries(string leaseOwner, DateTimeOffset leaseExpiresAt, DateTimeOffset now, int limit = 20);
    bool CompleteDeliverySuccess(string organizationId, string deliveryId, string leaseOwner, int attempts, int responseStatus, DateTimeOffset now, int retentionDays = WebhookRetention.DefaultDays);
    bool ReleaseSuccessfulDeliveryForAuditFailure(string organizationId, string deliveryId, int completedAttempts, int restoredAttempts, int responseStatus, DateTimeOffset now, DateTimeOffset nextAttemptAt);
    bool RevertDeliveryRetryForAuditFailure(string organizationId, string deliveryId, int completedAttempts, int restoredAttempts, string errorCode, DateTimeOffset scheduledNextAttemptAt, DateTimeOffset now, DateTimeOffset nextAttemptAt);
    bool RevertFailedDeliveryForAuditFailure(string organizationId, string deliveryId, int completedAttempts, int restoredAttempts, string errorCode, int? responseStatus, DateTimeOffset now, DateTimeOffset nextAttemptAt);
    bool ScheduleDeliveryRetry(string organizationId, string deliveryId, string leaseOwner, int attempts, string errorCode, string? errorText, int? responseStatus, DateTimeOffset nextAttemptAt, DateTimeOffset now);
    bool FailDelivery(string organizationId, string deliveryId, string leaseOwner, int attempts, string errorCode, string? errorText, int? responseStatus, DateTimeOffset now, int retentionDays = WebhookRetention.DefaultDays);
    bool ReleaseDeliveryClaim(string organizationId, string deliveryId, string leaseOwner, string errorCode, string? errorText, DateTimeOffset now, DateTimeOffset nextAttemptAt);
    WebhookDeliveryUnknownResult? MarkDeliveryUnknown(string organizationId, string deliveryId, string leaseOwner, int attempts, string reasonCode, string? detail, int? responseStatus, DateTimeOffset now);
    WebhookDeliveryRecord? RetryFailedDelivery(string organizationId, string deliveryId, DateTimeOffset now, int retentionDays);
    WebhookDeliveryExceptionRecord? ResolveDeliveryException(string organizationId, string exceptionId, string note, DateTimeOffset now, int retentionDays);
    void RestoreDelivery(WebhookDeliveryRecord record);
    void RestoreDeliveryException(WebhookDeliveryExceptionRecord record);
    int PurgeExpired(DateTimeOffset now, int retentionDays, int batchSize = 500);
    long GetEventCursor(string organizationId, string source);
    void SaveEventCursor(string organizationId, string source, long lastSequence, DateTimeOffset now);
    IReadOnlyList<WebhookInboundTriggerRecord> ClaimDueInboundTriggers(string leaseOwner, DateTimeOffset leaseExpiresAt, DateTimeOffset now, int limit = 20);
    bool CompleteInboundTriggerSuccess(string organizationId, string triggerId, string leaseOwner, int attempts, string runId, DateTimeOffset now, int retentionDays = WebhookRetention.DefaultDays);
    bool ScheduleInboundTriggerRetry(string organizationId, string triggerId, string leaseOwner, int attempts, string errorCode, string? errorText, DateTimeOffset nextAttemptAt, DateTimeOffset now);
    bool FailInboundTrigger(string organizationId, string triggerId, string leaseOwner, int attempts, string errorCode, string? errorText, DateTimeOffset now, int retentionDays = WebhookRetention.DefaultDays);
    bool ReleaseInboundTriggerClaim(string organizationId, string triggerId, string leaseOwner, string errorCode, string? errorText, DateTimeOffset now, DateTimeOffset nextAttemptAt);
    bool ReleaseSuccessfulInboundTriggerForAuditFailure(string organizationId, string triggerId, int completedAttempts, int restoredAttempts, string runId, DateTimeOffset now, DateTimeOffset nextAttemptAt);
    bool RevertInboundTriggerRetryForAuditFailure(string organizationId, string triggerId, int completedAttempts, int restoredAttempts, string errorCode, DateTimeOffset scheduledNextAttemptAt, DateTimeOffset now, DateTimeOffset nextAttemptAt);
    bool RevertFailedInboundTriggerForAuditFailure(string organizationId, string triggerId, int completedAttempts, int restoredAttempts, string errorCode, DateTimeOffset now, DateTimeOffset nextAttemptAt);
    bool TryGetIdempotency(string organizationId, string idempotencyKey, out WebhookIdempotencyRecord record);
    void SaveIdempotency(WebhookIdempotencyRecord record);
    int PurgeIdempotencyBefore(string organizationId, DateTimeOffset cutoff);
    int PurgeAllIdempotencyBefore(DateTimeOffset cutoff);
    int PurgeOrganization(string organizationId);
    int PurgeAllData();
}
