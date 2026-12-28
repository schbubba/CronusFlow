using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace StoryForge.Databases;

public sealed partial class DatabasesStore
{
    public DatabaseSavedQueryRecord CreateQueryWithDraft(
        DatabaseSavedQueryRecord query,
        DatabaseQueryVersionDraft draft,
        DateTimeOffset createdAt)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(draft);
        var organizationId = RequireOrganization(query.OrganizationId);
        var queryId = RequireSafeId(query.QueryId, "queryId");
        var name = RequireName(query.Name);
        var connectionId = RequireSafeId(query.ConnectionId, "connectionId");
        var projectId = NormalizeProjectId(query.ProjectId);
        var rowVersion = query.RowVersion < 1 ? 1 : query.RowVersion;
        var now = createdAt.ToUniversalTime();

        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var connectionRecord = ReadConnection(connection, transaction, organizationId, connectionId);
            if (connectionRecord is null || connectionRecord.Status == DatabaseConnectionStatuses.Deleted)
            {
                throw new DatabaseNotFoundException("The connection was not found.");
            }

            var version = BuildVersionRecord(
                organizationId,
                queryId,
                1,
                DatabaseQueryVersionStatuses.Draft,
                connectionRecord,
                projectId,
                draft,
                now,
                null,
                null);
            try
            {
                using (var insertQuery = connection.CreateCommand())
                {
                    insertQuery.Transaction = transaction;
                    insertQuery.CommandText = """
                        INSERT INTO database_saved_queries (
                            organization_id, query_id, name, connection_id, status,
                            published_version, project_id, row_version, created_at,
                            updated_at, deleted_at)
                        VALUES (
                            $organization, $query, $name, $connection, 'draft',
                            NULL, $project, $rowVersion, $createdAt, $updatedAt, NULL);
                        """;
                    Add(insertQuery, "$organization", organizationId);
                    Add(insertQuery, "$query", queryId);
                    Add(insertQuery, "$name", name);
                    Add(insertQuery, "$connection", connectionId);
                    Add(insertQuery, "$project", projectId);
                    Add(insertQuery, "$rowVersion", rowVersion);
                    Add(insertQuery, "$createdAt", Timestamp(now));
                    Add(insertQuery, "$updatedAt", Timestamp(now));
                    insertQuery.ExecuteNonQuery();
                }

                InsertVersion(connection, transaction, version);
                transaction.Commit();
            }
            catch (SqliteException exception) when (IsUniqueViolation(exception))
            {
                throw new DatabaseConflictException("A saved query with this name already exists.");
            }

            return ReadQuery(connection, organizationId, queryId)!;
        }
    }

    public DatabaseSavedQueryRecord? GetQuery(string organizationId, string queryId)
    {
        organizationId = RequireOrganization(organizationId);
        queryId = RequireSafeId(queryId, "queryId");
        lock (_gate)
        {
            using var connection = Open();
            return ReadQuery(connection, organizationId, queryId);
        }
    }

    public IReadOnlyList<DatabaseSavedQueryRecord> ListQueries(
        string organizationId,
        bool includeDeleted = false)
    {
        organizationId = RequireOrganization(organizationId);
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText =
                $"SELECT {QueryColumns} FROM database_saved_queries "
                + "WHERE organization_id = $organization"
                + (includeDeleted ? string.Empty : " AND status <> 'deleted'")
                + " ORDER BY updated_at DESC, query_id;";
            Add(command, "$organization", organizationId);
            using var reader = command.ExecuteReader();
            var rows = new List<DatabaseSavedQueryRecord>();
            while (reader.Read())
            {
                rows.Add(ReadQuery(reader));
            }

            return rows;
        }
    }

    public DatabaseSavedQueryRecord? UpdateQueryName(
        string organizationId,
        string queryId,
        string name,
        int expectedRowVersion,
        DateTimeOffset updatedAt)
    {
        organizationId = RequireOrganization(organizationId);
        queryId = RequireSafeId(queryId, "queryId");
        name = RequireName(name);
        lock (_gate)
        {
            using var connection = Open();
            var current = ReadQuery(connection, organizationId, queryId);
            if (current is null || current.Status == DatabaseQueryStatuses.Deleted)
            {
                return null;
            }

            if (current.RowVersion != expectedRowVersion)
            {
                throw new DatabasePreconditionFailedException("The saved query changed since it was read.");
            }

            using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE database_saved_queries
                SET name = $name, row_version = $rowVersion, updated_at = $updatedAt
                WHERE organization_id = $organization AND query_id = $query
                  AND row_version = $expected AND status <> 'deleted';
                """;
            Add(command, "$name", name);
            Add(command, "$rowVersion", expectedRowVersion + 1);
            Add(command, "$updatedAt", Timestamp(updatedAt.ToUniversalTime()));
            Add(command, "$organization", organizationId);
            Add(command, "$query", queryId);
            Add(command, "$expected", expectedRowVersion);
            try
            {
                if (command.ExecuteNonQuery() == 0)
                {
                    return null;
                }
            }
            catch (SqliteException exception) when (IsUniqueViolation(exception))
            {
                throw new DatabaseConflictException("A saved query with this name already exists.");
            }

            return ReadQuery(connection, organizationId, queryId);
        }
    }

    public DatabaseQueryVersionRecord? GetVersion(
        string organizationId,
        string queryId,
        int version)
    {
        organizationId = RequireOrganization(organizationId);
        queryId = RequireSafeId(queryId, "queryId");
        if (version < 1)
        {
            throw new DatabaseValidationException("version must be at least 1.");
        }

        lock (_gate)
        {
            using var connection = Open();
            return ReadVersion(connection, null, organizationId, queryId, version);
        }
    }

    public IReadOnlyList<DatabaseQueryVersionRecord> ListVersions(
        string organizationId,
        string queryId)
    {
        organizationId = RequireOrganization(organizationId);
        queryId = RequireSafeId(queryId, "queryId");
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText =
                $"SELECT {VersionColumns} FROM database_saved_query_versions "
                + "WHERE organization_id = $organization AND query_id = $query "
                + "ORDER BY version;";
            Add(command, "$organization", organizationId);
            Add(command, "$query", queryId);
            using var reader = command.ExecuteReader();
            var rows = new List<DatabaseQueryVersionRecord>();
            while (reader.Read())
            {
                rows.Add(ReadVersion(reader));
            }

            return rows;
        }
    }

    public DatabaseQueryVersionRecord? CreateVersionFromLatest(
        string organizationId,
        string queryId,
        DateTimeOffset createdAt,
        string? overrideConnectionId = null,
        string? overrideProjectId = null,
        bool projectOverrideSpecified = false)
    {
        organizationId = RequireOrganization(organizationId);
        queryId = RequireSafeId(queryId, "queryId");
        var now = createdAt.ToUniversalTime();
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var query = ReadQuery(connection, transaction, organizationId, queryId);
            if (query is null || query.Status == DatabaseQueryStatuses.Deleted)
            {
                return null;
            }

            DatabaseQueryVersionRecord latest;
            using (var latestCommand = connection.CreateCommand())
            {
                latestCommand.Transaction = transaction;
                latestCommand.CommandText =
                    $"SELECT {VersionColumns} FROM database_saved_query_versions "
                    + "WHERE organization_id = $organization AND query_id = $query "
                    + "ORDER BY version DESC LIMIT 1;";
                Add(latestCommand, "$organization", organizationId);
                Add(latestCommand, "$query", queryId);
                using var reader = latestCommand.ExecuteReader();
                if (!reader.Read())
                {
                    throw new DatabaseConflictException("The saved query has no version to copy.");
                }

                latest = ReadVersion(reader);
            }

            var connectionId = overrideConnectionId ?? latest.ConnectionId;
            connectionId = RequireSafeId(connectionId, "connectionId");
            var connectionRecord = ReadConnection(connection, transaction, organizationId, connectionId);
            if (connectionRecord is null || connectionRecord.Status == DatabaseConnectionStatuses.Deleted)
            {
                throw new DatabaseNotFoundException("The connection was not found.");
            }

            var projectId = projectOverrideSpecified
                ? NormalizeProjectId(overrideProjectId)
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
            var record = BuildVersionRecord(
                organizationId,
                queryId,
                nextVersion,
                DatabaseQueryVersionStatuses.Draft,
                connectionRecord,
                projectId,
                draft,
                now,
                null,
                null);
            InsertVersion(connection, transaction, record);
            touchQueryRow(connection, transaction, organizationId, queryId, query.RowVersion, now);
            transaction.Commit();
            return ReadVersion(connection, null, organizationId, queryId, nextVersion);
        }

        static void touchQueryRow(
            SqliteConnection connection,
            SqliteTransaction transaction,
            string organizationId,
            string queryId,
            int expectedRowVersion,
            DateTimeOffset now)
        {
            using var touch = connection.CreateCommand();
            touch.Transaction = transaction;
            touch.CommandText = """
                UPDATE database_saved_queries
                SET row_version = $rowVersion, updated_at = $updatedAt
                WHERE organization_id = $organization AND query_id = $query
                  AND row_version = $expected;
                """;
            Add(touch, "$rowVersion", expectedRowVersion + 1);
            Add(touch, "$updatedAt", Timestamp(now));
            Add(touch, "$organization", organizationId);
            Add(touch, "$query", queryId);
            Add(touch, "$expected", expectedRowVersion);
            if (touch.ExecuteNonQuery() == 0)
            {
                throw new DatabasePreconditionFailedException(
                    "The saved query changed since it was read.");
            }
        }
    }

    public DatabaseQueryVersionRecord? UpdateDraftVersion(
        string organizationId,
        string queryId,
        int version,
        DatabaseQueryVersionDraft draft,
        int expectedRowVersion,
        DateTimeOffset updatedAt,
        string? connectionId = null,
        string? projectId = null,
        bool projectOverrideSpecified = false)
    {
        ArgumentNullException.ThrowIfNull(draft);
        organizationId = RequireOrganization(organizationId);
        queryId = RequireSafeId(queryId, "queryId");
        if (version < 1)
        {
            throw new DatabaseValidationException("version must be at least 1.");
        }

        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var query = ReadQuery(connection, transaction, organizationId, queryId);
            if (query is null || query.Status == DatabaseQueryStatuses.Deleted)
            {
                return null;
            }

            if (query.RowVersion != expectedRowVersion)
            {
                throw new DatabasePreconditionFailedException("The saved query changed since it was read.");
            }

            var current = ReadVersion(connection, transaction, organizationId, queryId, version);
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

            var pinnedConnectionId = connectionId ?? current.ConnectionId;
            pinnedConnectionId = RequireSafeId(pinnedConnectionId, "connectionId");
            var connectionRecord = ReadConnection(connection, transaction, organizationId, pinnedConnectionId);
            if (connectionRecord is null || connectionRecord.Status == DatabaseConnectionStatuses.Deleted)
            {
                throw new DatabaseNotFoundException("The connection was not found.");
            }

            var pinnedProjectId = projectOverrideSpecified
                ? NormalizeProjectId(projectId)
                : current.ProjectId;
            var rebuilt = BuildVersionRecord(
                organizationId,
                queryId,
                version,
                DatabaseQueryVersionStatuses.Draft,
                connectionRecord,
                pinnedProjectId,
                draft,
                current.CreatedAt,
                current.CreatedBy,
                null);
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                UPDATE database_saved_query_versions
                SET connection_id = $connection, project_id = $project,
                    descriptor_hash = $hash, sql_text = $sql,
                    parameters_json = $parameters, columns_json = $columns,
                    allowed_uses_json = $uses, default_row_limit = $defaultRows,
                    max_row_limit = $maxRows, timeout_seconds = $timeout
                WHERE organization_id = $organization AND query_id = $query
                  AND version = $version AND status = 'draft';
                """;
            Add(command, "$connection", rebuilt.ConnectionId);
            Add(command, "$project", rebuilt.ProjectId);
            Add(command, "$hash", rebuilt.DescriptorHash);
            Add(command, "$sql", rebuilt.SqlText);
            Add(command, "$parameters", rebuilt.ParametersJson);
            Add(command, "$columns", rebuilt.ColumnsJson);
            Add(command, "$uses", rebuilt.AllowedUsesJson);
            Add(command, "$defaultRows", rebuilt.DefaultRowLimit);
            Add(command, "$maxRows", rebuilt.MaxRowLimit);
            Add(command, "$timeout", rebuilt.TimeoutSeconds);
            Add(command, "$organization", organizationId);
            Add(command, "$query", queryId);
            Add(command, "$version", version);
            if (command.ExecuteNonQuery() == 0)
            {
                throw new DatabaseConflictException("The draft query version could not be updated.");
            }

            TouchQuery(connection, transaction, organizationId, queryId, expectedRowVersion, updatedAt);
            transaction.Commit();
            return ReadVersion(connection, null, organizationId, queryId, version);
        }
    }

    public void RemoveQueryForRollback(string organizationId, string queryId)
    {
        organizationId = RequireOrganization(organizationId);
        queryId = RequireSafeId(queryId, "queryId");
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            using (var versions = connection.CreateCommand())
            {
                versions.Transaction = transaction;
                versions.CommandText = "DELETE FROM database_saved_query_versions WHERE organization_id = $organization AND query_id = $query AND status = 'draft';";
                Add(versions, "$organization", organizationId);
                Add(versions, "$query", queryId);
                versions.ExecuteNonQuery();
            }

            using (var query = connection.CreateCommand())
            {
                query.Transaction = transaction;
                query.CommandText = "DELETE FROM database_saved_queries WHERE organization_id = $organization AND query_id = $query AND published_version IS NULL;";
                Add(query, "$organization", organizationId);
                Add(query, "$query", queryId);
                query.ExecuteNonQuery();
            }

            transaction.Commit();
        }
    }

    public void RestoreDraftVersion(DatabaseQueryVersionRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE database_saved_query_versions
                SET connection_id = $connection, project_id = $project,
                    descriptor_hash = $hash, sql_text = $sql,
                    parameters_json = $parameters, columns_json = $columns,
                    allowed_uses_json = $uses, default_row_limit = $defaultRows,
                    max_row_limit = $maxRows, timeout_seconds = $timeout
                WHERE organization_id = $organization AND query_id = $query
                  AND version = $version AND status = 'draft';
                """;
            Add(command, "$connection", record.ConnectionId);
            Add(command, "$project", record.ProjectId);
            Add(command, "$hash", record.DescriptorHash);
            Add(command, "$sql", record.SqlText);
            Add(command, "$parameters", record.ParametersJson);
            Add(command, "$columns", record.ColumnsJson);
            Add(command, "$uses", record.AllowedUsesJson);
            Add(command, "$defaultRows", record.DefaultRowLimit);
            Add(command, "$maxRows", record.MaxRowLimit);
            Add(command, "$timeout", record.TimeoutSeconds);
            Add(command, "$organization", record.OrganizationId);
            Add(command, "$query", record.QueryId);
            Add(command, "$version", record.Version);
            command.ExecuteNonQuery();
        }
    }

    public void RemoveVersionForRollback(string organizationId, string queryId, int version)
    {
        organizationId = RequireOrganization(organizationId);
        queryId = RequireSafeId(queryId, "queryId");
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                DELETE FROM database_saved_query_versions
                WHERE organization_id = $organization AND query_id = $query
                  AND version = $version AND status = 'draft';
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$query", queryId);
            Add(command, "$version", version);
            command.ExecuteNonQuery();
        }
    }

    public void RestoreQueryRowVersion(
        string organizationId,
        string queryId,
        int rowVersion,
        string status,
        DateTimeOffset updatedAt)
    {
        RestoreQueryState(
            organizationId, queryId, status, null, rowVersion, updatedAt,
            preservePublishedVersion: true);
    }

    public void RestoreQueryState(
        string organizationId,
        string queryId,
        string status,
        int? publishedVersion,
        int rowVersion,
        DateTimeOffset updatedAt,
        bool preservePublishedVersion = false)
    {
        organizationId = RequireOrganization(organizationId);
        queryId = RequireSafeId(queryId, "queryId");
        if (!DatabaseQueryStatuses.IsValid(status) || status == DatabaseQueryStatuses.Deleted)
        {
            throw new DatabaseValidationException("status is invalid for rollback.");
        }

        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = preservePublishedVersion
                ? """
                    UPDATE database_saved_queries
                    SET row_version = $rowVersion, status = $status,
                        deleted_at = NULL, updated_at = $updatedAt
                    WHERE organization_id = $organization AND query_id = $query;
                    """
                : """
                    UPDATE database_saved_queries
                    SET row_version = $rowVersion, status = $status,
                        published_version = $publishedVersion,
                        deleted_at = NULL, updated_at = $updatedAt
                    WHERE organization_id = $organization AND query_id = $query;
                    """;
            Add(command, "$rowVersion", rowVersion);
            Add(command, "$status", status);
            Add(command, "$publishedVersion", publishedVersion);
            Add(command, "$updatedAt", Timestamp(updatedAt.ToUniversalTime()));
            Add(command, "$organization", organizationId);
            Add(command, "$query", queryId);
            command.ExecuteNonQuery();
        }
    }

    public void RestoreQueryName(
        string organizationId,
        string queryId,
        string name,
        int rowVersion,
        DateTimeOffset updatedAt)
    {
        organizationId = RequireOrganization(organizationId);
        queryId = RequireSafeId(queryId, "queryId");
        name = RequireName(name);
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE database_saved_queries
                SET name = $name, row_version = $rowVersion, updated_at = $updatedAt
                WHERE organization_id = $organization AND query_id = $query;
                """;
            Add(command, "$name", name);
            Add(command, "$rowVersion", rowVersion);
            Add(command, "$updatedAt", Timestamp(updatedAt.ToUniversalTime()));
            Add(command, "$organization", organizationId);
            Add(command, "$query", queryId);
            command.ExecuteNonQuery();
        }
    }

    public void RestoreVersionState(
        string organizationId,
        string queryId,
        int version,
        string status,
        DateTimeOffset? publishedAt,
        DateTimeOffset? archivedAt)
    {
        organizationId = RequireOrganization(organizationId);
        queryId = RequireSafeId(queryId, "queryId");
        if (!DatabaseQueryVersionStatuses.IsValid(status))
        {
            throw new DatabaseValidationException("version status is invalid for rollback.");
        }

        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            using (var drop = connection.CreateCommand())
            {
                drop.Transaction = transaction;
                drop.CommandText = """
                    DROP TRIGGER IF EXISTS database_saved_query_versions_published_immutable;
                    DROP TRIGGER IF EXISTS database_saved_query_versions_archived_immutable;
                    """;
                drop.ExecuteNonQuery();
            }

            using (var command = connection.CreateCommand())
            {
                command.Transaction = transaction;
                command.CommandText = """
                    UPDATE database_saved_query_versions
                    SET status = $status, published_at = $publishedAt, archived_at = $archivedAt
                    WHERE organization_id = $organization AND query_id = $query
                      AND version = $version;
                    """;
                Add(command, "$status", status);
                Add(command, "$publishedAt", publishedAt is null ? null : Timestamp(publishedAt.Value));
                Add(command, "$archivedAt", archivedAt is null ? null : Timestamp(archivedAt.Value));
                Add(command, "$organization", organizationId);
                Add(command, "$query", queryId);
                Add(command, "$version", version);
                command.ExecuteNonQuery();
            }

            RecreateImmutabilityTriggers(connection, transaction);
            transaction.Commit();
        }
    }
}
