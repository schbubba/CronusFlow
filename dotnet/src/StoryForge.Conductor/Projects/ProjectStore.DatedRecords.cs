using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using StoryForge.Core.Projects;

namespace StoryForge.Conductor.Projects;

public sealed partial class ProjectStore : IProjectDatedRecordStore
{
    private static readonly JsonSerializerOptions DatedJson =
        new(JsonSerializerDefaults.Web);

    private static readonly TimeSpan IdempotencyLifetime = TimeSpan.FromHours(24);

    private static readonly Dictionary<string, string[]> DatedRecordRequiredColumns = new(StringComparer.Ordinal)
    {
        ["project_milestones"] =
        [
            "milestone_id", "project_id", "title", "description", "due_date", "time_zone",
            "status", "completed_at", "version", "created_at", "updated_at",
        ],
        ["project_deliverable_targets"] =
        [
            "deliverable_target_id", "project_id", "workflow_id", "workflow_version",
            "output_name", "target_date", "time_zone", "version", "created_at", "updated_at",
        ],
        ["project_subresource_idempotency"] =
        [
            "organization_id", "project_id", "actor_user_id", "route_key", "idempotency_key",
            "request_fingerprint", "response_status", "resource_id", "resource_version",
            "response_json", "created_at", "expires_at",
        ],
    };

    private static void ValidateExistingDatedRecordTables(SqliteConnection connection)
    {
        foreach (var (table, required) in DatedRecordRequiredColumns)
        {
            if (!TableExists(connection, table))
            {
                continue;
            }

            var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using (var info = connection.CreateCommand())
            {
                info.CommandText = $"PRAGMA table_info({table})";
                using var reader = info.ExecuteReader();
                while (reader.Read())
                {
                    existing.Add(reader.GetString(1));
                }
            }

            var missing = required.Where(column => !existing.Contains(column)).ToArray();
            if (missing.Length > 0)
            {
                throw new InvalidOperationException(
                    $"The dated record table '{table}' has an incompatible schema; missing columns: {string.Join(", ", missing)}. Recreate the pre-production database.");
            }
        }
    }

    private void EnsureDatedRecordTables(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS project_milestones (
                milestone_id TEXT PRIMARY KEY,
                project_id TEXT NOT NULL,
                title TEXT NOT NULL,
                description TEXT NULL,
                due_date TEXT NOT NULL,
                time_zone TEXT NOT NULL,
                status TEXT NOT NULL CHECK (status IN ('open', 'completed', 'cancelled')),
                completed_at TEXT NULL,
                version INTEGER NOT NULL DEFAULT 1 CHECK (version > 0),
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS project_milestones_project_due
                ON project_milestones (project_id, status, due_date, milestone_id);

            CREATE TABLE IF NOT EXISTS project_deliverable_targets (
                deliverable_target_id TEXT PRIMARY KEY,
                project_id TEXT NOT NULL,
                workflow_id TEXT NOT NULL,
                workflow_version TEXT NOT NULL,
                output_name TEXT NOT NULL,
                target_date TEXT NOT NULL,
                time_zone TEXT NOT NULL,
                version INTEGER NOT NULL DEFAULT 1 CHECK (version > 0),
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL
            );
            CREATE UNIQUE INDEX IF NOT EXISTS project_deliverable_targets_identity
                ON project_deliverable_targets (
                    project_id, workflow_id, workflow_version, output_name);
            CREATE INDEX IF NOT EXISTS project_deliverable_targets_project_due
                ON project_deliverable_targets (
                    project_id, target_date, deliverable_target_id);

            CREATE TABLE IF NOT EXISTS project_subresource_idempotency (
                organization_id TEXT NOT NULL,
                project_id TEXT NOT NULL,
                actor_user_id TEXT NOT NULL,
                route_key TEXT NOT NULL,
                idempotency_key TEXT NOT NULL,
                request_fingerprint TEXT NOT NULL,
                response_status INTEGER NOT NULL,
                resource_id TEXT NULL,
                resource_version INTEGER NULL,
                response_json TEXT NULL,
                created_at TEXT NOT NULL,
                expires_at TEXT NOT NULL
            );
            CREATE UNIQUE INDEX IF NOT EXISTS project_subresource_idempotency_scope
                ON project_subresource_idempotency (
                    organization_id, project_id, actor_user_id, route_key, idempotency_key);
            CREATE INDEX IF NOT EXISTS project_subresource_idempotency_expiry
                ON project_subresource_idempotency (expires_at);
            """;
        command.ExecuteNonQuery();
    }

    public IReadOnlyList<ProjectMilestoneRecord> ListMilestones(
        string projectId,
        int limit = ProjectDatedRecordValidation.MaxListLimit)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT milestone_id, project_id, title, description, due_date,
                   time_zone, status, completed_at, version, created_at, updated_at
            FROM project_milestones
            WHERE project_id = $project
            ORDER BY due_date, milestone_id
            LIMIT $limit;
            """;
        command.Parameters.AddWithValue("$project", projectId);
        command.Parameters.AddWithValue(
            "$limit",
            ProjectDatedRecordValidation.Limit(limit));
        using var reader = command.ExecuteReader();
        var records = new List<ProjectMilestoneRecord>();
        while (reader.Read())
        {
            records.Add(ReadMilestone(reader));
        }

        return records;
    }

    public IReadOnlyList<ProjectDeliverableTargetRecord> ListDeliverableTargets(
        string projectId,
        int limit = ProjectDatedRecordValidation.MaxListLimit)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT deliverable_target_id, project_id, workflow_id, workflow_version,
                   output_name, target_date, time_zone, version, created_at, updated_at
            FROM project_deliverable_targets
            WHERE project_id = $project
            ORDER BY target_date, deliverable_target_id
            LIMIT $limit;
            """;
        command.Parameters.AddWithValue("$project", projectId);
        command.Parameters.AddWithValue(
            "$limit",
            ProjectDatedRecordValidation.Limit(limit));
        using var reader = command.ExecuteReader();
        var records = new List<ProjectDeliverableTargetRecord>();
        while (reader.Read())
        {
            records.Add(ReadDeliverableTarget(reader));
        }

        return records;
    }

}
