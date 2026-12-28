using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using StoryForge.App.Security;
using StoryForge.App.Web;
using StoryForge.App.Web.Settings;
using StoryForge.Conductor.Projects;
using StoryForge.Conductor.Workflows.Runs;
using StoryForge.Core.Organizations;
using StoryForge.Core.Projects;

namespace StoryForge.Tests;

/// <summary>
/// Project milestone and deliverable target dates: migrations, durable
/// idempotency, ETag concurrency, owner reads, audit, backup and API isolation.
/// </summary>
public sealed class ProjectDatedRecordTests
{
    [Fact]
    public void Migration_adds_dated_tables_indexes_and_checks_without_changing_projects()
    {
        var root = TemporaryDirectory();
        try
        {
            var database = Path.Combine(root, "runs.db");
            using (var connection = new SqliteConnection($"Data Source={database}"))
            {
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = """
                    CREATE TABLE projects (
                        project_id TEXT PRIMARY KEY,
                        name TEXT NOT NULL,
                        description TEXT NULL,
                        status TEXT NOT NULL,
                        settings_json TEXT NOT NULL,
                        root_directory TEXT NOT NULL,
                        created_at TEXT NOT NULL,
                        updated_at TEXT NOT NULL,
                        owner_user_id TEXT NULL,
                        organization_id TEXT NULL
                    );
                    INSERT INTO projects (
                        project_id, name, description, status, settings_json,
                        root_directory, created_at, updated_at, owner_user_id, organization_id)
                    VALUES (
                        'project_old', 'Old project', NULL, 'active', '{"version":1}',
                        '/tmp/old', '2026-12-01T00:00:00.0000000+00:00',
                        '2026-12-01T00:00:00.0000000+00:00', 'user_old', 'org_local');
                    """;
                command.ExecuteNonQuery();
            }

            var store = new ProjectStore(database);
            Assert.Equal("Old project", store.Get("project_old")!.Name);
            Assert.Empty(store.ListMilestones("project_old"));
            Assert.Empty(store.ListDeliverableTargets("project_old"));

            using var verify = new SqliteConnection($"Data Source={database}");
            verify.Open();
            foreach (var name in new[]
                     {
                         "project_milestones",
                         "project_deliverable_targets",
                         "project_subresource_idempotency",
                         "project_milestones_project_due",
                         "project_deliverable_targets_identity",
                         "project_deliverable_targets_project_due",
                         "project_subresource_idempotency_scope",
                         "project_subresource_idempotency_expiry",
                     })
            {
                using var command = verify.CreateCommand();
                command.CommandText =
                    "SELECT COUNT(*) FROM sqlite_master WHERE name = $name;";
                command.Parameters.AddWithValue("$name", name);
                Assert.Equal(1, Convert.ToInt32(command.ExecuteScalar()));
            }

            using var invalid = verify.CreateCommand();
            invalid.CommandText = """
                INSERT INTO project_milestones (
                    milestone_id, project_id, title, due_date, time_zone, status,
                    version, created_at, updated_at)
                VALUES (
                    'ms_bad', 'project_old', 'Bad', '2026-12-31', 'UTC', 'bogus',
                    1, '2026-12-01T00:00:00.0000000+00:00',
                    '2026-12-01T00:00:00.0000000+00:00');
                """;
            Assert.Throws<SqliteException>(() => invalid.ExecuteNonQuery());
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public void Milestone_store_validates_dates_zones_status_and_rollback()
    {
        var root = TemporaryDirectory();
        try
        {
            var time = new MutableTimeProvider(
                new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero));
            var store = new ProjectStore(Path.Combine(root, "runs.db"), time);
            var project = store.Create("Milestones", null);
            var context = Context(project, "key-1", "POST milestones", "fp-1");
            var created = store.CreateMilestone(
                context,
                new ProjectMilestoneCreateInput(
                    "  Launch  ",
                    "Secret milestone detail",
                    "2026-12-31",
                    null),
                "America/New_York");
            Assert.Equal(ProjectDatedWriteOutcome.Success, created.Outcome);
            Assert.Equal(201, created.StatusCode);
            Assert.Equal("Launch", created.Resource!.Title);
            Assert.Equal("America/New_York", created.Resource.TimeZone);
            Assert.Equal("open", created.Resource.Status);
            Assert.NotNull(created.ETag);

            Assert.Throws<ArgumentException>(() => store.CreateMilestone(
                Context(project, "key-bad-date", "POST milestones", "fp-bad-date"),
                new ProjectMilestoneCreateInput("Bad", null, "2026-02-30", "UTC"),
                "UTC"));
            Assert.Throws<ArgumentException>(() => store.CreateMilestone(
                Context(project, "key-bad-zone", "POST milestones", "fp-bad-zone"),
                new ProjectMilestoneCreateInput("Bad", null, "2026-12-31", "Eastern Standard Time"),
                "UTC"));

            var current = Assert.Single(store.ListMilestones(project.ProjectId));
            var update = store.UpdateMilestone(
                Context(project, "key-2", $"PATCH milestones/{current.MilestoneId}", "fp-2"),
                current.MilestoneId,
                new ProjectMilestoneUpdateInput("Launch day", "Changed detail", null, "UTC", null),
                created.ETag);
            Assert.Equal(ProjectDatedWriteOutcome.Success, update.Outcome);
            Assert.Equal(2, update.Resource!.Version);
            Assert.Equal("UTC", update.Resource.TimeZone);
            Assert.NotEqual(created.ETag, update.ETag);

            var stale = store.UpdateMilestone(
                Context(project, "key-3", $"PATCH milestones/{current.MilestoneId}", "fp-3"),
                current.MilestoneId,
                new ProjectMilestoneUpdateInput("Stale", null, null, null, null),
                created.ETag);
            Assert.Equal(ProjectDatedWriteOutcome.PreconditionFailed, stale.Outcome);

            var missing = store.UpdateMilestone(
                Context(project, "key-4", $"PATCH milestones/{current.MilestoneId}", "fp-4"),
                current.MilestoneId,
                new ProjectMilestoneUpdateInput("Missing", null, null, null, null),
                null);
            Assert.Equal(ProjectDatedWriteOutcome.PreconditionRequired, missing.Outcome);

            var completed = store.UpdateMilestone(
                Context(project, "key-5", $"PATCH milestones/{current.MilestoneId}", "fp-5"),
                current.MilestoneId,
                new ProjectMilestoneUpdateInput(null, null, null, null, "completed"),
                update.ETag);
            Assert.Equal("completed", completed.Resource!.Status);
            Assert.NotNull(completed.Resource.CompletedAt);
            Assert.Throws<ArgumentException>(() => store.UpdateMilestone(
                Context(project, "key-6", $"PATCH milestones/{current.MilestoneId}", "fp-6"),
                current.MilestoneId,
                new ProjectMilestoneUpdateInput(null, null, null, null, "open"),
                completed.ETag));

            completed.Rollback!();
            var rolledBack = Assert.Single(store.ListMilestones(project.ProjectId));
            Assert.Equal("Launch day", rolledBack.Title);
            Assert.Equal(2, rolledBack.Version);

            var deleted = store.DeleteMilestone(
                Context(project, "key-7", $"DELETE milestones/{current.MilestoneId}", "fp-7"),
                current.MilestoneId,
                update.ETag);
            Assert.Equal(ProjectDatedWriteOutcome.Success, deleted.Outcome);
            Assert.Empty(store.ListMilestones(project.ProjectId));
            deleted.Rollback!();
            Assert.Single(store.ListMilestones(project.ProjectId));

            store.SetStatus(project.ProjectId, ProjectStatuses.Archived);
            var archived = store.CreateMilestone(
                Context(project, "key-8", "POST milestones", "fp-8"),
                new ProjectMilestoneCreateInput("Archived", null, "2026-12-31", "UTC"),
                "UTC");
            Assert.Equal(ProjectDatedWriteOutcome.ArchivedProject, archived.Outcome);
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public void Durable_idempotency_replays_conflicts_scopes_and_expires()
    {
        var root = TemporaryDirectory();
        try
        {
            var time = new MutableTimeProvider(
                new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero));
            var store = new ProjectStore(Path.Combine(root, "runs.db"), time);
            var first = store.Create("First", null);
            var second = store.Create("Second", null);
            var input = new ProjectMilestoneCreateInput("Launch", null, "2026-12-31", "UTC");
            var context = Context(first, "same-key", "POST milestones", "fingerprint-a");
            var created = store.CreateMilestone(context, input, "UTC");
            var replay = store.CreateMilestone(context, input, "UTC");
            Assert.Equal(ProjectDatedWriteOutcome.Replayed, replay.Outcome);
            Assert.True(replay.Replayed);
            Assert.Equal(created.ResponseJson, replay.ResponseJson);
            Assert.Equal(created.ETag, replay.ETag);
            Assert.Single(store.ListMilestones(first.ProjectId));

            var conflict = store.CreateMilestone(
                context with { RequestFingerprint = "fingerprint-b" },
                input,
                "UTC");
            Assert.Equal(ProjectDatedWriteOutcome.IdempotencyConflict, conflict.Outcome);

            var otherActor = store.CreateMilestone(
                context with { ActorUserId = "user_other" },
                input,
                "UTC");
            Assert.Equal(ProjectDatedWriteOutcome.Success, otherActor.Outcome);
            var otherProject = store.CreateMilestone(
                Context(second, "same-key", "POST milestones", "fingerprint-a"),
                input,
                "UTC");
            Assert.Equal(ProjectDatedWriteOutcome.Success, otherProject.Outcome);

            time.Advance(TimeSpan.FromHours(25));
            var expiredConflict = store.CreateMilestone(
                context with { RequestFingerprint = "fingerprint-c" },
                input with { Title = "After expiry" },
                "UTC");
            Assert.Equal(ProjectDatedWriteOutcome.Success, expiredConflict.Outcome);
            Assert.NotEqual(created.Resource!.MilestoneId, expiredConflict.Resource!.MilestoneId);

            var deleteContext = Context(
                first,
                "delete-key",
                $"DELETE milestones/{expiredConflict.Resource.MilestoneId}",
                "delete-fp");
            var deleted = store.DeleteMilestone(
                deleteContext,
                expiredConflict.Resource.MilestoneId,
                expiredConflict.ETag);
            Assert.Equal(ProjectDatedWriteOutcome.Success, deleted.Outcome);
            var deleteReplay = store.DeleteMilestone(
                deleteContext,
                expiredConflict.Resource.MilestoneId,
                expiredConflict.ETag);
            Assert.Equal(ProjectDatedWriteOutcome.Replayed, deleteReplay.Outcome);
            Assert.Equal(204, deleteReplay.StatusCode);
            Assert.Equal(2, store.ListMilestones(first.ProjectId).Count);

            Assert.True(store.PurgeExpiredIdempotency(time.GetUtcNow()) > 0);
            Assert.Equal(
                ProjectDatedWriteOutcome.Success,
                store.CreateMilestone(
                    context with
                    {
                        ActorUserId = "user_other",
                        RequestFingerprint = "after-purge",
                    },
                    input,
                    "UTC").Outcome);
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public void Deliverable_targets_resolve_declared_outputs_without_a_run()
    {
        var root = TemporaryDirectory();
        try
        {
            var time = new MutableTimeProvider(
                new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero));
            var store = new ProjectStore(Path.Combine(root, "runs.db"), time);
            var project = store.Create("Targets", null);
            var input = new ProjectDeliverableTargetCreateInput(
                "statement-of-work",
                "1.0.0",
                "draft",
                "2026-12-31",
                null);
            var context = Context(project, "target-key", "POST deliverable-targets", "fp-target");
            var invalid = store.CreateDeliverableTarget(
                context,
                input,
                "America/Chicago",
                _ => null);
            Assert.Equal(ProjectDatedWriteOutcome.Success, invalid.Outcome);
            Assert.Throws<ArgumentException>(() => store.CreateDeliverableTarget(
                Context(project, "bad-target", "POST deliverable-targets", "fp-bad"),
                input with { OutputName = "missing" },
                "UTC",
                _ => "Workflow declares no final output named 'missing'."));

            // The first target was created before any run or artifact exists.
            Assert.Single(store.ListDeliverableTargets(project.ProjectId));
            Assert.Equal("America/Chicago", invalid.Resource!.TimeZone);

            var duplicate = store.CreateDeliverableTarget(
                Context(project, "target-key-2", "POST deliverable-targets", "fp-2"),
                input,
                "UTC",
                _ => null);
            Assert.Equal(ProjectDatedWriteOutcome.DuplicateTarget, duplicate.Outcome);

            var updated = store.UpdateDeliverableTarget(
                Context(
                    project,
                    "target-update",
                    $"PATCH deliverable-targets/{invalid.Resource.DeliverableTargetId}",
                    "fp-update"),
                invalid.Resource.DeliverableTargetId,
                new ProjectDeliverableTargetUpdateInput("2027-01-15", "UTC"),
                invalid.ETag);
            Assert.Equal(ProjectDatedWriteOutcome.Success, updated.Outcome);
            Assert.Equal(2, updated.Resource!.Version);
            Assert.Equal("2027-01-15", updated.Resource.TargetDate);

            updated.Rollback!();
            var restored = Assert.Single(store.ListDeliverableTargets(project.ProjectId));
            Assert.Equal("2026-12-31", restored.TargetDate);
            Assert.Equal(1, restored.Version);
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public void Owner_readers_filter_visibility_range_asof_limit_and_status()
    {
        var root = TemporaryDirectory();
        try
        {
            var database = Path.Combine(root, "runs.db");
            var runs = new WorkflowRunStore(database);
            var store = new ProjectStore(database);
            var first = store.Create("First", null);
            var second = store.Create("Second active", null);
            var archived = store.Create("Archived", null);
            var foreign = store.CreateInOrganization(
                "Foreign",
                null,
                null,
                "user_owner",
                "org_other");
            var milestone = store.CreateMilestone(
                Context(first, "ms-1", "POST milestones", "fp-1"),
                new ProjectMilestoneCreateInput(
                    "New York launch",
                    "private detail",
                    "2026-12-31",
                    "America/New_York"),
                "UTC").Resource!;
            _ = store.CreateMilestone(
                Context(first, "ms-2", "POST milestones", "fp-2"),
                new ProjectMilestoneCreateInput(
                    "Next day",
                    null,
                    "2027-01-01",
                    "UTC"),
                "UTC");
            _ = store.CreateMilestone(
                Context(archived, "ms-archived", "POST milestones", "fp-3"),
                new ProjectMilestoneCreateInput(
                    "Archived milestone",
                    null,
                    "2026-12-31",
                    "UTC"),
                "UTC");
            store.SetStatus(archived.ProjectId, ProjectStatuses.Archived);
            _ = store.CreateMilestone(
                Context(foreign, "ms-foreign", "POST milestones", "fp-4"),
                new ProjectMilestoneCreateInput(
                    "Foreign milestone",
                    null,
                    "2026-12-31",
                    "UTC"),
                "UTC");

            var resolver = new FixedResolver(
                ("statement-of-work", "1.0.0", "draft", "draft", false, null));
            var reader = new ProjectDatedRecordCalendarReader(store, resolver);
            var permitted = new HashSet<string>(StringComparer.Ordinal)
            {
                first.ProjectId,
                second.ProjectId,
                archived.ProjectId,
                foreign.ProjectId,
            };
            var from = new DateTimeOffset(2026, 12, 31, 0, 0, 0, TimeSpan.Zero);
            var to = new DateTimeOffset(2027, 1, 2, 0, 0, 0, TimeSpan.Zero);
            var beforeMidnight = new DateTimeOffset(2026, 12, 31, 20, 0, 0, TimeSpan.Zero);
            var scheduled = reader.ListMilestoneOccurrences(new(
                OrganizationIds.LocalOrganization,
                permitted,
                null,
                from,
                to,
                beforeMidnight,
                500));
            Assert.False(scheduled.Truncated);
            Assert.Equal(2, scheduled.Items.Count);
            Assert.Equal(milestone.MilestoneId, scheduled.Items[0].MilestoneId);
            Assert.Equal("scheduled", scheduled.Items[0].Status);
            Assert.DoesNotContain(scheduled.Items, item => item.ProjectId == foreign.ProjectId);
            Assert.DoesNotContain(scheduled.Items, item => item.ProjectId == archived.ProjectId);

            var overdue = reader.ListMilestoneOccurrences(new(
                OrganizationIds.LocalOrganization,
                permitted,
                first.ProjectId,
                from,
                to,
                new DateTimeOffset(2027, 1, 1, 5, 0, 0, TimeSpan.Zero),
                500));
            Assert.Equal("overdue", overdue.Items[0].Status);
            Assert.All(overdue.Items, item =>
                Assert.Equal(first.ProjectId, item.ProjectId));

            var limited = reader.ListMilestoneOccurrences(new(
                OrganizationIds.LocalOrganization,
                permitted,
                null,
                from,
                to,
                beforeMidnight,
                1));
            Assert.Single(limited.Items);
            Assert.True(limited.Truncated);

            Assert.Throws<ArgumentException>(() => reader.ListMilestoneOccurrences(new(
                OrganizationIds.LocalOrganization,
                permitted,
                null,
                from,
                from.AddDays(94),
                beforeMidnight,
                500)));
            Assert.Throws<ArgumentException>(() => reader.ListMilestoneOccurrences(new(
                OrganizationIds.LocalOrganization,
                permitted,
                null,
                from,
                to,
                beforeMidnight,
                0)));

            var target = store.CreateDeliverableTarget(
                Context(first, "target", "POST deliverable-targets", "fp-target"),
                new ProjectDeliverableTargetCreateInput(
                    "statement-of-work",
                    "1.0.0",
                    "draft",
                    "2026-12-31",
                    "UTC"),
                "UTC",
                _ => null).Resource!;
            _ = store.CreateDeliverableTarget(
                Context(first, "target-unknown", "POST deliverable-targets", "fp-unknown"),
                new ProjectDeliverableTargetCreateInput(
                    "removed-workflow",
                    "1.0.0",
                    "draft",
                    "2026-12-31",
                    "UTC"),
                "UTC",
                _ => null);
            _ = store.CreateDeliverableTarget(
                Context(archived, "target-archived", "POST deliverable-targets", "fp-arch"),
                new ProjectDeliverableTargetCreateInput(
                    "statement-of-work",
                    "1.0.0",
                    "draft",
                    "2026-12-31",
                    "UTC"),
                "UTC",
                _ => null);
            _ = store.CreateDeliverableTarget(
                Context(second, "target-second", "POST deliverable-targets", "fp-second"),
                new ProjectDeliverableTargetCreateInput(
                    "statement-of-work",
                    "1.0.0",
                    "draft",
                    "2026-12-31",
                    "UTC"),
                "UTC",
                _ => null);

            var scheduledTargets = reader.ListDeliverableTargetOccurrences(new(
                OrganizationIds.LocalOrganization,
                permitted,
                null,
                from,
                to,
                beforeMidnight,
                500));
            Assert.False(scheduledTargets.Truncated);
            Assert.Equal(3, scheduledTargets.Items.Count);
            Assert.Equal(
                ProjectDeliverableTargetStatuses.Scheduled,
                Assert.Single(scheduledTargets.Items, item =>
                    item.DeliverableTargetId == target.DeliverableTargetId).Status);
            Assert.Equal(
                ProjectDeliverableTargetStatuses.Unavailable,
                Assert.Single(scheduledTargets.Items, item =>
                    item.WorkflowId == "removed-workflow").Status);

            using (var connection = new SqliteConnection($"Data Source={database}"))
            {
                connection.Open();
                using var seed = connection.CreateCommand();
                seed.CommandText = """
                    INSERT INTO runs (
                        run_id, workflow_id, workflow_version, package_path, status,
                        inputs_json, created_at, updated_at, project_id, organization_id)
                    VALUES (
                        'run_1', 'statement-of-work', '1.0.0', '/tmp/package', 'succeeded',
                        '{}', '2026-12-20T00:00:00.0000000+00:00',
                        '2026-12-20T00:01:00.0000000+00:00', $project, 'org_local');
                    INSERT INTO project_artifacts (
                        project_id, artifact_id, version, artifact_type, status,
                        content_hash, run_id, step_id, attempt, created_at, slot)
                    VALUES (
                        $project, 'statement-of-work:draft', 1, 'step-output', 'draft',
                        'hash', 'run_1', 'draft', 1,
                        '2026-12-20T00:01:00.0000000+00:00', '');
                    """;
                seed.Parameters.AddWithValue("$project", first.ProjectId);
                seed.ExecuteNonQuery();
            }

            var produced = reader.ListDeliverableTargetOccurrences(new(
                OrganizationIds.LocalOrganization,
                permitted,
                first.ProjectId,
                from,
                to,
                new DateTimeOffset(2027, 1, 2, 0, 0, 0, TimeSpan.Zero),
                500));
            Assert.Equal(
                ProjectDeliverableTargetStatuses.Produced,
                Assert.Single(produced.Items, item =>
                    item.DeliverableTargetId == target.DeliverableTargetId).Status);
            Assert.Equal(
                ProjectDeliverableTargetStatuses.Unavailable,
                Assert.Single(produced.Items, item =>
                    item.WorkflowId == "removed-workflow").Status);
            var overdueTarget = reader.ListDeliverableTargetOccurrences(new(
                OrganizationIds.LocalOrganization,
                permitted,
                second.ProjectId,
                from,
                to,
                new DateTimeOffset(2027, 1, 2, 0, 0, 0, TimeSpan.Zero),
                500));
            Assert.Equal(
                ProjectDeliverableTargetStatuses.Overdue,
                Assert.Single(overdueTarget.Items).Status);
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public void Create_rollback_and_purge_hooks_clear_only_owned_dated_rows()
    {
        var root = TemporaryDirectory();
        try
        {
            var store = new ProjectStore(Path.Combine(root, "runs.db"));
            var local = store.Create("Local", null);
            var foreign = store.CreateInOrganization(
                "Foreign",
                null,
                null,
                "user_owner",
                "org_other");
            var rollbackCreate = store.CreateMilestone(
                Context(local, "rollback-create", "POST milestones", "fp-rollback"),
                new ProjectMilestoneCreateInput("Rollback", null, "2026-12-31", "UTC"),
                "UTC");
            Assert.Equal(ProjectDatedWriteOutcome.Success, rollbackCreate.Outcome);
            rollbackCreate.Rollback!();
            Assert.Empty(store.ListMilestones(local.ProjectId));
            Assert.Equal(
                ProjectDatedWriteOutcome.Success,
                store.CreateMilestone(
                    Context(local, "rollback-create", "POST milestones", "fp-rollback"),
                    new ProjectMilestoneCreateInput("Retried", null, "2026-12-31", "UTC"),
                    "UTC").Outcome);

            _ = store.CreateDeliverableTarget(
                Context(local, "local-target", "POST deliverable-targets", "fp-lt"),
                new ProjectDeliverableTargetCreateInput(
                    "statement-of-work",
                    "1.0.0",
                    "draft",
                    "2026-12-31",
                    "UTC"),
                "UTC",
                _ => null);
            var foreignMilestone = store.CreateMilestone(
                Context(foreign, "foreign-ms", "POST milestones", "fp-fms"),
                new ProjectMilestoneCreateInput("Foreign", null, "2026-12-31", "UTC"),
                "UTC").Resource!;

            Assert.True(store.PurgeOrganization(OrganizationIds.LocalOrganization) > 0);
            Assert.Empty(store.ListMilestones(local.ProjectId));
            Assert.Empty(store.ListDeliverableTargets(local.ProjectId));
            Assert.NotNull(store.Get(local.ProjectId));
            Assert.Equal(
                foreignMilestone.MilestoneId,
                Assert.Single(store.ListMilestones(foreign.ProjectId)).MilestoneId);

            Assert.True(store.PurgeAllDatedRecords() > 0);
            Assert.Empty(store.ListMilestones(foreign.ProjectId));
            Assert.NotNull(store.Get(foreign.ProjectId));
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public void Project_backup_restore_uses_explicit_schema_and_clears_stale_rows()
    {
        var root = TemporaryDirectory();
        try
        {
            var database = Path.Combine(root, "source", "runs.db");
            _ = new WorkflowRunStore(database);
            var store = new ProjectStore(database);
            var project = store.Create("Backup", null);
            var milestone = store.CreateMilestone(
                Context(project, "backup-milestone", "POST milestones", "fp-m"),
                new ProjectMilestoneCreateInput("Backed up", null, "2026-12-31", "UTC"),
                "UTC").Resource!;
            _ = store.CreateDeliverableTarget(
                Context(project, "backup-target", "POST deliverable-targets", "fp-t"),
                new ProjectDeliverableTargetCreateInput(
                    "statement-of-work",
                    "1.0.0",
                    "draft",
                    "2026-12-31",
                    "UTC"),
                "UTC",
                _ => null);
            var archive = Path.Combine(root, "project.zip");
            ProjectBackup.Create(database, project.ProjectId, archive);

            var fresh = Path.Combine(root, "fresh", "runs.db");
            var restoredId = ProjectBackup.Restore(fresh, archive);
            Assert.Equal(project.ProjectId, restoredId);
            var restored = new ProjectStore(fresh);
            Assert.NotNull(restored.Get(project.ProjectId));
            Assert.Equal(milestone.MilestoneId, Assert.Single(restored.ListMilestones(project.ProjectId)).MilestoneId);
            Assert.Single(restored.ListDeliverableTargets(project.ProjectId));
            using (var connection = new SqliteConnection($"Data Source={fresh}"))
            {
                connection.Open();
                using var index = connection.CreateCommand();
                index.CommandText = """
                    SELECT COUNT(*) FROM sqlite_master
                    WHERE type = 'index'
                      AND name IN (
                          'project_milestones_project_due',
                          'project_deliverable_targets_identity',
                          'project_subresource_idempotency_scope');
                    """;
                Assert.Equal(3, Convert.ToInt32(index.ExecuteScalar()));

                using var invalid = connection.CreateCommand();
                invalid.CommandText = """
                    INSERT INTO project_milestones (
                        milestone_id, project_id, title, due_date, time_zone, status,
                        version, created_at, updated_at)
                    VALUES (
                        'ms_invalid', $project, 'Bad', '2026-12-31', 'UTC', 'bad',
                        1, '2026-12-01T00:00:00.0000000+00:00',
                        '2026-12-01T00:00:00.0000000+00:00');
                    """;
                invalid.Parameters.AddWithValue("$project", project.ProjectId);
                Assert.Throws<SqliteException>(() => invalid.ExecuteNonQuery());
            }

            // Stale dated rows and idempotency must disappear on overwrite restore.
            _ = store.CreateMilestone(
                Context(project, "stale-milestone", "POST milestones", "fp-stale-m"),
                new ProjectMilestoneCreateInput("Stale", null, "2027-01-01", "UTC"),
                "UTC");
            _ = store.CreateDeliverableTarget(
                Context(project, "stale-target", "POST deliverable-targets", "fp-stale-t"),
                new ProjectDeliverableTargetCreateInput(
                    "statement-of-work",
                    "1.0.0",
                    "other-output",
                    "2027-01-01",
                    "UTC"),
                "UTC",
                _ => null);
            ProjectBackup.Restore(database, archive, overwrite: true);
            var after = new ProjectStore(database);
            Assert.Equal(milestone.MilestoneId, Assert.Single(after.ListMilestones(project.ProjectId)).MilestoneId);
            Assert.Single(after.ListDeliverableTargets(project.ProjectId));
            using (var connection = new SqliteConnection($"Data Source={database}"))
            {
                connection.Open();
                using var count = connection.CreateCommand();
                count.CommandText =
                    "SELECT COUNT(*) FROM project_subresource_idempotency WHERE project_id = $project;";
                count.Parameters.AddWithValue("$project", project.ProjectId);
                Assert.Equal(0, Convert.ToInt32(count.ExecuteScalar()));
            }
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public void Old_project_archive_without_dated_tables_restores_current_schema_empty()
    {
        var root = TemporaryDirectory();
        try
        {
            var source = Path.Combine(root, "old", "runs.db");
            Directory.CreateDirectory(Path.GetDirectoryName(source)!);
            using (var connection = new SqliteConnection($"Data Source={source}"))
            {
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = """
                    CREATE TABLE projects (
                        project_id TEXT PRIMARY KEY,
                        name TEXT NOT NULL,
                        description TEXT NULL,
                        status TEXT NOT NULL,
                        settings_json TEXT NOT NULL,
                        root_directory TEXT NOT NULL,
                        created_at TEXT NOT NULL,
                        updated_at TEXT NOT NULL,
                        owner_user_id TEXT NULL,
                        organization_id TEXT NULL
                    );
                    INSERT INTO projects (
                        project_id, name, description, status, settings_json,
                        root_directory, created_at, updated_at, owner_user_id, organization_id)
                    VALUES (
                        'project_legacy_archive', 'Legacy archive', NULL, 'active',
                        '{"version":1}', '/tmp/legacy',
                        '2026-12-01T00:00:00.0000000+00:00',
                        '2026-12-01T00:00:00.0000000+00:00',
                        'user_owner', 'org_local');
                    """;
                command.ExecuteNonQuery();
            }

            var archive = Path.Combine(root, "legacy.zip");
            ProjectBackup.Create(source, "project_legacy_archive", archive);
            var restoredDatabase = Path.Combine(root, "restored", "runs.db");
            var projectId = ProjectBackup.Restore(restoredDatabase, archive);
            Assert.Equal("project_legacy_archive", projectId);
            var restored = new ProjectStore(restoredDatabase);
            Assert.NotNull(restored.Get(projectId));
            Assert.Empty(restored.ListMilestones(projectId));
            Assert.Empty(restored.ListDeliverableTargets(projectId));
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task Host_dated_record_api_handles_idempotency_etags_targets_audit_and_isolation()
    {
        var data = TemporaryDirectory();
        try
        {
            await using var server = await new WebCommand()
                .StartAsync(new WebCommandOptions
                {
                    Port = 0,
                    WorkflowsDirectory = TestWorkflowPackages.AllDirectory,
                    DataDirectory = data,
                });
            using var client = server.CreateClient();

            using var createdProject = await client.PostAsJsonAsync(
                "/api/projects",
                new { name = "Dated API project" });
            Assert.Equal(HttpStatusCode.Created, createdProject.StatusCode);
            using var projectJson = JsonDocument.Parse(
                await createdProject.Content.ReadAsStringAsync());
            var projectId = projectJson.RootElement.GetProperty("projectId").GetString()!;

            using var missingKey = await client.PostAsJsonAsync(
                $"/api/projects/{projectId}/milestones",
                new { title = "No key", dueDate = "2026-12-31" });
            Assert.Equal(HttpStatusCode.BadRequest, missingKey.StatusCode);

            var createBody = new
            {
                title = "Client kickoff",
                description = "SECRET-MILESTONE-DETAIL",
                dueDate = "2026-12-31",
                timeZone = "America/New_York",
            };
            using var created = await SendJsonAsync(
                client,
                HttpMethod.Post,
                $"/api/projects/{projectId}/milestones",
                createBody,
                idempotencyKey: "milestone-create-1");
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            var createdEtag = created.Headers.ETag?.Tag;
            Assert.False(string.IsNullOrWhiteSpace(createdEtag));
            using var milestoneJson = JsonDocument.Parse(
                await created.Content.ReadAsStringAsync());
            var milestoneId = milestoneJson.RootElement
                .GetProperty("milestoneId").GetString()!;
            Assert.Equal(1, milestoneJson.RootElement.GetProperty("version").GetInt32());

            using var replay = await SendJsonAsync(
                client,
                HttpMethod.Post,
                $"/api/projects/{projectId}/milestones",
                createBody,
                idempotencyKey: "milestone-create-1");
            Assert.Equal(HttpStatusCode.Created, replay.StatusCode);
            Assert.Equal("true", replay.Headers.GetValues("Idempotency-Replayed").Single());
            Assert.Equal(createdEtag, replay.Headers.ETag?.Tag);

            using var conflict = await SendJsonAsync(
                client,
                HttpMethod.Post,
                $"/api/projects/{projectId}/milestones",
                new { title = "Different", dueDate = "2026-12-31" },
                idempotencyKey: "milestone-create-1");
            Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
            using (var conflictJson = JsonDocument.Parse(await conflict.Content.ReadAsStringAsync()))
            {
                Assert.Equal(
                    "project.idempotency.conflict",
                    conflictJson.RootElement.GetProperty("code").GetString());
            }

            using var listed = await client.GetAsync(
                $"/api/projects/{projectId}/milestones");
            using (var listJson = JsonDocument.Parse(await listed.Content.ReadAsStringAsync()))
            {
                Assert.Equal(1, listJson.RootElement.GetArrayLength());
            }

            using var missingIfMatch = await SendJsonAsync(
                client,
                HttpMethod.Patch,
                $"/api/projects/{projectId}/milestones/{milestoneId}",
                new { title = "No precondition" },
                idempotencyKey: "milestone-update-missing");
            Assert.Equal((HttpStatusCode)428, missingIfMatch.StatusCode);

            using var stale = await SendJsonAsync(
                client,
                HttpMethod.Patch,
                $"/api/projects/{projectId}/milestones/{milestoneId}",
                new { title = "Stale" },
                idempotencyKey: "milestone-update-stale",
                ifMatch: "\"wrong-etag\"");
            Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);

            using var updated = await SendJsonAsync(
                client,
                HttpMethod.Patch,
                $"/api/projects/{projectId}/milestones/{milestoneId}",
                new { title = "Client kickoff moved", dueDate = "2027-01-04" },
                idempotencyKey: "milestone-update-1",
                ifMatch: createdEtag);
            Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
            var updatedEtag = updated.Headers.ETag?.Tag;
            Assert.NotEqual(createdEtag, updatedEtag);
            using (var updatedJson = JsonDocument.Parse(await updated.Content.ReadAsStringAsync()))
            {
                Assert.Equal(2, updatedJson.RootElement.GetProperty("version").GetInt32());
            }

            using var deleted = await SendWithoutBodyAsync(
                client,
                HttpMethod.Delete,
                $"/api/projects/{projectId}/milestones/{milestoneId}",
                idempotencyKey: "milestone-delete-1",
                ifMatch: updatedEtag);
            Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
            using var deleteReplay = await SendWithoutBodyAsync(
                client,
                HttpMethod.Delete,
                $"/api/projects/{projectId}/milestones/{milestoneId}",
                idempotencyKey: "milestone-delete-1",
                ifMatch: updatedEtag);
            Assert.Equal(HttpStatusCode.NoContent, deleteReplay.StatusCode);
            using var emptyAfterDelete = await client.GetAsync(
                $"/api/projects/{projectId}/milestones");
            using (var emptyJson = JsonDocument.Parse(await emptyAfterDelete.Content.ReadAsStringAsync()))
            {
                Assert.Equal(0, emptyJson.RootElement.GetArrayLength());
            }

            using var target = await SendJsonAsync(
                client,
                HttpMethod.Post,
                $"/api/projects/{projectId}/deliverable-targets",
                new
                {
                    workflowId = "statement-of-work",
                    workflowVersion = "1.0.0",
                    outputName = "draft",
                    targetDate = "2026-12-31",
                    timeZone = "UTC",
                },
                idempotencyKey: "target-create-1");
            Assert.Equal(HttpStatusCode.Created, target.StatusCode);
            var targetEtag = target.Headers.ETag?.Tag;
            using var targetJson = JsonDocument.Parse(await target.Content.ReadAsStringAsync());
            var targetId = targetJson.RootElement.GetProperty("deliverableTargetId").GetString()!;

            using var invalidTarget = await SendJsonAsync(
                client,
                HttpMethod.Post,
                $"/api/projects/{projectId}/deliverable-targets",
                new
                {
                    workflowId = "statement-of-work",
                    workflowVersion = "1.0.0",
                    outputName = "missing",
                    targetDate = "2026-12-31",
                },
                idempotencyKey: "target-invalid");
            Assert.Equal(HttpStatusCode.BadRequest, invalidTarget.StatusCode);

            using var duplicateTarget = await SendJsonAsync(
                client,
                HttpMethod.Post,
                $"/api/projects/{projectId}/deliverable-targets",
                new
                {
                    workflowId = "statement-of-work",
                    workflowVersion = "1.0.0",
                    outputName = "draft",
                    targetDate = "2027-01-01",
                },
                idempotencyKey: "target-duplicate");
            Assert.Equal(HttpStatusCode.Conflict, duplicateTarget.StatusCode);

            using var targetUpdated = await SendJsonAsync(
                client,
                HttpMethod.Patch,
                $"/api/projects/{projectId}/deliverable-targets/{targetId}",
                new { targetDate = "2027-01-15", timeZone = "Europe/Paris" },
                idempotencyKey: "target-update-1",
                ifMatch: targetEtag);
            Assert.Equal(HttpStatusCode.OK, targetUpdated.StatusCode);

            using var targetDeleted = await SendWithoutBodyAsync(
                client,
                HttpMethod.Delete,
                $"/api/projects/{projectId}/deliverable-targets/{targetId}",
                idempotencyKey: "target-delete-1",
                ifMatch: targetUpdated.Headers.ETag?.Tag);
            Assert.Equal(HttpStatusCode.NoContent, targetDeleted.StatusCode);

            using var auditResponse = await client.GetAsync("/api/audit/events?limit=200");
            Assert.Equal(HttpStatusCode.OK, auditResponse.StatusCode);
            var auditText = await auditResponse.Content.ReadAsStringAsync();
            Assert.DoesNotContain("SECRET-MILESTONE-DETAIL", auditText, StringComparison.Ordinal);
            using var audit = JsonDocument.Parse(auditText);
            var eventTypes = audit.RootElement.GetProperty("items")
                .EnumerateArray()
                .Select(item => item.GetProperty("eventType").GetString())
                .ToArray();
            foreach (var expected in new[]
                     {
                         "project.milestone.created",
                         "project.milestone.updated",
                         "project.milestone.deleted",
                         "project.deliverable_target.set",
                         "project.deliverable_target.cleared",
                     })
            {
                Assert.Contains(expected, eventTypes);
            }

            using var archived = await client.PostAsync(
                $"/api/projects/{projectId}/archive",
                null);
            Assert.Equal(HttpStatusCode.OK, archived.StatusCode);
            using var archivedWrite = await SendJsonAsync(
                client,
                HttpMethod.Post,
                $"/api/projects/{projectId}/milestones",
                new { title = "Archived", dueDate = "2026-12-31" },
                idempotencyKey: "milestone-archived");
            Assert.Equal(HttpStatusCode.Conflict, archivedWrite.StatusCode);

            using var second = await client.PostAsJsonAsync(
                "/api/projects",
                new { name = "Foreign project" });
            Assert.Equal(HttpStatusCode.Created, second.StatusCode);
            using var secondJson = JsonDocument.Parse(
                await second.Content.ReadAsStringAsync());
            var foreignId = secondJson.RootElement.GetProperty("projectId").GetString()!;
            using (var connection = new SqliteConnection($"Data Source={Path.Combine(data, "runs.db")}"))
            {
                connection.Open();
                using var update = connection.CreateCommand();
                update.CommandText =
                    "UPDATE projects SET organization_id = 'org_foreign' WHERE project_id = $id;";
                update.Parameters.AddWithValue("$id", foreignId);
                update.ExecuteNonQuery();
            }

            using var hidden = await client.GetAsync(
                $"/api/projects/{foreignId}/milestones");
            Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);

            // Audit unavailable fails closed before a new dated write.
            var auditPath = Path.Combine(data, "audit.db");
            File.Move(auditPath, auditPath + ".bak");
            Directory.CreateDirectory(auditPath);
            using var refused = await SendJsonAsync(
                client,
                HttpMethod.Post,
                $"/api/projects/{projectId}/milestones",
                new { title = "Refused", dueDate = "2026-12-31" },
                idempotencyKey: "milestone-audit-refused");
            Assert.Equal(HttpStatusCode.ServiceUnavailable, refused.StatusCode);
        }
        finally
        {
            Delete(data);
        }
    }

    [Fact]
    public void New_project_dated_routes_are_registered_with_project_permissions()
    {
        foreach (var (method, pattern, permission) in new[]
                 {
                     ("GET", "/api/projects/{projectId}/milestones", RbacPermissions.ProjectRead),
                     ("POST", "/api/projects/{projectId}/milestones", RbacPermissions.ProjectUpdate),
                     ("PATCH", "/api/projects/{projectId}/milestones/{milestoneId}", RbacPermissions.ProjectUpdate),
                     ("DELETE", "/api/projects/{projectId}/milestones/{milestoneId}", RbacPermissions.ProjectUpdate),
                     ("GET", "/api/projects/{projectId}/deliverable-targets", RbacPermissions.ProjectRead),
                     ("POST", "/api/projects/{projectId}/deliverable-targets", RbacPermissions.ProjectUpdate),
                     ("PATCH", "/api/projects/{projectId}/deliverable-targets/{targetId}", RbacPermissions.ProjectUpdate),
                     ("DELETE", "/api/projects/{projectId}/deliverable-targets/{targetId}", RbacPermissions.ProjectUpdate),
                 })
        {
            Assert.True(RbacRoutePolicy.TryGetRequirement(method, pattern, out var requirement));
            Assert.Equal(RbacScopeKind.Project, requirement.Kind);
            Assert.Equal(permission, requirement.Permission);
            Assert.False(requirement.HumanOnly);
        }
    }

    [Fact]
    public async Task Full_instance_backup_round_trips_project_dated_records()
    {
        var root = TemporaryDirectory();
        try
        {
            var data = Path.Combine(root, "data");
            var database = Path.Combine(data, "runs.db");
            _ = new WorkflowRunStore(database);
            var store = new ProjectStore(database);
            var project = store.Create("Full backup", null);
            using (var connection = new SqliteConnection($"Data Source={database}"))
            {
                connection.Open();
                using var update = connection.CreateCommand();
                update.CommandText =
                    "UPDATE projects SET organization_id = NULL WHERE project_id = $id;";
                update.Parameters.AddWithValue("$id", project.ProjectId);
                update.ExecuteNonQuery();
            }

            var milestone = store.CreateMilestone(
                Context(project, "full-milestone", "POST milestones", "fp-full-m"),
                new ProjectMilestoneCreateInput("Full backup milestone", null, "2026-12-31", "UTC"),
                "UTC").Resource!;
            var target = store.CreateDeliverableTarget(
                Context(project, "full-target", "POST deliverable-targets", "fp-full-t"),
                new ProjectDeliverableTargetCreateInput(
                    "statement-of-work",
                    "1.0.0",
                    "draft",
                    "2026-12-31",
                    "UTC"),
                "UTC",
                _ => null).Resource!;
            var passphraseFile = Path.Combine(root, "passphrase.txt");
            File.WriteAllText(passphraseFile, "full instance dated passphrase 2026\n");
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(
                    passphraseFile,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }

            var policy = new BackupPolicy
            {
                PassphraseFile = passphraseFile,
                RetentionCount = 2,
            };
            var service = new FullInstanceBackupService(data, policy);
            var backup = await service.CreateAsync(
                new DateTimeOffset(2026, 12, 27, 12, 0, 0, TimeSpan.Zero));
            var archive = Path.Combine(
                service.DestinationDirectory,
                backup.BackupId + FullInstanceBackupService.ArchiveExtension);
            var restored = Path.Combine(root, "restored");
            FullInstanceBackupService.Restore(archive, restored, passphraseFile, policy);
            var restoredStore = new ProjectStore(Path.Combine(restored, "runs.db"));
            Assert.Equal(
                milestone.MilestoneId,
                Assert.Single(restoredStore.ListMilestones(project.ProjectId)).MilestoneId);
            Assert.Equal(
                target.DeliverableTargetId,
                Assert.Single(restoredStore.ListDeliverableTargets(project.ProjectId)).DeliverableTargetId);
        }
        finally
        {
            Delete(root);
        }
    }

    private static ProjectSubresourceWriteContext Context(
        ProjectRecord project,
        string key,
        string route,
        string fingerprint) =>
        new(
            string.IsNullOrWhiteSpace(project.OrganizationId)
                ? OrganizationIds.LocalOrganization
                : project.OrganizationId,
            project.ProjectId,
            "user_owner",
            route,
            key,
            fingerprint);

    private static async Task<HttpResponseMessage> SendJsonAsync(
        HttpClient client,
        HttpMethod method,
        string path,
        object body,
        string? idempotencyKey = null,
        string? ifMatch = null)
    {
        var request = new HttpRequestMessage(method, path)
        {
            Content = JsonContent.Create(body),
        };
        if (idempotencyKey is not null)
        {
            request.Headers.TryAddWithoutValidation("Idempotency-Key", idempotencyKey);
        }

        if (ifMatch is not null)
        {
            request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        }

        return await client.SendAsync(request);
    }

    private static async Task<HttpResponseMessage> SendWithoutBodyAsync(
        HttpClient client,
        HttpMethod method,
        string path,
        string? idempotencyKey = null,
        string? ifMatch = null)
    {
        var request = new HttpRequestMessage(method, path);
        if (idempotencyKey is not null)
        {
            request.Headers.TryAddWithoutValidation("Idempotency-Key", idempotencyKey);
        }

        if (ifMatch is not null)
        {
            request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        }

        return await client.SendAsync(request);
    }

    private static string TemporaryDirectory() =>
        Directory.CreateDirectory(
            Path.Combine(
                Path.GetTempPath(),
                "storyforge-project-dated",
                Guid.NewGuid().ToString("N")))
            .FullName;

    private static void Delete(string directory)
    {
        SqliteConnection.ClearAllPools();
        try
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private sealed class MutableTimeProvider(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset _now = start;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan span) => _now = _now.Add(span);
    }

    private sealed class FixedResolver : IProjectDeliverableCatalogResolver
    {
        private readonly Dictionary<(string Workflow, string Version, string Output),
            ProjectDeliverableOutputDescriptor> _descriptors = [];

        public FixedResolver(params (string Workflow, string Version, string Output,
            string? SourceStepId, bool IsBinary, string? SourcePort)[] descriptors)
        {
            foreach (var descriptor in descriptors)
            {
                _descriptors[(descriptor.Workflow, descriptor.Version, descriptor.Output)] =
                    new(
                        descriptor.SourceStepId,
                        descriptor.IsBinary,
                        descriptor.SourcePort);
            }
        }

        public ProjectDeliverableOutputDescriptor? Resolve(
            string organizationId,
            string workflowId,
            string workflowVersion,
            string outputName) =>
            _descriptors.TryGetValue(
                (workflowId, workflowVersion, outputName),
                out var descriptor)
                ? descriptor
                : null;
    }
}
