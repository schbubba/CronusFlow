using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using CronusFlow.Core.Projects;

namespace CronusFlow.Conductor.Projects;

public sealed partial class ProjectStore
{
    private static ProjectMilestoneRecord? FindMilestone(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string projectId,
        string milestoneId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT milestone_id, project_id, title, description, due_date,
                   time_zone, status, completed_at, version, created_at, updated_at
            FROM project_milestones
            WHERE project_id = $project AND milestone_id = $id;
            """;
        command.Parameters.AddWithValue("$project", projectId);
        command.Parameters.AddWithValue("$id", milestoneId);
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadMilestone(reader) : null;
    }

    private static ProjectDeliverableTargetRecord? FindDeliverableTarget(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string projectId,
        string targetId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT deliverable_target_id, project_id, workflow_id, workflow_version,
                   output_name, target_date, time_zone, version, created_at, updated_at
            FROM project_deliverable_targets
            WHERE project_id = $project AND deliverable_target_id = $id;
            """;
        command.Parameters.AddWithValue("$project", projectId);
        command.Parameters.AddWithValue("$id", targetId);
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadDeliverableTarget(reader) : null;
    }

    private static int CountMilestones(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string projectId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText =
            "SELECT COUNT(*) FROM project_milestones WHERE project_id = $project;";
        command.Parameters.AddWithValue("$project", projectId);
        return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    private static int CountDeliverableTargets(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string projectId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText =
            "SELECT COUNT(*) FROM project_deliverable_targets WHERE project_id = $project;";
        command.Parameters.AddWithValue("$project", projectId);
        return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    private static bool DeliverableTargetIdentityExists(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string projectId,
        string workflowId,
        string workflowVersion,
        string outputName)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT COUNT(*) FROM project_deliverable_targets
            WHERE project_id = $project
              AND workflow_id = $workflow
              AND workflow_version = $version
              AND output_name = $output;
            """;
        command.Parameters.AddWithValue("$project", projectId);
        command.Parameters.AddWithValue("$workflow", workflowId);
        command.Parameters.AddWithValue("$version", workflowVersion);
        command.Parameters.AddWithValue("$output", outputName);
        return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture) > 0;
    }

    private static ProjectMilestoneRecord ReadMilestone(SqliteDataReader reader) =>
        new(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.IsDBNull(3) ? null : reader.GetString(3),
            reader.GetString(4),
            reader.GetString(5),
            reader.GetString(6),
            reader.IsDBNull(7) ? null : ParseTimestamp(reader.GetString(7)),
            reader.GetInt32(8),
            ParseTimestamp(reader.GetString(9)),
            ParseTimestamp(reader.GetString(10)));

    private static ProjectDeliverableTargetRecord ReadDeliverableTarget(
        SqliteDataReader reader) =>
        new(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetString(3),
            reader.GetString(4),
            reader.GetString(5),
            reader.GetString(6),
            reader.GetInt32(7),
            ParseTimestamp(reader.GetString(8)),
            ParseTimestamp(reader.GetString(9)));

    private static DateTimeOffset ParseTimestamp(string value) =>
        DateTimeOffset.Parse(
            value,
            CultureInfo.InvariantCulture,
            DateTimeStyles.RoundtripKind);

    private void RollbackMilestoneCreate(
        ProjectSubresourceWriteContext context,
        string milestoneId)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        using (var delete = connection.CreateCommand())
        {
            delete.Transaction = transaction;
            delete.CommandText = """
                DELETE FROM project_milestones
                WHERE project_id = $project AND milestone_id = $id;
                """;
            delete.Parameters.AddWithValue("$project", context.ProjectId);
            delete.Parameters.AddWithValue("$id", milestoneId);
            delete.ExecuteNonQuery();
        }

        DeleteIdempotency(connection, transaction, context);
        transaction.Commit();
    }

    private void RollbackMilestoneUpdate(
        ProjectSubresourceWriteContext context,
        string milestoneId,
        ProjectMilestoneRecord previous)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        RestoreMilestone(connection, transaction, previous);
        DeleteIdempotency(connection, transaction, context);
        transaction.Commit();
    }

    private void RollbackMilestoneDelete(
        ProjectSubresourceWriteContext context,
        ProjectMilestoneRecord previous)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        RestoreMilestone(connection, transaction, previous);
        DeleteIdempotency(connection, transaction, context);
        transaction.Commit();
    }

    private void RollbackTargetCreate(
        ProjectSubresourceWriteContext context,
        string targetId)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        using (var delete = connection.CreateCommand())
        {
            delete.Transaction = transaction;
            delete.CommandText = """
                DELETE FROM project_deliverable_targets
                WHERE project_id = $project AND deliverable_target_id = $id;
                """;
            delete.Parameters.AddWithValue("$project", context.ProjectId);
            delete.Parameters.AddWithValue("$id", targetId);
            delete.ExecuteNonQuery();
        }

        DeleteIdempotency(connection, transaction, context);
        transaction.Commit();
    }

    private void RollbackTargetUpdate(
        ProjectSubresourceWriteContext context,
        string targetId,
        ProjectDeliverableTargetRecord previous)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        RestoreTarget(connection, transaction, previous);
        DeleteIdempotency(connection, transaction, context);
        transaction.Commit();
    }

    private void RollbackTargetDelete(
        ProjectSubresourceWriteContext context,
        ProjectDeliverableTargetRecord previous)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        RestoreTarget(connection, transaction, previous);
        DeleteIdempotency(connection, transaction, context);
        transaction.Commit();
    }

    private static void RestoreMilestone(
        SqliteConnection connection,
        SqliteTransaction transaction,
        ProjectMilestoneRecord previous)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO project_milestones (
                milestone_id, project_id, title, description, due_date, time_zone,
                status, completed_at, version, created_at, updated_at)
            VALUES (
                $id, $project, $title, $description, $due, $zone, $status,
                $completed, $version, $created, $updated)
            ON CONFLICT (milestone_id) DO UPDATE SET
                project_id = excluded.project_id,
                title = excluded.title,
                description = excluded.description,
                due_date = excluded.due_date,
                time_zone = excluded.time_zone,
                status = excluded.status,
                completed_at = excluded.completed_at,
                version = excluded.version,
                created_at = excluded.created_at,
                updated_at = excluded.updated_at;
            """;
        command.Parameters.AddWithValue("$id", previous.MilestoneId);
        command.Parameters.AddWithValue("$project", previous.ProjectId);
        command.Parameters.AddWithValue("$title", previous.Title);
        command.Parameters.AddWithValue(
            "$description",
            (object?)previous.Description ?? DBNull.Value);
        command.Parameters.AddWithValue("$due", previous.DueDate);
        command.Parameters.AddWithValue("$zone", previous.TimeZone);
        command.Parameters.AddWithValue("$status", previous.Status);
        command.Parameters.AddWithValue(
            "$completed",
            previous.CompletedAt.HasValue
                ? Timestamp(previous.CompletedAt.Value)
                : DBNull.Value);
        command.Parameters.AddWithValue("$version", previous.Version);
        command.Parameters.AddWithValue("$created", Timestamp(previous.CreatedAt));
        command.Parameters.AddWithValue("$updated", Timestamp(previous.UpdatedAt));
        command.ExecuteNonQuery();
    }

    private static void RestoreTarget(
        SqliteConnection connection,
        SqliteTransaction transaction,
        ProjectDeliverableTargetRecord previous)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO project_deliverable_targets (
                deliverable_target_id, project_id, workflow_id, workflow_version,
                output_name, target_date, time_zone, version, created_at, updated_at)
            VALUES (
                $id, $project, $workflow, $version, $output, $date, $zone,
                $rowVersion, $created, $updated)
            ON CONFLICT (deliverable_target_id) DO UPDATE SET
                project_id = excluded.project_id,
                workflow_id = excluded.workflow_id,
                workflow_version = excluded.workflow_version,
                output_name = excluded.output_name,
                target_date = excluded.target_date,
                time_zone = excluded.time_zone,
                version = excluded.version,
                created_at = excluded.created_at,
                updated_at = excluded.updated_at;
            """;
        command.Parameters.AddWithValue("$id", previous.DeliverableTargetId);
        command.Parameters.AddWithValue("$project", previous.ProjectId);
        command.Parameters.AddWithValue("$workflow", previous.WorkflowId);
        command.Parameters.AddWithValue("$version", previous.WorkflowVersion);
        command.Parameters.AddWithValue("$output", previous.OutputName);
        command.Parameters.AddWithValue("$date", previous.TargetDate);
        command.Parameters.AddWithValue("$zone", previous.TimeZone);
        command.Parameters.AddWithValue("$rowVersion", previous.Version);
        command.Parameters.AddWithValue("$created", Timestamp(previous.CreatedAt));
        command.Parameters.AddWithValue("$updated", Timestamp(previous.UpdatedAt));
        command.ExecuteNonQuery();
    }

    private static void DeleteIdempotency(
        SqliteConnection connection,
        SqliteTransaction transaction,
        ProjectSubresourceWriteContext context)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            DELETE FROM project_subresource_idempotency
            WHERE organization_id = $org
              AND project_id = $project
              AND actor_user_id = $actor
              AND route_key = $route
              AND idempotency_key = $key;
            """;
        command.Parameters.AddWithValue("$org", context.OrganizationId);
        command.Parameters.AddWithValue("$project", context.ProjectId);
        command.Parameters.AddWithValue("$actor", context.ActorUserId);
        command.Parameters.AddWithValue("$route", context.RouteKey);
        command.Parameters.AddWithValue("$key", context.IdempotencyKey);
        command.ExecuteNonQuery();
    }
}
