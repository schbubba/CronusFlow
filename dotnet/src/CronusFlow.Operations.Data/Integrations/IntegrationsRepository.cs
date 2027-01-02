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

    public async Task<IReadOnlyList<IntegrationConnectionRecord>> ListConnectionsAsync(
        string organizationId,
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            RequireOrganization(organizationId);
            await using var context = OpenOrganization(organizationId);
            var items = await context.IntegrationConnections
                .AsNoTracking()
                .Where(item => item.OrganizationId == organizationId)
                .OrderBy(item => item.CreatedAt)
                .ThenBy(item => item.ConnectionId)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);
            return items.Select(ToRecord).ToArray();
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IntegrationConnectionRecord?> GetConnectionAsync(
        string organizationId,
        string connectionId,
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            RequireOrganization(organizationId);
            RequireIdentifier(connectionId, "connectionId");
            await using var context = OpenOrganization(organizationId);
            return await ReadConnectionByIdAsync(context, organizationId, connectionId, cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IntegrationMutationResult<IntegrationConnectionRecord>> CreateConnectionAsync(
        string organizationId,
        IntegrationConnectionWriteInput input,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            RequireOrganization(organizationId);
            ArgumentNullException.ThrowIfNull(input);
            var name = IntegrationValidation.RequireName(input.Name);
            var adapterKind = input.AdapterKind?.Trim().ToLowerInvariant() ?? string.Empty;
            if (!IntegrationAdapterKinds.IsValid(adapterKind))
            {
                throw new OperationsValidationException(
                    "adapterKind must be webhook or signed_webhook.");
            }

            var status = string.IsNullOrWhiteSpace(input.Status)
                ? IntegrationConnectionStatuses.Active
                : input.Status.Trim().ToLowerInvariant();
            if (!IntegrationConnectionStatuses.IsValid(status))
            {
                throw new OperationsValidationException("status must be active or disabled.");
            }

            var configJson = IntegrationValidation.NormalizeSafeConfig(
                input.Config, ConnectionConfigKeys);
            var id = OperationsIds.NewIntegrationConnection();
            var secretReference = string.IsNullOrWhiteSpace(input.SecretReference)
                ? IntegrationSecretReferences.BuildReference(organizationId, id)
                : IntegrationValidation.RequireSecretReference(input.SecretReference);
            await using var context = OpenOrganization(organizationId);
            await using var transaction = await context.Database
                .BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            var entity = new IntegrationConnectionEntity
            {
                OrganizationId = organizationId,
                ConnectionId = id,
                Name = name,
                AdapterKind = adapterKind,
                Status = status,
                SecretReference = secretReference,
                ConfigJson = configJson,
                Version = 1,
                CreatedAt = Timestamp(now),
                UpdatedAt = Timestamp(now),
            };
            context.IntegrationConnections.Add(entity);
            try
            {
                await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (DbUpdateException exception) when (IsUniqueViolation(exception))
            {
                throw new OperationsConflictException(
                    "A connection with this name already exists.",
                    "integration.connection.name-conflict");
            }

            return new IntegrationMutationResult<IntegrationConnectionRecord>(
                ToRecord(entity),
                ["name", "adapterKind", "status", "secretReference", "config"],
                false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IntegrationMutationResult<IntegrationConnectionRecord>> UpdateConnectionAsync(
        string organizationId,
        string connectionId,
        IntegrationConnectionWriteInput input,
        DateTimeOffset? expectedUpdatedAt,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            RequireOrganization(organizationId);
            RequireIdentifier(connectionId, "connectionId");
            ArgumentNullException.ThrowIfNull(input);
            await using var context = OpenOrganization(organizationId);
            await using var transaction = await context.Database
                .BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            var entity = await context.IntegrationConnections
                .SingleOrDefaultAsync(
                    item => item.OrganizationId == organizationId && item.ConnectionId == connectionId,
                    cancellationToken)
                .ConfigureAwait(false);
            if (entity is null)
            {
                throw new OperationsNotFoundException("integration_connection", connectionId);
            }

            var current = ToRecord(entity);
            if (expectedUpdatedAt is not null && current.UpdatedAt != expectedUpdatedAt)
            {
                throw new OperationsPreconditionFailedException(
                    "The connection changed since it was read.");
            }

            var name = entity.Name;
            var adapterKind = entity.AdapterKind;
            var status = entity.Status;
            var secretReference = entity.SecretReference;
            var configJson = entity.ConfigJson;
            var changed = new List<string>();
            if (input.Name is not null)
            {
                var value = IntegrationValidation.RequireName(input.Name);
                if (!string.Equals(value, name, StringComparison.Ordinal))
                {
                    name = value;
                    changed.Add("name");
                }
            }

            if (input.AdapterKind is not null)
            {
                var value = input.AdapterKind.Trim().ToLowerInvariant();
                if (!IntegrationAdapterKinds.IsValid(value))
                {
                    throw new OperationsValidationException(
                        "adapterKind must be webhook or signed_webhook.");
                }

                if (!string.Equals(value, adapterKind, StringComparison.Ordinal))
                {
                    adapterKind = value;
                    changed.Add("adapterKind");
                }
            }

            if (input.Status is not null)
            {
                var value = input.Status.Trim().ToLowerInvariant();
                if (!IntegrationConnectionStatuses.IsValid(value))
                {
                    throw new OperationsValidationException("status must be active or disabled.");
                }

                if (!string.Equals(value, status, StringComparison.Ordinal))
                {
                    status = value;
                    changed.Add("status");
                }
            }

            if (input.SecretReference is not null)
            {
                var value = IntegrationValidation.RequireSecretReference(input.SecretReference);
                if (!string.Equals(value, secretReference, StringComparison.Ordinal))
                {
                    secretReference = value;
                    changed.Add("secretReference");
                }
            }

            if (input.Config is not null)
            {
                var value = IntegrationValidation.NormalizeSafeConfig(
                    input.Config, ConnectionConfigKeys);
                if (!string.Equals(value, configJson, StringComparison.Ordinal))
                {
                    configJson = value;
                    changed.Add("config");
                }
            }

            if (changed.Count == 0)
            {
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                return new IntegrationMutationResult<IntegrationConnectionRecord>(current, [], true);
            }

            entity.Name = name;
            entity.AdapterKind = adapterKind;
            entity.Status = status;
            entity.SecretReference = secretReference;
            entity.ConfigJson = configJson;
            entity.Version += 1;
            entity.UpdatedAt = Timestamp(now);
            try
            {
                await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (DbUpdateException exception) when (IsUniqueViolation(exception))
            {
                throw new OperationsConflictException(
                    "A connection with this name already exists.",
                    "integration.connection.name-conflict");
            }

            return new IntegrationMutationResult<IntegrationConnectionRecord>(
                ToRecord(entity), changed, false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task DeleteConnectionForRollbackAsync(
        string organizationId,
        string connectionId,
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            RequireOrganization(organizationId);
            RequireIdentifier(connectionId, "connectionId");
            await using var context = OpenOrganization(organizationId);
            var entity = await context.IntegrationConnections
                .SingleOrDefaultAsync(
                    item => item.OrganizationId == organizationId && item.ConnectionId == connectionId,
                    cancellationToken)
                .ConfigureAwait(false);
            if (entity is not null)
            {
                context.IntegrationConnections.Remove(entity);
                await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyList<IntegrationGrantRecord>> ListGrantsAsync(
        string organizationId,
        string? connectionId = null,
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            RequireOrganization(organizationId);
            await using var context = OpenOrganization(organizationId);
            var query = context.IntegrationConnectionGrants
                .AsNoTracking()
                .Where(item => item.OrganizationId == organizationId);
            if (connectionId is not null)
            {
                query = query.Where(item => item.ConnectionId == connectionId);
            }

            var items = await query
                .OrderBy(item => item.CreatedAt)
                .ThenBy(item => item.GrantId)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);
            return items.Select(ToRecord).ToArray();
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IntegrationGrantRecord?> GetGrantAsync(
        string organizationId,
        string grantId,
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            RequireOrganization(organizationId);
            RequireIdentifier(grantId, "grantId");
            await using var context = OpenOrganization(organizationId);
            return await ReadGrantByIdAsync(context, organizationId, grantId, cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IntegrationMutationResult<IntegrationGrantRecord>> CreateGrantAsync(
        string organizationId,
        string connectionId,
        IntegrationGrantWriteInput input,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            RequireOrganization(organizationId);
            RequireIdentifier(connectionId, "connectionId");
            ArgumentNullException.ThrowIfNull(input);
            var granteeType = input.GranteeType?.Trim().ToLowerInvariant() ?? string.Empty;
            if (!IntegrationGranteeTypes.IsValid(granteeType))
            {
                throw new OperationsValidationException("granteeType must be endpoint or rule.");
            }

            var granteeId = IntegrationValidation.RequireGranteeId(input.GranteeId);
            var operations = IntegrationValidation.NormalizeOperations(
                input.Operations, IntegrationActionOperations.GrantCatalogue);
            var status = string.IsNullOrWhiteSpace(input.Status)
                ? IntegrationGrantStatuses.Active
                : input.Status.Trim().ToLowerInvariant();
            if (!IntegrationGrantStatuses.IsValid(status))
            {
                throw new OperationsValidationException("status must be active or revoked.");
            }

            var operationsJson = JsonSerializer.Serialize(operations, OperationsJson.Options);
            var id = OperationsIds.NewIntegrationGrant();
            await using var context = OpenOrganization(organizationId);
            await using var transaction = await context.Database
                .BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            if (await ReadConnectionByIdAsync(context, organizationId, connectionId, cancellationToken)
                    .ConfigureAwait(false) is null)
            {
                throw new OperationsNotFoundException("integration_connection", connectionId);
            }

            var entity = new IntegrationConnectionGrantEntity
            {
                OrganizationId = organizationId,
                GrantId = id,
                ConnectionId = connectionId,
                GranteeType = granteeType,
                GranteeId = granteeId,
                OperationsJson = operationsJson,
                Status = status,
                Version = 1,
                CreatedAt = Timestamp(now),
                UpdatedAt = Timestamp(now),
            };
            context.IntegrationConnectionGrants.Add(entity);
            try
            {
                await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (DbUpdateException exception) when (IsUniqueViolation(exception))
            {
                throw new OperationsConflictException(
                    "A grant for this connection and grantee already exists.",
                    "integration.grant.conflict");
            }

            return new IntegrationMutationResult<IntegrationGrantRecord>(
                ToRecord(entity),
                ["granteeType", "granteeId", "operations", "status"],
                false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IntegrationMutationResult<IntegrationGrantRecord>> UpdateGrantAsync(
        string organizationId,
        string grantId,
        IntegrationGrantWriteInput input,
        DateTimeOffset? expectedUpdatedAt,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            RequireOrganization(organizationId);
            RequireIdentifier(grantId, "grantId");
            ArgumentNullException.ThrowIfNull(input);
            await using var context = OpenOrganization(organizationId);
            await using var transaction = await context.Database
                .BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            var entity = await context.IntegrationConnectionGrants
                .SingleOrDefaultAsync(
                    item => item.OrganizationId == organizationId && item.GrantId == grantId,
                    cancellationToken)
                .ConfigureAwait(false);
            if (entity is null)
            {
                throw new OperationsNotFoundException("integration_grant", grantId);
            }

            var current = ToRecord(entity);
            if (expectedUpdatedAt is not null && current.UpdatedAt != expectedUpdatedAt)
            {
                throw new OperationsPreconditionFailedException(
                    "The grant changed since it was read.");
            }

            var operationsJson = entity.OperationsJson;
            var status = entity.Status;
            var changed = new List<string>();
            if (input.Operations is not null)
            {
                var operations = IntegrationValidation.NormalizeOperations(
                    input.Operations, IntegrationActionOperations.GrantCatalogue);
                var value = JsonSerializer.Serialize(operations, OperationsJson.Options);
                if (!string.Equals(value, operationsJson, StringComparison.Ordinal))
                {
                    operationsJson = value;
                    changed.Add("operations");
                }
            }

            if (input.Status is not null)
            {
                var value = input.Status.Trim().ToLowerInvariant();
                if (!IntegrationGrantStatuses.IsValid(value))
                {
                    throw new OperationsValidationException("status must be active or revoked.");
                }

                if (!string.Equals(value, status, StringComparison.Ordinal))
                {
                    status = value;
                    changed.Add("status");
                }
            }

            if (changed.Count == 0)
            {
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                return new IntegrationMutationResult<IntegrationGrantRecord>(current, [], true);
            }

            entity.OperationsJson = operationsJson;
            entity.Status = status;
            entity.Version += 1;
            entity.UpdatedAt = Timestamp(now);
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return new IntegrationMutationResult<IntegrationGrantRecord>(ToRecord(entity), changed, false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task DeleteGrantForRollbackAsync(
        string organizationId,
        string grantId,
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            RequireOrganization(organizationId);
            RequireIdentifier(grantId, "grantId");
            await using var context = OpenOrganization(organizationId);
            var entity = await context.IntegrationConnectionGrants
                .SingleOrDefaultAsync(
                    item => item.OrganizationId == organizationId && item.GrantId == grantId,
                    cancellationToken)
                .ConfigureAwait(false);
            if (entity is not null)
            {
                context.IntegrationConnectionGrants.Remove(entity);
                await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyList<IntegrationEndpointRecord>> ListEndpointsAsync(
        string organizationId,
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            RequireOrganization(organizationId);
            await using var context = OpenOrganization(organizationId);
            var items = await context.IntegrationInboundEndpoints
                .AsNoTracking()
                .Where(item => item.OrganizationId == organizationId)
                .OrderBy(item => item.CreatedAt)
                .ThenBy(item => item.EndpointId)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);
            return items.Select(ToRecord).ToArray();
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IntegrationEndpointRecord?> GetEndpointAsync(
        string organizationId,
        string endpointId,
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            RequireOrganization(organizationId);
            RequireIdentifier(endpointId, "endpointId");
            await using var context = OpenOrganization(organizationId);
            return await ReadEndpointByIdAsync(context, organizationId, endpointId, cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IntegrationMutationResult<IntegrationEndpointRecord>> CreateEndpointAsync(
        string organizationId,
        IntegrationEndpointWriteInput input,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            RequireOrganization(organizationId);
            ArgumentNullException.ThrowIfNull(input);
            var connectionId = input.ConnectionId?.Trim() ?? string.Empty;
            RequireIdentifier(connectionId, "connectionId");
            var name = IntegrationValidation.RequireName(input.Name);
            var mappingType = input.MappingType?.Trim().ToLowerInvariant() ?? string.Empty;
            if (!IntegrationMappingTypes.IsValid(mappingType))
            {
                throw new OperationsValidationException(
                    "mappingType must be event.record or work_item.create.");
            }

            var mappingConfigJson = NormalizeEndpointMappingConfig(input.MappingConfig, mappingType);
            var status = string.IsNullOrWhiteSpace(input.Status)
                ? IntegrationEndpointStatuses.Active
                : input.Status.Trim().ToLowerInvariant();
            if (!IntegrationEndpointStatuses.IsValid(status))
            {
                throw new OperationsValidationException("status must be active or disabled.");
            }

            var maxBodyBytes = input.MaxBodyBytes ?? 16384;
            if (maxBodyBytes is < 256 or > 1048576)
            {
                throw new OperationsValidationException(
                    "maxBodyBytes must be between 256 and 1048576.");
            }

            var rateLimit = input.RateLimitPerMinute ?? 60;
            if (rateLimit is < 1 or > 600)
            {
                throw new OperationsValidationException(
                    "rateLimitPerMinute must be between 1 and 600.");
            }

            var replayWindow = input.ReplayWindowSeconds ?? 300;
            if (replayWindow is < 30 or > 86400)
            {
                throw new OperationsValidationException(
                    "replayWindowSeconds must be between 30 and 86400.");
            }

            var id = OperationsIds.NewIntegrationEndpoint();
            await using var context = OpenOrganization(organizationId);
            await using var transaction = await context.Database
                .BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            if (await ReadConnectionByIdAsync(context, organizationId, connectionId, cancellationToken)
                    .ConfigureAwait(false) is null)
            {
                throw new OperationsNotFoundException("integration_connection", connectionId);
            }

            var entity = new IntegrationInboundEndpointEntity
            {
                OrganizationId = organizationId,
                EndpointId = id,
                ConnectionId = connectionId,
                Name = name,
                MappingType = mappingType,
                MappingConfigJson = mappingConfigJson,
                Status = status,
                MaxBodyBytes = maxBodyBytes,
                RateLimitPerMinute = rateLimit,
                ReplayWindowSeconds = replayWindow,
                Version = 1,
                CreatedAt = Timestamp(now),
                UpdatedAt = Timestamp(now),
            };
            context.IntegrationInboundEndpoints.Add(entity);
            try
            {
                await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (DbUpdateException exception) when (IsUniqueViolation(exception))
            {
                throw new OperationsConflictException(
                    "An endpoint with this name already exists.",
                    "integration.endpoint.name-conflict");
            }

            return new IntegrationMutationResult<IntegrationEndpointRecord>(
                ToRecord(entity),
                ["connectionId", "name", "mappingType", "mappingConfig", "status",
                    "maxBodyBytes", "rateLimitPerMinute", "replayWindowSeconds"],
                false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IntegrationMutationResult<IntegrationEndpointRecord>> UpdateEndpointAsync(
        string organizationId,
        string endpointId,
        IntegrationEndpointWriteInput input,
        DateTimeOffset? expectedUpdatedAt,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            RequireOrganization(organizationId);
            RequireIdentifier(endpointId, "endpointId");
            ArgumentNullException.ThrowIfNull(input);
            await using var context = OpenOrganization(organizationId);
            await using var transaction = await context.Database
                .BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            var entity = await context.IntegrationInboundEndpoints
                .SingleOrDefaultAsync(
                    item => item.OrganizationId == organizationId && item.EndpointId == endpointId,
                    cancellationToken)
                .ConfigureAwait(false);
            if (entity is null)
            {
                throw new OperationsNotFoundException("integration_endpoint", endpointId);
            }

            var current = ToRecord(entity);
            if (expectedUpdatedAt is not null && current.UpdatedAt != expectedUpdatedAt)
            {
                throw new OperationsPreconditionFailedException(
                    "The endpoint changed since it was read.");
            }

            var name = entity.Name;
            var mappingType = entity.MappingType;
            var mappingConfigJson = entity.MappingConfigJson;
            var status = entity.Status;
            var maxBodyBytes = entity.MaxBodyBytes;
            var rateLimit = entity.RateLimitPerMinute;
            var replayWindow = entity.ReplayWindowSeconds;
            var changed = new List<string>();
            if (input.ConnectionId is not null
                && !string.Equals(input.ConnectionId.Trim(), entity.ConnectionId, StringComparison.Ordinal))
            {
                throw new OperationsValidationException(
                    "connectionId cannot be changed on an endpoint.");
            }

            if (input.Name is not null)
            {
                var value = IntegrationValidation.RequireName(input.Name);
                if (!string.Equals(value, name, StringComparison.Ordinal))
                {
                    name = value;
                    changed.Add("name");
                }
            }

            if (input.MappingType is not null)
            {
                var value = input.MappingType.Trim().ToLowerInvariant();
                if (!IntegrationMappingTypes.IsValid(value))
                {
                    throw new OperationsValidationException(
                        "mappingType must be event.record or work_item.create.");
                }

                if (!string.Equals(value, mappingType, StringComparison.Ordinal))
                {
                    mappingType = value;
                    changed.Add("mappingType");
                }
            }

            if (input.MappingConfig is not null)
            {
                var value = NormalizeEndpointMappingConfig(input.MappingConfig, mappingType);
                if (!string.Equals(value, mappingConfigJson, StringComparison.Ordinal))
                {
                    mappingConfigJson = value;
                    changed.Add("mappingConfig");
                }
            }

            if (input.Status is not null)
            {
                var value = input.Status.Trim().ToLowerInvariant();
                if (!IntegrationEndpointStatuses.IsValid(value))
                {
                    throw new OperationsValidationException("status must be active or disabled.");
                }

                if (!string.Equals(value, status, StringComparison.Ordinal))
                {
                    status = value;
                    changed.Add("status");
                }
            }

            if (input.MaxBodyBytes is not null)
            {
                var value = input.MaxBodyBytes.Value;
                if (value is < 256 or > 1048576)
                {
                    throw new OperationsValidationException(
                        "maxBodyBytes must be between 256 and 1048576.");
                }

                if (value != maxBodyBytes)
                {
                    maxBodyBytes = value;
                    changed.Add("maxBodyBytes");
                }
            }

            if (input.RateLimitPerMinute is not null)
            {
                var value = input.RateLimitPerMinute.Value;
                if (value is < 1 or > 600)
                {
                    throw new OperationsValidationException(
                        "rateLimitPerMinute must be between 1 and 600.");
                }

                if (value != rateLimit)
                {
                    rateLimit = value;
                    changed.Add("rateLimitPerMinute");
                }
            }

            if (input.ReplayWindowSeconds is not null)
            {
                var value = input.ReplayWindowSeconds.Value;
                if (value is < 30 or > 86400)
                {
                    throw new OperationsValidationException(
                        "replayWindowSeconds must be between 30 and 86400.");
                }

                if (value != replayWindow)
                {
                    replayWindow = value;
                    changed.Add("replayWindowSeconds");
                }
            }

            if (changed.Count == 0)
            {
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                return new IntegrationMutationResult<IntegrationEndpointRecord>(current, [], true);
            }

            entity.Name = name;
            entity.MappingType = mappingType;
            entity.MappingConfigJson = mappingConfigJson;
            entity.Status = status;
            entity.MaxBodyBytes = maxBodyBytes;
            entity.RateLimitPerMinute = rateLimit;
            entity.ReplayWindowSeconds = replayWindow;
            entity.Version += 1;
            entity.UpdatedAt = Timestamp(now);
            try
            {
                await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (DbUpdateException exception) when (IsUniqueViolation(exception))
            {
                throw new OperationsConflictException(
                    "An endpoint with this name already exists.",
                    "integration.endpoint.name-conflict");
            }

            return new IntegrationMutationResult<IntegrationEndpointRecord>(ToRecord(entity), changed, false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task DeleteEndpointForRollbackAsync(
        string organizationId,
        string endpointId,
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            RequireOrganization(organizationId);
            RequireIdentifier(endpointId, "endpointId");
            await using var context = OpenOrganization(organizationId);
            var entity = await context.IntegrationInboundEndpoints
                .SingleOrDefaultAsync(
                    item => item.OrganizationId == organizationId && item.EndpointId == endpointId,
                    cancellationToken)
                .ConfigureAwait(false);
            if (entity is not null)
            {
                context.IntegrationInboundEndpoints.Remove(entity);
                await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IntegrationEndpointRecord?> FindInboundEndpointAsync(
        string endpointId,
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            RequireIdentifier(endpointId, "endpointId");
            await using var context = OpenTrusted();
            var entity = await context.IntegrationInboundEndpoints
                .AsNoTracking()
                .SingleOrDefaultAsync(item => item.EndpointId == endpointId, cancellationToken)
                .ConfigureAwait(false);
            return entity is null ? null : ToRecord(entity);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<int> CountInboundRequestsAsync(
        string organizationId,
        string endpointId,
        DateTimeOffset since,
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            RequireOrganization(organizationId);
            RequireIdentifier(endpointId, "endpointId");
            var sinceText = Timestamp(since);
            await using var context = OpenOrganization(organizationId);
            var receivedAt = await context.IntegrationInboundReceipts
                .AsNoTracking()
                .Where(item => item.OrganizationId == organizationId
                    && item.EndpointId == endpointId)
                .Select(item => item.ReceivedAt)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);
            return receivedAt.Count(value => string.Compare(value, sinceText, StringComparison.Ordinal) >= 0);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<bool> HasInboundReceiptAsync(
        string organizationId,
        string endpointId,
        string providerEventId,
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            RequireOrganization(organizationId);
            RequireIdentifier(endpointId, "endpointId");
            RequireIdentifier(providerEventId, "providerEventId");
            await using var context = OpenOrganization(organizationId);
            return await ReadReceiptIdByDedupeAsync(
                    context, organizationId, endpointId, providerEventId, cancellationToken)
                .ConfigureAwait(false) is not null;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IntegrationReceiptRecord> RecordInboundRejectedAsync(
        string organizationId,
        IntegrationEndpointRecord endpoint,
        string? providerEventId,
        string reasonCode,
        string? payloadHash,
        int payloadBytes,
        DateTimeOffset now,
        CancellationToken cancellationToken = default,
        int? rateLimitPerMinute = null)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            RequireOrganization(organizationId);
            ArgumentNullException.ThrowIfNull(endpoint);
            var id = OperationsIds.NewIntegrationReceipt();
            await using var context = OpenOrganization(organizationId);
            await using var transaction = await context.Database
                .BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            await EnforceInboundRateLimitAsync(
                    context,
                    organizationId,
                    endpoint.EndpointId,
                    now,
                    rateLimitPerMinute,
                    cancellationToken)
                .ConfigureAwait(false);
            context.IntegrationInboundReceipts.Add(new IntegrationInboundReceiptEntity
            {
                OrganizationId = organizationId,
                ReceiptId = id,
                EndpointId = endpoint.EndpointId,
                ConnectionId = endpoint.ConnectionId,
                ProviderEventId = providerEventId,
                Status = IntegrationReceiptStatuses.Rejected,
                ReasonCode = reasonCode,
                DedupeKey = null,
                PayloadHash = payloadHash,
                PayloadBytes = payloadBytes,
                ReceivedAt = Timestamp(now),
            });
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return new IntegrationReceiptRecord(
                organizationId, id, endpoint.EndpointId, endpoint.ConnectionId,
                providerEventId, IntegrationReceiptStatuses.Rejected, reasonCode,
                null, payloadHash, payloadBytes, now);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IntegrationInboundResult> AcceptInboundEventAsync(
        string organizationId,
        IntegrationEndpointRecord endpoint,
        string providerEventId,
        string payloadHash,
        int payloadBytes,
        string eventType,
        DateTimeOffset now,
        CancellationToken cancellationToken = default,
        int? rateLimitPerMinute = null)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            RequireOrganization(organizationId);
            ArgumentNullException.ThrowIfNull(endpoint);
            RequireIdentifier(providerEventId, "providerEventId");
            var dedupeKey = providerEventId;
            await using var context = OpenOrganization(organizationId);
            await using var transaction = await context.Database
                .BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            var existingReceiptId = await ReadReceiptIdByDedupeAsync(
                    context, organizationId, endpoint.EndpointId, dedupeKey, cancellationToken)
                .ConfigureAwait(false);
            if (existingReceiptId is not null)
            {
                var eventKey = $"integration:{endpoint.EndpointId}:{providerEventId}";
                await CountBusinessEventDuplicateIfExistsAsync(
                        context, organizationId, eventKey, "integration.event.received", now,
                        cancellationToken)
                    .ConfigureAwait(false);
                await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                return new IntegrationInboundResult(existingReceiptId, true, string.Empty, null);
            }

            await EnforceInboundRateLimitAsync(
                    context,
                    organizationId,
                    endpoint.EndpointId,
                    now,
                    rateLimitPerMinute,
                    cancellationToken)
                .ConfigureAwait(false);
            var receiptId = OperationsIds.NewIntegrationReceipt();
            context.IntegrationInboundReceipts.Add(new IntegrationInboundReceiptEntity
            {
                OrganizationId = organizationId,
                ReceiptId = receiptId,
                EndpointId = endpoint.EndpointId,
                ConnectionId = endpoint.ConnectionId,
                ProviderEventId = providerEventId,
                Status = IntegrationReceiptStatuses.Accepted,
                ReasonCode = null,
                DedupeKey = dedupeKey,
                PayloadHash = payloadHash,
                PayloadBytes = payloadBytes,
                ReceivedAt = Timestamp(now),
            });
            string? workItemId = null;
            if (endpoint.MappingType == IntegrationMappingTypes.WorkItemCreate)
            {
                workItemId = OperationsIds.NewWorkItem();
                var (priority, kind) = ReadEndpointMappingConfig(endpoint.MappingConfigJson);
                context.WorkItems.Add(new WorkItemEntity
                {
                    WorkItemId = workItemId,
                    OrganizationId = organizationId,
                    OperationId = null,
                    QueueId = null,
                    Kind = kind,
                    Title = $"Integration event: {eventType}",
                    Description = null,
                    Status = "open",
                    Priority = priority,
                    AssigneeType = null,
                    AssigneeId = null,
                    DueAt = null,
                    CompletionCriteriaJson = "[]",
                    BlockedReasonCode = null,
                    CancellationReasonCode = null,
                    Version = 1,
                    CreatedAt = Timestamp(now),
                    UpdatedAt = Timestamp(now),
                    CompletedAt = null,
                    CancelledAt = null,
                });
            }

            var safeEventType = OperationsDefinitionValidator.IsSafeToken(eventType, 100)
                ? eventType
                : "unknown";
            var payload = new Dictionary<string, object?>
            {
                ["endpointId"] = endpoint.EndpointId,
                ["providerEventId"] = providerEventId,
                ["eventType"] = safeEventType,
                ["mappingType"] = endpoint.MappingType,
            };
            if (workItemId is not null)
            {
                payload["workItemId"] = workItemId;
            }

            var payloadJson = JsonSerializer.Serialize(payload, OperationsJson.Options);
            var businessEventId = InsertBusinessEvent(
                context, organizationId,
                "integration.event.received", "integration_endpoint", endpoint.EndpointId,
                BusinessEventSources.Integration, providerEventId,
                $"integration:{endpoint.EndpointId}:{providerEventId}",
                payloadJson, now);
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return new IntegrationInboundResult(
                receiptId, false, businessEventId ?? string.Empty, workItemId);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyList<IntegrationReceiptRecord>> ListReceiptsAsync(
        string organizationId,
        string? endpointId = null,
        int limit = 100,
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            RequireOrganization(organizationId);
            var bounded = Math.Clamp(limit, 1, 200);
            await using var context = OpenOrganization(organizationId);
            var query = context.IntegrationInboundReceipts
                .AsNoTracking()
                .Where(item => item.OrganizationId == organizationId);
            if (endpointId is not null)
            {
                query = query.Where(item => item.EndpointId == endpointId);
            }

            var items = await query
                .OrderByDescending(item => item.ReceivedAt)
                .ThenByDescending(item => item.ReceiptId)
                .Take(bounded)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);
            return items.Select(ToRecord).ToArray();
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IntegrationActionEnqueueResult> EnqueueIntegrationActionAsync(
        string organizationId,
        IntegrationActionEnqueueInput input,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            RequireOrganization(organizationId);
            ArgumentNullException.ThrowIfNull(input);
            var connectionId = input.ConnectionId?.Trim() ?? string.Empty;
            RequireIdentifier(connectionId, "connectionId");
            var operation = input.Operation?.Trim().ToLowerInvariant() ?? string.Empty;
            if (!IntegrationActionOperations.IsValid(operation))
            {
                throw new OperationsValidationException(
                    "operation must be notification.deliver or webhook.post.");
            }

            var idempotencyKey = IntegrationValidation.RequireIdempotencyKey(input.IdempotencyKey);
            var ruleId = IntegrationValidation.OptionalSafeToken(input.RuleId, "ruleId", 128);
            var payloadJson = NormalizeActionPayload(input.Payload);
            var actionId = OperationsIds.NewIntegrationAction();
            await using var context = OpenOrganization(organizationId);
            await using var transaction = await context.Database
                .BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            var integrationConnection = await ReadConnectionByIdAsync(
                    context, organizationId, connectionId, cancellationToken)
                .ConfigureAwait(false)
                ?? throw new OperationsNotFoundException("integration_connection", connectionId);
            if (integrationConnection.Status != IntegrationConnectionStatuses.Active)
            {
                throw new OperationsConflictException(
                    "The connection is disabled.", "integration.connection.disabled");
            }

            var allowed = ruleId is not null
                ? await HasActiveGrantAsync(
                        context, organizationId, connectionId,
                        IntegrationGranteeTypes.Rule, ruleId, operation, cancellationToken)
                    .ConfigureAwait(false)
                : await HasAnyActiveGrantForOperationAsync(
                        context, organizationId, connectionId, operation, cancellationToken)
                    .ConfigureAwait(false);
            if (!allowed)
            {
                throw new OperationsConflictException(
                    "No active grant allows this operation on this connection.",
                    "integration.grant.required");
            }

            var existing = await ReadActionByKeyAsync(
                    context, organizationId, connectionId, idempotencyKey, cancellationToken)
                .ConfigureAwait(false);
            if (existing is not null)
            {
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                return new IntegrationActionEnqueueResult(existing, false);
            }

            var entity = new IntegrationActionOutboxEntity
            {
                OrganizationId = organizationId,
                ActionId = actionId,
                ConnectionId = connectionId,
                Operation = operation,
                RuleId = ruleId,
                SourceEventId = null,
                SourceType = "admin",
                SourceId = ruleId ?? connectionId,
                TargetJson = "{}",
                RequestJson = payloadJson,
                IdempotencyKey = idempotencyKey,
                Status = IntegrationActionStatuses.Pending,
                Attempts = 0,
                TimeoutSeconds = 15,
                LeaseOwner = null,
                LeaseExpiresAt = null,
                NextAttemptAt = Timestamp(now),
                LastErrorCode = null,
                LastError = null,
                ExternalId = null,
                ExternalFreshnessAt = null,
                ResponseJson = null,
                ExceptionWorkItemId = null,
                CreatedAt = Timestamp(now),
                UpdatedAt = Timestamp(now),
                CompletedAt = null,
            };
            context.IntegrationActionOutboxes.Add(entity);
            try
            {
                await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                return new IntegrationActionEnqueueResult(ToRecord(entity), true);
            }
            catch (DbUpdateException exception) when (IsUniqueViolation(exception))
            {
                await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
                await using var retryContext = OpenOrganization(organizationId);
                var duplicate = await ReadActionByKeyAsync(
                        retryContext, organizationId, connectionId, idempotencyKey, cancellationToken)
                    .ConfigureAwait(false)
                    ?? throw new OperationsConflictException(
                        "Integration action could not be queued.",
                        "integration.action.conflict");
                return new IntegrationActionEnqueueResult(duplicate, false);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyList<IntegrationActionRecord>> ListActionsAsync(
        string organizationId,
        string? status = null,
        int limit = 100,
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            RequireOrganization(organizationId);
            var bounded = Math.Clamp(limit, 1, 200);
            await using var context = OpenOrganization(organizationId);
            var query = context.IntegrationActionOutboxes
                .AsNoTracking()
                .Where(item => item.OrganizationId == organizationId);
            if (status is not null)
            {
                query = query.Where(item => item.Status == status);
            }

            var items = await query
                .OrderByDescending(item => item.CreatedAt)
                .ThenByDescending(item => item.ActionId)
                .Take(bounded)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);
            return items.Select(ToRecord).ToArray();
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IntegrationActionRecord?> GetActionAsync(
        string organizationId,
        string actionId,
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            RequireOrganization(organizationId);
            RequireIdentifier(actionId, "actionId");
            await using var context = OpenOrganization(organizationId);
            return await ReadActionByIdAsync(context, organizationId, actionId, cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyList<IntegrationActionRecord>> ClaimDueIntegrationActionsAsync(
        string leaseOwner,
        DateTimeOffset leaseExpiresAt,
        DateTimeOffset now,
        int limit = 20,
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            RequireIdentifier(leaseOwner, "leaseOwner");
            var bounded = Math.Clamp(limit, 1, 100);
            var nowText = Timestamp(now);
            var expiresText = Timestamp(leaseExpiresAt);
            await using var context = OpenTrusted();
            await using var transaction = await context.Database
                .BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            var candidates = await context.IntegrationActionOutboxes
                .Where(item => item.Status == IntegrationActionStatuses.Pending
                    || item.Status == IntegrationActionStatuses.Dispatching)
                .OrderBy(item => item.CreatedAt)
                .ThenBy(item => item.ActionId)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);
            candidates = candidates
                .Where(item =>
                    (item.Status == IntegrationActionStatuses.Pending
                        && (item.NextAttemptAt == null
                            || string.Compare(item.NextAttemptAt, nowText, StringComparison.Ordinal) <= 0))
                    || (item.Status == IntegrationActionStatuses.Dispatching
                        && (item.LeaseExpiresAt == null
                            || string.Compare(item.LeaseExpiresAt, nowText, StringComparison.Ordinal) <= 0)))
                .Take(bounded)
                .ToList();
            foreach (var candidate in candidates)
            {
                candidate.Status = IntegrationActionStatuses.Dispatching;
                candidate.LeaseOwner = leaseOwner;
                candidate.LeaseExpiresAt = expiresText;
                candidate.Attempts += 1;
                candidate.UpdatedAt = nowText;
            }

            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return candidates.Select(ToRecord).ToArray();
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IntegrationActionRecord?> SucceedIntegrationActionAsync(
        string organizationId,
        string actionId,
        string leaseOwner,
        string? externalId,
        DateTimeOffset? freshnessAt,
        string responseJson,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            RequireOrganization(organizationId);
            RequireIdentifier(actionId, "actionId");
            RequireIdentifier(leaseOwner, "leaseOwner");
            await using var context = OpenOrganization(organizationId);
            await using var transaction = await context.Database
                .BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            var entity = await context.IntegrationActionOutboxes
                .SingleOrDefaultAsync(
                    item => item.OrganizationId == organizationId && item.ActionId == actionId,
                    cancellationToken)
                .ConfigureAwait(false);
            if (entity is null
                || entity.Status != IntegrationActionStatuses.Dispatching
                || !string.Equals(entity.LeaseOwner, leaseOwner, StringComparison.Ordinal))
            {
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                return null;
            }

            entity.Status = IntegrationActionStatuses.Succeeded;
            entity.ExternalId = externalId;
            entity.ExternalFreshnessAt = freshnessAt is null ? null : Timestamp(freshnessAt.Value);
            entity.ResponseJson = responseJson;
            entity.LeaseOwner = null;
            entity.LeaseExpiresAt = null;
            entity.NextAttemptAt = null;
            entity.LastErrorCode = null;
            entity.LastError = null;
            entity.UpdatedAt = Timestamp(now);
            entity.CompletedAt = Timestamp(now);
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return ToRecord(entity);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<(IntegrationActionRecord Action, bool Final)?> FailIntegrationActionAsync(
        string organizationId,
        string actionId,
        string leaseOwner,
        string reasonCode,
        string detail,
        int maxAttempts,
        TimeSpan retryDelay,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            RequireOrganization(organizationId);
            RequireIdentifier(actionId, "actionId");
            RequireIdentifier(leaseOwner, "leaseOwner");
            await using var context = OpenOrganization(organizationId);
            await using var transaction = await context.Database
                .BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            var entity = await context.IntegrationActionOutboxes
                .SingleOrDefaultAsync(
                    item => item.OrganizationId == organizationId && item.ActionId == actionId,
                    cancellationToken)
                .ConfigureAwait(false);
            if (entity is null
                || entity.Status != IntegrationActionStatuses.Dispatching
                || !string.Equals(entity.LeaseOwner, leaseOwner, StringComparison.Ordinal))
            {
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                return null;
            }

            var final = entity.Attempts >= maxAttempts;
            entity.Status = final
                ? IntegrationActionStatuses.Failed
                : IntegrationActionStatuses.Pending;
            entity.LastErrorCode = reasonCode;
            entity.LastError = detail;
            entity.LeaseOwner = null;
            entity.LeaseExpiresAt = null;
            entity.NextAttemptAt = final ? null : Timestamp(now + retryDelay);
            entity.UpdatedAt = Timestamp(now);
            entity.CompletedAt = final ? Timestamp(now) : null;
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return (ToRecord(entity), final);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IntegrationActionUnknownResult?> MarkIntegrationActionUnknownAsync(
        string organizationId,
        string actionId,
        string leaseOwner,
        string reasonCode,
        string detail,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            RequireOrganization(organizationId);
            RequireIdentifier(actionId, "actionId");
            RequireIdentifier(leaseOwner, "leaseOwner");
            var nowText = Timestamp(now);
            var truncated = detail.Length > 1000 ? detail[..1000] : detail;
            await using var context = OpenOrganization(organizationId);
            await using var transaction = await context.Database
                .BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            var current = await context.IntegrationActionOutboxes
                .SingleOrDefaultAsync(
                    item => item.OrganizationId == organizationId && item.ActionId == actionId,
                    cancellationToken)
                .ConfigureAwait(false);
            if (current is null
                || current.Status != IntegrationActionStatuses.Dispatching
                || !string.Equals(current.LeaseOwner, leaseOwner, StringComparison.Ordinal))
            {
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                return null;
            }

            var workItemId = OperationsIds.NewWorkItem();
            context.WorkItems.Add(new WorkItemEntity
            {
                WorkItemId = workItemId,
                OrganizationId = organizationId,
                OperationId = null,
                QueueId = null,
                Kind = "integration_exception",
                Title = "Integration action needs review",
                Description = truncated,
                Status = "open",
                Priority = "high",
                AssigneeType = null,
                AssigneeId = null,
                DueAt = null,
                CompletionCriteriaJson = "[]",
                BlockedReasonCode = null,
                CancellationReasonCode = null,
                Version = 1,
                CreatedAt = nowText,
                UpdatedAt = nowText,
                CompletedAt = null,
                CancelledAt = null,
            });
            current.Status = IntegrationActionStatuses.Unknown;
            current.LastErrorCode = reasonCode;
            current.LastError = detail;
            current.LeaseOwner = null;
            current.LeaseExpiresAt = null;
            current.NextAttemptAt = null;
            current.ExceptionWorkItemId = workItemId;
            current.UpdatedAt = nowText;
            current.CompletedAt = nowText;
            var exceptionId = OperationsIds.NewIntegrationException();
            var exception = new IntegrationActionExceptionEntity
            {
                OrganizationId = organizationId,
                ExceptionId = exceptionId,
                ActionId = actionId,
                ConnectionId = current.ConnectionId,
                WorkItemId = workItemId,
                Status = "open",
                ReasonCode = reasonCode,
                Detail = truncated,
                ResolutionNote = null,
                CreatedAt = nowText,
                UpdatedAt = nowText,
                ResolvedAt = null,
            };
            context.IntegrationActionExceptions.Add(exception);
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return new IntegrationActionUnknownResult(ToRecord(current), ToRecord(exception));
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyList<IntegrationActionExceptionRecord>> ListExceptionsAsync(
        string organizationId,
        string? status = null,
        int limit = 100,
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            RequireOrganization(organizationId);
            var bounded = Math.Clamp(limit, 1, 200);
            await using var context = OpenOrganization(organizationId);
            var query = context.IntegrationActionExceptions
                .AsNoTracking()
                .Where(item => item.OrganizationId == organizationId);
            if (status is not null)
            {
                query = query.Where(item => item.Status == status);
            }

            var items = await query
                .OrderByDescending(item => item.CreatedAt)
                .ThenByDescending(item => item.ExceptionId)
                .Take(bounded)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);
            return items.Select(ToRecord).ToArray();
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IntegrationActionRecord?> RetryFailedIntegrationActionAsync(
        string organizationId,
        string actionId,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            RequireOrganization(organizationId);
            RequireIdentifier(actionId, "actionId");
            await using var context = OpenOrganization(organizationId);
            await using var transaction = await context.Database
                .BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            var entity = await context.IntegrationActionOutboxes
                .SingleOrDefaultAsync(
                    item => item.OrganizationId == organizationId && item.ActionId == actionId,
                    cancellationToken)
                .ConfigureAwait(false)
                ?? throw new OperationsNotFoundException("integration_action", actionId);
            if (entity.Status == IntegrationActionStatuses.Unknown)
            {
                throw new OperationsConflictException(
                    "An unknown outcome is never retried automatically. Resolve the exception work item.",
                    "integration.action.unknown");
            }

            if (entity.Status != IntegrationActionStatuses.Failed)
            {
                throw new OperationsConflictException(
                    "Only failed actions can be retried.",
                    "integration.action.not-failed");
            }

            var nowText = Timestamp(now);
            entity.Status = IntegrationActionStatuses.Pending;
            entity.Attempts = 0;
            entity.NextAttemptAt = nowText;
            entity.LeaseOwner = null;
            entity.LeaseExpiresAt = null;
            entity.LastErrorCode = null;
            entity.LastError = null;
            entity.UpdatedAt = nowText;
            entity.CompletedAt = null;
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return ToRecord(entity);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IntegrationActionExceptionRecord> ResolveIntegrationExceptionAsync(
        string organizationId,
        string exceptionId,
        string? resolutionNote,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            RequireOrganization(organizationId);
            RequireIdentifier(exceptionId, "exceptionId");
            var note = string.IsNullOrWhiteSpace(resolutionNote)
                ? null
                : resolutionNote.Trim();
            if (note is { Length: > 500 } || note?.Any(char.IsControl) == true)
            {
                throw new OperationsValidationException(
                    "resolutionNote must be at most 500 printable characters.");
            }

            await using var context = OpenOrganization(organizationId);
            await using var transaction = await context.Database
                .BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            var current = await context.IntegrationActionExceptions
                .SingleOrDefaultAsync(
                    item => item.OrganizationId == organizationId && item.ExceptionId == exceptionId,
                    cancellationToken)
                .ConfigureAwait(false)
                ?? throw new OperationsNotFoundException("integration_exception", exceptionId);
            if (current.Status == "resolved")
            {
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                return ToRecord(current);
            }

            var nowText = Timestamp(now);
            current.Status = "resolved";
            current.ResolutionNote = note;
            current.UpdatedAt = nowText;
            current.ResolvedAt = nowText;
            var workItem = await context.WorkItems
                .SingleOrDefaultAsync(
                    item => item.OrganizationId == organizationId
                        && item.WorkItemId == current.WorkItemId
                        && item.Status == "open",
                    cancellationToken)
                .ConfigureAwait(false);
            if (workItem is not null)
            {
                workItem.Status = "done";
                workItem.Version += 1;
                workItem.UpdatedAt = nowText;
                workItem.CompletedAt = nowText;
            }

            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return ToRecord(current);
        }
        finally
        {
            _gate.Release();
        }
    }

    private static TResult Run<TResult>(Task<TResult> task) =>
        task.ConfigureAwait(false).GetAwaiter().GetResult();

    private static void Run(Task task) =>
        task.ConfigureAwait(false).GetAwaiter().GetResult();

    private OperationsDbContext OpenOrganization(string organizationId)
    {
        var context = OperationsModuleDatabase.CreateDbContext(_databasePath);
        context.UseScope(DataScope.ForOrganization(organizationId));
        return context;
    }

    private OperationsDbContext OpenTrusted()
    {
        var context = OperationsModuleDatabase.CreateDbContext(_databasePath);
        context.UseScope(_trustedScopes.CreateScope("background-worker"));
        return context;
    }

    private static async Task<IntegrationConnectionRecord?> ReadConnectionByIdAsync(
        OperationsDbContext context,
        string organizationId,
        string connectionId,
        CancellationToken cancellationToken)
    {
        var entity = await context.IntegrationConnections
            .AsNoTracking()
            .SingleOrDefaultAsync(
                item => item.OrganizationId == organizationId && item.ConnectionId == connectionId,
                cancellationToken)
            .ConfigureAwait(false);
        return entity is null ? null : ToRecord(entity);
    }

    private static async Task<IntegrationGrantRecord?> ReadGrantByIdAsync(
        OperationsDbContext context,
        string organizationId,
        string grantId,
        CancellationToken cancellationToken)
    {
        var entity = await context.IntegrationConnectionGrants
            .AsNoTracking()
            .SingleOrDefaultAsync(
                item => item.OrganizationId == organizationId && item.GrantId == grantId,
                cancellationToken)
            .ConfigureAwait(false);
        return entity is null ? null : ToRecord(entity);
    }

    private static async Task<IntegrationEndpointRecord?> ReadEndpointByIdAsync(
        OperationsDbContext context,
        string organizationId,
        string endpointId,
        CancellationToken cancellationToken)
    {
        var entity = await context.IntegrationInboundEndpoints
            .AsNoTracking()
            .SingleOrDefaultAsync(
                item => item.OrganizationId == organizationId && item.EndpointId == endpointId,
                cancellationToken)
            .ConfigureAwait(false);
        return entity is null ? null : ToRecord(entity);
    }

    private static async Task<IntegrationActionRecord?> ReadActionByIdAsync(
        OperationsDbContext context,
        string organizationId,
        string actionId,
        CancellationToken cancellationToken)
    {
        var entity = await context.IntegrationActionOutboxes
            .AsNoTracking()
            .SingleOrDefaultAsync(
                item => item.OrganizationId == organizationId && item.ActionId == actionId,
                cancellationToken)
            .ConfigureAwait(false);
        return entity is null ? null : ToRecord(entity);
    }

    private static async Task<IntegrationActionRecord?> ReadActionByKeyAsync(
        OperationsDbContext context,
        string organizationId,
        string connectionId,
        string idempotencyKey,
        CancellationToken cancellationToken)
    {
        var entity = await context.IntegrationActionOutboxes
            .AsNoTracking()
            .SingleOrDefaultAsync(
                item => item.OrganizationId == organizationId
                    && item.ConnectionId == connectionId
                    && item.IdempotencyKey == idempotencyKey,
                cancellationToken)
            .ConfigureAwait(false);
        return entity is null ? null : ToRecord(entity);
    }

    private static async Task<string?> ReadReceiptIdByDedupeAsync(
        OperationsDbContext context,
        string organizationId,
        string endpointId,
        string dedupeKey,
        CancellationToken cancellationToken)
    {
        var receiptId = await context.IntegrationInboundReceipts
            .AsNoTracking()
            .Where(item => item.OrganizationId == organizationId
                && item.EndpointId == endpointId
                && item.DedupeKey == dedupeKey)
            .Select(item => item.ReceiptId)
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        return receiptId;
    }

    private static async Task<bool> HasActiveGrantAsync(
        OperationsDbContext context,
        string organizationId,
        string connectionId,
        string granteeType,
        string granteeId,
        string operation,
        CancellationToken cancellationToken)
    {
        var rows = await context.IntegrationConnectionGrants
            .AsNoTracking()
            .Where(item => item.OrganizationId == organizationId
                && item.ConnectionId == connectionId
                && item.GranteeType == granteeType
                && item.GranteeId == granteeId
                && item.Status == IntegrationGrantStatuses.Active)
            .Select(item => item.OperationsJson)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        return rows.Any(json => OperationsContains(json, operation));
    }

    private static async Task<bool> HasAnyActiveGrantForOperationAsync(
        OperationsDbContext context,
        string organizationId,
        string connectionId,
        string operation,
        CancellationToken cancellationToken)
    {
        var rows = await context.IntegrationConnectionGrants
            .AsNoTracking()
            .Where(item => item.OrganizationId == organizationId
                && item.ConnectionId == connectionId
                && item.Status == IntegrationGrantStatuses.Active)
            .Select(item => item.OperationsJson)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        return rows.Any(json => OperationsContains(json, operation));
    }

    private static bool OperationsContains(string json, string operation)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Array)
            {
                return false;
            }

            return document.RootElement.EnumerateArray()
                .Any(item => item.ValueKind == JsonValueKind.String
                    && string.Equals(item.GetString(), operation, StringComparison.Ordinal));
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static async Task CountBusinessEventDuplicateIfExistsAsync(
        OperationsDbContext context,
        string organizationId,
        string eventKey,
        string eventType,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var exists = await context.BusinessEvents
            .AsNoTracking()
            .AnyAsync(
                item => item.OrganizationId == organizationId && item.EventKey == eventKey,
                cancellationToken)
            .ConfigureAwait(false);
        if (!exists)
        {
            return;
        }

        var nowText = Timestamp(now);
        var duplicate = await context.BusinessEventDuplicates
            .SingleOrDefaultAsync(
                item => item.OrganizationId == organizationId && item.EventKey == eventKey,
                cancellationToken)
            .ConfigureAwait(false);
        if (duplicate is null)
        {
            context.BusinessEventDuplicates.Add(new BusinessEventDuplicateEntity
            {
                OrganizationId = organizationId,
                EventKey = eventKey,
                EventType = eventType,
                DuplicateCount = 1,
                FirstDuplicateAt = nowText,
                LastDuplicateAt = nowText,
            });
        }
        else
        {
            duplicate.DuplicateCount += 1;
            duplicate.LastDuplicateAt = nowText;
        }
    }

    private static string? InsertBusinessEvent(
        OperationsDbContext context,
        string organizationId,
        string eventType,
        string subjectType,
        string subjectId,
        string source,
        string? correlationId,
        string eventKey,
        string payloadJson,
        DateTimeOffset occurredAt)
    {
        if (!BusinessEventTypes.IsValid(eventType))
        {
            throw new OperationsValidationException(
                $"Business event type '{eventType}' is not in the approved registry.");
        }

        if (!BusinessEventSources.IsValid(source))
        {
            throw new OperationsValidationException(
                $"Business event source '{source}' is not valid.");
        }

        RequireEventReference(subjectType, "subjectType");
        RequireEventReference(subjectId, "subjectId");
        RequireEventKey(eventKey);
        if (correlationId is not null && correlationId.Length > 256)
        {
            throw new OperationsValidationException(
                "correlationId is too long for a business event.");
        }

        BusinessEventPayloadValidator.Validate(payloadJson);
        var eventId = OperationsIds.NewBusinessEvent();
        context.BusinessEvents.Add(new BusinessEventEntity
        {
            EventId = eventId,
            OrganizationId = organizationId,
            EventType = eventType,
            SubjectType = subjectType,
            SubjectId = subjectId,
            Source = source,
            CorrelationId = correlationId,
            EventKey = eventKey,
            PayloadJson = payloadJson,
            OccurredAt = Timestamp(occurredAt),
            CreatedAt = Timestamp(occurredAt),
        });
        return eventId;
    }

    private static string NormalizeEndpointMappingConfig(JsonElement? config, string mappingType)
    {
        var json = IntegrationValidation.NormalizeSafeConfig(config, EndpointMappingConfigKeys);
        var (priority, kind) = ReadEndpointMappingConfig(json);
        if (mappingType == IntegrationMappingTypes.WorkItemCreate)
        {
            if (!WorkItemPriorities.IsValid(priority) || !OperationsDefinitionValidator.IsSafeToken(kind, 64))
            {
                throw new OperationsValidationException(
                    "mappingConfig priority or kind is invalid.");
            }
        }

        return json;
    }

    private static (string Priority, string Kind) ReadEndpointMappingConfig(string json)
    {
        var priority = WorkItemPriorities.Normal;
        var kind = "task";
        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind == JsonValueKind.Object)
            {
                foreach (var property in document.RootElement.EnumerateObject())
                {
                    if (property.Value.ValueKind != JsonValueKind.String)
                    {
                        continue;
                    }

                    var value = property.Value.GetString();
                    if (property.Name == "priority" && !string.IsNullOrWhiteSpace(value))
                    {
                        priority = value.Trim().ToLowerInvariant();
                    }
                    else if (property.Name == "kind" && !string.IsNullOrWhiteSpace(value))
                    {
                        kind = value.Trim().ToLowerInvariant();
                    }
                }
            }
        }
        catch (JsonException)
        {
        }

        return (priority, kind);
    }

    private static string NormalizeActionPayload(JsonElement? payload)
    {
        if (payload is null || payload.Value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return "{}";
        }

        if (payload.Value.ValueKind != JsonValueKind.Object)
        {
            throw new OperationsValidationException("payload must be a JSON object.");
        }

        var json = payload.Value.GetRawText();
        BusinessEventPayloadValidator.Validate(json);
        return json;
    }

    private static IntegrationConnectionRecord ToRecord(IntegrationConnectionEntity entity) =>
        new(
            entity.OrganizationId, entity.ConnectionId, entity.Name, entity.AdapterKind,
            entity.Status, entity.SecretReference, entity.ConfigJson, entity.Version,
            ParseTimestamp(entity.CreatedAt), ParseTimestamp(entity.UpdatedAt));

    private static IntegrationGrantRecord ToRecord(IntegrationConnectionGrantEntity entity) =>
        new(
            entity.OrganizationId, entity.GrantId, entity.ConnectionId, entity.GranteeType,
            entity.GranteeId, entity.OperationsJson, entity.Status, entity.Version,
            ParseTimestamp(entity.CreatedAt), ParseTimestamp(entity.UpdatedAt));

    private static IntegrationEndpointRecord ToRecord(IntegrationInboundEndpointEntity entity) =>
        new(
            entity.OrganizationId, entity.EndpointId, entity.ConnectionId, entity.Name,
            entity.MappingType, entity.MappingConfigJson, entity.Status, entity.MaxBodyBytes,
            entity.RateLimitPerMinute, entity.ReplayWindowSeconds, entity.Version,
            ParseTimestamp(entity.CreatedAt), ParseTimestamp(entity.UpdatedAt));

    private static IntegrationReceiptRecord ToRecord(IntegrationInboundReceiptEntity entity) =>
        new(
            entity.OrganizationId, entity.ReceiptId, entity.EndpointId, entity.ConnectionId,
            entity.ProviderEventId, entity.Status, entity.ReasonCode, entity.DedupeKey,
            entity.PayloadHash, checked((int)entity.PayloadBytes), ParseTimestamp(entity.ReceivedAt));

    private static IntegrationActionRecord ToRecord(IntegrationActionOutboxEntity entity) =>
        new(
            entity.OrganizationId, entity.ActionId, entity.ConnectionId, entity.Operation,
            entity.RuleId, entity.SourceEventId, entity.SourceType, entity.SourceId,
            entity.TargetJson, entity.RequestJson, entity.IdempotencyKey, entity.Status,
            entity.Attempts, entity.TimeoutSeconds, entity.LeaseOwner,
            entity.LeaseExpiresAt is null ? null : ParseTimestamp(entity.LeaseExpiresAt),
            entity.NextAttemptAt is null ? null : ParseTimestamp(entity.NextAttemptAt),
            entity.LastErrorCode, entity.LastError, entity.ExternalId,
            entity.ExternalFreshnessAt is null ? null : ParseTimestamp(entity.ExternalFreshnessAt),
            entity.ResponseJson, entity.ExceptionWorkItemId,
            ParseTimestamp(entity.CreatedAt), ParseTimestamp(entity.UpdatedAt),
            entity.CompletedAt is null ? null : ParseTimestamp(entity.CompletedAt));

    private static IntegrationActionExceptionRecord ToRecord(IntegrationActionExceptionEntity entity) =>
        new(
            entity.OrganizationId, entity.ExceptionId, entity.ActionId, entity.ConnectionId,
            entity.WorkItemId, entity.Status, entity.ReasonCode, entity.Detail,
            entity.ResolutionNote, ParseTimestamp(entity.CreatedAt),
            ParseTimestamp(entity.UpdatedAt),
            entity.ResolvedAt is null ? null : ParseTimestamp(entity.ResolvedAt));

    private static bool IsUniqueViolation(DbUpdateException exception) =>
        exception.GetBaseException().Message.Contains(
            "UNIQUE constraint failed", StringComparison.OrdinalIgnoreCase);

    private static void RequireOrganization(string organizationId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(organizationId);
        if (organizationId.Length > 128)
        {
            throw new ArgumentException("organizationId is too long.", nameof(organizationId));
        }
    }

    private static void RequireIdentifier(string? value, string name)
    {
        if (!OperationsDefinitionValidator.IsSafeToken(value, 200))
        {
            throw new OperationsValidationException($"{name} must be a safe identifier.");
        }
    }

    private static void RequireEventReference(string value, string name)
    {
        if (string.IsNullOrWhiteSpace(value)
            || value.Length > 128
            || value.Any(character =>
                !(char.IsAsciiLetterOrDigit(character)
                    || character is '.' or '_' or '-' or ':')))
        {
            throw new OperationsValidationException($"{name} is invalid.");
        }
    }

    private static void RequireEventKey(string value)
    {
        if (string.IsNullOrWhiteSpace(value)
            || value.Length > 256
            || value.Any(character =>
                !(char.IsAsciiLetterOrDigit(character)
                    || character is '.' or '_' or '-' or ':')))
        {
            throw new OperationsValidationException("eventKey is invalid.");
        }
    }

    private static async Task EnforceInboundRateLimitAsync(
        OperationsDbContext context,
        string organizationId,
        string endpointId,
        DateTimeOffset now,
        int? rateLimitPerMinute,
        CancellationToken cancellationToken)
    {
        if (rateLimitPerMinute is null)
        {
            return;
        }

        var sinceText = Timestamp(now.AddMinutes(-1));
        var receivedAt = await context.IntegrationInboundReceipts
            .AsNoTracking()
            .Where(item => item.OrganizationId == organizationId
                && item.EndpointId == endpointId)
            .Select(item => item.ReceivedAt)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        if (receivedAt.Count(value =>
                string.Compare(value, sinceText, StringComparison.Ordinal) >= 0)
            >= rateLimitPerMinute.Value)
        {
            throw new OperationsRateLimitedException();
        }
    }

    private static string Timestamp(DateTimeOffset value) =>
        value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    private static DateTimeOffset ParseTimestamp(string value) =>
        DateTimeOffset.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
}
