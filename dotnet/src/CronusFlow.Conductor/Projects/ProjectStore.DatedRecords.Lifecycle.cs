using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using CronusFlow.Core.Projects;

namespace CronusFlow.Conductor.Projects;

public sealed partial class ProjectStore
{
    public int PurgeExpiredIdempotency(DateTimeOffset cutoff, int batchSize = 500)
    {
        var limit = Math.Clamp(batchSize, 1, 2000);
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            DELETE FROM project_subresource_idempotency
            WHERE (organization_id, project_id, actor_user_id, route_key, idempotency_key) IN (
                SELECT organization_id, project_id, actor_user_id, route_key, idempotency_key
                FROM project_subresource_idempotency
                WHERE expires_at <= $cutoff
                ORDER BY expires_at, organization_id, project_id, actor_user_id, route_key, idempotency_key
                LIMIT $limit
            );
            """;
        command.Parameters.AddWithValue("$cutoff", Timestamp(cutoff));
        command.Parameters.AddWithValue("$limit", limit);
        return command.ExecuteNonQuery();
    }

    public int PurgeOrganization(string organizationId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(organizationId);
        using var connection = Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        var removed = 0;
        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = """
                DELETE FROM project_milestones
                WHERE project_id IN (
                    SELECT project_id FROM projects WHERE organization_id = $org);
                """;
            command.Parameters.AddWithValue("$org", organizationId);
            removed += command.ExecuteNonQuery();
        }

        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = """
                DELETE FROM project_deliverable_targets
                WHERE project_id IN (
                    SELECT project_id FROM projects WHERE organization_id = $org);
                """;
            command.Parameters.AddWithValue("$org", organizationId);
            removed += command.ExecuteNonQuery();
        }

        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = """
                DELETE FROM project_subresource_idempotency
                WHERE organization_id = $org
                   OR project_id IN (
                       SELECT project_id FROM projects WHERE organization_id = $org);
                """;
            command.Parameters.AddWithValue("$org", organizationId);
            removed += command.ExecuteNonQuery();
        }

        transaction.Commit();
        return removed;
    }

    /// <summary>Removes all project dated records and their idempotency state.</summary>
    public int PurgeAllDatedRecords()
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        var removed = 0;
        foreach (var table in new[]
                 {
                     "project_milestones",
                     "project_deliverable_targets",
                     "project_subresource_idempotency",
                 })
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = $"DELETE FROM {table};";
            removed += command.ExecuteNonQuery();
        }

        transaction.Commit();
        return removed;
    }

    internal List<ProjectMilestoneRecord> ReadMilestoneOccurrenceCandidates(
        string organizationId,
        IReadOnlySet<string> permittedProjectIds,
        string? projectId,
        DateTimeOffset fromInclusive,
        DateTimeOffset toExclusive)
    {
        if (permittedProjectIds.Count == 0)
        {
            return [];
        }

        var minDate = DateOnly.FromDateTime(fromInclusive.UtcDateTime).AddDays(-2);
        var maxDate = DateOnly.FromDateTime(toExclusive.UtcDateTime).AddDays(2);
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT m.milestone_id, m.project_id, m.title, m.description, m.due_date,
                   m.time_zone, m.status, m.completed_at, m.version,
                   m.created_at, m.updated_at
            FROM project_milestones m
            JOIN projects p ON p.project_id = m.project_id
            WHERE p.organization_id = $org
              AND p.status = 'active'
              AND m.status = 'open'
              AND m.project_id IN (SELECT value FROM json_each($permitted))
              AND ($project IS NULL OR m.project_id = $project)
              AND m.due_date >= $fromDate
              AND m.due_date <= $toDate
            ORDER BY m.due_date, m.milestone_id
            LIMIT 5000;
            """;
        command.Parameters.AddWithValue("$org", organizationId);
        command.Parameters.AddWithValue(
            "$permitted",
            JsonSerializer.Serialize(permittedProjectIds.ToArray()));
        command.Parameters.AddWithValue(
            "$project",
            string.IsNullOrWhiteSpace(projectId) ? DBNull.Value : projectId);
        command.Parameters.AddWithValue(
            "$fromDate",
            minDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue(
            "$toDate",
            maxDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        using var reader = command.ExecuteReader();
        var records = new List<ProjectMilestoneRecord>();
        while (reader.Read())
        {
            records.Add(ReadMilestone(reader));
        }

        return records;
    }

    internal List<ProjectDeliverableTargetRecord> ReadTargetOccurrenceCandidates(
        string organizationId,
        IReadOnlySet<string> permittedProjectIds,
        string? projectId,
        DateTimeOffset fromInclusive,
        DateTimeOffset toExclusive)
    {
        if (permittedProjectIds.Count == 0)
        {
            return [];
        }

        var minDate = DateOnly.FromDateTime(fromInclusive.UtcDateTime).AddDays(-2);
        var maxDate = DateOnly.FromDateTime(toExclusive.UtcDateTime).AddDays(2);
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT t.deliverable_target_id, t.project_id, t.workflow_id,
                   t.workflow_version, t.output_name, t.target_date, t.time_zone,
                   t.version, t.created_at, t.updated_at
            FROM project_deliverable_targets t
            JOIN projects p ON p.project_id = t.project_id
            WHERE p.organization_id = $org
              AND p.status = 'active'
              AND t.project_id IN (SELECT value FROM json_each($permitted))
              AND ($project IS NULL OR t.project_id = $project)
              AND t.target_date >= $fromDate
              AND t.target_date <= $toDate
            ORDER BY t.target_date, t.deliverable_target_id
            LIMIT 5000;
            """;
        command.Parameters.AddWithValue("$org", organizationId);
        command.Parameters.AddWithValue(
            "$permitted",
            JsonSerializer.Serialize(permittedProjectIds.ToArray()));
        command.Parameters.AddWithValue(
            "$project",
            string.IsNullOrWhiteSpace(projectId) ? DBNull.Value : projectId);
        command.Parameters.AddWithValue(
            "$fromDate",
            minDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue(
            "$toDate",
            maxDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        using var reader = command.ExecuteReader();
        var records = new List<ProjectDeliverableTargetRecord>();
        while (reader.Read())
        {
            records.Add(ReadDeliverableTarget(reader));
        }

        return records;
    }

    /// <summary>
    /// Same resolution as <c>latestProjectVersionForOutput</c> in the UI: a
    /// step-output version produced by the exact workflow/version for the source
    /// step, or a revision version, matches the declared output family.
    /// </summary>
    internal bool HasProducedOutput(
        string projectId,
        string workflowId,
        string workflowVersion,
        string sourceStepId,
        bool isBinary,
        string? sourcePort)
    {
        var targets = new List<(string Id, bool IncludeSlots)>();
        if (isBinary)
        {
            if (!string.IsNullOrWhiteSpace(sourcePort))
            {
                targets.Add(($"{workflowId}:{sourceStepId}:{sourcePort}", true));
            }

            targets.Add(($"{workflowId}:{sourceStepId}", false));
        }
        else
        {
            targets.Add(($"{workflowId}:{sourceStepId}", false));
        }

        using var connection = Open();
        foreach (var (targetId, includeSlots) in targets)
        {
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT 1
                FROM project_artifacts a
                WHERE a.project_id = $project
                  AND a.artifact_type <> 'upload'
                  AND (
                      a.artifact_id = $target
                      OR ($includeSlots = 1 AND a.artifact_id LIKE $prefix)
                  )
                  AND (
                      a.artifact_type = 'revision'
                      OR (
                          a.step_id = $step
                          AND a.run_id IN (
                              SELECT r.run_id FROM runs r
                              WHERE r.project_id = $project
                                AND r.workflow_id = $workflow
                                AND r.workflow_version = $version
                          )
                      )
                  )
                LIMIT 1;
                """;
            command.Parameters.AddWithValue("$project", projectId);
            command.Parameters.AddWithValue("$target", targetId);
            command.Parameters.AddWithValue("$includeSlots", includeSlots ? 1 : 0);
            command.Parameters.AddWithValue("$prefix", targetId + ":%");
            command.Parameters.AddWithValue("$step", sourceStepId);
            command.Parameters.AddWithValue("$workflow", workflowId);
            command.Parameters.AddWithValue("$version", workflowVersion);
            if (command.ExecuteScalar() is not null)
            {
                return true;
            }
        }

        return false;
    }

    private bool TryFindWritableProject<T>(
        SqliteConnection connection,
        SqliteTransaction transaction,
        ProjectSubresourceWriteContext context,
        out ProjectDatedWriteResult<T>? refusal)
    {
        refusal = null;
        var project = FindProject(connection, transaction, context.ProjectId);
        var projectOrganization = string.IsNullOrWhiteSpace(project?.OrganizationId)
            ? CronusFlow.Core.Organizations.OrganizationIds.LocalOrganization
            : project!.OrganizationId;
        if (project is null
            || !string.Equals(
                projectOrganization,
                context.OrganizationId,
                StringComparison.Ordinal))
        {
            refusal = Refuse<T>(ProjectDatedWriteOutcome.NotFound);
            return false;
        }

        return true;
    }

    private static bool IsProjectActive(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string projectId) =>
        string.Equals(
            FindProject(connection, transaction, projectId)?.Status,
            ProjectStatuses.Active,
            StringComparison.Ordinal);

    private static void ValidateContext(ProjectSubresourceWriteContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        ProjectDatedRecordValidation.Identifier(
            context.OrganizationId,
            "organizationId");
        ProjectDatedRecordValidation.Identifier(context.ProjectId, "projectId");
        ProjectDatedRecordValidation.Identifier(
            context.ActorUserId,
            "actorUserId");
        ProjectDatedRecordValidation.Identifier(context.RouteKey, "routeKey");
        ProjectDatedRecordValidation.IdempotencyKey(context.IdempotencyKey);
    }

    private static ProjectDatedWriteResult<T> Refuse<T>(
        ProjectDatedWriteOutcome outcome) =>
        new(outcome, default, default, 0, null, null, false, null);

    private static ProjectDatedWriteResult<T>? TryReplay<T>(
        SqliteConnection connection,
        SqliteTransaction transaction,
        ProjectSubresourceWriteContext context,
        DateTimeOffset now,
        out ProjectDatedWriteResult<T>? replay)
    {
        string? storedFingerprint = null;
        int storedStatus = 0;
        string? storedResourceId = null;
        int? storedResourceVersion = null;
        string? storedResponseJson = null;
        DateTimeOffset expiresAt = default;
        using (var lookup = connection.CreateCommand())
        {
            lookup.Transaction = transaction;
            lookup.CommandText = """
                SELECT request_fingerprint, response_status, resource_id,
                       resource_version, response_json, expires_at
                FROM project_subresource_idempotency
                WHERE organization_id = $org
                  AND project_id = $project
                  AND actor_user_id = $actor
                  AND route_key = $route
                  AND idempotency_key = $key;
                """;
            lookup.Parameters.AddWithValue("$org", context.OrganizationId);
            lookup.Parameters.AddWithValue("$project", context.ProjectId);
            lookup.Parameters.AddWithValue("$actor", context.ActorUserId);
            lookup.Parameters.AddWithValue("$route", context.RouteKey);
            lookup.Parameters.AddWithValue("$key", context.IdempotencyKey);
            using var reader = lookup.ExecuteReader();
            if (reader.Read())
            {
                storedFingerprint = reader.GetString(0);
                storedStatus = reader.GetInt32(1);
                storedResourceId = reader.IsDBNull(2) ? null : reader.GetString(2);
                storedResourceVersion = reader.IsDBNull(3) ? null : reader.GetInt32(3);
                storedResponseJson = reader.IsDBNull(4) ? null : reader.GetString(4);
                expiresAt = ParseTimestamp(reader.GetString(5));
            }
        }

        if (storedFingerprint is not null)
        {
            if (expiresAt <= now)
            {
                using var expired = connection.CreateCommand();
                expired.Transaction = transaction;
                expired.CommandText = """
                    DELETE FROM project_subresource_idempotency
                    WHERE organization_id = $org
                      AND project_id = $project
                      AND actor_user_id = $actor
                      AND route_key = $route
                      AND idempotency_key = $key;
                    """;
                expired.Parameters.AddWithValue("$org", context.OrganizationId);
                expired.Parameters.AddWithValue("$project", context.ProjectId);
                expired.Parameters.AddWithValue("$actor", context.ActorUserId);
                expired.Parameters.AddWithValue("$route", context.RouteKey);
                expired.Parameters.AddWithValue("$key", context.IdempotencyKey);
                expired.ExecuteNonQuery();
            }
            else if (!string.Equals(
                         storedFingerprint,
                         context.RequestFingerprint,
                         StringComparison.Ordinal))
            {
                replay = Refuse<T>(ProjectDatedWriteOutcome.IdempotencyConflict);
                return replay;
            }
            else
            {
                var etag = storedStatus == 204
                    || storedResourceVersion is null
                    || string.IsNullOrWhiteSpace(storedResourceId)
                        ? null
                        : ProjectDatedRecordEtags.For(
                            storedResourceId,
                            storedResourceVersion.Value);
                replay = new(
                    ProjectDatedWriteOutcome.Replayed,
                    default,
                    default,
                    storedStatus,
                    storedResponseJson,
                    etag,
                    true,
                    null);
                return replay;
            }
        }

        replay = null;
        return null;
    }

    private static void StoreIdempotency(
        SqliteConnection connection,
        SqliteTransaction transaction,
        ProjectSubresourceWriteContext context,
        DateTimeOffset now,
        int responseStatus,
        string? resourceId,
        int? resourceVersion,
        string? responseJson)
    {
        using var insert = connection.CreateCommand();
        insert.Transaction = transaction;
        insert.CommandText = """
            INSERT INTO project_subresource_idempotency (
                organization_id, project_id, actor_user_id, route_key,
                idempotency_key, request_fingerprint, response_status,
                resource_id, resource_version, response_json, created_at, expires_at)
            VALUES (
                $org, $project, $actor, $route, $key, $fingerprint, $status,
                $resource, $version, $response, $created, $expires);
            """;
        insert.Parameters.AddWithValue("$org", context.OrganizationId);
        insert.Parameters.AddWithValue("$project", context.ProjectId);
        insert.Parameters.AddWithValue("$actor", context.ActorUserId);
        insert.Parameters.AddWithValue("$route", context.RouteKey);
        insert.Parameters.AddWithValue("$key", context.IdempotencyKey);
        insert.Parameters.AddWithValue("$fingerprint", context.RequestFingerprint);
        insert.Parameters.AddWithValue("$status", responseStatus);
        insert.Parameters.AddWithValue(
            "$resource",
            string.IsNullOrWhiteSpace(resourceId) ? DBNull.Value : resourceId);
        insert.Parameters.AddWithValue(
            "$version",
            resourceVersion.HasValue ? resourceVersion.Value : DBNull.Value);
        insert.Parameters.AddWithValue(
            "$response",
            string.IsNullOrWhiteSpace(responseJson) ? DBNull.Value : responseJson);
        insert.Parameters.AddWithValue("$created", Timestamp(now));
        insert.Parameters.AddWithValue(
            "$expires",
            Timestamp(now.Add(IdempotencyLifetime)));
        insert.ExecuteNonQuery();
    }

}
