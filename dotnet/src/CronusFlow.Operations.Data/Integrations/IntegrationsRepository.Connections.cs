using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using CronusFlow.Data;

namespace CronusFlow.Operations.Data;

internal sealed partial class IntegrationsRepository
{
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

}
