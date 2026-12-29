using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using StoryForge.Data;

namespace StoryForge.Calendar.Data;

internal static class CalendarSchemaObjects
{
    internal const string ExpectedSchemaSha256 =
        "fa43934cd7b71793426c29057856a2ac9d3bfeaadaad90a2d8d7c0179e41dc19";

    internal static readonly Dictionary<int, string> ExpectedSchemaSha256ByVersion = new()
    {
        [1] = "f37071dfd51b741bc22f3cb2e3435b4b8dd04a7405a7fe8f4bc0c5846e99e1d5",
        [2] = "2ed38425f98123e4fbbaaf41178d1eb216f6349f02e0174ee39af5792154fa00",
        [3] = "fa43934cd7b71793426c29057856a2ac9d3bfeaadaad90a2d8d7c0179e41dc19",
    };

    internal static readonly Dictionary<string, string[]> RequiredColumns = new(StringComparer.Ordinal)
    {
        ["schema_migrations"] = ["version", "name", "applied_at"],
        ["platform_calendars"] =
        [
            "calendar_id", "organization_id", "scope", "owner_user_id", "project_id",
            "name", "description", "time_zone", "status", "version", "created_at", "updated_at",
        ],
        ["platform_events"] =
        [
            "event_id", "calendar_id", "organization_id", "organizer_user_id", "title",
            "description", "location", "meeting_url", "visibility", "status", "all_day",
            "start_at", "end_at", "start_date", "end_date_exclusive", "time_zone",
            "recurrence_frequency", "recurrence_interval", "recurrence_by_day_json",
            "recurrence_count", "recurrence_until_kind", "recurrence_until_value", "sequence",
            "version", "created_at", "updated_at", "cancelled_at",
        ],
        ["platform_event_occurrences"] =
        [
            "occurrence_id", "event_id", "organization_id", "occurrence_key", "action",
            "replacement_all_day", "replacement_start_at", "replacement_end_at",
            "replacement_start_date", "replacement_end_date_exclusive", "replacement_title",
            "replacement_description", "replacement_location", "replacement_meeting_url",
            "replacement_reminders_json", "version", "created_at", "updated_at",
        ],
        ["platform_event_participants"] =
        [
            "event_id", "organization_id", "user_id", "role", "response", "created_at", "updated_at",
        ],
        ["platform_event_reminders"] =
        [
            "event_id", "organization_id", "minutes_before_start", "display_method", "created_at",
        ],
        ["platform_feeds"] =
        [
            "feed_id", "organization_id", "calendar_id", "scope", "publisher_user_id",
            "field_selection_json", "token_selector", "token_hash", "token_version", "status",
            "created_at", "rotated_at", "revoked_at", "updated_at", "version",
        ],
        ["platform_connections"] =
        [
            "connection_id", "organization_id", "owner_user_id", "owner_type", "provider",
            "status", "secret_reference", "granted_scopes_json", "account_label", "version",
            "created_at", "updated_at", "revoked_at",
        ],
        ["platform_sync_bindings"] =
        [
            "binding_id", "organization_id", "connection_id", "calendar_id", "direction",
            "status", "external_calendar_id", "sync_token", "channel_metadata_json",
            "last_success_at", "last_error_code", "version", "created_at", "updated_at",
        ],
        ["platform_sync_mappings"] =
        [
            "mapping_id", "organization_id", "binding_id", "event_id", "external_calendar_id",
            "external_event_id", "ical_uid", "external_etag", "external_updated_at",
            "last_synced_local_version", "last_synced_hash", "local_tombstone_at",
            "external_tombstone_at", "created_at", "updated_at",
        ],
        ["platform_sync_conflicts"] =
        [
            "conflict_id", "organization_id", "connection_id", "binding_id", "event_id",
            "fields_json", "local_version", "local_hash", "external_etag", "external_hash",
            "state", "version", "created_at", "updated_at", "resolved_at",
        ],
        ["platform_sync_outbox"] =
        [
            "outbox_id", "organization_id", "connection_id", "binding_id", "event_id",
            "event_version", "operation", "idempotency_key", "status", "attempts",
            "lease_owner", "lease_expires_at", "next_attempt_at", "last_error_code",
            "external_event_id", "created_at", "updated_at", "completed_at",
        ],
    };

    internal static readonly Dictionary<string, int> TableVersions = new(StringComparer.Ordinal)
    {
        ["schema_migrations"] = 1,
        ["platform_calendars"] = 1,
        ["platform_events"] = 1,
        ["platform_event_occurrences"] = 1,
        ["platform_event_participants"] = 1,
        ["platform_event_reminders"] = 1,
        ["platform_feeds"] = 2,
        ["platform_connections"] = 2,
        ["platform_sync_bindings"] = 2,
        ["platform_sync_mappings"] = 3,
        ["platform_sync_conflicts"] = 3,
        ["platform_sync_outbox"] = 3,
    };

    internal static readonly Dictionary<string, (int Version, string[] Fragments)> RequiredIndexes =
        new(StringComparer.Ordinal)
        {
            ["platform_calendars_org_scope_status"] = (1, ["platform_calendars (organization_id, scope, status, calendar_id)"]),
            ["platform_events_org_calendar_start_end"] = (1, ["platform_events (organization_id, calendar_id, start_at, end_at)"]),
            ["platform_events_org_calendar_all_day"] = (1, ["platform_events ( organization_id, calendar_id, start_date, end_date_exclusive)"]),
            ["platform_events_cancelled_retention"] = (1, ["platform_events (status, cancelled_at, organization_id, event_id)"]),
            ["platform_events_org_calendar_status"] = (1, ["platform_events (organization_id, calendar_id, status, event_id)"]),
            ["platform_event_occurrences_event"] = (1, ["platform_event_occurrences (event_id, occurrence_key)"]),
            ["platform_event_occurrences_org"] = (1, ["platform_event_occurrences (organization_id, event_id)"]),
            ["platform_event_participants_org"] = (1, ["platform_event_participants (organization_id, event_id, user_id)"]),
            ["platform_event_reminders_org"] = (1, ["platform_event_reminders (organization_id, event_id)"]),
            ["platform_feeds_token_selector"] = (2, ["UNIQUE", "platform_feeds (token_selector)"]),
            ["platform_feeds_org_calendar_status"] = (2, ["platform_feeds (organization_id, calendar_id, status, feed_id)"]),
            ["platform_feeds_revoked_retention"] = (2, ["platform_feeds (status, revoked_at, organization_id, feed_id)"]),
            ["platform_connections_org_status"] = (2, ["platform_connections (organization_id, status, connection_id)"]),
            ["platform_sync_bindings_connection_calendar"] = (2, ["UNIQUE", "platform_sync_bindings (connection_id, calendar_id)"]),
            ["platform_sync_bindings_org_calendar"] = (2, ["platform_sync_bindings (organization_id, calendar_id, status, binding_id)"]),
            ["platform_sync_bindings_org_connection"] = (2, ["platform_sync_bindings (organization_id, connection_id, status, binding_id)"]),
            ["platform_sync_mappings_binding_event"] = (3, ["UNIQUE", "platform_sync_mappings (binding_id, event_id)"]),
            ["platform_sync_mappings_org_event"] = (3, ["platform_sync_mappings (organization_id, event_id, binding_id)"]),
            ["platform_sync_mappings_tombstones"] = (3, ["platform_sync_mappings ( local_tombstone_at, external_tombstone_at, organization_id, mapping_id)"]),
            ["platform_sync_conflicts_org_state"] = (3, ["platform_sync_conflicts (organization_id, state, created_at, conflict_id)"]),
            ["platform_sync_conflicts_retention"] = (3, ["platform_sync_conflicts (state, resolved_at, organization_id, conflict_id)"]),
            ["platform_sync_outbox_due"] = (3, ["platform_sync_outbox (status, next_attempt_at, created_at)"]),
            ["platform_sync_outbox_binding_event"] = (3, ["platform_sync_outbox ( organization_id, binding_id, event_id, created_at, outbox_id)"]),
            ["platform_sync_outbox_org_status"] = (3, ["platform_sync_outbox (organization_id, status, updated_at, outbox_id)"]),
        };

    internal static readonly Dictionary<string, string[]> RequiredTableFragments = new(StringComparer.Ordinal)
    {
        ["schema_migrations"] =
        [
            "version INTEGER PRIMARY KEY", "name TEXT NOT NULL", "applied_at TEXT NOT NULL",
        ],
        ["platform_calendars"] =
        [
            "PRIMARY KEY", "scope IN ('personal', 'organization', 'project')",
            "(scope = 'personal' AND owner_user_id IS NOT NULL AND project_id IS NULL)",
            "(scope = 'organization' AND owner_user_id IS NULL AND project_id IS NULL)",
            "(scope = 'project' AND owner_user_id IS NULL AND project_id IS NOT NULL)",
        ],
        ["platform_events"] =
        [
            "(all_day = 1 AND start_at IS NULL AND end_at IS NULL",
            "(all_day = 0 AND start_at IS NOT NULL AND end_at IS NOT NULL",
            "(status = 'cancelled' AND cancelled_at IS NOT NULL)",
            "(recurrence_frequency IS NULL",
        ],
        ["platform_event_occurrences"] =
        [
            "UNIQUE (event_id, occurrence_key)",
            "(action = 'cancelled'",
            "(action = 'modified'",
        ],
        ["platform_event_participants"] = ["PRIMARY KEY (event_id, user_id)", "role IN ('organizer', 'attendee')"],
        ["platform_event_reminders"] = ["PRIMARY KEY (event_id, minutes_before_start)", "display_method = 'display'"],
        ["platform_feeds"] =
        [
            "(status = 'revoked' AND revoked_at IS NOT NULL)",
            "(status = 'active' AND revoked_at IS NULL)",
        ],
        ["platform_connections"] =
        [
            "provider = 'google'", "secret_reference LIKE 'vault://%'",
            "(status IN ('connected', 'needs_reauth') AND secret_reference IS NOT NULL)",
            "(status = 'revoked' AND revoked_at IS NOT NULL)",
        ],
        ["platform_sync_bindings"] = ["direction IN ('outbound', 'two_way')", "status IN ('active', 'paused', 'disabled')"],
        ["platform_sync_mappings"] = ["last_synced_local_version >= 0"],
        ["platform_sync_conflicts"] =
        [
            "(state = 'open' AND resolved_at IS NULL)",
            "(state IN ('resolved_local', 'resolved_external')",
        ],
        ["platform_sync_outbox"] =
        [
            "UNIQUE (binding_id, idempotency_key)",
            "(status = 'dispatching'",
            "(status IN ('succeeded', 'failed') AND completed_at IS NOT NULL)",
        ],
    };

    internal static async Task<StoryForgeLegacyBaselineCheck> ValidateAsync(
        SqliteConnection connection,
        int schemaVersion,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        cancellationToken.ThrowIfCancellationRequested();
        if (schemaVersion is < 1 or > 3)
        {
            return StoryForgeLegacyBaselineCheck.Fail("The schema version is not supported.");
        }

        try
        {
            var expectedTables = TableVersions
                .Where(item => item.Value <= schemaVersion)
                .Select(item => item.Key)
                .OrderBy(item => item, StringComparer.Ordinal)
                .ToArray();
            var actualTables = new List<string>();
            using (var command = connection.CreateCommand())
            {
                command.CommandText =
                    "SELECT name FROM sqlite_master WHERE type = 'table' "
                    + "AND name NOT LIKE 'sqlite_%' AND name <> '__EFMigrationsHistory' ORDER BY name;";
                using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    actualTables.Add(reader.GetString(0));
                }
            }

            if (!actualTables.SequenceEqual(expectedTables, StringComparer.Ordinal))
            {
                return StoryForgeLegacyBaselineCheck.Fail(
                    "The schema table set does not match the approved baseline.");
            }

            foreach (var table in expectedTables)
            {
                var columns = await ReadColumnsAsync(connection, table, cancellationToken).ConfigureAwait(false);
                if (!columns.SequenceEqual(RequiredColumns[table], StringComparer.Ordinal))
                {
                    return StoryForgeLegacyBaselineCheck.Fail(
                        $"The table columns are missing or changed: {table}.");
                }

                var tableSql = await ReadSqlAsync(connection, "table", table, cancellationToken).ConfigureAwait(false);
                if (tableSql is null || !ContainsFragments(tableSql, RequiredTableFragments[table]))
                {
                    return StoryForgeLegacyBaselineCheck.Fail(
                        $"A required table constraint is missing or changed: {table}.");
                }
            }

            foreach (var (index, (version, fragments)) in RequiredIndexes
                .Where(item => item.Value.Version <= schemaVersion))
            {
                var sql = await ReadSqlAsync(connection, "index", index, cancellationToken).ConfigureAwait(false);
                if (sql is null || !ContainsFragments(sql, fragments))
                {
                    return StoryForgeLegacyBaselineCheck.Fail(
                        $"A required index is missing or changed: {index}.");
                }
            }

            var actualIndexes = new List<string>();
            using (var command = connection.CreateCommand())
            {
                command.CommandText =
                    "SELECT name FROM sqlite_master WHERE type = 'index' "
                    + "AND name NOT LIKE 'sqlite_%' ORDER BY name;";
                using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    actualIndexes.Add(reader.GetString(0));
                }
            }

            var expectedIndexes = RequiredIndexes
                .Where(item => item.Value.Version <= schemaVersion)
                .Select(item => item.Key)
                .OrderBy(item => item, StringComparer.Ordinal)
                .ToArray();
            if (!actualIndexes.SequenceEqual(expectedIndexes, StringComparer.Ordinal))
            {
                return StoryForgeLegacyBaselineCheck.Fail(
                    "The schema index set does not match the approved baseline.");
            }

            using (var command = connection.CreateCommand())
            {
                command.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'trigger';";
                var triggerCount = Convert.ToInt64(
                    await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false),
                    CultureInfo.InvariantCulture);
                if (triggerCount != 0)
                {
                    return StoryForgeLegacyBaselineCheck.Fail("The schema contains unexpected triggers.");
                }
            }

            var fingerprint = await ComputeFingerprintAsync(connection, cancellationToken).ConfigureAwait(false);
            if (!string.Equals(
                    fingerprint,
                    ExpectedSchemaSha256ByVersion[schemaVersion],
                    StringComparison.Ordinal))
            {
                return StoryForgeLegacyBaselineCheck.Fail(
                    "The schema definition fingerprint does not match the reviewed baseline.");
            }

            return StoryForgeLegacyBaselineCheck.Pass();
        }
        catch (SqliteException)
        {
            return StoryForgeLegacyBaselineCheck.Fail("The database schema could not be read.");
        }
    }

    internal static async Task<string> ComputeFingerprintAsync(
        SqliteConnection connection,
        CancellationToken cancellationToken)
    {
        var rows = new List<(string Type, string Name, string Sql)>();
        using (var command = connection.CreateCommand())
        {
            command.CommandText =
                "SELECT type, name, sql FROM sqlite_master WHERE type IN ('table', 'index', 'trigger') "
                + "AND name NOT LIKE 'sqlite_%' AND name <> '__EFMigrationsHistory' "
                + "ORDER BY type, name;";
            using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                rows.Add((reader.GetString(0), reader.GetString(1), Normalize(reader.GetString(2))));
            }
        }

        var builder = new StringBuilder();
        foreach (var row in rows)
        {
            builder.Append(row.Type).Append('|').Append(row.Name).Append('|').Append(row.Sql).Append('\n');
        }

        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(builder.ToString()));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static bool ContainsFragments(string sql, IEnumerable<string> fragments)
    {
        var normalized = Normalize(sql);
        return fragments.All(fragment =>
            normalized.Contains(Normalize(fragment), StringComparison.OrdinalIgnoreCase));
    }

    private static string Normalize(string sql) =>
        Regex.Replace(sql, @"\s+", " ").Trim();

    private static async Task<List<string>> ReadColumnsAsync(
        SqliteConnection connection,
        string table,
        CancellationToken cancellationToken)
    {
        using var command = connection.CreateCommand();
        command.CommandText = $"PRAGMA table_info(\"{table}\");";
        using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var columns = new List<string>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            columns.Add(reader.GetString(1));
        }

        return columns;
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
