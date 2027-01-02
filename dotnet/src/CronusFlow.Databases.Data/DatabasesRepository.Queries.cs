using Microsoft.EntityFrameworkCore;
using CronusFlow.Data;

namespace CronusFlow.Databases.Data;

internal sealed partial class DatabasesRepository
{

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
}
