using StoryForge.Data;
using StoryForge.Webhooks;

namespace StoryForge.Webhooks;

/// <summary>
/// EF Core-backed compatibility facade for the existing synchronous webhook
/// callers. Each operation opens a fresh scoped context and delegates to the
/// module repositories in <see cref="Data.WebhooksRepository"/>.
/// </summary>
public sealed class WebhookStore : IWebhooksStore
{
    private readonly string _databasePath;
    private readonly TrustedDataScopeSource _trustedScopes;
    private readonly object _gate = new();

    public WebhookStore(string databasePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        _databasePath = Path.GetFullPath(databasePath);
        Directory.CreateDirectory(Path.GetDirectoryName(_databasePath)!);
        _trustedScopes = Data.WebhooksModuleDatabase.CreateHostTrustedScopeSource();
    }

    public string DatabasePath => _databasePath;

    public int SchemaVersion => WebhookLimits.SchemaVersion + 2;

    /// <summary>Runs pending migrations through the shared coordinator.</summary>
    public void Initialize()
    {
        var directory = Path.GetDirectoryName(_databasePath)!;
        var coordinator = new StoryForgeMigrationCoordinator(
            new StoryForgeDataOptions(StoryForgeDataProvider.Sqlite, directory));
        coordinator.MigrateAsync([Data.WebhooksModuleDatabase.CreateDescriptor()], CancellationToken.None)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult();
    }

    public IReadOnlyList<WebhookMigrationRecord> AppliedMigrations() =>
        Read(repository => repository.AppliedMigrationsAsync(CancellationToken.None)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult());

    public WebhookSubscriptionRecord CreateSubscription(WebhookSubscriptionRecord record) =>
        Write(repository => repository.CreateSubscriptionAsync(record, CancellationToken.None)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult());

    public WebhookSubscriptionRecord? GetSubscription(
        string organizationId,
        string subscriptionId,
        bool includeDeleted = false) =>
        Read(repository => repository.GetSubscriptionAsync(
                organizationId, subscriptionId, includeDeleted, CancellationToken.None)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult());

    public IReadOnlyList<WebhookSubscriptionRecord> ListSubscriptions(string organizationId) =>
        Read(repository => repository.ListSubscriptionsAsync(organizationId, CancellationToken.None)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult());

    public WebhookSubscriptionRecord? UpdateSubscription(
        string organizationId,
        string subscriptionId,
        WebhookSubscriptionUpdate update,
        int expectedVersion,
        DateTimeOffset now) =>
        Write(repository => repository.UpdateSubscriptionAsync(
                organizationId, subscriptionId, update, expectedVersion, now, CancellationToken.None)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult());

    public WebhookSubscriptionRecord? DeleteSubscription(
        string organizationId,
        string subscriptionId,
        int expectedVersion,
        DateTimeOffset now) =>
        Write(repository => repository.DeleteSubscriptionAsync(
                organizationId, subscriptionId, expectedVersion, now, CancellationToken.None)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult());

    public WebhookSubscriptionRecord? SetSubscriptionSecretState(
        string organizationId,
        string subscriptionId,
        DateTimeOffset? secretUpdatedAt,
        DateTimeOffset now) =>
        Write(repository => repository.SetSubscriptionSecretStateAsync(
                organizationId, subscriptionId, secretUpdatedAt, now, CancellationToken.None)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult());

    public void RestoreSubscription(WebhookSubscriptionRecord record) =>
        Write(repository => repository.RestoreSubscriptionAsync(record, CancellationToken.None)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult());

    public void DeleteSubscriptionForRollback(string organizationId, string subscriptionId) =>
        Write(repository => repository.DeleteSubscriptionForRollbackAsync(
                organizationId, subscriptionId, CancellationToken.None)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult());

    public WebhookInboundEndpointRecord CreateInboundEndpoint(WebhookInboundEndpointRecord record) =>
        Write(repository => repository.CreateInboundEndpointAsync(record, CancellationToken.None)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult());

    public WebhookInboundEndpointRecord? GetInboundEndpoint(
        string organizationId,
        string endpointId,
        bool includeDeleted = false) =>
        Read(repository => repository.GetInboundEndpointAsync(
                organizationId, endpointId, includeDeleted, CancellationToken.None)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult());

    public IReadOnlyList<WebhookInboundEndpointRecord> ListInboundEndpoints(string organizationId) =>
        Read(repository => repository.ListInboundEndpointsAsync(organizationId, CancellationToken.None)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult());

    public WebhookInboundEndpointRecord? UpdateInboundEndpoint(
        string organizationId,
        string endpointId,
        WebhookInboundEndpointUpdate update,
        int expectedVersion,
        DateTimeOffset now) =>
        Write(repository => repository.UpdateInboundEndpointAsync(
                organizationId, endpointId, update, expectedVersion, now, CancellationToken.None)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult());

    public WebhookInboundEndpointRecord? DeleteInboundEndpoint(
        string organizationId,
        string endpointId,
        int expectedVersion,
        DateTimeOffset now) =>
        Write(repository => repository.DeleteInboundEndpointAsync(
                organizationId, endpointId, expectedVersion, now, CancellationToken.None)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult());

    public WebhookInboundEndpointRecord? SetInboundEndpointSecretState(
        string organizationId,
        string endpointId,
        DateTimeOffset? secretUpdatedAt,
        DateTimeOffset now) =>
        Write(repository => repository.SetInboundEndpointSecretStateAsync(
                organizationId, endpointId, secretUpdatedAt, now, CancellationToken.None)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult());

    public void RestoreInboundEndpoint(WebhookInboundEndpointRecord record) =>
        Write(repository => repository.RestoreInboundEndpointAsync(record, CancellationToken.None)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult());

    public void DeleteInboundEndpointForRollback(string organizationId, string endpointId) =>
        Write(repository => repository.DeleteInboundEndpointForRollbackAsync(
                organizationId, endpointId, CancellationToken.None)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult());

    public WebhookInboundEndpointRecord? FindInboundEndpoint(
        string endpointId,
        bool includeDeleted = false) =>
        Read(repository => repository.FindInboundEndpointAsync(
                endpointId, includeDeleted, CancellationToken.None)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult());

    public int CountRecentInboundReceipts(string organizationId, string endpointId, DateTimeOffset since) =>
        Read(repository => repository.CountRecentInboundReceiptsAsync(
                organizationId, endpointId, since, CancellationToken.None)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult());

    public WebhookInboundReceiptRecord RecordInboundRejected(
        string organizationId,
        string endpointId,
        string? eventId,
        string reasonCode,
        string? payloadHash,
        int? payloadBytes,
        DateTimeOffset now,
        int retentionDays = WebhookRetention.DefaultDays,
        int? rateLimitPerMinute = null,
        Action<WebhookInboundReceiptRecord>? beforeCommit = null) =>
        Write(repository => repository.RecordInboundRejectedAsync(
                organizationId, endpointId, eventId, reasonCode, payloadHash, payloadBytes,
                now, retentionDays, rateLimitPerMinute, beforeCommit, CancellationToken.None)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult());

    public WebhookInboundReceiptRecord? GetInboundReceipt(string organizationId, string receiptId) =>
        Read(repository => repository.GetInboundReceiptAsync(
                organizationId, receiptId, CancellationToken.None)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult());

    public WebhookInboundTriggerRecord? GetInboundTrigger(string organizationId, string triggerId) =>
        Read(repository => repository.GetInboundTriggerAsync(
                organizationId, triggerId, CancellationToken.None)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult());

    public WebhookInboundReceiptPageRecord ListInboundReceipts(
        string organizationId,
        WebhookInboundReceiptFilter? filter = null) =>
        Read(repository => repository.ListInboundReceiptsAsync(
                organizationId, filter ?? new WebhookInboundReceiptFilter(), CancellationToken.None)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult());

    public WebhookInboundTriggerPageRecord ListInboundTriggers(
        string organizationId,
        WebhookInboundTriggerFilter? filter = null) =>
        Read(repository => repository.ListInboundTriggersAsync(
                organizationId, filter ?? new WebhookInboundTriggerFilter(), CancellationToken.None)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult());

    public WebhookInboundAcceptResult? RecordInboundDuplicateOrConflict(
        string organizationId,
        string endpointId,
        string eventId,
        string payloadHash,
        int payloadBytes,
        DateTimeOffset now,
        int retentionDays = WebhookRetention.DefaultDays,
        int? rateLimitPerMinute = null,
        Action<WebhookInboundAcceptResult>? beforeCommit = null) =>
        Write(repository => repository.RecordInboundDuplicateOrConflictAsync(
                organizationId, endpointId, eventId, payloadHash, payloadBytes, now,
                retentionDays, rateLimitPerMinute, beforeCommit, CancellationToken.None)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult());

    public WebhookInboundAcceptResult AcceptInboundEvent(
        string organizationId,
        string endpointId,
        string eventId,
        string payloadHash,
        int payloadBytes,
        string mappedInputsJson,
        string projectId,
        string workflowId,
        string workflowVersion,
        string serviceIdentityId,
        string requestKey,
        DateTimeOffset now,
        int retentionDays = WebhookRetention.DefaultDays,
        int? rateLimitPerMinute = null,
        Action<WebhookInboundAcceptResult>? beforeCommit = null) =>
        Write(repository => repository.AcceptInboundEventAsync(
                organizationId, endpointId, eventId, payloadHash, payloadBytes, mappedInputsJson,
                projectId, workflowId, workflowVersion, serviceIdentityId, requestKey, now,
                retentionDays, rateLimitPerMinute, beforeCommit, CancellationToken.None)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult());

    public WebhookInboundTriggerRecord? RetryFailedInboundTrigger(
        string organizationId,
        string triggerId,
        DateTimeOffset now,
        int retentionDays = WebhookRetention.DefaultDays,
        Action<WebhookInboundTriggerRecord>? beforeCommit = null) =>
        Write(repository => repository.RetryFailedInboundTriggerAsync(
                organizationId, triggerId, now, retentionDays, beforeCommit, CancellationToken.None)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult());

    public WebhookEventCaptureResult CaptureEvent(
        WebhookEventRecord record,
        DateTimeOffset now,
        int retentionDays) =>
        Write(repository => repository.CaptureEventAsync(record, now, retentionDays, CancellationToken.None)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult());

    public WebhookEventRecord? GetEvent(string organizationId, string eventId) =>
        Read(repository => repository.GetEventAsync(organizationId, eventId, CancellationToken.None)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult());

    public WebhookDeliveryRecord? GetDelivery(string organizationId, string deliveryId) =>
        Read(repository => repository.GetDeliveryAsync(organizationId, deliveryId, CancellationToken.None)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult());

    public WebhookDeliveryPageRecord ListDeliveries(
        string organizationId,
        WebhookDeliveryFilter? filter = null) =>
        Read(repository => repository.ListDeliveriesAsync(
                organizationId, filter ?? new WebhookDeliveryFilter(), CancellationToken.None)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult());

    public WebhookDeliveryExceptionRecord? GetDeliveryException(
        string organizationId,
        string exceptionId) =>
        Read(repository => repository.GetDeliveryExceptionAsync(
                organizationId, exceptionId, CancellationToken.None)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult());

    public WebhookDeliveryExceptionRecord? GetDeliveryExceptionByDelivery(
        string organizationId,
        string deliveryId) =>
        Read(repository => repository.GetDeliveryExceptionByDeliveryAsync(
                organizationId, deliveryId, CancellationToken.None)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult());

    public IReadOnlyList<WebhookDeliveryRecord> ClaimDueDeliveries(
        string leaseOwner,
        DateTimeOffset leaseExpiresAt,
        DateTimeOffset now,
        int limit = 20) =>
        Write(repository => repository.ClaimDueDeliveriesAsync(
                leaseOwner, leaseExpiresAt, now, limit, CancellationToken.None)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult());

    public bool CompleteDeliverySuccess(
        string organizationId,
        string deliveryId,
        string leaseOwner,
        int attempts,
        int responseStatus,
        DateTimeOffset now,
        int retentionDays = WebhookRetention.DefaultDays) =>
        Write(repository => repository.CompleteDeliverySuccessAsync(
                organizationId, deliveryId, leaseOwner, attempts, responseStatus, now,
                retentionDays, CancellationToken.None)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult());

    public bool ReleaseSuccessfulDeliveryForAuditFailure(
        string organizationId,
        string deliveryId,
        int completedAttempts,
        int restoredAttempts,
        int responseStatus,
        DateTimeOffset now,
        DateTimeOffset nextAttemptAt) =>
        Write(repository => repository.ReleaseSuccessfulDeliveryForAuditFailureAsync(
                organizationId, deliveryId, completedAttempts, restoredAttempts,
                responseStatus, now, nextAttemptAt, CancellationToken.None)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult());

    public bool RevertDeliveryRetryForAuditFailure(
        string organizationId,
        string deliveryId,
        int completedAttempts,
        int restoredAttempts,
        string errorCode,
        DateTimeOffset scheduledNextAttemptAt,
        DateTimeOffset now,
        DateTimeOffset nextAttemptAt) =>
        Write(repository => repository.RevertDeliveryRetryForAuditFailureAsync(
                organizationId, deliveryId, completedAttempts, restoredAttempts, errorCode,
                scheduledNextAttemptAt, now, nextAttemptAt, CancellationToken.None)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult());

    public bool RevertFailedDeliveryForAuditFailure(
        string organizationId,
        string deliveryId,
        int completedAttempts,
        int restoredAttempts,
        string errorCode,
        int? responseStatus,
        DateTimeOffset now,
        DateTimeOffset nextAttemptAt) =>
        Write(repository => repository.RevertFailedDeliveryForAuditFailureAsync(
                organizationId, deliveryId, completedAttempts, restoredAttempts, errorCode,
                responseStatus, now, nextAttemptAt, CancellationToken.None)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult());

    public bool ScheduleDeliveryRetry(
        string organizationId,
        string deliveryId,
        string leaseOwner,
        int attempts,
        string errorCode,
        string? errorText,
        int? responseStatus,
        DateTimeOffset nextAttemptAt,
        DateTimeOffset now) =>
        Write(repository => repository.ScheduleDeliveryRetryAsync(
                organizationId, deliveryId, leaseOwner, attempts, errorCode, errorText,
                responseStatus, nextAttemptAt, now, CancellationToken.None)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult());

    public bool FailDelivery(
        string organizationId,
        string deliveryId,
        string leaseOwner,
        int attempts,
        string errorCode,
        string? errorText,
        int? responseStatus,
        DateTimeOffset now,
        int retentionDays = WebhookRetention.DefaultDays) =>
        Write(repository => repository.FailDeliveryAsync(
                organizationId, deliveryId, leaseOwner, attempts, errorCode, errorText,
                responseStatus, now, retentionDays, CancellationToken.None)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult());

    public bool ReleaseDeliveryClaim(
        string organizationId,
        string deliveryId,
        string leaseOwner,
        string errorCode,
        string? errorText,
        DateTimeOffset now,
        DateTimeOffset nextAttemptAt) =>
        Write(repository => repository.ReleaseDeliveryClaimAsync(
                organizationId, deliveryId, leaseOwner, errorCode, errorText,
                now, nextAttemptAt, CancellationToken.None)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult());

    public WebhookDeliveryUnknownResult? MarkDeliveryUnknown(
        string organizationId,
        string deliveryId,
        string leaseOwner,
        int attempts,
        string reasonCode,
        string? detail,
        int? responseStatus,
        DateTimeOffset now) =>
        Write(repository => repository.MarkDeliveryUnknownAsync(
                organizationId, deliveryId, leaseOwner, attempts, reasonCode, detail,
                responseStatus, now, CancellationToken.None)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult());

    public WebhookDeliveryRecord? RetryFailedDelivery(
        string organizationId,
        string deliveryId,
        DateTimeOffset now,
        int retentionDays) =>
        Write(repository => repository.RetryFailedDeliveryAsync(
                organizationId, deliveryId, now, retentionDays, CancellationToken.None)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult());

    public WebhookDeliveryExceptionRecord? ResolveDeliveryException(
        string organizationId,
        string exceptionId,
        string note,
        DateTimeOffset now,
        int retentionDays) =>
        Write(repository => repository.ResolveDeliveryExceptionAsync(
                organizationId, exceptionId, note, now, retentionDays, CancellationToken.None)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult());

    public void RestoreDelivery(WebhookDeliveryRecord record) =>
        Write(repository => repository.RestoreDeliveryAsync(record, CancellationToken.None)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult());

    public void RestoreDeliveryException(WebhookDeliveryExceptionRecord record) =>
        Write(repository => repository.RestoreDeliveryExceptionAsync(record, CancellationToken.None)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult());

    public int PurgeExpired(
        DateTimeOffset now,
        int retentionDays,
        int batchSize = 500) =>
        Write(repository => repository.PurgeExpiredAsync(
                now, retentionDays, batchSize, CancellationToken.None)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult());

    public long GetEventCursor(string organizationId, string source) =>
        Read(repository => repository.GetEventCursorAsync(organizationId, source, CancellationToken.None)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult());

    public void SaveEventCursor(
        string organizationId,
        string source,
        long lastSequence,
        DateTimeOffset now) =>
        Write(repository => repository.SaveEventCursorAsync(
                organizationId, source, lastSequence, now, CancellationToken.None)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult());

    public IReadOnlyList<WebhookInboundTriggerRecord> ClaimDueInboundTriggers(
        string leaseOwner,
        DateTimeOffset leaseExpiresAt,
        DateTimeOffset now,
        int limit = 20) =>
        Write(repository => repository.ClaimDueInboundTriggersAsync(
                leaseOwner, leaseExpiresAt, now, limit, CancellationToken.None)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult());

    public bool CompleteInboundTriggerSuccess(
        string organizationId,
        string triggerId,
        string leaseOwner,
        int attempts,
        string runId,
        DateTimeOffset now,
        int retentionDays = WebhookRetention.DefaultDays) =>
        Write(repository => repository.CompleteInboundTriggerSuccessAsync(
                organizationId, triggerId, leaseOwner, attempts, runId, now,
                retentionDays, CancellationToken.None)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult());

    public bool ScheduleInboundTriggerRetry(
        string organizationId,
        string triggerId,
        string leaseOwner,
        int attempts,
        string errorCode,
        string? errorText,
        DateTimeOffset nextAttemptAt,
        DateTimeOffset now) =>
        Write(repository => repository.ScheduleInboundTriggerRetryAsync(
                organizationId, triggerId, leaseOwner, attempts, errorCode, errorText,
                nextAttemptAt, now, CancellationToken.None)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult());

    public bool FailInboundTrigger(
        string organizationId,
        string triggerId,
        string leaseOwner,
        int attempts,
        string errorCode,
        string? errorText,
        DateTimeOffset now,
        int retentionDays = WebhookRetention.DefaultDays) =>
        Write(repository => repository.FailInboundTriggerAsync(
                organizationId, triggerId, leaseOwner, attempts, errorCode, errorText,
                now, retentionDays, CancellationToken.None)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult());

    public bool ReleaseInboundTriggerClaim(
        string organizationId,
        string triggerId,
        string leaseOwner,
        string errorCode,
        string? errorText,
        DateTimeOffset now,
        DateTimeOffset nextAttemptAt) =>
        Write(repository => repository.ReleaseInboundTriggerClaimAsync(
                organizationId, triggerId, leaseOwner, errorCode, errorText,
                now, nextAttemptAt, CancellationToken.None)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult());

    public bool ReleaseSuccessfulInboundTriggerForAuditFailure(
        string organizationId,
        string triggerId,
        int completedAttempts,
        int restoredAttempts,
        string runId,
        DateTimeOffset now,
        DateTimeOffset nextAttemptAt) =>
        Write(repository => repository.ReleaseSuccessfulInboundTriggerForAuditFailureAsync(
                organizationId, triggerId, completedAttempts, restoredAttempts, runId,
                now, nextAttemptAt, CancellationToken.None)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult());

    public bool RevertInboundTriggerRetryForAuditFailure(
        string organizationId,
        string triggerId,
        int completedAttempts,
        int restoredAttempts,
        string errorCode,
        DateTimeOffset scheduledNextAttemptAt,
        DateTimeOffset now,
        DateTimeOffset nextAttemptAt) =>
        Write(repository => repository.RevertInboundTriggerRetryForAuditFailureAsync(
                organizationId, triggerId, completedAttempts, restoredAttempts, errorCode,
                scheduledNextAttemptAt, now, nextAttemptAt, CancellationToken.None)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult());

    public bool RevertFailedInboundTriggerForAuditFailure(
        string organizationId,
        string triggerId,
        int completedAttempts,
        int restoredAttempts,
        string errorCode,
        DateTimeOffset now,
        DateTimeOffset nextAttemptAt) =>
        Write(repository => repository.RevertFailedInboundTriggerForAuditFailureAsync(
                organizationId, triggerId, completedAttempts, restoredAttempts, errorCode,
                now, nextAttemptAt, CancellationToken.None)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult());

    public bool TryGetIdempotency(
        string organizationId,
        string idempotencyKey,
        out WebhookIdempotencyRecord record)
    {
        var loaded = Read(repository => repository.GetIdempotencyAsync(
                organizationId, idempotencyKey, CancellationToken.None)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult());
        record = loaded!;
        return loaded is not null;
    }

    public void SaveIdempotency(WebhookIdempotencyRecord record) =>
        Write(repository => repository.SaveIdempotencyAsync(record, CancellationToken.None)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult());

    public int PurgeIdempotencyBefore(string organizationId, DateTimeOffset cutoff) =>
        Write(repository => repository.PurgeIdempotencyBeforeAsync(
                organizationId, cutoff, CancellationToken.None)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult());

    public int PurgeAllIdempotencyBefore(DateTimeOffset cutoff) =>
        Write(repository => repository.PurgeAllIdempotencyBeforeAsync(cutoff, CancellationToken.None)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult());

    public int PurgeOrganization(string organizationId) =>
        Write(repository => repository.PurgeOrganizationAsync(organizationId, CancellationToken.None)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult());

    public int PurgeAllData() =>
        Write(repository => repository.PurgeAllDataAsync(CancellationToken.None)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult());

    private T Read<T>(Func<Data.WebhooksRepository, T> action)
    {
        lock (_gate)
        {
            using var context = Data.WebhooksModuleDatabase.CreateDbContext(_databasePath);
            return action(new Data.WebhooksRepository(context, _trustedScopes));
        }
    }

    private T Write<T>(Func<Data.WebhooksRepository, T> action) => Read(action);

    private void Write(Action<Data.WebhooksRepository> action)
    {
        lock (_gate)
        {
            using var context = Data.WebhooksModuleDatabase.CreateDbContext(_databasePath);
            action(new Data.WebhooksRepository(context, _trustedScopes));
        }
    }
}
