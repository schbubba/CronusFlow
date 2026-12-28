using Microsoft.Data.Sqlite;
using StoryForge.Reporting;
using StoryForge.Reporting.Audit;

namespace StoryForge.Tests;

/// <summary>
/// #1146 trigger provenance, idempotency, rejected-trigger audit and cleanup
/// persistence tests. All source data is synthetic.
/// </summary>
public sealed class ReportingTriggerTests
{
    private static readonly DateTimeOffset Now =
        new(2026, 12, 27, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Triggered_generation_is_atomic_idempotent_and_conflicts_on_fingerprint()
    {
        using var temp = new TempDirectory();
        var store = new ReportingStore(Path.Combine(temp.Path, "reporting.db"));
        PublishSetup(store);
        var trigger = TriggerRequest("rule:run_1:0", "2026.12");
        var input = RequestInput("user_authority");
        var job = JobRequest("rule:run_1:0", "fingerprint-1");

        var first = store.CreateTriggeredGeneration(trigger, input, job, Now);

        Assert.True(first.Created);
        Assert.StartsWith("rtr_", first.Trigger.TriggerRecordId, StringComparison.Ordinal);
        Assert.Equal(trigger.TriggerKey, first.Trigger.TriggerKey);
        Assert.Equal(first.Job.GenerationId, first.Trigger.GenerationId);
        Assert.Equal(ReportTriggerKinds.OperationsRule, first.Trigger.TriggerKind);
        Assert.Equal(ReportTriggerSourceTypes.OperationsRule, first.Trigger.SourceType);
        Assert.Equal("2026.12", first.Trigger.SourceVersion);
        Assert.Equal(ReportScopeKinds.Project, first.Trigger.ScopeKind);
        Assert.Equal(ReportingGenerationJobStates.Queued, first.Job.State);
        Assert.NotNull(store.GetGenerationRequest("org_a", first.Job.GenerationId));
        Assert.Single(store.ListTriggersForGeneration("org_a", first.Job.GenerationId));
        Assert.Single(store.ListTriggersForProject("org_a", "proj_1"));

        var replay = store.CreateTriggeredGeneration(trigger, input, job, Now.AddSeconds(1));
        Assert.False(replay.Created);
        Assert.Equal(first.Job.GenerationId, replay.Job.GenerationId);
        Assert.Single(store.ListTriggers("org_a"));
        Assert.Single(store.ListGenerationJobs("org_a"));

        var conflict = Assert.Throws<ReportingConflictException>(() =>
            store.CreateTriggeredGeneration(
                trigger,
                input,
                job with { RequestFingerprint = "fingerprint-2" },
                Now.AddSeconds(2)));
        Assert.Equal("report.idempotency.conflict", conflict.Code);
        Assert.Single(store.ListTriggers("org_a"));
        Assert.Single(store.ListGenerationJobs("org_a"));

        var pendingAudit = Assert.Single(store.ListPendingGenerationAudits());
        Assert.Equal(ReportingAuditEvents.GenerationRequested, pendingAudit.EventType);
        var metadata = pendingAudit.MetadataJson;
        Assert.Contains("\"triggerId\":\"rtr_", metadata, StringComparison.Ordinal);
        Assert.Contains("\"triggerKey\":\"rule:run_1:0\"", metadata, StringComparison.Ordinal);
        Assert.Contains("\"sourceVersion\":\"2026.12\"", metadata, StringComparison.Ordinal);
    }

    [Fact]
    public void Trigger_source_version_rejects_unsafe_token_and_trigger_requires_human_authority()
    {
        using var temp = new TempDirectory();
        var store = new ReportingStore(Path.Combine(temp.Path, "reporting.db"));
        PublishSetup(store);

        var unsafeVersion = Assert.Throws<ReportingValidationException>(() =>
            store.CreateTriggeredGeneration(
                TriggerRequest("rule:run_bad:0", "1@2"),
                RequestInput("user_authority"),
                JobRequest("rule:run_bad:0", "fp-bad"),
                Now));
        Assert.Equal("report.version.invalid", unsafeVersion.Code);
        Assert.Empty(store.ListTriggers("org_a"));

        var serviceInput = Assert.Throws<ReportingValidationException>(() =>
            store.CreateTriggeredGeneration(
                TriggerRequest("rule:run_service:0", null),
                RequestInput("user_authority") with
                {
                    InitiatorType = "service",
                    InitiatorId = "svc_automation",
                },
                JobRequest("rule:run_service:0", "fp-service"),
                Now));
        Assert.Equal(ReportingErrorCodes.GenerationForbidden, serviceInput.Code);
        Assert.Empty(store.ListTriggers("org_a"));
    }

    [Fact]
    public void Rejected_trigger_audit_uses_non_generation_outbox_and_is_deletable()
    {
        using var temp = new TempDirectory();
        var store = new ReportingStore(Path.Combine(temp.Path, "reporting.db"));

        var eventId = store.RecordRejectedTriggerAudit(
            new ReportTriggerRejectionAudit(
                "org_a",
                "rule:run_2:0",
                ReportTriggerKinds.OperationsRule,
                ReportTriggerSourceTypes.OperationsRule,
                "run_2",
                ReportScopeKinds.Project,
                ReportingErrorCodes.GenerationForbidden,
                ProjectId: "proj_1",
                ReportKey: "client-status-report",
                SourceVersion: "1",
                AuthorityUserId: "user_authority"),
            Now);
        var pending = Assert.Single(store.ListPendingOperationAudits());
        Assert.Equal(eventId, pending.EventId);
        Assert.Equal("report_trigger", pending.TargetType);
        Assert.Equal("rule:run_2:0", pending.TargetId);
        Assert.Equal(ReportingAuditEvents.TriggerRejected, pending.EventType);
        Assert.Equal(ReportingAuditContract.FailureOutcome, pending.Outcome);
        Assert.Contains("\"outcome\":\"failure\"", pending.MetadataJson, StringComparison.Ordinal);
        Assert.DoesNotContain("parameters", pending.MetadataJson, StringComparison.OrdinalIgnoreCase);

        Assert.True(store.DeleteOperationAudit("org_a", eventId));
        Assert.Empty(store.ListPendingOperationAudits());
    }

    [Fact]
    public void Cleanup_writes_per_organization_audit_marks_state_and_purge_clears_everything()
    {
        using var temp = new TempDirectory();
        var path = Path.Combine(temp.Path, "reporting.db");
        var store = new ReportingStore(path);
        PublishSetup(store);
        var first = store.CreateTriggeredGeneration(
            TriggerRequest("rule:run_cleanup:0", null),
            RequestInput("user_authority"),
            JobRequest("rule:run_cleanup:0", "fp-cleanup"),
            Now);
        var job = store.ClaimGenerationJob(
            "org_a",
            "cleanup-worker",
            Now.AddSeconds(1),
            TimeSpan.FromSeconds(30))!;
        store.SaveSnapshot(
            "org_a",
            job.GenerationId,
            System.Text.Encoding.UTF8.GetBytes("{\"snapshot\":true}"),
            ReportSensitivities.Internal,
            Now.AddSeconds(1));
        store.CompleteGenerationJob(
            "org_a",
            job.GenerationId,
            "cleanup-worker",
            Now.AddSeconds(2),
            "artifact-1",
            new string('a', 64));
        ExecuteRaw(
            path,
            "UPDATE report_snapshots SET expires_at = '2000-01-01T00:00:00.0000000+00:00' "
            + $"WHERE organization_id = 'org_a' AND generation_id = '{first.Job.GenerationId}';");

        Assert.Equal(1, store.CleanupExpiredSnapshots(Now.AddMinutes(5)).ExpiredSnapshots);
        Assert.Equal(Now.AddMinutes(5), store.GetLastCleanupAt());
        var cleanup = Assert.Single(
            store.ListPendingOperationAudits(),
            item => item.EventType == ReportingAuditEvents.CleanupCompleted);
        Assert.Equal("reporting_cleanup", cleanup.TargetType);
        Assert.Equal("host", cleanup.TargetId);
        Assert.Equal("org_a", cleanup.OrganizationId);
        Assert.Contains("\"expiredSnapshots\":1", cleanup.MetadataJson, StringComparison.Ordinal);
        Assert.Equal(0, store.CleanupExpiredSnapshots(Now.AddMinutes(6)).ExpiredSnapshots);
        Assert.Single(
            store.ListPendingOperationAudits(),
            item => item.EventType == ReportingAuditEvents.CleanupCompleted);
        Assert.NotNull(store.GetGenerationJob("org_a", first.Job.GenerationId));
        Assert.NotNull(store.GetTriggerByKey("org_a", "rule:run_cleanup:0"));

        Assert.True(store.PurgeAllData() > 0);
        Assert.Empty(store.ListTriggers("org_a"));
        Assert.Empty(store.ListGenerationJobs("org_a"));
        Assert.Empty(store.ListPendingGenerationAudits());
        Assert.Empty(store.ListPendingOperationAudits());
        Assert.Null(store.GetLastCleanupAt());
    }

    private static ReportTriggerRequest TriggerRequest(string triggerKey, string? sourceVersion) =>
        new(
            "org_a",
            triggerKey,
            ReportTriggerKinds.OperationsRule,
            ReportTriggerSourceTypes.OperationsRule,
            "run_1",
            sourceVersion,
            0,
            "proj_1",
            "user_authority",
            "org_a",
            Now);

    private static ReportGenerationRequestInput RequestInput(string userId) =>
        new(
            "user",
            userId,
            "Reporting authority",
            "org_a",
            new Dictionary<string, string?>(StringComparer.Ordinal),
            Now,
            "UTC",
            "en-US");

    private static ReportGenerationJobRequest JobRequest(string key, string fingerprint) =>
        new(
            "org_a",
            "proj_1",
            "client-status-report",
            1,
            "default-project",
            1,
            ReportFormats.Pdf,
            key,
            fingerprint);

    private static void PublishSetup(ReportingStore store)
    {
        store.CreateTemplateDraft(
            new ReportTemplate(
                ReportingSchemaVersions.Template,
                "org_a",
                "default-project",
                1,
                ReportDefinitionStatuses.Draft,
                "Default project template",
                new ReportPageSettings(),
                new ReportTypography(["Segoe UI", "Arial", "sans-serif"]),
                HeaderText: null,
                FooterText: "Confidential report",
                LogoAssetId: null,
                AllowedBlocks: [ReportBlockKinds.Heading, ReportBlockKinds.Paragraph]),
            Now);
        store.PublishTemplateVersion("org_a", "default-project", 1, Now);
        store.CreateDefinitionDraft(
            new ReportDefinition(
                ReportingSchemaVersions.Definition,
                "org_a",
                "client-status-report",
                1,
                ReportDefinitionStatuses.Draft,
                "Client status report",
                new ReportScope(ReportScopeKinds.Project),
                [ReportFormats.Pdf],
                [],
                [],
                [new ReportSectionDefinition(ReportBlockKinds.Heading, Text: "Summary")],
                new ReportTemplateReference("default-project", 1)),
            Now);
        store.PublishDefinitionVersion("org_a", "client-status-report", 1, Now);
    }

    private static void ExecuteRaw(string path, string sql)
    {
        using var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "storyforge-reporting-trigger-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            try
            {
                Directory.Delete(Path, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }
}
