using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using StoryForge.Data;

namespace StoryForge.Operations.Data;

internal static class OperationsSchemaObjects
{
    internal static readonly Dictionary<string, string[]> RequiredColumns = new(StringComparer.Ordinal)
    {
        ["automation_identity_designations"] = ["organization_id", "service_identity_id", "designated_by_user_id", "designated_at", "updated_at"],
        ["business_event_duplicates"] = ["organization_id", "event_key", "event_type", "duplicate_count", "first_duplicate_at", "last_duplicate_at"],
        ["business_event_maintenance"] = ["singleton"],
        ["business_events"] = ["sequence", "event_id", "organization_id", "event_type", "subject_type", "subject_id", "source", "correlation_id", "event_key", "payload_json", "occurred_at", "created_at"],
        ["calendars"] = ["calendar_id", "organization_id", "name", "description", "time_zone", "weekly_windows_json", "date_overrides_json", "dated_exceptions_json", "closures_json", "version", "created_at", "updated_at"],
        ["commitment_breaches"] = ["commitment_id", "organization_id", "operation_id", "due_at", "breached_at", "reason_code", "condition_key", "created_at"],
        ["commitment_risk_policies"] = ["organization_id", "operation_type_key", "at_risk_lead_seconds", "require_incomplete_work", "updated_at"],
        ["commitments"] = ["commitment_id", "organization_id", "operation_id", "kind", "title", "due_at", "service_window_start", "service_window_end", "time_zone", "responsible_party_id", "state", "created_at", "updated_at", "fulfilled_at", "cancelled_at", "cancellation_reason_code", "calendar_id", "deadline_kind", "deadline_amount", "deadline_anchor_at"],
        ["integration_action_exceptions"] = ["organization_id", "exception_id", "action_id", "connection_id", "work_item_id", "status", "reason_code", "detail", "resolution_note", "created_at", "updated_at", "resolved_at"],
        ["integration_action_outbox"] = ["organization_id", "action_id", "connection_id", "operation", "rule_id", "source_event_id", "source_type", "source_id", "target_json", "request_json", "idempotency_key", "status", "attempts", "timeout_seconds", "lease_owner", "lease_expires_at", "next_attempt_at", "last_error_code", "last_error", "external_id", "external_freshness_at", "response_json", "exception_work_item_id", "created_at", "updated_at", "completed_at"],
        ["integration_connection_grants"] = ["organization_id", "grant_id", "connection_id", "grantee_type", "grantee_id", "operations_json", "status", "version", "created_at", "updated_at"],
        ["integration_connections"] = ["organization_id", "connection_id", "name", "adapter_kind", "status", "secret_reference", "config_json", "version", "created_at", "updated_at"],
        ["integration_inbound_endpoints"] = ["organization_id", "endpoint_id", "connection_id", "name", "mapping_type", "mapping_config_json", "status", "max_body_bytes", "rate_limit_per_minute", "replay_window_seconds", "version", "created_at", "updated_at"],
        ["integration_inbound_receipts"] = ["organization_id", "receipt_id", "endpoint_id", "connection_id", "provider_event_id", "status", "reason_code", "dedupe_key", "payload_hash", "payload_bytes", "received_at"],
        ["operation_links"] = ["organization_id", "link_id", "operation_id", "source_type", "source_id", "target_type", "target_id", "target_version", "relation", "created_by_user_id", "created_at"],
        ["operation_run_inbox"] = ["organization_id", "run_id", "run_sequence", "inbox_id", "project_id", "event_type", "status", "waiting_step_id", "occurred_at", "observed_at"],
        ["operation_run_states"] = ["organization_id", "run_id", "project_id", "status", "waiting_step_id", "last_sequence", "observed_at"],
        ["operation_timeline"] = ["sequence", "timeline_id", "organization_id", "operation_id", "entity_type", "entity_id", "event_type", "actor_type", "actor_id", "summary_code", "metadata_json", "occurred_at"],
        ["operation_type_versions"] = ["organization_id", "type_key", "version", "label", "description", "schema_json", "state", "created_at", "updated_at", "published_at", "disabled_at"],
        ["operations"] = ["operation_id", "organization_id", "operation_type_key", "operation_type_version", "title", "description", "state", "priority", "coordinator_user_id", "party_id", "fields_json", "outcome_code", "cancellation_reason_code", "created_at", "updated_at", "closed_at", "cancelled_at"],
        ["operations_idempotency_keys"] = ["organization_id", "idempotency_key", "request_fingerprint", "response_status", "response_content_type", "response_location", "response_body", "resource_id", "created_at"],
        ["operations_outbox"] = ["organization_id", "outbox_id", "source_type", "source_id", "operation_id", "work_item_id", "project_id", "workflow_id", "workflow_version", "inputs_json", "provider", "model", "connections_json", "request_key", "actor_type", "actor_id", "actor_name", "actor_user_id", "actor_service_identity_id", "actor_agent_id", "actor_scopes_json", "status", "attempts", "lease_owner", "lease_expires_at", "next_attempt_at", "last_error", "run_id", "created_at", "updated_at", "dispatched_at"],
        ["operations_report_outbox"] = ["organization_id", "outbox_id", "rule_run_id", "rule_id", "rule_version", "action_index", "request_key", "project_id", "report_key", "definition_version", "template_key", "template_version", "format", "parameters_json", "time_zone", "locale", "triggered_at", "authority_user_id", "status", "attempts", "lease_owner", "lease_expires_at", "next_attempt_at", "last_error_code", "generation_id", "created_at", "updated_at", "dispatched_at"],
        ["operations_saved_views"] = ["organization_id", "view_id", "owner_user_id", "name", "view_type", "filters_json", "display_json", "shared", "version", "created_at", "updated_at"],
        ["organization_time_zones"] = ["organization_id", "time_zone", "updated_at", "updated_by_user_id"],
        ["parties"] = ["party_id", "organization_id", "display_name", "kind", "contact_reference", "linked_record_id", "created_at", "updated_at"],
        ["queue_members"] = ["organization_id", "queue_id", "user_id", "created_at"],
        ["queues"] = ["queue_id", "organization_id", "name", "description", "status", "created_at", "updated_at", "disabled_at"],
        ["record_index"] = ["organization_id", "record_id", "field_name", "value_text"],
        ["record_relations"] = ["organization_id", "record_id", "relation_name", "target_type", "target_id", "target_type_key", "created_at"],
        ["record_type_versions"] = ["organization_id", "type_key", "version", "label", "description", "schema_json", "state", "created_at", "updated_at", "published_at", "disabled_at"],
        ["records"] = ["record_id", "organization_id", "record_type_key", "record_type_version", "operation_id", "state", "fields_json", "owner_user_id", "created_at", "updated_at"],
        ["reservation_sets"] = ["reservation_set_id", "organization_id", "status", "version", "operation_id", "commitment_id", "work_item_id", "hold_expires_at", "created_at", "updated_at", "cancelled_at", "fulfilled_at", "no_show_at"],
        ["reservations"] = ["reservation_id", "organization_id", "reservation_set_id", "resource_id", "resource_type_id", "operation_id", "commitment_id", "work_item_id", "quantity", "start_at", "end_at", "blocked_start_at", "blocked_end_at", "status", "version", "hold_expires_at", "setup_buffer_seconds", "teardown_buffer_seconds", "min_gap_seconds", "created_at", "updated_at"],
        ["resource_types"] = ["resource_type_id", "organization_id", "type_key", "name", "description", "capacity_shape", "max_capacity", "default_capacity", "allow_same_operation_overlap", "default_setup_buffer_seconds", "default_teardown_buffer_seconds", "default_min_gap_seconds", "version", "created_at", "updated_at"],
        ["resources"] = ["resource_id", "organization_id", "resource_type_id", "name", "description", "status", "time_zone", "calendar_id", "reference_type", "reference_id", "capacity", "location", "weekly_windows_json", "exceptions_json", "setup_buffer_seconds", "teardown_buffer_seconds", "min_gap_seconds", "allow_same_operation_overlap", "version", "created_at", "updated_at"],
        ["rule_event_cursors"] = ["organization_id", "last_sequence", "updated_at"],
        ["rule_run_actions"] = ["rule_run_action_id", "organization_id", "rule_run_id", "action_index", "action_kind", "status", "target_type", "target_id", "result_code", "result_json", "created_at", "updated_at"],
        ["rule_runs"] = ["rule_run_id", "organization_id", "rule_id", "rule_version", "trigger_id", "event_id", "event_sequence", "trigger_or_event_key", "state_read_at", "status", "outcome", "action_results_json", "attempt_count", "failure_code", "automation_identity_id", "claim_owner", "lease_token", "lease_expires_at", "exception_work_item_id", "created_at", "updated_at"],
        ["rule_versions"] = ["organization_id", "rule_id", "version", "name", "description", "trigger_json", "conditions_json", "actions_json", "automation_identity_id", "catalogue_version", "created_at", "reporting_authority_user_id"],
        ["rules"] = ["rule_id", "organization_id", "owner_user_id", "name", "description", "status", "current_version", "created_at", "updated_at"],
        ["schema_migrations"] = ["version", "name", "applied_at"],
        ["team_members"] = ["organization_id", "team_id", "user_id", "created_at"],
        ["teams"] = ["team_id", "organization_id", "name", "description", "status", "created_at", "updated_at", "disabled_at"],
        ["trigger_fires"] = ["trigger_fire_id", "organization_id", "trigger_id", "scheduled_for", "status", "rule_run_id", "lease_token", "failure_code", "outcome", "created_at", "updated_at"],
        ["triggers"] = ["trigger_id", "organization_id", "rule_id", "rule_version", "kind", "enabled", "created_at", "updated_at", "next_due_at", "last_fired_at", "status", "catch_up_policy", "catch_up_limit", "retry_max_attempts", "retry_base_seconds", "claimed_by", "claimed_at", "claimed_scheduled_for", "lease_token", "lease_expires_at", "attempt_count", "failure_code", "last_outcome", "scheduled_reference_at", "last_skipped_count", "last_skipped_first_for", "last_skipped_last_for", "catch_up_remaining"],
        ["work_item_decisions"] = ["decision_id", "organization_id", "work_item_id", "operation_id", "prompt", "due_at", "status", "outcome", "note", "decider_user_id", "created_by_user_id", "created_at", "updated_at", "decided_at"],
        ["work_item_dependencies"] = ["organization_id", "work_item_id", "depends_on_work_item_id", "created_by_user_id", "created_at"],
        ["work_item_events"] = ["sequence", "event_id", "organization_id", "work_item_id", "operation_id", "event_type", "actor_type", "actor_id", "summary_code", "metadata_json", "occurred_at"],
        ["work_items"] = ["work_item_id", "organization_id", "operation_id", "queue_id", "kind", "title", "description", "status", "priority", "assignee_type", "assignee_id", "due_at", "completion_criteria_json", "blocked_reason_code", "cancellation_reason_code", "version", "created_at", "updated_at", "completed_at", "cancelled_at"],
    };

    internal static readonly string[] RequiredTables =
    [
        "automation_identity_designations",
        "business_event_duplicates",
        "business_event_maintenance",
        "business_events",
        "calendars",
        "commitment_breaches",
        "commitment_risk_policies",
        "commitments",
        "integration_action_exceptions",
        "integration_action_outbox",
        "integration_connection_grants",
        "integration_connections",
        "integration_inbound_endpoints",
        "integration_inbound_receipts",
        "operation_links",
        "operation_run_inbox",
        "operation_run_states",
        "operation_timeline",
        "operation_type_versions",
        "operations",
        "operations_idempotency_keys",
        "operations_outbox",
        "operations_report_outbox",
        "operations_saved_views",
        "organization_time_zones",
        "parties",
        "queue_members",
        "queues",
        "record_index",
        "record_relations",
        "record_type_versions",
        "records",
        "reservation_sets",
        "reservations",
        "resource_types",
        "resources",
        "rule_event_cursors",
        "rule_run_actions",
        "rule_runs",
        "rule_versions",
        "rules",
        "schema_migrations",
        "team_members",
        "teams",
        "trigger_fires",
        "triggers",
        "work_item_decisions",
        "work_item_dependencies",
        "work_item_events",
        "work_items",
    ];

    internal static readonly string[] RequiredTriggers =
    [
        "business_events_append_only",
        "business_events_immutable",
        "operation_type_versions_published_immutable",
        "record_type_versions_published_immutable",
        "rule_versions_append_only",
        "rule_versions_immutable",
        "work_item_decisions_recorded_immutable",
    ];

    internal static readonly string[] RequiredIndexes =
    [
        "business_events_org_occurred",
        "business_events_org_sequence",
        "business_events_org_source_sequence",
        "business_events_org_subject_sequence",
        "business_events_org_type_sequence",
        "calendars_org_name",
        "commitment_breaches_org",
        "commitments_org_calendar",
        "commitments_org_due",
        "commitments_org_operation",
        "commitments_org_state",
        "integration_actions_org_status",
        "integration_connections_org_status",
        "integration_endpoints_org_connection",
        "integration_exceptions_org_status",
        "integration_grants_org_connection",
        "integration_receipts_dedupe",
        "integration_receipts_org_endpoint_time",
        "operation_links_org_operation",
        "operation_links_org_source",
        "operation_links_unique_target",
        "operation_run_inbox_run",
        "operation_run_states_org_status",
        "operation_timeline_org_operation",
        "operation_timeline_org_operation_sequence",
        "operation_timeline_org_sequence",
        "operation_type_versions_org_state",
        "operations_idempotency_keys_created_at",
        "operations_org_state",
        "operations_org_updated",
        "operations_outbox_due",
        "operations_outbox_operation",
        "operations_outbox_run",
        "operations_outbox_source",
        "operations_report_outbox_due",
        "operations_report_outbox_rule_run",
        "operations_saved_views_org_owner",
        "operations_saved_views_org_type",
        "parties_org_name",
        "queues_org_status",
        "record_index_org_field",
        "record_relations_org_target",
        "record_type_versions_org_state",
        "records_org_operation",
        "records_org_type",
        "reservation_sets_org_commitment",
        "reservation_sets_org_hold_expiry",
        "reservation_sets_org_operation",
        "reservation_sets_org_status",
        "reservation_sets_org_updated",
        "reservation_sets_org_work_item",
        "reservations_org_resource",
        "reservations_org_resource_blocked",
        "reservations_org_resource_status_interval",
        "reservations_org_set",
        "resource_types_org_name",
        "resources_org_calendar",
        "resources_org_name",
        "resources_org_status",
        "resources_org_type",
        "rule_run_actions_run",
        "rule_runs_org_created",
        "rule_runs_status_lease",
        "rules_org_updated",
        "teams_org_status",
        "trigger_fires_org",
        "triggers_due",
        "triggers_lease",
        "triggers_org_enabled",
        "triggers_org_rule",
        "work_item_decisions_one_open",
        "work_item_decisions_org_item",
        "work_item_decisions_org_status_due",
        "work_item_dependencies_org_target",
        "work_item_events_org_item",
        "work_items_org_assignee",
        "work_items_org_due",
        "work_items_org_operation",
        "work_items_org_queue",
        "work_items_org_status",
        "work_items_org_updated",
    ];

    // SHA-256 of normalized sqlite_master DDL for all reviewed v15 objects
    // (type, name and normalized SQL ordered by type and name). Any change to
    // a CHECK, primary key, unique constraint, index, trigger body or column
    // definition changes this fingerprint and fails closed.
    internal const string ExpectedSchemaSha256 =
        "b831d245264a7a58dff726986bf02f970425a090cdaffc0672017e49642f4067";

    internal static async Task<StoryForgeLegacyBaselineCheck> ValidateAsync(
        SqliteConnection connection,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            var actualTables = await ReadNamesAsync(connection, "table", cancellationToken).ConfigureAwait(false);
            var requiredTableSet = new HashSet<string>(RequiredTables, StringComparer.Ordinal);
            foreach (var table in RequiredTables)
            {
                if (!actualTables.Contains(table))
                {
                    return StoryForgeLegacyBaselineCheck.Fail($"A required table is missing: {table}.");
                }
            }

            foreach (var table in actualTables.OrderBy(item => item, StringComparer.Ordinal))
            {
                if (!requiredTableSet.Contains(table) || !RequiredColumns.ContainsKey(table))
                {
                    return StoryForgeLegacyBaselineCheck.Fail($"An unexpected table is present: {table}.");
                }
            }

            foreach (var (table, columns) in RequiredColumns)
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

            var actualTriggers = await ReadNamesAsync(connection, "trigger", cancellationToken).ConfigureAwait(false);
            if (!actualTriggers.SetEquals(RequiredTriggers))
            {
                return StoryForgeLegacyBaselineCheck.Fail("The required trigger set is missing or changed.");
            }

            var actualIndexes = await ReadNamesAsync(connection, "index", cancellationToken).ConfigureAwait(false);
            if (!actualIndexes.SetEquals(RequiredIndexes))
            {
                return StoryForgeLegacyBaselineCheck.Fail("The required index set is missing or changed.");
            }

            var fingerprint = await ComputeSchemaSha256Async(connection, cancellationToken).ConfigureAwait(false);
            if (!string.Equals(fingerprint, ExpectedSchemaSha256, StringComparison.Ordinal))
            {
                return StoryForgeLegacyBaselineCheck.Fail(
                    "The database schema does not match the reviewed v15 schema.");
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
