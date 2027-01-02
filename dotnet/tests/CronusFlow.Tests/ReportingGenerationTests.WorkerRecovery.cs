using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using CronusFlow.App.Audit;
using CronusFlow.App.Security;
using CronusFlow.App.Web;
using CronusFlow.App.Web.Artifacts;
using CronusFlow.App.Web.Reporting;
using CronusFlow.App.Web.Workflows;
using CronusFlow.Conductor.Projects;
using CronusFlow.Conductor.Workflows;
using CronusFlow.Conductor.Workflows.Runs;
using CronusFlow.Core.Artifacts;
using CronusFlow.Core.Organizations;
using CronusFlow.Core.Users;
using CronusFlow.Core.Workflows;
using CronusFlow.Operations;
using CronusFlow.Reporting;
using CronusFlow.Reporting.Audit;

namespace CronusFlow.Tests;

public sealed partial class ReportingGenerationTests
{
    [Fact]
    public async Task Reporting_worker_recovers_an_expired_lease_without_partial_artifact()
    {
        var data = TemporaryDirectory();
        try
        {
            var organizationId = OrganizationIds.LocalOrganization;
            string projectId;
            await using (var server = await StartLocalAsync(data))
            {
                using var client = server.CreateClient();
                projectId = await CreateProjectAsync(client, "Recovery project");
                using (var created = await SendAsync(
                    client,
                    HttpMethod.Post,
                    $"/api/organizations/{organizationId}/reporting/templates",
                    Template(organizationId) with { Version = 0 }))
                {
                    Assert.Equal(HttpStatusCode.Created, created.StatusCode);
                }

                using (var published = await SendAsync(
                    client,
                    HttpMethod.Post,
                    $"/api/organizations/{organizationId}/reporting/templates/default-project/versions/1/publish",
                    null))
                {
                    Assert.Equal(HttpStatusCode.OK, published.StatusCode);
                }

                using (var created = await SendAsync(
                    client,
                    HttpMethod.Post,
                    $"/api/organizations/{organizationId}/reporting/definitions",
                    ProjectDefinition(organizationId, "project-status") with { Version = 0 }))
                {
                    Assert.Equal(HttpStatusCode.Created, created.StatusCode);
                }

                using (var published = await SendAsync(
                    client,
                    HttpMethod.Post,
                    $"/api/organizations/{organizationId}/reporting/definitions/project-status/versions/1/publish",
                    null))
                {
                    Assert.Equal(HttpStatusCode.OK, published.StatusCode);
                }
            }

            var store = new ReportingStore(Path.Combine(data, "reporting.db"));
            var runs = new WorkflowRunStore(Path.Combine(data, "runs.db"));
            Assert.Empty(runs.ListProjectArtifacts(projectId));
            var crashedAt = DateTimeOffset.UtcNow.AddMinutes(-1);
            var request = new ReportGenerationJobRequest(
                organizationId,
                projectId,
                "project-status",
                1,
                "default-project",
                1,
                "xlsx",
                "crash-key-1",
                "crash-fingerprint-1");
            var crashJob = store.CreateGenerationJob(
                request,
                new ReportGenerationRequestInput(
                    RbacPrincipal.UserType,
                    UserIds.LocalOwner,
                    "Local owner",
                    null,
                    new Dictionary<string, string?>(),
                    crashedAt,
                    "UTC",
                    "en-US"),
                crashedAt).Job;
            var expiredJob = store.CreateGenerationJob(
                request with
                {
                    IdempotencyKey = "expired-key-1",
                    RequestFingerprint = "expired-fingerprint-1",
                    MaxAttempts = 1,
                },
                new ReportGenerationRequestInput(
                    RbacPrincipal.UserType,
                    UserIds.LocalOwner,
                    "Local owner",
                    null,
                    new Dictionary<string, string?>(),
                    crashedAt,
                    "UTC",
                    "en-US"),
                crashedAt).Job;
            var cancelledJob = store.CreateGenerationJob(
                request with
                {
                    IdempotencyKey = "cancel-key-1",
                    RequestFingerprint = "cancel-fingerprint-1",
                },
                new ReportGenerationRequestInput(
                    RbacPrincipal.UserType,
                    UserIds.LocalOwner,
                    "Local owner",
                    null,
                    new Dictionary<string, string?>(),
                    crashedAt,
                    "UTC",
                    "en-US"),
                crashedAt).Job;
            Assert.Equal(
                ReportingGenerationJobStates.Cancelled,
                store.RequestGenerationCancellation(
                    organizationId,
                    cancelledJob.GenerationId,
                    crashedAt.AddSeconds(1))!.State);
            var deniedJob = store.CreateGenerationJob(
                request with
                {
                    IdempotencyKey = "denied-key-1",
                    RequestFingerprint = "denied-fingerprint-1",
                },
                new ReportGenerationRequestInput(
                    RbacPrincipal.UserType,
                    "user_missing",
                    "Missing user",
                    null,
                    new Dictionary<string, string?>(),
                    crashedAt,
                    "UTC",
                    "en-US"),
                crashedAt).Job;
            Assert.Equal(ReportingGenerationJobStates.Queued, deniedJob.State);

            using (var connection = new SqliteConnection(
                new SqliteConnectionStringBuilder
                {
                    DataSource = Path.Combine(data, "reporting.db"),
                }.ToString()))
            {
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = """
                    UPDATE report_generation_jobs
                    SET state = 'running',
                        attempts = 1,
                        lease_owner = 'crashed-worker',
                        lease_expires_at = $expired,
                        started_at = $started,
                        updated_at = $started,
                        row_version = row_version + 1
                    WHERE organization_id = $org
                      AND generation_id IN ($crash, $expiredJob);
                    """;
                command.Parameters.AddWithValue("$expired", crashedAt.AddSeconds(10).ToString("O"));
                command.Parameters.AddWithValue("$started", crashedAt.ToString("O"));
                command.Parameters.AddWithValue("$org", organizationId);
                command.Parameters.AddWithValue("$crash", crashJob.GenerationId);
                command.Parameters.AddWithValue("$expiredJob", expiredJob.GenerationId);
                Assert.Equal(2, command.ExecuteNonQuery());
            }

            Assert.Equal(
                ReportingGenerationJobStates.Running,
                store.GetGenerationJob(organizationId, crashJob.GenerationId)!.State);
            Assert.Null(store.GetGenerationJob(organizationId, crashJob.GenerationId)!.OutputArtifactId);
            var staged = runs.AddReportGenerationArtifact(
                projectId,
                "report:project-status:xlsx",
                crashJob.GenerationId,
                "report.document",
                "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                "project-status.xlsx",
                Encoding.UTF8.GetBytes("staged output"),
                crashedAt,
                ArtifactStatus.Pending);
            Assert.Equal(ArtifactStatus.Pending, staged.Status);
            Assert.Empty(runs.ListProjectArtifacts(projectId));
            Assert.Null(runs.GetProjectArtifact(projectId, staged.ArtifactId, staged.Version));
            Assert.Equal(
                staged.ArtifactId,
                runs.FindReportGenerationArtifact(organizationId, projectId, crashJob.GenerationId)!.ArtifactId);
            Assert.True(
                store.GetSnapshotContent(organizationId, crashJob.GenerationId, DateTimeOffset.UtcNow)
                    is null);

            await using (var restarted = await StartLocalAsync(data, setup: false))
            {
                using var client = restarted.CreateClient();
                var completed = await WaitForStateAsync(
                    client,
                    $"/api/projects/{projectId}/reporting/generations/{crashJob.GenerationId}",
                    "completed");
                Assert.Equal(2, completed.GetProperty("attempts").GetInt32());
                Assert.Equal("report:project-status:xlsx", completed.GetProperty("outputArtifactId").GetString());
                var artifact = Assert.Single(runs.ListProjectArtifacts(projectId));
                Assert.Equal("report:project-status:xlsx", artifact.ArtifactId);
                Assert.Equal(1, artifact.Version);
                Assert.Equal(ArtifactStatus.Draft, artifact.Status);
                Assert.Equal(crashJob.GenerationId, artifact.ReportGenerationId);
                Assert.Equal(
                    completed.GetProperty("outputSha256").GetString(),
                    artifact.ContentHash);
                var cancelled = await WaitForStateAsync(
                    client,
                    $"/api/projects/{projectId}/reporting/generations/{cancelledJob.GenerationId}",
                    "cancelled");
                Assert.Equal(JsonValueKind.Null, cancelled.GetProperty("outputArtifactId").ValueKind);
                var denied = await WaitForStateAsync(
                    client,
                    $"/api/projects/{projectId}/reporting/generations/{deniedJob.GenerationId}",
                    "failed");
                Assert.Equal("report.generation.forbidden", denied.GetProperty("errorCode").GetString());
                var expired = await WaitForStateAsync(
                    client,
                    $"/api/projects/{projectId}/reporting/generations/{expiredJob.GenerationId}",
                    "failed");
                Assert.Equal("report.lease_expired", expired.GetProperty("errorCode").GetString());
                var failedAudit = await WaitForAuditEventsAsync(client, "report.generation.failed", 2);
                Assert.Contains(
                    failedAudit,
                    item => item.GetProperty("metadata").GetProperty("generationId").GetString()
                        == expiredJob.GenerationId);
                Assert.Single(runs.ListProjectArtifacts(projectId));
            }
        }
        finally
        {
            Delete(data);
        }
    }

    [Fact]
    public async Task Reporting_terminal_lease_recovery_audit_is_durable_and_idempotent()
    {
        var data = TemporaryDirectory();
        try
        {
            var organizationId = OrganizationIds.LocalOrganization;
            string projectId;
            await using (var setup = await StartLocalAsync(data))
            {
                using var client = setup.CreateClient();
                projectId = await CreateProjectAsync(client, "Recovery audit project");
                await PublishProjectReportAsync(client, organizationId);
            }

            var store = new ReportingStore(Path.Combine(data, "reporting.db"));
            var crashedAt = DateTimeOffset.UtcNow.AddMinutes(-1);
            var failedJob = store.CreateGenerationJob(
                new ReportGenerationJobRequest(
                    organizationId,
                    projectId,
                    "project-status",
                    1,
                    "default-project",
                    1,
                    "xlsx",
                    "recovery-audit-failed-key",
                    "recovery-audit-failed-fingerprint",
                    MaxAttempts: 1),
                new ReportGenerationRequestInput(
                    RbacPrincipal.UserType,
                    UserIds.LocalOwner,
                    "Local owner",
                    null,
                    new Dictionary<string, string?>(),
                    crashedAt,
                    "UTC",
                    "en-US"),
                crashedAt).Job;
            var cancelledJob = store.CreateGenerationJob(
                new ReportGenerationJobRequest(
                    organizationId,
                    projectId,
                    "project-status",
                    1,
                    "default-project",
                    1,
                    "xlsx",
                    "recovery-audit-cancelled-key",
                    "recovery-audit-cancelled-fingerprint",
                    MaxAttempts: 1),
                new ReportGenerationRequestInput(
                    RbacPrincipal.UserType,
                    UserIds.LocalOwner,
                    "Local owner",
                    null,
                    new Dictionary<string, string?>(),
                    crashedAt,
                    "UTC",
                    "en-US"),
                crashedAt).Job;
            using (var connection = new SqliteConnection(
                new SqliteConnectionStringBuilder
                {
                    DataSource = Path.Combine(data, "reporting.db"),
                }.ToString()))
            {
                connection.Open();
                using var update = connection.CreateCommand();
                update.CommandText =
                    """
                    UPDATE report_generation_jobs
                    SET state = 'running',
                        attempts = 1,
                        lease_owner = 'crashed-worker',
                        lease_expires_at = $expired,
                        cancellation_requested = $cancelled,
                        started_at = $started,
                        updated_at = $started,
                        row_version = row_version + 1
                    WHERE organization_id = $org AND generation_id = $generation;
                    """;
                update.Parameters.AddWithValue("$expired", crashedAt.AddSeconds(10).ToString("O"));
                update.Parameters.AddWithValue("$started", crashedAt.ToString("O"));
                update.Parameters.AddWithValue("$org", organizationId);
                update.Parameters.AddWithValue("$cancelled", 0);
                update.Parameters.AddWithValue("$generation", failedJob.GenerationId);
                Assert.Equal(1, update.ExecuteNonQuery());
                update.Parameters["$cancelled"].Value = 1;
                update.Parameters["$generation"].Value = cancelledJob.GenerationId;
                Assert.Equal(1, update.ExecuteNonQuery());
            }

            Assert.Equal(
                2,
                store.RecoverExpiredGenerationJobs(organizationId, DateTimeOffset.UtcNow).Count);
            Assert.Equal(
                ReportingGenerationJobStates.Failed,
                store.GetGenerationJob(organizationId, failedJob.GenerationId)!.State);
            Assert.Equal(
                ReportingGenerationJobStates.Cancelled,
                store.GetGenerationJob(organizationId, cancelledJob.GenerationId)!.State);
            var pending = store.ListPendingGenerationAudits();
            Assert.Equal(2, pending.Count);
            var failedPending = Assert.Single(
                pending,
                item => item.GenerationId == failedJob.GenerationId);
            var cancelledPending = Assert.Single(
                pending,
                item => item.GenerationId == cancelledJob.GenerationId);
            var auditStore = new AuditStore(Path.Combine(data, "audit.db"));
            Assert.DoesNotContain(
                auditStore.Query(new AuditQuery(
                    EventType: ReportingAuditEvents.GenerationFailed,
                    Limit: 200)).Items,
                item => item.Metadata.GetProperty("generationId").GetString()
                    == failedJob.GenerationId);
            Assert.DoesNotContain(
                auditStore.Query(new AuditQuery(
                    EventType: ReportingAuditEvents.GenerationCancelled,
                    Limit: 200)).Items,
                item => item.Metadata.GetProperty("generationId").GetString()
                    == cancelledJob.GenerationId);

            await using (var restarted = await StartLocalAsync(data, setup: false))
            {
                using var client = restarted.CreateClient();
                var failedEvents = await WaitForAuditEventsAsync(
                    client,
                    ReportingAuditEvents.GenerationFailed,
                    1);
                var failedEvent = Assert.Single(
                    failedEvents,
                    item => item.GetProperty("metadata").GetProperty("generationId").GetString()
                        == failedJob.GenerationId);
                Assert.Equal(
                    failedPending.EventId,
                    failedEvent.GetProperty("eventId").GetString());
                Assert.Equal("failure", failedEvent.GetProperty("outcome").GetString());
                Assert.Equal(
                    "report.lease_expired",
                    failedEvent.GetProperty("metadata").GetProperty("errorCode").GetString());
                var cancelledEvents = await WaitForAuditEventsAsync(
                    client,
                    ReportingAuditEvents.GenerationCancelled,
                    1);
                var cancelledEvent = Assert.Single(
                    cancelledEvents,
                    item => item.GetProperty("metadata").GetProperty("generationId").GetString()
                        == cancelledJob.GenerationId);
                Assert.Equal(
                    cancelledPending.EventId,
                    cancelledEvent.GetProperty("eventId").GetString());
                Assert.Equal("success", cancelledEvent.GetProperty("outcome").GetString());
                Assert.Equal(
                    "cancelled",
                    cancelledEvent.GetProperty("metadata").GetProperty("outcome").GetString());
                Assert.Equal(
                    "lease_expired",
                    cancelledEvent.GetProperty("metadata").GetProperty("reasonCode").GetString());
                await WaitForOutboxEmptyAsync(store);

                ReinsertOutboxRow(data, failedPending);
                ReinsertOutboxRow(data, cancelledPending);
                await WaitForOutboxEmptyAsync(store);
                var replayedFailed = await WaitForAuditEventsAsync(
                    client,
                    ReportingAuditEvents.GenerationFailed,
                    1);
                Assert.Single(
                    replayedFailed,
                    item => item.GetProperty("metadata").GetProperty("generationId").GetString()
                        == failedJob.GenerationId);
                var replayedCancelled = await WaitForAuditEventsAsync(
                    client,
                    ReportingAuditEvents.GenerationCancelled,
                    1);
                Assert.Single(
                    replayedCancelled,
                    item => item.GetProperty("metadata").GetProperty("generationId").GetString()
                        == cancelledJob.GenerationId);
            }
        }
        finally
        {
            Delete(data);
        }
    }

    [Fact]
    public async Task Reporting_reused_artifact_completion_audit_is_durable_and_idempotent()
    {
        var data = TemporaryDirectory();
        try
        {
            var organizationId = OrganizationIds.LocalOrganization;
            string projectId;
            string previousGenerationId;
            string outputArtifactId;
            int outputArtifactVersion;
            string outputSha;
            await using (var setup = await StartLocalAsync(data))
            {
                using var client = setup.CreateClient();
                projectId = await CreateProjectAsync(client, "Reuse audit project");
                await PublishProjectReportAsync(client, organizationId);
                using var accepted = await SendAsync(
                    client,
                    HttpMethod.Post,
                    $"/api/projects/{projectId}/reporting/generations",
                    new
                    {
                        reportKey = "project-status",
                        definitionVersion = 1,
                        templateKey = "default-project",
                        templateVersion = 1,
                        format = "xlsx",
                        parameters = new Dictionary<string, string?>(),
                        asOf = AsOf,
                        timeZone = "UTC",
                        locale = "en-US",
                    },
                    idempotencyKey: "reuse-audit-original-key");
                Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);
                using var acceptedJson = JsonDocument.Parse(
                    await accepted.Content.ReadAsStringAsync());
                previousGenerationId = acceptedJson.RootElement
                    .GetProperty("generationId").GetString()!;
                var completed = await WaitForStateAsync(
                    client,
                    $"/api/projects/{projectId}/reporting/generations/{previousGenerationId}",
                    "completed");
                outputArtifactId = completed.GetProperty("outputArtifactId").GetString()!;
                outputArtifactVersion = completed.GetProperty("outputArtifactVersion").GetInt32();
                outputSha = completed.GetProperty("outputSha256").GetString()!;
            }

            var reportingStore = new ReportingStore(Path.Combine(data, "reporting.db"));
            var runs = new WorkflowRunStore(Path.Combine(data, "runs.db"));
            var projects = new ProjectStore(runs.DatabasePath);
            var rbac = new RbacService(
                new SecurityStore(Path.Combine(data, "app.db")),
                projects,
                runs);
            var publications = new ReportPublicationService(reportingStore);
            var artifacts = new ArtifactApi(runs, projects);
            var operations = new OperationsStore(Path.Combine(data, "operations.db"));
            var workflowApi = new WorkflowApiService(
                TestWorkflowPackages.AllDirectory,
                data,
                new WorkflowPackageLoader(WorkflowStepTypeCatalog.Platform));
            ReportingDataProviders CreateProviders(RbacPrincipal principal) =>
                new(
                    operations,
                    projects,
                    runs,
                    artifacts,
                    workflowApi,
                    new ReportingRbacDataAuthorizer(rbac, principal));
            ReportingGenerationService CreateService(AuditTrail audit) =>
                new(
                    reportingStore,
                    publications,
                    rbac,
                    runs,
                    artifacts,
                    audit,
                    data,
                    CreateProviders);

            var regenerateJob = reportingStore.CreateGenerationJob(
                new ReportGenerationJobRequest(
                    organizationId,
                    projectId,
                    "project-status",
                    1,
                    "default-project",
                    1,
                    "xlsx",
                    "reuse-audit-regenerate-key",
                    "reuse-audit-regenerate-fingerprint"),
                new ReportGenerationRequestInput(
                    RbacPrincipal.UserType,
                    UserIds.LocalOwner,
                    "Local owner",
                    null,
                    new Dictionary<string, string?>(),
                    AsOf,
                    "UTC",
                    "en-US",
                    ReportGenerationRequestKinds.Regenerate,
                    previousGenerationId),
                DateTimeOffset.UtcNow).Job;

            var crashingService = CreateService(new AuditTrail(null));
            Assert.Equal(1, crashingService.RunWorkerOnce("reuse-crash-worker"));
            var completedJob = reportingStore.GetGenerationJob(
                organizationId,
                regenerateJob.GenerationId)!;
            Assert.Equal(ReportingGenerationJobStates.Completed, completedJob.State);
            Assert.Equal(outputArtifactId, completedJob.OutputArtifactId);
            Assert.Equal(outputArtifactVersion, completedJob.OutputArtifactVersion);
            Assert.Equal(outputSha, completedJob.OutputSha256);
            var reusedArtifact = Assert.Single(runs.ListProjectArtifacts(projectId));
            Assert.Equal(outputArtifactId, reusedArtifact.ArtifactId);
            Assert.Equal(outputArtifactVersion, reusedArtifact.Version);
            var pending = Assert.Single(reportingStore.ListPendingGenerationAudits());
            Assert.Equal(regenerateJob.GenerationId, pending.GenerationId);
            Assert.Equal(ReportingAuditEvents.Generated, pending.EventType);
            Assert.Equal("render", pending.Action);
            Assert.Equal("success", pending.Outcome);
            var auditStore = new AuditStore(Path.Combine(data, "audit.db"));
            Assert.DoesNotContain(
                auditStore.Query(new AuditQuery(
                    EventType: ReportingAuditEvents.Generated,
                    Limit: 200)).Items,
                item => item.Metadata.GetProperty("generationId").GetString()
                    == regenerateJob.GenerationId);

            var recoveringService = CreateService(
                new AuditTrail(new AuditService(auditStore), data));
            Assert.Equal(0, recoveringService.RunWorkerOnce("reuse-audit-worker"));
            var auditEvents = auditStore.Query(new AuditQuery(
                EventType: ReportingAuditEvents.Generated,
                Limit: 200)).Items;
            var generated = Assert.Single(
                auditEvents,
                item => item.Metadata.GetProperty("generationId").GetString()
                    == regenerateJob.GenerationId);
            Assert.Equal(pending.EventId, generated.EventId);
            Assert.Equal(
                outputArtifactId,
                generated.Metadata.GetProperty("artifactId").GetString());
            Assert.Equal(
                outputArtifactVersion,
                generated.Metadata.GetProperty("artifactVersion").GetInt32());
            Assert.Equal(outputSha, generated.Metadata.GetProperty("outputHash").GetString());
            Assert.Empty(reportingStore.ListPendingGenerationAudits());

            ReinsertOutboxRow(data, pending);
            Assert.Equal(0, recoveringService.RunWorkerOnce("reuse-audit-replay-worker"));
            Assert.Empty(reportingStore.ListPendingGenerationAudits());
            var replayed = auditStore.Query(new AuditQuery(
                EventType: ReportingAuditEvents.Generated,
                Limit: 200)).Items;
            var replayEvent = Assert.Single(
                replayed,
                item => item.Metadata.GetProperty("generationId").GetString()
                    == regenerateJob.GenerationId);
            Assert.Equal(pending.EventId, replayEvent.EventId);

            ReinsertOutboxRow(
                data,
                pending with
                {
                    EventId = "aud_poison_replay_check",
                    Outcome = "cancelled",
                });
            Assert.Equal(0, recoveringService.RunWorkerOnce("reuse-audit-poison-worker"));
            Assert.Empty(reportingStore.ListPendingGenerationAudits());
            Assert.Single(
                auditStore.Query(new AuditQuery(
                    EventType: ReportingAuditEvents.Generated,
                    Limit: 200)).Items,
                item => item.Metadata.GetProperty("generationId").GetString()
                    == regenerateJob.GenerationId);
        }
        finally
        {
            Delete(data);
        }
    }

    [Fact]
    public async Task Reporting_worker_cancellation_before_render_audit_records_valid_outcome()
    {
        var data = TemporaryDirectory();
        try
        {
            var organizationId = OrganizationIds.LocalOrganization;
            var harness = new WorkerAuditHarness(
                data,
                await SeedPublishedReportsAsync(data));
            var job = CreateGenerationJob(
                harness.Store,
                organizationId,
                harness.ProjectId,
                "project-status",
                "xlsx",
                "worker-cancel-before-render-key");
            var service = harness.CreateService(() =>
                harness.Store.RequestGenerationCancellation(
                    organizationId,
                    job.GenerationId,
                    DateTimeOffset.UtcNow));

            Assert.Equal(1, service.RunWorkerOnce("worker-cancel-before-render"));
            var cancelled = harness.Store.GetGenerationJob(
                organizationId,
                job.GenerationId)!;
            Assert.Equal(ReportingGenerationJobStates.Cancelled, cancelled.State);
            Assert.Equal("report.generation.cancelled", cancelled.ErrorCode);
            var auditEvent = SingleReportingAuditEvent(
                harness.AuditStore,
                ReportingAuditEvents.GenerationCancelled,
                job.GenerationId);
            Assert.Equal("success", auditEvent.Outcome);
            Assert.Equal("cancel", auditEvent.Action);
            Assert.Equal(
                "cancelled",
                auditEvent.Metadata.GetProperty("outcome").GetString());
            Assert.Equal(
                "cancelled_before_render",
                auditEvent.Metadata.GetProperty("reasonCode").GetString());
        }
        finally
        {
            Delete(data);
        }
    }

    [Fact]
    public async Task Reporting_worker_cancellation_during_render_audit_records_valid_outcome()
    {
        var data = TemporaryDirectory();
        try
        {
            var organizationId = OrganizationIds.LocalOrganization;
            var harness = new WorkerAuditHarness(
                data,
                await SeedPublishedReportsAsync(data));
            var job = CreateGenerationJob(
                harness.Store,
                organizationId,
                harness.ProjectId,
                "project-status",
                "xlsx",
                "worker-cancel-during-render-key");
            var service = harness.CreateService(() =>
            {
                harness.Store.RequestGenerationCancellation(
                    organizationId,
                    job.GenerationId,
                    DateTimeOffset.UtcNow);
                throw new ReportingValidationException(
                    "The requested report binding was not found.",
                    ReportingErrorCodes.BindingNotFound);
            });

            Assert.Equal(1, service.RunWorkerOnce("worker-cancel-during-render"));
            var cancelled = harness.Store.GetGenerationJob(
                organizationId,
                job.GenerationId)!;
            Assert.Equal(ReportingGenerationJobStates.Cancelled, cancelled.State);
            Assert.Equal("report.generation.cancelled", cancelled.ErrorCode);
            var auditEvent = SingleReportingAuditEvent(
                harness.AuditStore,
                ReportingAuditEvents.GenerationCancelled,
                job.GenerationId);
            Assert.Equal("success", auditEvent.Outcome);
            Assert.Equal("cancel", auditEvent.Action);
            Assert.Equal(
                "cancelled",
                auditEvent.Metadata.GetProperty("outcome").GetString());
            Assert.Equal(
                "cancelled_during_render",
                auditEvent.Metadata.GetProperty("reasonCode").GetString());
        }
        finally
        {
            Delete(data);
        }
    }

    [Fact]
    public async Task Reporting_worker_failure_audit_records_valid_outcome()
    {
        var data = TemporaryDirectory();
        try
        {
            var organizationId = OrganizationIds.LocalOrganization;
            var harness = new WorkerAuditHarness(
                data,
                await SeedPublishedReportsAsync(data));
            var job = CreateGenerationJob(
                harness.Store,
                organizationId,
                harness.ProjectId,
                "project-status",
                "xlsx",
                "worker-failure-key");
            var service = harness.CreateService(() => throw new ReportingValidationException(
                "The requested report binding was not found.",
                ReportingErrorCodes.BindingNotFound));

            Assert.Equal(1, service.RunWorkerOnce("worker-failure"));
            var failed = harness.Store.GetGenerationJob(
                organizationId,
                job.GenerationId)!;
            Assert.Equal(ReportingGenerationJobStates.Failed, failed.State);
            Assert.Equal(ReportingErrorCodes.BindingNotFound, failed.ErrorCode);
            var auditEvent = SingleReportingAuditEvent(
                harness.AuditStore,
                ReportingAuditEvents.GenerationFailed,
                job.GenerationId);
            Assert.Equal("failure", auditEvent.Outcome);
            Assert.Equal("fail", auditEvent.Action);
            Assert.Equal(
                ReportingErrorCodes.BindingNotFound,
                auditEvent.Metadata.GetProperty("errorCode").GetString());
        }
        finally
        {
            Delete(data);
        }
    }
}
