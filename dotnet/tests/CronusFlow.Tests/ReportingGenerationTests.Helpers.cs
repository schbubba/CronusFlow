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
    private static async Task PublishProjectReportAsync(
        HttpClient client,
        string organizationId)
    {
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

    private static void ReinsertOutboxRow(
        string dataDirectory,
        ReportGenerationAuditOutboxRecord row)
    {
        using var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = Path.Combine(dataDirectory, "reporting.db"),
            }.ToString());
        connection.Open();
        using var insert = connection.CreateCommand();
        insert.CommandText =
            """
            INSERT INTO report_generation_audit_outbox (
                organization_id, event_id, generation_id, event_type, action,
                outcome, metadata_json, occurred_at, created_at)
            VALUES (
                $organization, $event, $generation, $eventType, $action,
                $outcome, $metadata, $occurred, $created);
            """;
        insert.Parameters.AddWithValue("$organization", row.OrganizationId);
        insert.Parameters.AddWithValue("$event", row.EventId);
        insert.Parameters.AddWithValue("$generation", row.GenerationId);
        insert.Parameters.AddWithValue("$eventType", row.EventType);
        insert.Parameters.AddWithValue("$action", row.Action);
        insert.Parameters.AddWithValue("$outcome", row.Outcome);
        insert.Parameters.AddWithValue("$metadata", row.MetadataJson);
        insert.Parameters.AddWithValue(
            "$occurred",
            row.OccurredAt.ToUniversalTime().ToString(
                "O",
                System.Globalization.CultureInfo.InvariantCulture));
        insert.Parameters.AddWithValue(
            "$created",
            row.CreatedAt.ToUniversalTime().ToString(
                "O",
                System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(1, insert.ExecuteNonQuery());
    }

    private static async Task WaitForOutboxEmptyAsync(ReportingStore store)
    {
        for (var attempt = 0; attempt < 100; attempt++)
        {
            if (store.ListPendingGenerationAudits().Count == 0)
            {
                return;
            }

            await Task.Delay(50);
        }

        throw new InvalidOperationException("The reporting audit outbox did not drain.");
    }

    private static async Task<WebServerHandle> StartLocalAsync(
        string data,
        bool setup = true)
    {
        var server = await new WebCommand().StartAsync(new WebCommandOptions
        {
            Host = "127.0.0.1",
            Port = 0,
            DataDirectory = data,
            WorkflowsDirectory = TestWorkflowPackages.AllDirectory,
            UiDirectory = Path.Combine(data, "no-ui"),
        });
        if (!setup)
        {
            return server;
        }

        using var client = server.CreateClient();
        using var response = await client.PostAsJsonAsync(
            "/api/auth/setup",
            new
            {
                token = server.SetupToken,
                name = "owner",
                password = "correct horse battery",
            });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return server;
    }

    private static async Task<string> CreateProjectAsync(HttpClient client, string name)
    {
        using var response = await client.PostAsJsonAsync("/api/projects", new { name });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return json.RootElement.GetProperty("projectId").GetString()!;
    }

    private static async Task<JsonElement> WaitForStateAsync(
        HttpClient client,
        string path,
        string state)
    {
        for (var attempt = 0; attempt < 600; attempt++)
        {
            using var response = await client.GetAsync(path);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            if (document.RootElement.GetProperty("state").GetString() == state)
            {
                return document.RootElement.Clone();
            }

            await Task.Delay(100);
        }

        throw new InvalidOperationException($"The generation did not reach state '{state}'.");
    }

    private static async Task<List<JsonElement>> WaitForAuditEventsAsync(
        HttpClient client,
        string eventType,
        int minimum)
    {
        for (var attempt = 0; attempt < 50; attempt++)
        {
            var items = await AuditAsync(client, eventType);
            if (items.Count >= minimum)
            {
                return items;
            }

            await Task.Delay(100);
        }

        throw new InvalidOperationException(
            $"Audit events '{eventType}' did not reach {minimum}.");
    }

    private static async Task<List<JsonElement>> AuditAsync(
        HttpClient client,
        string eventType)
    {
        using var response = await client.GetAsync(
            $"/api/audit/events?eventType={Uri.EscapeDataString(eventType)}&limit=200");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return json.RootElement.GetProperty("items")
            .EnumerateArray()
            .Select(item => item.Clone())
            .ToList();
    }

    private static async Task<HttpResponseMessage> SendAsync(
        HttpClient client,
        HttpMethod method,
        string path,
        object? body,
        string? csrf = null,
        string? idempotencyKey = null)
    {
        using var request = new HttpRequestMessage(method, path);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        if (csrf is not null)
        {
            request.Headers.Add("X-CSRF-Token", csrf);
        }

        if (idempotencyKey is not null)
        {
            request.Headers.Add("Idempotency-Key", idempotencyKey);
        }

        return await client.SendAsync(request);
    }

    private static async Task<string> LoginAsync(
        HttpClient client,
        string name,
        string password)
    {
        using var response = await client.PostAsJsonAsync(
            "/api/auth/login",
            new { name, password });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var cookies = response.Headers
            .GetValues("Set-Cookie")
            .SelectMany(value => value.Split(','))
            .Select(value => value.TrimStart())
            .ToArray();
        var csrf = cookies
            .First(value => value.StartsWith(
                $"{SecurityService.CsrfCookie}=",
                StringComparison.Ordinal));
        var csrfPair = csrf.Split(';')[0];
        return csrfPair[(csrfPair.IndexOf('=') + 1)..];
    }

    private static HttpClient Client(WebServerHandle server, bool network = false)
    {
        var handler = new HttpClientHandler
        {
            CookieContainer = new CookieContainer(),
            AllowAutoRedirect = true,
        };
        if (network)
        {
            handler.ServerCertificateCustomValidationCallback = (_, certificate, _, _) =>
                certificate is not null
                && string.Equals(
                    TlsCertificate.Fingerprint(
                        new System.Security.Cryptography.X509Certificates.X509Certificate2(
                            certificate)),
                    server.Fingerprint,
                    StringComparison.Ordinal);
        }

        return new HttpClient(handler) { BaseAddress = server.BaseAddress };
    }

    private static ReportTemplate Template(string organizationId) =>
        new(
            ReportingSchemaVersions.Template,
            organizationId,
            "default-project",
            1,
            ReportDefinitionStatuses.Draft,
            "Default project template",
            new ReportPageSettings(),
            new ReportTypography(["Segoe UI", "Arial", "sans-serif"]),
            HeaderText: null,
            FooterText: "Confidential report",
            LogoAssetId: null,
            AllowedBlocks: ReportBlockKinds.All.ToArray());

    private static ReportDefinition ProjectDefinition(
        string organizationId,
        string reportKey) =>
        new(
            ReportingSchemaVersions.Definition,
            organizationId,
            reportKey,
            1,
            ReportDefinitionStatuses.Draft,
            "Project status report",
            new ReportScope(ReportScopeKinds.Project),
            [ReportFormats.Xlsx, ReportFormats.Docx],
            [],
            [
                new ReportBinding(
                    "projectInfo",
                    "project.metadata",
                    new Dictionary<string, string?>()),
            ],
            [
                new ReportSectionDefinition(ReportBlockKinds.Heading, Text: "Project status"),
                new ReportSectionDefinition(
                    ReportBlockKinds.KeyValue,
                    Title: "Summary",
                    BindingId: "projectInfo",
                    Columns: ["name", "status"]),
                new ReportSectionDefinition(
                    ReportBlockKinds.Table,
                    Title: "Project",
                    BindingId: "projectInfo",
                    Columns: ["name", "status"]),
                new ReportSectionDefinition(
                    ReportBlockKinds.Lineage,
                    Title: "Lineage"),
            ],
            new ReportTemplateReference("default-project", 1));

    private static ReportDefinition OrganizationDefinition(string organizationId) =>
        new(
            ReportingSchemaVersions.Definition,
            organizationId,
            "operations-status",
            1,
            ReportDefinitionStatuses.Draft,
            "Operations status report",
            new ReportScope(ReportScopeKinds.Organization),
            [ReportFormats.Docx],
            [],
            [
                new ReportBinding(
                    "summary",
                    "operations.summary",
                    new Dictionary<string, string?>()),
            ],
            [
                new ReportSectionDefinition(ReportBlockKinds.Heading, Text: "Operations status"),
                new ReportSectionDefinition(
                    ReportBlockKinds.Metrics,
                    Title: "Counts",
                    BindingId: "summary",
                    Metrics: ["primary_value"]),
                new ReportSectionDefinition(
                    ReportBlockKinds.Table,
                    Title: "Summary rows",
                    BindingId: "summary",
                    Columns: ["key", "label", "primary_value", "time_zone"]),
                new ReportSectionDefinition(
                    ReportBlockKinds.Lineage,
                    Title: "Lineage"),
            ],
            new ReportTemplateReference("default-project", 1));

    private static string TemporaryDirectory()
    {
        var path = Path.Combine(
            Path.GetTempPath(),
            $"cronusflow-reporting-generation-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    private static void Delete(string path)
    {
        SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(path, true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
