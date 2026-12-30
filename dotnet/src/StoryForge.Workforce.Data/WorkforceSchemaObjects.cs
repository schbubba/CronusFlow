using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using StoryForge.Data;

namespace StoryForge.Workforce.Data;

/// <summary>Reviewed current-schema validation for workforce.db.</summary>
internal static class WorkforceSchemaObjects
{
    internal static readonly Dictionary<string, string[]> RequiredColumns = new(StringComparer.Ordinal)
    {
        ["human_members"] =
        [
            "member_id", "organization_id", "user_id", "given_name", "family_name",
            "display_name", "status", "primary_engagement_type", "employment_start_date",
            "employment_end_date", "created_at", "updated_at", "row_version",
        ],
        ["member_engagements"] =
        [
            "engagement_id", "organization_id", "member_id", "engagement_type", "status",
            "start_date", "end_date", "job_title_text", "reason_for_ending", "created_at",
            "updated_at", "row_version",
        ],
        ["member_contact_points"] =
        [
            "contact_point_id", "organization_id", "member_id", "kind", "value",
            "is_primary", "created_at", "updated_at",
        ],
        ["agent_definitions"] =
        [
            "definition_id", "organization_id", "definition_key", "name", "purpose",
            "definition_version", "status", "created_at", "updated_at", "row_version",
        ],
        ["workforce_agents"] =
        [
            "agent_id", "organization_id", "definition_id", "display_name", "lifecycle",
            "configuration_revision", "operational_status", "suspended_reason",
            "effective_from", "retired_at", "superseded_by_agent_id", "created_at",
            "updated_at", "row_version",
        ],
        ["agent_capabilities"] =
        [
            "capability_id", "organization_id", "agent_id", "capability_code", "created_at",
        ],
        ["agent_service_bindings"] =
        [
            "binding_id", "organization_id", "agent_id", "service_identity_id",
            "binding_role", "bound_at", "unbound_at", "bound_by",
        ],
        ["agent_lifecycle_events"] =
        [
            "event_id", "organization_id", "agent_id", "event_type", "reason",
            "actor_principal_id", "occurred_at",
        ],
        ["agent_assignments"] =
        [
            "agent_assignment_id", "organization_id", "agent_id", "target_kind",
            "target_id", "effective_from", "effective_to", "status", "assigned_by",
            "created_at", "updated_at", "row_version",
        ],
        ["job_definitions"] =
        [
            "job_definition_id", "organization_id", "code", "job_family", "status",
            "source_template_version_id", "source_template_element_key",
            "created_at", "updated_at", "row_version",
        ],
        ["job_definition_versions"] =
        [
            "job_version_id", "organization_id", "job_definition_id", "version_no",
            "title", "level", "summary", "qualifications", "effective_from",
            "effective_to", "status", "source_template_version_id",
            "source_template_element_key", "created_at", "updated_at", "row_version",
        ],
        ["job_definition_duties"] =
        [
            "duty_id", "organization_id", "job_version_id", "description", "sort_order",
        ],
        ["positions"] =
        [
            "position_id", "organization_id", "unit_id", "job_definition_id",
            "job_version_id", "code", "title_override", "level_override", "headcount",
            "engagement_types_allowed", "status", "effective_from", "effective_to",
            "closed_at", "supersedes_position_id", "source_template_version_id",
            "source_template_element_key", "created_at", "updated_at", "row_version",
        ],
        ["position_responsibilities"] =
        [
            "position_responsibility_id", "organization_id", "position_id",
            "responsibility_id", "weight", "effective_from", "effective_to", "created_at",
        ],
        ["position_reporting_relationships"] =
        [
            "position_reporting_id", "organization_id", "position_id",
            "reports_to_position_id", "relationship_type", "effective_from", "effective_to",
            "created_at", "row_version",
        ],
        ["position_assignments"] =
        [
            "assignment_id", "organization_id", "position_id", "holder_kind",
            "human_member_id", "agent_id", "assignment_type", "start_date", "end_date",
            "status", "source", "assigned_by_principal_id", "notes", "created_at",
            "updated_at", "row_version",
        ],
        ["member_reporting_lines"] =
        [
            "reporting_line_id", "organization_id", "reports_kind",
            "reports_human_member_id", "reports_agent_id", "manager_kind",
            "manager_human_member_id", "manager_agent_id", "manager_position_id",
            "relationship_type", "effective_from", "effective_to", "notes", "created_at",
            "updated_at", "row_version",
        ],
        ["workforce_bridge_runs"] =
        [
            "run_id", "organization_id", "mode", "status", "actor_principal_id",
            "started_at", "completed_at", "summary_json",
        ],
        ["workforce_bridge_records"] =
        [
            "record_id", "run_id", "organization_id", "entity_type", "entity_id",
            "source_kind", "source_id", "created_at",
        ],
    };

    internal static readonly Dictionary<string, string[]> RequiredTableFragments =
        new(StringComparer.Ordinal)
        {
            ["human_members"] =
            [
                "PRIMARY KEY (member_id)",
                "UNIQUE (organization_id, member_id)",
                "status IN ('pending', 'active', 'on_leave', 'ended')",
                "employment_end_date IS NULL OR employment_start_date IS NULL OR employment_end_date >= employment_start_date",
                "row_version INTEGER NOT NULL DEFAULT 1 CHECK (row_version > 0)",
            ],
            ["member_engagements"] =
            [
                "PRIMARY KEY (engagement_id)",
                "FOREIGN KEY (organization_id, member_id) REFERENCES human_members (organization_id, member_id)",
                "engagement_type IN ('employee', 'contractor', 'intern', 'volunteer', 'consultant', 'other')",
                "status IN ('future', 'active', 'ended', 'cancelled')",
                "end_date IS NULL OR end_date >= start_date",
            ],
            ["member_contact_points"] =
            [
                "PRIMARY KEY (contact_point_id)",
                "FOREIGN KEY (organization_id, member_id) REFERENCES human_members (organization_id, member_id)",
                "kind IN ('work_email', 'work_phone', 'mobile', 'address', 'other')",
                "is_primary INTEGER NOT NULL DEFAULT 0 CHECK (is_primary IN (0, 1))",
            ],
            ["agent_definitions"] =
            [
                "PRIMARY KEY (definition_id)",
                "purpose TEXT NOT NULL",
                "definition_version TEXT NOT NULL",
                "UNIQUE (organization_id, definition_key, definition_version)",
                "status IN ('draft', 'published', 'deprecated')",
            ],
            ["workforce_agents"] =
            [
                "PRIMARY KEY (agent_id)",
                "FOREIGN KEY (organization_id, definition_id) REFERENCES agent_definitions (organization_id, definition_id)",
                "FOREIGN KEY (organization_id, superseded_by_agent_id) REFERENCES workforce_agents (organization_id, agent_id)",
                "lifecycle IN ('provisioned', 'active', 'suspended', 'retired')",
                "operational_status IN ('available', 'busy', 'degraded', 'offline', 'disabled')",
                "superseded_by_agent_id IS NULL OR superseded_by_agent_id <> agent_id",
            ],
            ["agent_capabilities"] =
            [
                "PRIMARY KEY (capability_id)",
                "FOREIGN KEY (organization_id, agent_id) REFERENCES workforce_agents (organization_id, agent_id)",
                "UNIQUE (organization_id, agent_id, capability_code)",
            ],
            ["agent_service_bindings"] =
            [
                "PRIMARY KEY (binding_id)",
                "FOREIGN KEY (organization_id, agent_id) REFERENCES workforce_agents (organization_id, agent_id)",
                "binding_role IN ('execution', 'reporting', 'other')",
                "unbound_at IS NULL OR unbound_at >= bound_at",
            ],
            ["agent_lifecycle_events"] =
            [
                "PRIMARY KEY (event_id)",
                "FOREIGN KEY (organization_id, agent_id) REFERENCES workforce_agents (organization_id, agent_id)",
                "event_type IN ('provisioned', 'activated', 'suspended', 'resumed', 'retired', 'replaced', 'configuration_changed', 'capability_changed')",
            ],
            ["agent_assignments"] =
            [
                "PRIMARY KEY (agent_assignment_id)",
                "FOREIGN KEY (organization_id, agent_id) REFERENCES workforce_agents (organization_id, agent_id)",
                "target_kind IN ('position', 'unit', 'project', 'workflow')",
                "status IN ('active', 'ended', 'cancelled')",
                "effective_to IS NULL OR effective_to >= effective_from",
            ],
            ["job_definitions"] =
            [
                "PRIMARY KEY (job_definition_id)",
                "UNIQUE (organization_id, code)",
                "status IN ('active', 'archived')",
            ],
            ["job_definition_versions"] =
            [
                "PRIMARY KEY (job_version_id)",
                "FOREIGN KEY (organization_id, job_definition_id) REFERENCES job_definitions (organization_id, job_definition_id)",
                "UNIQUE (job_definition_id, version_no)",
                "status IN ('draft', 'active', 'retired')",
                "effective_to IS NULL OR effective_to >= effective_from",
            ],
            ["job_definition_duties"] =
            [
                "PRIMARY KEY (duty_id)",
                "FOREIGN KEY (organization_id, job_version_id) REFERENCES job_definition_versions (organization_id, job_version_id)",
                "UNIQUE (job_version_id, sort_order)",
            ],
            ["positions"] =
            [
                "PRIMARY KEY (position_id)",
                "UNIQUE (organization_id, position_id)",
                "FOREIGN KEY (organization_id, job_definition_id) REFERENCES job_definitions (organization_id, job_definition_id)",
                "FOREIGN KEY (organization_id, job_version_id) REFERENCES job_definition_versions (organization_id, job_version_id)",
                "FOREIGN KEY (organization_id, supersedes_position_id) REFERENCES positions (organization_id, position_id)",
                "headcount >= 1",
                "status IN ('approved', 'active', 'frozen', 'closed')",
                "supersedes_position_id IS NULL OR supersedes_position_id <> position_id",
                "effective_to IS NULL OR effective_to > effective_from",
                "row_version INTEGER NOT NULL DEFAULT 1 CHECK (row_version > 0)",
            ],
            ["position_responsibilities"] =
            [
                "PRIMARY KEY (position_responsibility_id)",
                "FOREIGN KEY (organization_id, position_id) REFERENCES positions (organization_id, position_id)",
                "weight IS NULL OR weight >= 0",
                "effective_to IS NULL OR effective_to > effective_from",
            ],
            ["position_reporting_relationships"] =
            [
                "PRIMARY KEY (position_reporting_id)",
                "FOREIGN KEY (organization_id, position_id) REFERENCES positions (organization_id, position_id)",
                "FOREIGN KEY (organization_id, reports_to_position_id) REFERENCES positions (organization_id, position_id)",
                "relationship_type IN ('administrative', 'functional', 'dotted')",
                "position_id <> reports_to_position_id",
                "effective_to IS NULL OR effective_to > effective_from",
                "row_version INTEGER NOT NULL DEFAULT 1 CHECK (row_version > 0)",
            ],
            ["position_assignments"] =
            [
                "PRIMARY KEY (assignment_id)",
                "FOREIGN KEY (organization_id, position_id) REFERENCES positions (organization_id, position_id)",
                "holder_kind IN ('human', 'agent')",
                "assignment_type IN ('primary', 'temporary', 'acting', 'concurrent', 'deputy')",
                "status IN ('planned', 'active', 'ended', 'cancelled')",
                "source IN ('direct', 'template')",
                "(holder_kind = 'human' AND human_member_id IS NOT NULL AND agent_id IS NULL)",
                "end_date IS NULL OR end_date >= start_date",
                "row_version INTEGER NOT NULL DEFAULT 1 CHECK (row_version > 0)",
            ],
            ["member_reporting_lines"] =
            [
                "PRIMARY KEY (reporting_line_id)",
                "reports_kind IN ('human', 'agent')",
                "manager_kind IN ('human', 'agent', 'position')",
                "relationship_type IN ('administrative', 'functional', 'dotted')",
                "reports_human_member_id IS NOT NULL",
                "manager_position_id IS NOT NULL",
                "effective_to IS NULL OR effective_to > effective_from",
                "row_version INTEGER NOT NULL DEFAULT 1 CHECK (row_version > 0)",
            ],
            ["workforce_bridge_runs"] =
            [
                "PRIMARY KEY (run_id)",
                "mode IN ('preview', 'apply', 'revert')",
                "status IN ('completed', 'failed')",
            ],
            ["workforce_bridge_records"] =
            [
                "PRIMARY KEY (record_id)",
                "run_id TEXT NOT NULL REFERENCES workforce_bridge_runs (run_id)",
                "UNIQUE (entity_type, entity_id)",
                "UNIQUE (entity_type, source_kind, source_id)",
            ],
        };

    internal static readonly Dictionary<string, string[]> RequiredIndexes = new(StringComparer.Ordinal)
    {
        ["human_members_active_user"] =
            ["ON human_members (organization_id, user_id)", "WHERE user_id IS NOT NULL AND status <> 'ended'"],
        ["member_contact_points_primary"] =
            ["ON member_contact_points (organization_id, member_id, kind)", "WHERE is_primary = 1"],
        ["agent_definitions_key"] =
            ["ON agent_definitions (organization_id, definition_key)"],
        ["workforce_bridge_records_org"] =
            ["ON workforce_bridge_records (organization_id, entity_type)"],
        ["agent_service_bindings_active_service"] =
            ["ON agent_service_bindings (service_identity_id)", "WHERE unbound_at IS NULL"],
        ["agent_service_bindings_active_role"] =
            ["ON agent_service_bindings (organization_id, agent_id, binding_role)", "WHERE unbound_at IS NULL"],
        ["job_definition_versions_open_active"] =
            ["ON job_definition_versions (organization_id, job_definition_id)", "WHERE status = 'active' AND effective_to IS NULL"],
        ["positions_open_code"] =
            ["ON positions (organization_id, code)", "WHERE status IN ('approved', 'active', 'frozen')"],
        ["position_responsibilities_open"] =
            ["ON position_responsibilities (position_id, responsibility_id)", "WHERE effective_to IS NULL"],
        ["position_reporting_relationships_open_admin"] =
            ["ON position_reporting_relationships (organization_id, position_id)", "WHERE relationship_type = 'administrative' AND effective_to IS NULL"],
        ["position_assignments_position_status"] =
            ["ON position_assignments (organization_id, position_id, status)"],
        ["member_reporting_lines_open_admin_human"] =
            ["ON member_reporting_lines (organization_id, reports_human_member_id)", "WHERE reports_kind = 'human'", "relationship_type = 'administrative'", "effective_to IS NULL"],
        ["member_reporting_lines_open_admin_agent"] =
            ["ON member_reporting_lines (organization_id, reports_agent_id)", "WHERE reports_kind = 'agent'", "relationship_type = 'administrative'", "effective_to IS NULL"],
    };

    internal static readonly string[] RequiredTriggers =
    [
        "agent_lifecycle_events_no_update",
        "agent_lifecycle_events_no_delete",
    ];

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

            foreach (var trigger in RequiredTriggers)
            {
                if (!await ExistsAsync(connection, "trigger", trigger, cancellationToken).ConfigureAwait(false))
                {
                    return StoryForgeLegacyBaselineCheck.Fail(
                        $"A required trigger is missing: {trigger}.");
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
