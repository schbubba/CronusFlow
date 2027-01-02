using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using CronusFlow.Data;

namespace CronusFlow.Databases.Data;

internal sealed partial class DatabasesRepository :
    IDatabasesConnectionRepository,
    IDatabasesSavedQueryRepository,
    IDatabasesIdempotencyRepository,
    IDatabasesAdministrationRepository
{
    private readonly DatabasesDbContext _context;
    private readonly TrustedDataScopeSource _trustedScopes;

    public DatabasesRepository(DatabasesDbContext context, TrustedDataScopeSource? trustedScopes = null)
    {
        _context = context;
        _trustedScopes = trustedScopes ?? DatabasesModuleDatabase.CreateHostTrustedScopeSource();
    }

    public async Task<DatabaseConnectionRecord> CreateAsync(
        DatabaseConnectionRecord record,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(record);
        var organizationId = DatabaseStoreRules.RequireOrganization(record.OrganizationId);
        var connectionId = DatabaseStoreRules.RequireSafeId(record.ConnectionId, "connectionId");
        var name = DatabaseStoreRules.RequireName(record.Name);
        var engine = DatabaseStoreRules.NormalizeEngine(record.Engine);
        var status = DatabaseStoreRules.NormalizeConnectionStatus(record.Status);
        var configJson = DatabaseStoreRules.NormalizeConnectionConfig(engine, record.ConfigJson);
        var secretReference = DatabaseStoreRules.NormalizeSecretReference(
            engine,
            record.SecretReference,
            organizationId,
            connectionId);
        var version = record.Version < 1 ? 1 : record.Version;
        var createdAt = record.CreatedAt.ToUniversalTime();
        var updatedAt = record.UpdatedAt.ToUniversalTime();
        if (record.DeletedAt is not null)
        {
            throw new DatabaseValidationException("A new connection cannot be deleted.");
        }

        UseOrganizationScope(organizationId);
        var entity = new DatabaseConnectionEntity
        {
            OrganizationId = organizationId,
            ConnectionId = connectionId,
            Name = name,
            Engine = engine,
            Status = status,
            ConfigJson = configJson,
            SecretReference = secretReference,
            Version = version,
            VerifiedAt = record.VerifiedAt?.ToUniversalTime(),
            CreatedAt = createdAt,
            UpdatedAt = updatedAt,
            DeletedAt = null,
        };
        _context.Connections.Add(entity);
        await SaveAsync(
            cancellationToken,
            uniqueMessage: "A database connection with this name already exists.")
            .ConfigureAwait(false);
        return entity.ToRecord();
    }

    public async Task<DatabaseConnectionRecord?> GetAsync(
        string organizationId,
        string connectionId,
        CancellationToken cancellationToken)
    {
        var org = DatabaseStoreRules.RequireOrganization(organizationId);
        var id = DatabaseStoreRules.RequireSafeId(connectionId, "connectionId");
        UseOrganizationScope(org);
        var entity = await _context.Connections
            .AsNoTracking()
            .SingleOrDefaultAsync(
                item => item.OrganizationId == org && item.ConnectionId == id,
                cancellationToken)
            .ConfigureAwait(false);
        return entity?.ToRecord();
    }

    public async Task<IReadOnlyList<DatabaseConnectionRecord>> ListAsync(
        string organizationId,
        bool includeDeleted,
        CancellationToken cancellationToken)
    {
        var org = DatabaseStoreRules.RequireOrganization(organizationId);
        UseOrganizationScope(org);
        var query = _context.Connections
            .AsNoTracking()
            .Where(item => item.OrganizationId == org);
        if (!includeDeleted)
        {
            query = query.Where(item => item.Status != DatabaseConnectionStatuses.Deleted);
        }

        return await query
            .OrderByDescending(item => item.UpdatedAt)
            .ThenBy(item => item.ConnectionId)
            .Select(item => item.ToRecord())
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<DatabaseConnectionRecord?> UpdateAsync(
        string organizationId,
        string connectionId,
        DatabaseConnectionUpdate update,
        int expectedVersion,
        DateTimeOffset updatedAt,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(update);
        var org = DatabaseStoreRules.RequireOrganization(organizationId);
        var id = DatabaseStoreRules.RequireSafeId(connectionId, "connectionId");
        UseOrganizationScope(org);
        var entity = await FindConnectionTrackedAsync(org, id, cancellationToken).ConfigureAwait(false);
        if (entity is null || entity.Status == DatabaseConnectionStatuses.Deleted)
        {
            return null;
        }

        if (entity.Version != expectedVersion)
        {
            throw new DatabasePreconditionFailedException("The connection changed since it was read.");
        }

        var name = update.Name is null ? entity.Name : DatabaseStoreRules.RequireName(update.Name);
        var configJson = entity.ConfigJson;
        if (update.ConfigJson is not null)
        {
            var updatedConfig = DatabaseConnectionConfig.Parse(update.ConfigJson);
            if (!string.Equals(updatedConfig.Engine, entity.Engine, StringComparison.Ordinal))
            {
                throw new DatabaseValidationException("engine is immutable after creation.");
            }

            var currentConfig = DatabaseConnectionConfig.Parse(entity.ConfigJson);
            if (DatabaseStoreRules.TargetChanged(currentConfig, updatedConfig))
            {
                throw new DatabaseValidationException(
                    "Moving a connection to a different host, file or database requires a new connection id.");
            }

            configJson = updatedConfig.CanonicalJson;
        }

        var status = entity.Status;
        if (update.Status is not null)
        {
            status = update.Status.Trim().ToLowerInvariant();
            if (!DatabaseConnectionStatuses.IsManageable(status))
            {
                throw new DatabaseValidationException("status must be active or disabled.");
            }
        }

        var clearVerification = !string.Equals(entity.ConfigJson, configJson, StringComparison.Ordinal)
            || !string.Equals(entity.Status, status, StringComparison.Ordinal)
            || status == DatabaseConnectionStatuses.Disabled;
        entity.Name = name;
        entity.ConfigJson = configJson;
        entity.Status = status;
        if (clearVerification)
        {
            entity.VerifiedAt = null;
        }

        entity.Version = expectedVersion + 1;
        entity.UpdatedAt = updatedAt.ToUniversalTime();
        await SaveAsync(
            cancellationToken,
            uniqueMessage: "A database connection with this name already exists.",
            concurrencyMessage: "The connection changed since it was read.")
            .ConfigureAwait(false);
        return entity.ToRecord();
    }

    public async Task<DatabaseConnectionRecord?> TouchAsync(
        string organizationId,
        string connectionId,
        int expectedVersion,
        DateTimeOffset updatedAt,
        CancellationToken cancellationToken)
    {
        var org = DatabaseStoreRules.RequireOrganization(organizationId);
        var id = DatabaseStoreRules.RequireSafeId(connectionId, "connectionId");
        UseOrganizationScope(org);
        var entity = await FindConnectionTrackedAsync(org, id, cancellationToken).ConfigureAwait(false);
        if (entity is null || entity.Status == DatabaseConnectionStatuses.Deleted)
        {
            return null;
        }

        if (entity.Version != expectedVersion)
        {
            throw new DatabasePreconditionFailedException("The connection changed since it was read.");
        }

        entity.Version = expectedVersion + 1;
        entity.VerifiedAt = null;
        entity.UpdatedAt = updatedAt.ToUniversalTime();
        await SaveAsync(
            cancellationToken,
            concurrencyMessage: "The connection changed since it was read.")
            .ConfigureAwait(false);
        return entity.ToRecord();
    }

    public async Task<DatabaseConnectionRecord?> SetVerifiedAsync(
        string organizationId,
        string connectionId,
        DateTimeOffset verifiedAt,
        CancellationToken cancellationToken)
    {
        var org = DatabaseStoreRules.RequireOrganization(organizationId);
        var id = DatabaseStoreRules.RequireSafeId(connectionId, "connectionId");
        UseOrganizationScope(org);
        var entity = await FindConnectionTrackedAsync(org, id, cancellationToken).ConfigureAwait(false);
        if (entity is null || entity.Status == DatabaseConnectionStatuses.Deleted)
        {
            return null;
        }

        entity.VerifiedAt = verifiedAt.ToUniversalTime();
        entity.UpdatedAt = verifiedAt.ToUniversalTime();
        await SaveAsync(
            cancellationToken,
            concurrencyMessage: "The connection changed since it was read.")
            .ConfigureAwait(false);
        return entity.ToRecord();
    }

    public async Task<DatabaseConnectionRecord?> DeleteAsync(
        string organizationId,
        string connectionId,
        int expectedVersion,
        DateTimeOffset deletedAt,
        CancellationToken cancellationToken)
    {
        var org = DatabaseStoreRules.RequireOrganization(organizationId);
        var id = DatabaseStoreRules.RequireSafeId(connectionId, "connectionId");
        UseOrganizationScope(org);
        var entity = await FindConnectionTrackedAsync(org, id, cancellationToken).ConfigureAwait(false);
        if (entity is null || entity.Status == DatabaseConnectionStatuses.Deleted)
        {
            return null;
        }

        if (entity.Version != expectedVersion)
        {
            throw new DatabasePreconditionFailedException("The connection changed since it was read.");
        }

        var now = deletedAt.ToUniversalTime();
        entity.Status = DatabaseConnectionStatuses.Deleted;
        entity.DeletedAt = now;
        entity.UpdatedAt = now;
        entity.Version = expectedVersion + 1;
        await SaveAsync(
            cancellationToken,
            concurrencyMessage: "The connection changed since it was read.")
            .ConfigureAwait(false);
        return entity.ToRecord();
    }

    public async Task RestoreAsync(
        DatabaseConnectionRecord record,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(record);
        var org = DatabaseStoreRules.RequireOrganization(record.OrganizationId);
        var id = DatabaseStoreRules.RequireSafeId(record.ConnectionId, "connectionId");
        UseOrganizationScope(org);
        var entity = await FindConnectionTrackedAsync(org, id, cancellationToken).ConfigureAwait(false);
        if (entity is null)
        {
            entity = record.ToEntity();
            entity.OrganizationId = org;
            entity.ConnectionId = id;
            _context.Connections.Add(entity);
        }
        else
        {
            entity.CopyMutableFieldsFrom(record);
        }

        await SaveAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task RemoveForRollbackAsync(
        string organizationId,
        string connectionId,
        CancellationToken cancellationToken)
    {
        var org = DatabaseStoreRules.RequireOrganization(organizationId);
        var id = DatabaseStoreRules.RequireSafeId(connectionId, "connectionId");
        UseOrganizationScope(org);
        var entity = await FindConnectionTrackedAsync(org, id, cancellationToken).ConfigureAwait(false);
        if (entity is null)
        {
            return;
        }

        _context.Connections.Remove(entity);
        await SaveAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<bool> HasPublishedQueriesAsync(
        string organizationId,
        string connectionId,
        CancellationToken cancellationToken)
    {
        var org = DatabaseStoreRules.RequireOrganization(organizationId);
        var id = DatabaseStoreRules.RequireSafeId(connectionId, "connectionId");
        UseOrganizationScope(org);
        return await _context.SavedQueries
            .AsNoTracking()
            .AnyAsync(
                item => item.OrganizationId == org
                    && item.ConnectionId == id
                    && item.Status == DatabaseQueryStatuses.Active
                    && item.PublishedVersion != null,
                cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<int> DisableAllForRestoreAsync(
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        UseTrustedScope("restore");
        var entities = await _context.Connections
            .Where(item => item.Status != DatabaseConnectionStatuses.Deleted
                && (item.Status != DatabaseConnectionStatuses.Disabled || item.VerifiedAt != null))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var timestamp = now.ToUniversalTime();
        foreach (var entity in entities)
        {
            entity.Status = DatabaseConnectionStatuses.Disabled;
            entity.VerifiedAt = null;
            entity.Version += 1;
            entity.UpdatedAt = timestamp;
        }

        await SaveAsync(cancellationToken).ConfigureAwait(false);
        return entities.Count;
    }

    public async Task<DatabaseIdempotencyRecord?> FindAsync(
        string organizationId,
        string key,
        CancellationToken cancellationToken)
    {
        var org = DatabaseStoreRules.RequireOrganization(organizationId);
        var idempotencyKey = DatabaseStoreRules.RequireIdempotencyKey(key);
        UseOrganizationScope(org);
        var entity = await _context.IdempotencyKeys
            .AsNoTracking()
            .SingleOrDefaultAsync(
                item => item.OrganizationId == org && item.IdempotencyKey == idempotencyKey,
                cancellationToken)
            .ConfigureAwait(false);
        return entity?.ToRecord();
    }

    public async Task SaveAsync(
        DatabaseIdempotencyRecord record,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(record);
        var org = DatabaseStoreRules.RequireOrganization(record.OrganizationId);
        var key = DatabaseStoreRules.RequireIdempotencyKey(record.IdempotencyKey);
        UseOrganizationScope(org);
        var entity = record.ToEntity();
        entity.OrganizationId = org;
        entity.IdempotencyKey = key;
        _context.IdempotencyKeys.Add(entity);
        await SaveAsync(
            cancellationToken,
            uniqueMessage: "The idempotency key already exists.",
            conflictCode: DatabaseErrorCodes.IdempotencyConflict)
            .ConfigureAwait(false);
    }

    public async Task<int> PurgeBeforeAsync(
        DateTimeOffset cutoff,
        CancellationToken cancellationToken)
    {
        UseTrustedScope("background-worker");
        var timestamp = cutoff.ToUniversalTime();
        var entities = await _context.IdempotencyKeys
            .Where(item => item.CreatedAt < timestamp)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        _context.IdempotencyKeys.RemoveRange(entities);
        await SaveAsync(cancellationToken).ConfigureAwait(false);
        return entities.Count;
    }

    public async Task<IReadOnlyList<DatabaseConnectionRecord>> ListAllConnectionsAsync(
        CancellationToken cancellationToken)
    {
        UseTrustedScope("recovery");
        return await _context.Connections
            .AsNoTracking()
            .OrderBy(item => item.OrganizationId)
            .ThenBy(item => item.ConnectionId)
            .Select(item => item.ToRecord())
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<int> PurgeOrganizationAsync(
        string organizationId,
        CancellationToken cancellationToken)
    {
        var org = DatabaseStoreRules.RequireOrganization(organizationId);
        UseTrustedScope("organization-purge", org);
        return await PurgeTablesAsync(org, cancellationToken).ConfigureAwait(false);
    }

    public async Task<int> PurgeAllDataAsync(CancellationToken cancellationToken)
    {
        UseTrustedScope("organization-purge");
        return await PurgeTablesAsync(null, cancellationToken).ConfigureAwait(false);
    }

    private async Task<int> PurgeTablesAsync(
        string? organizationId,
        CancellationToken cancellationToken)
    {
        return await InTransactionAsync(async () =>
        {
            var deleted = 0;
            var idempotency = organizationId is null
                ? _context.IdempotencyKeys
                : _context.IdempotencyKeys.Where(item => item.OrganizationId == organizationId);
            var idempotencyRows = await idempotency.ToListAsync(cancellationToken).ConfigureAwait(false);
            deleted += idempotencyRows.Count;
            _context.IdempotencyKeys.RemoveRange(idempotencyRows);
            await SaveAsync(cancellationToken).ConfigureAwait(false);

            var queries = organizationId is null
                ? _context.SavedQueries
                : _context.SavedQueries.Where(item => item.OrganizationId == organizationId);
            var queryRows = await queries.ToListAsync(cancellationToken).ConfigureAwait(false);
            deleted += queryRows.Count;
            _context.SavedQueries.RemoveRange(queryRows);
            await SaveAsync(cancellationToken).ConfigureAwait(false);

            var versions = organizationId is null
                ? _context.QueryVersions
                : _context.QueryVersions.Where(item => item.OrganizationId == organizationId);
            var versionRows = await versions.ToListAsync(cancellationToken).ConfigureAwait(false);
            deleted += versionRows.Count;
            _context.QueryVersions.RemoveRange(versionRows);
            await SaveAsync(cancellationToken).ConfigureAwait(false);

            var connections = organizationId is null
                ? _context.Connections
                : _context.Connections.Where(item => item.OrganizationId == organizationId);
            var connectionRows = await connections.ToListAsync(cancellationToken).ConfigureAwait(false);
            deleted += connectionRows.Count;
            _context.Connections.RemoveRange(connectionRows);
            await SaveAsync(cancellationToken).ConfigureAwait(false);
            // Trusted purge bypasses update triggers by deleting rows in explicit order.
            return deleted;
        }, cancellationToken).ConfigureAwait(false);
    }

    private void UseOrganizationScope(string organizationId) =>
        _context.UseScope(DataScope.ForOrganization(organizationId));

    private void UseTrustedScope(string name, string? organizationId = null) =>
        _context.UseScope(_trustedScopes.CreateScope(name, organizationId));

    private Task<DatabaseConnectionEntity?> FindConnectionTrackedAsync(
        string organizationId,
        string connectionId,
        CancellationToken cancellationToken) =>
        _context.Connections.SingleOrDefaultAsync(
            item => item.OrganizationId == organizationId && item.ConnectionId == connectionId,
            cancellationToken);

    private Task<DatabaseSavedQueryEntity?> FindQueryTrackedAsync(
        string organizationId,
        string queryId,
        CancellationToken cancellationToken) =>
        _context.SavedQueries.SingleOrDefaultAsync(
            item => item.OrganizationId == organizationId && item.QueryId == queryId,
            cancellationToken);

    private Task<DatabaseSavedQueryVersionEntity?> FindVersionTrackedAsync(
        string organizationId,
        string queryId,
        int version,
        CancellationToken cancellationToken) =>
        _context.QueryVersions.SingleOrDefaultAsync(
            item => item.OrganizationId == organizationId
                && item.QueryId == queryId
                && item.Version == version,
            cancellationToken);

    private async Task<T> InTransactionAsync<T>(
        Func<Task<T>> action,
        CancellationToken cancellationToken)
    {
        if (_context.Database.CurrentTransaction is not null)
        {
            return await action().ConfigureAwait(false);
        }

        await using var transaction = await _context.Database
            .BeginTransactionAsync(cancellationToken)
            .ConfigureAwait(false);
        try
        {
            var result = await action().ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return result;
        }
        catch
        {
            try
            {
                await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch
            {
                // Preserve the original failure.
            }

            _context.ChangeTracker.Clear();
            throw;
        }
    }

    private async Task SaveAsync(
        CancellationToken cancellationToken,
        string? uniqueMessage = null,
        string? concurrencyMessage = null,
        string conflictCode = DatabaseErrorCodes.Conflict)
    {
        try
        {
            await _context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            _context.ChangeTracker.Clear();
            throw;
        }
        catch (DbUpdateConcurrencyException)
        {
            _context.ChangeTracker.Clear();
            throw new DatabasePreconditionFailedException(
                concurrencyMessage ?? "The record changed since it was read.");
        }
        catch (DbUpdateException exception) when (IsUniqueViolation(exception))
        {
            _context.ChangeTracker.Clear();
            throw new DatabaseConflictException(
                uniqueMessage ?? "A unique database metadata value already exists.",
                conflictCode);
        }
        catch (DbUpdateException)
        {
            _context.ChangeTracker.Clear();
            throw new DatabaseConflictException("The database metadata write could not be completed.");
        }
    }

    private static bool IsUniqueViolation(DbUpdateException exception) =>
        exception.InnerException is SqliteException sqlite
        && sqlite.SqliteErrorCode == 19
        && sqlite.Message.Contains("UNIQUE", StringComparison.OrdinalIgnoreCase);
}
