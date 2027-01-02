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
    public async Task Reporting_trigger_status_routes_expose_safe_provenance_and_scope()
    {
        var data = TemporaryDirectory();
        try
        {
            var organizationId = OrganizationIds.LocalOrganization;
            var projectId = await SeedPublishedReportsAsync(data);
            var store = new ReportingStore(Path.Combine(data, "reporting.db"));
            var now = DateTimeOffset.UtcNow;
            var projectTrigger = store.CreateTriggeredGeneration(
                new ReportTriggerRequest(
                    organizationId,
                    "rule:run_status:0",
                    ReportTriggerKinds.OperationsRule,
                    ReportTriggerSourceTypes.OperationsRule,
                    "trg_1",
                    "1",
                    0,
                    projectId,
                    UserIds.LocalOwner,
                    organizationId,
                    now),
                new ReportGenerationRequestInput(
                    RbacPrincipal.UserType,
                    UserIds.LocalOwner,
                    "Local owner",
                    organizationId,
                    new Dictionary<string, string?>
                    {
                        ["note"] = "SENTINEL_TRIGGER_PARAMETER",
                    },
                    AsOf,
                    "UTC",
                    "en-US"),
                new ReportGenerationJobRequest(
                    organizationId,
                    projectId,
                    "project-status",
                    1,
                    "default-project",
                    1,
                    "xlsx",
                    "rule:run_status:0",
                    "status-project-fingerprint"),
                now);
            var organizationTrigger = store.CreateTriggeredGeneration(
                new ReportTriggerRequest(
                    organizationId,
                    "workflow:run_status:step:1",
                    ReportTriggerKinds.WorkflowStep,
                    ReportTriggerSourceTypes.WorkflowRun,
                    "run_status",
                    null,
                    null,
                    null,
                    UserIds.LocalOwner,
                    organizationId,
                    now),
                new ReportGenerationRequestInput(
                    RbacPrincipal.UserType,
                    UserIds.LocalOwner,
                    "Local owner",
                    organizationId,
                    new Dictionary<string, string?>
                    {
                        ["note"] = "SENTINEL_TRIGGER_PARAMETER",
                    },
                    AsOf,
                    "UTC",
                    "en-US"),
                new ReportGenerationJobRequest(
                    organizationId,
                    null,
                    "operations-status",
                    1,
                    "default-project",
                    1,
                    "docx",
                    "workflow:run_status:step:1",
                    "status-organization-fingerprint"),
                now);

            await using var server = await StartLocalAsync(data, setup: false);
            using var client = server.CreateClient();
            await WaitForStateAsync(
                client,
                $"/api/projects/{projectId}/reporting/generations/{projectTrigger.Job.GenerationId}",
                "completed");
            await WaitForStateAsync(
                client,
                $"/api/organizations/{organizationId}/reporting/generations/{organizationTrigger.Job.GenerationId}",
                "completed");

            using (var organizationList = await client.GetAsync(
                $"/api/organizations/{organizationId}/reporting/triggers"))
            {
                Assert.Equal(HttpStatusCode.OK, organizationList.StatusCode);
                var body = await organizationList.Content.ReadAsStringAsync();
                Assert.DoesNotContain("SENTINEL_TRIGGER_PARAMETER", body, StringComparison.Ordinal);
                Assert.DoesNotContain("parameters", body, StringComparison.OrdinalIgnoreCase);
                using var json = JsonDocument.Parse(body);
                var rows = json.RootElement.EnumerateArray().ToList();
                var row = Assert.Single(rows);
                Assert.Equal(
                    organizationTrigger.Trigger.TriggerRecordId,
                    row.GetProperty("triggerRecordId").GetString());
                Assert.Equal("workflow_step", row.GetProperty("triggerKind").GetString());
                Assert.Equal("workflow_run", row.GetProperty("sourceType").GetString());
                Assert.Equal("run_status", row.GetProperty("sourceId").GetString());
                Assert.Equal("/runs/run_status", row.GetProperty("sourceLink").GetString());
                Assert.Equal(UserIds.LocalOwner, row.GetProperty("authorityUserId").GetString());
                Assert.Equal("completed", row.GetProperty("state").GetString());
                Assert.True(row.GetProperty("outputAvailable").GetBoolean());
                Assert.Equal(
                    $"/api/organizations/{organizationId}/reporting/generations/{organizationTrigger.Job.GenerationId}/download",
                    row.GetProperty("outputContentUrl").GetString());
                Assert.False(row.GetProperty("snapshotExpired").GetBoolean());
                Assert.Equal(
                    JsonValueKind.String,
                    row.GetProperty("snapshotExpiresAt").ValueKind);
            }

            using (var filtered = await client.GetAsync(
                $"/api/organizations/{organizationId}/reporting/triggers?reportKey=operations-status&triggerKind=workflow_step&state=completed"))
            {
                Assert.Equal(HttpStatusCode.OK, filtered.StatusCode);
                using var json = JsonDocument.Parse(await filtered.Content.ReadAsStringAsync());
                Assert.Single(json.RootElement.EnumerateArray());
            }

            using (var filteredOut = await client.GetAsync(
                $"/api/organizations/{organizationId}/reporting/triggers?triggerKind=operations_rule"))
            {
                Assert.Equal(HttpStatusCode.OK, filteredOut.StatusCode);
                using var json = JsonDocument.Parse(await filteredOut.Content.ReadAsStringAsync());
                Assert.Empty(json.RootElement.EnumerateArray());
            }

            using (var invalidFilter = await client.GetAsync(
                $"/api/organizations/{organizationId}/reporting/triggers?state=bogus"))
            {
                Assert.Equal(HttpStatusCode.BadRequest, invalidFilter.StatusCode);
            }

            using (var projectList = await client.GetAsync(
                $"/api/projects/{projectId}/reporting/triggers?reportKey=project-status&triggerKind=operations_rule&state=completed"))
            {
                Assert.Equal(HttpStatusCode.OK, projectList.StatusCode);
                var body = await projectList.Content.ReadAsStringAsync();
                Assert.DoesNotContain("SENTINEL_TRIGGER_PARAMETER", body, StringComparison.Ordinal);
                using var json = JsonDocument.Parse(body);
                var row = Assert.Single(json.RootElement.EnumerateArray());
                Assert.Equal(
                    projectTrigger.Trigger.TriggerRecordId,
                    row.GetProperty("triggerRecordId").GetString());
                Assert.Equal("operations_rule", row.GetProperty("triggerKind").GetString());
                Assert.Equal("/operations/rules?trigger=trg_1", row.GetProperty("sourceLink").GetString());
                Assert.Equal("project", row.GetProperty("scopeKind").GetString());
                Assert.True(row.GetProperty("outputAvailable").GetBoolean());
            }

            using (var projectDetail = await client.GetAsync(
                $"/api/projects/{projectId}/reporting/triggers/{projectTrigger.Trigger.TriggerRecordId}"))
            {
                Assert.Equal(HttpStatusCode.OK, projectDetail.StatusCode);
                using var json = JsonDocument.Parse(await projectDetail.Content.ReadAsStringAsync());
                Assert.Equal(
                    projectTrigger.Trigger.TriggerRecordId,
                    json.RootElement.GetProperty("triggerRecordId").GetString());
                Assert.Equal(1, json.RootElement.GetProperty("attempts").GetInt32());
                Assert.Equal(
                    "report:project-status:xlsx",
                    json.RootElement.GetProperty("outputArtifactId").GetString());
            }

            using (var hiddenInOrganization = await client.GetAsync(
                $"/api/organizations/{organizationId}/reporting/triggers/{projectTrigger.Trigger.TriggerRecordId}"))
            {
                Assert.Equal(HttpStatusCode.NotFound, hiddenInOrganization.StatusCode);
            }

            using (var hiddenInProject = await client.GetAsync(
                $"/api/projects/{projectId}/reporting/triggers/{organizationTrigger.Trigger.TriggerRecordId}"))
            {
                Assert.Equal(HttpStatusCode.NotFound, hiddenInProject.StatusCode);
            }

            using (var unknownProject = await client.GetAsync(
                $"/api/projects/project_other/reporting/triggers"))
            {
                Assert.Equal(HttpStatusCode.NotFound, unknownProject.StatusCode);
            }

            using (var generation = await client.GetAsync(
                $"/api/projects/{projectId}/reporting/generations/{projectTrigger.Job.GenerationId}"))
            {
                Assert.Equal(HttpStatusCode.OK, generation.StatusCode);
                var body = await generation.Content.ReadAsStringAsync();
                Assert.DoesNotContain("SENTINEL_TRIGGER_PARAMETER", body, StringComparison.Ordinal);
                using var json = JsonDocument.Parse(body);
                var summary = json.RootElement.GetProperty("trigger");
                Assert.Equal(
                    projectTrigger.Trigger.TriggerRecordId,
                    summary.GetProperty("triggerRecordId").GetString());
                Assert.Equal(
                    UserIds.LocalOwner,
                    summary.GetProperty("authorityUserId").GetString());
                Assert.Equal(
                    "/operations/rules?trigger=trg_1",
                    summary.GetProperty("sourceLink").GetString());
            }
        }
        finally
        {
            Delete(data);
        }
    }

    [Fact]
    public async Task Reporting_trigger_can_be_cancelled_by_another_authorized_human()
    {
        var data = TemporaryDirectory();
        try
        {
            var organizationId = OrganizationIds.LocalOrganization;
            var projectId = await SeedPublishedReportsAsync(data);
            var store = new ReportingStore(Path.Combine(data, "reporting.db"));
            var now = DateTimeOffset.UtcNow;
            var trigger = store.CreateTriggeredGeneration(
                new ReportTriggerRequest(
                    organizationId,
                    "rule:run_cancel:0",
                    ReportTriggerKinds.OperationsRule,
                    ReportTriggerSourceTypes.OperationsRule,
                    "trg_cancel",
                    "1",
                    0,
                    projectId,
                    UserIds.LocalOwner,
                    organizationId,
                    now),
                new ReportGenerationRequestInput(
                    RbacPrincipal.UserType,
                    UserIds.LocalOwner,
                    "Local owner",
                    organizationId,
                    new Dictionary<string, string?>(),
                    AsOf,
                    "UTC",
                    "en-US"),
                new ReportGenerationJobRequest(
                    organizationId,
                    projectId,
                    "project-status",
                    1,
                    "default-project",
                    1,
                    "xlsx",
                    "rule:run_cancel:0",
                    "cancel-fingerprint"),
                now);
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
                postpone.Parameters.AddWithValue(
                    "$future",
                    now.AddMinutes(10).ToString("O"));
                postpone.Parameters.AddWithValue("$now", now.ToString("O"));
                postpone.Parameters.AddWithValue("$org", organizationId);
                postpone.Parameters.AddWithValue("$generation", trigger.Job.GenerationId);
                Assert.Equal(1, postpone.ExecuteNonQuery());
            }

            await using var server = await new WebCommand().StartAsync(new WebCommandOptions
            {
                Host = "127.0.0.1",
                Port = 0,
                Mode = SecurityMode.Network,
                CreateCertificate = true,
                DataDirectory = data,
                WorkflowsDirectory = TestWorkflowPackages.AllDirectory,
                UiDirectory = Path.Combine(data, "no-ui"),
            });
            using var owner = Client(server, network: true);
            var ownerCsrf = await LoginAsync(owner, "owner", "correct horse battery");

            string viewerId;
            using (var createViewer = await SendAsync(
                owner,
                HttpMethod.Post,
                $"/api/organizations/{organizationId}/users",
                new
                {
                    displayName = "Trigger viewer",
                    loginName = "triggerviewer",
                    password = "trigger-viewer-pass-12345",
                    roles = new[] { RbacRoles.Viewer },
                },
                ownerCsrf))
            {
                Assert.Equal(HttpStatusCode.Created, createViewer.StatusCode);
                using var json = JsonDocument.Parse(await createViewer.Content.ReadAsStringAsync());
                viewerId = json.RootElement.GetProperty("userId").GetString()!;
            }

            string administratorId;
            using (var createAdministrator = await SendAsync(
                owner,
                HttpMethod.Post,
                $"/api/organizations/{organizationId}/users",
                new
                {
                    displayName = "Second administrator",
                    loginName = "secondadmin",
                    password = "second-admin-pass-12345",
                    roles = new[] { RbacRoles.Administrator },
                },
                ownerCsrf))
            {
                Assert.Equal(HttpStatusCode.Created, createAdministrator.StatusCode);
                using var json = JsonDocument.Parse(await createAdministrator.Content.ReadAsStringAsync());
                administratorId = json.RootElement.GetProperty("userId").GetString()!;
            }

            using var viewer = Client(server, network: true);
            var viewerCsrf = await LoginAsync(viewer, "triggerviewer", "trigger-viewer-pass-12345");
            using (var viewerCancel = await SendAsync(
                viewer,
                HttpMethod.Post,
                $"/api/projects/{projectId}/reporting/generations/{trigger.Job.GenerationId}/cancel",
                null,
                viewerCsrf))
            {
                Assert.Equal(HttpStatusCode.Forbidden, viewerCancel.StatusCode);
            }

            using var administrator = Client(server, network: true);
            var administratorCsrf = await LoginAsync(
                administrator,
                "secondadmin",
                "second-admin-pass-12345");
            using (var cancel = await SendAsync(
                administrator,
                HttpMethod.Post,
                $"/api/projects/{projectId}/reporting/generations/{trigger.Job.GenerationId}/cancel?reasonCode=authority_changed",
                null,
                administratorCsrf))
            {
                Assert.Equal(HttpStatusCode.OK, cancel.StatusCode);
                using var json = JsonDocument.Parse(await cancel.Content.ReadAsStringAsync());
                Assert.Equal("cancelled", json.RootElement.GetProperty("state").GetString());
            }

            var events = await WaitForAuditEventsAsync(
                owner,
                ReportingAuditEvents.GenerationCancelled,
                1);
            var audit = Assert.Single(
                events,
                item => item.GetProperty("metadata")
                        .GetProperty("generationId")
                        .GetString() == trigger.Job.GenerationId);
            var metadata = audit.GetProperty("metadata");
            Assert.Equal("authority_changed", metadata.GetProperty("reasonCode").GetString());
            Assert.Equal(administratorId, metadata.GetProperty("cancelledByUserId").GetString());
            Assert.NotEqual(viewerId, administratorId);

            using (var status = await owner.GetAsync(
                $"/api/projects/{projectId}/reporting/triggers/{trigger.Trigger.TriggerRecordId}"))
            {
                Assert.Equal(HttpStatusCode.OK, status.StatusCode);
                using var json = JsonDocument.Parse(await status.Content.ReadAsStringAsync());
                Assert.Equal("cancelled", json.RootElement.GetProperty("state").GetString());
                Assert.False(json.RootElement.GetProperty("outputAvailable").GetBoolean());
            }
        }
        finally
        {
            Delete(data);
        }
    }
}
