using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using CronusFlow.Data;
using CronusFlow.Operations;
using CronusFlow.Operations.Data;

namespace CronusFlow.Tests;

[Collection("EfCorePersistenceSequential")]
public sealed class AutomationOutboxEfCoreRepositoryTests
{
    private static readonly DateTimeOffset Now =
        new(2026, 12, 28, 12, 0, 0, TimeSpan.Zero);
    private static readonly OperationsActor Owner = new("human", "user_owner");

    private static string OperationsPath(SqliteTestDatabase database) =>
        Path.Combine(database.DataDirectory, OperationsModuleDatabase.DatabaseFileName);

    private static OperationsDbContext TrustedContext(string path)
    {
        var context = OperationsModuleDatabase.CreateDbContext(path);
        context.UseScope(
            OperationsModuleDatabase.CreateHostTrustedScopeSource().CreateScope("background-worker"));
        return context;
    }

    private static void SeedOperationAndWorkItem(
        OperationsDbContext context,
        string org,
        string workItemId = "wi_1",
        string status = "open")
    {
        context.Operations.Add(new OperationEntity
        {
            OperationId = "op_1",
            OrganizationId = org,
            OperationTypeKey = "engagement",
            OperationTypeVersion = 1,
            Title = "Test engagement",
            Description = null,
            State = "open",
            Priority = "normal",
            CoordinatorUserId = null,
            PartyId = null,
            FieldsJson = "{}",
            OutcomeCode = null,
            CancellationReasonCode = null,
            CreatedAt = Timestamp(Now),
            UpdatedAt = Timestamp(Now),
            ClosedAt = null,
            CancelledAt = null,
        });
        context.WorkItems.Add(new WorkItemEntity
        {
            WorkItemId = workItemId,
            OrganizationId = org,
            OperationId = "op_1",
            QueueId = null,
            Kind = "task",
            Title = "Test work",
            Description = null,
            Status = status,
            Priority = "normal",
            AssigneeType = null,
            AssigneeId = null,
            DueAt = null,
            CompletionCriteriaJson = "[]",
            BlockedReasonCode = null,
            CancellationReasonCode = null,
            Version = 1,
            CreatedAt = Timestamp(Now),
            UpdatedAt = Timestamp(Now),
            CompletedAt = null,
            CancelledAt = null,
        });
        context.SaveChanges();
    }

    private static string Timestamp(DateTimeOffset value) =>
        value.ToUniversalTime().ToString("O", System.Globalization.CultureInfo.InvariantCulture);

    [Fact]
    public async Task Outbox_request_claim_complete_observation_and_failure_work_through_ef()
    {
        using var database = new SqliteTestDatabase("cronusflow-ops-automation-outbox");
        await database.InitializeAsync(OperationsModuleDatabase.CreateDescriptor());
        var path = OperationsPath(database);
        using (var seed = TrustedContext(path))
        {
            SeedOperationAndWorkItem(seed, "org_a");
        }

        var repo = new AutomationOutboxRepository(path);
        var input = new OutboxRunRequestInput(
            "project_1", "example-story", "1.0.0", "{\"title\":\"Test\"}",
            null, null, null, "req-1", "human", "user_owner", "Owner",
            "user_owner", null, null, ["read", "run"]);
        var created = await repo.CreateWorkItemRunRequestAsync(
            "org_a", "wi_1", input, Owner, Now, false, CancellationToken.None);
        Assert.NotNull(created);
        Assert.True(created!.Created);
        Assert.Equal("pending", created.Request.Status);

        var repeat = repo.CreateWorkItemRunRequest("org_a", "wi_1", input, Owner, Now.AddSeconds(1));
        Assert.NotNull(repeat);
        Assert.False(repeat!.Created);
        Assert.Equal(created.Request.OutboxId, repeat.Request.OutboxId);

        var claimed = Assert.Single(repo.ClaimDueOutboxRequests(
            "dispatcher", Now.AddSeconds(30), Now.AddSeconds(2)));
        Assert.Equal("dispatching", claimed.Status);
        Assert.Equal(1, claimed.Attempts);
        Assert.Empty(repo.ClaimDueOutboxRequests("dispatcher2", Now.AddSeconds(30), Now.AddSeconds(3)));

        var completed = repo.CompleteOutboxDispatch(
            "org_a", created.Request.OutboxId, "dispatcher", "run_1", Now.AddSeconds(4));
        Assert.NotNull(completed);
        Assert.Equal("dispatched", completed!.Request.Status);
        Assert.Equal(2, completed.Links.Count);
        Assert.Null(repo.CompleteOutboxDispatch(
            "org_a", created.Request.OutboxId, "dispatcher", "run_1", Now.AddSeconds(5)));

        var observed = await repo.RecordRunObservedAsync(
            "org_a", "run_1", 1, "project_1", "run.queued", "queued",
            null, Now.AddSeconds(6), Now.AddSeconds(6), CancellationToken.None);
        Assert.True(observed.Created);
        Assert.Equal("queued", observed.State!.Status);
        var replay = repo.RecordRunObserved(
            "org_a", "run_1", 1, "project_1", "run.queued", "queued",
            null, Now.AddSeconds(6), Now.AddSeconds(7));
        Assert.False(replay.Created);
        var linked = Assert.Single(repo.ListWorkItemLinkedRuns("org_a", "wi_1"));
        Assert.Equal("run_1", linked.RunId);
        Assert.Equal(1, linked.LastSequence);

        var failing = repo.CreateWorkItemRunRequest(
            "org_a", "wi_1",
            input with { RequestKey = "req-2" }, Owner, Now.AddSeconds(8))!;
        var lease = Assert.Single(repo.ClaimDueOutboxRequests(
            "dispatcher", Now.AddSeconds(20), Now.AddSeconds(9)));
        Assert.Equal(failing.Request.OutboxId, lease.OutboxId);
        var retry = repo.FailOutboxDispatch(
            "org_a", failing.Request.OutboxId, "dispatcher", "temporary failure",
            true, 3, Now.AddSeconds(12), Now.AddSeconds(10));
        Assert.NotNull(retry);
        Assert.False(retry!.Final);
        Assert.Equal("pending", retry.Request.Status);
        var reclaim = Assert.Single(repo.ClaimDueOutboxRequests(
            "dispatcher", Now.AddSeconds(20), Now.AddSeconds(12)));
        var failed = repo.FailOutboxDispatch(
            "org_a", failing.Request.OutboxId, "dispatcher", "permanent failure",
            false, 3, null, Now.AddSeconds(13));
        Assert.NotNull(failed);
        Assert.True(failed!.Final);
        Assert.Equal("failed", failed.Request.Status);
        Assert.Single(repo.ListFailedOutboxRequests("org_a"));
        Assert.Equal("queued", repo.GetObservedRunState("org_a", "run_1")!.Status);
        Assert.True(repo.SyncObservedRunState(
            "org_a", "run_1", "project_1", "running", null, 2, Now.AddSeconds(14)));
        Assert.Equal("running", repo.GetObservedRunState("org_a", "run_1")!.Status);
    }

    [Fact]
    public async Task Rule_run_actions_apply_work_item_transition_and_report_outbox_with_lease()
    {
        using var database = new SqliteTestDatabase("cronusflow-ops-automation-rules");
        await database.InitializeAsync(OperationsModuleDatabase.CreateDescriptor());
        var path = OperationsPath(database);
        using (var seed = TrustedContext(path))
        {
            SeedOperationAndWorkItem(seed, "org_a");
            var schema = new OperationTypeDefinitionSchema(
                "open", ["open", "in_progress"],
                new Dictionary<string, IReadOnlyList<string>>
                {
                    ["open"] = ["in_progress"],
                    ["in_progress"] = ["open"],
                },
                [], [], null, null, null);
            seed.OperationTypeVersions.Add(new OperationTypeVersionEntity
            {
                OrganizationId = "org_a",
                TypeKey = "engagement",
                Version = 1,
                Label = "Engagement",
                SchemaJson = JsonSerializer.Serialize(schema, OperationsJson.Options),
                State = "published",
                CreatedAt = Timestamp(Now),
                UpdatedAt = Timestamp(Now),
                PublishedAt = Timestamp(Now),
            });
            seed.RuleRuns.Add(new RuleRunEntity
            {
                RuleRunId = "rrun_1",
                OrganizationId = "org_a",
                RuleId = "rule_1",
                RuleVersion = 1,
                TriggerOrEventKey = "event-key",
                StateReadAt = Timestamp(Now),
                Status = "running",
                ActionResultsJson = "[]",
                AttemptCount = 1,
                AutomationIdentityId = "svc_automation",
                ClaimOwner = "worker",
                LeaseToken = "lease-1",
                LeaseExpiresAt = Timestamp(Now.AddMinutes(5)),
                CreatedAt = Timestamp(Now),
                UpdatedAt = Timestamp(Now),
            });
            seed.RuleVersions.Add(new RuleVersionEntity
            {
                OrganizationId = "org_a",
                RuleId = "rule_1",
                Version = 1,
                Name = "Rule",
                TriggerJson = "{}",
                ConditionsJson = "[]",
                ActionsJson = "[]",
                AutomationIdentityId = "svc_automation",
                CatalogueVersion = RuleCatalogue.Version,
                CreatedAt = Timestamp(Now),
                ReportingAuthorityUserId = "user_owner",
            });
            seed.SaveChanges();
        }

        var repo = new AutomationOutboxRepository(path);
        var priorityRequest = new RuleRunActionRequest(
            0,
            "work_item.set_priority",
            JsonSerializer.SerializeToElement(new { workItemId = "wi_1" }, OperationsJson.Options),
            JsonSerializer.SerializeToElement(new { priority = "urgent" }, OperationsJson.Options),
            JsonSerializer.SerializeToElement(new { }, OperationsJson.Options));
        var batch = await repo.ApplyRuleRunActionsAsync(
            "org_a", "rrun_1", "lease-1", "svc_automation", "rule_1", 1,
            [priorityRequest], Now.AddSeconds(1), CancellationToken.None);
        Assert.NotNull(batch);
        Assert.True(batch!.Succeeded);
        Assert.Single(batch.Outcomes);
        var outcome = batch.Outcomes[0];
        Assert.Equal("succeeded", outcome.Status);
        Assert.Equal("wi_1", outcome.TargetId);

        using (var check = TrustedContext(path))
        {
            var item = check.WorkItems.Single(row => row.OrganizationId == "org_a" && row.WorkItemId == "wi_1");
            Assert.Equal("urgent", item.Priority);
            Assert.Equal(2, item.Version);
            var run = check.RuleRuns.Single(row => row.RuleRunId == "rrun_1");
            Assert.Equal("succeeded", run.Status);
            Assert.Equal("actions_applied", run.Outcome);
            Assert.Single(check.RuleRunActions.Where(row => row.RuleRunId == "rrun_1"));
            Assert.Contains(check.BusinessEvents, row => row.EventType == "work_item.updated");
            Assert.Contains(check.OperationTimelines, row => row.EventType == "work_item.updated");
        }

        Assert.Null(repo.ApplyRuleRunActions(
            "org_a", "rrun_1", "lease-1", "svc_automation", "rule_1", 1,
            [priorityRequest], Now.AddSeconds(2)));

        using (var seed = TrustedContext(path))
        {
            seed.RuleRuns.Add(new RuleRunEntity
            {
                RuleRunId = "rrun_report",
                OrganizationId = "org_a",
                RuleId = "rule_1",
                RuleVersion = 1,
                TriggerOrEventKey = "report-key",
                StateReadAt = Timestamp(Now),
                Status = "running",
                ActionResultsJson = "[]",
                AttemptCount = 1,
                AutomationIdentityId = "svc_automation",
                ClaimOwner = "worker",
                LeaseToken = "lease-report",
                LeaseExpiresAt = Timestamp(Now.AddMinutes(5)),
                CreatedAt = Timestamp(Now),
                UpdatedAt = Timestamp(Now),
            });
            seed.SaveChanges();
        }

        var reportRequest = new RuleRunActionRequest(
            0,
            RuleCatalogue.ReportGenerateAction,
            JsonSerializer.SerializeToElement(new { projectId = "project_1" }, OperationsJson.Options),
            JsonSerializer.SerializeToElement(new
            {
                reportKey = "status-report",
                definitionVersion = 1,
                templateKey = "default",
                templateVersion = 1,
                format = "pdf",
            }, OperationsJson.Options),
            JsonSerializer.SerializeToElement(new { }, OperationsJson.Options));
        var reportBatch = repo.ApplyRuleRunActions(
            "org_a", "rrun_report", "lease-report", "svc_automation", "rule_1", 1,
            [reportRequest], Now.AddSeconds(3));
        Assert.NotNull(reportBatch);
        Assert.True(reportBatch!.Succeeded);
        var outbox = Assert.Single(repo.ListReportOutbox("org_a"));
        Assert.Equal("status-report", outbox.ReportKey);
        Assert.Equal("user_owner", outbox.AuthorityUserId);
        Assert.Equal("pending", outbox.Status);
        var claimed = Assert.Single(repo.ClaimDueReportOutboxRequests(
            "report-worker", Now.AddSeconds(60), Now.AddSeconds(10)));
        Assert.Equal("dispatching", claimed.Status);
        var done = repo.CompleteReportOutboxDispatch(
            "org_a", outbox.OutboxId, "report-worker", "gen_1", Now.AddSeconds(11));
        Assert.NotNull(done);
        Assert.Equal("dispatched", done!.Status);
        Assert.Null(done.ParametersJson);
        Assert.Single(await repo.ListReportOutboxAsync(
            "org_a", 10, CancellationToken.None));
    }

    [Fact]
    public async Task Saved_views_metrics_export_and_report_schedule_reads_are_scoped_and_bounded()
    {
        using var database = new SqliteTestDatabase("cronusflow-ops-automation-reads");
        await database.InitializeAsync(OperationsModuleDatabase.CreateDescriptor());
        var path = OperationsPath(database);
        var repo = new AutomationOutboxRepository(path);
        var own = repo.CreateSavedView(
            "org_a", "user_a",
            new SavedViewWriteInput(
                "My overdue", "overdue",
                JsonSerializer.SerializeToElement(new { limit = 25 }),
                null, false),
            Now);
        var shared = repo.CreateSavedView(
            "org_a", "user_b",
            new SavedViewWriteInput("Shared queue", "work_items", null, null, true),
            Now.AddMinutes(1));
        Assert.Equal(2, repo.ListSavedViews("org_a", "user_a").Count);
        Assert.Single(repo.ListSavedViews("org_a", "user_b"));
        Assert.Empty(repo.ListSavedViews("org_b", "user_b"));
        Assert.Null(repo.UpdateSavedView(
            "org_a", own.ViewId, "user_b",
            new SavedViewWriteInput("Hijack", null, null, null, true), Now.AddMinutes(2)));
        var updated = repo.UpdateSavedView(
            "org_a", own.ViewId, "user_a",
            new SavedViewWriteInput("Renamed", null, null, null, true), Now.AddMinutes(3))!;
        Assert.Equal(2, updated.Version);
        Assert.True(updated.Shared);
        Assert.True(repo.DeleteSavedView("org_a", own.ViewId, "user_a"));
        Assert.False(repo.DeleteSavedView("org_a", own.ViewId, "user_a"));
        Assert.Equal(shared.ViewId, Assert.Single(repo.ListSavedViews("org_a", "user_a")).ViewId);

        using (var seed = TrustedContext(path))
        {
            seed.Queues.Add(new QueueEntity
            {
                OrganizationId = "org_a",
                QueueId = "queue_1",
                Name = "Intake",
                Description = null,
                Status = "active",
                CreatedAt = Timestamp(Now),
                UpdatedAt = Timestamp(Now),
            });
            SeedOperationAndWorkItem(seed, "org_a");
            var item = seed.WorkItems.Single(row => row.WorkItemId == "wi_1");
            item.QueueId = "queue_1";
            item.DueAt = Timestamp(Now.AddDays(-1));
            seed.WorkItemDecisions.Add(new WorkItemDecisionEntity
            {
                DecisionId = "dec_1",
                OrganizationId = "org_a",
                WorkItemId = "wi_1",
                OperationId = "op_1",
                Prompt = "Approve?",
                Status = "open",
                CreatedByUserId = "user_owner",
                CreatedAt = Timestamp(Now),
                UpdatedAt = Timestamp(Now),
            });
            seed.IntegrationActionOutboxes.Add(new IntegrationActionOutboxEntity
            {
                OrganizationId = "org_a",
                ActionId = "iact_1",
                ConnectionId = "conn_1",
                Operation = "notification.deliver",
                SourceType = "business_event",
                SourceId = "wi_1",
                TargetJson = "{}",
                RequestJson = "{}",
                IdempotencyKey = "notif:1",
                Status = "failed",
                Attempts = 1,
                TimeoutSeconds = 15,
                NextAttemptAt = Timestamp(Now),
                CreatedAt = Timestamp(Now),
                UpdatedAt = Timestamp(Now),
            });
            seed.BusinessEvents.Add(new BusinessEventEntity
            {
                EventId = "evt_pii",
                OrganizationId = "org_a",
                EventType = "integration.event.received",
                SubjectType = "integration_endpoint",
                SubjectId = "inend_1",
                Source = "integration",
                CorrelationId = null,
                EventKey = "phase7-pii",
                PayloadJson = "{\"email\":\"person@example.test\",\"safe\":\"kept\"}",
                OccurredAt = Timestamp(Now),
                CreatedAt = Timestamp(Now),
            });
            seed.SaveChanges();
        }

        var metrics = repo.GetPhase7Metrics(
            "org_a", Now, Now.Date, Now.Date.AddDays(1));
        Assert.Equal(1, metrics.Counts.OverdueWorkItems);
        Assert.Equal(1, metrics.Counts.OpenWorkItems);
        Assert.Equal(1, metrics.Counts.WaitingDecisions);
        Assert.Equal(1, metrics.Counts.FailedIntegrationActions);
        Assert.NotEmpty(metrics.ByQueue);
        Assert.NotEmpty(metrics.Aging);

        var export = repo.ExportPhase7Rows("org_a", "work_items", null, null, 10);
        Assert.Contains("work_item_id", export.Columns);
        Assert.DoesNotContain("description", export.Columns);
        var events = repo.ExportPhase7Rows("org_a", "events", null, null, 10);
        var row = Assert.Single(events.Rows, item => item["event_id"]?.ToString() == "evt_pii");
        Assert.Contains("kept", row["payload"]?.ToString());
        Assert.DoesNotContain("person@example.test", row["payload"]?.ToString());
        Assert.Empty(repo.ExportPhase7Rows("org_b", "work_items", null, null, 10).Rows);

        using (var seed = TrustedContext(path))
        {
            seed.Rules.Add(new RuleEntity
            {
                RuleId = "rule_sched",
                OrganizationId = "org_a",
                Name = "Daily report",
                Status = "enabled",
                CurrentVersion = 1,
                CreatedAt = Timestamp(Now),
                UpdatedAt = Timestamp(Now),
            });
            seed.RuleVersions.Add(new RuleVersionEntity
            {
                OrganizationId = "org_a",
                RuleId = "rule_sched",
                Version = 1,
                Name = "Daily report",
                TriggerJson = JsonSerializer.Serialize(
                    new RuleTriggerDefinition("time", FixedAt: Now.AddHours(1)),
                    OperationsJson.Options),
                ConditionsJson = "[]",
                ActionsJson = "[{\"kind\":\"report.generate\"}]",
                AutomationIdentityId = "svc_automation",
                CatalogueVersion = RuleCatalogue.Version,
                CreatedAt = Timestamp(Now),
            });
            seed.Triggers.Add(new TriggerEntity
            {
                TriggerId = "trg_sched",
                OrganizationId = "org_a",
                RuleId = "rule_sched",
                RuleVersion = 1,
                Kind = "time",
                Enabled = 1,
                Status = "scheduled",
                NextDueAt = Timestamp(Now.AddHours(1)),
                CatchUpPolicy = "latest",
                CatchUpLimit = 5,
                RetryMaxAttempts = 3,
                RetryBaseSeconds = 5,
                CreatedAt = Timestamp(Now),
                UpdatedAt = Timestamp(Now),
            });
            seed.SaveChanges();
        }

        // The trigger JSON lacks the required report action fields, so the
        // bounded reader must skip it rather than fail or leak other org rows.
        var occurrences = repo.ListReportScheduleOccurrences(new ReportScheduleOccurrenceQuery(
            "org_a", Now, Now.AddHours(2),
            HasReportingRead: true, HasOperationsRulesRead: true));
        Assert.False(occurrences.Forbidden);
        Assert.Empty(occurrences.Occurrences);
        var forbidden = repo.ListReportScheduleOccurrences(new ReportScheduleOccurrenceQuery(
            "org_a", Now, Now.AddHours(2)));
        Assert.True(forbidden.Forbidden);

        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            repo.ListReportOutboxAsync("org_a", 10, cancellation.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            repo.CreateSavedViewAsync(
                "org_a", "user_a",
                new SavedViewWriteInput("Cancel", "today", null, null, false),
                Now, cancellation.Token));
    }
}
