using System.Text.Json;

namespace CronusFlow.Operations;

/// <summary>EF-free asynchronous contract for Operations integration persistence.</summary>
public interface IIntegrationsOperationsRepository
{
    Task<IReadOnlyList<IntegrationConnectionRecord>> ListConnectionsAsync(
        string organizationId, CancellationToken cancellationToken = default);

    Task<IntegrationConnectionRecord?> GetConnectionAsync(
        string organizationId, string connectionId, CancellationToken cancellationToken = default);

    Task<IntegrationMutationResult<IntegrationConnectionRecord>> CreateConnectionAsync(
        string organizationId, IntegrationConnectionWriteInput input, DateTimeOffset now,
        CancellationToken cancellationToken = default);

    Task<IntegrationMutationResult<IntegrationConnectionRecord>> UpdateConnectionAsync(
        string organizationId, string connectionId, IntegrationConnectionWriteInput input,
        DateTimeOffset? expectedUpdatedAt, DateTimeOffset now, CancellationToken cancellationToken = default);

    Task DeleteConnectionForRollbackAsync(
        string organizationId, string connectionId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<IntegrationGrantRecord>> ListGrantsAsync(
        string organizationId, string? connectionId = null, CancellationToken cancellationToken = default);

    Task<IntegrationGrantRecord?> GetGrantAsync(
        string organizationId, string grantId, CancellationToken cancellationToken = default);

    Task<IntegrationMutationResult<IntegrationGrantRecord>> CreateGrantAsync(
        string organizationId, string connectionId, IntegrationGrantWriteInput input, DateTimeOffset now,
        CancellationToken cancellationToken = default);

    Task<IntegrationMutationResult<IntegrationGrantRecord>> UpdateGrantAsync(
        string organizationId, string grantId, IntegrationGrantWriteInput input,
        DateTimeOffset? expectedUpdatedAt, DateTimeOffset now, CancellationToken cancellationToken = default);

    Task DeleteGrantForRollbackAsync(
        string organizationId, string grantId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<IntegrationEndpointRecord>> ListEndpointsAsync(
        string organizationId, CancellationToken cancellationToken = default);

    Task<IntegrationEndpointRecord?> GetEndpointAsync(
        string organizationId, string endpointId, CancellationToken cancellationToken = default);

    Task<IntegrationMutationResult<IntegrationEndpointRecord>> CreateEndpointAsync(
        string organizationId, IntegrationEndpointWriteInput input, DateTimeOffset now,
        CancellationToken cancellationToken = default);

    Task<IntegrationMutationResult<IntegrationEndpointRecord>> UpdateEndpointAsync(
        string organizationId, string endpointId, IntegrationEndpointWriteInput input,
        DateTimeOffset? expectedUpdatedAt, DateTimeOffset now, CancellationToken cancellationToken = default);

    Task DeleteEndpointForRollbackAsync(
        string organizationId, string endpointId, CancellationToken cancellationToken = default);

    Task<IntegrationEndpointRecord?> FindInboundEndpointAsync(
        string endpointId, CancellationToken cancellationToken = default);

    Task<int> CountInboundRequestsAsync(
        string organizationId, string endpointId, DateTimeOffset since,
        CancellationToken cancellationToken = default);

    Task<bool> HasInboundReceiptAsync(
        string organizationId, string endpointId, string providerEventId,
        CancellationToken cancellationToken = default);

    Task<IntegrationReceiptRecord> RecordInboundRejectedAsync(
        string organizationId, IntegrationEndpointRecord endpoint, string? providerEventId,
        string reasonCode, string? payloadHash, int payloadBytes, DateTimeOffset now,
        CancellationToken cancellationToken = default, int? rateLimitPerMinute = null);

    Task<IntegrationInboundResult> AcceptInboundEventAsync(
        string organizationId, IntegrationEndpointRecord endpoint, string providerEventId,
        string payloadHash, int payloadBytes, string eventType, DateTimeOffset now,
        CancellationToken cancellationToken = default, int? rateLimitPerMinute = null);

    Task<IReadOnlyList<IntegrationReceiptRecord>> ListReceiptsAsync(
        string organizationId, string? endpointId = null, int limit = 100,
        CancellationToken cancellationToken = default);

    Task<IntegrationActionEnqueueResult> EnqueueIntegrationActionAsync(
        string organizationId, IntegrationActionEnqueueInput input, DateTimeOffset now,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<IntegrationActionRecord>> ListActionsAsync(
        string organizationId, string? status = null, int limit = 100,
        CancellationToken cancellationToken = default);

    Task<IntegrationActionRecord?> GetActionAsync(
        string organizationId, string actionId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<IntegrationActionRecord>> ClaimDueIntegrationActionsAsync(
        string leaseOwner, DateTimeOffset leaseExpiresAt, DateTimeOffset now, int limit = 20,
        CancellationToken cancellationToken = default);

    Task<IntegrationActionRecord?> SucceedIntegrationActionAsync(
        string organizationId, string actionId, string leaseOwner, string? externalId,
        DateTimeOffset? freshnessAt, string responseJson, DateTimeOffset now,
        CancellationToken cancellationToken = default);

    Task<(IntegrationActionRecord Action, bool Final)?> FailIntegrationActionAsync(
        string organizationId, string actionId, string leaseOwner, string reasonCode,
        string detail, int maxAttempts, TimeSpan retryDelay, DateTimeOffset now,
        CancellationToken cancellationToken = default);

    Task<IntegrationActionUnknownResult?> MarkIntegrationActionUnknownAsync(
        string organizationId, string actionId, string leaseOwner, string reasonCode,
        string detail, DateTimeOffset now, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<IntegrationActionExceptionRecord>> ListExceptionsAsync(
        string organizationId, string? status = null, int limit = 100,
        CancellationToken cancellationToken = default);

    Task<IntegrationActionRecord?> RetryFailedIntegrationActionAsync(
        string organizationId, string actionId, DateTimeOffset now,
        CancellationToken cancellationToken = default);

    Task<IntegrationActionExceptionRecord> ResolveIntegrationExceptionAsync(
        string organizationId, string exceptionId, string? resolutionNote, DateTimeOffset now,
        CancellationToken cancellationToken = default);
}
