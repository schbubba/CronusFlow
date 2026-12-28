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

    public ProjectDatedWriteResult<ProjectMilestoneRecord> CreateMilestone(
        ProjectSubresourceWriteContext context,
        ProjectMilestoneCreateInput input,
        string defaultTimeZone)
    {
        ValidateContext(context);
        var title = ProjectDatedRecordValidation.Title(input.Title);
        var description = ProjectDatedRecordValidation.Description(input.Description);
        var dueDate = ProjectDatedRecordValidation.Date(input.DueDate, "dueDate");
        var timeZone = ProjectDatedRecordValidation.TimeZoneOrDefault(
            input.TimeZone,
            defaultTimeZone);
        var now = _time.GetUtcNow();
        var milestoneId = ProjectDatedRecordIds.NewMilestone();

        using var connection = Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        if (!TryFindWritableProject<ProjectMilestoneRecord>(
                connection,
                transaction,
                context,
                out var refusal))
        {
            return refusal!;
        }

        if (TryReplay<ProjectMilestoneRecord>(
                connection,
                transaction,
                context,
                now,
                out var replay) is { } early)
        {
            return early;
        }

        if (!IsProjectActive(connection, transaction, context.ProjectId))
        {
            return Refuse<ProjectMilestoneRecord>(
                ProjectDatedWriteOutcome.ArchivedProject);
        }

        if (CountMilestones(connection, transaction, context.ProjectId) >=
            ProjectDatedRecordValidation.MaxListLimit)
        {
            return Refuse<ProjectMilestoneRecord>(
                ProjectDatedWriteOutcome.LimitReached);
        }

        using (var insert = connection.CreateCommand())
        {
            insert.Transaction = transaction;
            insert.CommandText = """
                INSERT INTO project_milestones (
                    milestone_id, project_id, title, description, due_date, time_zone,
                    status, completed_at, version, created_at, updated_at)
                VALUES (
                    $id, $project, $title, $description, $due, $zone,
                    'open', NULL, 1, $now, $now);
                """;
            insert.Parameters.AddWithValue("$id", milestoneId);
            insert.Parameters.AddWithValue("$project", context.ProjectId);
            insert.Parameters.AddWithValue("$title", title);
            insert.Parameters.AddWithValue(
                "$description",
                (object?)description ?? DBNull.Value);
            insert.Parameters.AddWithValue("$due", dueDate);
            insert.Parameters.AddWithValue("$zone", timeZone);
            insert.Parameters.AddWithValue("$now", Timestamp(now));
            insert.ExecuteNonQuery();
        }

        var record = new ProjectMilestoneRecord(
            milestoneId,
            context.ProjectId,
            title,
            description,
            dueDate,
            timeZone,
            ProjectMilestoneStatuses.Open,
            null,
            1,
            now,
            now);
        var responseJson = JsonSerializer.Serialize(record, DatedJson);
        var etag = ProjectDatedRecordEtags.For(milestoneId, 1);
        StoreIdempotency(
            connection,
            transaction,
            context,
            now,
            201,
            milestoneId,
            1,
            responseJson);
        transaction.Commit();
        return new(
            ProjectDatedWriteOutcome.Success,
            record,
            null,
            201,
            responseJson,
            etag,
            false,
            () => RollbackMilestoneCreate(context, milestoneId));
    }

    public ProjectDatedWriteResult<ProjectMilestoneRecord> UpdateMilestone(
        ProjectSubresourceWriteContext context,
        string milestoneId,
        ProjectMilestoneUpdateInput input,
        string? ifMatchHeader)
    {
        ValidateContext(context);
        using var connection = Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        if (!TryFindWritableProject<ProjectMilestoneRecord>(
                connection,
                transaction,
                context,
                out var refusal))
        {
            return refusal!;
        }

        var now = _time.GetUtcNow();
        if (TryReplay<ProjectMilestoneRecord>(
                connection,
                transaction,
                context,
                now,
                out var replay) is { } early)
        {
            return early;
        }

        if (!IsProjectActive(connection, transaction, context.ProjectId))
        {
            return Refuse<ProjectMilestoneRecord>(
                ProjectDatedWriteOutcome.ArchivedProject);
        }

        if (string.IsNullOrWhiteSpace(ifMatchHeader))
        {
            return Refuse<ProjectMilestoneRecord>(
                ProjectDatedWriteOutcome.PreconditionRequired);
        }

        var current = FindMilestone(
            connection,
            transaction,
            context.ProjectId,
            milestoneId);
        if (current is null)
        {
            return Refuse<ProjectMilestoneRecord>(ProjectDatedWriteOutcome.NotFound);
        }

        var currentEtag = ProjectDatedRecordEtags.For(
            current.MilestoneId,
            current.Version);
        if (!ProjectDatedRecordEtags.MatchesIfMatch(ifMatchHeader, currentEtag))
        {
            return Refuse<ProjectMilestoneRecord>(
                ProjectDatedWriteOutcome.PreconditionFailed);
        }

        var title = input.Title is null
            ? current.Title
            : ProjectDatedRecordValidation.Title(input.Title);
        var description = input.Description is null
            ? current.Description
            : ProjectDatedRecordValidation.Description(input.Description);
        var dueDate = input.DueDate is null
            ? current.DueDate
            : ProjectDatedRecordValidation.Date(input.DueDate, "dueDate");
        var timeZone = input.TimeZone is null
            ? current.TimeZone
            : ProjectDatedRecordValidation.TimeZone(input.TimeZone);
        var status = input.Status is null
            ? current.Status
            : ProjectDatedRecordValidation.Status(input.Status);
        if (ProjectMilestoneStatuses.IsTerminal(current.Status)
            && !string.Equals(status, current.Status, StringComparison.Ordinal))
        {
            throw new ArgumentException(
                "A completed or cancelled milestone cannot reopen or change status.");
        }

        var completedAt = current.CompletedAt;
        if (string.Equals(current.Status, ProjectMilestoneStatuses.Open, StringComparison.Ordinal)
            && string.Equals(status, ProjectMilestoneStatuses.Completed, StringComparison.Ordinal))
        {
            completedAt = now;
        }

        var updatedAt = now > current.UpdatedAt ? now : current.UpdatedAt.AddTicks(1);
        var version = current.Version + 1;
        using (var update = connection.CreateCommand())
        {
            update.Transaction = transaction;
            update.CommandText = """
                UPDATE project_milestones
                SET title = $title, description = $description, due_date = $due,
                    time_zone = $zone, status = $status, completed_at = $completed,
                    version = $version, updated_at = $updated
                WHERE project_id = $project AND milestone_id = $id;
                """;
            update.Parameters.AddWithValue("$title", title);
            update.Parameters.AddWithValue(
                "$description",
                (object?)description ?? DBNull.Value);
            update.Parameters.AddWithValue("$due", dueDate);
            update.Parameters.AddWithValue("$zone", timeZone);
            update.Parameters.AddWithValue("$status", status);
            update.Parameters.AddWithValue(
                "$completed",
                completedAt.HasValue ? Timestamp(completedAt.Value) : DBNull.Value);
            update.Parameters.AddWithValue("$version", version);
            update.Parameters.AddWithValue("$updated", Timestamp(updatedAt));
            update.Parameters.AddWithValue("$project", context.ProjectId);
            update.Parameters.AddWithValue("$id", milestoneId);
            if (update.ExecuteNonQuery() == 0)
            {
                return Refuse<ProjectMilestoneRecord>(ProjectDatedWriteOutcome.NotFound);
            }
        }

        var record = current with
        {
            Title = title,
            Description = description,
            DueDate = dueDate,
            TimeZone = timeZone,
            Status = status,
            CompletedAt = completedAt,
            Version = version,
            UpdatedAt = updatedAt,
        };
        var responseJson = JsonSerializer.Serialize(record, DatedJson);
        var etag = ProjectDatedRecordEtags.For(milestoneId, version);
        StoreIdempotency(
            connection,
            transaction,
            context,
            now,
            200,
            milestoneId,
            version,
            responseJson);
        transaction.Commit();
        return new(
            ProjectDatedWriteOutcome.Success,
            record,
            current,
            200,
            responseJson,
            etag,
            false,
            () => RollbackMilestoneUpdate(context, milestoneId, current));
    }

    public ProjectDatedWriteResult<ProjectMilestoneRecord> DeleteMilestone(
        ProjectSubresourceWriteContext context,
        string milestoneId,
        string? ifMatchHeader)
    {
        ValidateContext(context);
        using var connection = Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        if (!TryFindWritableProject<ProjectMilestoneRecord>(
                connection,
                transaction,
                context,
                out var refusal))
        {
            return refusal!;
        }

        var now = _time.GetUtcNow();
        if (TryReplay<ProjectMilestoneRecord>(
                connection,
                transaction,
                context,
                now,
                out var replay) is { } early)
        {
            return early;
        }

        if (!IsProjectActive(connection, transaction, context.ProjectId))
        {
            return Refuse<ProjectMilestoneRecord>(
                ProjectDatedWriteOutcome.ArchivedProject);
        }

        if (string.IsNullOrWhiteSpace(ifMatchHeader))
        {
            return Refuse<ProjectMilestoneRecord>(
                ProjectDatedWriteOutcome.PreconditionRequired);
        }

        var current = FindMilestone(
            connection,
            transaction,
            context.ProjectId,
            milestoneId);
        if (current is null)
        {
            return Refuse<ProjectMilestoneRecord>(ProjectDatedWriteOutcome.NotFound);
        }

        var currentEtag = ProjectDatedRecordEtags.For(
            current.MilestoneId,
            current.Version);
        if (!ProjectDatedRecordEtags.MatchesIfMatch(ifMatchHeader, currentEtag))
        {
            return Refuse<ProjectMilestoneRecord>(
                ProjectDatedWriteOutcome.PreconditionFailed);
        }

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

        StoreIdempotency(
            connection,
            transaction,
            context,
            now,
            204,
            milestoneId,
            null,
            null);
        transaction.Commit();
        return new(
            ProjectDatedWriteOutcome.Success,
            null,
            current,
            204,
            null,
            null,
            false,
            () => RollbackMilestoneDelete(context, current));
    }

    public ProjectDatedWriteResult<ProjectDeliverableTargetRecord> CreateDeliverableTarget(
        ProjectSubresourceWriteContext context,
        ProjectDeliverableTargetCreateInput input,
        string defaultTimeZone,
        Func<ProjectDeliverableTargetCreateInput, string?>? validateOutput = null)
    {
        ValidateContext(context);
        var workflowId = ProjectDatedRecordValidation.Identifier(
            input.WorkflowId,
            "workflowId");
        var workflowVersion = ProjectDatedRecordValidation.Identifier(
            input.WorkflowVersion,
            "workflowVersion");
        var outputName = ProjectDatedRecordValidation.Identifier(
            input.OutputName,
            "outputName");
        var targetDate = ProjectDatedRecordValidation.Date(
            input.TargetDate,
            "targetDate");
        var timeZone = ProjectDatedRecordValidation.TimeZoneOrDefault(
            input.TimeZone,
            defaultTimeZone);
        var now = _time.GetUtcNow();
        var targetId = ProjectDatedRecordIds.NewDeliverableTarget();

        using var connection = Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        if (!TryFindWritableProject<ProjectDeliverableTargetRecord>(
                connection,
                transaction,
                context,
                out var refusal))
        {
            return refusal!;
        }

        if (TryReplay<ProjectDeliverableTargetRecord>(
                connection,
                transaction,
                context,
                now,
                out var replay) is { } early)
        {
            return early;
        }

        if (!IsProjectActive(connection, transaction, context.ProjectId))
        {
            return Refuse<ProjectDeliverableTargetRecord>(
                ProjectDatedWriteOutcome.ArchivedProject);
        }

        if (validateOutput?.Invoke(new ProjectDeliverableTargetCreateInput(
                workflowId,
                workflowVersion,
                outputName,
                targetDate,
                timeZone)) is { } validationError)
        {
            throw new ArgumentException(validationError);
        }

        if (CountDeliverableTargets(connection, transaction, context.ProjectId) >=
            ProjectDatedRecordValidation.MaxListLimit)
        {
            return Refuse<ProjectDeliverableTargetRecord>(
                ProjectDatedWriteOutcome.LimitReached);
        }

        if (DeliverableTargetIdentityExists(
                connection,
                transaction,
                context.ProjectId,
                workflowId,
                workflowVersion,
                outputName))
        {
            return Refuse<ProjectDeliverableTargetRecord>(
                ProjectDatedWriteOutcome.DuplicateTarget);
        }

        using (var insert = connection.CreateCommand())
        {
            insert.Transaction = transaction;
            insert.CommandText = """
                INSERT INTO project_deliverable_targets (
                    deliverable_target_id, project_id, workflow_id, workflow_version,
                    output_name, target_date, time_zone, version, created_at, updated_at)
                VALUES ($id, $project, $workflow, $version, $output, $date, $zone, 1, $now, $now);
                """;
            insert.Parameters.AddWithValue("$id", targetId);
            insert.Parameters.AddWithValue("$project", context.ProjectId);
            insert.Parameters.AddWithValue("$workflow", workflowId);
            insert.Parameters.AddWithValue("$version", workflowVersion);
            insert.Parameters.AddWithValue("$output", outputName);
            insert.Parameters.AddWithValue("$date", targetDate);
            insert.Parameters.AddWithValue("$zone", timeZone);
            insert.Parameters.AddWithValue("$now", Timestamp(now));
            insert.ExecuteNonQuery();
        }

        var record = new ProjectDeliverableTargetRecord(
            targetId,
            context.ProjectId,
            workflowId,
            workflowVersion,
            outputName,
            targetDate,
            timeZone,
            1,
            now,
            now);
        var responseJson = JsonSerializer.Serialize(record, DatedJson);
        var etag = ProjectDatedRecordEtags.For(targetId, 1);
        StoreIdempotency(
            connection,
            transaction,
            context,
            now,
            201,
            targetId,
            1,
            responseJson);
        transaction.Commit();
        return new(
            ProjectDatedWriteOutcome.Success,
            record,
            null,
            201,
            responseJson,
            etag,
            false,
            () => RollbackTargetCreate(context, targetId));
    }

    public ProjectDatedWriteResult<ProjectDeliverableTargetRecord> UpdateDeliverableTarget(
        ProjectSubresourceWriteContext context,
        string targetId,
        ProjectDeliverableTargetUpdateInput input,
        string? ifMatchHeader)
    {
        ValidateContext(context);
        using var connection = Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        if (!TryFindWritableProject<ProjectDeliverableTargetRecord>(
                connection,
                transaction,
                context,
                out var refusal))
        {
            return refusal!;
        }

        var now = _time.GetUtcNow();
        if (TryReplay<ProjectDeliverableTargetRecord>(
                connection,
                transaction,
                context,
                now,
                out var replay) is { } early)
        {
            return early;
        }

        if (!IsProjectActive(connection, transaction, context.ProjectId))
        {
            return Refuse<ProjectDeliverableTargetRecord>(
                ProjectDatedWriteOutcome.ArchivedProject);
        }

        if (string.IsNullOrWhiteSpace(ifMatchHeader))
        {
            return Refuse<ProjectDeliverableTargetRecord>(
                ProjectDatedWriteOutcome.PreconditionRequired);
        }

        var current = FindDeliverableTarget(
            connection,
            transaction,
            context.ProjectId,
            targetId);
        if (current is null)
        {
            return Refuse<ProjectDeliverableTargetRecord>(
                ProjectDatedWriteOutcome.NotFound);
        }

        var currentEtag = ProjectDatedRecordEtags.For(
            current.DeliverableTargetId,
            current.Version);
        if (!ProjectDatedRecordEtags.MatchesIfMatch(ifMatchHeader, currentEtag))
        {
            return Refuse<ProjectDeliverableTargetRecord>(
                ProjectDatedWriteOutcome.PreconditionFailed);
        }

        var targetDate = input.TargetDate is null
            ? current.TargetDate
            : ProjectDatedRecordValidation.Date(input.TargetDate, "targetDate");
        var timeZone = input.TimeZone is null
            ? current.TimeZone
            : ProjectDatedRecordValidation.TimeZone(input.TimeZone);
        var updatedAt = now > current.UpdatedAt ? now : current.UpdatedAt.AddTicks(1);
        var version = current.Version + 1;
        using (var update = connection.CreateCommand())
        {
            update.Transaction = transaction;
            update.CommandText = """
                UPDATE project_deliverable_targets
                SET target_date = $date, time_zone = $zone,
                    version = $version, updated_at = $updated
                WHERE project_id = $project AND deliverable_target_id = $id;
                """;
            update.Parameters.AddWithValue("$date", targetDate);
            update.Parameters.AddWithValue("$zone", timeZone);
            update.Parameters.AddWithValue("$version", version);
            update.Parameters.AddWithValue("$updated", Timestamp(updatedAt));
            update.Parameters.AddWithValue("$project", context.ProjectId);
            update.Parameters.AddWithValue("$id", targetId);
            if (update.ExecuteNonQuery() == 0)
            {
                return Refuse<ProjectDeliverableTargetRecord>(
                    ProjectDatedWriteOutcome.NotFound);
            }
        }

        var record = current with
        {
            TargetDate = targetDate,
            TimeZone = timeZone,
            Version = version,
            UpdatedAt = updatedAt,
        };
        var responseJson = JsonSerializer.Serialize(record, DatedJson);
        var etag = ProjectDatedRecordEtags.For(targetId, version);
        StoreIdempotency(
            connection,
            transaction,
            context,
            now,
            200,
            targetId,
            version,
            responseJson);
        transaction.Commit();
        return new(
            ProjectDatedWriteOutcome.Success,
            record,
            current,
            200,
            responseJson,
            etag,
            false,
            () => RollbackTargetUpdate(context, targetId, current));
    }

    public ProjectDatedWriteResult<ProjectDeliverableTargetRecord> DeleteDeliverableTarget(
        ProjectSubresourceWriteContext context,
        string targetId,
        string? ifMatchHeader)
    {
        ValidateContext(context);
        using var connection = Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        if (!TryFindWritableProject<ProjectDeliverableTargetRecord>(
                connection,
                transaction,
                context,
                out var refusal))
        {
            return refusal!;
        }

        var now = _time.GetUtcNow();
        if (TryReplay<ProjectDeliverableTargetRecord>(
                connection,
                transaction,
                context,
                now,
                out var replay) is { } early)
        {
            return early;
        }

        if (!IsProjectActive(connection, transaction, context.ProjectId))
        {
            return Refuse<ProjectDeliverableTargetRecord>(
                ProjectDatedWriteOutcome.ArchivedProject);
        }

        if (string.IsNullOrWhiteSpace(ifMatchHeader))
        {
            return Refuse<ProjectDeliverableTargetRecord>(
                ProjectDatedWriteOutcome.PreconditionRequired);
        }

        var current = FindDeliverableTarget(
            connection,
            transaction,
            context.ProjectId,
            targetId);
        if (current is null)
        {
            return Refuse<ProjectDeliverableTargetRecord>(
                ProjectDatedWriteOutcome.NotFound);
        }

        var currentEtag = ProjectDatedRecordEtags.For(
            current.DeliverableTargetId,
            current.Version);
        if (!ProjectDatedRecordEtags.MatchesIfMatch(ifMatchHeader, currentEtag))
        {
            return Refuse<ProjectDeliverableTargetRecord>(
                ProjectDatedWriteOutcome.PreconditionFailed);
        }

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

        StoreIdempotency(
            connection,
            transaction,
            context,
            now,
            204,
            targetId,
            null,
            null);
        transaction.Commit();
        return new(
            ProjectDatedWriteOutcome.Success,
            null,
            current,
            204,
            null,
            null,
            false,
            () => RollbackTargetDelete(context, current));
    }

    public int PurgeExpiredIdempotency(DateTimeOffset cutoff, int batchSize = 500)
    {
        var limit = Math.Clamp(batchSize, 1, 2000);
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            DELETE FROM project_subresource_idempotency
            WHERE rowid IN (
                SELECT rowid FROM project_subresource_idempotency
                WHERE expires_at <= $cutoff
                ORDER BY expires_at, rowid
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
            ? StoryForge.Core.Organizations.OrganizationIds.LocalOrganization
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
            INSERT OR REPLACE INTO project_milestones (
                milestone_id, project_id, title, description, due_date, time_zone,
                status, completed_at, version, created_at, updated_at)
            VALUES (
                $id, $project, $title, $description, $due, $zone, $status,
                $completed, $version, $created, $updated);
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
            INSERT OR REPLACE INTO project_deliverable_targets (
                deliverable_target_id, project_id, workflow_id, workflow_version,
                output_name, target_date, time_zone, version, created_at, updated_at)
            VALUES (
                $id, $project, $workflow, $version, $output, $date, $zone,
                $rowVersion, $created, $updated);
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
