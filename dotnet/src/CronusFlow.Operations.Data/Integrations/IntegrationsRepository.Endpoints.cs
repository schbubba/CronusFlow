using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using CronusFlow.Data;

namespace CronusFlow.Operations.Data;

internal sealed partial class IntegrationsRepository
{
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

}
