using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using StoryForge.Core.Projects;

namespace StoryForge.Conductor.Projects;

public sealed partial class ProjectStore
{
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

}
