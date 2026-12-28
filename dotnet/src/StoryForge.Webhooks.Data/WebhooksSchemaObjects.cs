using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using StoryForge.Data;

namespace StoryForge.Webhooks.Data;

internal static class WebhooksSchemaObjects
{
    internal static readonly Dictionary<string, string[]> RequiredColumns = new(StringComparer.Ordinal)
    {
        ["schema_migrations"] = ["version", "name", "applied_at"],
        ["webhook_subscriptions"] =
        [
            "organization_id", "subscription_id", "name", "project_id", "target_url",
            "event_types_json", "schema_version", "secret_reference", "status", "version",
            "secret_updated_at", "created_at", "updated_at", "deleted_at",
        ],
        ["webhook_inbound_endpoints"] =
        [
            "organization_id", "endpoint_id", "name", "project_id", "workflow_id",
            "workflow_version", "service_identity_id", "input_mapping_json", "secret_reference",
            "status", "max_body_bytes", "rate_limit_per_minute", "replay_window_seconds",
            "version", "secret_updated_at", "created_at", "updated_at", "deleted_at",
        ],
        ["webhook_idempotency_keys"] =
        [
            "organization_id", "idempotency_key", "request_fingerprint", "response_status",
            "response_content_type", "response_location", "response_body", "resource_id",
            "created_at",
        ],
        ["webhook_events"] =
        [
            "event_id", "organization_id", "project_id", "event_type", "schema_version",
            "event_key", "subject_type", "subject_id", "payload_json", "occurred_at",
            "captured_at", "expires_at",
        ],
        ["webhook_deliveries"] =
        [
            "delivery_id", "organization_id", "subscription_id", "event_id", "idempotency_key",
            "status", "attempts", "timeout_seconds", "lease_owner", "lease_expires_at",
            "next_attempt_at", "last_error_code", "last_error", "response_status", "created_at",
            "updated_at", "completed_at", "expires_at",
        ],
        ["webhook_delivery_exceptions"] =
        [
            "exception_id", "organization_id", "delivery_id", "subscription_id", "status",
            "reason_code", "detail", "resolution_note", "created_at", "resolved_at", "updated_at",
        ],
        ["webhook_event_cursors"] =
        [
            "organization_id", "source", "last_sequence", "updated_at",
        ],
        ["webhook_inbound_receipts"] =
        [
            "receipt_id", "organization_id", "endpoint_id", "event_id", "status",
            "reason_code", "payload_hash", "payload_bytes", "trigger_id", "received_at",
            "expires_at",
        ],
        ["webhook_inbound_triggers"] =
        [
            "trigger_id", "organization_id", "endpoint_id", "receipt_id", "event_id",
            "request_key", "project_id", "workflow_id", "workflow_version",
            "service_identity_id", "mapped_inputs_json", "status", "attempts", "lease_owner",
            "lease_expires_at", "next_attempt_at", "last_error_code", "last_error", "run_id",
            "created_at", "updated_at", "completed_at", "expires_at",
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
        ["webhook_subscriptions"] =
        [
            "PRIMARY KEY (organization_id, subscription_id)",
            "schema_version = 1",
            "secret_reference LIKE 'vault://webhooks/subscriptions/%'",
            "status IN ('active', 'disabled', 'deleted')",
            "(status = 'deleted' AND deleted_at IS NOT NULL)",
            "(status <> 'deleted' AND deleted_at IS NULL)",
        ],
        ["webhook_inbound_endpoints"] =
        [
            "PRIMARY KEY (organization_id, endpoint_id)",
            "secret_reference LIKE 'vault://webhooks/inbound/%'",
            "max_body_bytes BETWEEN 256 AND 1048576",
            "rate_limit_per_minute BETWEEN 1 AND 600",
            "replay_window_seconds BETWEEN 30 AND 86400",
            "(status = 'deleted' AND deleted_at IS NOT NULL)",
            "(status <> 'deleted' AND deleted_at IS NULL)",
        ],
        ["webhook_idempotency_keys"] =
        [
            "PRIMARY KEY (organization_id, idempotency_key)",
            "response_status BETWEEN 100 AND 599",
        ],
        ["webhook_events"] =
        [
            "event_id TEXT NOT NULL PRIMARY KEY",
            "schema_version = 1",
            "event_key TEXT NOT NULL UNIQUE",
            "length(payload_json) <= 16384",
        ],
        ["webhook_deliveries"] =
        [
            "delivery_id TEXT NOT NULL PRIMARY KEY",
            "status IN ('pending', 'dispatching', 'succeeded', 'failed', 'unknown')",
            "attempts >= 0",
            "timeout_seconds BETWEEN 1 AND 60",
            "UNIQUE (subscription_id, event_id)",
            "UNIQUE (organization_id, idempotency_key)",
            "(status = 'dispatching' AND lease_owner IS NOT NULL AND lease_expires_at IS NOT NULL)",
            "(status <> 'dispatching' AND lease_owner IS NULL AND lease_expires_at IS NULL)",
        ],
        ["webhook_delivery_exceptions"] =
        [
            "exception_id TEXT NOT NULL PRIMARY KEY",
            "delivery_id TEXT NOT NULL UNIQUE",
            "status IN ('open', 'resolved')",
            "(status = 'resolved' AND resolved_at IS NOT NULL",
            "(status = 'open' AND resolved_at IS NULL AND resolution_note IS NULL)",
        ],
        ["webhook_event_cursors"] =
        [
            "PRIMARY KEY (organization_id, source)",
            "last_sequence >= 0",
        ],
        ["webhook_inbound_receipts"] =
        [
            "receipt_id TEXT NOT NULL PRIMARY KEY",
            "status IN ('accepted', 'duplicate', 'rejected')",
            "status <> 'accepted' OR trigger_id IS NOT NULL",
        ],
        ["webhook_inbound_triggers"] =
        [
            "trigger_id TEXT NOT NULL PRIMARY KEY",
            "receipt_id TEXT NOT NULL UNIQUE",
            "status IN ('pending', 'dispatching', 'succeeded', 'failed')",
            "UNIQUE (organization_id, endpoint_id, event_id)",
            "UNIQUE (organization_id, request_key)",
            "(status = 'dispatching' AND lease_owner IS NOT NULL AND lease_expires_at IS NOT NULL)",
            "(status <> 'dispatching' AND lease_owner IS NULL AND lease_expires_at IS NULL)",
        ],
    };

    internal static readonly Dictionary<string, string[]> RequiredIndexes = new(StringComparer.Ordinal)
    {
        ["webhook_subscriptions_org_name"] =
            ["ON webhook_subscriptions (organization_id, name COLLATE NOCASE)", "WHERE status <> 'deleted'"],
        ["webhook_subscriptions_org_status"] =
            ["ON webhook_subscriptions (organization_id, status, created_at, subscription_id)"],
        ["webhook_inbound_endpoints_org_name"] =
            ["ON webhook_inbound_endpoints (organization_id, name COLLATE NOCASE)", "WHERE status <> 'deleted'"],
        ["webhook_inbound_endpoints_org_status"] =
            ["ON webhook_inbound_endpoints (organization_id, status, created_at, endpoint_id)"],
        ["webhook_inbound_endpoints_endpoint_unique"] =
            ["ON webhook_inbound_endpoints (endpoint_id)"],
        ["webhook_idempotency_keys_created"] =
            ["ON webhook_idempotency_keys (organization_id, created_at, idempotency_key)"],
        ["webhook_events_org_captured"] =
            ["ON webhook_events (organization_id, captured_at, event_id)"],
        ["webhook_events_org_type"] =
            ["ON webhook_events (organization_id, event_type, occurred_at)"],
        ["webhook_events_expires"] =
            ["ON webhook_events (expires_at)"],
        ["webhook_deliveries_due"] =
            ["ON webhook_deliveries (status, next_attempt_at, lease_expires_at)"],
        ["webhook_deliveries_org_created"] =
            ["ON webhook_deliveries (organization_id, created_at, delivery_id)"],
        ["webhook_deliveries_subscription"] =
            ["ON webhook_deliveries (organization_id, subscription_id, created_at)"],
        ["webhook_deliveries_event"] =
            ["ON webhook_deliveries (event_id)"],
        ["webhook_deliveries_expires"] =
            ["ON webhook_deliveries (expires_at)"],
        ["webhook_delivery_exceptions_org_status"] =
            ["ON webhook_delivery_exceptions (organization_id, status, created_at, exception_id)"],
        ["webhook_delivery_exceptions_resolved"] =
            ["ON webhook_delivery_exceptions (resolved_at)"],
        ["webhook_inbound_receipts_accepted_event"] =
            ["ON webhook_inbound_receipts (organization_id, endpoint_id, event_id)", "WHERE status = 'accepted'"],
        ["webhook_inbound_receipts_org_received"] =
            ["ON webhook_inbound_receipts (organization_id, received_at, receipt_id)"],
        ["webhook_inbound_receipts_endpoint_received"] =
            ["ON webhook_inbound_receipts (organization_id, endpoint_id, received_at)"],
        ["webhook_inbound_receipts_triggers"] =
            ["ON webhook_inbound_receipts (organization_id, trigger_id)"],
        ["webhook_inbound_receipts_expires"] =
            ["ON webhook_inbound_receipts (expires_at)"],
        ["webhook_inbound_triggers_due"] =
            ["ON webhook_inbound_triggers (status, next_attempt_at, lease_expires_at)"],
        ["webhook_inbound_triggers_org_created"] =
            ["ON webhook_inbound_triggers (organization_id, created_at, trigger_id)"],
        ["webhook_inbound_triggers_endpoint"] =
            ["ON webhook_inbound_triggers (organization_id, endpoint_id, created_at)"],
        ["webhook_inbound_triggers_expires"] =
            ["ON webhook_inbound_triggers (expires_at)"],
    };

    private static readonly Dictionary<string, int> TableVersions = new(StringComparer.Ordinal)
    {
        ["schema_migrations"] = 1,
        ["webhook_subscriptions"] = 1,
        ["webhook_inbound_endpoints"] = 1,
        ["webhook_idempotency_keys"] = 1,
        ["webhook_events"] = 2,
        ["webhook_deliveries"] = 2,
        ["webhook_delivery_exceptions"] = 2,
        ["webhook_event_cursors"] = 2,
        ["webhook_inbound_receipts"] = 3,
        ["webhook_inbound_triggers"] = 3,
    };

    private static readonly Dictionary<string, int> IndexVersions = new(StringComparer.Ordinal)
    {
        ["webhook_subscriptions_org_name"] = 1,
        ["webhook_subscriptions_org_status"] = 1,
        ["webhook_inbound_endpoints_org_name"] = 1,
        ["webhook_inbound_endpoints_org_status"] = 1,
        ["webhook_idempotency_keys_created"] = 1,
        ["webhook_events_org_captured"] = 2,
        ["webhook_events_org_type"] = 2,
        ["webhook_events_expires"] = 2,
        ["webhook_deliveries_due"] = 2,
        ["webhook_deliveries_org_created"] = 2,
        ["webhook_deliveries_subscription"] = 2,
        ["webhook_deliveries_event"] = 2,
        ["webhook_deliveries_expires"] = 2,
        ["webhook_delivery_exceptions_org_status"] = 2,
        ["webhook_delivery_exceptions_resolved"] = 2,
        ["webhook_inbound_endpoints_endpoint_unique"] = 3,
        ["webhook_inbound_receipts_accepted_event"] = 3,
        ["webhook_inbound_receipts_org_received"] = 3,
        ["webhook_inbound_receipts_endpoint_received"] = 3,
        ["webhook_inbound_receipts_triggers"] = 3,
        ["webhook_inbound_receipts_expires"] = 3,
        ["webhook_inbound_triggers_due"] = 3,
        ["webhook_inbound_triggers_org_created"] = 3,
        ["webhook_inbound_triggers_endpoint"] = 3,
        ["webhook_inbound_triggers_expires"] = 3,
    };

    internal static Task<StoryForgeLegacyBaselineCheck> ValidateAsync(
        SqliteConnection connection,
        CancellationToken cancellationToken) =>
        ValidateAsync(connection, 3, cancellationToken);

    internal static async Task<StoryForgeLegacyBaselineCheck> ValidateAsync(
        SqliteConnection connection,
        int schemaVersion,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        if (schemaVersion is < 1 or > 3)
        {
            return StoryForgeLegacyBaselineCheck.Fail("The legacy schema version is not supported.");
        }

        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            foreach (var (table, columns) in RequiredColumns
                .Where(item => TableVersions[item.Key] <= schemaVersion))
            {
                if (!await ExistsAsync(connection, "table", table, cancellationToken).ConfigureAwait(false))
                {
                    return StoryForgeLegacyBaselineCheck.Fail($"A required table is missing: {table}.");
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
                if (tableSql is null || !ContainsFragments(tableSql, RequiredTableFragments[table]))
                {
                    return StoryForgeLegacyBaselineCheck.Fail(
                        $"A required table constraint is missing or changed: {table}.");
                }
            }

            foreach (var (index, fragments) in RequiredIndexes
                .Where(item => IndexVersions[item.Key] <= schemaVersion))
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
        return fragments.All(fragment => normalized.Contains(Normalize(fragment), StringComparison.OrdinalIgnoreCase));
    }

    private static string Normalize(string sql) =>
        Regex.Replace(sql, @"\s+", " ").Trim();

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
