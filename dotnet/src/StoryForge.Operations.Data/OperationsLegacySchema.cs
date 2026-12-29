using Microsoft.Data.Sqlite;
using StoryForge.Data;

namespace StoryForge.Operations.Data;

/// <summary>Legacy additive Operations schema prefixes used for upgrade validation.</summary>

internal static class OperationsLegacySchema
{
    private static readonly IReadOnlyDictionary<int, string[]> RequiredTables = new Dictionary<int, string[]>
    {
        [1] = ["operations_idempotency_keys"],
        [2] = ["commitments", "operation_links", "operation_timeline", "operation_type_versions", "operations", "operations_idempotency_keys", "parties", "record_index", "record_relations", "record_type_versions", "records"],
        [3] = ["commitments", "operation_links", "operation_timeline", "operation_type_versions", "operations", "operations_idempotency_keys", "parties", "queue_members", "queues", "record_index", "record_relations", "record_type_versions", "records", "team_members", "teams", "work_item_decisions", "work_item_dependencies", "work_item_events", "work_items"],
        [4] = ["commitments", "operation_links", "operation_timeline", "operation_type_versions", "operations", "operations_idempotency_keys", "parties", "queue_members", "queues", "record_index", "record_relations", "record_type_versions", "records", "team_members", "teams", "work_item_decisions", "work_item_dependencies", "work_item_events", "work_items"],
        [5] = ["commitments", "operation_links", "operation_timeline", "operation_type_versions", "operations", "operations_idempotency_keys", "parties", "queue_members", "queues", "record_index", "record_relations", "record_type_versions", "records", "team_members", "teams", "work_item_decisions", "work_item_dependencies", "work_item_events", "work_items"],
        [6] = ["commitments", "operation_links", "operation_run_inbox", "operation_run_states", "operation_timeline", "operation_type_versions", "operations", "operations_idempotency_keys", "operations_outbox", "parties", "queue_members", "queues", "record_index", "record_relations", "record_type_versions", "records", "team_members", "teams", "work_item_decisions", "work_item_dependencies", "work_item_events", "work_items"],
        [7] = ["business_event_duplicates", "business_event_maintenance", "business_events", "commitments", "operation_links", "operation_run_inbox", "operation_run_states", "operation_timeline", "operation_type_versions", "operations", "operations_idempotency_keys", "operations_outbox", "parties", "queue_members", "queues", "record_index", "record_relations", "record_type_versions", "records", "team_members", "teams", "work_item_decisions", "work_item_dependencies", "work_item_events", "work_items"],
        [8] = ["business_event_duplicates", "business_event_maintenance", "business_events", "commitments", "operation_links", "operation_run_inbox", "operation_run_states", "operation_timeline", "operation_type_versions", "operations", "operations_idempotency_keys", "operations_outbox", "parties", "queue_members", "queues", "record_index", "record_relations", "record_type_versions", "records", "rule_versions", "rules", "team_members", "teams", "triggers", "work_item_decisions", "work_item_dependencies", "work_item_events", "work_items"],
        [9] = ["automation_identity_designations", "business_event_duplicates", "business_event_maintenance", "business_events", "commitments", "operation_links", "operation_run_inbox", "operation_run_states", "operation_timeline", "operation_type_versions", "operations", "operations_idempotency_keys", "operations_outbox", "parties", "queue_members", "queues", "record_index", "record_relations", "record_type_versions", "records", "rule_event_cursors", "rule_run_actions", "rule_runs", "rule_versions", "rules", "team_members", "teams", "triggers", "work_item_decisions", "work_item_dependencies", "work_item_events", "work_items"],
        [10] = ["automation_identity_designations", "business_event_duplicates", "business_event_maintenance", "business_events", "commitments", "operation_links", "operation_run_inbox", "operation_run_states", "operation_timeline", "operation_type_versions", "operations", "operations_idempotency_keys", "operations_outbox", "parties", "queue_members", "queues", "record_index", "record_relations", "record_type_versions", "records", "rule_event_cursors", "rule_run_actions", "rule_runs", "rule_versions", "rules", "team_members", "teams", "trigger_fires", "triggers", "work_item_decisions", "work_item_dependencies", "work_item_events", "work_items"],
        [11] = ["automation_identity_designations", "business_event_duplicates", "business_event_maintenance", "business_events", "calendars", "commitment_breaches", "commitment_risk_policies", "commitments", "operation_links", "operation_run_inbox", "operation_run_states", "operation_timeline", "operation_type_versions", "operations", "operations_idempotency_keys", "operations_outbox", "organization_time_zones", "parties", "queue_members", "queues", "record_index", "record_relations", "record_type_versions", "records", "rule_event_cursors", "rule_run_actions", "rule_runs", "rule_versions", "rules", "team_members", "teams", "trigger_fires", "triggers", "work_item_decisions", "work_item_dependencies", "work_item_events", "work_items"],
        [12] = ["automation_identity_designations", "business_event_duplicates", "business_event_maintenance", "business_events", "calendars", "commitment_breaches", "commitment_risk_policies", "commitments", "operation_links", "operation_run_inbox", "operation_run_states", "operation_timeline", "operation_type_versions", "operations", "operations_idempotency_keys", "operations_outbox", "organization_time_zones", "parties", "queue_members", "queues", "record_index", "record_relations", "record_type_versions", "records", "reservation_sets", "reservations", "resource_types", "resources", "rule_event_cursors", "rule_run_actions", "rule_runs", "rule_versions", "rules", "team_members", "teams", "trigger_fires", "triggers", "work_item_decisions", "work_item_dependencies", "work_item_events", "work_items"],
        [13] = ["automation_identity_designations", "business_event_duplicates", "business_event_maintenance", "business_events", "calendars", "commitment_breaches", "commitment_risk_policies", "commitments", "integration_action_exceptions", "integration_action_outbox", "integration_connection_grants", "integration_connections", "integration_inbound_endpoints", "integration_inbound_receipts", "operation_links", "operation_run_inbox", "operation_run_states", "operation_timeline", "operation_type_versions", "operations", "operations_idempotency_keys", "operations_outbox", "organization_time_zones", "parties", "queue_members", "queues", "record_index", "record_relations", "record_type_versions", "records", "reservation_sets", "reservations", "resource_types", "resources", "rule_event_cursors", "rule_run_actions", "rule_runs", "rule_versions", "rules", "team_members", "teams", "trigger_fires", "triggers", "work_item_decisions", "work_item_dependencies", "work_item_events", "work_items"],
        [14] = ["automation_identity_designations", "business_event_duplicates", "business_event_maintenance", "business_events", "calendars", "commitment_breaches", "commitment_risk_policies", "commitments", "integration_action_exceptions", "integration_action_outbox", "integration_connection_grants", "integration_connections", "integration_inbound_endpoints", "integration_inbound_receipts", "operation_links", "operation_run_inbox", "operation_run_states", "operation_timeline", "operation_type_versions", "operations", "operations_idempotency_keys", "operations_outbox", "operations_saved_views", "organization_time_zones", "parties", "queue_members", "queues", "record_index", "record_relations", "record_type_versions", "records", "reservation_sets", "reservations", "resource_types", "resources", "rule_event_cursors", "rule_run_actions", "rule_runs", "rule_versions", "rules", "team_members", "teams", "trigger_fires", "triggers", "work_item_decisions", "work_item_dependencies", "work_item_events", "work_items"],
        [15] = ["automation_identity_designations", "business_event_duplicates", "business_event_maintenance", "business_events", "calendars", "commitment_breaches", "commitment_risk_policies", "commitments", "integration_action_exceptions", "integration_action_outbox", "integration_connection_grants", "integration_connections", "integration_inbound_endpoints", "integration_inbound_receipts", "operation_links", "operation_run_inbox", "operation_run_states", "operation_timeline", "operation_type_versions", "operations", "operations_idempotency_keys", "operations_outbox", "operations_report_outbox", "operations_saved_views", "organization_time_zones", "parties", "queue_members", "queues", "record_index", "record_relations", "record_type_versions", "records", "reservation_sets", "reservations", "resource_types", "resources", "rule_event_cursors", "rule_run_actions", "rule_runs", "rule_versions", "rules", "team_members", "teams", "trigger_fires", "triggers", "work_item_decisions", "work_item_dependencies", "work_item_events", "work_items"],
    };

    internal static async Task<StoryForgeLegacyBaselineCheck> ValidateAsync(
        SqliteConnection connection,
        int version,
        CancellationToken cancellationToken)
    {
        if (!RequiredTables.TryGetValue(version, out var tables))
        {
            return StoryForgeLegacyBaselineCheck.Fail("The legacy schema version is unknown.");
        }

        try
        {
            foreach (var table in tables)
            {
                using var command = connection.CreateCommand();
                command.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = $name;";
                command.Parameters.AddWithValue("$name", table);
                var found = Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false));
                if (found == 0)
                {
                    return StoryForgeLegacyBaselineCheck.Fail($"A required table is missing: {table}.");
                }
            }

            return StoryForgeLegacyBaselineCheck.Pass(version);
        }
        catch (SqliteException)
        {
            return StoryForgeLegacyBaselineCheck.Fail("The legacy schema could not be read.");
        }
    }
}
