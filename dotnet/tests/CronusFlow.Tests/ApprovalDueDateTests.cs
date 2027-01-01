using System.Globalization;
using System.IO.Compression;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using CronusFlow.App.Security;
using CronusFlow.App.Web.Projects;
using CronusFlow.App.Web.Workflows;
using CronusFlow.Conductor.Projects;
using CronusFlow.Conductor.Workflows;
using CronusFlow.Conductor.Workflows.Runs;
using CronusFlow.Core.Projects;
using CronusFlow.Core.Workflows;

namespace CronusFlow.Tests;

/// <summary>
/// Approval deadlines are relative step configuration materialized once per
/// pending approval interval, with server-computed instant overdue metadata.
/// </summary>
public sealed class ApprovalDueDateTests
{
    [Fact]
    public void Approval_due_config_accepts_boundaries_and_rejects_bad_values()
    {
        var approvalType = WorkflowStepTypes.Platform.Single(type =>
            type.Id == "human.approval" && type.Version == "1.0.0");
        var dueInSeconds = approvalType.Configuration.Single(
            item => item.Name == "dueInSeconds");
        Assert.Equal(WorkflowFieldType.Integer, dueInSeconds.Type);
        Assert.Equal(60m, dueInSeconds.Minimum);
        Assert.Equal(2592000m, dueInSeconds.Maximum);
        Assert.Contains(
            approvalType.Configuration,
            item => item.Name == "dueTimeZone" && !item.Required);

        var root = TemporaryDirectory();
        try
        {
            foreach (var (index, config, valid) in new (int Index, string[] Config, bool Valid)[]
                     {
                         (0, [], true),
                         (1, ["dueInSeconds: 60", "dueTimeZone: America/New_York"], true),
                         (2, ["dueInSeconds: 2592000"], true),
                         (3, ["dueInSeconds: 59"], false),
                         (4, ["dueInSeconds: 2592001"], false),
                         (5, ["dueInSeconds: abc"], false),
                         (6, ["dueInSeconds: 60", "dueTimeZone: Europe/Not_A_Zone"], false),
                         (7, ["dueInSeconds: 60", "dueTimeZone: Eastern Standard Time"], false),
                     })
            {
                var path = WriteSingleApprovalPackage(root, index, config);
                var loaded = Loader().Load(path);
                Assert.True(
                    valid == loaded.IsValid,
                    $"case {index}: {string.Join("; ", loaded.Diagnostics.Select(item => item.Message))}");
                if (!valid)
                {
                    Assert.Contains(
                        loaded.Diagnostics,
                        diagnostic => diagnostic.Code == WorkflowDiagnosticCodes.StepConfigType);
                }
            }
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task Gate_records_relative_due_zone_and_pending_metadata()
    {
        var root = TemporaryDirectory();
        try
        {
            var package = Load(WriteSingleApprovalPackage(
                root,
                0,
                ["dueInSeconds: 3600", "dueTimeZone: America/New_York"]));
            var store = new WorkflowRunStore(Path.Combine(root, "data", "runs.db"));
            var service = new WorkflowRunService(
                store,
                Loader(),
                new FakeRuntime(),
                approvalTimeZoneResolver: (_, _) => "Europe/Berlin");
            var runId = service.Start(
                package,
                Inputs(),
                projectId: "project_test",
                organizationId: "org_test");
            await service.ExecuteAsync(runId);

            var round = store.GetOpenApprovalRound(runId, "approve");
            Assert.NotNull(round);
            Assert.Equal(1, round.Round);
            Assert.Equal(round.OpenedAt.AddSeconds(3600), round.DueAt);
            Assert.Equal("America/New_York", round.TimeZone);
            Assert.Null(round.ClosedAt);

            var pending = Assert.Single(store.ListPendingApprovals("project_test"));
            Assert.Equal(round.ApprovalRoundId, pending.ApprovalRoundId);
            Assert.Equal(round.OpenedAt, pending.OpenedAt);
            Assert.Equal(round.OpenedAt, pending.WaitingSince);
            Assert.Equal(round.DueAt, pending.DueAt);
            Assert.Equal(round.TimeZone, pending.TimeZone);

            var api = new WorkflowRunApi(
                service,
                Loader(),
                new ProjectStore(store.DatabasePath),
                autoRun: false);
            var waiting = api.Get(runId)!;
            Assert.Equal(round.ApprovalRoundId, waiting.PendingApprovalRoundId);
            Assert.Equal(round.DueAt, waiting.PendingDueAt);
            Assert.Equal("America/New_York", waiting.PendingTimeZone);
            Assert.False(waiting.PendingIsOverdue);

            service.Decide(runId, "approve", "approved", "tester", null);
            Assert.Null(store.GetOpenApprovalRound(runId, "approve"));
            var closed = Assert.Single(store.GetApprovalRounds(runId));
            Assert.Equal(round.ApprovalRoundId, closed.ApprovalRoundId);
            Assert.Equal(round.DueAt, closed.DueAt);
            Assert.Equal(round.TimeZone, closed.TimeZone);
            Assert.NotNull(closed.ClosedAt);

            var approval = store.GetApproval(runId, "approve")!;
            Assert.Equal(round.ApprovalRoundId, approval.ApprovalRoundId);
            Assert.Equal(round.DueAt, approval.DueAt);
            Assert.Equal(round.TimeZone, approval.TimeZone);
            var decided = api.Get(runId)!;
            Assert.Equal(round.ApprovalRoundId, decided.Approvals.Single().ApprovalRoundId);
            Assert.Equal(round.DueAt, decided.Approvals.Single().DueAt);
            Assert.Null(decided.PendingDueAt);
            Assert.False(decided.PendingIsOverdue);
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task Gate_uses_organization_default_zone_and_keeps_missing_deadlines_empty()
    {
        var root = TemporaryDirectory();
        try
        {
            var duePackage = Load(WriteSingleApprovalPackage(
                root,
                0,
                ["dueInSeconds: 60"]));
            var plainPackage = Load(WriteSingleApprovalPackage(root, 1, []));
            var store = new WorkflowRunStore(Path.Combine(root, "data", "runs.db"));
            var service = new WorkflowRunService(
                store,
                Loader(),
                new FakeRuntime(),
                approvalTimeZoneResolver: (organizationId, _) =>
                    organizationId == "org_default" ? "Europe/Berlin" : null);

            var dueRun = service.Start(
                duePackage,
                Inputs(),
                projectId: "project_default",
                organizationId: "org_default");
            await service.ExecuteAsync(dueRun);
            Assert.Equal(
                "Europe/Berlin",
                store.GetOpenApprovalRound(dueRun, "approve")!.TimeZone);

            var utcRun = service.Start(
                duePackage,
                Inputs(),
                projectId: "project_fallback",
                organizationId: "org_missing");
            await service.ExecuteAsync(utcRun);
            Assert.Equal(
                "UTC",
                store.GetOpenApprovalRound(utcRun, "approve")!.TimeZone);

            var plainRun = service.Start(
                plainPackage,
                Inputs(),
                projectId: "project_plain",
                organizationId: "org_default");
            await service.ExecuteAsync(plainRun);
            var plainRound = store.GetOpenApprovalRound(plainRun, "approve")!;
            Assert.Null(plainRound.DueAt);
            Assert.Null(plainRound.TimeZone);
            var plainPending = Assert.Single(store.ListPendingApprovals("project_plain"));
            Assert.Null(plainPending.DueAt);
            Assert.Null(plainPending.TimeZone);
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task Change_request_closes_round_and_reopened_gate_gets_new_round()
    {
        var root = TemporaryDirectory();
        try
        {
            var package = Load(WriteSingleApprovalPackage(
                root,
                0,
                ["dueInSeconds: 300", "dueTimeZone: UTC", "reviseStep: revise"],
                revise: true));
            var store = new WorkflowRunStore(Path.Combine(root, "data", "runs.db"));
            var service = new WorkflowRunService(store, Loader(), new FakeRuntime());
            var runId = service.Start(package, Inputs(), projectId: "project_test");
            await service.ExecuteAsync(runId);

            var first = store.GetOpenApprovalRound(runId, "approve")!;
            Assert.Equal(1, first.Round);
            Assert.Equal(first.OpenedAt.AddSeconds(300), first.DueAt);

            service.Decide(
                runId,
                "approve",
                "changes_requested",
                "tester",
                "Shorten the draft.");
            var closedFirst = Assert.Single(store.GetApprovalRounds(runId));
            Assert.Equal(first.ApprovalRoundId, closedFirst.ApprovalRoundId);
            Assert.Equal(first.DueAt, closedFirst.DueAt);
            Assert.NotNull(closedFirst.ClosedAt);
            var history = store.GetApprovals(runId).Single();
            Assert.Equal("changes_requested", history.Decision);
            Assert.Equal(first.ApprovalRoundId, history.ApprovalRoundId);
            Assert.Equal(first.DueAt, history.DueAt);

            await service.ExecuteAsync(runId);
            var rounds = store.GetApprovalRounds(runId);
            Assert.Equal(2, rounds.Count);
            var second = Assert.Single(rounds, item => item.ClosedAt is null);
            Assert.NotEqual(first.ApprovalRoundId, second.ApprovalRoundId);
            Assert.Equal(2, second.Round);
            Assert.Equal(second.OpenedAt.AddSeconds(300), second.DueAt);
            Assert.Equal("UTC", second.TimeZone);
            var pending = Assert.Single(store.ListPendingApprovals("project_test"));
            Assert.Equal(second.ApprovalRoundId, pending.ApprovalRoundId);
            Assert.Equal(second.DueAt, pending.DueAt);

            service.Decide(runId, "approve", "approved", "tester", null);
            Assert.Equal(
                2,
                store.GetApprovalRounds(runId).Count(item => item.ClosedAt is not null));
            await service.ExecuteAsync(runId);
            Assert.Equal(WorkflowRunStatuses.Succeeded, store.GetRun(runId)!.Status);
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task Synthetic_change_request_history_does_not_open_an_approval_round()
    {
        var root = TemporaryDirectory();
        try
        {
            var package = Load(WriteTwoGatePackage(root));
            var store = new WorkflowRunStore(Path.Combine(root, "data", "runs.db"));
            var service = new WorkflowRunService(store, Loader(), new FakeRuntime());
            var runId = service.Start(package, Inputs(), projectId: "project_test");
            await service.ExecuteAsync(runId);

            var gateOneFirst = store.GetOpenApprovalRound(runId, "gate-one")!;
            service.Decide(runId, "gate-one", "approved", "tester", null);
            await service.ExecuteAsync(runId);
            var gateTwoFirst = store.GetOpenApprovalRound(runId, "gate-two")!;

            service.Decide(
                runId,
                "gate-two",
                "changes_requested",
                "tester",
                "Tighten it.");
            await service.ExecuteAsync(runId);
            Assert.Equal("gate-one", store.GetPendingStepId(runId));

            var rounds = store.GetApprovalRounds(runId);
            Assert.Equal(3, rounds.Count);
            Assert.Single(rounds, item =>
                item.StepId == "gate-one" && item.Round == 1
                && item.ApprovalRoundId == gateOneFirst.ApprovalRoundId);
            Assert.Single(rounds, item =>
                item.StepId == "gate-two" && item.Round == 1
                && item.ApprovalRoundId == gateTwoFirst.ApprovalRoundId
                && item.ClosedAt is not null);
            var reopened = Assert.Single(rounds, item =>
                item.StepId == "gate-one" && item.ClosedAt is null);
            Assert.Equal(3, reopened.Round);
            Assert.Equal(reopened.OpenedAt.AddSeconds(300), reopened.DueAt);
            Assert.DoesNotContain(
                rounds,
                item => item.StepId == "gate-one" && item.Round == 2);

            var gateOneHistory = store.GetApprovals(runId)
                .Where(item => item.StepId == "gate-one")
                .OrderBy(item => item.Round)
                .ToArray();
            Assert.Equal([1, 2], gateOneHistory.Select(item => item.Round));
            Assert.Equal(
                ["approved", "changes_requested"],
                gateOneHistory.Select(item => item.Decision));
            Assert.Equal("system", gateOneHistory[1].Actor);
            Assert.Equal(gateOneFirst.ApprovalRoundId, gateOneHistory[0].ApprovalRoundId);
            Assert.Null(gateOneHistory[1].ApprovalRoundId);
            Assert.Null(gateOneHistory[1].DueAt);
            Assert.Null(gateOneHistory[1].TimeZone);
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public void Old_schema_and_runs_without_rounds_stay_readable()
    {
        var root = TemporaryDirectory();
        try
        {
            var database = Path.Combine(root, "runs.db");
            _ = new WorkflowRunStore(database);
            using (var connection = new SqliteConnection($"Data Source={database}"))
            {
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = """
                    INSERT INTO runs (
                        run_id, workflow_id, workflow_version, package_path, status,
                        provider, model, inputs_json, error, created_at, updated_at,
                        project_id)
                    VALUES
                        ('run_old_done', 'pkg', '1.0.0', '/tmp/pkg', 'succeeded',
                         NULL, NULL, '{}', NULL, '2026-12-13T00:00:00+00:00',
                         '2026-12-13T00:00:00+00:00', 'project_old'),
                        ('run_old_wait', 'pkg', '1.0.0', '/tmp/pkg',
                         'waiting_for_approval', NULL, NULL, '{}', NULL,
                         '2026-12-13T01:00:00+00:00',
                         '2026-12-13T01:00:00+00:00', 'project_old');
                    INSERT INTO approvals (
                        run_id, step_id, round, decision, actor, note, decided_at)
                    VALUES ('run_old_done', 'approve', 1, 'approved', 'tester',
                        NULL, '2026-12-13T00:30:00+00:00');
                    INSERT INTO run_events (
                        run_id, sequence, type, payload_json, created_at)
                    VALUES ('run_old_wait', 1, 'run.waiting_for_approval',
                        '{"stepId":"approve"}', '2026-12-13T01:00:00+00:00');
                    DROP TABLE approval_rounds;
                    """;
                command.ExecuteNonQuery();
            }

            var reopened = new WorkflowRunStore(database);
            using (var connection = new SqliteConnection($"Data Source={database}"))
            {
                connection.Open();
                using (var tables = connection.CreateCommand())
                {
                    tables.CommandText = """
                        SELECT COUNT(*) FROM sqlite_master
                        WHERE type = 'table' AND name = 'approval_rounds';
                        """;
                    Assert.Equal(1L, Convert.ToInt64(tables.ExecuteScalar()));
                }

                using (var indexes = connection.CreateCommand())
                {
                    indexes.CommandText = """
                        SELECT name FROM sqlite_master
                        WHERE type = 'index' AND tbl_name = 'approval_rounds';
                        """;
                    var names = new HashSet<string>(StringComparer.Ordinal);
                    using var reader = indexes.ExecuteReader();
                    while (reader.Read())
                    {
                        names.Add(reader.GetString(0));
                    }

                    Assert.Contains("approval_rounds_run_step_round", names);
                    Assert.Contains("approval_rounds_open_due", names);
                }

                using (var sql = connection.CreateCommand())
                {
                    sql.CommandText = """
                        SELECT sql FROM sqlite_master
                        WHERE type = 'table' AND name = 'approval_rounds';
                        """;
                    Assert.Contains(
                        "CHECK (round > 0)",
                        Convert.ToString(sql.ExecuteScalar()),
                        StringComparison.Ordinal);
                }
            }

            var oldApproval = reopened.GetApproval("run_old_done", "approve")!;
            Assert.Equal("approved", oldApproval.Decision);
            Assert.Null(oldApproval.ApprovalRoundId);
            Assert.Null(oldApproval.OpenedAt);
            Assert.Null(oldApproval.DueAt);
            Assert.Null(oldApproval.TimeZone);
            Assert.Empty(reopened.GetApprovalRounds("run_old_done"));

            var pending = Assert.Single(reopened.ListPendingApprovals("project_old"));
            Assert.Equal("approve", pending.StepId);
            Assert.Null(pending.ApprovalRoundId);
            Assert.Null(pending.OpenedAt);
            Assert.Null(pending.DueAt);
            Assert.Null(pending.TimeZone);
            Assert.Equal(
                DateTimeOffset.Parse(
                    "2026-12-13T01:00:00+00:00",
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.RoundtripKind),
                pending.WaitingSince);

            Assert.True(reopened.DecideApproval(
                "run_old_wait",
                "approve",
                1,
                "rejected",
                "tester",
                "No."));
            Assert.Equal(WorkflowRunStatuses.Cancelled, reopened.GetRun("run_old_wait")!.Status);
            Assert.Empty(reopened.GetApprovalRounds("run_old_wait"));
            var decided = reopened.GetApproval("run_old_wait", "approve")!;
            Assert.Equal("rejected", decided.Decision);
            Assert.Null(decided.ApprovalRoundId);
            Assert.Null(decided.DueAt);
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public void Approval_deadline_reader_applies_scope_visibility_range_asof_and_limit()
    {
        var root = TemporaryDirectory();
        try
        {
            var database = Path.Combine(root, "runs.db");
            var store = new WorkflowRunStore(database);
            var projects = new ProjectStore(database);
            var p1 = projects.CreateInOrganization("One", null, null, null, "org_a");
            var p2 = projects.CreateInOrganization("Two", null, null, null, "org_a");
            var archived = projects.CreateInOrganization(
                "Archived",
                null,
                null,
                null,
                "org_a");
            projects.SetStatus(archived.ProjectId, ProjectStatuses.Archived);
            var other = projects.CreateInOrganization("Other", null, null, null, "org_b");

            var asOf = Utc(2026, 12, 27, 12, 0);
            SeedRunWithRound(
                database,
                "run_overdue",
                p1.ProjectId,
                "pkg",
                "1.0.0",
                "review",
                "apr_overdue",
                1,
                Utc(2026, 12, 27, 9, 0),
                Utc(2026, 12, 27, 10, 0),
                "UTC",
                null);
            SeedRunWithRound(
                database,
                "run_asof",
                p1.ProjectId,
                "pkg",
                "1.0.0",
                "review",
                "apr_asof",
                1,
                Utc(2026, 12, 27, 9, 30),
                asOf,
                "America/New_York",
                null);
            SeedRunWithRound(
                database,
                "run_pending",
                p1.ProjectId,
                "pkg",
                "1.0.0",
                "review",
                "apr_pending",
                1,
                Utc(2026, 12, 27, 10, 0),
                Utc(2026, 12, 27, 13, 0),
                "UTC",
                null);
            SeedRunWithRound(
                database,
                "run_outside",
                p1.ProjectId,
                "pkg",
                "1.0.0",
                "review",
                "apr_outside",
                1,
                Utc(2026, 12, 27, 10, 0),
                Utc(2026, 12, 29, 10, 0),
                "UTC",
                null);
            SeedRunWithRound(
                database,
                "run_closed",
                p1.ProjectId,
                "pkg",
                "1.0.0",
                "review",
                "apr_closed",
                1,
                Utc(2026, 12, 27, 9, 0),
                Utc(2026, 12, 27, 11, 0),
                "UTC",
                Utc(2026, 12, 27, 10, 30));
            SeedRunWithRound(
                database,
                "run_no_due",
                p1.ProjectId,
                "pkg",
                "1.0.0",
                "review",
                "apr_no_due",
                1,
                Utc(2026, 12, 27, 9, 0),
                null,
                null,
                null);
            SeedRunWithRound(
                database,
                "run_hidden",
                p2.ProjectId,
                "pkg",
                "1.0.0",
                "review",
                "apr_hidden",
                1,
                Utc(2026, 12, 27, 9, 0),
                Utc(2026, 12, 27, 9, 30),
                "UTC",
                null);
            SeedRunWithRound(
                database,
                "run_archived",
                archived.ProjectId,
                "pkg",
                "1.0.0",
                "review",
                "apr_archived",
                1,
                Utc(2026, 12, 27, 9, 0),
                Utc(2026, 12, 27, 9, 15),
                "UTC",
                null);
            SeedRunWithRound(
                database,
                "run_other",
                other.ProjectId,
                "pkg",
                "1.0.0",
                "review",
                "apr_other",
                1,
                Utc(2026, 12, 27, 9, 0),
                Utc(2026, 12, 27, 9, 10),
                "UTC",
                null);

            var from = Utc(2026, 12, 27, 0, 0);
            var to = Utc(2026, 12, 28, 0, 0);
            var limited = store.ListApprovalDeadlineOccurrences(
                new ApprovalDeadlineCalendarQuery(
                    "org_a",
                    [p1.ProjectId],
                    null,
                    from,
                    to,
                    asOf,
                    2));
            Assert.True(limited.Truncated);
            Assert.Equal(
                ["run_overdue", "run_asof"],
                limited.Items.Select(item => item.RunId));
            Assert.Equal(["overdue", "pending"], limited.Items.Select(item => item.Status));
            Assert.Equal("apr_overdue", limited.Items[0].ApprovalRoundId);
            Assert.Equal("America/New_York", limited.Items[1].TimeZone);
            Assert.Equal(
                "Approval needed: pkg 1.0.0 · review",
                limited.Items[0].Title);
            Assert.Equal(
                "/runs/run_overdue#step-review",
                limited.Items[0].DeepLink);
            Assert.Equal("approval_deadline", limited.Items[0].SourceType);

            var all = store.ListApprovalDeadlineOccurrences(
                new ApprovalDeadlineCalendarQuery(
                    "org_a",
                    [p1.ProjectId],
                    null,
                    from,
                    to,
                    asOf,
                    5));
            Assert.False(all.Truncated);
            Assert.Equal(
                ["run_overdue", "run_asof", "run_pending"],
                all.Items.Select(item => item.RunId));
            Assert.Equal(
                ["overdue", "pending", "pending"],
                all.Items.Select(item => item.Status));

            var filtered = store.ListApprovalDeadlineOccurrences(
                new ApprovalDeadlineCalendarQuery(
                    "org_a",
                    [p1.ProjectId],
                    p2.ProjectId,
                    from,
                    to,
                    asOf,
                    5));
            Assert.Empty(filtered.Items);
            Assert.False(filtered.Truncated);

            var otherOrg = store.ListApprovalDeadlineOccurrences(
                new ApprovalDeadlineCalendarQuery(
                    "org_b",
                    [other.ProjectId],
                    null,
                    from,
                    to,
                    asOf,
                    5));
            Assert.Equal("run_other", Assert.Single(otherOrg.Items).RunId);
            Assert.Equal("overdue", otherOrg.Items[0].Status);

            Assert.Throws<ArgumentOutOfRangeException>(() =>
                store.ListApprovalDeadlineOccurrences(
                    new ApprovalDeadlineCalendarQuery(
                        "org_a",
                        [p1.ProjectId],
                        null,
                        from,
                        to,
                        asOf,
                        501)));
            Assert.Throws<ArgumentOutOfRangeException>(() =>
                store.ListApprovalDeadlineOccurrences(
                    new ApprovalDeadlineCalendarQuery(
                        "org_a",
                        [p1.ProjectId],
                        null,
                        from,
                        from.AddDays(94),
                        asOf,
                        5)));
            Assert.Throws<ArgumentException>(() =>
                store.ListApprovalDeadlineOccurrences(
                    new ApprovalDeadlineCalendarQuery(
                        "org_a",
                        [p1.ProjectId],
                        null,
                        from,
                        from,
                        asOf,
                        5)));
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task Workflow_approval_api_returns_due_fields_and_server_overdue_flag()
    {
        var root = TemporaryDirectory();
        try
        {
            var package = Load(WriteSingleApprovalPackage(
                root,
                0,
                ["dueInSeconds: 3600", "dueTimeZone: UTC"]));
            var store = new WorkflowRunStore(Path.Combine(root, "data", "runs.db"));
            var service = new WorkflowRunService(store, Loader(), new FakeRuntime());
            var runId = service.Start(package, Inputs(), projectId: "project_test");
            await service.ExecuteAsync(runId);
            var round = store.GetOpenApprovalRound(runId, "approve")!;
            var past = round.OpenedAt.AddMinutes(-1);
            using (var connection = new SqliteConnection($"Data Source={store.DatabasePath}"))
            {
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText =
                    "UPDATE approval_rounds SET due_at = $due WHERE approval_round_id = $id;";
                command.Parameters.AddWithValue("$due", Ts(past));
                command.Parameters.AddWithValue("$id", round.ApprovalRoundId);
                command.ExecuteNonQuery();
            }

            var api = new WorkflowRunApi(
                service,
                Loader(),
                new ProjectStore(store.DatabasePath),
                autoRun: false);
            var waiting = api.Get(runId)!;
            Assert.Equal(past, waiting.PendingDueAt);
            Assert.Equal("UTC", waiting.PendingTimeZone);
            Assert.True(waiting.PendingIsOverdue);
            Assert.Equal(round.ApprovalRoundId, waiting.PendingApprovalRoundId);

            var decided = api.Decide(
                runId,
                "approve",
                new WorkflowDecisionRequestDto("rejected", "tester", "No."),
                actor: "tester");
            Assert.Equal(WorkflowRunStatuses.Cancelled, decided.Status);
            Assert.Null(decided.PendingDueAt);
            Assert.False(decided.PendingIsOverdue);
            var approval = Assert.Single(decided.Approvals);
            Assert.Equal(round.ApprovalRoundId, approval.ApprovalRoundId);
            Assert.Equal(past, approval.DueAt);
            Assert.Equal("UTC", approval.TimeZone);
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public void Project_api_computes_overdue_from_utc_instant_and_exposes_due_fields()
    {
        var root = TemporaryDirectory();
        try
        {
            var projects = new ProjectStore(Path.Combine(root, "runs.db"));
            var project = projects.Create("Due project", null);
            var now = DateTimeOffset.UtcNow;
            var past = now.AddMinutes(-5);
            var future = now.AddMinutes(5);
            var pending = new[]
            {
                new ProjectPendingApprovalRecord(
                    "run_past",
                    "review",
                    1,
                    past,
                    "apr_past",
                    past,
                    past,
                    "UTC"),
                new ProjectPendingApprovalRecord(
                    "run_future",
                    "review",
                    1,
                    future,
                    "apr_future",
                    future,
                    future,
                    "Europe/Berlin"),
                new ProjectPendingApprovalRecord(
                    "run_none",
                    "review",
                    1,
                    now),
            };
            var api = new ProjectApi(projects, _ => pending);

            var queue = api.Approvals(project.ProjectId)!;
            Assert.Equal(["run_past", "run_future", "run_none"], queue.Select(item => item.RunId));
            Assert.True(queue[0].IsOverdue);
            Assert.Equal(past, queue[0].DueAt);
            Assert.Equal("apr_past", queue[0].ApprovalRoundId);
            Assert.Equal("UTC", queue[0].TimeZone);
            Assert.False(queue[1].IsOverdue);
            Assert.Equal(future, queue[1].DueAt);
            Assert.Equal("Europe/Berlin", queue[1].TimeZone);
            Assert.False(queue[2].IsOverdue);
            Assert.Null(queue[2].DueAt);
            Assert.Null(queue[2].TimeZone);
            Assert.Null(queue[2].ApprovalRoundId);
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public void Decision_route_keeps_approval_review_policy()
    {
        Assert.True(RbacRoutePolicy.TryGetRequirement(
            "POST",
            "/api/runs/{runId}/steps/{stepId}/decision",
            out var requirement));
        Assert.Equal(RbacScopeKind.Project, requirement.Kind);
        Assert.Equal(RbacPermissions.ApprovalReview, requirement.Permission);
    }

    [Fact]
    public async Task Project_backup_restore_roundtrips_approval_rounds_and_overwrite_drops_stale_rows()
    {
        var root = TemporaryDirectory();
        try
        {
            var data = Path.Combine(root, "data");
            var database = Path.Combine(data, "runs.db");
            var store = new WorkflowRunStore(database);
            var projects = new ProjectStore(database);
            var project = projects.Create("Backup approvals", null);
            var package = Load(WriteSingleApprovalPackage(
                root,
                0,
                ["dueInSeconds: 3600", "dueTimeZone: UTC"]));
            var service = new WorkflowRunService(store, Loader(), new FakeRuntime());
            var runId = service.Start(
                package,
                Inputs(),
                projectId: project.ProjectId,
                organizationId: project.OrganizationId);
            await service.ExecuteAsync(runId);
            var round = store.GetOpenApprovalRound(runId, "approve")!;

            var archive = Path.Combine(root, "project.zip");
            ProjectBackup.Create(database, project.ProjectId, archive);

            var restoredDatabase = Path.Combine(root, "restored", "runs.db");
            Assert.False(File.Exists(restoredDatabase));
            Assert.Equal(project.ProjectId, ProjectBackup.Restore(restoredDatabase, archive));
            var restoredStore = new WorkflowRunStore(restoredDatabase);
            var restoredRound = restoredStore.GetOpenApprovalRound(runId, "approve")!;
            Assert.Equal(round.ApprovalRoundId, restoredRound.ApprovalRoundId);
            Assert.Equal(round.OpenedAt, restoredRound.OpenedAt);
            Assert.Equal(round.DueAt, restoredRound.DueAt);
            Assert.Equal(round.TimeZone, restoredRound.TimeZone);
            var restoredPending = Assert.Single(
                restoredStore.ListPendingApprovals(project.ProjectId));
            Assert.Equal(round.DueAt, restoredPending.DueAt);
            Assert.Equal(round.ApprovalRoundId, restoredPending.ApprovalRoundId);

            using (var connection = new SqliteConnection($"Data Source={restoredDatabase}"))
            {
                connection.Open();
                using (var indexes = connection.CreateCommand())
                {
                    indexes.CommandText = """
                        SELECT COUNT(*) FROM sqlite_master
                        WHERE type = 'index' AND tbl_name = 'approval_rounds'
                          AND name IN ('approval_rounds_run_step_round',
                                       'approval_rounds_open_due');
                        """;
                    Assert.Equal(2L, Convert.ToInt64(indexes.ExecuteScalar()));
                }

                using (var table = connection.CreateCommand())
                {
                    table.CommandText = """
                        SELECT sql FROM sqlite_master
                        WHERE type = 'table' AND name = 'approval_rounds';
                        """;
                    Assert.Contains(
                        "CHECK (round > 0)",
                        Convert.ToString(table.ExecuteScalar()),
                        StringComparison.Ordinal);
                }
            }

            var staleRun = service.Start(
                package,
                Inputs(),
                projectId: project.ProjectId,
                organizationId: project.OrganizationId);
            await service.ExecuteAsync(staleRun);
            Assert.Single(store.GetApprovalRounds(staleRun));

            Assert.Equal(
                project.ProjectId,
                ProjectBackup.Restore(database, archive, overwrite: true));
            var overwritten = new WorkflowRunStore(database);
            Assert.Empty(overwritten.GetApprovalRounds(staleRun));
            Assert.Equal(round.ApprovalRoundId, overwritten
                .GetOpenApprovalRound(runId, "approve")!.ApprovalRoundId);

            var oldDatabase = Path.Combine(root, "old", "runs.db");
            _ = new WorkflowRunStore(oldDatabase);
            _ = new ProjectStore(oldDatabase);
            using (var connection = new SqliteConnection($"Data Source={oldDatabase}"))
            {
                connection.Open();
                using var drop = connection.CreateCommand();
                drop.CommandText = "DROP TABLE approval_rounds;";
                drop.ExecuteNonQuery();
            }

            Assert.Equal(project.ProjectId, ProjectBackup.Restore(oldDatabase, archive));
            var migrated = new WorkflowRunStore(oldDatabase);
            Assert.Equal(
                round.ApprovalRoundId,
                migrated.GetOpenApprovalRound(runId, "approve")!.ApprovalRoundId);
            Assert.Equal(round.DueAt, migrated.GetOpenApprovalRound(runId, "approve")!.DueAt);
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task Restore_old_archive_without_approval_rounds_creates_schema_and_no_fabricated_dates()
    {
        var root = TemporaryDirectory();
        try
        {
            var data = Path.Combine(root, "data");
            var database = Path.Combine(data, "runs.db");
            var store = new WorkflowRunStore(database);
            var projects = new ProjectStore(database);
            var project = projects.Create("Old archive", null);
            var package = Load(WriteSingleApprovalPackage(
                root,
                0,
                ["dueInSeconds: 3600", "dueTimeZone: UTC"]));
            var service = new WorkflowRunService(store, Loader(), new FakeRuntime());
            var runId = service.Start(
                package,
                Inputs(),
                projectId: project.ProjectId,
                organizationId: project.OrganizationId);
            await service.ExecuteAsync(runId);
            var archive = Path.Combine(root, "old-project.zip");
            ProjectBackup.Create(database, project.ProjectId, archive);

            var staging = Path.Combine(root, "archive-staging");
            ZipFile.ExtractToDirectory(archive, staging);
            using (var connection = new SqliteConnection(
                       $"Data Source={Path.Combine(staging, "project.db")};Pooling=False"))
            {
                connection.Open();
                using var drop = connection.CreateCommand();
                drop.CommandText = "DROP TABLE approval_rounds;";
                drop.ExecuteNonQuery();
            }

            SqliteConnection.ClearAllPools();
            File.Delete(archive);
            ZipFile.CreateFromDirectory(staging, archive);

            var restoredDatabase = Path.Combine(root, "restored", "runs.db");
            Assert.Equal(project.ProjectId, ProjectBackup.Restore(restoredDatabase, archive));
            var restoredStore = new WorkflowRunStore(restoredDatabase);
            Assert.Empty(restoredStore.GetApprovalRounds(runId));
            var pending = Assert.Single(restoredStore.ListPendingApprovals(project.ProjectId));
            Assert.Equal("approve", pending.StepId);
            Assert.Null(pending.ApprovalRoundId);
            Assert.Null(pending.DueAt);
            Assert.Null(pending.TimeZone);

            using var check = new SqliteConnection($"Data Source={restoredDatabase}");
            check.Open();
            using var table = check.CreateCommand();
            table.CommandText = """
                SELECT COUNT(*) FROM sqlite_master
                WHERE type = 'table' AND name = 'approval_rounds';
                """;
            Assert.Equal(1L, Convert.ToInt64(table.ExecuteScalar()));
        }
        finally
        {
            Delete(root);
        }
    }

    private static WorkflowPackageLoader Loader() =>
        new(WorkflowStepTypeCatalog.Platform);

    private static WorkflowPackage Load(string path)
    {
        var loaded = Loader().Load(path);
        Assert.True(
            loaded.IsValid,
            string.Join(Environment.NewLine, loaded.Diagnostics.Select(item => item.Message)));
        return loaded.Package!;
    }

    private static Dictionary<string, JsonNode?> Inputs() =>
        new(StringComparer.Ordinal)
        {
            ["brief"] = JsonNode.Parse("""{ "title": "The Quiet Part" }"""),
        };

    private static string WriteSingleApprovalPackage(
        string root,
        int suffix,
        string[] approvalConfig,
        bool revise = false)
    {
        var directory = Path.Combine(root, $"approval-due-{suffix}");
        Directory.CreateDirectory(Path.Combine(directory, "models"));
        var configLines = new List<string> { "prompt: Approve the draft?" };
        configLines.AddRange(approvalConfig);
        var configYaml = string.Join(
            "\n",
            configLines.Select(line => "                  " + line));
        var reviseStep = revise
            ? """
                - id: revise
                  uses: text.generate@1.0.0
                  description: Revise the draft.
                  depends-on:
                    - draft
                  config:
                    instruction: Revise one line.
                    template: "{{instruction}}"
                    format: text
                  inputs:
                    - name: request
                      model: models/brief.yaml
                      from: inputs.brief
                  outputs:
                    - name: text
                      model: models/text.yaml

              """
            : string.Empty;
        var dependsOn = revise ? "                  - revise" : "                  - draft";
        var yaml = """
            schema: storyforge.workflow/v2
            id: approval-due-test
            name: Approval due test
            version: 1.0.0
            description: Generates text and waits for one approval.
            runtime:
              contract: storyforge.workflow-runtime/v1
            requirements:
              capabilities:
                - text-generation@1.0.0
                - approval@1.0.0
            inputs:
              - name: brief
                model: models/brief.yaml
                required: true
                description: The brief.
            models:
              - path: models/brief.yaml
              - path: models/text.yaml
              - path: models/decision.yaml
            steps:
              - id: draft
                uses: text.generate@1.0.0
                description: Draft the text.
                config:
                  instruction: Write one line.
                  template: "{{instruction}}"
                  format: text
                inputs:
                  - name: request
                    model: models/brief.yaml
                    from: inputs.brief
                outputs:
                  - name: text
                    model: models/text.yaml
            __REVISE__
              - id: approve
                uses: human.approval@1.0.0
                description: Approve the draft.
                depends-on:
            __DEPENDS__
                config:
            __CONFIG__
                inputs:
                  - name: subject
                    model: models/brief.yaml
                    from: inputs.brief
                outputs:
                  - name: decision
                    model: models/decision.yaml
            """
            .Replace("__REVISE__", reviseStep, StringComparison.Ordinal)
            .Replace("__DEPENDS__", dependsOn, StringComparison.Ordinal)
            .Replace("__CONFIG__", configYaml, StringComparison.Ordinal);
        File.WriteAllText(Path.Combine(directory, "workflow.yaml"), yaml);
        WriteApprovalModels(directory);
        return directory;
    }

    private static string WriteTwoGatePackage(
        string root,
        string[]? approvalConfig = null)
    {
        var directory = Path.Combine(root, "two-gate-due-test");
        Directory.CreateDirectory(Path.Combine(directory, "models"));
        var configLines = new List<string>
        {
            "prompt: Approve the revision?",
            "reviseStep: revise",
        };
        configLines.AddRange(approvalConfig ?? ["dueInSeconds: 300", "dueTimeZone: UTC"]);
        var configYaml = string.Join(
            "\n",
            configLines.Select(line => "                  " + line));
        var yaml = """
            schema: storyforge.workflow/v2
            id: two-gate-due-test
            name: Two gate due test
            version: 1.0.0
            description: Two approvals, so a change request re-opens the first one.
            runtime:
              contract: storyforge.workflow-runtime/v1
            requirements:
              capabilities:
                - text-generation@1.0.0
                - approval@1.0.0
            inputs:
              - name: brief
                model: models/brief.yaml
                required: true
                description: The brief.
            models:
              - path: models/brief.yaml
              - path: models/text.yaml
              - path: models/decision.yaml
            steps:
              - id: draft
                uses: text.generate@1.0.0
                description: Draft the text.
                config:
                  instruction: Write one line.
                  template: "{{instruction}}"
                  format: text
                inputs:
                  - name: request
                    model: models/brief.yaml
                    from: inputs.brief
                outputs:
                  - name: text
                    model: models/text.yaml
              - id: revise
                uses: text.generate@1.0.0
                description: Revise the draft.
                depends-on:
                  - draft
                config:
                  instruction: Revise one line.
                  template: "{{instruction}}"
                  format: text
                inputs:
                  - name: request
                    model: models/brief.yaml
                    from: inputs.brief
                outputs:
                  - name: text
                    model: models/text.yaml
              - id: gate-one
                uses: human.approval@1.0.0
                description: Approve the revision.
                depends-on:
                  - revise
                config:
            __CONFIG__
                inputs:
                  - name: subject
                    model: models/brief.yaml
                    from: inputs.brief
                outputs:
                  - name: decision
                    model: models/decision.yaml
              - id: polish
                uses: text.generate@1.0.0
                description: Polish the approved revision.
                depends-on:
                  - gate-one
                config:
                  instruction: Polish one line.
                  template: "{{instruction}}"
                  format: text
                inputs:
                  - name: request
                    model: models/brief.yaml
                    from: inputs.brief
                outputs:
                  - name: text
                    model: models/text.yaml
              - id: gate-two
                uses: human.approval@1.0.0
                description: Approve the polished copy.
                depends-on:
                  - polish
                config:
            __CONFIG2__
                inputs:
                  - name: subject
                    model: models/brief.yaml
                    from: inputs.brief
                outputs:
                  - name: decision
                    model: models/decision.yaml
            """
            .Replace("__CONFIG2__", configYaml, StringComparison.Ordinal)
            .Replace("__CONFIG__", configYaml, StringComparison.Ordinal);
        File.WriteAllText(Path.Combine(directory, "workflow.yaml"), yaml);
        WriteApprovalModels(directory);
        return directory;
    }

    private static void WriteApprovalModels(string directory)
    {
        File.WriteAllText(
            Path.Combine(directory, "models", "brief.yaml"),
            """
            schema: storyforge.data-model/v1
            id: brief
            name: Brief
            version: 1.0.0
            kind: object
            description: A brief.
            fields:
              - name: title
                type: string
                required: true
                description: The title.
            """);
        File.WriteAllText(
            Path.Combine(directory, "models", "text.yaml"),
            """
            schema: storyforge.data-model/v1
            id: draft-text
            name: Draft text
            version: 1.0.0
            kind: text
            description: Draft text.
            """);
        File.WriteAllText(
            Path.Combine(directory, "models", "decision.yaml"),
            """
            schema: storyforge.data-model/v1
            id: approval-decision
            name: Approval decision
            version: 1.0.0
            kind: object
            description: One decision.
            fields:
              - name: decision
                type: string
                required: true
                description: approved or rejected.
                constraints:
                  pattern: "^(approved|rejected)$"
              - name: actor
                type: string
                required: true
                description: Who decided.
              - name: note
                type: string
                required: false
                description: Why.
              - name: decidedAt
                type: string
                required: true
                description: When.
            """);
    }

    private static void SeedRunWithRound(
        string database,
        string runId,
        string projectId,
        string workflowId,
        string workflowVersion,
        string stepId,
        string approvalRoundId,
        int round,
        DateTimeOffset openedAt,
        DateTimeOffset? dueAt,
        string? timeZone,
        DateTimeOffset? closedAt)
    {
        using var connection = new SqliteConnection($"Data Source={database}");
        connection.Open();
        using (var run = connection.CreateCommand())
        {
            run.CommandText = """
                INSERT INTO runs (
                    run_id, workflow_id, workflow_version, package_path, status,
                    provider, model, inputs_json, error, created_at, updated_at,
                    project_id)
                VALUES ($id, $workflow, $version, '/tmp/pkg',
                    'waiting_for_approval', NULL, NULL, '{}', NULL, $opened,
                    $opened, $project);
                """;
            run.Parameters.AddWithValue("$id", runId);
            run.Parameters.AddWithValue("$workflow", workflowId);
            run.Parameters.AddWithValue("$version", workflowVersion);
            run.Parameters.AddWithValue("$opened", Ts(openedAt));
            run.Parameters.AddWithValue("$project", projectId);
            run.ExecuteNonQuery();
        }

        using var roundCommand = connection.CreateCommand();
        roundCommand.CommandText = """
            INSERT INTO approval_rounds (
                approval_round_id, run_id, step_id, round, opened_at, due_at,
                time_zone, closed_at)
            VALUES ($roundId, $run, $step, $round, $opened, $due, $zone, $closed);
            """;
        roundCommand.Parameters.AddWithValue("$roundId", approvalRoundId);
        roundCommand.Parameters.AddWithValue("$run", runId);
        roundCommand.Parameters.AddWithValue("$step", stepId);
        roundCommand.Parameters.AddWithValue("$round", round);
        roundCommand.Parameters.AddWithValue("$opened", Ts(openedAt));
        roundCommand.Parameters.AddWithValue(
            "$due",
            dueAt is { } due ? Ts(due) : (object)DBNull.Value);
        roundCommand.Parameters.AddWithValue("$zone", (object?)timeZone ?? DBNull.Value);
        roundCommand.Parameters.AddWithValue(
            "$closed",
            closedAt is { } closed ? Ts(closed) : (object)DBNull.Value);
        roundCommand.ExecuteNonQuery();
    }

    private static DateTimeOffset Utc(
        int year,
        int month,
        int day,
        int hour,
        int minute) =>
        new(year, month, day, hour, minute, 0, TimeSpan.Zero);

    private static string Ts(DateTimeOffset value) =>
        value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    private static string TemporaryDirectory()
    {
        var path = Path.Combine(
            Path.GetTempPath(),
            $"cronusflow-approval-due-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    private static void Delete(string path)
    {
        SqliteConnection.ClearAllPools();
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private sealed class FakeRuntime : IWorkflowStepRuntime
    {
        public Task<WorkflowStepResponse> ExecuteAsync(
            WorkflowStepRequest request,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new WorkflowStepResponse(
                "succeeded",
                new Dictionary<string, JsonNode?>(StringComparer.Ordinal)
                {
                    [request.OutputName] = JsonValue.Create("The switchboard hummed."),
                },
                []));
    }
}
