using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using StoryForge.Core.Projects;

namespace StoryForge.Conductor.Projects;

public sealed partial class ProjectStore
{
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

}
