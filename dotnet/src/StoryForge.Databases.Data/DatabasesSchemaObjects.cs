using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using StoryForge.Data;

namespace StoryForge.Databases.Data;

/// <summary>
/// Expected schema objects for databases.db. Shared by legacy baseline validation,
/// current-schema compatibility checks and rollback-only trigger restoration.
/// </summary>
internal static class DatabasesSchemaObjects
{
    internal static readonly Dictionary<string, string[]> RequiredColumns = new(StringComparer.Ordinal)
    {
        ["schema_migrations"] = ["version", "name", "applied_at"],
        ["database_connections"] =
        [
            "organization_id", "connection_id", "name", "engine", "status",
            "config_json", "secret_reference", "version", "verified_at",
            "created_at", "updated_at", "deleted_at",
        ],
        ["database_saved_queries"] =
        [
            "organization_id", "query_id", "name", "connection_id", "status",
            "published_version", "project_id", "row_version", "created_at",
            "updated_at", "deleted_at",
        ],
        ["database_saved_query_versions"] =
        [
            "organization_id", "query_id", "version", "status", "connection_id",
            "project_id", "descriptor_hash", "sql_text", "parameters_json",
            "columns_json", "allowed_uses_json", "default_row_limit",
            "max_row_limit", "timeout_seconds", "created_by", "created_at",
            "published_at", "archived_at",
        ],
        ["database_idempotency_keys"] =
        [
            "organization_id", "idempotency_key", "request_fingerprint",
            "response_status", "response_content_type", "response_location",
            "response_body", "resource_id", "created_at",
        ],
    };

    internal static readonly Dictionary<string, string[]> RequiredTableFragments = new(StringComparer.Ordinal)
    {
        ["schema_migrations"] =
        [
            "version INTEGER PRIMARY KEY",
            "name TEXT NOT NULL",
            "applied_at TEXT NOT NULL",
        ],
        ["database_connections"] =
        [
            "length(organization_id) BETWEEN 1 AND 128",
            "length(connection_id) BETWEEN 1 AND 128",
            "length(name) BETWEEN 1 AND 120",
            "engine IN ('sqlite', 'postgresql', 'sqlserver')",
            "status IN ('active', 'disabled', 'deleted')",
            "length(CAST(config_json AS BLOB)) <= 8192",
            "(engine = 'sqlite' AND secret_reference IS NULL)",
            "secret_reference LIKE 'vault://databases/%'",
            "PRIMARY KEY (organization_id, connection_id)",
            "(status = 'deleted' AND deleted_at IS NOT NULL)",
            "(status <> 'deleted' AND deleted_at IS NULL)",
        ],
        ["database_saved_queries"] =
        [
            "PRIMARY KEY (organization_id, query_id)",
            "status IN ('draft', 'active', 'archived', 'deleted')",
            "published_version IS NULL OR published_version > 0",
            "row_version INTEGER NOT NULL CHECK (row_version > 0)",
            "(status = 'deleted' AND deleted_at IS NOT NULL)",
            "(status <> 'deleted' AND deleted_at IS NULL)",
        ],
        ["database_saved_query_versions"] =
        [
            "PRIMARY KEY (organization_id, query_id, version)",
            "status IN ('draft', 'published', 'archived')",
            "length(descriptor_hash) = 64",
            "descriptor_hash NOT GLOB '*[^0-9a-f]*'",
            "length(CAST(sql_text AS BLOB)) <= 16384",
            "length(parameters_json) <= 16384",
            "length(columns_json) <= 16384",
            "length(allowed_uses_json) <= 256",
            "default_row_limit BETWEEN 1 AND 1000",
            "max_row_limit BETWEEN 1 AND 5000",
            "max_row_limit >= default_row_limit",
            "timeout_seconds BETWEEN 1 AND 30",
            "(status = 'draft' AND published_at IS NULL AND archived_at IS NULL)",
            "(status = 'published' AND published_at IS NOT NULL AND archived_at IS NULL)",
            "(status = 'archived' AND published_at IS NOT NULL AND archived_at IS NOT NULL)",
        ],
        ["database_idempotency_keys"] =
        [
            "PRIMARY KEY (organization_id, idempotency_key)",
            "length(idempotency_key) BETWEEN 1 AND 128",
            "length(request_fingerprint) = 64",
            "response_status BETWEEN 100 AND 599",
        ],
    };

    internal static readonly Dictionary<string, string[]> RequiredIndexes = new(StringComparer.Ordinal)
    {
        ["database_connections_org_name"] =
        [
            "ON database_connections (organization_id, name COLLATE NOCASE)",
            "WHERE status <> 'deleted'",
        ],
        ["database_connections_org_status"] =
        [
            "ON database_connections (organization_id, status, created_at, connection_id)",
        ],
        ["database_saved_queries_org_name"] =
        [
            "ON database_saved_queries (organization_id, name COLLATE NOCASE)",
            "WHERE status <> 'deleted'",
        ],
        ["database_saved_queries_org_status"] =
        [
            "ON database_saved_queries (organization_id, status, updated_at, query_id)",
        ],
        ["database_saved_queries_connection"] =
        [
            "ON database_saved_queries (organization_id, connection_id)",
        ],
        ["database_saved_query_versions_query"] =
        [
            "ON database_saved_query_versions (organization_id, query_id, version)",
        ],
        ["database_saved_query_versions_connection"] =
        [
            "ON database_saved_query_versions (organization_id, connection_id)",
        ],
        ["database_idempotency_keys_created"] =
        [
            "ON database_idempotency_keys (created_at)",
        ],
    };

    internal const string PublishedImmutableTriggerSql = """
        CREATE TRIGGER IF NOT EXISTS database_saved_query_versions_published_immutable
        BEFORE UPDATE ON database_saved_query_versions
        WHEN OLD.status = 'published' AND (
            NEW.organization_id IS NOT OLD.organization_id
            OR NEW.query_id IS NOT OLD.query_id
            OR NEW.version IS NOT OLD.version
            OR NEW.connection_id IS NOT OLD.connection_id
            OR NEW.project_id IS NOT OLD.project_id
            OR NEW.descriptor_hash IS NOT OLD.descriptor_hash
            OR NEW.sql_text IS NOT OLD.sql_text
            OR NEW.parameters_json IS NOT OLD.parameters_json
            OR NEW.columns_json IS NOT OLD.columns_json
            OR NEW.allowed_uses_json IS NOT OLD.allowed_uses_json
            OR NEW.default_row_limit IS NOT OLD.default_row_limit
            OR NEW.max_row_limit IS NOT OLD.max_row_limit
            OR NEW.timeout_seconds IS NOT OLD.timeout_seconds
            OR NEW.created_by IS NOT OLD.created_by
            OR NEW.created_at IS NOT OLD.created_at
            OR NEW.published_at IS NOT OLD.published_at
            OR NEW.status NOT IN ('published', 'archived')
            OR (NEW.status = 'published' AND NEW.archived_at IS NOT NULL)
            OR (NEW.status = 'archived' AND NEW.archived_at IS NULL)
        )
        BEGIN
            SELECT RAISE(ABORT, 'published query version is immutable');
        END
        """;

    internal const string ArchivedImmutableTriggerSql = """
        CREATE TRIGGER IF NOT EXISTS database_saved_query_versions_archived_immutable
        BEFORE UPDATE ON database_saved_query_versions
        WHEN OLD.status = 'archived'
        BEGIN
            SELECT RAISE(ABORT, 'archived query version is immutable');
        END
        """;

    internal const string PublishedDeleteTriggerSql = """
        CREATE TRIGGER IF NOT EXISTS database_saved_query_versions_published_delete
        BEFORE DELETE ON database_saved_query_versions
        WHEN OLD.status IN ('published', 'archived')
            AND EXISTS (
                SELECT 1 FROM database_saved_queries q
                WHERE q.organization_id = OLD.organization_id
                  AND q.query_id = OLD.query_id
                  AND q.status <> 'deleted')
        BEGIN
            SELECT RAISE(ABORT, 'published query version cannot be deleted');
        END
        """;

    internal const string PublishedRetargetTriggerSql = """
        CREATE TRIGGER IF NOT EXISTS database_saved_queries_published_retarget
        BEFORE UPDATE ON database_saved_queries
        WHEN OLD.published_version IS NOT NULL AND (
            NEW.organization_id IS NOT OLD.organization_id
            OR NEW.query_id IS NOT OLD.query_id
            OR NEW.connection_id IS NOT OLD.connection_id
            OR NEW.project_id IS NOT OLD.project_id)
        BEGIN
            SELECT RAISE(ABORT, 'published query parent cannot be retargeted');
        END
        """;

    internal static readonly Dictionary<string, string> RequiredTriggers = new(StringComparer.Ordinal)
    {
        ["database_saved_query_versions_published_immutable"] = PublishedImmutableTriggerSql,
        ["database_saved_query_versions_archived_immutable"] = ArchivedImmutableTriggerSql,
        ["database_saved_query_versions_published_delete"] = PublishedDeleteTriggerSql,
        ["database_saved_queries_published_retarget"] = PublishedRetargetTriggerSql,
    };

    internal static async Task<StoryForgeLegacyBaselineCheck> ValidateAsync(
        SqliteConnection connection,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            foreach (var (table, columns) in RequiredColumns)
            {
                if (!await ExistsAsync(connection, "table", table, cancellationToken).ConfigureAwait(false))
                {
                    return StoryForgeLegacyBaselineCheck.Fail(
                        $"A required table is missing: {table}.");
                }

                var actualColumns = new HashSet<string>(StringComparer.Ordinal);
                using (var command = connection.CreateCommand())
                {
                    command.CommandText = $"PRAGMA table_info(\"{table}\");";
                    using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                    while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                    {
                        actualColumns.Add(reader.GetString(1));
                    }
                }

                foreach (var column in columns)
                {
                    if (!actualColumns.Contains(column))
                    {
                        return StoryForgeLegacyBaselineCheck.Fail(
                            $"A required column is missing: {table}.{column}.");
                    }
                }

                var tableSql = await ReadSqlAsync(connection, "table", table, cancellationToken)
                    .ConfigureAwait(false);
                if (tableSql is null
                    || !ContainsFragments(tableSql, RequiredTableFragments[table]))
                {
                    return StoryForgeLegacyBaselineCheck.Fail(
                        $"A required table constraint is missing or changed: {table}.");
                }
            }

            foreach (var (index, fragments) in RequiredIndexes)
            {
                var sql = await ReadSqlAsync(connection, "index", index, cancellationToken)
                    .ConfigureAwait(false);
                if (sql is null || !ContainsFragments(sql, fragments))
                {
                    return StoryForgeLegacyBaselineCheck.Fail(
                        $"A required index is missing or changed: {index}.");
                }
            }

            foreach (var (trigger, expectedSql) in RequiredTriggers)
            {
                var actualSql = await ReadSqlAsync(connection, "trigger", trigger, cancellationToken)
                    .ConfigureAwait(false);
                if (actualSql is null
                    || !string.Equals(
                        Normalize(actualSql),
                        NormalizeTriggerForComparison(expectedSql),
                        StringComparison.OrdinalIgnoreCase))
                {
                    return StoryForgeLegacyBaselineCheck.Fail(
                        $"A required trigger is missing or changed: {trigger}.");
                }
            }

            return StoryForgeLegacyBaselineCheck.Pass();
        }
        catch (SqliteException)
        {
            return StoryForgeLegacyBaselineCheck.Fail("The database schema could not be read.");
        }
    }

    private static bool ContainsFragments(string sql, IEnumerable<string> fragments)
    {
        var normalized = Normalize(sql);
        return fragments.All(fragment => normalized.Contains(Normalize(fragment), StringComparison.OrdinalIgnoreCase));
    }

    private static string Normalize(string sql) =>
        Regex.Replace(sql, @"\s+", " ").Trim();

    private static string NormalizeTriggerForComparison(string sql) =>
        Normalize(sql).Replace("CREATE TRIGGER IF NOT EXISTS ", "CREATE TRIGGER ", StringComparison.OrdinalIgnoreCase);

    private static async Task<bool> ExistsAsync(
        SqliteConnection connection,
        string type,
        string name,
        CancellationToken cancellationToken)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = $type AND name = $name;";
        command.Parameters.AddWithValue("$type", type);
        command.Parameters.AddWithValue("$name", name);
        var count = Convert.ToInt64(
            await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false),
            CultureInfo.InvariantCulture);
        return count > 0;
    }

    private static async Task<string?> ReadSqlAsync(
        SqliteConnection connection,
        string type,
        string name,
        CancellationToken cancellationToken)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT sql FROM sqlite_master WHERE type = $type AND name = $name;";
        command.Parameters.AddWithValue("$type", type);
        command.Parameters.AddWithValue("$name", name);
        return (await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))?.ToString();
    }
}
