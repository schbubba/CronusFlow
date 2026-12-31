using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using StoryForge.Data;
using StoryForge.Operations;
using StoryForge.Operations.Data;

namespace StoryForge.Tests;

[Collection("EfCorePersistenceSequential")]
public sealed class RulesEfCoreRepositoryTests
{
    private static readonly DateTimeOffset BaseTime =
        new(2026, 12, 28, 12, 0, 0, TimeSpan.Zero);

    private static async Task<RulesRepository> CreateRepositoryAsync(SqliteTestDatabase database)
    {
        await database.InitializeAsync(OperationsModuleDatabase.CreateDescriptor());
        return new RulesRepository(Path.Combine(database.DataDirectory, "operations.db"));
    }

    private static RuleDraft EventDraft() => new(
        "Escalate new work",
        null,
        new RuleTriggerDefinition("event", EventType: "notification.requested", Source: "internal"),
        [new RuleConditionDefinition(
            "event.payload.state", "==",
            JsonSerializer.SerializeToElement("open", OperationsJson.Options))],
        [new RuleActionDefinition(
            "event.emit",
            new Dictionary<string, JsonElement>(),
            new Dictionary<string, JsonElement>
            {
                ["type"] = JsonSerializer.SerializeToElement("notification.requested", OperationsJson.Options),
                ["subjectType"] = JsonSerializer.SerializeToElement("operation", OperationsJson.Options),
                ["subjectId"] = JsonSerializer.SerializeToElement(
                    new Dictionary<string, string> { ["path"] = "event.subject.id" }, OperationsJson.Options),
                ["conditionKey"] = JsonSerializer.SerializeToElement("new_work_open", OperationsJson.Options),
                ["attentionType"] = JsonSerializer.SerializeToElement("review", OperationsJson.Options),
                ["severity"] = JsonSerializer.SerializeToElement("normal", OperationsJson.Options),
            })],
        "svc_automation");

    private static RuleDraft TimeDraft(DateTimeOffset fixedAt) => new(
        "Fixed time rule",
        null,
        new RuleTriggerDefinition("time", FixedAt: fixedAt),
        [],
        [new RuleActionDefinition(
            "event.emit",
            new Dictionary<string, JsonElement>(),
            new Dictionary<string, JsonElement>
            {
                ["type"] = JsonSerializer.SerializeToElement("notification.requested", OperationsJson.Options),
                ["subjectType"] = JsonSerializer.SerializeToElement("operation", OperationsJson.Options),
                ["subjectId"] = JsonSerializer.SerializeToElement("op_fixed", OperationsJson.Options),
                ["conditionKey"] = JsonSerializer.SerializeToElement("fixed_slot", OperationsJson.Options),
                ["attentionType"] = JsonSerializer.SerializeToElement("review", OperationsJson.Options),
                ["severity"] = JsonSerializer.SerializeToElement("normal", OperationsJson.Options),
            })],
        "svc_automation");

    [Fact]
    public async Task Events_append_dedupe_page_and_respect_organization_scope()
    {
        using var database = new SqliteTestDatabase("storyforge-rules-events");
        var repo = await CreateRepositoryAsync(database);
        var first = repo.EmitRuleNotificationEvent(
            "org_a", "operation", "op_1", "cond", "review", "normal",
            "rule_1", "run_1", BaseTime);
        Assert.True(first.Created);
        Assert.NotNull(first.EventId);
        var duplicate = repo.EmitRuleNotificationEvent(
            "org_a", "operation", "op_1", "cond", "review", "normal",
            "rule_1", "run_1", BaseTime.AddSeconds(1));
        Assert.False(duplicate.Created);
        Assert.Equal(1, repo.GetBusinessEventDuplicateCount("org_a", "notif:cond:operation:op_1"));
        Assert.Single(repo.ListBusinessEventDuplicates("org_a"));
        Assert.Empty(repo.ListBusinessEventDuplicates("org_b"));

        var page = repo.ListBusinessEventsPage("org_a", limit: 1);
        Assert.Single(page.Items);
        Assert.Equal("notification.requested", page.Items[0].EventType);
        Assert.Null(page.NextCursor);
        Assert.Empty(repo.ListBusinessEvents("org_b"));
        Assert.Single(repo.ListBusinessEvents(
            "org_a",
            occurredAfter: BaseTime.AddMinutes(-1),
            occurredBefore: BaseTime.AddMinutes(1)));
    }

    [Fact]
    public async Task Rules_version_status_trigger_listing_dry_run_and_rollback_parity()
    {
        using var database = new SqliteTestDatabase("storyforge-rules-crud");
        var repo = await CreateRepositoryAsync(database);
        var created = repo.CreateRule("org_a", EventDraft(), "user_owner", BaseTime);
        Assert.StartsWith("rule_", created.RuleId);
        Assert.Equal(RuleStates.Disabled, created.Status);
        Assert.Null(repo.GetRule("org_b", created.RuleId));

        var enabled = repo.SetRuleStatus("org_a", created.RuleId, true, created.UpdatedAt, BaseTime.AddMinutes(1));
        Assert.NotNull(enabled);
        Assert.True(enabled!.Trigger.Enabled);
        var next = repo.CreateRuleVersion(
            "org_a", created.RuleId,
            TimeDraft(BaseTime.AddHours(1)),
            enabled.UpdatedAt, BaseTime.AddMinutes(2));
        Assert.NotNull(next);
        Assert.Equal(2, next!.Version);
        Assert.True(next.Trigger.Enabled);
        Assert.False(repo.GetRule("org_a", created.RuleId, 1)!.Trigger.Enabled);
        Assert.Equal(2, repo.ListTriggers("org_a").Count);
        Assert.Single(repo.ListTriggers("org_a", kind: "time"));
        Assert.NotNull(repo.GetTrigger("org_a", next.Trigger.TriggerId));
        Assert.Null(repo.GetTrigger("org_b", next.Trigger.TriggerId));
        Assert.True(repo.RuleTargetExists("org_a", "operation", "missing") == false);
        Assert.Throws<OperationsValidationException>(() =>
            repo.RuleTargetExists("org_a", "unknown", "x"));

        var dry = repo.DryRunRule(
            "org_a", created.RuleId, 1,
            new RuleSampleEvent(
                "notification.requested", "internal", "operation", "op_1", null,
                JsonSerializer.SerializeToElement(new { state = "open" }, OperationsJson.Options)),
            null, BaseTime);
        Assert.NotNull(dry);
        Assert.True(dry!.TriggerMatched);
        Assert.True(dry.Matched);

        var prior = repo.GetRule("org_a", created.RuleId)!;
        repo.RollbackRuleStatus("org_a", created.RuleId, RuleStates.Disabled, BaseTime.AddMinutes(3));
        Assert.Equal(RuleStates.Disabled, repo.GetRule("org_a", created.RuleId)!.Status);
        repo.RollbackRuleCreation("org_a", created.RuleId);
        Assert.Null(repo.GetRule("org_a", created.RuleId));
    }

    [Fact]
    public async Task Rule_runs_enqueue_claim_recover_complete_and_emit_outbox_idempotently()
    {
        using var database = new SqliteTestDatabase("storyforge-rules-runs");
        var repo = await CreateRepositoryAsync(database);
        var rule = repo.CreateRule("org_a", EventDraft(), "user_owner", BaseTime);
        repo.SetRuleStatus("org_a", rule.RuleId, true, rule.UpdatedAt, BaseTime.AddSeconds(1));
        repo.EmitRuleNotificationEvent(
            "org_a", "operation", "op_1", "work_item.created", "review", "normal",
            rule.RuleId, "run_seed", BaseTime.AddSeconds(2));
        Assert.Equal(1, repo.EnqueueEventRuleRuns(BaseTime.AddSeconds(3)));
        Assert.Equal(0, repo.EnqueueEventRuleRuns(BaseTime.AddSeconds(4)));
        var run = Assert.Single(repo.ListRuleRuns("org_a", rule.RuleId));
        Assert.Equal(RuleRunStatuses.Pending, run.Status);

        var claimed = Assert.Single(repo.ClaimPendingRuleRuns(
            "worker-1", BaseTime.AddSeconds(30), BaseTime.AddSeconds(5)));
        Assert.Equal(1, claimed.AttemptCount);
        Assert.Equal(1, repo.RecoverExpiredRuleRuns(BaseTime.AddMinutes(1)));
        var reclaimed = Assert.Single(repo.ClaimPendingRuleRuns(
            "worker-2", BaseTime.AddMinutes(10), BaseTime.AddMinutes(2)));
        Assert.Equal(2, reclaimed.AttemptCount);
        Assert.Null(repo.CompleteRuleRun(
            "org_a", run.RuleRunId, claimed.LeaseToken!, RuleRunStatuses.Failed,
            "failed", "action.failed", null, [], BaseTime.AddMinutes(2)));
        var completed = repo.CompleteRuleRun(
            "org_a", run.RuleRunId, reclaimed.LeaseToken!, RuleRunStatuses.Succeeded,
            "actions_applied", null, null,
            [new RuleRunActionOutcomeRecord(0, "event.emit", "succeeded", ResultJson: "{}")],
            BaseTime.AddMinutes(2));
        Assert.NotNull(completed);
        Assert.Equal(RuleRunStatuses.Succeeded, completed!.Status);
        Assert.Single(completed.Actions);

        var request1 = repo.CreateRuleRunRequest(
            "org_a", run.RuleRunId, 0, "proj_1", "workflow", "1.0.0",
            "{}", "svc_automation", null, null, BaseTime.AddMinutes(3));
        var request2 = repo.CreateRuleRunRequest(
            "org_a", run.RuleRunId, 0, "proj_1", "workflow", "1.0.0",
            "{}", "svc_automation", null, null, BaseTime.AddMinutes(4));
        Assert.NotNull(request1);
        Assert.True(request1!.Created);
        Assert.False(request2!.Created);
        Assert.Equal(request1.Request.OutboxId, request2.Request.OutboxId);
        Assert.Null(repo.CreateRuleRunRequest(
            "org_b", run.RuleRunId, 0, "proj_1", "workflow", "1.0.0",
            "{}", "svc_automation", null, null, BaseTime.AddMinutes(5)));
    }

    [Fact]
    public async Task Time_trigger_claim_reclaims_stale_lease_and_completes_once()
    {
        using var database = new SqliteTestDatabase("storyforge-rules-time");
        var repo = await CreateRepositoryAsync(database);
        var fixedAt = BaseTime.AddSeconds(60);
        var rule = repo.CreateRule("org_a", TimeDraft(fixedAt), "user_owner", BaseTime);
        repo.SetRuleStatus("org_a", rule.RuleId, true, rule.UpdatedAt, BaseTime.AddSeconds(1));
        var trigger = repo.GetRule("org_a", rule.RuleId)!.Trigger;
        Assert.Equal(TriggerStatuses.Scheduled, trigger.Status);
        Assert.Equal(fixedAt, trigger.NextDueAt);

        var first = Assert.Single(repo.ClaimDueTimeTriggers(
            "worker-1", fixedAt.AddSeconds(30), fixedAt));
        Assert.True(repo.StartClaimedTimeTrigger(
            "org_a", trigger.TriggerId, first.Run.LeaseToken!, fixedAt));
        var second = Assert.Single(repo.ClaimDueTimeTriggers(
            "worker-2", fixedAt.AddSeconds(90), fixedAt.AddSeconds(31)));
        Assert.Equal(first.Run.RuleRunId, second.Run.RuleRunId);
        Assert.NotEqual(first.Run.LeaseToken, second.Run.LeaseToken);
        Assert.Equal(2, second.Run.AttemptCount);
        Assert.False(repo.StartClaimedTimeTrigger(
            "org_a", trigger.TriggerId, first.Run.LeaseToken!, fixedAt.AddSeconds(31)));
        Assert.Null(repo.CompleteRuleRun(
            "org_a", first.Run.RuleRunId, first.Run.LeaseToken!, RuleRunStatuses.Succeeded,
            "actions_applied", null, null, [], fixedAt.AddSeconds(31)));

        Assert.True(repo.StartClaimedTimeTrigger(
            "org_a", trigger.TriggerId, second.Run.LeaseToken!, fixedAt.AddSeconds(31)));
        var completed = repo.CompleteRuleRun(
            "org_a", second.Run.RuleRunId, second.Run.LeaseToken!, RuleRunStatuses.Succeeded,
            "actions_applied", null, null, [], fixedAt.AddSeconds(32));
        Assert.NotNull(completed);
        var finished = repo.CompleteTimeTriggerSuccess(
            "org_a", trigger.TriggerId, second.Run.LeaseToken!, fixedAt.AddSeconds(32));
        Assert.NotNull(finished);
        Assert.Equal(TriggerStatuses.Succeeded, finished!.Status);
        Assert.Equal("succeeded", repo.GetTriggerFire("org_a", trigger.TriggerId, fixedAt)!.Status);

        var settings = repo.SetTriggerRuntimeSettings(
            "org_a", trigger.TriggerId,
            new TriggerRuntimeSettingsInput("all", 7, 4, 10),
            finished.UpdatedAt, fixedAt.AddSeconds(40));
        Assert.NotNull(settings);
        Assert.Equal("all", settings!.CatchUpPolicy);
        Assert.Equal(7, settings.CatchUpLimit);
    }

    [Fact]
    public async Task Async_contracts_are_cancellable_and_do_not_leak_ef_types()
    {
        using var database = new SqliteTestDatabase("storyforge-rules-async");
        var repo = await CreateRepositoryAsync(database);
        var rule = repo.CreateRule("org_a", EventDraft(), "user_owner", BaseTime);
        var loaded = await repo.GetRuleAsync("org_a", rule.RuleId, null, CancellationToken.None);
        Assert.Equal(rule.RuleId, loaded!.RuleId);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            repo.GetRuleAsync("org_a", rule.RuleId, null, new CancellationToken(canceled: true)));
        PersistenceTestSupport.AssertContractsDoNotLeakEfTypes(typeof(IRulesOperationsRepository));
    }
}
