using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using CronusFlow.Data;

namespace CronusFlow.Operations.Data;

/// <summary>EF Core implementation of Operations integration persistence.</summary>
internal sealed partial class IntegrationsRepository : IIntegrationsOperationsRepository
{
    private static readonly string[] ConnectionConfigKeys =
        ["endpointUrl", "channel", "notificationChannel", "timeoutSeconds"];

    private static readonly string[] EndpointMappingConfigKeys = ["kind", "priority"];

    private readonly string _databasePath;
    private readonly TrustedDataScopeSource _trustedScopes;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public IntegrationsRepository(string databasePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        _databasePath = Path.GetFullPath(databasePath);
        Directory.CreateDirectory(Path.GetDirectoryName(_databasePath)!);
        _trustedScopes = OperationsModuleDatabase.CreateHostTrustedScopeSource();
    }

    public string DatabasePath => _databasePath;

    public IReadOnlyList<IntegrationConnectionRecord> ListConnections(string organizationId) =>
        Run(ListConnectionsAsync(organizationId));

    public IntegrationConnectionRecord? GetConnection(string organizationId, string connectionId) =>
        Run(GetConnectionAsync(organizationId, connectionId));

    public IntegrationMutationResult<IntegrationConnectionRecord> CreateConnection(
        string organizationId,
        IntegrationConnectionWriteInput input,
        DateTimeOffset now) =>
        Run(CreateConnectionAsync(organizationId, input, now));

    public IntegrationMutationResult<IntegrationConnectionRecord> UpdateConnection(
        string organizationId,
        string connectionId,
        IntegrationConnectionWriteInput input,
        DateTimeOffset? expectedUpdatedAt,
        DateTimeOffset now) =>
        Run(UpdateConnectionAsync(organizationId, connectionId, input, expectedUpdatedAt, now));

    public void DeleteConnectionForRollback(string organizationId, string connectionId) =>
        Run(DeleteConnectionForRollbackAsync(organizationId, connectionId));

    public IReadOnlyList<IntegrationGrantRecord> ListGrants(
        string organizationId,
        string? connectionId = null) =>
        Run(ListGrantsAsync(organizationId, connectionId));

    public IntegrationGrantRecord? GetGrant(string organizationId, string grantId) =>
        Run(GetGrantAsync(organizationId, grantId));

    public IntegrationMutationResult<IntegrationGrantRecord> CreateGrant(
        string organizationId,
        string connectionId,
        IntegrationGrantWriteInput input,
        DateTimeOffset now) =>
        Run(CreateGrantAsync(organizationId, connectionId, input, now));

    public IntegrationMutationResult<IntegrationGrantRecord> UpdateGrant(
        string organizationId,
        string grantId,
        IntegrationGrantWriteInput input,
        DateTimeOffset? expectedUpdatedAt,
        DateTimeOffset now) =>
        Run(UpdateGrantAsync(organizationId, grantId, input, expectedUpdatedAt, now));

    public void DeleteGrantForRollback(string organizationId, string grantId) =>
        Run(DeleteGrantForRollbackAsync(organizationId, grantId));

    public IReadOnlyList<IntegrationEndpointRecord> ListEndpoints(string organizationId) =>
        Run(ListEndpointsAsync(organizationId));

    public IntegrationEndpointRecord? GetEndpoint(string organizationId, string endpointId) =>
        Run(GetEndpointAsync(organizationId, endpointId));

    public IntegrationMutationResult<IntegrationEndpointRecord> CreateEndpoint(
        string organizationId,
        IntegrationEndpointWriteInput input,
        DateTimeOffset now) =>
        Run(CreateEndpointAsync(organizationId, input, now));

    public IntegrationMutationResult<IntegrationEndpointRecord> UpdateEndpoint(
        string organizationId,
        string endpointId,
        IntegrationEndpointWriteInput input,
        DateTimeOffset? expectedUpdatedAt,
        DateTimeOffset now) =>
        Run(UpdateEndpointAsync(organizationId, endpointId, input, expectedUpdatedAt, now));

    public void DeleteEndpointForRollback(string organizationId, string endpointId) =>
        Run(DeleteEndpointForRollbackAsync(organizationId, endpointId));

    public IntegrationEndpointRecord? FindInboundEndpoint(string endpointId) =>
        Run(FindInboundEndpointAsync(endpointId));

    public int CountInboundRequests(
        string organizationId,
        string endpointId,
        DateTimeOffset since) =>
        Run(CountInboundRequestsAsync(organizationId, endpointId, since));

    public bool HasInboundReceipt(
        string organizationId,
        string endpointId,
        string providerEventId) =>
        Run(HasInboundReceiptAsync(organizationId, endpointId, providerEventId));

    public IntegrationReceiptRecord RecordInboundRejected(
        string organizationId,
        IntegrationEndpointRecord endpoint,
        string? providerEventId,
        string reasonCode,
        string? payloadHash,
        int payloadBytes,
        DateTimeOffset now,
        int? rateLimitPerMinute = null) =>
        Run(RecordInboundRejectedAsync(
            organizationId, endpoint, providerEventId, reasonCode, payloadHash, payloadBytes, now,
            rateLimitPerMinute: rateLimitPerMinute));

    public IntegrationInboundResult AcceptInboundEvent(
        string organizationId,
        IntegrationEndpointRecord endpoint,
        string providerEventId,
        string payloadHash,
        int payloadBytes,
        string eventType,
        DateTimeOffset now,
        int? rateLimitPerMinute = null) =>
        Run(AcceptInboundEventAsync(
            organizationId, endpoint, providerEventId, payloadHash, payloadBytes, eventType, now,
            rateLimitPerMinute: rateLimitPerMinute));

    public IReadOnlyList<IntegrationReceiptRecord> ListReceipts(
        string organizationId,
        string? endpointId = null,
        int limit = 100) =>
        Run(ListReceiptsAsync(organizationId, endpointId, limit));

    public IntegrationActionEnqueueResult EnqueueIntegrationAction(
        string organizationId,
        IntegrationActionEnqueueInput input,
        DateTimeOffset now) =>
        Run(EnqueueIntegrationActionAsync(organizationId, input, now));

    public IReadOnlyList<IntegrationActionRecord> ListActions(
        string organizationId,
        string? status = null,
        int limit = 100) =>
        Run(ListActionsAsync(organizationId, status, limit));

    public IntegrationActionRecord? GetAction(string organizationId, string actionId) =>
        Run(GetActionAsync(organizationId, actionId));

    public IReadOnlyList<IntegrationActionRecord> ClaimDueIntegrationActions(
        string leaseOwner,
        DateTimeOffset leaseExpiresAt,
        DateTimeOffset now,
        int limit = 20) =>
        Run(ClaimDueIntegrationActionsAsync(leaseOwner, leaseExpiresAt, now, limit));

    public IntegrationActionRecord? SucceedIntegrationAction(
        string organizationId,
        string actionId,
        string leaseOwner,
        string? externalId,
        DateTimeOffset? freshnessAt,
        string responseJson,
        DateTimeOffset now) =>
        Run(SucceedIntegrationActionAsync(
            organizationId, actionId, leaseOwner, externalId, freshnessAt, responseJson, now));

    public (IntegrationActionRecord Action, bool Final)? FailIntegrationAction(
        string organizationId,
        string actionId,
        string leaseOwner,
        string reasonCode,
        string detail,
        int maxAttempts,
        TimeSpan retryDelay,
        DateTimeOffset now) =>
        Run(FailIntegrationActionAsync(
            organizationId, actionId, leaseOwner, reasonCode, detail,
            maxAttempts, retryDelay, now));

    public IntegrationActionUnknownResult? MarkIntegrationActionUnknown(
        string organizationId,
        string actionId,
        string leaseOwner,
        string reasonCode,
        string detail,
        DateTimeOffset now) =>
        Run(MarkIntegrationActionUnknownAsync(
            organizationId, actionId, leaseOwner, reasonCode, detail, now));

    public IReadOnlyList<IntegrationActionExceptionRecord> ListExceptions(
        string organizationId,
        string? status = null,
        int limit = 100) =>
        Run(ListExceptionsAsync(organizationId, status, limit));

    public IntegrationActionRecord? RetryFailedIntegrationAction(
        string organizationId,
        string actionId,
        DateTimeOffset now) =>
        Run(RetryFailedIntegrationActionAsync(organizationId, actionId, now));

    public IntegrationActionExceptionRecord ResolveIntegrationException(
        string organizationId,
        string exceptionId,
        string? resolutionNote,
        DateTimeOffset now) =>
        Run(ResolveIntegrationExceptionAsync(organizationId, exceptionId, resolutionNote, now));

}
