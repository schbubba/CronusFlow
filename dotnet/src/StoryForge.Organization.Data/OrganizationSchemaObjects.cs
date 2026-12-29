using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using StoryForge.Data;

namespace StoryForge.Organization.Data;

/// <summary>Reviewed current-schema validation for organization.db.</summary>
internal static class OrganizationSchemaObjects
{
    internal static readonly Dictionary<string, string[]> RequiredColumns = new(StringComparer.Ordinal)
    {
        ["organizations"] =
        [
            "organization_id",
            "display_name",
            "legal_name",
            "description",
            "organization_kind",
            "status",
            "timezone",
            "default_locale",
            "created_at",
            "updated_at",
            "row_version",
        ],
        ["organization_sync_outbox"] =
        [
            "sequence",
            "outbox_id",
            "organization_id",
            "direction",
            "event_type",
            "state",
            "attempts",
            "last_error",
            "occurred_at",
            "created_at",
            "processed_at",
        ],
    };

    internal static readonly Dictionary<string, string[]> RequiredTableFragments =
        new(StringComparer.Ordinal)
        {
            ["organizations"] =
            [
                "PRIMARY KEY (organization_id)",
                "length(organization_id) BETWEEN 1 AND 128",
                "length(trim(display_name)) BETWEEN 1 AND 200",
                "legal_name IS NULL OR length(legal_name) BETWEEN 1 AND 300",
                "description IS NULL OR length(description) BETWEEN 1 AND 2000",
                "organization_kind IS NULL OR organization_kind IN ('company', 'department_of_group', 'nonprofit', 'sole_trader', 'other')",
                "status IN ('active', 'disabled', 'removed')",
                "timezone IS NULL OR length(timezone) BETWEEN 1 AND 64",
                "default_locale IS NULL OR length(default_locale) BETWEEN 2 AND 16",
                "row_version INTEGER NOT NULL DEFAULT 1 CHECK (row_version > 0)",
                "updated_at >= created_at",
            ],
            ["organization_sync_outbox"] =
            [
                "sequence INTEGER PRIMARY KEY AUTOINCREMENT",
                "outbox_id TEXT NOT NULL UNIQUE CHECK (length(outbox_id) BETWEEN 1 AND 128)",
                "organization_id TEXT NOT NULL CHECK (length(organization_id) BETWEEN 1 AND 128)",
                "direction IN ('security_to_organization', 'organization_to_security')",
                "(direction = 'security_to_organization' AND event_type IN ('profile', 'status', 'deleted')) OR (direction = 'organization_to_security' AND event_type = 'profile')",
                "state IN ('pending', 'processed')",
                "attempts INTEGER NOT NULL DEFAULT 0 CHECK (attempts >= 0)",
                "last_error IS NULL OR length(last_error) BETWEEN 1 AND 500",
            ],
        };

    internal static readonly Dictionary<string, string[]> RequiredIndexes = new(StringComparer.Ordinal)
    {
        ["organizations_status"] = ["ON organizations (status)"],
        ["organization_sync_outbox_pending"] =
            ["ON organization_sync_outbox (state, sequence)"],
        ["organization_sync_outbox_org"] =
            ["ON organization_sync_outbox (organization_id, state)"],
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
        return fragments.All(fragment =>
            normalized.Contains(Normalize(fragment), StringComparison.OrdinalIgnoreCase));
    }

    private static string Normalize(string sql)
    {
        var collapsed = Regex.Replace(sql, @"\s+", " ").Trim();
        collapsed = Regex.Replace(collapsed, @"\(\s+", "(");
        return Regex.Replace(collapsed, @"\s+\)", ")");
    }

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
