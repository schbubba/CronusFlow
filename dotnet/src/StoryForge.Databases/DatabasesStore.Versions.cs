using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace StoryForge.Databases;

public sealed partial class DatabasesStore
{
    public DatabaseSavedQueryRecord? ArchiveQuery(
        string organizationId,
        string queryId,
        int expectedRowVersion,
        DateTimeOffset updatedAt)
    {
        organizationId = RequireOrganization(organizationId);
        queryId = RequireSafeId(queryId, "queryId");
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
                SET status = 'archived', row_version = $rowVersion, updated_at = $updatedAt
                WHERE organization_id = $organization AND query_id = $query
                  AND status <> 'deleted' AND row_version = $expected;
                """;
            Add(command, "$rowVersion", expectedRowVersion + 1);
            Add(command, "$updatedAt", Timestamp(updatedAt.ToUniversalTime()));
            Add(command, "$organization", organizationId);
            Add(command, "$query", queryId);
            Add(command, "$expected", expectedRowVersion);
            if (command.ExecuteNonQuery() == 0)
            {
                return null;
            }

            return ReadQuery(connection, organizationId, queryId);
        }
    }

    public DatabaseSavedQueryRecord? DeleteQuery(
        string organizationId,
        string queryId,
        int expectedRowVersion,
        DateTimeOffset deletedAt)
    {
        organizationId = RequireOrganization(organizationId);
        queryId = RequireSafeId(queryId, "queryId");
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

            using (var check = connection.CreateCommand())
            {
                check.CommandText = """
                    SELECT COUNT(*) FROM database_saved_query_versions
                    WHERE organization_id = $organization AND query_id = $query
                      AND status IN ('published', 'archived');
                    """;
                Add(check, "$organization", organizationId);
                Add(check, "$query", queryId);
                if (Convert.ToInt64(check.ExecuteScalar()) > 0)
                {
                    throw new DatabaseConflictException(
                        "A saved query with published history cannot be deleted; archive it instead.");
                }
            }

            var now = Timestamp(deletedAt.ToUniversalTime());
            using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE database_saved_queries
                SET status = 'deleted', deleted_at = $deletedAt,
                    updated_at = $updatedAt, row_version = $rowVersion
                WHERE organization_id = $organization AND query_id = $query
                  AND row_version = $expected AND status <> 'deleted';
                """;
            Add(command, "$deletedAt", now);
            Add(command, "$updatedAt", now);
            Add(command, "$rowVersion", expectedRowVersion + 1);
            Add(command, "$organization", organizationId);
            Add(command, "$query", queryId);
            Add(command, "$expected", expectedRowVersion);
            if (command.ExecuteNonQuery() == 0)
            {
                return null;
            }

            return ReadQuery(connection, organizationId, queryId);
        }
    }

    public DatabaseQueryVersionRecord? PublishVersion(
        string organizationId,
        string queryId,
        int version,
        int expectedRowVersion,
        DateTimeOffset publishedAt)
    {
        organizationId = RequireOrganization(organizationId);
        queryId = RequireSafeId(queryId, "queryId");
        var now = publishedAt.ToUniversalTime();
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

            var record = ReadVersion(connection, transaction, organizationId, queryId, version);
            if (record is null)
            {
                return null;
            }

            if (record.Status != DatabaseQueryVersionStatuses.Draft)
            {
                throw new DatabaseConflictException("Only a draft query version can be published.");
            }

            var connectionRecord = ReadConnection(connection, transaction, organizationId, record.ConnectionId);
            if (connectionRecord is null || connectionRecord.Status != DatabaseConnectionStatuses.Active)
            {
                throw new DatabaseConflictException(
                    "The connection must be active before publishing a saved query.");
            }

            ValidateStoredVersion(record, connectionRecord);
            using (var publish = connection.CreateCommand())
            {
                publish.Transaction = transaction;
                publish.CommandText = """
                    UPDATE database_saved_query_versions
                    SET status = 'published', published_at = $publishedAt
                    WHERE organization_id = $organization AND query_id = $query
                      AND version = $version AND status = 'draft';
                    """;
                Add(publish, "$publishedAt", Timestamp(now));
                Add(publish, "$organization", organizationId);
                Add(publish, "$query", queryId);
                Add(publish, "$version", version);
                if (publish.ExecuteNonQuery() == 0)
                {
                    throw new DatabaseConflictException("The query version could not be published.");
                }
            }

            using (var update = connection.CreateCommand())
            {
                update.Transaction = transaction;
                update.CommandText = """
                    UPDATE database_saved_queries
                    SET status = 'active', published_version = $version,
                        row_version = $rowVersion, updated_at = $updatedAt
                    WHERE organization_id = $organization AND query_id = $query
                      AND row_version = $expected AND status <> 'deleted';
                    """;
                Add(update, "$version", version);
                Add(update, "$rowVersion", expectedRowVersion + 1);
                Add(update, "$updatedAt", Timestamp(now));
                Add(update, "$organization", organizationId);
                Add(update, "$query", queryId);
                Add(update, "$expected", expectedRowVersion);
                if (update.ExecuteNonQuery() == 0)
                {
                    throw new DatabasePreconditionFailedException("The saved query changed since it was read.");
                }
            }

            transaction.Commit();
            return ReadVersion(connection, null, organizationId, queryId, version);
        }
    }

    public DatabaseQueryVersionRecord? ArchiveVersion(
        string organizationId,
        string queryId,
        int version,
        int expectedRowVersion,
        DateTimeOffset archivedAt)
    {
        organizationId = RequireOrganization(organizationId);
        queryId = RequireSafeId(queryId, "queryId");
        var now = archivedAt.ToUniversalTime();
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

            var record = ReadVersion(connection, transaction, organizationId, queryId, version);
            if (record is null)
            {
                return null;
            }

            if (record.Status != DatabaseQueryVersionStatuses.Published)
            {
                throw new DatabaseConflictException("Only a published query version can be archived.");
            }

            using (var archive = connection.CreateCommand())
            {
                archive.Transaction = transaction;
                archive.CommandText = """
                    UPDATE database_saved_query_versions
                    SET status = 'archived', archived_at = $archivedAt
                    WHERE organization_id = $organization AND query_id = $query
                      AND version = $version AND status = 'published';
                    """;
                Add(archive, "$archivedAt", Timestamp(now));
                Add(archive, "$organization", organizationId);
                Add(archive, "$query", queryId);
                Add(archive, "$version", version);
                if (archive.ExecuteNonQuery() == 0)
                {
                    throw new DatabaseConflictException("The query version could not be archived.");
                }
            }

            if (query.PublishedVersion == version)
            {
                using var update = connection.CreateCommand();
                update.Transaction = transaction;
                update.CommandText = """
                    UPDATE database_saved_queries
                    SET published_version = NULL, status = 'archived',
                        row_version = $rowVersion, updated_at = $updatedAt
                    WHERE organization_id = $organization AND query_id = $query
                      AND row_version = $expected;
                    """;
                Add(update, "$rowVersion", expectedRowVersion + 1);
                Add(update, "$updatedAt", Timestamp(now));
                Add(update, "$organization", organizationId);
                Add(update, "$query", queryId);
                Add(update, "$expected", expectedRowVersion);
                if (update.ExecuteNonQuery() == 0)
                {
                    throw new DatabasePreconditionFailedException("The saved query changed since it was read.");
                }
            }
            else
            {
                TouchQuery(connection, transaction, organizationId, queryId, expectedRowVersion, now);
            }

            transaction.Commit();
            return ReadVersion(connection, null, organizationId, queryId, version);
        }
    }

    public bool TryGetIdempotency(
        string organizationId,
        string key,
        out DatabaseIdempotencyRecord record)
    {
        organizationId = RequireOrganization(organizationId);
        key = RequireIdempotencyKey(key);
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT organization_id, idempotency_key, request_fingerprint,
                       response_status, response_content_type, response_location,
                       response_body, resource_id, created_at
                FROM database_idempotency_keys
                WHERE organization_id = $organization AND idempotency_key = $key;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$key", key);
            using var reader = command.ExecuteReader();
            if (!reader.Read())
            {
                record = null!;
                return false;
            }

            record = new DatabaseIdempotencyRecord(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetInt32(3),
                reader.GetString(4),
                reader.IsDBNull(5) ? null : reader.GetString(5),
                reader.IsDBNull(6) ? null : reader.GetString(6),
                reader.IsDBNull(7) ? null : reader.GetString(7),
                ParseTimestamp(reader.GetString(8)));
            return true;
        }
    }

    public void SaveIdempotency(DatabaseIdempotencyRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        var organizationId = RequireOrganization(record.OrganizationId);
        var key = RequireIdempotencyKey(record.IdempotencyKey);
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO database_idempotency_keys (
                    organization_id, idempotency_key, request_fingerprint,
                    response_status, response_content_type, response_location,
                    response_body, resource_id, created_at)
                VALUES (
                    $organization, $key, $fingerprint, $status, $type, $location,
                    $body, $resource, $createdAt);
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$key", key);
            Add(command, "$fingerprint", record.RequestFingerprint);
            Add(command, "$status", record.ResponseStatus);
            Add(command, "$type", record.ResponseContentType);
            Add(command, "$location", record.ResponseLocation);
            Add(command, "$body", record.ResponseBody);
            Add(command, "$resource", record.ResourceId);
            Add(command, "$createdAt", Timestamp(record.CreatedAt.ToUniversalTime()));
            command.ExecuteNonQuery();
        }
    }

    public int PurgeIdempotencyBefore(DateTimeOffset cutoff)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText =
                "DELETE FROM database_idempotency_keys WHERE created_at < $cutoff;";
            Add(command, "$cutoff", Timestamp(cutoff.ToUniversalTime()));
            return command.ExecuteNonQuery();
        }
    }

    /// <summary>Disables every restored connection and clears verification until a human verifies it.</summary>
    public int DisableAllForRestore(DateTimeOffset now)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE database_connections
                SET status = 'disabled', verified_at = NULL,
                    version = version + 1, updated_at = $updatedAt
                WHERE status <> 'deleted'
                  AND (status <> 'disabled' OR verified_at IS NOT NULL);
                """;
            Add(command, "$updatedAt", Timestamp(now.ToUniversalTime()));
            return command.ExecuteNonQuery();
        }
    }

    public int PurgeOrganization(string organizationId)
    {
        organizationId = RequireOrganization(organizationId);
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var deleted = 0;
            foreach (var table in OrganizationTables)
            {
                using var command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = $"DELETE FROM {table} WHERE organization_id = $organization;";
                Add(command, "$organization", organizationId);
                deleted += command.ExecuteNonQuery();
            }

            transaction.Commit();
            return deleted;
        }
    }

    public int PurgeAllData()
    {
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var deleted = 0;
            foreach (var table in OrganizationTables)
            {
                using var command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = $"DELETE FROM {table};";
                deleted += command.ExecuteNonQuery();
            }

            transaction.Commit();
            return deleted;
        }
    }
}
