using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace StoryForge.Databases;

public sealed partial class DatabasesStore
{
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
