using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using StoryForge.Data;

namespace StoryForge.Email.Data;

internal static class EmailSchemaObjects
{
    internal static readonly string[] RequiredTables = ["email_connection_grants", "email_connections", "email_draft_approvals", "email_draft_versions", "email_drafts", "email_idempotency", "email_inbound_bindings", "email_inbound_cursors", "email_inbound_receipts", "email_send_exceptions", "email_send_outbox", "email_trigger_jobs", "schema_migrations"];
    internal static readonly string[] RequiredIndexes = ["email_connection_grants_active_unique", "email_connection_grants_org_connection", "email_connections_org_name", "email_connections_org_status", "email_drafts_org_connection", "email_drafts_org_project_status", "email_idempotency_expires", "email_idempotency_org_created", "email_inbound_bindings_active_unique", "email_inbound_bindings_org_status", "email_inbound_receipts_expires", "email_inbound_receipts_identity", "email_inbound_receipts_org_status", "email_inbound_receipts_rfc", "email_send_exceptions_open_unique", "email_send_exceptions_org_status", "email_send_outbox_org_draft", "email_send_outbox_org_status", "email_trigger_jobs_expires", "email_trigger_jobs_org_status"];
    internal static readonly string[] RequiredTriggers = [];

    internal static readonly Dictionary<int, string> ExpectedSchemaSha256ByVersion = new()
    {
        [1] = "a3cf7090ee21bca11a47766430e45de6975e09e09f5f10e94c37229331f18273",
        [2] = "8d7f6a0f09325a6b84341873913d86d10d9fd507c609a30f8c1301c9f98808a2",
        [3] = "b55203a4a59acc30874541f8f2eef12df8e6f9930b52925e685276b7ffde62c8",
    };

    internal const string ExpectedSchemaSha256 = "b55203a4a59acc30874541f8f2eef12df8e6f9930b52925e685276b7ffde62c8";

    internal static readonly Dictionary<int, string[]> VersionTables = new()
    {
        [1] = ["email_connection_grants", "email_connections", "email_idempotency", "schema_migrations"],
        [2] = ["email_connection_grants", "email_connections", "email_draft_approvals", "email_draft_versions", "email_drafts", "email_idempotency", "email_send_exceptions", "email_send_outbox", "schema_migrations"],
        [3] = ["email_connection_grants", "email_connections", "email_draft_approvals", "email_draft_versions", "email_drafts", "email_idempotency", "email_inbound_bindings", "email_inbound_cursors", "email_inbound_receipts", "email_send_exceptions", "email_send_outbox", "email_trigger_jobs", "schema_migrations"],
    };
    internal static readonly Dictionary<int, string[]> VersionIndexes = new()
    {
        [1] = ["email_connection_grants_active_unique", "email_connection_grants_org_connection", "email_connections_org_name", "email_connections_org_status", "email_idempotency_expires", "email_idempotency_org_created"],
        [2] = ["email_connection_grants_active_unique", "email_connection_grants_org_connection", "email_connections_org_name", "email_connections_org_status", "email_drafts_org_connection", "email_drafts_org_project_status", "email_idempotency_expires", "email_idempotency_org_created", "email_send_exceptions_open_unique", "email_send_exceptions_org_status", "email_send_outbox_org_draft", "email_send_outbox_org_status"],
        [3] = ["email_connection_grants_active_unique", "email_connection_grants_org_connection", "email_connections_org_name", "email_connections_org_status", "email_drafts_org_connection", "email_drafts_org_project_status", "email_idempotency_expires", "email_idempotency_org_created", "email_inbound_bindings_active_unique", "email_inbound_bindings_org_status", "email_inbound_receipts_expires", "email_inbound_receipts_identity", "email_inbound_receipts_org_status", "email_inbound_receipts_rfc", "email_send_exceptions_open_unique", "email_send_exceptions_org_status", "email_send_outbox_org_draft", "email_send_outbox_org_status", "email_trigger_jobs_expires", "email_trigger_jobs_org_status"],
    };
    internal static readonly Dictionary<int, Dictionary<string, string[]>> VersionColumns = new()
    {
        [1] = new(StringComparer.Ordinal)
        {
            ["email_connection_grants"] = ["organization_id", "grant_id", "connection_id", "project_id", "operations_json", "status", "version", "created_at", "updated_at", "revoked_at"],
            ["email_connections"] = ["organization_id", "connection_id", "name", "provider_kind", "status", "config_json", "secret_reference", "granted_scopes_json", "capabilities_json", "account_label", "version", "verified_at", "last_verified_at", "last_error_code", "created_at", "updated_at", "revoked_at"],
            ["email_idempotency"] = ["organization_id", "route", "idempotency_key", "request_fingerprint", "response_status", "response_content_type", "response_location", "response_body", "resource_id", "created_at", "expires_at"],
            ["schema_migrations"] = ["version", "name", "applied_at"],
        },
        [2] = new(StringComparer.Ordinal)
        {
            ["email_connection_grants"] = ["organization_id", "grant_id", "connection_id", "project_id", "operations_json", "status", "version", "created_at", "updated_at", "revoked_at"],
            ["email_connections"] = ["organization_id", "connection_id", "name", "provider_kind", "status", "config_json", "secret_reference", "granted_scopes_json", "capabilities_json", "account_label", "version", "verified_at", "last_verified_at", "last_error_code", "created_at", "updated_at", "revoked_at"],
            ["email_draft_approvals"] = ["organization_id", "approval_id", "draft_id", "draft_version", "content_hash", "decision", "actor_user_id", "note", "decided_at", "expires_at"],
            ["email_draft_versions"] = ["organization_id", "draft_id", "draft_version", "connection_id", "sender_identity", "run_id", "step_id", "operation_id", "work_item_id", "subject", "body_text", "to_json", "cc_json", "bcc_json", "attachments_json", "content_hash", "created_by_user_id", "created_by_service_identity_id", "created_at"],
            ["email_drafts"] = ["organization_id", "draft_id", "project_id", "connection_id", "run_id", "step_id", "operation_id", "work_item_id", "status", "current_version", "current_content_hash", "version", "created_by_user_id", "created_by_service_identity_id", "created_at", "updated_at", "expires_at", "content_purged_at"],
            ["email_idempotency"] = ["organization_id", "route", "idempotency_key", "request_fingerprint", "response_status", "response_content_type", "response_location", "response_body", "resource_id", "created_at", "expires_at"],
            ["email_send_exceptions"] = ["organization_id", "exception_id", "send_id", "connection_id", "status", "reason_code", "detail", "retryable", "resolution_note", "resolved_by_user_id", "created_at", "updated_at", "resolved_at"],
            ["email_send_outbox"] = ["organization_id", "send_id", "draft_id", "draft_version", "content_hash", "connection_id", "idempotency_key", "approval_id", "approver_user_id", "status", "handoff_phase", "handoff_started_at", "attempts", "max_attempts", "lease_owner", "lease_expires_at", "next_attempt_at", "last_error_code", "last_error", "provider_message_id", "provider_thread_id", "rfc_message_id", "sent_marker", "accepted_at", "created_at", "updated_at", "completed_at", "failure_entered_at"],
            ["schema_migrations"] = ["version", "name", "applied_at"],
        },
        [3] = new(StringComparer.Ordinal)
        {
            ["email_connection_grants"] = ["organization_id", "grant_id", "connection_id", "project_id", "operations_json", "status", "version", "created_at", "updated_at", "revoked_at"],
            ["email_connections"] = ["organization_id", "connection_id", "name", "provider_kind", "status", "config_json", "secret_reference", "granted_scopes_json", "capabilities_json", "account_label", "version", "verified_at", "last_verified_at", "last_error_code", "created_at", "updated_at", "revoked_at"],
            ["email_draft_approvals"] = ["organization_id", "approval_id", "draft_id", "draft_version", "content_hash", "decision", "actor_user_id", "note", "decided_at", "expires_at"],
            ["email_draft_versions"] = ["organization_id", "draft_id", "draft_version", "connection_id", "sender_identity", "run_id", "step_id", "operation_id", "work_item_id", "subject", "body_text", "to_json", "cc_json", "bcc_json", "attachments_json", "content_hash", "created_by_user_id", "created_by_service_identity_id", "created_at"],
            ["email_drafts"] = ["organization_id", "draft_id", "project_id", "connection_id", "run_id", "step_id", "operation_id", "work_item_id", "status", "current_version", "current_content_hash", "version", "created_by_user_id", "created_by_service_identity_id", "created_at", "updated_at", "expires_at", "content_purged_at"],
            ["email_idempotency"] = ["organization_id", "route", "idempotency_key", "request_fingerprint", "response_status", "response_content_type", "response_location", "response_body", "resource_id", "created_at", "expires_at"],
            ["email_inbound_bindings"] = ["organization_id", "binding_id", "connection_id", "name", "project_id", "workflow_id", "workflow_version", "service_identity_id", "mapping_json", "sender_allowlist_json", "sender_auth_policy", "max_message_bytes", "max_messages_per_poll", "processing_interval_seconds", "status", "version", "created_at", "updated_at"],
            ["email_inbound_cursors"] = ["organization_id", "binding_id", "connection_id", "mailbox_key", "provider_cursor_json", "uid_validity", "last_uid", "last_poll_at", "last_success_at", "last_error_code", "version", "updated_at"],
            ["email_inbound_receipts"] = ["organization_id", "receipt_id", "connection_id", "binding_id", "mailbox_key", "provider_message_id", "rfc_message_id", "payload_hash", "sender_auth_result", "sender_auth_evidence", "status", "reason_code", "trigger_id", "review_note", "reviewed_by_user_id", "reviewed_at", "received_at", "expires_at"],
            ["email_send_exceptions"] = ["organization_id", "exception_id", "send_id", "connection_id", "status", "reason_code", "detail", "retryable", "resolution_note", "resolved_by_user_id", "created_at", "updated_at", "resolved_at"],
            ["email_send_outbox"] = ["organization_id", "send_id", "draft_id", "draft_version", "content_hash", "connection_id", "idempotency_key", "approval_id", "approver_user_id", "status", "handoff_phase", "handoff_started_at", "attempts", "max_attempts", "lease_owner", "lease_expires_at", "next_attempt_at", "last_error_code", "last_error", "provider_message_id", "provider_thread_id", "rfc_message_id", "sent_marker", "accepted_at", "created_at", "updated_at", "completed_at", "failure_entered_at"],
            ["email_trigger_jobs"] = ["organization_id", "trigger_id", "receipt_id", "binding_id", "project_id", "workflow_id", "workflow_version", "service_identity_id", "request_key", "mapped_inputs_json", "status", "attempts", "max_attempts", "lease_owner", "lease_expires_at", "next_attempt_at", "run_id", "last_error_code", "last_error", "created_at", "updated_at", "completed_at", "expires_at"],
            ["schema_migrations"] = ["version", "name", "applied_at"],
        },
    };
    internal static readonly string[] RequiredTriggersV1 = [];
    internal static readonly string[] RequiredTriggersV2 = [];
    internal static readonly string[] RequiredTriggersV3 = [];


    internal static Task<StoryForgeLegacyBaselineCheck> ValidateAsync(
        SqliteConnection connection,
        CancellationToken cancellationToken) =>
        ValidateVersionAsync(connection, 3, cancellationToken);

    internal static async Task<StoryForgeLegacyBaselineCheck> ValidateVersionAsync(
        SqliteConnection connection,
        int schemaVersion,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        cancellationToken.ThrowIfCancellationRequested();
        if (!VersionTables.TryGetValue(schemaVersion, out var requiredTables)
            || !VersionIndexes.TryGetValue(schemaVersion, out var requiredIndexes)
            || !VersionColumns.TryGetValue(schemaVersion, out var requiredColumns)
            || !ExpectedSchemaSha256ByVersion.TryGetValue(schemaVersion, out var expectedFingerprint))
        {
            return StoryForgeLegacyBaselineCheck.Fail("The schema version is not supported.");
        }

        try
        {
            var actualTables = await ReadNamesAsync(connection, "table", cancellationToken).ConfigureAwait(false);
            var requiredTableSet = new HashSet<string>(requiredTables, StringComparer.Ordinal);
            foreach (var table in requiredTables)
            {
                if (!actualTables.Contains(table))
                {
                    return StoryForgeLegacyBaselineCheck.Fail($"A required table is missing: {table}.");
                }
            }

            foreach (var table in actualTables.OrderBy(item => item, StringComparer.Ordinal))
            {
                if (!requiredTableSet.Contains(table) || !requiredColumns.ContainsKey(table))
                {
                    return StoryForgeLegacyBaselineCheck.Fail($"An unexpected table is present: {table}.");
                }
            }

            foreach (var (table, columns) in requiredColumns)
            {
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
                        return StoryForgeLegacyBaselineCheck.Fail($"A required column is missing: {table}.{column}.");
                    }
                }

                foreach (var column in actualColumns.OrderBy(item => item, StringComparer.Ordinal))
                {
                    if (!columns.Contains(column, StringComparer.Ordinal))
                    {
                        return StoryForgeLegacyBaselineCheck.Fail($"An unexpected column is present: {table}.{column}.");
                    }
                }
            }

            var actualIndexes = await ReadNamesAsync(connection, "index", cancellationToken).ConfigureAwait(false);
            if (!actualIndexes.SetEquals(requiredIndexes))
            {
                return StoryForgeLegacyBaselineCheck.Fail("The required index set is missing or changed.");
            }

            var actualTriggers = await ReadNamesAsync(connection, "trigger", cancellationToken).ConfigureAwait(false);
            var requiredTriggerSet = schemaVersion switch
            {
                1 => RequiredTriggersV1,
                2 => RequiredTriggersV2,
                _ => RequiredTriggers,
            };
            if (!actualTriggers.SetEquals(requiredTriggerSet))
            {
                return StoryForgeLegacyBaselineCheck.Fail("The required trigger set is missing or changed.");
            }

            var fingerprint = await ComputeSchemaSha256Async(connection, cancellationToken).ConfigureAwait(false);
            if (!string.Equals(fingerprint, expectedFingerprint, StringComparison.Ordinal))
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

    private static async Task<string> ComputeSchemaSha256Async(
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
