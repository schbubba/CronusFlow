using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using StoryForge.App.Security;
using StoryForge.App.Web;
using StoryForge.Core.Organizations;
using StoryForge.Core.Webhooks;
using StoryForge.Webhooks;

namespace StoryForge.Tests;

/// <summary>
/// Host management API tests for platform webhook subscriptions, inbound
/// endpoints and vault-backed secret rotation/removal: ETag, idempotency,
/// validation, audit trail, no secret leakage and vault fail-closed behaviour.
/// </summary>
public sealed class WebhooksApiTests
{
    private const string LocalOrg = "org_local";
    private const string FirstSecret = "first-webhook-secret-value";
    private const string SecondSecret = "second-webhook-secret-value";
    private const string InboundSecret = "inbound-webhook-secret-value";

    [Fact]
    public async Task Subscription_endpoint_and_secret_lifecycle_is_audited_and_secret_safe()
    {
        using var data = new TempDirectory();
        var vaultStore = new FakeWebhookVaultStore();
        using var runtimeClient = new HttpClient(
            new FakeWebhookVaultHandler(vaultStore, "runtime-admin-token"),
            disposeHandler: false);
        await using var server = await new WebCommand().StartAsync(new WebCommandOptions
        {
            Host = "127.0.0.1",
            Port = 0,
            DataDirectory = data.Path,
            WorkflowsDirectory = RepositoryPath("workflows"),
            UiDirectory = Path.Combine(data.Path, "no-ui"),
            InferenceBaseAddress = new Uri("http://127.0.0.1:1"),
            AdminBearerToken = "runtime-admin-token",
            RuntimeHttpClient = runtimeClient,
        });
        using var client = server.CreateClient();

        Assert.True(File.Exists(Path.Combine(data.Path, "webhooks.db")));
        string projectId;
        using (var projectResponse = await client.PostAsJsonAsync(
                   "/api/projects", new { name = "Webhook project" }))
        {
            Assert.Equal(HttpStatusCode.Created, projectResponse.StatusCode);
            using var json = JsonDocument.Parse(
                await projectResponse.Content.ReadAsStringAsync());
            projectId = json.RootElement.GetProperty("projectId").GetString()!;
        }

        string serviceIdentityId;
        using (var identityResponse = await client.PostAsJsonAsync(
                   $"/api/organizations/{LocalOrg}/service-identities",
                   new
                   {
                       name = "Webhook trigger service",
                       roles = new[] { "contributor" },
                       scopes = new[] { "run" },
                   }))
        {
            Assert.Equal(HttpStatusCode.Created, identityResponse.StatusCode);
            using var json = JsonDocument.Parse(
                await identityResponse.Content.ReadAsStringAsync());
            serviceIdentityId = json.RootElement.GetProperty("serviceIdentityId").GetString()!;
        }

        // Overview and catalogue.
        using (var overview = await client.GetAsync("/api/webhooks"))
        {
            var overviewText = await overview.Content.ReadAsStringAsync();
            Assert.True(overview.StatusCode == HttpStatusCode.OK, $"{overview.StatusCode}: {overviewText}");
            using var json = JsonDocument.Parse(overviewText);
            Assert.Equal(0, json.RootElement.GetProperty("subscriptions").GetProperty("total").GetInt32());
            Assert.Equal(0, json.RootElement.GetProperty("endpoints").GetProperty("total").GetInt32());
        }

        using (var catalogue = await client.GetAsync("/api/webhooks/event-catalogue"))
        {
            Assert.Equal(HttpStatusCode.OK, catalogue.StatusCode);
            using var json = JsonDocument.Parse(await catalogue.Content.ReadAsStringAsync());
            Assert.Equal(1, json.RootElement.GetProperty("schemaVersion").GetInt32());
            Assert.Equal(16384, json.RootElement.GetProperty("maxEnvelopeBytes").GetInt32());
            var types = json.RootElement.GetProperty("events").EnumerateArray()
                .Select(item => item.GetProperty("type").GetString()!)
                .ToHashSet(StringComparer.Ordinal);
            Assert.Equal(45, types.Count);
            Assert.Contains("run.waiting_for_approval", types);
            Assert.Contains("operation.created", types);
            Assert.DoesNotContain("integration.event.received", types);
            Assert.DoesNotContain("notification.requested", types);
        }

        // Create subscription with idempotency and inspect ETag.
        var createBody = new
        {
            name = "Order hook",
            projectId,
            targetUrl = "https://93.184.216.34/hook",
            eventTypes = new[] { "run.succeeded", "operation.created" },
            schemaVersion = 1,
        };
        string subscriptionId;
        string subscriptionEtag;
        using (var create = await SendAsync(
                   client, HttpMethod.Post, "/api/webhooks/subscriptions",
                   createBody, "sub-create-1"))
        {
            Assert.Equal(HttpStatusCode.Created, create.StatusCode);
            subscriptionEtag = create.Headers.ETag?.Tag ?? string.Empty;
            Assert.False(string.IsNullOrWhiteSpace(subscriptionEtag));
            using var json = JsonDocument.Parse(await create.Content.ReadAsStringAsync());
            subscriptionId = json.RootElement.GetProperty("subscriptionId").GetString()!;
            Assert.Equal("Order hook", json.RootElement.GetProperty("name").GetString());
            Assert.Equal(projectId, json.RootElement.GetProperty("projectId").GetString());
            Assert.Equal("active", json.RootElement.GetProperty("status").GetString());
            Assert.Equal(1, json.RootElement.GetProperty("version").GetInt32());
            Assert.False(json.RootElement.TryGetProperty("secretReference", out _));
            Assert.Equal(JsonValueKind.Null, json.RootElement.GetProperty("secretUpdatedAt").ValueKind);
            Assert.Equal(
                "vault://webhooks/subscriptions/org_local/" + subscriptionId,
                StoryForge.Webhooks.WebhookSecretReferences.ForSubscription(
                    LocalOrg, subscriptionId));
        }

        // Replay returns the stored response without a second row.
        using (var replay = await SendAsync(
                   client, HttpMethod.Post, "/api/webhooks/subscriptions",
                   createBody, "sub-create-1"))
        {
            Assert.Equal(HttpStatusCode.Created, replay.StatusCode);
            Assert.Equal("true", replay.Headers.GetValues("Idempotency-Replayed").Single());
            using var json = JsonDocument.Parse(await replay.Content.ReadAsStringAsync());
            Assert.Equal(subscriptionId, json.RootElement.GetProperty("subscriptionId").GetString());
        }

        using (var conflict = await SendAsync(
                   client, HttpMethod.Post, "/api/webhooks/subscriptions",
                   new
                   {
                       name = "Different hook",
                       targetUrl = "https://93.184.216.34/other",
                       eventTypes = new[] { "run.failed" },
                   },
                   "sub-create-1"))
        {
            Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
            using var json = JsonDocument.Parse(await conflict.Content.ReadAsStringAsync());
            Assert.Equal("webhooks.idempotency-conflict", json.RootElement.GetProperty("code").GetString());
        }

        // Validation: private destination, unknown event, bad schema, unknown field.
        foreach (var invalidBody in new object[]
                 {
                     new { name = "Private", targetUrl = "https://127.0.0.1/hook", eventTypes = new[] { "run.failed" } },
                     new { name = "Unknown event", targetUrl = "https://93.184.216.34/hook", eventTypes = new[] { "run.unknown" } },
                     new { name = "Duplicate event", targetUrl = "https://93.184.216.34/hook", eventTypes = new[] { "run.failed", "run.failed" } },
                     new { name = "Bad schema", targetUrl = "https://93.184.216.34/hook", eventTypes = new[] { "run.failed" }, schemaVersion = 2 },
                     new { name = "Missing project", projectId = "project_missing", targetUrl = "https://93.184.216.34/hook", eventTypes = new[] { "run.failed" } },
                     new { name = "Extra", targetUrl = "https://93.184.216.34/hook", eventTypes = new[] { "run.failed" }, extra = true },
                 })
        {
            using var response = await SendAsync(
                client, HttpMethod.Post, "/api/webhooks/subscriptions",
                invalidBody, "sub-invalid-" + Guid.NewGuid().ToString("N"));
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }

        // Duplicate name is a conflict.
        using (var duplicate = await SendAsync(
                   client, HttpMethod.Post, "/api/webhooks/subscriptions",
                   new
                   {
                       name = "order hook",
                       targetUrl = "https://93.184.216.34/hook",
                       eventTypes = new[] { "run.failed" },
                   },
                   "sub-create-dup"))
        {
            Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        }

        // PATCH updates and disables; stale If-Match fails; projectId is immutable.
        using (var patch = await SendAsync(
                   client, HttpMethod.Patch,
                   $"/api/webhooks/subscriptions/{subscriptionId}",
                   new { name = "Order hook renamed", status = "disabled" },
                   "sub-patch-1",
                   subscriptionEtag))
        {
            Assert.Equal(HttpStatusCode.OK, patch.StatusCode);
            subscriptionEtag = patch.Headers.ETag?.Tag ?? string.Empty;
            using var json = JsonDocument.Parse(await patch.Content.ReadAsStringAsync());
            Assert.Equal("Order hook renamed", json.RootElement.GetProperty("name").GetString());
            Assert.Equal("disabled", json.RootElement.GetProperty("status").GetString());
            Assert.Equal(2, json.RootElement.GetProperty("version").GetInt32());
        }

        using (var stale = await SendAsync(
                   client, HttpMethod.Patch,
                   $"/api/webhooks/subscriptions/{subscriptionId}",
                   new { name = "Stale" },
                   "sub-patch-stale",
                   "\"wrong-etag\""))
        {
            Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
        }

        using (var immutable = await SendAsync(
                   client, HttpMethod.Patch,
                   $"/api/webhooks/subscriptions/{subscriptionId}",
                   new { projectId = "project_other" },
                   "sub-patch-project"))
        {
            Assert.Equal(HttpStatusCode.BadRequest, immutable.StatusCode);
        }

        using (var get = await client.GetAsync(
                   $"/api/webhooks/subscriptions/{subscriptionId}"))
        {
            Assert.Equal(HttpStatusCode.OK, get.StatusCode);
            Assert.Equal(subscriptionEtag, get.Headers.ETag?.Tag);
        }

        using (var list = await client.GetAsync("/api/webhooks/subscriptions"))
        {
            Assert.Equal(HttpStatusCode.OK, list.StatusCode);
            using var json = JsonDocument.Parse(await list.Content.ReadAsStringAsync());
            Assert.Equal(1, json.RootElement.GetProperty("count").GetInt32());
        }

        using (var overview = await client.GetAsync("/api/webhooks"))
        {
            using var json = JsonDocument.Parse(await overview.Content.ReadAsStringAsync());
            Assert.Equal(1, json.RootElement.GetProperty("subscriptions").GetProperty("disabled").GetInt32());
            Assert.Equal(1, json.RootElement.GetProperty("subscriptions").GetProperty("total").GetInt32());
        }

        // Secret status before set is false; runtime unavailable fails closed.
        using (var status = await client.GetAsync(
                   $"/api/webhooks/subscriptions/{subscriptionId}/secret"))
        {
            Assert.Equal(HttpStatusCode.OK, status.StatusCode);
            using var json = JsonDocument.Parse(await status.Content.ReadAsStringAsync());
            Assert.False(json.RootElement.GetProperty("secretSet").GetBoolean());
        }

        vaultStore.Unavailable = true;
        using (var unavailable = await client.GetAsync(
                   $"/api/webhooks/subscriptions/{subscriptionId}/secret"))
        {
            Assert.Equal(HttpStatusCode.ServiceUnavailable, unavailable.StatusCode);
            using var json = JsonDocument.Parse(await unavailable.Content.ReadAsStringAsync());
            Assert.Equal("webhooks.vault-unavailable", json.RootElement.GetProperty("code").GetString());
        }

        vaultStore.Unavailable = false;

        // Set, rotate and inspect secret through the vault only.
        using (var setSecret = await SendAsync(
                   client, HttpMethod.Put,
                   $"/api/webhooks/subscriptions/{subscriptionId}/secret",
                   new { secret = FirstSecret },
                   "sub-secret-1",
                   subscriptionEtag))
        {
            Assert.Equal(HttpStatusCode.OK, setSecret.StatusCode);
            var text = await setSecret.Content.ReadAsStringAsync();
            Assert.DoesNotContain(FirstSecret, text, StringComparison.Ordinal);
            subscriptionEtag = setSecret.Headers.ETag?.Tag ?? string.Empty;
            using var json = JsonDocument.Parse(text);
            Assert.True(json.RootElement.GetProperty("secretSet").GetBoolean());
            Assert.Equal(
                JsonValueKind.String,
                json.RootElement.GetProperty("secretUpdatedAt").ValueKind);
        }

        Assert.Equal(
            FirstSecret,
            vaultStore.Secrets[$"subscriptions/{LocalOrg}/{subscriptionId}"]);

        using (var status = await client.GetAsync(
                   $"/api/webhooks/subscriptions/{subscriptionId}/secret"))
        {
            var text = await status.Content.ReadAsStringAsync();
            Assert.DoesNotContain(FirstSecret, text, StringComparison.Ordinal);
            using var json = JsonDocument.Parse(text);
            Assert.True(json.RootElement.GetProperty("secretSet").GetBoolean());
        }

        using (var rotate = await SendAsync(
                   client, HttpMethod.Put,
                   $"/api/webhooks/subscriptions/{subscriptionId}/secret",
                   new { secret = SecondSecret },
                   "sub-secret-2"))
        {
            Assert.Equal(HttpStatusCode.OK, rotate.StatusCode);
            Assert.DoesNotContain(SecondSecret, await rotate.Content.ReadAsStringAsync());
        }

        Assert.Equal(
            SecondSecret,
            vaultStore.Secrets[$"subscriptions/{LocalOrg}/{subscriptionId}"]);

        // Inbound endpoint requires active project, published workflow, active
        // service identity with workflow.execute and a declared-input mapping.
        var endpointBody = new
        {
            name = "Order trigger",
            projectId,
            workflowId = "freelancer-onboarding-kit",
            workflowVersion = "1.0.0",
            serviceIdentityId,
            inputMapping = new
            {
                inputs = new Dictionary<string, object>
                {
                    ["brief"] = new { from = "body", path = "/brief" },
                },
            },
            maxBodyBytes = 4096,
            rateLimitPerMinute = 10,
            replayWindowSeconds = 120,
        };
        string endpointId;
        string endpointEtag;
        using (var createEndpoint = await SendAsync(
                   client, HttpMethod.Post, "/api/webhooks/inbound-endpoints",
                   endpointBody, "ep-create-1"))
        {
            Assert.Equal(HttpStatusCode.Created, createEndpoint.StatusCode);
            endpointEtag = createEndpoint.Headers.ETag?.Tag ?? string.Empty;
            using var json = JsonDocument.Parse(await createEndpoint.Content.ReadAsStringAsync());
            endpointId = json.RootElement.GetProperty("endpointId").GetString()!;
            Assert.Equal("1.0.0", json.RootElement.GetProperty("workflowVersion").GetString());
            Assert.Equal(4096, json.RootElement.GetProperty("maxBodyBytes").GetInt32());
            Assert.Equal(
                "/brief",
                json.RootElement.GetProperty("inputMapping")
                    .GetProperty("inputs").GetProperty("brief")
                    .GetProperty("path").GetString());
            Assert.Equal(JsonValueKind.Null, json.RootElement.GetProperty("secretUpdatedAt").ValueKind);
        }

        foreach (var badEndpoint in new object[]
                 {
                     new { name = "Missing required", projectId, workflowId = "freelancer-onboarding-kit", workflowVersion = "1.0.0", serviceIdentityId, inputMapping = new { inputs = new Dictionary<string, object>() } },
                     new { name = "Undeclared input", projectId, workflowId = "freelancer-onboarding-kit", workflowVersion = "1.0.0", serviceIdentityId, inputMapping = new { inputs = new Dictionary<string, object> { ["brief"] = new { from = "body", path = "/brief" }, ["unknown"] = new { from = "body", path = "/x" } } } },
                     new { name = "Bad pointer", projectId, workflowId = "freelancer-onboarding-kit", workflowVersion = "1.0.0", serviceIdentityId, inputMapping = new { inputs = new Dictionary<string, object> { ["brief"] = new { from = "body", path = "brief" } } } },
                     new { name = "Unknown workflow", projectId, workflowId = "missing-workflow", workflowVersion = "1.0.0", serviceIdentityId, inputMapping = new { inputs = new Dictionary<string, object> { ["brief"] = new { from = "body", path = "/brief" } } } },
                     new { name = "Draft version", projectId, workflowId = "freelancer-onboarding-kit", workflowVersion = "9.9.9", serviceIdentityId, inputMapping = new { inputs = new Dictionary<string, object> { ["brief"] = new { from = "body", path = "/brief" } } } },
                     new { name = "Bad bounds", projectId, workflowId = "freelancer-onboarding-kit", workflowVersion = "1.0.0", serviceIdentityId, inputMapping = new { inputs = new Dictionary<string, object> { ["brief"] = new { from = "body", path = "/brief" } } }, maxBodyBytes = 10 },
                 })
        {
            using var response = await SendAsync(
                client, HttpMethod.Post, "/api/webhooks/inbound-endpoints",
                badEndpoint, "ep-bad-" + Guid.NewGuid().ToString("N"));
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }

        using (var patchEndpoint = await SendAsync(
                   client, HttpMethod.Patch,
                   $"/api/webhooks/inbound-endpoints/{endpointId}",
                   new { name = "Order trigger renamed", status = "disabled" },
                   "ep-patch-1",
                   endpointEtag))
        {
            Assert.Equal(HttpStatusCode.OK, patchEndpoint.StatusCode);
            endpointEtag = patchEndpoint.Headers.ETag?.Tag ?? string.Empty;
            using var json = JsonDocument.Parse(await patchEndpoint.Content.ReadAsStringAsync());
            Assert.Equal("disabled", json.RootElement.GetProperty("status").GetString());
            Assert.Equal(2, json.RootElement.GetProperty("version").GetInt32());
        }

        using (var endpointSecret = await SendAsync(
                   client, HttpMethod.Put,
                   $"/api/webhooks/inbound-endpoints/{endpointId}/secret",
                   new { secret = InboundSecret },
                   "ep-secret-1"))
        {
            Assert.Equal(HttpStatusCode.OK, endpointSecret.StatusCode);
            endpointEtag = endpointSecret.Headers.ETag?.Tag ?? endpointEtag;
            var text = await endpointSecret.Content.ReadAsStringAsync();
            Assert.DoesNotContain(InboundSecret, text, StringComparison.Ordinal);
            Assert.True(JsonDocument.Parse(text).RootElement.GetProperty("secretSet").GetBoolean());
        }

        Assert.Equal(
            InboundSecret,
            vaultStore.Secrets[$"inbound/{LocalOrg}/{endpointId}"]);

        using (var removeEndpointSecret = await SendAsync(
                   client, HttpMethod.Delete,
                   $"/api/webhooks/inbound-endpoints/{endpointId}/secret",
                   body: null, "ep-secret-2", endpointEtag))
        {
            Assert.Equal(HttpStatusCode.OK, removeEndpointSecret.StatusCode);
            using var json = JsonDocument.Parse(
                await removeEndpointSecret.Content.ReadAsStringAsync());
            Assert.False(json.RootElement.GetProperty("secretSet").GetBoolean());
        }

        Assert.False(vaultStore.Secrets.ContainsKey($"inbound/{LocalOrg}/{endpointId}"));
        using (var refreshedEndpoint = await client.GetAsync(
                   $"/api/webhooks/inbound-endpoints/{endpointId}"))
        {
            endpointEtag = refreshedEndpoint.Headers.ETag?.Tag ?? string.Empty;
        }

        using (var deleteEndpoint = await SendAsync(
                   client, HttpMethod.Delete,
                   $"/api/webhooks/inbound-endpoints/{endpointId}",
                   body: null, "ep-delete-1", endpointEtag))
        {
            Assert.Equal(HttpStatusCode.NoContent, deleteEndpoint.StatusCode);
        }

        Assert.Equal(
            HttpStatusCode.NotFound,
            (await client.GetAsync($"/api/webhooks/inbound-endpoints/{endpointId}")).StatusCode);

        // Deleting a subscription removes its vault entry before soft delete;
        // an unavailable vault leaves the record in place.
        using (var getSub = await client.GetAsync(
                   $"/api/webhooks/subscriptions/{subscriptionId}"))
        {
            subscriptionEtag = getSub.Headers.ETag?.Tag ?? string.Empty;
        }

        vaultStore.Unavailable = true;
        using (var unavailableDelete = await SendAsync(
                   client, HttpMethod.Delete,
                   $"/api/webhooks/subscriptions/{subscriptionId}",
                   body: null, "sub-delete-1", subscriptionEtag))
        {
            Assert.Equal(HttpStatusCode.ServiceUnavailable, unavailableDelete.StatusCode);
        }

        Assert.Equal(
            HttpStatusCode.OK,
            (await client.GetAsync($"/api/webhooks/subscriptions/{subscriptionId}")).StatusCode);

        vaultStore.Unavailable = false;
        using (var removeSubSecret = await SendAsync(
                   client, HttpMethod.Delete,
                   $"/api/webhooks/subscriptions/{subscriptionId}/secret",
                   body: null, "sub-secret-delete", subscriptionEtag))
        {
            Assert.Equal(HttpStatusCode.OK, removeSubSecret.StatusCode);
            using var json = JsonDocument.Parse(
                await removeSubSecret.Content.ReadAsStringAsync());
            Assert.False(json.RootElement.GetProperty("secretSet").GetBoolean());
        }

        Assert.False(vaultStore.Secrets.ContainsKey(
            $"subscriptions/{LocalOrg}/{subscriptionId}"));

        using (var getSub = await client.GetAsync(
                   $"/api/webhooks/subscriptions/{subscriptionId}"))
        {
            subscriptionEtag = getSub.Headers.ETag?.Tag ?? string.Empty;
        }

        using (var deleted = await SendAsync(
                   client, HttpMethod.Delete,
                   $"/api/webhooks/subscriptions/{subscriptionId}",
                   body: null, "sub-delete-1", subscriptionEtag))
        {
            Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        }

        Assert.Equal(
            HttpStatusCode.NotFound,
            (await client.GetAsync($"/api/webhooks/subscriptions/{subscriptionId}")).StatusCode);

        // Audit trail carries safe webhook events and never any secret value.
        using (var audit = new SqliteConnection(
                   $"Data Source={Path.Combine(data.Path, "audit.db")}"))
        {
            audit.Open();
            using var command = audit.CreateCommand();
            command.CommandText = """
                SELECT event_type, category, target_type, target_id, metadata_json
                FROM audit_events
                WHERE event_type LIKE 'webhook.%'
                ORDER BY sequence;
                """;
            using var reader = command.ExecuteReader();
            var events = new List<(string Type, string Category, string Target, string Metadata)>();
            while (reader.Read())
            {
                events.Add((
                    reader.GetString(0),
                    reader.GetString(1),
                    reader.GetString(2),
                    reader.GetString(4)));
                Assert.DoesNotContain(FirstSecret, reader.GetString(4), StringComparison.Ordinal);
                Assert.DoesNotContain(SecondSecret, reader.GetString(4), StringComparison.Ordinal);
                Assert.DoesNotContain(InboundSecret, reader.GetString(4), StringComparison.Ordinal);
                Assert.DoesNotContain("\"name\":", reader.GetString(4), StringComparison.Ordinal);
            }

            Assert.Contains(events, item => item.Type == "webhook.subscription.created"
                && item.Category == "webhooks" && item.Target == "webhook_subscription");
            Assert.Contains(events, item => item.Type == "webhook.subscription.disabled"
                && item.Category == "webhooks");
            Assert.Contains(events, item => item.Type == "webhook.subscription.deleted"
                && item.Category == "webhooks");
            Assert.Contains(events, item => item.Type == "webhook.secret.updated"
                && item.Category == "credentials");
            Assert.Contains(events, item => item.Type == "webhook.endpoint.created"
                && item.Category == "webhooks");
            Assert.Contains(events, item => item.Type == "webhook.endpoint.disabled"
                && item.Category == "webhooks");
            Assert.Contains(events, item => item.Type == "webhook.endpoint.deleted"
                && item.Category == "webhooks");
            Assert.Contains(
                events,
                item => item.Metadata.Contains("\"action\":\"rotate\"", StringComparison.Ordinal));
            Assert.Contains(
                events,
                item => item.Metadata.Contains("\"action\":\"remove\"", StringComparison.Ordinal));
        }

        // Database and WAL never contain secret values.
        foreach (var file in Directory.EnumerateFiles(data.Path, "webhooks.db*"))
        {
            var bytes = File.ReadAllBytes(file);
            foreach (var secret in new[] { FirstSecret, SecondSecret, InboundSecret })
            {
                Assert.False(
                    bytes.AsSpan().IndexOf(Encoding.UTF8.GetBytes(secret)) >= 0,
                    $"{Path.GetFileName(file)} leaked a secret");
            }
        }
    }

    [Fact]
    public async Task Webhook_routes_require_idempotency_and_reject_cross_organization_ids()
    {
        using var data = new TempDirectory();
        await using var server = await new WebCommand().StartAsync(new WebCommandOptions
        {
            Host = "127.0.0.1",
            Port = 0,
            DataDirectory = data.Path,
            WorkflowsDirectory = RepositoryPath("workflows"),
            UiDirectory = Path.Combine(data.Path, "no-ui"),
            InferenceBaseAddress = new Uri("http://127.0.0.1:1"),
        });
        using var client = server.CreateClient();

        using (var missingKey = await client.PostAsJsonAsync(
                   "/api/webhooks/subscriptions",
                   new
                   {
                       name = "No key",
                       targetUrl = "https://93.184.216.34/hook",
                       eventTypes = new[] { "run.succeeded" },
                   }))
        {
            var missingKeyText = await missingKey.Content.ReadAsStringAsync();
            Assert.True(missingKey.StatusCode == HttpStatusCode.BadRequest, $"{missingKey.StatusCode}: {missingKeyText}");
            using var json = JsonDocument.Parse(missingKeyText);
            Assert.Equal("webhooks.idempotency-key-required", json.RootElement.GetProperty("code").GetString());
        }

        using (var patchMissing = await SendMinimalAsync(
                   client, HttpMethod.Patch,
                   "/api/webhooks/subscriptions/whs_missing"))
        {
            Assert.Equal(HttpStatusCode.BadRequest, patchMissing.StatusCode);
        }

        using (var unknown = await client.GetAsync("/api/webhooks/subscriptions/whs_missing"))
        {
            Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        }

        using (var unknownEndpoint = await client.GetAsync(
                   "/api/webhooks/inbound-endpoints/whe_missing/secret"))
        {
            Assert.Equal(HttpStatusCode.NotFound, unknownEndpoint.StatusCode);
        }
    }

    [Fact]
    public async Task Organization_removal_removes_webhook_secrets_and_rolls_back_when_vault_unavailable()
    {
        using var data = new TempDirectory();
        var vaultStore = new FakeWebhookVaultStore();
        using var runtimeClient = new HttpClient(
            new FakeWebhookVaultHandler(vaultStore, "runtime-admin-token"),
            disposeHandler: false);
        await using var server = await new WebCommand().StartAsync(new WebCommandOptions
        {
            Host = "127.0.0.1",
            Port = 0,
            DataDirectory = data.Path,
            WorkflowsDirectory = RepositoryPath("workflows"),
            UiDirectory = Path.Combine(data.Path, "no-ui"),
            InferenceBaseAddress = new Uri("http://127.0.0.1:1"),
            AdminBearerToken = "runtime-admin-token",
            RuntimeHttpClient = runtimeClient,
        });
        using var client = server.CreateClient();

        string organizationId;
        using (var createdOrg = await client.PostAsJsonAsync(
                   "/api/organizations",
                   new { name = "Webhook secondary org" }))
        {
            Assert.Equal(HttpStatusCode.Created, createdOrg.StatusCode);
            using var json = JsonDocument.Parse(await createdOrg.Content.ReadAsStringAsync());
            organizationId = json.RootElement.GetProperty("organizationId").GetString()!;
        }

        string subscriptionId;
        using (var create = await SendAsync(
                   client, HttpMethod.Post, "/api/webhooks/subscriptions",
                   new
                   {
                       name = "Secondary org hook",
                       targetUrl = "https://93.184.216.34/hook",
                       eventTypes = new[] { "run.succeeded" },
                   },
                   "org-remove-sub-create"))
        {
            Assert.Equal(HttpStatusCode.Created, create.StatusCode);
            using var json = JsonDocument.Parse(await create.Content.ReadAsStringAsync());
            subscriptionId = json.RootElement.GetProperty("subscriptionId").GetString()!;
        }

        using (var setSecret = await SendAsync(
                   client, HttpMethod.Put,
                   $"/api/webhooks/subscriptions/{subscriptionId}/secret",
                   new { secret = FirstSecret },
                   "org-remove-secret-set"))
        {
            Assert.Equal(HttpStatusCode.OK, setSecret.StatusCode);
        }

        var vaultKey = $"subscriptions/{organizationId}/{subscriptionId}";
        Assert.Equal(FirstSecret, vaultStore.Secrets[vaultKey]);

        vaultStore.Unavailable = true;
        using (var failedRemove = await client.PostAsync(
                   $"/api/organizations/{organizationId}/remove",
                   content: null))
        {
            Assert.Equal(HttpStatusCode.ServiceUnavailable, failedRemove.StatusCode);
        }

        Assert.Equal(FirstSecret, vaultStore.Secrets[vaultKey]);
        Assert.Equal(
            HttpStatusCode.OK,
            (await client.GetAsync($"/api/webhooks/subscriptions/{subscriptionId}")).StatusCode);

        vaultStore.Unavailable = false;
        using (var removed = await client.PostAsync(
                   $"/api/organizations/{organizationId}/remove",
                   content: null))
        {
            Assert.Equal(HttpStatusCode.OK, removed.StatusCode);
        }

        Assert.False(vaultStore.Secrets.ContainsKey(vaultKey));
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await client.GetAsync($"/api/webhooks/subscriptions/{subscriptionId}")).StatusCode);
    }

    [Fact]
    public async Task Network_mode_webhooks_are_human_only_and_cross_organization_ids_hide()
    {
        using var data = new TempDirectory();
        await SetupOwnerAsync(data.Path);
        await using var server = await StartNetworkAsync(data.Path);
        using var owner = Client(server);
        var (_, csrf) = await LoginAsync(owner, "owner", "correct horse battery");

        string serviceToken;
        using (var identity = await SendNetworkAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/organizations/{OrganizationIds.LocalOrganization}/service-identities",
                   new
                   {
                       name = "Webhook administrator service",
                       roles = new[] { RbacRoles.Administrator },
                       scopes = new[] { "read", "run" },
                   },
                   csrf))
        {
            Assert.Equal(HttpStatusCode.Created, identity.StatusCode);
            using var json = JsonDocument.Parse(await identity.Content.ReadAsStringAsync());
            serviceToken = json.RootElement.GetProperty("token").GetString()!;
        }

        using var service = Client(server);
        service.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", serviceToken);
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await service.GetAsync("/api/webhooks")).StatusCode);
        using (var serviceCreate = await SendAsync(
                   service,
                   HttpMethod.Post,
                   "/api/webhooks/subscriptions",
                   new
                   {
                       name = "Service hook",
                       targetUrl = "https://93.184.216.34/hook",
                       eventTypes = new[] { "run.succeeded" },
                   },
                   "service-webhook-create"))
        {
            Assert.Equal(HttpStatusCode.Forbidden, serviceCreate.StatusCode);
        }

        using (var viewerCreate = await SendNetworkAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/organizations/{OrganizationIds.LocalOrganization}/users",
                   new
                   {
                       displayName = "Webhook viewer",
                       loginName = "webhookviewer",
                       password = "webhook-viewer-pass-12345",
                       roles = new[] { RbacRoles.Viewer },
                   },
                   csrf))
        {
            Assert.Equal(HttpStatusCode.Created, viewerCreate.StatusCode);
        }

        using var viewer = Client(server);
        await LoginAsync(viewer, "webhookviewer", "webhook-viewer-pass-12345");
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await viewer.GetAsync("/api/webhooks")).StatusCode);

        string otherOrganizationId;
        using (var createdOrg = await SendNetworkAsync(
                   owner,
                   HttpMethod.Post,
                   "/api/organizations",
                   new { name = "Other webhook organization" },
                   csrf))
        {
            Assert.Equal(HttpStatusCode.Created, createdOrg.StatusCode);
            using var json = JsonDocument.Parse(await createdOrg.Content.ReadAsStringAsync());
            otherOrganizationId = json.RootElement.GetProperty("organizationId").GetString()!;
        }

        string otherSubscriptionId;
        using (var created = await SendNetworkAsync(
                   owner,
                   HttpMethod.Post,
                   "/api/webhooks/subscriptions",
                   new
                   {
                       name = "Other org hook",
                       targetUrl = "https://93.184.216.34/hook",
                       eventTypes = new[] { "run.succeeded" },
                   },
                   csrf,
                   "network-org2-sub"))
        {
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            using var json = JsonDocument.Parse(await created.Content.ReadAsStringAsync());
            otherSubscriptionId = json.RootElement.GetProperty("subscriptionId").GetString()!;
        }

        using (var active = await SendNetworkAsync(
                   owner,
                   HttpMethod.Put,
                   "/api/organizations/active",
                   new { organizationId = OrganizationIds.LocalOrganization },
                   csrf))
        {
            Assert.Equal(HttpStatusCode.OK, active.StatusCode);
        }

        Assert.Equal(
            HttpStatusCode.NotFound,
            (await owner.GetAsync($"/api/webhooks/subscriptions/{otherSubscriptionId}")).StatusCode);
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await owner.GetAsync(
                $"/api/webhooks/subscriptions/{otherSubscriptionId}/secret")).StatusCode);
        using (var list = await owner.GetAsync("/api/webhooks/subscriptions"))
        {
            Assert.Equal(HttpStatusCode.OK, list.StatusCode);
            using var json = JsonDocument.Parse(await list.Content.ReadAsStringAsync());
            Assert.Equal(0, json.RootElement.GetProperty("count").GetInt32());
        }

        using (var active = await SendNetworkAsync(
                   owner,
                   HttpMethod.Put,
                   "/api/organizations/active",
                   new { organizationId = otherOrganizationId },
                   csrf))
        {
            Assert.Equal(HttpStatusCode.OK, active.StatusCode);
        }

        Assert.Equal(
            HttpStatusCode.OK,
            (await owner.GetAsync($"/api/webhooks/subscriptions/{otherSubscriptionId}")).StatusCode);
    }

    [Fact]
    public async Task Delivery_routes_are_human_only_and_hide_other_organization_ids()
    {
        using var data = new TempDirectory();
        await SetupOwnerAsync(data.Path);
        var now = DateTimeOffset.UtcNow;
        var store = PersistenceTestSupport.CreateWebhookStore(Path.Combine(data.Path, "webhooks.db"));
        const string orgId = OrganizationIds.LocalOrganization;
        const string subId = "whs_scope";
        store.CreateSubscription(new WebhookSubscriptionRecord(
            orgId,
            subId,
            "Scope hook",
            null,
            "https://93.184.216.34/hook",
            ["run.failed", "run.succeeded"],
            1,
            WebhookSecretReferences.ForSubscription(orgId, subId),
            WebhookSubscriptionStatuses.Active,
            1,
            null,
            now,
            now,
            null));

        (string DeliveryId, string? ExceptionId) Seed(
            string eventType, long sequence, bool unknown)
        {
            using var payload = JsonDocument.Parse(JsonSerializer.Serialize(new
            {
                runSequence = sequence,
                status = eventType == "run.failed" ? "failed" : "succeeded",
            }));
            var eventId = WebhookIds.NewEventId();
            var built = WebhookEnvelope.Build(
                eventId, eventType, now, orgId, null, "run", $"run_scope_{sequence}",
                null, payload.RootElement);
            Assert.True(built.Success);
            var captured = store.CaptureEvent(
                new WebhookEventRecord(
                    eventId,
                    orgId,
                    null,
                    eventType,
                    WebhookLimits.SchemaVersion,
                    $"run:run_scope:{sequence}",
                    "run",
                    $"run_scope_{sequence}",
                    built.PayloadJson!,
                    now,
                    now,
                    WebhookRetention.ExpiryFrom(now, 30)),
                now,
                30);
            var delivery = captured.Deliveries.Single();
            var claim = store.ClaimDueDeliveries(
                    "seed-worker", now.AddSeconds(60), now)
                .Single(item => item.DeliveryId == delivery.DeliveryId);
            if (unknown)
            {
                var result = store.MarkDeliveryUnknown(
                    orgId, claim.DeliveryId, "seed-worker", 1, "delivery.timeout",
                    "The delivery attempt timed out after the request was sent.",
                    null, now.AddSeconds(1))!;
                return (claim.DeliveryId, result.Exception.ExceptionId);
            }

            Assert.True(store.FailDelivery(
                orgId, claim.DeliveryId, "seed-worker", 5, "response.failed",
                "The receiver returned a non-success HTTP status.", 400,
                now.AddSeconds(1)));
            return (claim.DeliveryId, null);
        }

        var (failedId, _) = Seed("run.failed", 1, unknown: false);
        var (unknownId, exceptionId) = Seed("run.succeeded", 2, unknown: true);
        Assert.NotNull(exceptionId);

        await using var server = await StartNetworkAsync(data.Path);
        using var owner = Client(server);
        var (_, csrf) = await LoginAsync(owner, "owner", "correct horse battery");

        using var anonymous = Client(server);
        Assert.Equal(
            HttpStatusCode.Unauthorized,
            (await anonymous.GetAsync("/api/webhooks/deliveries")).StatusCode);
        Assert.Equal(
            HttpStatusCode.Unauthorized,
            (await anonymous.GetAsync($"/api/webhooks/deliveries/{unknownId}")).StatusCode);

        using (var identity = await SendNetworkAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/organizations/{orgId}/service-identities",
                   new
                   {
                       name = "Webhook delivery reader service",
                       roles = new[] { RbacRoles.Administrator },
                       scopes = new[] { "read", "run" },
                   },
                   csrf))
        {
            Assert.Equal(HttpStatusCode.Created, identity.StatusCode);
            using var json = JsonDocument.Parse(await identity.Content.ReadAsStringAsync());
            var token = json.RootElement.GetProperty("token").GetString()!;
            using var service = Client(server);
            service.DefaultRequestHeaders.Authorization =
                new AuthenticationHeaderValue("Bearer", token);
            Assert.Equal(
                HttpStatusCode.Forbidden,
                (await service.GetAsync("/api/webhooks/deliveries")).StatusCode);
            Assert.Equal(
                HttpStatusCode.Forbidden,
                (await service.GetAsync($"/api/webhooks/deliveries/{unknownId}")).StatusCode);
            using (var serviceRetry = await SendAsync(
                       service,
                       HttpMethod.Post,
                       $"/api/webhooks/deliveries/{failedId}/retry",
                       body: null,
                       idempotencyKey: "service-retry-1"))
            {
                Assert.Equal(HttpStatusCode.Forbidden, serviceRetry.StatusCode);
            }

            using (var serviceResolve = await SendAsync(
                       service,
                       HttpMethod.Post,
                       $"/api/webhooks/delivery-exceptions/{exceptionId}/resolve",
                       new { note = "Service attempt." },
                       idempotencyKey: "service-resolve-1"))
            {
                Assert.Equal(HttpStatusCode.Forbidden, serviceResolve.StatusCode);
            }
        }

        string otherOrganizationId;
        using (var createdOrg = await SendNetworkAsync(
                   owner,
                   HttpMethod.Post,
                   "/api/organizations",
                   new { name = "Other delivery organization" },
                   csrf))
        {
            Assert.Equal(HttpStatusCode.Created, createdOrg.StatusCode);
            using var json = JsonDocument.Parse(await createdOrg.Content.ReadAsStringAsync());
            otherOrganizationId = json.RootElement.GetProperty("organizationId").GetString()!;
        }

        using (var active = await SendNetworkAsync(
                   owner,
                   HttpMethod.Put,
                   "/api/organizations/active",
                   new { organizationId = otherOrganizationId },
                   csrf))
        {
            Assert.Equal(HttpStatusCode.OK, active.StatusCode);
        }

        using (var list = await owner.GetAsync("/api/webhooks/deliveries"))
        {
            Assert.Equal(HttpStatusCode.OK, list.StatusCode);
            using var json = JsonDocument.Parse(await list.Content.ReadAsStringAsync());
            Assert.Empty(json.RootElement.GetProperty("items").EnumerateArray());
        }

        Assert.Equal(
            HttpStatusCode.NotFound,
            (await owner.GetAsync($"/api/webhooks/deliveries/{failedId}")).StatusCode);
        using (var crossRetry = await SendNetworkAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/webhooks/deliveries/{failedId}/retry",
                   null,
                   csrf,
                   "cross-retry-1"))
        {
            Assert.Equal(HttpStatusCode.NotFound, crossRetry.StatusCode);
        }

        using (var crossResolve = await SendNetworkAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/webhooks/delivery-exceptions/{exceptionId}/resolve",
                   new { note = "Cross-org attempt." },
                   csrf,
                   "cross-resolve-1"))
        {
            Assert.Equal(HttpStatusCode.NotFound, crossResolve.StatusCode);
        }
    }

    private static async Task<HttpResponseMessage> SendMinimalAsync(
        HttpClient client,
        HttpMethod method,
        string path)
    {
        using var request = new HttpRequestMessage(method, path);
        return await client.SendAsync(request);
    }

    private static async Task<HttpResponseMessage> SendAsync(
        HttpClient client,
        HttpMethod method,
        string path,
        object? body,
        string? idempotencyKey,
        string? ifMatch = null)
    {
        using var request = new HttpRequestMessage(method, path);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        if (idempotencyKey is not null)
        {
            request.Headers.Add("Idempotency-Key", idempotencyKey);
        }

        if (ifMatch is not null)
        {
            request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        }

        return await client.SendAsync(request);
    }

    private static string RepositoryPath(string relative)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null
            && !File.Exists(Path.Combine(directory.FullName, "AGENTS.md")))
        {
            directory = directory.Parent;
        }

        return Path.Combine(
            directory?.FullName
                ?? throw new InvalidOperationException("Repository root was not found."),
            relative);
    }

    private sealed class FakeWebhookVaultStore
    {
        public ConcurrentDictionary<string, string> Secrets { get; } =
            new(StringComparer.Ordinal);

        public ConcurrentQueue<string> Requests { get; } = new();

        public volatile bool Unavailable;
    }

    private sealed class FakeWebhookVaultHandler : HttpMessageHandler
    {
        private const string Prefix = "/v1/admin/webhooks/";
        private readonly FakeWebhookVaultStore _store;
        private readonly string _bearerToken;

        public FakeWebhookVaultHandler(FakeWebhookVaultStore store, string bearerToken)
        {
            _store = store;
            _bearerToken = bearerToken;
        }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            if (request.Headers.Authorization?.Scheme != "Bearer"
                || request.Headers.Authorization?.Parameter != _bearerToken)
            {
                return Json(HttpStatusCode.Forbidden, new
                {
                    error = new { code = "forbidden", message = "Admin scope required" },
                });
            }

            if (_store.Unavailable)
            {
                return Json(HttpStatusCode.ServiceUnavailable, new
                {
                    error = new
                    {
                        code = "secret_vault_unavailable",
                        message = "The credential vault is not available",
                    },
                });
            }

            var path = request.RequestUri?.AbsolutePath ?? string.Empty;
            if (!path.StartsWith(Prefix, StringComparison.Ordinal))
            {
                return Json(HttpStatusCode.NotFound, new { error = new { message = "not found" } });
            }

            var parts = path[Prefix.Length..].Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length is not (4 or 5)
                || parts[3] != "secret"
                || (parts.Length == 5 && parts[4] != "resolve"))
            {
                return Json(HttpStatusCode.NotFound, new { error = new { message = "not found" } });
            }

            var kind = parts[0];
            var key = $"{kind}/{parts[1]}/{parts[2]}";
            var resolve = parts.Length == 5;
            _store.Requests.Enqueue(
                $"{request.Method.Method} {key}/secret{(resolve ? "/resolve" : string.Empty)}");

            if (resolve)
            {
                if (request.Method != HttpMethod.Post)
                {
                    return Json(HttpStatusCode.MethodNotAllowed, new { error = new { message = "method" } });
                }

                if (!_store.Secrets.TryGetValue(key, out var value))
                {
                    return Json(HttpStatusCode.NotFound, new
                    {
                        error = new { code = "webhook_secret_missing", message = "missing" },
                    });
                }

                return Json(HttpStatusCode.OK, new { secret = value });
            }

            if (request.Method == HttpMethod.Get)
            {
                return Json(HttpStatusCode.OK, new
                {
                    secret_set = _store.Secrets.ContainsKey(key),
                    removed = false,
                    restart_required = false,
                    warning = (string?)null,
                });
            }

            if (request.Method != HttpMethod.Put || request.Content is null)
            {
                return Json(HttpStatusCode.MethodNotAllowed, new { error = new { message = "method" } });
            }

            using var document = JsonDocument.Parse(
                await request.Content.ReadAsStringAsync(cancellationToken));
            if (!document.RootElement.TryGetProperty("secret", out var secretElement))
            {
                return Json(HttpStatusCode.UnprocessableEntity, new { error = new { message = "body" } });
            }

            var removed = false;
            if (secretElement.ValueKind == JsonValueKind.Null)
            {
                removed = _store.Secrets.TryRemove(key, out _);
            }
            else if (secretElement.ValueKind == JsonValueKind.String)
            {
                _store.Secrets[key] = secretElement.GetString()!;
            }
            else
            {
                return Json(HttpStatusCode.UnprocessableEntity, new { error = new { message = "body" } });
            }

            return Json(HttpStatusCode.OK, new
            {
                secret_set = _store.Secrets.ContainsKey(key),
                removed,
                restart_required = false,
                warning = (string?)null,
            });
        }

        private static HttpResponseMessage Json(HttpStatusCode status, object body) =>
            new(status)
            {
                Content = new StringContent(
                    JsonSerializer.Serialize(body),
                    Encoding.UTF8,
                    "application/json"),
            };
    }

    private static async Task SetupOwnerAsync(string data)
    {
        await using var local = await new WebCommand().StartAsync(new WebCommandOptions
        {
            Host = "127.0.0.1",
            Port = 0,
            DataDirectory = data,
            WorkflowsDirectory = RepositoryPath("workflows"),
            UiDirectory = Path.Combine(data, "no-ui"),
        });
        using var client = local.CreateClient();
        using var response = await client.PostAsJsonAsync(
            "/api/auth/setup",
            new
            {
                token = local.SetupToken,
                name = "owner",
                password = "correct horse battery",
            });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static Task<WebServerHandle> StartNetworkAsync(string data) =>
        new WebCommand().StartAsync(new WebCommandOptions
        {
            Host = "127.0.0.1",
            Port = 0,
            Mode = SecurityMode.Network,
            CreateCertificate = true,
            DataDirectory = data,
            WorkflowsDirectory = RepositoryPath("workflows"),
            UiDirectory = Path.Combine(data, "no-ui"),
            InferenceBaseAddress = new Uri("http://127.0.0.1:1"),
        });

    private static HttpClient Client(WebServerHandle server)
    {
        var handler = new HttpClientHandler
        {
            CookieContainer = new CookieContainer(),
            AllowAutoRedirect = true,
            ServerCertificateCustomValidationCallback = (_, certificate, _, _) =>
                certificate is not null
                && string.Equals(
                    TlsCertificate.Fingerprint(
                        new System.Security.Cryptography.X509Certificates.X509Certificate2(
                            certificate)),
                    server.Fingerprint,
                    StringComparison.Ordinal),
        };
        return new HttpClient(handler) { BaseAddress = server.BaseAddress };
    }

    private static async Task<(HttpResponseMessage Response, string Csrf)> LoginAsync(
        HttpClient client,
        string name,
        string password)
    {
        var response = await client.PostAsJsonAsync(
            "/api/auth/login",
            new { name, password });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var cookie = response.Headers
            .GetValues("Set-Cookie")
            .SelectMany(value => value.Split(','))
            .First(value => value.TrimStart().StartsWith(
                $"{SecurityService.CsrfCookie}=",
                StringComparison.Ordinal));
        var pair = cookie.TrimStart().Split(';')[0];
        return (response, pair[(pair.IndexOf('=') + 1)..]);
    }

    private static async Task<HttpResponseMessage> SendNetworkAsync(
        HttpClient client,
        HttpMethod method,
        string path,
        object? body,
        string csrf,
        string? idempotencyKey = null,
        string? ifMatch = null)
    {
        using var request = new HttpRequestMessage(method, path);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        request.Headers.Add("X-CSRF-Token", csrf);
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

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "storyforge-webhooks-api-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            SqliteConnection.ClearAllPools();
            try
            {
                Directory.Delete(Path, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}
