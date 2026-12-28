using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using StoryForge.Data;

namespace StoryForge.Databases.Data;

internal sealed class DatabasesRepository :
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

    public async Task<DatabaseSavedQueryRecord> CreateWithDraftAsync(
        DatabaseSavedQueryRecord query,
        DatabaseQueryVersionDraft draft,
        DateTimeOffset createdAt,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(draft);
        var org = DatabaseStoreRules.RequireOrganization(query.OrganizationId);
        var queryId = DatabaseStoreRules.RequireSafeId(query.QueryId, "queryId");
        var name = DatabaseStoreRules.RequireName(query.Name);
        var connectionId = DatabaseStoreRules.RequireSafeId(query.ConnectionId, "connectionId");
        var projectId = DatabaseStoreRules.NormalizeProjectId(query.ProjectId);
        var rowVersion = query.RowVersion < 1 ? 1 : query.RowVersion;
        var now = createdAt.ToUniversalTime();
        UseOrganizationScope(org);
        var connection = await FindConnectionTrackedAsync(org, connectionId, cancellationToken)
            .ConfigureAwait(false);
        if (connection is null || connection.Status == DatabaseConnectionStatuses.Deleted)
        {
            throw new DatabaseNotFoundException("The connection was not found.");
        }

        var version = DatabaseStoreRules.BuildVersionRecord(
            org,
            queryId,
            1,
            DatabaseQueryVersionStatuses.Draft,
            connection.ToRecord(),
            projectId,
            draft,
            now,
            null,
            null);
        var queryEntity = new DatabaseSavedQueryEntity
        {
            OrganizationId = org,
            QueryId = queryId,
            Name = name,
            ConnectionId = connectionId,
            Status = DatabaseQueryStatuses.Draft,
            PublishedVersion = null,
            ProjectId = projectId,
            RowVersion = rowVersion,
            CreatedAt = now,
            UpdatedAt = now,
            DeletedAt = null,
        };
        _context.SavedQueries.Add(queryEntity);
        _context.QueryVersions.Add(version.ToEntity());
        await SaveAsync(
            cancellationToken,
            uniqueMessage: "A saved query with this name already exists.")
            .ConfigureAwait(false);
        return queryEntity.ToRecord();
    }

    async Task<DatabaseSavedQueryRecord?> IDatabasesSavedQueryRepository.GetAsync(
        string organizationId,
        string queryId,
        CancellationToken cancellationToken)
    {
        var org = DatabaseStoreRules.RequireOrganization(organizationId);
        var id = DatabaseStoreRules.RequireSafeId(queryId, "queryId");
        UseOrganizationScope(org);
        var entity = await _context.SavedQueries
            .AsNoTracking()
            .SingleOrDefaultAsync(
                item => item.OrganizationId == org && item.QueryId == id,
                cancellationToken)
            .ConfigureAwait(false);
        return entity?.ToRecord();
    }

    async Task<IReadOnlyList<DatabaseSavedQueryRecord>> IDatabasesSavedQueryRepository.ListAsync(
        string organizationId,
        bool includeDeleted,
        CancellationToken cancellationToken)
    {
        var org = DatabaseStoreRules.RequireOrganization(organizationId);
        UseOrganizationScope(org);
        var query = _context.SavedQueries.AsNoTracking().Where(item => item.OrganizationId == org);
        if (!includeDeleted)
        {
            query = query.Where(item => item.Status != DatabaseQueryStatuses.Deleted);
        }

        return await query
            .OrderByDescending(item => item.UpdatedAt)
            .ThenBy(item => item.QueryId)
            .Select(item => item.ToRecord())
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<DatabaseSavedQueryRecord?> UpdateNameAsync(
        string organizationId,
        string queryId,
        string name,
        int expectedRowVersion,
        DateTimeOffset updatedAt,
        CancellationToken cancellationToken)
    {
        var org = DatabaseStoreRules.RequireOrganization(organizationId);
        var id = DatabaseStoreRules.RequireSafeId(queryId, "queryId");
        var normalizedName = DatabaseStoreRules.RequireName(name);
        UseOrganizationScope(org);
        var entity = await FindQueryTrackedAsync(org, id, cancellationToken).ConfigureAwait(false);
        if (entity is null || entity.Status == DatabaseQueryStatuses.Deleted)
        {
            return null;
        }

        if (entity.RowVersion != expectedRowVersion)
        {
            throw new DatabasePreconditionFailedException("The saved query changed since it was read.");
        }

        entity.Name = normalizedName;
        entity.RowVersion = expectedRowVersion + 1;
        entity.UpdatedAt = updatedAt.ToUniversalTime();
        await SaveAsync(
            cancellationToken,
            uniqueMessage: "A saved query with this name already exists.",
            concurrencyMessage: "The saved query changed since it was read.")
            .ConfigureAwait(false);
        return entity.ToRecord();
    }

    public async Task<DatabaseQueryVersionRecord?> GetVersionAsync(
        string organizationId,
        string queryId,
        int version,
        CancellationToken cancellationToken)
    {
        var org = DatabaseStoreRules.RequireOrganization(organizationId);
        var id = DatabaseStoreRules.RequireSafeId(queryId, "queryId");
        if (version < 1)
        {
            throw new DatabaseValidationException("version must be at least 1.");
        }

        UseOrganizationScope(org);
        var entity = await _context.QueryVersions
            .AsNoTracking()
            .SingleOrDefaultAsync(
                item => item.OrganizationId == org && item.QueryId == id && item.Version == version,
                cancellationToken)
            .ConfigureAwait(false);
        return entity?.ToRecord();
    }

    public async Task<IReadOnlyList<DatabaseQueryVersionRecord>> ListVersionsAsync(
        string organizationId,
        string queryId,
        CancellationToken cancellationToken)
    {
        var org = DatabaseStoreRules.RequireOrganization(organizationId);
        var id = DatabaseStoreRules.RequireSafeId(queryId, "queryId");
        UseOrganizationScope(org);
        return await _context.QueryVersions
            .AsNoTracking()
            .Where(item => item.OrganizationId == org && item.QueryId == id)
            .OrderBy(item => item.Version)
            .Select(item => item.ToRecord())
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<DatabaseQueryVersionRecord?> CreateVersionFromLatestAsync(
        string organizationId,
        string queryId,
        DateTimeOffset createdAt,
        string? overrideConnectionId,
        string? overrideProjectId,
        bool projectOverrideSpecified,
        CancellationToken cancellationToken)
    {
        var org = DatabaseStoreRules.RequireOrganization(organizationId);
        var id = DatabaseStoreRules.RequireSafeId(queryId, "queryId");
        var now = createdAt.ToUniversalTime();
        UseOrganizationScope(org);
        return await InTransactionAsync(async () =>
        {
            var query = await FindQueryTrackedAsync(org, id, cancellationToken).ConfigureAwait(false);
            if (query is null || query.Status == DatabaseQueryStatuses.Deleted)
            {
                return null;
            }

            var latest = await _context.QueryVersions
                .AsNoTracking()
                .Where(item => item.OrganizationId == org && item.QueryId == id)
                .OrderByDescending(item => item.Version)
                .FirstOrDefaultAsync(cancellationToken)
                .ConfigureAwait(false);
            if (latest is null)
            {
                throw new DatabaseConflictException("The saved query has no version to copy.");
            }

            var connectionId = DatabaseStoreRules.RequireSafeId(
                overrideConnectionId ?? latest.ConnectionId,
                "connectionId");
            var connection = await FindConnectionTrackedAsync(org, connectionId, cancellationToken)
                .ConfigureAwait(false);
            if (connection is null || connection.Status == DatabaseConnectionStatuses.Deleted)
            {
                throw new DatabaseNotFoundException("The connection was not found.");
            }

            var projectId = projectOverrideSpecified
                ? DatabaseStoreRules.NormalizeProjectId(overrideProjectId)
                : latest.ProjectId;
            var nextVersion = latest.Version + 1;
            var draft = new DatabaseQueryVersionDraft(
                latest.SqlText,
                latest.ParametersJson,
                latest.ColumnsJson,
                latest.AllowedUsesJson,
                latest.DefaultRowLimit,
                latest.MaxRowLimit,
                latest.TimeoutSeconds);
            var record = DatabaseStoreRules.BuildVersionRecord(
                org,
                id,
                nextVersion,
                DatabaseQueryVersionStatuses.Draft,
                connection.ToRecord(),
                projectId,
                draft,
                now,
                null,
                null);
            _context.QueryVersions.Add(record.ToEntity());
            query.RowVersion += 1;
            query.UpdatedAt = now;
            await SaveAsync(
                cancellationToken,
                concurrencyMessage: "The saved query changed since it was read.")
                .ConfigureAwait(false);
            return record;
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task<DatabaseQueryVersionRecord?> UpdateDraftVersionAsync(
        string organizationId,
        string queryId,
        int version,
        DatabaseQueryVersionDraft draft,
        int expectedRowVersion,
        DateTimeOffset updatedAt,
        string? connectionId,
        string? projectId,
        bool projectOverrideSpecified,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(draft);
        var org = DatabaseStoreRules.RequireOrganization(organizationId);
        var id = DatabaseStoreRules.RequireSafeId(queryId, "queryId");
        if (version < 1)
        {
            throw new DatabaseValidationException("version must be at least 1.");
        }

        UseOrganizationScope(org);
        return await InTransactionAsync(async () =>
        {
            var query = await FindQueryTrackedAsync(org, id, cancellationToken).ConfigureAwait(false);
            if (query is null || query.Status == DatabaseQueryStatuses.Deleted)
            {
                return null;
            }

            if (query.RowVersion != expectedRowVersion)
            {
                throw new DatabasePreconditionFailedException("The saved query changed since it was read.");
            }

            var current = await FindVersionTrackedAsync(org, id, version, cancellationToken)
                .ConfigureAwait(false);
            if (current is null)
            {
                return null;
            }

            if (current.Status != DatabaseQueryVersionStatuses.Draft)
            {
                throw new DatabaseConflictException(
                    "Only a draft query version can be edited.",
                    DatabaseErrorCodes.QueryBlocked);
            }

            var pinnedConnectionId = DatabaseStoreRules.RequireSafeId(
                connectionId ?? current.ConnectionId,
                "connectionId");
            var connection = await FindConnectionTrackedAsync(org, pinnedConnectionId, cancellationToken)
                .ConfigureAwait(false);
            if (connection is null || connection.Status == DatabaseConnectionStatuses.Deleted)
            {
                throw new DatabaseNotFoundException("The connection was not found.");
            }

            var pinnedProjectId = projectOverrideSpecified
                ? DatabaseStoreRules.NormalizeProjectId(projectId)
                : current.ProjectId;
            var rebuilt = DatabaseStoreRules.BuildVersionRecord(
                org,
                id,
                version,
                DatabaseQueryVersionStatuses.Draft,
                connection.ToRecord(),
                pinnedProjectId,
                draft,
                current.CreatedAt,
                current.CreatedBy,
                null);
            current.ConnectionId = rebuilt.ConnectionId;
            current.ProjectId = rebuilt.ProjectId;
            current.DescriptorHash = rebuilt.DescriptorHash;
            current.SqlText = rebuilt.SqlText;
            current.ParametersJson = rebuilt.ParametersJson;
            current.ColumnsJson = rebuilt.ColumnsJson;
            current.AllowedUsesJson = rebuilt.AllowedUsesJson;
            current.DefaultRowLimit = rebuilt.DefaultRowLimit;
            current.MaxRowLimit = rebuilt.MaxRowLimit;
            current.TimeoutSeconds = rebuilt.TimeoutSeconds;
            query.RowVersion += 1;
            query.UpdatedAt = updatedAt.ToUniversalTime();
            await SaveAsync(
                cancellationToken,
                concurrencyMessage: "The saved query changed since it was read.")
                .ConfigureAwait(false);
            return current.ToRecord();
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task<DatabaseQueryVersionRecord?> PublishVersionAsync(
        string organizationId,
        string queryId,
        int version,
        int expectedRowVersion,
        DateTimeOffset publishedAt,
        CancellationToken cancellationToken)
    {
        var org = DatabaseStoreRules.RequireOrganization(organizationId);
        var id = DatabaseStoreRules.RequireSafeId(queryId, "queryId");
        var now = publishedAt.ToUniversalTime();
        UseOrganizationScope(org);
        return await InTransactionAsync(async () =>
        {
            var query = await FindQueryTrackedAsync(org, id, cancellationToken).ConfigureAwait(false);
            if (query is null || query.Status == DatabaseQueryStatuses.Deleted)
            {
                return null;
            }

            if (query.RowVersion != expectedRowVersion)
            {
                throw new DatabasePreconditionFailedException("The saved query changed since it was read.");
            }

            var record = await FindVersionTrackedAsync(org, id, version, cancellationToken)
                .ConfigureAwait(false);
            if (record is null)
            {
                return null;
            }

            if (record.Status != DatabaseQueryVersionStatuses.Draft)
            {
                throw new DatabaseConflictException("Only a draft query version can be published.");
            }

            var connection = await FindConnectionTrackedAsync(org, record.ConnectionId, cancellationToken)
                .ConfigureAwait(false);
            if (connection is null || connection.Status != DatabaseConnectionStatuses.Active)
            {
                throw new DatabaseConflictException(
                    "The connection must be active before publishing a saved query.");
            }

            DatabaseStoreRules.ValidateStoredVersion(record.ToRecord(), connection.ToRecord());
            record.Status = DatabaseQueryVersionStatuses.Published;
            record.PublishedAt = now;
            query.Status = DatabaseQueryStatuses.Active;
            query.PublishedVersion = version;
            query.RowVersion += 1;
            query.UpdatedAt = now;
            await SaveAsync(
                cancellationToken,
                concurrencyMessage: "The saved query changed since it was read.")
                .ConfigureAwait(false);
            return record.ToRecord();
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task<DatabaseQueryVersionRecord?> ArchiveVersionAsync(
        string organizationId,
        string queryId,
        int version,
        int expectedRowVersion,
        DateTimeOffset archivedAt,
        CancellationToken cancellationToken)
    {
        var org = DatabaseStoreRules.RequireOrganization(organizationId);
        var id = DatabaseStoreRules.RequireSafeId(queryId, "queryId");
        var now = archivedAt.ToUniversalTime();
        UseOrganizationScope(org);
        return await InTransactionAsync(async () =>
        {
            var query = await FindQueryTrackedAsync(org, id, cancellationToken).ConfigureAwait(false);
            if (query is null || query.Status == DatabaseQueryStatuses.Deleted)
            {
                return null;
            }

            if (query.RowVersion != expectedRowVersion)
            {
                throw new DatabasePreconditionFailedException("The saved query changed since it was read.");
            }

            var record = await FindVersionTrackedAsync(org, id, version, cancellationToken)
                .ConfigureAwait(false);
            if (record is null)
            {
                return null;
            }

            if (record.Status != DatabaseQueryVersionStatuses.Published)
            {
                throw new DatabaseConflictException("Only a published query version can be archived.");
            }

            record.Status = DatabaseQueryVersionStatuses.Archived;
            record.ArchivedAt = now;
            if (query.PublishedVersion == version)
            {
                query.PublishedVersion = null;
                query.Status = DatabaseQueryStatuses.Archived;
                query.RowVersion += 1;
                query.UpdatedAt = now;
            }
            else
            {
                query.RowVersion += 1;
                query.UpdatedAt = now;
            }

            await SaveAsync(
                cancellationToken,
                concurrencyMessage: "The saved query changed since it was read.")
                .ConfigureAwait(false);
            return record.ToRecord();
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task<DatabaseSavedQueryRecord?> ArchiveQueryAsync(
        string organizationId,
        string queryId,
        int expectedRowVersion,
        DateTimeOffset updatedAt,
        CancellationToken cancellationToken)
    {
        var org = DatabaseStoreRules.RequireOrganization(organizationId);
        var id = DatabaseStoreRules.RequireSafeId(queryId, "queryId");
        UseOrganizationScope(org);
        var query = await FindQueryTrackedAsync(org, id, cancellationToken).ConfigureAwait(false);
        if (query is null || query.Status == DatabaseQueryStatuses.Deleted)
        {
            return null;
        }

        if (query.RowVersion != expectedRowVersion)
        {
            throw new DatabasePreconditionFailedException("The saved query changed since it was read.");
        }

        query.Status = DatabaseQueryStatuses.Archived;
        query.RowVersion += 1;
        query.UpdatedAt = updatedAt.ToUniversalTime();
        await SaveAsync(
            cancellationToken,
            concurrencyMessage: "The saved query changed since it was read.")
            .ConfigureAwait(false);
        return query.ToRecord();
    }

    public async Task<DatabaseSavedQueryRecord?> DeleteQueryAsync(
        string organizationId,
        string queryId,
        int expectedRowVersion,
        DateTimeOffset deletedAt,
        CancellationToken cancellationToken)
    {
        var org = DatabaseStoreRules.RequireOrganization(organizationId);
        var id = DatabaseStoreRules.RequireSafeId(queryId, "queryId");
        UseOrganizationScope(org);
        var query = await FindQueryTrackedAsync(org, id, cancellationToken).ConfigureAwait(false);
        if (query is null || query.Status == DatabaseQueryStatuses.Deleted)
        {
            return null;
        }

        if (query.RowVersion != expectedRowVersion)
        {
            throw new DatabasePreconditionFailedException("The saved query changed since it was read.");
        }

        var hasPublishedHistory = await _context.QueryVersions
            .AnyAsync(
                item => item.OrganizationId == org
                    && item.QueryId == id
                    && (item.Status == DatabaseQueryVersionStatuses.Published
                        || item.Status == DatabaseQueryVersionStatuses.Archived),
                cancellationToken)
            .ConfigureAwait(false);
        if (hasPublishedHistory)
        {
            throw new DatabaseConflictException(
                "A saved query with published history cannot be deleted; archive it instead.");
        }

        var now = deletedAt.ToUniversalTime();
        query.Status = DatabaseQueryStatuses.Deleted;
        query.DeletedAt = now;
        query.UpdatedAt = now;
        query.RowVersion += 1;
        await SaveAsync(
            cancellationToken,
            concurrencyMessage: "The saved query changed since it was read.")
            .ConfigureAwait(false);
        return query.ToRecord();
    }

    public async Task RemoveQueryForRollbackAsync(
        string organizationId,
        string queryId,
        CancellationToken cancellationToken)
    {
        var org = DatabaseStoreRules.RequireOrganization(organizationId);
        var id = DatabaseStoreRules.RequireSafeId(queryId, "queryId");
        UseOrganizationScope(org);
        await InTransactionAsync(async () =>
        {
            var drafts = await _context.QueryVersions
                .Where(item => item.OrganizationId == org
                    && item.QueryId == id
                    && item.Status == DatabaseQueryVersionStatuses.Draft)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);
            _context.QueryVersions.RemoveRange(drafts);
            var query = await FindQueryTrackedAsync(org, id, cancellationToken).ConfigureAwait(false);
            if (query is not null && query.PublishedVersion is null)
            {
                _context.SavedQueries.Remove(query);
            }

            await SaveAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task RestoreDraftVersionAsync(
        DatabaseQueryVersionRecord record,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(record);
        var org = DatabaseStoreRules.RequireOrganization(record.OrganizationId);
        var id = DatabaseStoreRules.RequireSafeId(record.QueryId, "queryId");
        UseOrganizationScope(org);
        var entity = await FindVersionTrackedAsync(org, id, record.Version, cancellationToken)
            .ConfigureAwait(false);
        if (entity is null || entity.Status != DatabaseQueryVersionStatuses.Draft)
        {
            return;
        }

        entity.ConnectionId = record.ConnectionId;
        entity.ProjectId = record.ProjectId;
        entity.DescriptorHash = record.DescriptorHash;
        entity.SqlText = record.SqlText;
        entity.ParametersJson = record.ParametersJson;
        entity.ColumnsJson = record.ColumnsJson;
        entity.AllowedUsesJson = record.AllowedUsesJson;
        entity.DefaultRowLimit = record.DefaultRowLimit;
        entity.MaxRowLimit = record.MaxRowLimit;
        entity.TimeoutSeconds = record.TimeoutSeconds;
        await SaveAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task RemoveVersionForRollbackAsync(
        string organizationId,
        string queryId,
        int version,
        CancellationToken cancellationToken)
    {
        var org = DatabaseStoreRules.RequireOrganization(organizationId);
        var id = DatabaseStoreRules.RequireSafeId(queryId, "queryId");
        UseOrganizationScope(org);
        var entity = await _context.QueryVersions
            .SingleOrDefaultAsync(
                item => item.OrganizationId == org
                    && item.QueryId == id
                    && item.Version == version
                    && item.Status == DatabaseQueryVersionStatuses.Draft,
                cancellationToken)
            .ConfigureAwait(false);
        if (entity is null)
        {
            return;
        }

        _context.QueryVersions.Remove(entity);
        await SaveAsync(cancellationToken).ConfigureAwait(false);
    }

    public Task RestoreQueryRowVersionAsync(
        string organizationId,
        string queryId,
        int rowVersion,
        string status,
        DateTimeOffset updatedAt,
        CancellationToken cancellationToken) =>
        RestoreQueryStateAsync(
            organizationId,
            queryId,
            status,
            null,
            rowVersion,
            updatedAt,
            preservePublishedVersion: true,
            cancellationToken);

    public async Task RestoreQueryStateAsync(
        string organizationId,
        string queryId,
        string status,
        int? publishedVersion,
        int rowVersion,
        DateTimeOffset updatedAt,
        bool preservePublishedVersion,
        CancellationToken cancellationToken)
    {
        var org = DatabaseStoreRules.RequireOrganization(organizationId);
        var id = DatabaseStoreRules.RequireSafeId(queryId, "queryId");
        if (!DatabaseQueryStatuses.IsValid(status) || status == DatabaseQueryStatuses.Deleted)
        {
            throw new DatabaseValidationException("status is invalid for rollback.");
        }

        UseOrganizationScope(org);
        var query = await FindQueryTrackedAsync(org, id, cancellationToken).ConfigureAwait(false);
        if (query is null)
        {
            return;
        }

        query.RowVersion = rowVersion;
        query.Status = status;
        query.DeletedAt = null;
        query.UpdatedAt = updatedAt.ToUniversalTime();
        if (!preservePublishedVersion)
        {
            query.PublishedVersion = publishedVersion;
        }

        await SaveAsync(
            cancellationToken,
            concurrencyMessage: "The saved query changed since it was read.")
            .ConfigureAwait(false);
    }

    public async Task RestoreQueryNameAsync(
        string organizationId,
        string queryId,
        string name,
        int rowVersion,
        DateTimeOffset updatedAt,
        CancellationToken cancellationToken)
    {
        var org = DatabaseStoreRules.RequireOrganization(organizationId);
        var id = DatabaseStoreRules.RequireSafeId(queryId, "queryId");
        var normalizedName = DatabaseStoreRules.RequireName(name);
        UseOrganizationScope(org);
        var query = await FindQueryTrackedAsync(org, id, cancellationToken).ConfigureAwait(false);
        if (query is null)
        {
            return;
        }

        query.Name = normalizedName;
        query.RowVersion = rowVersion;
        query.UpdatedAt = updatedAt.ToUniversalTime();
        await SaveAsync(
            cancellationToken,
            uniqueMessage: "A saved query with this name already exists.")
            .ConfigureAwait(false);
    }

    public async Task RestoreVersionStateAsync(
        string organizationId,
        string queryId,
        int version,
        string status,
        DateTimeOffset? publishedAt,
        DateTimeOffset? archivedAt,
        CancellationToken cancellationToken)
    {
        var org = DatabaseStoreRules.RequireOrganization(organizationId);
        var id = DatabaseStoreRules.RequireSafeId(queryId, "queryId");
        if (!DatabaseQueryVersionStatuses.IsValid(status))
        {
            throw new DatabaseValidationException("version status is invalid for rollback.");
        }

        UseOrganizationScope(org);
        await InTransactionAsync(async () =>
        {
            await DatabasesRollbackOperations.RestoreVersionStateAsync(
                _context,
                org,
                id,
                version,
                status,
                publishedAt,
                archivedAt,
                cancellationToken).ConfigureAwait(false);
            return true;
        }, cancellationToken).ConfigureAwait(false);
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

    public async Task<IReadOnlyList<DatabaseMigrationRecord>> AppliedMigrationsAsync(
        CancellationToken cancellationToken)
    {
        UseTrustedScope("recovery");
        return await _context.Migrations
            .AsNoTracking()
            .OrderBy(item => item.Version)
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
