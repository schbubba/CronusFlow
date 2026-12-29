using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using StoryForge.Data;

namespace StoryForge.Reporting.Data;

internal static class ReportingSchemaObjects
{
    internal static readonly Dictionary<string, string[]> RequiredColumns = new(StringComparer.Ordinal)
    {
        ["schema_migrations"] = ["version", "name", "applied_at"],
        ["report_definitions"] = ["organization_id", "report_key", "created_at", "updated_at", "archived_at"],
        ["report_definition_versions"] = ["organization_id", "report_key", "version", "status", "definition_json", "created_at", "updated_at", "published_at", "archived_at"],
        ["report_templates"] = ["organization_id", "template_key", "created_at", "updated_at", "archived_at"],
        ["report_template_versions"] = ["organization_id", "template_key", "version", "status", "template_json", "created_at", "updated_at", "published_at", "archived_at"],
        ["report_generation_jobs"] = ["organization_id", "generation_id", "project_id", "report_key", "definition_version", "template_key", "template_version", "format", "idempotency_key", "request_fingerprint", "review_policy", "state", "attempts", "max_attempts", "lease_owner", "lease_expires_at", "next_attempt_at", "error_code", "cancellation_requested", "renderer_id", "renderer_version", "output_artifact_id", "output_artifact_version", "output_sha256", "created_at", "updated_at", "started_at", "completed_at", "terminal_at", "snapshot_expires_at", "snapshot_expired", "row_version"],
        ["report_snapshots"] = ["organization_id", "generation_id", "snapshot_id", "snapshot_bytes", "byte_length", "sha256", "highest_sensitivity", "created_at", "expires_at", "deleted_at", "expired"],
        ["report_source_references"] = ["organization_id", "reference_id", "generation_id", "source_type", "source_id", "source_version", "source_hash", "binding_id", "created_at"],
        ["report_branding"] = ["organization_id", "branding_json", "updated_at"],
        ["report_project_template_overrides"] = ["organization_id", "project_id", "template_key", "template_version", "updated_at"],
        ["report_generation_requests"] = ["organization_id", "generation_id", "initiator_type", "initiator_id", "initiator_name", "initiator_organization_id", "parameters_json", "as_of", "time_zone", "locale", "request_kind", "previous_generation_id", "created_at"],
        ["report_generation_audit_outbox"] = ["organization_id", "event_id", "generation_id", "event_type", "action", "outcome", "metadata_json", "occurred_at", "created_at"],
        ["report_generation_triggers"] = ["organization_id", "trigger_record_id", "trigger_key", "trigger_kind", "source_type", "source_id", "source_version", "source_action_index", "generation_id", "project_id", "scope_kind", "report_key", "definition_version", "template_key", "template_version", "format", "authority_user_id", "authority_organization_id", "triggered_at", "request_fingerprint", "created_at"],
        ["report_trigger_rejected_audit_outbox"] = ["organization_id", "event_id", "target_type", "target_id", "event_type", "action", "outcome", "metadata_json", "occurred_at", "created_at"],
        ["reporting_cleanup_state"] = ["id", "last_cleanup_at"],
    };

    internal static readonly string[] RequiredTables = RequiredColumns.Keys
        .OrderBy(item => item, StringComparer.Ordinal)
        .ToArray();

    internal static readonly string[] RequiredTriggers =
    [
        "report_definition_versions_draft_insert",
        "report_definition_versions_no_draft_rollback",
        "report_definition_versions_published_delete",
        "report_definition_versions_published_immutable",
        "report_template_versions_draft_insert",
        "report_template_versions_no_draft_rollback",
        "report_template_versions_published_delete",
        "report_template_versions_published_immutable",
    ];

    internal static readonly string[] RequiredIndexes =
    [
        "report_definition_versions_org_status",
        "report_generation_audit_outbox_pending",
        "report_generation_jobs_lease",
        "report_generation_jobs_org_state",
        "report_generation_requests_previous",
        "report_generation_triggers_project",
        "report_generation_triggers_report",
        "report_generation_triggers_source",
        "report_snapshots_expiry",
        "report_source_references_generation",
        "report_template_versions_org_status",
        "report_trigger_rejected_audit_pending",
    ];

    // SHA-256 of normalized sqlite_master DDL for all reviewed v5 objects
    // (type, name and normalized SQL ordered by type and name). Any change to
    // a CHECK, primary key, unique constraint, index, trigger body or column
    // definition changes this fingerprint and fails closed.
    internal const string ExpectedSchemaSha256 =
        "6c18fcd6c7d35cf53d8f3b676bcb47a1234c16acd1a2a9ad44035b88e44d6473";

    internal static readonly Dictionary<int, string> ExpectedSchemaSha256ByVersion = new()
    {
        [1] = "fdf31fed2d8d10c8bb50b47422bf930e5331260bd86f4c1393568031c2a0e9ab",
        [2] = "ffc3ac9b71e027bd592da4ccb9e388465d9d17f88ec6975c9e7451da16eb22e1",
        [3] = "a68a4c3a11d7970a3c61d36fce58b2bdc2ab02b30fbe6888685b706dd17a5a7d",
        [4] = "516186a576a075560e1a80dd753f96d69e8e4adcc84cf4eab070af31e5c06d6c",
        [5] = "6c18fcd6c7d35cf53d8f3b676bcb47a1234c16acd1a2a9ad44035b88e44d6473",
    };

    internal static async Task<StoryForgeLegacyBaselineCheck> ValidateCurrentAsync(
        SqliteConnection connection,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            var tablesCheck = await ValidateExactSetsAsync(
                connection,
                RequiredTables,
                RequiredColumns,
                RequiredIndexes,
                RequiredTriggers,
                cancellationToken).ConfigureAwait(false);
            if (!tablesCheck.Valid)
            {
                return tablesCheck;
            }

            var fingerprint = await ComputeSchemaSha256Async(connection, cancellationToken)
                .ConfigureAwait(false);
            if (!string.Equals(fingerprint, ExpectedSchemaSha256, StringComparison.Ordinal))
            {
                return StoryForgeLegacyBaselineCheck.Fail(
                    "The database schema does not match the reviewed v5 schema.");
            }

            return StoryForgeLegacyBaselineCheck.Pass();
        }
        catch (SqliteException)
        {
            return StoryForgeLegacyBaselineCheck.Fail("The database schema could not be read.");
        }
    }

    internal static async Task<StoryForgeLegacyBaselineCheck> ValidateLegacyAsync(
        SqliteConnection connection,
        int schemaVersion,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        if (schemaVersion is < 1 or > 5)
        {
            return StoryForgeLegacyBaselineCheck.Fail("The legacy schema version is unknown.");
        }

        var tables = schemaVersion switch
        {
            1 => new[]
            {
                "schema_migrations", "report_definitions", "report_definition_versions",
                "report_templates", "report_template_versions", "report_generation_jobs",
                "report_snapshots", "report_source_references",
            },
            2 => new[]
            {
                "schema_migrations", "report_branding", "report_definitions",
                "report_definition_versions", "report_generation_jobs",
                "report_project_template_overrides", "report_snapshots",
                "report_source_references", "report_templates", "report_template_versions",
            },
            3 => new[]
            {
                "schema_migrations", "report_branding", "report_definitions",
                "report_definition_versions", "report_generation_jobs",
                "report_generation_requests", "report_project_template_overrides",
                "report_snapshots", "report_source_references", "report_templates",
                "report_template_versions",
            },
            4 => new[]
            {
                "schema_migrations", "report_branding", "report_definitions",
                "report_definition_versions", "report_generation_audit_outbox",
                "report_generation_jobs", "report_generation_requests",
                "report_project_template_overrides", "report_snapshots",
                "report_source_references", "report_templates", "report_template_versions",
            },
            _ => RequiredTables,
        };
        var indexes = schemaVersion switch
        {
            1 or 2 => new[]
            {
                "report_definition_versions_org_status", "report_generation_jobs_lease",
                "report_generation_jobs_org_state", "report_snapshots_expiry",
                "report_source_references_generation", "report_template_versions_org_status",
            },
            3 => new[]
            {
                "report_definition_versions_org_status", "report_generation_jobs_lease",
                "report_generation_jobs_org_state", "report_generation_requests_previous",
                "report_snapshots_expiry", "report_source_references_generation",
                "report_template_versions_org_status",
            },
            4 => new[]
            {
                "report_definition_versions_org_status", "report_generation_audit_outbox_pending",
                "report_generation_jobs_lease", "report_generation_jobs_org_state",
                "report_generation_requests_previous", "report_snapshots_expiry",
                "report_source_references_generation", "report_template_versions_org_status",
            },
            _ => RequiredIndexes,
        };
        var tableSet = new HashSet<string>(tables, StringComparer.Ordinal);
        var columns = RequiredColumns
            .Where(pair => tableSet.Contains(pair.Key))
            .ToDictionary(
                pair => pair.Key,
                pair => schemaVersion < 3 && pair.Key == "report_generation_jobs"
                    ? pair.Value.Where(column => column != "row_version").ToArray()
                    : pair.Value,
                StringComparer.Ordinal);

        try
        {
            var sets = await ValidateExactSetsAsync(
                connection,
                tables,
                columns,
                indexes,
                RequiredTriggers,
                cancellationToken).ConfigureAwait(false);
            if (!sets.Valid)
            {
                return sets;
            }

            var fingerprint = await ComputeSchemaSha256Async(connection, cancellationToken)
                .ConfigureAwait(false);
            if (!string.Equals(
                    fingerprint,
                    ExpectedSchemaSha256ByVersion[schemaVersion],
                    StringComparison.Ordinal))
            {
                return StoryForgeLegacyBaselineCheck.Fail(
                    $"The database schema does not match the reviewed v{schemaVersion} schema.");
            }

            return StoryForgeLegacyBaselineCheck.Pass();
        }
        catch (SqliteException)
        {
            return StoryForgeLegacyBaselineCheck.Fail("The database schema could not be read.");
        }
    }

    private static async Task<StoryForgeLegacyBaselineCheck> ValidateExactSetsAsync(
        SqliteConnection connection,
        IReadOnlyCollection<string> requiredTables,
        IReadOnlyDictionary<string, string[]> requiredColumns,
        IReadOnlyCollection<string> requiredIndexes,
        IReadOnlyCollection<string> requiredTriggers,
        CancellationToken cancellationToken)
    {
        var actualTables = await ReadNamesAsync(connection, "table", cancellationToken).ConfigureAwait(false);
        var tableSet = new HashSet<string>(requiredTables, StringComparer.Ordinal);
        foreach (var table in requiredTables)
        {
            if (!actualTables.Contains(table))
            {
                return StoryForgeLegacyBaselineCheck.Fail($"A required table is missing: {table}.");
            }
        }

        foreach (var table in actualTables.OrderBy(item => item, StringComparer.Ordinal))
        {
            if (!tableSet.Contains(table) || !requiredColumns.ContainsKey(table))
            {
                return StoryForgeLegacyBaselineCheck.Fail($"An unexpected table is present: {table}.");
            }
        }

        foreach (var (table, columns) in requiredColumns.OrderBy(item => item.Key, StringComparer.Ordinal))
        {
            var actualColumns = new HashSet<string>(StringComparer.Ordinal);
            using var command = connection.CreateCommand();
            command.CommandText = $"PRAGMA table_info(\"{table}\");";
            using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                actualColumns.Add(reader.GetString(1));
            }

            if (!actualColumns.SetEquals(columns))
            {
                return StoryForgeLegacyBaselineCheck.Fail(
                    $"The columns for table {table} are missing or changed.");
            }
        }

        var actualTriggers = await ReadNamesAsync(connection, "trigger", cancellationToken).ConfigureAwait(false);
        if (!actualTriggers.SetEquals(requiredTriggers))
        {
            return StoryForgeLegacyBaselineCheck.Fail("The required trigger set is missing or changed.");
        }

        var actualIndexes = await ReadNamesAsync(connection, "index", cancellationToken).ConfigureAwait(false);
        if (!actualIndexes.SetEquals(requiredIndexes))
        {
            return StoryForgeLegacyBaselineCheck.Fail("The required index set is missing or changed.");
        }

        return StoryForgeLegacyBaselineCheck.Pass();
    }

    private static async Task<HashSet<string>> ReadNamesAsync(
        SqliteConnection connection,
        string type,
        CancellationToken cancellationToken)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        using var command = connection.CreateCommand();
        command.CommandText = type switch
        {
            "table" => "SELECT name FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite_%' AND name <> '__EFMigrationsHistory';",
            "index" => "SELECT name FROM sqlite_master WHERE type = 'index' AND name NOT LIKE 'sqlite_%';",
            "trigger" => "SELECT name FROM sqlite_master WHERE type = 'trigger';",
            _ => throw new ArgumentOutOfRangeException(nameof(type)),
        };
        using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            names.Add(reader.GetString(0));
        }

        return names;
    }

    internal static async Task<string> ComputeSchemaSha256Async(
        SqliteConnection connection,
        CancellationToken cancellationToken)
    {
        var builder = new StringBuilder();
        using (var command = connection.CreateCommand())
        {
            command.CommandText =
                "SELECT type, name, sql FROM sqlite_master "
                + "WHERE sql IS NOT NULL AND name NOT LIKE 'sqlite_%' "
                + "AND name <> '__EFMigrationsHistory' ORDER BY type, name;";
            using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                builder.Append(reader.GetString(0)).Append('\n')
                    .Append(reader.GetString(1)).Append('\n')
                    .Append(NormalizeSql(reader.GetString(2))).Append('\n');
            }
        }

        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(builder.ToString()));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static string NormalizeSql(string sql) =>
        Regex.Replace(sql, @"\s+", " ").Trim();
}
