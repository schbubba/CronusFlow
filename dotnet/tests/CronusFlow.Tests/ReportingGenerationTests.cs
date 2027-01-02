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

/// <summary>R11 HTTP, worker, idempotency, lineage and recovery tests.</summary>
public sealed partial class ReportingGenerationTests
{
    private static readonly DateTimeOffset AsOf =
        new(2026, 12, 25, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Reporting_generation_runs_end_to_end_with_idempotency_lineage_and_audit()
    {
        var data = TemporaryDirectory();
        try
        {
            await using var server = await StartLocalAsync(data);
            using var client = server.CreateClient();
            var projectId = await CreateProjectAsync(client, "Reporting project");
            var organizationId = OrganizationIds.LocalOrganization;
            var template = Template(organizationId);
            using (var created = await SendAsync(
                client,
                HttpMethod.Post,
                $"/api/organizations/{organizationId}/reporting/templates",
                template with { Version = 0 }))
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

            var request = new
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
            };
            string generationId;
            using (var first = await SendAsync(
                client,
                HttpMethod.Post,
                $"/api/projects/{projectId}/reporting/generations",
                request,
                idempotencyKey: "gen-key-1"))
            {
                var body = await first.Content.ReadAsStringAsync();
                Assert.True(first.StatusCode == HttpStatusCode.Accepted, body);
                using var json = JsonDocument.Parse(body);
                generationId = json.RootElement.GetProperty("generationId").GetString()!;
                Assert.Equal("queued", json.RootElement.GetProperty("state").GetString());
                Assert.Equal("generate", json.RootElement.GetProperty("requestKind").GetString());
                Assert.DoesNotContain("parameters", body, StringComparison.OrdinalIgnoreCase);
            }

            using (var duplicate = await SendAsync(
                client,
                HttpMethod.Post,
                $"/api/projects/{projectId}/reporting/generations",
                request,
                idempotencyKey: "gen-key-1"))
            {
                Assert.Equal(HttpStatusCode.OK, duplicate.StatusCode);
                using var json = JsonDocument.Parse(await duplicate.Content.ReadAsStringAsync());
                Assert.Equal(generationId, json.RootElement.GetProperty("generationId").GetString());
            }

            using (var conflict = await SendAsync(
                client,
                HttpMethod.Post,
                $"/api/projects/{projectId}/reporting/generations",
                new
                {
                    reportKey = "project-status",
                    definitionVersion = 1,
                    templateKey = "default-project",
                    templateVersion = 1,
                    format = "docx",
                    parameters = new Dictionary<string, string?>(),
                    asOf = AsOf,
                    timeZone = "UTC",
                    locale = "en-US",
                },
                idempotencyKey: "gen-key-1"))
            {
                Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
                Assert.Contains(
                    "report.idempotency.conflict",
                    await conflict.Content.ReadAsStringAsync(),
                    StringComparison.Ordinal);
            }

            var completed = await WaitForStateAsync(
                client,
                $"/api/projects/{projectId}/reporting/generations/{generationId}",
                "completed");
            var outputVersion = completed.GetProperty("outputArtifactVersion").GetInt32();
            var outputArtifactId = completed.GetProperty("outputArtifactId").GetString();
            var outputSha = completed.GetProperty("outputSha256").GetString();
            Assert.Equal("report:project-status:xlsx", outputArtifactId);
            Assert.Equal(1, outputVersion);
            Assert.False(string.IsNullOrWhiteSpace(outputSha));
            Assert.Equal(1, completed.GetProperty("attempts").GetInt32());
            Assert.Equal(
                $"/api/projects/{projectId}/reporting/generations/{generationId}/download",
                completed.GetProperty("outputContentUrl").GetString());
            var sources = completed.GetProperty("sources");
            Assert.Contains(
                sources.EnumerateArray(),
                source => source.GetProperty("sourceType").GetString() == "project"
                    && source.GetProperty("sourceId").GetString() == projectId
                    && source.GetProperty("bindingId").GetString() == "projectInfo");

            using (var download = await client.GetAsync(
                $"/api/projects/{projectId}/reporting/generations/{generationId}/download"))
            {
                Assert.Equal(HttpStatusCode.OK, download.StatusCode);
                var bytes = await download.Content.ReadAsByteArrayAsync();
                Assert.True(bytes.Length > 100);
                Assert.Equal("PK", System.Text.Encoding.ASCII.GetString(bytes, 0, 2));
                using var archive = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
                Assert.Contains(archive.Entries, entry => entry.FullName == "xl/workbook.xml");
            }

            using (var projects = await client.GetAsync("/api/projects"))
            {
                Assert.Equal(HttpStatusCode.OK, projects.StatusCode);
                using var json = JsonDocument.Parse(await projects.Content.ReadAsStringAsync());
                var listed = Assert.Single(
                    json.RootElement.EnumerateArray(),
                    item => item.GetProperty("projectId").GetString() == projectId);
                Assert.Equal(0, listed.GetProperty("runCount").GetInt32());
            }

            using (var artifacts = await client.GetAsync($"/api/projects/{projectId}/artifacts"))
            {
                Assert.Equal(HttpStatusCode.OK, artifacts.StatusCode);
                using var json = JsonDocument.Parse(await artifacts.Content.ReadAsStringAsync());
                var family = Assert.Single(
                    json.RootElement.GetProperty("families").EnumerateArray(),
                    item => item.GetProperty("artifactId").GetString() == outputArtifactId);
                Assert.Single(family.GetProperty("versions").EnumerateArray());
            }

            string regeneratedId;
            using (var regenerate = await SendAsync(
                client,
                HttpMethod.Post,
                $"/api/projects/{projectId}/reporting/generations/{generationId}/regenerate",
                null,
                idempotencyKey: "regen-key-1"))
            {
                Assert.Equal(HttpStatusCode.Accepted, regenerate.StatusCode);
                using var json = JsonDocument.Parse(await regenerate.Content.ReadAsStringAsync());
                regeneratedId = json.RootElement.GetProperty("generationId").GetString()!;
                Assert.Equal("regenerate", json.RootElement.GetProperty("requestKind").GetString());
                Assert.Equal(generationId, json.RootElement.GetProperty("previousGenerationId").GetString());
            }

            var regenerated = await WaitForStateAsync(
                client,
                $"/api/projects/{projectId}/reporting/generations/{regeneratedId}",
                "completed");
            Assert.Equal(outputArtifactId, regenerated.GetProperty("outputArtifactId").GetString());
            Assert.Equal(outputVersion, regenerated.GetProperty("outputArtifactVersion").GetInt32());
            Assert.Equal(outputSha, regenerated.GetProperty("outputSha256").GetString());

            string refreshedId;
            using (var refresh = await SendAsync(
                client,
                HttpMethod.Post,
                $"/api/projects/{projectId}/reporting/generations/{generationId}/refresh",
                new { asOf = AsOf.AddDays(1) },
                idempotencyKey: "refresh-key-1"))
            {
                Assert.Equal(HttpStatusCode.Accepted, refresh.StatusCode);
                using var json = JsonDocument.Parse(await refresh.Content.ReadAsStringAsync());
                refreshedId = json.RootElement.GetProperty("generationId").GetString()!;
                Assert.Equal("refresh", json.RootElement.GetProperty("requestKind").GetString());
            }

            var refreshed = await WaitForStateAsync(
                client,
                $"/api/projects/{projectId}/reporting/generations/{refreshedId}",
                "completed");
            Assert.Equal(outputArtifactId, refreshed.GetProperty("outputArtifactId").GetString());
            Assert.Equal(2, refreshed.GetProperty("outputArtifactVersion").GetInt32());
            Assert.NotEqual(outputSha, refreshed.GetProperty("outputSha256").GetString());

            using (var artifacts = await client.GetAsync($"/api/projects/{projectId}/artifacts"))
            {
                using var json = JsonDocument.Parse(await artifacts.Content.ReadAsStringAsync());
                var family = Assert.Single(
                    json.RootElement.GetProperty("families").EnumerateArray(),
                    item => item.GetProperty("artifactId").GetString() == outputArtifactId);
                Assert.Equal(2, family.GetProperty("versions").GetArrayLength());
            }

            using (var oldDownload = await client.GetAsync(
                $"/api/projects/{projectId}/reporting/generations/{generationId}/download"))
            {
                Assert.Equal(HttpStatusCode.OK, oldDownload.StatusCode);
                var oldSha = Convert.ToHexString(
                        System.Security.Cryptography.SHA256.HashData(
                            await oldDownload.Content.ReadAsByteArrayAsync()))
                    .ToLowerInvariant();
                Assert.Equal(outputSha, oldSha);
            }

            string organizationGenerationId;
            using (var orgCreate = await SendAsync(
                client,
                HttpMethod.Post,
                $"/api/organizations/{organizationId}/reporting/generations",
                new
                {
                    reportKey = "operations-status",
                    definitionVersion = 1,
                    templateKey = "default-project",
                    templateVersion = 1,
                    format = "docx",
                    parameters = new Dictionary<string, string?>(),
                    asOf = AsOf,
                    timeZone = "UTC",
                    locale = "en-US",
                },
                idempotencyKey: "org-gen-key-1"))
            {
                var body = await orgCreate.Content.ReadAsStringAsync();
                Assert.True(orgCreate.StatusCode == HttpStatusCode.Accepted, body);
                using var json = JsonDocument.Parse(body);
                organizationGenerationId = json.RootElement.GetProperty("generationId").GetString()!;
            }

            var orgCompleted = await WaitForStateAsync(
                client,
                $"/api/organizations/{organizationId}/reporting/generations/{organizationGenerationId}",
                "completed");
            var orgContentUrl = orgCompleted.GetProperty("outputContentUrl").GetString();
            Assert.False(string.IsNullOrWhiteSpace(orgContentUrl));
            using (var orgDownload = await client.GetAsync(orgContentUrl))
            {
                Assert.Equal(HttpStatusCode.OK, orgDownload.StatusCode);
                var bytes = await orgDownload.Content.ReadAsByteArrayAsync();
                Assert.Equal("PK", System.Text.Encoding.ASCII.GetString(bytes, 0, 2));
                using var archive = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
                Assert.Contains(archive.Entries, entry => entry.FullName == "word/document.xml");
            }

            using (var orgProjects = await client.GetAsync(
                $"/api/projects/{projectId}/reporting/generations"))
            {
                using var json = JsonDocument.Parse(await orgProjects.Content.ReadAsStringAsync());
                Assert.DoesNotContain(
                    json.RootElement.EnumerateArray(),
                    item => item.GetProperty("generationId").GetString() == organizationGenerationId);
            }

            using (var orgList = await client.GetAsync(
                $"/api/organizations/{organizationId}/reporting/generations"))
            {
                using var json = JsonDocument.Parse(await orgList.Content.ReadAsStringAsync());
                Assert.DoesNotContain(
                    json.RootElement.EnumerateArray(),
                    item => item.GetProperty("generationId").GetString() == generationId);
                Assert.Contains(
                    json.RootElement.EnumerateArray(),
                    item => item.GetProperty("generationId").GetString() == organizationGenerationId);
            }

            using (var hidden = await client.GetAsync(
                $"/api/organizations/{organizationId}/reporting/generations/{generationId}"))
            {
                Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);
            }

            using (var wrongProject = await client.GetAsync(
                $"/api/projects/project_other/reporting/generations/{generationId}"))
            {
                Assert.Equal(HttpStatusCode.NotFound, wrongProject.StatusCode);
            }

            var auditEvents = await WaitForAuditEventsAsync(
                client,
                "report.generated",
                2);
            Assert.Contains(
                auditEvents,
                item => item.GetProperty("eventType").GetString() == "report.generated"
                    && item.GetProperty("metadata").GetProperty("generationId").GetString() == generationId
                    && item.GetProperty("metadata").GetProperty("outputHash").GetString() == outputSha);
            var requested = await AuditAsync(client, "report.generation.requested");
            Assert.Contains(
                requested,
                item => item.GetProperty("metadata").GetProperty("generationId").GetString() == generationId);
            var downloaded = await AuditAsync(client, "report.document.downloaded");
            Assert.Contains(
                downloaded,
                item => item.GetProperty("metadata").GetProperty("generationId").GetString() == generationId);
            var read = await AuditAsync(client, "report.document.read");
            Assert.Contains(
                read,
                item => item.GetProperty("metadata").GetProperty("generationId").GetString() == generationId);
            foreach (var item in auditEvents)
            {
                var metadata = item.GetProperty("metadata").GetRawText();
                Assert.DoesNotContain("parameters", metadata, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("Reporting project", metadata, StringComparison.Ordinal);
                Assert.DoesNotContain(data, metadata, StringComparison.Ordinal);
            }

            using (var cancelCompleted = await SendAsync(
                client,
                HttpMethod.Post,
                $"/api/projects/{projectId}/reporting/generations/{generationId}/cancel",
                null))
            {
                Assert.Equal(HttpStatusCode.OK, cancelCompleted.StatusCode);
                using var json = JsonDocument.Parse(await cancelCompleted.Content.ReadAsStringAsync());
                Assert.Equal("completed", json.RootElement.GetProperty("state").GetString());
            }
        }
        finally
        {
            Delete(data);
        }
    }

    [Fact]
    public async Task Reporting_generation_denies_viewers_and_reports_safe_errors()
    {
        var data = TemporaryDirectory();
        try
        {
            var local = TemporaryDirectory();
            try
            {
                await using var server = await StartLocalAsync(local);
                using var client = server.CreateClient();
                var projectId = await CreateProjectAsync(client, "Safe error project");
                var organizationId = OrganizationIds.LocalOrganization;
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
                    ProjectDefinition(organizationId, "bad-binding") with
                    {
                        Version = 0,
                        Bindings =
                        [
                            new ReportBinding(
                                "artifact",
                                "project.artifact",
                                new Dictionary<string, string?>
                                {
                                    ["artifactId"] = "missing-artifact",
                                    ["version"] = "1",
                                }),
                        ],
                        Sections =
                        [
                            new ReportSectionDefinition(ReportBlockKinds.Heading, Text: "Missing artifact"),
                            new ReportSectionDefinition(
                                ReportBlockKinds.Table,
                                Title: "Artifact",
                                BindingId: "artifact",
                                Columns: ["artifact_id", "status"]),
                        ],
                    }))
                {
                    Assert.Equal(HttpStatusCode.Created, created.StatusCode);
                }

                using (var published = await SendAsync(
                    client,
                    HttpMethod.Post,
                    $"/api/organizations/{organizationId}/reporting/definitions/bad-binding/versions/1/publish",
                    null))
                {
                    Assert.Equal(HttpStatusCode.OK, published.StatusCode);
                }

                using (var invalid = await SendAsync(
                    client,
                    HttpMethod.Post,
                    $"/api/projects/{projectId}/reporting/generations",
                    new
                    {
                        reportKey = "bad-binding",
                        definitionVersion = 1,
                        templateKey = "default-project",
                        templateVersion = 1,
                        format = "xlsx",
                        parameters = new Dictionary<string, string?>
                        {
                            ["label"] = "SENTINEL_SECRET_PARAMETER_VALUE",
                        },
                    },
                    idempotencyKey: "safe-error-key-1"))
                {
                    Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
                    var body = await invalid.Content.ReadAsStringAsync();
                    Assert.Contains("report.parameter.invalid", body, StringComparison.Ordinal);
                    Assert.DoesNotContain("SENTINEL_SECRET_PARAMETER_VALUE", body, StringComparison.Ordinal);
                }

                using (var missingKey = await SendAsync(
                    client,
                    HttpMethod.Post,
                    $"/api/projects/{projectId}/reporting/generations",
                    new
                    {
                        reportKey = "bad-binding",
                        definitionVersion = 1,
                        templateKey = "default-project",
                        templateVersion = 1,
                        format = "xlsx",
                    }))
                {
                    Assert.Equal(HttpStatusCode.BadRequest, missingKey.StatusCode);
                }

                string generationId;
                using (var accepted = await SendAsync(
                    client,
                    HttpMethod.Post,
                    $"/api/projects/{projectId}/reporting/generations",
                    new
                    {
                        reportKey = "bad-binding",
                        definitionVersion = 1,
                        templateKey = "default-project",
                        templateVersion = 1,
                        format = "xlsx",
                        parameters = new Dictionary<string, string?>(),
                        asOf = AsOf,
                        timeZone = "UTC",
                        locale = "en-US",
                    },
                    idempotencyKey: "safe-error-key-2"))
                {
                    Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);
                    using var json = JsonDocument.Parse(await accepted.Content.ReadAsStringAsync());
                    generationId = json.RootElement.GetProperty("generationId").GetString()!;
                }

                var failed = await WaitForStateAsync(
                    client,
                    $"/api/projects/{projectId}/reporting/generations/{generationId}",
                    "failed");
                Assert.Equal("report.binding.not_found", failed.GetProperty("errorCode").GetString());
                Assert.Equal(JsonValueKind.Null, failed.GetProperty("outputArtifactId").ValueKind);
                var failedText = failed.GetRawText();
                Assert.DoesNotContain("missing-artifact", failedText, StringComparison.Ordinal);
                Assert.DoesNotContain(local, failedText, StringComparison.Ordinal);
                using (var artifacts = await client.GetAsync($"/api/projects/{projectId}/artifacts"))
                {
                    using var json = JsonDocument.Parse(await artifacts.Content.ReadAsStringAsync());
                    Assert.DoesNotContain(
                        json.RootElement.GetProperty("families").EnumerateArray(),
                        item => item.GetProperty("artifactId").GetString() == "report:bad-binding:xlsx");
                }

                var failedAudit = await WaitForAuditEventsAsync(
                    client,
                    "report.generation.failed",
                    1);
                Assert.Contains(
                    failedAudit,
                    item => item.GetProperty("metadata").GetProperty("generationId").GetString() == generationId
                        && item.GetProperty("metadata").GetProperty("errorCode").GetString()
                            == "report.binding.not_found");
            }
            finally
            {
                Delete(local);
            }

            var networkData = TemporaryDirectory();
            try
            {
                await using (var localSetup = await StartLocalAsync(networkData))
                {
                    await Task.CompletedTask;
                }

                await using var network = await new WebCommand().StartAsync(new WebCommandOptions
                {
                    Host = "127.0.0.1",
                    Port = 0,
                    Mode = SecurityMode.Network,
                CreateCertificate = true,
                    DataDirectory = networkData,
                    WorkflowsDirectory = TestWorkflowPackages.AllDirectory,
                    UiDirectory = Path.Combine(networkData, "no-ui"),
                });
                using var owner = Client(network, network: true);
            var csrf = await LoginAsync(owner, "owner", "correct horse battery");
            var organizationId = OrganizationIds.LocalOrganization;
            string projectId;
            using (var createProject = await SendAsync(
                owner,
                HttpMethod.Post,
                "/api/projects",
                new { name = "Viewer denial project" },
                csrf))
            {
                Assert.Equal(HttpStatusCode.Created, createProject.StatusCode);
                using var json = JsonDocument.Parse(await createProject.Content.ReadAsStringAsync());
                projectId = json.RootElement.GetProperty("projectId").GetString()!;
            }

            using (var created = await SendAsync(
                owner,
                HttpMethod.Post,
                $"/api/organizations/{organizationId}/reporting/templates",
                Template(organizationId) with { Version = 0 },
                csrf))
            {
                Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            }

            using (var published = await SendAsync(
                owner,
                HttpMethod.Post,
                $"/api/organizations/{organizationId}/reporting/templates/default-project/versions/1/publish",
                null,
                csrf))
            {
                Assert.Equal(HttpStatusCode.OK, published.StatusCode);
            }

            using (var created = await SendAsync(
                owner,
                HttpMethod.Post,
                $"/api/organizations/{organizationId}/reporting/definitions",
                ProjectDefinition(organizationId, "project-status") with { Version = 0 },
                csrf))
            {
                Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            }

            using (var published = await SendAsync(
                owner,
                HttpMethod.Post,
                $"/api/organizations/{organizationId}/reporting/definitions/project-status/versions/1/publish",
                null,
                csrf))
            {
                Assert.Equal(HttpStatusCode.OK, published.StatusCode);
            }

            string viewerGenerationId;
            using (var accepted = await SendAsync(
                owner,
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
                csrf,
                "viewer-generation-key"))
            {
                Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);
                using var json = JsonDocument.Parse(await accepted.Content.ReadAsStringAsync());
                viewerGenerationId = json.RootElement.GetProperty("generationId").GetString()!;
            }

            await WaitForStateAsync(
                owner,
                $"/api/projects/{projectId}/reporting/generations/{viewerGenerationId}",
                "completed");

            using (var createViewer = await SendAsync(
                owner,
                HttpMethod.Post,
                $"/api/organizations/{organizationId}/users",
                new
                {
                    displayName = "reporting viewer",
                    loginName = "reportgenviewer",
                    password = "report-viewer-pass-12345",
                    roles = new[] { RbacRoles.Viewer },
                },
                csrf))
            {
                Assert.Equal(HttpStatusCode.Created, createViewer.StatusCode);
            }

            using var viewer = Client(network, network: true);
            var viewerCsrf = await LoginAsync(viewer, "reportgenviewer", "report-viewer-pass-12345");
            using (var viewerList = await viewer.GetAsync(
                $"/api/projects/{projectId}/reporting/generations"))
            {
                Assert.Equal(HttpStatusCode.OK, viewerList.StatusCode);
            }

            using (var viewerOrgList = await viewer.GetAsync(
                $"/api/organizations/{organizationId}/reporting/generations"))
            {
                Assert.Equal(HttpStatusCode.OK, viewerOrgList.StatusCode);
            }

            using (var viewerStatus = await viewer.GetAsync(
                $"/api/projects/{projectId}/reporting/generations/{viewerGenerationId}"))
            {
                Assert.Equal(HttpStatusCode.OK, viewerStatus.StatusCode);
            }

            using (var viewerDownload = await viewer.GetAsync(
                $"/api/projects/{projectId}/reporting/generations/{viewerGenerationId}/download"))
            {
                Assert.Equal(HttpStatusCode.OK, viewerDownload.StatusCode);
            }

            using (var deniedProject = await SendAsync(
                viewer,
                HttpMethod.Post,
                $"/api/projects/{projectId}/reporting/generations",
                new
                {
                    reportKey = "project-status",
                    definitionVersion = 1,
                    templateKey = "default-project",
                    templateVersion = 1,
                    format = "xlsx",
                },
                viewerCsrf,
                "viewer-key-1"))
            {
                Assert.Equal(HttpStatusCode.Forbidden, deniedProject.StatusCode);
            }

            using (var deniedOrg = await SendAsync(
                viewer,
                HttpMethod.Post,
                $"/api/organizations/{organizationId}/reporting/generations",
                new
                {
                    reportKey = "operations-status",
                    definitionVersion = 1,
                    templateKey = "default-project",
                    templateVersion = 1,
                    format = "docx",
                },
                viewerCsrf,
                "viewer-key-2"))
            {
                Assert.Equal(HttpStatusCode.Forbidden, deniedOrg.StatusCode);
            }

                using (var foreignOrg = await viewer.GetAsync(
                    "/api/organizations/org_other/reporting/generations"))
                {
                    Assert.Equal(HttpStatusCode.NotFound, foreignOrg.StatusCode);
                }
            }
            finally
            {
                Delete(networkData);
            }
        }
        finally
        {
            Delete(data);
        }
    }
}
