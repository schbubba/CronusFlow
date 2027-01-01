using Microsoft.Data.Sqlite;
using CronusFlow.Organization.Data;
using CronusFlow.Workforce.Data;

namespace CronusFlow.App.Web.Settings;

/// <summary>
/// Verifies restored Workforce and Organization module logical references,
/// including the cross-database links that SQLite foreign keys cannot enforce.
/// This catches orphan rows injected into a backup before restore commits it.
/// </summary>
internal sealed partial class FullInstanceBackupService
{
    private const char ReferenceSeparator = '\u001f';

    private static void VerifyWorkforceAndGovernanceReferences(string payload)
    {
        var appPath = Path.Combine(payload, "app.db");
        var organizationPath = Path.Combine(
            payload,
            OrganizationModuleDatabase.DatabaseFileName);
        var workforcePath = Path.Combine(
            payload,
            WorkforceModuleDatabase.DatabaseFileName);

        var userIds = LoadUnscopedIds(appPath, "users", "user_id");
        var serviceIdentityIds = LoadScopedIds(
            appPath,
            "service_identities",
            "service_identity_id");

        var unitIds = LoadScopedIds(organizationPath, "organization_units", "unit_id");
        var responsibilityIds = LoadScopedIds(
            organizationPath,
            "responsibility_definitions",
            "responsibility_id");
        var roleIds = LoadScopedIds(organizationPath, "organizational_roles", "org_role_id");
        var authorityIds = LoadScopedIds(
            organizationPath,
            "approval_authorities",
            "authority_id");

        var memberIds = LoadScopedIds(workforcePath, "human_members", "member_id");
        var agentIds = LoadScopedIds(workforcePath, "workforce_agents", "agent_id");
        var positionIds = LoadScopedIds(workforcePath, "positions", "position_id");

        if (File.Exists(organizationPath))
        {
            using var organization = OpenReadOnly(organizationPath);
            EnsureScopedReferences(
                organization,
                "organization_units",
                "parent_unit_id",
                unitIds,
                "The restored organization data contains a unit whose parent is missing.");
            EnsureScopedReferences(
                organization,
                "organization_unit_closure",
                "ancestor_unit_id",
                unitIds,
                "The restored organization closure contains an ancestor unit that is missing.");
            EnsureScopedReferences(
                organization,
                "organization_unit_closure",
                "descendant_unit_id",
                unitIds,
                "The restored organization closure contains a descendant unit that is missing.");
            EnsureScopedReferences(
                organization,
                "organization_unit_history",
                "unit_id",
                unitIds,
                "The restored organization history contains a unit that is missing.");
            VerifyOrganizationUnitClosureTopology(organization);
            EnsureScopedReferences(
                organization,
                "organizational_role_authorities",
                "org_role_id",
                roleIds,
                "The restored governance data contains a role authority whose role is missing.");
            EnsureScopedReferences(
                organization,
                "organizational_role_authorities",
                "authority_id",
                authorityIds,
                "The restored governance data contains a role authority whose authority is missing.");
            EnsureScopedReferences(
                organization,
                "organizational_role_responsibilities",
                "org_role_id",
                roleIds,
                "The restored governance data contains a role responsibility whose role is missing.");
            EnsureScopedReferences(
                organization,
                "organizational_role_responsibilities",
                "responsibility_id",
                responsibilityIds,
                "The restored governance data contains a role responsibility whose definition is missing.");
            EnsureScopedReferences(
                organization,
                "organizational_role_assignments",
                "org_role_id",
                roleIds,
                "The restored governance data contains a role assignment whose role is missing.");
            EnsureScopedReferences(
                organization,
                "organizational_role_assignments",
                "scope_unit_id",
                unitIds,
                "The restored governance data contains a role assignment whose unit is missing.");
            EnsureScopedReferences(
                organization,
                "organizational_role_assignments",
                "human_member_id",
                memberIds,
                "The restored governance data contains a role assignment whose human member is missing.");
            EnsureScopedReferences(
                organization,
                "organizational_role_assignments",
                "agent_id",
                agentIds,
                "The restored governance data contains a role assignment whose agent is missing.");
            EnsureScopedReferences(
                organization,
                "responsibility_assignments",
                "responsibility_id",
                responsibilityIds,
                "The restored governance data contains a responsibility assignment whose definition is missing.");
            EnsureScopedReferences(
                organization,
                "responsibility_assignments",
                "org_role_id",
                roleIds,
                "The restored governance data contains a responsibility assignment whose role is missing.");
            EnsureScopedReferences(
                organization,
                "responsibility_assignments",
                "scope_unit_id",
                unitIds,
                "The restored governance data contains a responsibility assignment whose unit is missing.");
            EnsureScopedReferences(
                organization,
                "responsibility_assignments",
                "position_id",
                positionIds,
                "The restored governance data contains a responsibility assignment whose position is missing.");
            EnsureScopedReferences(
                organization,
                "responsibility_assignments",
                "human_member_id",
                memberIds,
                "The restored governance data contains a responsibility assignment whose human member is missing.");
            EnsureScopedReferences(
                organization,
                "responsibility_assignments",
                "agent_id",
                agentIds,
                "The restored governance data contains a responsibility assignment whose agent is missing.");
        }

        if (!File.Exists(workforcePath))
        {
            return;
        }

        var jobDefinitionIds = LoadScopedIds(
            workforcePath,
            "job_definitions",
            "job_definition_id");
        var jobVersionIds = LoadScopedIds(
            workforcePath,
            "job_definition_versions",
            "job_version_id");
        var definitionIds = LoadScopedIds(
            workforcePath,
            "agent_definitions",
            "definition_id");
        var bridgeRunIds = LoadScopedIds(
            workforcePath,
            "workforce_bridge_runs",
            "run_id");

        using var workforce = OpenReadOnly(workforcePath);
        EnsureUnscopedReferences(
            workforce,
            "human_members",
            "user_id",
            userIds,
            "The restored workforce data contains a member whose login user is missing.");
        EnsureScopedReferences(
            workforce,
            "member_engagements",
            "member_id",
            memberIds,
            "The restored workforce data contains an engagement whose member is missing.");
        EnsureScopedReferences(
            workforce,
            "member_contact_points",
            "member_id",
            memberIds,
            "The restored workforce data contains a contact point whose member is missing.");
        EnsureScopedReferences(
            workforce,
            "workforce_agents",
            "definition_id",
            definitionIds,
            "The restored workforce data contains an agent whose definition is missing.");
        EnsureScopedReferences(
            workforce,
            "workforce_agents",
            "superseded_by_agent_id",
            agentIds,
            "The restored workforce data contains an agent whose successor is missing.");
        EnsureScopedReferences(
            workforce,
            "agent_capabilities",
            "agent_id",
            agentIds,
            "The restored workforce data contains a capability whose agent is missing.");
        EnsureScopedReferences(
            workforce,
            "agent_service_bindings",
            "agent_id",
            agentIds,
            "The restored workforce data contains a service binding whose agent is missing.");
        EnsureScopedReferences(
            workforce,
            "agent_service_bindings",
            "service_identity_id",
            serviceIdentityIds,
            "The restored workforce data contains a service binding whose service identity is missing.");
        EnsureScopedReferences(
            workforce,
            "agent_lifecycle_events",
            "agent_id",
            agentIds,
            "The restored workforce data contains a lifecycle event whose agent is missing.");
        EnsureScopedReferences(
            workforce,
            "agent_assignments",
            "agent_id",
            agentIds,
            "The restored workforce data contains an agent assignment whose agent is missing.");
        EnsureScopedReferences(
            workforce,
            "job_definition_versions",
            "job_definition_id",
            jobDefinitionIds,
            "The restored workforce data contains a job version whose definition is missing.");
        EnsureScopedReferences(
            workforce,
            "job_definition_duties",
            "job_version_id",
            jobVersionIds,
            "The restored workforce data contains a job duty whose version is missing.");
        EnsureScopedReferences(
            workforce,
            "positions",
            "job_definition_id",
            jobDefinitionIds,
            "The restored workforce data contains a position whose job definition is missing.");
        EnsureScopedReferences(
            workforce,
            "positions",
            "job_version_id",
            jobVersionIds,
            "The restored workforce data contains a position whose job version is missing.");
        EnsureScopedReferences(
            workforce,
            "positions",
            "unit_id",
            unitIds,
            "The restored workforce data contains a position whose unit is missing.");
        EnsureScopedReferences(
            workforce,
            "positions",
            "supersedes_position_id",
            positionIds,
            "The restored workforce data contains a position whose prior version is missing.");
        EnsureScopedReferences(
            workforce,
            "position_responsibilities",
            "position_id",
            positionIds,
            "The restored workforce data contains a position responsibility whose position is missing.");
        EnsureScopedReferences(
            workforce,
            "position_responsibilities",
            "responsibility_id",
            responsibilityIds,
            "The restored workforce data contains a position responsibility whose definition is missing.");
        EnsureScopedReferences(
            workforce,
            "position_reporting_relationships",
            "position_id",
            positionIds,
            "The restored workforce data contains a reporting line whose position is missing.");
        EnsureScopedReferences(
            workforce,
            "position_reporting_relationships",
            "reports_to_position_id",
            positionIds,
            "The restored workforce data contains a reporting line whose manager position is missing.");
        EnsureScopedReferences(
            workforce,
            "position_assignments",
            "position_id",
            positionIds,
            "The restored workforce data contains a position assignment whose position is missing.");
        EnsureScopedReferences(
            workforce,
            "position_assignments",
            "human_member_id",
            memberIds,
            "The restored workforce data contains a position assignment whose human member is missing.");
        EnsureScopedReferences(
            workforce,
            "position_assignments",
            "agent_id",
            agentIds,
            "The restored workforce data contains a position assignment whose agent is missing.");
        EnsureScopedReferences(
            workforce,
            "member_reporting_lines",
            "reports_human_member_id",
            memberIds,
            "The restored workforce data contains a reporting line whose reporting member is missing.");
        EnsureScopedReferences(
            workforce,
            "member_reporting_lines",
            "reports_agent_id",
            agentIds,
            "The restored workforce data contains a reporting line whose reporting agent is missing.");
        EnsureScopedReferences(
            workforce,
            "member_reporting_lines",
            "manager_human_member_id",
            memberIds,
            "The restored workforce data contains a reporting line whose manager member is missing.");
        EnsureScopedReferences(
            workforce,
            "member_reporting_lines",
            "manager_agent_id",
            agentIds,
            "The restored workforce data contains a reporting line whose manager agent is missing.");
        EnsureScopedReferences(
            workforce,
            "member_reporting_lines",
            "manager_position_id",
            positionIds,
            "The restored workforce data contains a reporting line whose manager position is missing.");
        EnsureScopedReferences(
            workforce,
            "workforce_bridge_records",
            "run_id",
            bridgeRunIds,
            "The restored workforce bridge data contains a record whose run is missing.");
    }

    private static void VerifyOrganizationUnitClosureTopology(SqliteConnection connection)
    {
        if (!TableExists(connection, "organization_units")
            || !ColumnExists(connection, "organization_units", "organization_id")
            || !ColumnExists(connection, "organization_units", "unit_id")
            || !ColumnExists(connection, "organization_units", "parent_unit_id")
            || !TableExists(connection, "organization_unit_closure")
            || !ColumnExists(connection, "organization_unit_closure", "organization_id")
            || !ColumnExists(connection, "organization_unit_closure", "ancestor_unit_id")
            || !ColumnExists(connection, "organization_unit_closure", "descendant_unit_id")
            || !ColumnExists(connection, "organization_unit_closure", "depth"))
        {
            return;
        }

        var parents = new Dictionary<string, string?>(StringComparer.Ordinal);
        using (var units = connection.CreateCommand())
        {
            units.CommandText =
                "SELECT organization_id, unit_id, parent_unit_id FROM organization_units "
                + "WHERE unit_id IS NOT NULL AND trim(unit_id) != '';";
            using var reader = units.ExecuteReader();
            while (reader.Read())
            {
                var organizationId = reader.IsDBNull(0) ? null : reader.GetString(0);
                if (string.IsNullOrWhiteSpace(organizationId) || reader.IsDBNull(1))
                {
                    continue;
                }

                parents[ScopedKey(organizationId, reader.GetString(1))] =
                    reader.IsDBNull(2) ? null : reader.GetString(2);
            }
        }

        var expected = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var unitKey in parents.Keys)
        {
            var separatorIndex = unitKey.IndexOf(ReferenceSeparator);
            var organizationId = unitKey[..separatorIndex];
            var unitId = unitKey[(separatorIndex + 1)..];
            var descendantKey = ScopedKey(organizationId, unitId);
            var currentKey = unitKey;
            var currentUnitId = unitId;
            var depth = 0;
            var visited = new HashSet<string>(StringComparer.Ordinal);
            while (true)
            {
                if (!visited.Add(currentKey))
                {
                    throw new InvalidDataException(
                        "The restored organization unit hierarchy contains a cycle.");
                }

                if (depth > 19)
                {
                    throw new InvalidDataException(
                        "The restored organization unit hierarchy exceeds the maximum depth.");
                }

                expected[ScopedKey(organizationId, currentUnitId)
                    + ReferenceSeparator + descendantKey] = depth;
                var parentUnitId = parents[currentKey];
                if (parentUnitId is null)
                {
                    break;
                }

                currentKey = ScopedKey(organizationId, parentUnitId);
                if (!parents.ContainsKey(currentKey))
                {
                    throw new InvalidDataException(
                        "The restored organization data contains a unit whose parent is missing.");
                }

                currentUnitId = parentUnitId;
                depth++;
            }
        }

        var actual = new Dictionary<string, int>(StringComparer.Ordinal);
        using (var closure = connection.CreateCommand())
        {
            closure.CommandText =
                "SELECT organization_id, ancestor_unit_id, descendant_unit_id, depth "
                + "FROM organization_unit_closure;";
            using var reader = closure.ExecuteReader();
            while (reader.Read())
            {
                if (reader.IsDBNull(0) || reader.IsDBNull(1)
                    || reader.IsDBNull(2) || reader.IsDBNull(3))
                {
                    throw new InvalidDataException(
                        "The restored organization closure contains an incomplete row.");
                }

                var key = ScopedKey(reader.GetString(0), reader.GetString(1))
                    + ReferenceSeparator
                    + ScopedKey(reader.GetString(0), reader.GetString(2));
                if (!expected.TryGetValue(key, out var expectedDepth))
                {
                    throw new InvalidDataException(
                        "The restored organization closure contains an unexpected row.");
                }

                if (reader.GetInt32(3) != expectedDepth)
                {
                    throw new InvalidDataException(
                        "The restored organization closure depth does not match the unit hierarchy.");
                }

                if (!actual.TryAdd(key, expectedDepth))
                {
                    throw new InvalidDataException(
                        "The restored organization closure contains a duplicate row.");
                }
            }
        }

        if (actual.Count != expected.Count)
        {
            throw new InvalidDataException(
                "The restored organization closure is missing a row for a unit ancestor.");
        }
    }

    private static SqliteConnection OpenReadOnly(string path)
    {
        var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = path,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false,
            }.ToString());
        connection.Open();
        return connection;
    }

    private static HashSet<string> LoadUnscopedIds(
        string path,
        string table,
        string idColumn)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        if (!File.Exists(path))
        {
            return ids;
        }

        using var connection = OpenReadOnly(path);
        if (!TableExists(connection, table)
            || !ColumnExists(connection, table, idColumn))
        {
            return ids;
        }

        using var command = connection.CreateCommand();
        command.CommandText =
            $"SELECT \"{idColumn}\" FROM \"{table}\" "
            + $"WHERE \"{idColumn}\" IS NOT NULL AND trim(\"{idColumn}\") != '';";
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            ids.Add(reader.GetString(0));
        }

        return ids;
    }

    private static HashSet<string> LoadScopedIds(
        string path,
        string table,
        string idColumn)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        if (!File.Exists(path))
        {
            return ids;
        }

        using var connection = OpenReadOnly(path);
        if (!TableExists(connection, table)
            || !ColumnExists(connection, table, "organization_id")
            || !ColumnExists(connection, table, idColumn))
        {
            return ids;
        }

        using var command = connection.CreateCommand();
        command.CommandText =
            $"SELECT organization_id, \"{idColumn}\" FROM \"{table}\" "
            + $"WHERE \"{idColumn}\" IS NOT NULL AND trim(\"{idColumn}\") != '';";
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            ids.Add(ScopedKey(reader.GetString(0), reader.GetString(1)));
        }

        return ids;
    }

    private static void EnsureScopedReferences(
        SqliteConnection connection,
        string table,
        string column,
        HashSet<string> parentIds,
        string message)
    {
        if (!TableExists(connection, table)
            || !ColumnExists(connection, table, "organization_id")
            || !ColumnExists(connection, table, column))
        {
            return;
        }

        using var command = connection.CreateCommand();
        command.CommandText =
            $"SELECT organization_id, \"{column}\" FROM \"{table}\" "
            + $"WHERE \"{column}\" IS NOT NULL AND trim(\"{column}\") != '';";
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            if (!parentIds.Contains(
                    ScopedKey(reader.GetString(0), reader.GetString(1))))
            {
                throw new InvalidDataException(message);
            }
        }
    }

    private static void EnsureUnscopedReferences(
        SqliteConnection connection,
        string table,
        string column,
        HashSet<string> parentIds,
        string message)
    {
        if (!TableExists(connection, table)
            || !ColumnExists(connection, table, column))
        {
            return;
        }

        using var command = connection.CreateCommand();
        command.CommandText =
            $"SELECT \"{column}\" FROM \"{table}\" "
            + $"WHERE \"{column}\" IS NOT NULL AND trim(\"{column}\") != '';";
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            if (!parentIds.Contains(reader.GetString(0)))
            {
                throw new InvalidDataException(message);
            }
        }
    }

    private static string ScopedKey(string organizationId, string id) =>
        $"{organizationId}{ReferenceSeparator}{id}";
}
