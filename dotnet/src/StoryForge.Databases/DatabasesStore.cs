using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace StoryForge.Databases;

/// <summary>
/// The only writer of databases.db. It stores organization-scoped connection
/// metadata, saved queries and immutable published versions. It never stores
/// secret values, SQL results or parameter values.
/// </summary>
public sealed partial class DatabasesStore
{
    private const string ConnectionColumns =
        "organization_id, connection_id, name, engine, status, config_json, "
        + "secret_reference, version, verified_at, created_at, updated_at, deleted_at";

    private const string QueryColumns =
        "organization_id, query_id, name, connection_id, status, published_version, "
        + "project_id, row_version, created_at, updated_at, deleted_at";

    private const string VersionColumns =
        "organization_id, query_id, version, status, connection_id, project_id, "
        + "descriptor_hash, sql_text, parameters_json, columns_json, allowed_uses_json, "
        + "default_row_limit, max_row_limit, timeout_seconds, created_by, created_at, "
        + "published_at, archived_at";

    private readonly string _connectionString;
    private readonly object _gate = new();

    public DatabasesStore(string databasePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        DatabasePath = Path.GetFullPath(databasePath);
        Directory.CreateDirectory(Path.GetDirectoryName(DatabasePath)!);
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath,
            Pooling = false,
        }.ToString();
        Initialize();
    }

    public string DatabasePath { get; }

    public int SchemaVersion => Migrations[^1].Version;

    /// <summary>Runs ordered additive migrations once per version.</summary>
    public void Initialize()
    {
        lock (_gate)
        {
            using var connection = Open();
            using (var pragma = connection.CreateCommand())
            {
                pragma.CommandText = "PRAGMA journal_mode = WAL;";
                pragma.ExecuteNonQuery();
            }

            using var transaction = connection.BeginTransaction(deferred: false);
            using (var create = connection.CreateCommand())
            {
                create.Transaction = transaction;
                create.CommandText = """
                    CREATE TABLE IF NOT EXISTS schema_migrations (
                        version INTEGER PRIMARY KEY,
                        name TEXT NOT NULL,
                        applied_at TEXT NOT NULL
                    );
                    """;
                create.ExecuteNonQuery();
            }

            var applied = AppliedVersions(connection, transaction);
            foreach (var migration in Migrations)
            {
                if (applied.Contains(migration.Version))
                {
                    continue;
                }

                using (var migrate = connection.CreateCommand())
                {
                    migrate.Transaction = transaction;
                    migrate.CommandText = migration.Sql;
                    migrate.ExecuteNonQuery();
                }

                using var record = connection.CreateCommand();
                record.Transaction = transaction;
                record.CommandText = """
                    INSERT INTO schema_migrations (version, name, applied_at)
                    VALUES ($version, $name, $applied);
                    """;
                Add(record, "$version", migration.Version);
                Add(record, "$name", migration.Name);
                Add(record, "$applied", Timestamp(DateTimeOffset.UtcNow));
                record.ExecuteNonQuery();
            }

            transaction.Commit();
            RestrictFile(DatabasePath);
        }
    }

    public IReadOnlyList<DatabaseMigrationRecord> AppliedMigrations()
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT version, name, applied_at
                FROM schema_migrations
                ORDER BY version;
                """;
            using var reader = command.ExecuteReader();
            var rows = new List<DatabaseMigrationRecord>();
            while (reader.Read())
            {
                rows.Add(new DatabaseMigrationRecord(
                    reader.GetInt32(0),
                    reader.GetString(1),
                    ParseTimestamp(reader.GetString(2))));
            }

            return rows;
        }
    }

    public DatabaseConnectionRecord CreateConnection(DatabaseConnectionRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        var organizationId = RequireOrganization(record.OrganizationId);
        var connectionId = RequireSafeId(record.ConnectionId, "connectionId");
        var name = RequireName(record.Name);
        var engine = NormalizeEngine(record.Engine);
        var status = NormalizeConnectionStatus(record.Status);
        var configJson = NormalizeConnectionConfig(engine, record.ConfigJson);
        var secretReference = NormalizeSecretReference(engine, record.SecretReference, organizationId, connectionId);
        var version = record.Version < 1 ? 1 : record.Version;
        var createdAt = record.CreatedAt.ToUniversalTime();
        var updatedAt = record.UpdatedAt.ToUniversalTime();
        if (record.DeletedAt is not null)
        {
            throw new DatabaseValidationException("A new connection cannot be deleted.");
        }

        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO database_connections (
                    organization_id, connection_id, name, engine, status, config_json,
                    secret_reference, version, verified_at, created_at, updated_at, deleted_at)
                VALUES (
                    $organization, $connection, $name, $engine, $status, $config,
                    $secret, $version, $verifiedAt, $createdAt, $updatedAt, NULL);
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$connection", connectionId);
            Add(command, "$name", name);
            Add(command, "$engine", engine);
            Add(command, "$status", status);
            Add(command, "$config", configJson);
            Add(command, "$secret", secretReference);
            Add(command, "$version", version);
            Add(command, "$verifiedAt", record.VerifiedAt is null ? null : Timestamp(record.VerifiedAt.Value));
            Add(command, "$createdAt", Timestamp(createdAt));
            Add(command, "$updatedAt", Timestamp(updatedAt));
            try
            {
                command.ExecuteNonQuery();
            }
            catch (SqliteException exception) when (IsUniqueViolation(exception))
            {
                throw new DatabaseConflictException(
                    "A database connection with this name already exists.");
            }
        }

        return record with
        {
            OrganizationId = organizationId,
            ConnectionId = connectionId,
            Name = name,
            Engine = engine,
            Status = status,
            ConfigJson = configJson,
            SecretReference = secretReference,
            Version = version,
            CreatedAt = createdAt,
            UpdatedAt = updatedAt,
            DeletedAt = null,
        };
    }

    public DatabaseConnectionRecord? GetConnection(string organizationId, string connectionId)
    {
        organizationId = RequireOrganization(organizationId);
        connectionId = RequireSafeId(connectionId, "connectionId");
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText =
                $"SELECT {ConnectionColumns} FROM database_connections "
                + "WHERE organization_id = $organization AND connection_id = $connection;";
            Add(command, "$organization", organizationId);
            Add(command, "$connection", connectionId);
            using var reader = command.ExecuteReader();
            return reader.Read() ? ReadConnection(reader) : null;
        }
    }

    public IReadOnlyList<DatabaseConnectionRecord> ListConnections(
        string organizationId,
        bool includeDeleted = false)
    {
        organizationId = RequireOrganization(organizationId);
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText =
                $"SELECT {ConnectionColumns} FROM database_connections "
                + "WHERE organization_id = $organization"
                + (includeDeleted ? string.Empty : " AND status <> 'deleted'")
                + " ORDER BY updated_at DESC, connection_id;";
            Add(command, "$organization", organizationId);
            using var reader = command.ExecuteReader();
            var rows = new List<DatabaseConnectionRecord>();
            while (reader.Read())
            {
                rows.Add(ReadConnection(reader));
            }

            return rows;
        }
    }

    public IReadOnlyList<DatabaseConnectionRecord> ListAllConnections()
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText =
                $"SELECT {ConnectionColumns} FROM database_connections "
                + "ORDER BY organization_id, connection_id;";
            using var reader = command.ExecuteReader();
            var rows = new List<DatabaseConnectionRecord>();
            while (reader.Read())
            {
                rows.Add(ReadConnection(reader));
            }

            return rows;
        }
    }

    public DatabaseConnectionRecord? UpdateConnection(
        string organizationId,
        string connectionId,
        DatabaseConnectionUpdate update,
        int expectedVersion,
        DateTimeOffset updatedAt)
    {
        ArgumentNullException.ThrowIfNull(update);
        organizationId = RequireOrganization(organizationId);
        connectionId = RequireSafeId(connectionId, "connectionId");
        lock (_gate)
        {
            using var connection = Open();
            var current = ReadConnection(connection, organizationId, connectionId);
            if (current is null || current.Status == DatabaseConnectionStatuses.Deleted)
            {
                return null;
            }

            if (current.Version != expectedVersion)
            {
                throw new DatabasePreconditionFailedException(
                    "The connection changed since it was read.");
            }

            var name = update.Name is null ? current.Name : RequireName(update.Name);
            var configJson = current.ConfigJson;
            if (update.ConfigJson is not null)
            {
                var updatedConfig = DatabaseConnectionConfig.Parse(update.ConfigJson);
                if (!string.Equals(updatedConfig.Engine, current.Engine, StringComparison.Ordinal))
                {
                    throw new DatabaseValidationException("engine is immutable after creation.");
                }

                var currentConfig = DatabaseConnectionConfig.Parse(current.ConfigJson);
                if (TargetChanged(currentConfig, updatedConfig))
                {
                    throw new DatabaseValidationException(
                        "Moving a connection to a different host, file or database requires a new connection id.");
                }

                configJson = updatedConfig.CanonicalJson;
            }

            var status = current.Status;
            if (update.Status is not null)
            {
                status = update.Status.Trim().ToLowerInvariant();
                if (!DatabaseConnectionStatuses.IsManageable(status))
                {
                    throw new DatabaseValidationException("status must be active or disabled.");
                }
            }

            using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE database_connections
                SET name = $name,
                    config_json = $config,
                    status = $status,
                    verified_at = CASE
                        WHEN config_json <> $config OR status <> $status OR $status = 'disabled'
                        THEN NULL ELSE verified_at END,
                    version = $version,
                    updated_at = $updatedAt
                WHERE organization_id = $organization
                  AND connection_id = $connection
                  AND version = $expected
                  AND status <> 'deleted';
                """;
            Add(command, "$name", name);
            Add(command, "$config", configJson);
            Add(command, "$status", status);
            Add(command, "$version", expectedVersion + 1);
            Add(command, "$updatedAt", Timestamp(updatedAt.ToUniversalTime()));
            Add(command, "$organization", organizationId);
            Add(command, "$connection", connectionId);
            Add(command, "$expected", expectedVersion);
            try
            {
                if (command.ExecuteNonQuery() == 0)
                {
                    return null;
                }
            }
            catch (SqliteException exception) when (IsUniqueViolation(exception))
            {
                throw new DatabaseConflictException(
                    "A database connection with this name already exists.");
            }

            return ReadConnection(connection, organizationId, connectionId);
        }
    }

    public DatabaseConnectionRecord? TouchConnection(
        string organizationId,
        string connectionId,
        int expectedVersion,
        DateTimeOffset updatedAt)
    {
        organizationId = RequireOrganization(organizationId);
        connectionId = RequireSafeId(connectionId, "connectionId");
        lock (_gate)
        {
            using var connection = Open();
            var current = ReadConnection(connection, organizationId, connectionId);
            if (current is null || current.Status == DatabaseConnectionStatuses.Deleted)
            {
                return null;
            }

            if (current.Version != expectedVersion)
            {
                throw new DatabasePreconditionFailedException(
                    "The connection changed since it was read.");
            }

            using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE database_connections
                SET version = $version, verified_at = NULL, updated_at = $updatedAt
                WHERE organization_id = $organization
                  AND connection_id = $connection
                  AND version = $expected;
                """;
            Add(command, "$version", expectedVersion + 1);
            Add(command, "$updatedAt", Timestamp(updatedAt.ToUniversalTime()));
            Add(command, "$organization", organizationId);
            Add(command, "$connection", connectionId);
            Add(command, "$expected", expectedVersion);
            if (command.ExecuteNonQuery() == 0)
            {
                return null;
            }

            return ReadConnection(connection, organizationId, connectionId);
        }
    }

    public DatabaseConnectionRecord? SetConnectionVerified(
        string organizationId,
        string connectionId,
        DateTimeOffset verifiedAt)
    {
        organizationId = RequireOrganization(organizationId);
        connectionId = RequireSafeId(connectionId, "connectionId");
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE database_connections
                SET verified_at = $verifiedAt, updated_at = $updatedAt
                WHERE organization_id = $organization
                  AND connection_id = $connection
                  AND status <> 'deleted';
                """;
            Add(command, "$verifiedAt", Timestamp(verifiedAt.ToUniversalTime()));
            Add(command, "$updatedAt", Timestamp(verifiedAt.ToUniversalTime()));
            Add(command, "$organization", organizationId);
            Add(command, "$connection", connectionId);
            if (command.ExecuteNonQuery() == 0)
            {
                return null;
            }

            return ReadConnection(connection, organizationId, connectionId);
        }
    }

    public DatabaseConnectionRecord? DeleteConnection(
        string organizationId,
        string connectionId,
        int expectedVersion,
        DateTimeOffset deletedAt)
    {
        organizationId = RequireOrganization(organizationId);
        connectionId = RequireSafeId(connectionId, "connectionId");
        lock (_gate)
        {
            using var connection = Open();
            var current = ReadConnection(connection, organizationId, connectionId);
            if (current is null || current.Status == DatabaseConnectionStatuses.Deleted)
            {
                return null;
            }

            if (current.Version != expectedVersion)
            {
                throw new DatabasePreconditionFailedException(
                    "The connection changed since it was read.");
            }

            var now = Timestamp(deletedAt.ToUniversalTime());
            using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE database_connections
                SET status = 'deleted', deleted_at = $deletedAt, updated_at = $updatedAt,
                    version = $version
                WHERE organization_id = $organization
                  AND connection_id = $connection
                  AND version = $expected;
                """;
            Add(command, "$deletedAt", now);
            Add(command, "$updatedAt", now);
            Add(command, "$version", expectedVersion + 1);
            Add(command, "$organization", organizationId);
            Add(command, "$connection", connectionId);
            Add(command, "$expected", expectedVersion);
            if (command.ExecuteNonQuery() == 0)
            {
                return null;
            }

            return ReadConnection(connection, organizationId, connectionId);
        }
    }

    public void RestoreConnection(DatabaseConnectionRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO database_connections (
                    organization_id, connection_id, name, engine, status, config_json,
                    secret_reference, version, verified_at, created_at, updated_at, deleted_at)
                VALUES (
                    $organization, $connection, $name, $engine, $status, $config,
                    $secret, $version, $verifiedAt, $createdAt, $updatedAt, $deletedAt)
                ON CONFLICT(organization_id, connection_id) DO UPDATE SET
                    name = excluded.name,
                    status = excluded.status,
                    config_json = excluded.config_json,
                    secret_reference = excluded.secret_reference,
                    version = excluded.version,
                    verified_at = excluded.verified_at,
                    updated_at = excluded.updated_at,
                    deleted_at = excluded.deleted_at;
                """;
            Add(command, "$organization", record.OrganizationId);
            Add(command, "$connection", record.ConnectionId);
            Add(command, "$name", record.Name);
            Add(command, "$engine", record.Engine);
            Add(command, "$status", record.Status);
            Add(command, "$config", record.ConfigJson);
            Add(command, "$secret", record.SecretReference);
            Add(command, "$version", record.Version);
            Add(command, "$verifiedAt", record.VerifiedAt is null ? null : Timestamp(record.VerifiedAt.Value));
            Add(command, "$createdAt", Timestamp(record.CreatedAt));
            Add(command, "$updatedAt", Timestamp(record.UpdatedAt));
            Add(command, "$deletedAt", record.DeletedAt is null ? null : Timestamp(record.DeletedAt.Value));
            command.ExecuteNonQuery();
        }
    }

    public void RemoveConnectionForRollback(string organizationId, string connectionId)
    {
        organizationId = RequireOrganization(organizationId);
        connectionId = RequireSafeId(connectionId, "connectionId");
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText =
                "DELETE FROM database_connections WHERE organization_id = $organization AND connection_id = $connection;";
            Add(command, "$organization", organizationId);
            Add(command, "$connection", connectionId);
            command.ExecuteNonQuery();
        }
    }

    public bool HasPublishedQueriesForConnection(string organizationId, string connectionId)
    {
        organizationId = RequireOrganization(organizationId);
        connectionId = RequireSafeId(connectionId, "connectionId");
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT COUNT(*) FROM database_saved_queries
                WHERE organization_id = $organization
                  AND connection_id = $connection
                  AND status = 'active'
                  AND published_version IS NOT NULL;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$connection", connectionId);
            return Convert.ToInt64(command.ExecuteScalar()) > 0;
        }
    }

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

    private static DatabaseQueryVersionRecord BuildVersionRecord(
        string organizationId,
        string queryId,
        int version,
        string status,
        DatabaseConnectionRecord connection,
        string? projectId,
        DatabaseQueryVersionDraft draft,
        DateTimeOffset createdAt,
        string? createdBy,
        DateTimeOffset? publishedAt)
    {
        if (draft.DefaultRowLimit is < DatabaseLimits.MinRowLimit or > DatabaseLimits.MaxDefaultRowLimit
            || draft.MaxRowLimit is < DatabaseLimits.MinRowLimit or > DatabaseLimits.MaxRowLimit
            || draft.MaxRowLimit < draft.DefaultRowLimit
            || draft.TimeoutSeconds is < DatabaseLimits.MinTimeoutSeconds or > DatabaseLimits.MaxTimeoutSeconds)
        {
            throw new DatabaseValidationException("Query row or timeout limits are outside the allowed range.");
        }

        var connectionConfig = DatabaseConnectionConfig.Parse(connection.ConfigJson);
        var parameters = ParseJsonElement(draft.ParametersJson, "parameters");
        var columns = ParseJsonElement(draft.ColumnsJson, "columns");
        var uses = ParseJsonElement(draft.AllowedUsesJson, "allowedUses");
        var result = DatabaseQueryPolicy.Validate(
            draft.SqlText,
            connectionConfig,
            parameters,
            columns,
            uses,
            draft.DefaultRowLimit,
            draft.MaxRowLimit,
            draft.TimeoutSeconds);
        var canonicalParameters = JsonSerializer.Serialize(result.Descriptor.Parameters, DatabaseJson.Options);
        var canonicalColumns = JsonSerializer.Serialize(result.Descriptor.Columns, DatabaseJson.Options);
        var canonicalUses = JsonSerializer.Serialize(result.Descriptor.AllowedUses, DatabaseJson.Options);
        if (EncodingByteCount(canonicalParameters) > DatabaseLimits.MaxParametersJsonBytes
            || EncodingByteCount(canonicalColumns) > DatabaseLimits.MaxColumnsJsonBytes
            || EncodingByteCount(canonicalUses) > 256)
        {
            throw new DatabaseValidationException("Query descriptor metadata is too large.");
        }

        return new DatabaseQueryVersionRecord(
            organizationId,
            queryId,
            version,
            status,
            connection.ConnectionId,
            projectId,
            result.Descriptor.DescriptorHash,
            draft.SqlText,
            canonicalParameters,
            canonicalColumns,
            canonicalUses,
            draft.DefaultRowLimit,
            draft.MaxRowLimit,
            draft.TimeoutSeconds,
            createdBy ?? draft.CreatedBy,
            createdAt.ToUniversalTime(),
            publishedAt,
            null);
    }

    private static void ValidateStoredVersion(
        DatabaseQueryVersionRecord record,
        DatabaseConnectionRecord connection)
    {
        var config = DatabaseConnectionConfig.Parse(connection.ConfigJson);
        var parameters = ParseJsonElement(record.ParametersJson, "parameters");
        var columns = ParseJsonElement(record.ColumnsJson, "columns");
        var uses = ParseJsonElement(record.AllowedUsesJson, "allowedUses");
        var descriptor = DatabaseQueryPolicy.BuildDescriptor(
            parameters,
            columns,
            uses,
            record.DefaultRowLimit,
            record.MaxRowLimit,
            record.TimeoutSeconds);
        DatabaseQueryPolicy.ValidateSql(record.SqlText, config, descriptor.Parameters);
        if (!string.Equals(descriptor.DescriptorHash, record.DescriptorHash, StringComparison.Ordinal))
        {
            throw new DatabaseValidationException(
                "The stored descriptor hash does not match the query descriptor.",
                DatabaseErrorCodes.QueryInvalid);
        }
    }

    private static void InsertVersion(
        SqliteConnection connection,
        SqliteTransaction transaction,
        DatabaseQueryVersionRecord record)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO database_saved_query_versions (
                organization_id, query_id, version, status, connection_id, project_id,
                descriptor_hash, sql_text, parameters_json, columns_json,
                allowed_uses_json, default_row_limit, max_row_limit, timeout_seconds,
                created_by, created_at, published_at, archived_at)
            VALUES (
                $organization, $query, $version, $status, $connection, $project,
                $hash, $sql, $parameters, $columns, $uses, $defaultRows, $maxRows,
                $timeout, $createdBy, $createdAt, $publishedAt, $archivedAt);
            """;
        Add(command, "$organization", record.OrganizationId);
        Add(command, "$query", record.QueryId);
        Add(command, "$version", record.Version);
        Add(command, "$status", record.Status);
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
        Add(command, "$createdBy", record.CreatedBy);
        Add(command, "$createdAt", Timestamp(record.CreatedAt));
        Add(command, "$publishedAt", record.PublishedAt is null ? null : Timestamp(record.PublishedAt.Value));
        Add(command, "$archivedAt", record.ArchivedAt is null ? null : Timestamp(record.ArchivedAt.Value));
        command.ExecuteNonQuery();
    }

    private static void TouchQuery(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string organizationId,
        string queryId,
        int expectedRowVersion,
        DateTimeOffset updatedAt)
    {
        using var touch = connection.CreateCommand();
        touch.Transaction = transaction;
        touch.CommandText = """
            UPDATE database_saved_queries
            SET row_version = $rowVersion, updated_at = $updatedAt
            WHERE organization_id = $organization AND query_id = $query
              AND row_version = $expected AND status <> 'deleted';
            """;
        Add(touch, "$rowVersion", expectedRowVersion + 1);
        Add(touch, "$updatedAt", Timestamp(updatedAt.ToUniversalTime()));
        Add(touch, "$organization", organizationId);
        Add(touch, "$query", queryId);
        Add(touch, "$expected", expectedRowVersion);
        if (touch.ExecuteNonQuery() == 0)
        {
            throw new DatabasePreconditionFailedException("The saved query changed since it was read.");
        }
    }

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        using var pragma = connection.CreateCommand();
        pragma.CommandText = "PRAGMA busy_timeout = 5000;";
        pragma.ExecuteNonQuery();
        return connection;
    }

    private static HashSet<int> AppliedVersions(
        SqliteConnection connection,
        SqliteTransaction transaction)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT version FROM schema_migrations;";
        using var reader = command.ExecuteReader();
        var versions = new HashSet<int>();
        while (reader.Read())
        {
            versions.Add(reader.GetInt32(0));
        }

        return versions;
    }

    private static DatabaseConnectionRecord? ReadConnection(
        SqliteConnection connection,
        string organizationId,
        string connectionId,
        SqliteTransaction? transaction = null)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText =
            $"SELECT {ConnectionColumns} FROM database_connections "
            + "WHERE organization_id = $organization AND connection_id = $connection;";
        Add(command, "$organization", organizationId);
        Add(command, "$connection", connectionId);
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadConnection(reader) : null;
    }

    private static DatabaseConnectionRecord? ReadConnection(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string organizationId,
        string connectionId) =>
        ReadConnection(connection, organizationId, connectionId, transaction);

    private static DatabaseConnectionRecord ReadConnection(SqliteDataReader reader) =>
        new(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetString(3),
            reader.GetString(4),
            reader.GetString(5),
            reader.IsDBNull(6) ? null : reader.GetString(6),
            reader.GetInt32(7),
            reader.IsDBNull(8) ? null : ParseTimestamp(reader.GetString(8)),
            ParseTimestamp(reader.GetString(9)),
            ParseTimestamp(reader.GetString(10)),
            reader.IsDBNull(11) ? null : ParseTimestamp(reader.GetString(11)));

    private static DatabaseSavedQueryRecord? ReadQuery(
        SqliteConnection connection,
        string organizationId,
        string queryId,
        SqliteTransaction? transaction = null)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText =
            $"SELECT {QueryColumns} FROM database_saved_queries "
            + "WHERE organization_id = $organization AND query_id = $query;";
        Add(command, "$organization", organizationId);
        Add(command, "$query", queryId);
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadQuery(reader) : null;
    }

    private static DatabaseSavedQueryRecord? ReadQuery(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string organizationId,
        string queryId) =>
        ReadQuery(connection, organizationId, queryId, transaction);

    private static DatabaseSavedQueryRecord ReadQuery(SqliteDataReader reader) =>
        new(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetString(3),
            reader.GetString(4),
            reader.IsDBNull(5) ? null : reader.GetInt32(5),
            reader.IsDBNull(6) ? null : reader.GetString(6),
            reader.GetInt32(7),
            ParseTimestamp(reader.GetString(8)),
            ParseTimestamp(reader.GetString(9)),
            reader.IsDBNull(10) ? null : ParseTimestamp(reader.GetString(10)));

    private static DatabaseQueryVersionRecord? ReadVersion(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId,
        string queryId,
        int version)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText =
            $"SELECT {VersionColumns} FROM database_saved_query_versions "
            + "WHERE organization_id = $organization AND query_id = $query AND version = $version;";
        Add(command, "$organization", organizationId);
        Add(command, "$query", queryId);
        Add(command, "$version", version);
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadVersion(reader) : null;
    }

    private static DatabaseQueryVersionRecord ReadVersion(SqliteDataReader reader) =>
        new(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetInt32(2),
            reader.GetString(3),
            reader.GetString(4),
            reader.IsDBNull(5) ? null : reader.GetString(5),
            reader.GetString(6),
            reader.GetString(7),
            reader.GetString(8),
            reader.GetString(9),
            reader.GetString(10),
            reader.GetInt32(11),
            reader.GetInt32(12),
            reader.GetInt32(13),
            reader.IsDBNull(14) ? null : reader.GetString(14),
            ParseTimestamp(reader.GetString(15)),
            reader.IsDBNull(16) ? null : ParseTimestamp(reader.GetString(16)),
            reader.IsDBNull(17) ? null : ParseTimestamp(reader.GetString(17)));

    private static string NormalizeConnectionConfig(string engine, string configJson)
    {
        try
        {
            using var document = JsonDocument.Parse(configJson);
            var config = DatabaseConnectionConfig.FromJson(document.RootElement, engine);
            return config.CanonicalJson;
        }
        catch (JsonException)
        {
            throw new DatabaseValidationException("config must be a JSON object.");
        }
    }

    private static string? NormalizeSecretReference(
        string engine,
        string? secretReference,
        string organizationId,
        string connectionId)
    {
        if (engine == DatabaseEngines.Sqlite)
        {
            if (!string.IsNullOrEmpty(secretReference))
            {
                throw new DatabaseValidationException("SQLite connections do not use a vault secret.");
            }

            return null;
        }

        var expected = DatabaseSecretReferences.For(organizationId, connectionId);
        if (!string.Equals(secretReference, expected, StringComparison.Ordinal))
        {
            throw new DatabaseValidationException(
                "secretReference must be the canonical vault://databases reference for this connection.");
        }

        return expected;
    }

    private static bool TargetChanged(DatabaseConnectionConfig current, DatabaseConnectionConfig updated)
    {
        if (current.IsSqlite)
        {
            return !string.Equals(current.TargetId, updated.TargetId, StringComparison.Ordinal)
                || !string.Equals(current.File, updated.File, StringComparison.Ordinal);
        }

        return !string.Equals(current.Host, updated.Host, StringComparison.Ordinal)
            || current.Port != updated.Port
            || !string.Equals(current.Database, updated.Database, StringComparison.Ordinal)
            || !string.Equals(current.Username, updated.Username, StringComparison.Ordinal)
            || !string.Equals(current.TlsServerName, updated.TlsServerName, StringComparison.Ordinal);
    }

    private static JsonElement ParseJsonElement(string json, string field)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.Clone();
        }
        catch (JsonException)
        {
            throw new DatabaseValidationException($"{field} must be valid JSON.");
        }
    }

    private static int EncodingByteCount(string value) =>
        System.Text.Encoding.UTF8.GetByteCount(value);

    private static string RequireOrganization(string? organizationId)
    {
        if (!DatabaseIds.IsSafeOrganizationId(organizationId))
        {
            throw new DatabaseValidationException("organizationId must be a bounded safe identifier.");
        }

        return organizationId!;
    }

    private static string RequireSafeId(string? value, string parameter)
    {
        if (!DatabaseIds.IsSafeId(value))
        {
            throw new DatabaseValidationException($"{parameter} must be a bounded safe identifier.");
        }

        return value!;
    }

    private static string RequireName(string? value)
    {
        var name = (value ?? string.Empty).Trim();
        if (name.Length is 0 or > DatabaseLimits.MaxNameLength || name.Any(char.IsControl))
        {
            throw new DatabaseValidationException("name must be 1 to 120 printable characters.");
        }

        return name;
    }

    private static string? NormalizeProjectId(string? projectId)
    {
        if (projectId is null)
        {
            return null;
        }

        return RequireSafeId(projectId, "projectId");
    }

    private static string NormalizeEngine(string? value)
    {
        var engine = (value ?? string.Empty).Trim().ToLowerInvariant();
        if (!DatabaseEngines.IsValid(engine))
        {
            throw new DatabaseValidationException(
                "engine must be sqlite, postgresql or sqlserver.",
                DatabaseErrorCodes.UnsupportedEngine);
        }

        return engine;
    }

    private static string NormalizeConnectionStatus(string? value)
    {
        var status = (value ?? DatabaseConnectionStatuses.Active).Trim().ToLowerInvariant();
        if (!DatabaseConnectionStatuses.IsManageable(status))
        {
            throw new DatabaseValidationException("status must be active or disabled.");
        }

        return status;
    }

    private static string RequireIdempotencyKey(string? key)
    {
        if (string.IsNullOrWhiteSpace(key)
            || key.Length > DatabaseLimits.MaxIdempotencyKeyLength
            || key.Any(char.IsControl))
        {
            throw new DatabaseValidationException("Idempotency-Key is invalid.");
        }

        return key;
    }

    private static void Add(SqliteCommand command, string name, object? value) =>
        command.Parameters.AddWithValue(name, value ?? DBNull.Value);

    private static string Timestamp(DateTimeOffset value) =>
        value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    private static DateTimeOffset ParseTimestamp(string value) =>
        DateTimeOffset.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);

    private static bool IsUniqueViolation(SqliteException exception) =>
        exception.SqliteErrorCode == 19
        && exception.Message.Contains("UNIQUE", StringComparison.OrdinalIgnoreCase);

    private static void RestrictFile(string path)
    {
        try
        {
            if (!OperatingSystem.IsWindows() && File.Exists(path))
            {
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }
        }
        catch (Exception)
        {
            // The host also restricts the data directory; restriction is best effort here.
        }
    }
}
