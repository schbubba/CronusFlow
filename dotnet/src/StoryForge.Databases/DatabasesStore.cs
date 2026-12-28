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
}
