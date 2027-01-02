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
    public async Task Reporting_endpoint_cancellation_audit_records_valid_outcomes()
    {
        var data = TemporaryDirectory();
        try
        {
            var organizationId = OrganizationIds.LocalOrganization;
            var projectId = await SeedPublishedReportsAsync(data);
            var store = new ReportingStore(Path.Combine(data, "reporting.db"));
            var nowText = DateTimeOffset.UtcNow.ToString("O");
            var futureText = DateTimeOffset.UtcNow.AddMinutes(5).ToString("O");
            var queued = CreateGenerationJob(
                store,
                organizationId,
                projectId,
                "project-status",
                "xlsx",
                "endpoint-cancel-queued-key");
            var running = CreateGenerationJob(
                store,
                organizationId,
                projectId,
                "project-status",
                "xlsx",
                "endpoint-cancel-running-key");
            var organizationQueued = CreateGenerationJob(
                store,
                organizationId,
                projectId: null,
                "operations-status",
                "docx",
                "endpoint-cancel-organization-key");
            using (var connection = new SqliteConnection(
                new SqliteConnectionStringBuilder
                {
                    DataSource = Path.Combine(data, "reporting.db"),
                }.ToString()))
            {
                connection.Open();
                using var postpone = connection.CreateCommand();
                postpone.CommandText =
                    """
                    UPDATE report_generation_jobs
                    SET next_attempt_at = $future,
                        updated_at = $now,
                        row_version = row_version + 1
                    WHERE organization_id = $org AND generation_id = $generation;
                    """;
                postpone.Parameters.AddWithValue("$future", futureText);
                postpone.Parameters.AddWithValue("$now", nowText);
                postpone.Parameters.AddWithValue("$org", organizationId);
                postpone.Parameters.AddWithValue("$generation", queued.GenerationId);
                Assert.Equal(1, postpone.ExecuteNonQuery());
                postpone.Parameters["$generation"].Value = organizationQueued.GenerationId;
                Assert.Equal(1, postpone.ExecuteNonQuery());

                using var start = connection.CreateCommand();
                start.CommandText =
                    """
                    UPDATE report_generation_jobs
                    SET state = 'running',
                        attempts = 1,
                        lease_owner = 'endpoint-cancel-worker',
                        lease_expires_at = $future,
                        started_at = $now,
                        updated_at = $now,
                        row_version = row_version + 1
                    WHERE organization_id = $org AND generation_id = $generation;
                    """;
                start.Parameters.AddWithValue("$future", futureText);
                start.Parameters.AddWithValue("$now", nowText);
                start.Parameters.AddWithValue("$org", organizationId);
                start.Parameters.AddWithValue("$generation", running.GenerationId);
                Assert.Equal(1, start.ExecuteNonQuery());
            }

            await using var server = await StartLocalAsync(data, setup: false);
            using var client = server.CreateClient();
            using (var cancelQueued = await SendAsync(
                client,
                HttpMethod.Post,
                $"/api/projects/{projectId}/reporting/generations/{queued.GenerationId}/cancel",
                null))
            {
                Assert.Equal(HttpStatusCode.OK, cancelQueued.StatusCode);
                using var json = JsonDocument.Parse(
                    await cancelQueued.Content.ReadAsStringAsync());
                Assert.Equal(
                    "cancelled",
                    json.RootElement.GetProperty("state").GetString());
            }

            using (var cancelRunning = await SendAsync(
                client,
                HttpMethod.Post,
                $"/api/projects/{projectId}/reporting/generations/{running.GenerationId}/cancel",
                null))
            {
                Assert.Equal(HttpStatusCode.OK, cancelRunning.StatusCode);
                using var json = JsonDocument.Parse(
                    await cancelRunning.Content.ReadAsStringAsync());
                Assert.Equal(
                    "running",
                    json.RootElement.GetProperty("state").GetString());
                Assert.True(
                    json.RootElement.GetProperty("cancellationRequested").GetBoolean());
            }

            using (var cancelOrganization = await SendAsync(
                client,
                HttpMethod.Post,
                $"/api/organizations/{organizationId}/reporting/generations/{organizationQueued.GenerationId}/cancel",
                null))
            {
                Assert.Equal(HttpStatusCode.OK, cancelOrganization.StatusCode);
                using var json = JsonDocument.Parse(
                    await cancelOrganization.Content.ReadAsStringAsync());
                Assert.Equal(
                    "cancelled",
                    json.RootElement.GetProperty("state").GetString());
            }

            var events = await WaitForAuditEventsAsync(
                client,
                ReportingAuditEvents.GenerationCancelled,
                3);
            AssertEndpointCancellationEvent(
                events,
                queued.GenerationId,
                "cancelled",
                "project");
            AssertEndpointCancellationEvent(
                events,
                running.GenerationId,
                "requested",
                "project");
            AssertEndpointCancellationEvent(
                events,
                organizationQueued.GenerationId,
                "cancelled",
                "organization");
        }
        finally
        {
            Delete(data);
        }
    }

    [Fact]
    public async Task Reporting_generation_resolves_project_image_assets_and_rejects_missing_assets()
    {
        var data = TemporaryDirectory();
        try
        {
            await using var server = await StartLocalAsync(data);
            using var client = server.CreateClient();
            var projectId = await CreateProjectAsync(client, "Media project");
            var organizationId = OrganizationIds.LocalOrganization;
            var runs = new WorkflowRunStore(Path.Combine(data, "runs.db"));
            runs.AddReportGenerationArtifact(
                projectId,
                "logo-image",
                "gen_seed_logo",
                "report.image",
                "image/png",
                "logo.png",
                ReportingRendererTestSupport.PngBytes,
                DateTimeOffset.UtcNow,
                ArtifactStatus.Draft);
            using (var branding = await SendAsync(
                client,
                HttpMethod.Put,
                $"/api/organizations/{organizationId}/reporting/branding",
                ReportBrandingDefaults.Create(organizationId) with
                {
                    Logo = new ReportBrandingLogo(
                        "logo-image",
                        "image/png",
                        ReportingRendererTestSupport.PngBytes.Length,
                        "Company logo"),
                }))
            {
                Assert.Equal(HttpStatusCode.OK, branding.StatusCode);
            }

            using (var created = await SendAsync(
                client,
                HttpMethod.Post,
                $"/api/organizations/{organizationId}/reporting/templates",
                Template(organizationId) with { Version = 0, LogoAssetId = "logo-image" }))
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
                ProjectDefinition(organizationId, "project-media") with
                {
                    Version = 0,
                    Sections =
                    [
                        new ReportSectionDefinition(ReportBlockKinds.Heading, Text: "Media report"),
                        new ReportSectionDefinition(
                            ReportBlockKinds.Image,
                            Title: "Logo",
                            Asset: "logo-image",
                            AltText: "Company logo"),
                        new ReportSectionDefinition(
                            ReportBlockKinds.Table,
                            Title: "Project",
                            BindingId: "projectInfo",
                            Columns: ["name", "status"]),
                    ],
                }))
            {
                Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            }

            using (var published = await SendAsync(
                client,
                HttpMethod.Post,
                $"/api/organizations/{organizationId}/reporting/definitions/project-media/versions/1/publish",
                null))
            {
                Assert.Equal(HttpStatusCode.OK, published.StatusCode);
            }

            string generationId;
            using (var accepted = await SendAsync(
                client,
                HttpMethod.Post,
                $"/api/projects/{projectId}/reporting/generations",
                new
                {
                    reportKey = "project-media",
                    definitionVersion = 1,
                    templateKey = "default-project",
                    templateVersion = 1,
                    format = "xlsx",
                    parameters = new Dictionary<string, string?>(),
                    asOf = AsOf,
                    timeZone = "UTC",
                    locale = "en-US",
                },
                idempotencyKey: "media-key-1"))
            {
                Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);
                using var json = JsonDocument.Parse(await accepted.Content.ReadAsStringAsync());
                generationId = json.RootElement.GetProperty("generationId").GetString()!;
            }

            await WaitForStateAsync(
                client,
                $"/api/projects/{projectId}/reporting/generations/{generationId}",
                "completed");
            using (var download = await client.GetAsync(
                $"/api/projects/{projectId}/reporting/generations/{generationId}/download"))
            {
                Assert.Equal(HttpStatusCode.OK, download.StatusCode);
                using var archive = new ZipArchive(
                    new MemoryStream(await download.Content.ReadAsByteArrayAsync()),
                    ZipArchiveMode.Read);
                Assert.Contains(
                    archive.Entries,
                    entry => entry.FullName.StartsWith("xl/media/", StringComparison.Ordinal));
            }

            using (var branding = await SendAsync(
                client,
                HttpMethod.Put,
                $"/api/organizations/{organizationId}/reporting/branding",
                ReportBrandingDefaults.Create(organizationId) with
                {
                    Logo = new ReportBrandingLogo(
                        "missing-logo",
                        "image/png",
                        123,
                        "Missing logo"),
                }))
            {
                Assert.Equal(HttpStatusCode.OK, branding.StatusCode);
            }

            using (var created = await SendAsync(
                client,
                HttpMethod.Post,
                $"/api/organizations/{organizationId}/reporting/templates",
                Template(organizationId) with
                {
                    TemplateKey = "missing-logo-template",
                    Version = 0,
                    LogoAssetId = "missing-logo",
                }))
            {
                Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            }

            using (var published = await SendAsync(
                client,
                HttpMethod.Post,
                $"/api/organizations/{organizationId}/reporting/templates/missing-logo-template/versions/1/publish",
                null))
            {
                Assert.Equal(HttpStatusCode.OK, published.StatusCode);
            }

            using (var created = await SendAsync(
                client,
                HttpMethod.Post,
                $"/api/organizations/{organizationId}/reporting/definitions",
                ProjectDefinition(organizationId, "missing-media") with
                {
                    Version = 0,
                    Template = new ReportTemplateReference("missing-logo-template", 1),
                }))
            {
                Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            }

            using (var published = await SendAsync(
                client,
                HttpMethod.Post,
                $"/api/organizations/{organizationId}/reporting/definitions/missing-media/versions/1/publish",
                null))
            {
                Assert.Equal(HttpStatusCode.OK, published.StatusCode);
            }

            string missingId;
            using (var accepted = await SendAsync(
                client,
                HttpMethod.Post,
                $"/api/projects/{projectId}/reporting/generations",
                new
                {
                    reportKey = "missing-media",
                    definitionVersion = 1,
                    templateKey = "missing-logo-template",
                    templateVersion = 1,
                    format = "xlsx",
                    parameters = new Dictionary<string, string?>(),
                    asOf = AsOf,
                    timeZone = "UTC",
                    locale = "en-US",
                },
                idempotencyKey: "media-key-2"))
            {
                Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);
                using var json = JsonDocument.Parse(await accepted.Content.ReadAsStringAsync());
                missingId = json.RootElement.GetProperty("generationId").GetString()!;
            }

            var missing = await WaitForStateAsync(
                client,
                $"/api/projects/{projectId}/reporting/generations/{missingId}",
                "failed");
            Assert.Equal("report.document.asset-missing", missing.GetProperty("errorCode").GetString());
            Assert.Equal(JsonValueKind.Null, missing.GetProperty("outputArtifactId").ValueKind);
        }
        finally
        {
            Delete(data);
        }
    }

    private static async Task<string> SeedPublishedReportsAsync(string data)
    {
        var organizationId = OrganizationIds.LocalOrganization;
        await using var setup = await StartLocalAsync(data);
        using var client = setup.CreateClient();
        var projectId = await CreateProjectAsync(client, "Audit outcome project");
        await PublishProjectReportAsync(client, organizationId);
        using (var created = await SendAsync(
            client,
            HttpMethod.Post,
            $"/api/organizations/{organizationId}/reporting/definitions",
            OrganizationDefinition(organizationId) with { Version = 0 }))
        {
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        }

        using (var published = await SendAsync(
            client,
            HttpMethod.Post,
            $"/api/organizations/{organizationId}/reporting/definitions/operations-status/versions/1/publish",
            null))
        {
            Assert.Equal(HttpStatusCode.OK, published.StatusCode);
        }

        return projectId;
    }

    private static ReportGenerationJobRecord CreateGenerationJob(
        ReportingStore store,
        string organizationId,
        string? projectId,
        string reportKey,
        string format,
        string idempotencyKey) =>
        store.CreateGenerationJob(
            new ReportGenerationJobRequest(
                organizationId,
                projectId,
                reportKey,
                1,
                "default-project",
                1,
                format,
                idempotencyKey,
                $"{idempotencyKey}-fingerprint",
                MaxAttempts: 1),
            new ReportGenerationRequestInput(
                RbacPrincipal.UserType,
                UserIds.LocalOwner,
                "Local owner",
                null,
                new Dictionary<string, string?>(),
                AsOf,
                "UTC",
                "en-US"),
            DateTimeOffset.UtcNow).Job;

    private static AuditEventRecord SingleReportingAuditEvent(
        AuditStore auditStore,
        string eventType,
        string generationId) =>
        Assert.Single(
            auditStore.Query(new AuditQuery(
                EventType: eventType,
                Limit: 200)).Items,
            item => item.Metadata.GetProperty("generationId").GetString()
                == generationId);

    private static void AssertEndpointCancellationEvent(
        List<JsonElement> events,
        string generationId,
        string metadataOutcome,
        string scopeKind)
    {
        var auditEvent = Assert.Single(
            events,
            item => item.GetProperty("metadata").GetProperty("generationId")
                    .GetString() == generationId);
        Assert.Equal("success", auditEvent.GetProperty("outcome").GetString());
        Assert.Equal("cancel", auditEvent.GetProperty("action").GetString());
        var metadata = auditEvent.GetProperty("metadata");
        Assert.Equal(metadataOutcome, metadata.GetProperty("outcome").GetString());
        Assert.Equal(scopeKind, metadata.GetProperty("scopeKind").GetString());
        Assert.Equal("user_request", metadata.GetProperty("reasonCode").GetString());
    }

    private sealed class WorkerAuditHarness
    {
        private readonly RbacService _rbac;
        private readonly WorkflowRunStore _runs;
        private readonly ProjectStore _projects;
        private readonly ArtifactApi _artifacts;

        public WorkerAuditHarness(string data, string projectId)
        {
            Data = data;
            ProjectId = projectId;
            Store = new ReportingStore(Path.Combine(data, "reporting.db"));
            _runs = new WorkflowRunStore(Path.Combine(data, "runs.db"));
            _projects = new ProjectStore(_runs.DatabasePath);
            _rbac = new RbacService(
                new SecurityStore(Path.Combine(data, "app.db")),
                _projects,
                _runs);
            _artifacts = new ArtifactApi(_runs, _projects);
            AuditStore = new AuditStore(Path.Combine(data, "audit.db"));
        }

        public string Data { get; }
        public string ProjectId { get; }
        public ReportingStore Store { get; }
        public AuditStore AuditStore { get; }

        public ReportingGenerationService CreateService(Action onProjectAuthorized)
        {
            var publications = new ReportPublicationService(Store);
            var operations = new OperationsStore(Path.Combine(Data, "operations.db"));
            var workflowApi = new WorkflowApiService(
                TestWorkflowPackages.AllDirectory,
                Data,
                new WorkflowPackageLoader(WorkflowStepTypeCatalog.Platform));
            ReportingDataProviders CreateProviders(RbacPrincipal _) =>
                new(
                    operations,
                    _projects,
                    _runs,
                    _artifacts,
                    workflowApi,
                    new CallbackReportDataAuthorizer(onProjectAuthorized));
            return new ReportingGenerationService(
                Store,
                publications,
                _rbac,
                _runs,
                _artifacts,
                new AuditTrail(new AuditService(AuditStore)),
                Data,
                CreateProviders);
        }
    }

    private sealed class CallbackReportDataAuthorizer : IReportDataAuthorizer
    {
        private readonly Action _onProjectAuthorized;

        public CallbackReportDataAuthorizer(Action onProjectAuthorized) =>
            _onProjectAuthorized = onProjectAuthorized;

        public void DemandOrganization(string organizationId)
        {
        }

        public void DemandProject(string organizationId, string projectId) =>
            _onProjectAuthorized();
    }
}
