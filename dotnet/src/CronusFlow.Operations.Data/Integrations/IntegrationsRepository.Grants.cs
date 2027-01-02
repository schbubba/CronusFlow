using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using CronusFlow.Data;

namespace CronusFlow.Operations.Data;

internal sealed partial class IntegrationsRepository
{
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

}
