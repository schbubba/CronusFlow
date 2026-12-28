using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Https;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using StoryForge.App.Security;
using StoryForge.App.Web;
using StoryForge.Core.Webhooks;
using StoryForge.Webhooks;

namespace StoryForge.Tests;

/// <summary>
/// Host-level checks for the inbound webhook receiver: a live signed sender
/// through a local TLS reverse proxy, and the manual retry HTTP route while
/// audit is forced unavailable with transaction rollback.
/// </summary>
public sealed class WebhooksInboundHostTests
{
    private const string Org = "org_local";
    private const string RuntimeAdminToken = "runtime-admin-token";
    private const string WorkflowId = "freelancer-onboarding-kit";
    private const string WorkflowVersion = "1.0.0";
    private const string InboundSecret = "inbound-test-secret-value";
    private const string ValidBody =
        "{\"brief\":{\"productName\":\"Build a launch kit\",\"audience\":\"Freelancers\",\"tone\":\"Friendly\"}}";

    [Fact]
    public async Task Inbound_receiver_through_local_tls_reverse_proxy_accepts_live_signed_sender()
    {
        using var data = new TempDir();
        using var proxyData = new TempDir();
        await SetupOwnerAsync(data.Path);
        var vaultStore = new FakeVaultStore();
        using var runtimeClient = new HttpClient(
            new FakeVaultHandler(vaultStore, RuntimeAdminToken),
            disposeHandler: false);
        await using var server = await new WebCommand().StartAsync(new WebCommandOptions
        {
            Host = "127.0.0.1",
            Port = 0,
            Mode = SecurityMode.Network,
            CreateCertificate = true,
            DataDirectory = data.Path,
            WorkflowsDirectory = RepositoryPath("workflows"),
            UiDirectory = Path.Combine(data.Path, "no-ui"),
            InferenceBaseAddress = new Uri("http://127.0.0.1:1"),
            AdminBearerToken = RuntimeAdminToken,
            RuntimeHttpClient = runtimeClient,
            McpAutoStartBridge = false,
        });
        Assert.False(string.IsNullOrWhiteSpace(server.Fingerprint));
        var port = server.BaseAddress.Port;
        var (proxyCertificate, proxyFingerprint) =
            TlsCertificate.Create(proxyData.Path, "127.0.0.2");
        using (proxyCertificate)
        {
            await using var proxy = await LocalReverseProxy.StartAsync(
                IPAddress.Parse("127.0.0.2"),
                port,
                proxyCertificate,
                new Uri($"https://127.0.0.1:{port}"),
                server.Fingerprint!);
            using var owner = server.CreateClient();
            var csrf = await LoginOwnerAsync(owner);

            string projectId;
            using (var project = await SendNetworkAsync(
                       owner, HttpMethod.Post, "/api/projects",
                       new { name = "Proxy receiver project" }, csrf))
            {
                var text = await project.Content.ReadAsStringAsync();
                Assert.True(
                    project.StatusCode == HttpStatusCode.Created,
                    $"{project.StatusCode}: {text}");
                using var json = JsonDocument.Parse(text);
                projectId = json.RootElement.GetProperty("projectId").GetString()!;
            }

            string serviceIdentityId;
            using (var identity = await SendNetworkAsync(
                       owner, HttpMethod.Post,
                       $"/api/organizations/{Org}/service-identities",
                       new
                       {
                           name = "Proxy receiver service",
                           roles = new[] { "contributor" },
                           scopes = new[] { "run" },
                       },
                       csrf))
            {
                var text = await identity.Content.ReadAsStringAsync();
                Assert.True(
                    identity.StatusCode == HttpStatusCode.Created,
                    $"{identity.StatusCode}: {text}");
                using var json = JsonDocument.Parse(text);
                serviceIdentityId =
                    json.RootElement.GetProperty("serviceIdentityId").GetString()!;
            }

            using (var assign = await SendNetworkAsync(
                       owner, HttpMethod.Put,
                       $"/api/projects/{projectId}/service-identities/{serviceIdentityId}",
                       new { roles = new[] { "contributor" } },
                       csrf,
                       "proxy-assign-" + Guid.NewGuid().ToString("N")))
            {
                Assert.Equal(HttpStatusCode.OK, assign.StatusCode);
            }

            string endpointId;
            string endpointEtag;
            using (var create = await SendNetworkAsync(
                       owner, HttpMethod.Post, "/api/webhooks/inbound-endpoints",
                       new
                       {
                           name = "Proxy receiver endpoint",
                           projectId,
                           workflowId = WorkflowId,
                           workflowVersion = WorkflowVersion,
                           serviceIdentityId,
                           inputMapping = new
                           {
                               inputs = new Dictionary<string, object>
                               {
                                   ["brief"] = new { from = "body", path = "/brief" },
                               },
                           },
                           maxBodyBytes = 4096,
                           rateLimitPerMinute = 20,
                           replayWindowSeconds = 120,
                       },
                       csrf,
                       "proxy-endpoint-" + Guid.NewGuid().ToString("N")))
            {
                var text = await create.Content.ReadAsStringAsync();
                Assert.True(
                    create.StatusCode == HttpStatusCode.Created,
                    $"{create.StatusCode}: {text}");
                endpointEtag = create.Headers.ETag?.Tag ?? string.Empty;
                using var json = JsonDocument.Parse(text);
                endpointId = json.RootElement.GetProperty("endpointId").GetString()!;
            }

            vaultStore.Secrets[$"inbound/{Org}/{endpointId}"] = InboundSecret;

            using var senderHandler = new HttpClientHandler
            {
                ServerCertificateCustomValidationCallback = (_, presented, _, _) =>
                    presented is not null
                    && string.Equals(
                        TlsCertificate.Fingerprint(new X509Certificate2(presented)),
                        proxyFingerprint,
                        StringComparison.Ordinal),
            };
            using var sender = new HttpClient(senderHandler)
            {
                BaseAddress = proxy.BaseAddress,
            };

            var body = ValidBody;
            string acceptedReceiptId;
            string acceptedTriggerId;
            using (var accepted = await PostInboundAsync(
                       sender, endpointId, "evt_proxy_1", body, DateTimeOffset.UtcNow))
            {
                var text = await accepted.Content.ReadAsStringAsync();
                Assert.True(
                    accepted.StatusCode == HttpStatusCode.Accepted,
                    $"{accepted.StatusCode}: {text}");
                Assert.DoesNotContain("Build a launch kit", text, StringComparison.Ordinal);
                Assert.DoesNotContain(InboundSecret, text, StringComparison.Ordinal);
                using var json = JsonDocument.Parse(text);
                Assert.True(json.RootElement.GetProperty("accepted").GetBoolean());
                Assert.False(json.RootElement.GetProperty("duplicate").GetBoolean());
                acceptedReceiptId =
                    json.RootElement.GetProperty("receiptId").GetString()!;
                acceptedTriggerId =
                    json.RootElement.GetProperty("triggerId").GetString()!;
            }

            Assert.Equal(1, proxy.RequestCount);
            Assert.Equal($"127.0.0.2:{port}", proxy.LastHostHeader);

            using (var duplicate = await PostInboundAsync(
                       sender, endpointId, "evt_proxy_1", body, DateTimeOffset.UtcNow))
            {
                var text = await duplicate.Content.ReadAsStringAsync();
                Assert.Equal(HttpStatusCode.OK, duplicate.StatusCode);
                using var json = JsonDocument.Parse(text);
                Assert.True(json.RootElement.GetProperty("duplicate").GetBoolean());
                Assert.Equal(
                    acceptedReceiptId,
                    json.RootElement.GetProperty("receiptId").GetString());
                Assert.Equal(
                    acceptedTriggerId,
                    json.RootElement.GetProperty("triggerId").GetString());
            }

            Assert.Equal(2, proxy.RequestCount);

            using (var badSignature = await PostInboundAsync(
                       sender,
                       endpointId,
                       "evt_proxy_bad",
                       "{\"brief\":\"hello\"}",
                       DateTimeOffset.UtcNow,
                       signatureOverride: "sha256=deadbeef"))
            {
                var text = await badSignature.Content.ReadAsStringAsync();
                Assert.Equal(HttpStatusCode.Unauthorized, badSignature.StatusCode);
                Assert.Contains("signature.invalid", text, StringComparison.Ordinal);
                Assert.DoesNotContain("receiptId", text, StringComparison.Ordinal);
                Assert.DoesNotContain("triggerId", text, StringComparison.Ordinal);
            }

            Assert.Equal(3, proxy.RequestCount);

            string? runId = null;
            var deadline = DateTimeOffset.UtcNow.AddSeconds(15);
            while (DateTimeOffset.UtcNow < deadline)
            {
                using var triggers = await owner.GetAsync(
                    $"/api/webhooks/inbound-triggers?endpointId={endpointId}");
                var text = await triggers.Content.ReadAsStringAsync();
                Assert.Equal(HttpStatusCode.OK, triggers.StatusCode);
                using var json = JsonDocument.Parse(text);
                var item = json.RootElement.GetProperty("items").EnumerateArray()
                    .Single(entry =>
                        entry.GetProperty("triggerId").GetString() == acceptedTriggerId);
                var status = item.GetProperty("status").GetString();
                if (status == WebhookInboundTriggerStatuses.Succeeded)
                {
                    runId = item.GetProperty("runId").GetString();
                    Assert.Equal(
                        WebhookIds.InboundTriggerRequestKey(endpointId, "evt_proxy_1"),
                        item.GetProperty("requestKey").GetString());
                    break;
                }

                Assert.NotEqual(WebhookInboundTriggerStatuses.Failed, status);
                await Task.Delay(200);
            }

            Assert.NotNull(runId);
            using (var run = await owner.GetAsync($"/api/runs/{runId}"))
            {
                var text = await run.Content.ReadAsStringAsync();
                Assert.Equal(HttpStatusCode.OK, run.StatusCode);
                using var json = JsonDocument.Parse(text);
                Assert.Equal(
                    serviceIdentityId,
                    json.RootElement.GetProperty("executingServiceIdentityId").GetString());
            }

            using (var disable = await SendNetworkAsync(
                       owner, HttpMethod.Patch,
                       $"/api/webhooks/inbound-endpoints/{endpointId}",
                       new { status = "disabled" },
                       csrf,
                       "proxy-disable-" + Guid.NewGuid().ToString("N"),
                       endpointEtag))
            {
                var text = await disable.Content.ReadAsStringAsync();
                Assert.True(
                    disable.StatusCode == HttpStatusCode.OK,
                    $"{disable.StatusCode}: {text}");
            }

            using (var disabled = await PostInboundAsync(
                       sender,
                       endpointId,
                       "evt_proxy_disabled",
                       body,
                       DateTimeOffset.UtcNow))
            {
                var text = await disabled.Content.ReadAsStringAsync();
                Assert.Equal(HttpStatusCode.Forbidden, disabled.StatusCode);
                Assert.Contains("endpoint.disabled", text, StringComparison.Ordinal);
                Assert.DoesNotContain("receiptId", text, StringComparison.Ordinal);
                Assert.DoesNotContain("triggerId", text, StringComparison.Ordinal);
            }

            Assert.Equal(4, proxy.RequestCount);
            Assert.Equal($"127.0.0.2:{port}", proxy.LastHostHeader);
        }
    }

    [Fact]
    public async Task Inbound_retry_http_route_rolls_back_when_audit_is_forced_unavailable()
    {
        using var data = new TempDir();
        var vaultStore = new FakeVaultStore();
        using var runtimeClient = new HttpClient(
            new FakeVaultHandler(vaultStore, RuntimeAdminToken),
            disposeHandler: false);
        await using var server = await new WebCommand().StartAsync(new WebCommandOptions
        {
            Host = "127.0.0.1",
            Port = 0,
            DataDirectory = data.Path,
            WorkflowsDirectory = RepositoryPath("workflows"),
            UiDirectory = Path.Combine(data.Path, "no-ui"),
            InferenceBaseAddress = new Uri("http://127.0.0.1:1"),
            AdminBearerToken = RuntimeAdminToken,
            RuntimeHttpClient = runtimeClient,
            McpAutoStartBridge = false,
        });
        using var client = server.CreateClient();

        string projectId;
        using (var project = await client.PostAsJsonAsync(
                   "/api/projects", new { name = "Inbound retry audit project" }))
        {
            var text = await project.Content.ReadAsStringAsync();
            Assert.True(
                project.StatusCode == HttpStatusCode.Created,
                $"{project.StatusCode}: {text}");
            using var json = JsonDocument.Parse(text);
            projectId = json.RootElement.GetProperty("projectId").GetString()!;
        }

        string serviceIdentityId;
        using (var identity = await client.PostAsJsonAsync(
                   $"/api/organizations/{Org}/service-identities",
                   new
                   {
                       name = "Inbound retry audit service",
                       roles = new[] { "contributor" },
                       scopes = new[] { "run" },
                   }))
        {
            var text = await identity.Content.ReadAsStringAsync();
            Assert.True(
                identity.StatusCode == HttpStatusCode.Created,
                $"{identity.StatusCode}: {text}");
            using var json = JsonDocument.Parse(text);
            serviceIdentityId =
                json.RootElement.GetProperty("serviceIdentityId").GetString()!;
        }

        using (var assign = await SendAsync(
                   client, HttpMethod.Put,
                   $"/api/projects/{projectId}/service-identities/{serviceIdentityId}",
                   new { roles = new[] { "contributor" } },
                   "retry-audit-assign-" + Guid.NewGuid().ToString("N")))
        {
            Assert.Equal(HttpStatusCode.OK, assign.StatusCode);
        }

        string endpointId;
        using (var create = await SendAsync(
                   client, HttpMethod.Post, "/api/webhooks/inbound-endpoints",
                   new
                   {
                       name = "Inbound retry audit endpoint",
                       projectId,
                       workflowId = WorkflowId,
                       workflowVersion = WorkflowVersion,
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
                   },
                   "retry-audit-endpoint-" + Guid.NewGuid().ToString("N")))
        {
            var text = await create.Content.ReadAsStringAsync();
            Assert.True(
                create.StatusCode == HttpStatusCode.Created,
                $"{create.StatusCode}: {text}");
            using var json = JsonDocument.Parse(text);
            endpointId = json.RootElement.GetProperty("endpointId").GetString()!;
        }

        const string retryEventId = "evt_retry";
        var triggerId = "wht_" + Guid.NewGuid().ToString("N");
        var requestKey = WebhookIds.InboundTriggerRequestKey(endpointId, retryEventId);
        SeedFailedTrigger(
            data.Path, endpointId, triggerId, retryEventId, projectId, serviceIdentityId);

        var outboxPath = Path.Combine(data.Path, "audit-outbox.ndjson");
        if (File.Exists(outboxPath))
        {
            File.Delete(outboxPath);
        }

        if (Directory.Exists(outboxPath))
        {
            Directory.Delete(outboxPath, recursive: true);
        }

        Directory.CreateDirectory(outboxPath);
        var store = PersistenceTestSupport.CreateWebhookStore(Path.Combine(data.Path, "webhooks.db"));

        // Audit preflight outage: the route refuses with 503 before mutation.
        using (var auditDb = new SqliteConnection(
                   $"Data Source={Path.Combine(data.Path, "audit.db")}"))
        {
            auditDb.Open();
            using var command = auditDb.CreateCommand();
            command.CommandText = "ALTER TABLE audit_control RENAME TO audit_control_offline";
            command.ExecuteNonQuery();
        }

        const string preflightKey = "inbound-retry-preflight-audit";
        using (var response = await SendAsync(
                   client,
                   HttpMethod.Post,
                   $"/api/webhooks/inbound-triggers/{triggerId}/retry",
                   body: null,
                   preflightKey))
        {
            var text = await response.Content.ReadAsStringAsync();
            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            Assert.Contains("audit store", text, StringComparison.OrdinalIgnoreCase);
        }

        AssertUnchangedFailed(store.GetInboundTrigger(Org, triggerId), requestKey);
        Assert.False(store.TryGetIdempotency(Org, preflightKey, out _));

        using (var auditDb = new SqliteConnection(
                   $"Data Source={Path.Combine(data.Path, "audit.db")}"))
        {
            auditDb.Open();
            using var command = auditDb.CreateCommand();
            command.CommandText = "ALTER TABLE audit_control_offline RENAME TO audit_control";
            command.ExecuteNonQuery();
        }

        // Forced insert outage after preflight: audit fails inside the retry
        // transaction, so the trigger mutation must roll back.
        using (var auditDb = new SqliteConnection(
                   $"Data Source={Path.Combine(data.Path, "audit.db")}"))
        {
            auditDb.Open();
            using var command = auditDb.CreateCommand();
            command.CommandText = """
                CREATE TRIGGER fail_inbound_retry_audit BEFORE INSERT ON audit_events
                BEGIN
                    SELECT RAISE(ABORT, 'forced audit failure');
                END;
                """;
            command.ExecuteNonQuery();
        }

        const string insertFailureKey = "inbound-retry-insert-audit";
        using (var response = await SendAsync(
                   client,
                   HttpMethod.Post,
                   $"/api/webhooks/inbound-triggers/{triggerId}/retry",
                   body: null,
                   insertFailureKey))
        {
            var text = await response.Content.ReadAsStringAsync();
            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            using var json = JsonDocument.Parse(text);
            Assert.Equal(
                "webhooks.audit-unavailable",
                json.RootElement.GetProperty("code").GetString());
            Assert.DoesNotContain(InboundSecret, text, StringComparison.Ordinal);
        }

        AssertUnchangedFailed(store.GetInboundTrigger(Org, triggerId), requestKey);
        Assert.False(store.TryGetIdempotency(Org, insertFailureKey, out _));
        Assert.Equal(
            0L,
            await CountAuditEventsAsync(data.Path, "webhook.trigger.retried"));

        // Remove the fault: the same Idempotency-Key is not cached as a
        // failure, and the retry now resets the trigger.
        using (var auditDb = new SqliteConnection(
                   $"Data Source={Path.Combine(data.Path, "audit.db")}"))
        {
            auditDb.Open();
            using var command = auditDb.CreateCommand();
            command.CommandText = "DROP TRIGGER fail_inbound_retry_audit";
            command.ExecuteNonQuery();
        }

        Directory.Delete(outboxPath, recursive: true);
        using (var recovered = await SendAsync(
                   client,
                   HttpMethod.Post,
                   $"/api/webhooks/inbound-triggers/{triggerId}/retry",
                   body: null,
                   insertFailureKey))
        {
            var text = await recovered.Content.ReadAsStringAsync();
            Assert.True(
                recovered.StatusCode == HttpStatusCode.OK,
                $"{recovered.StatusCode}: {text}");
            using var json = JsonDocument.Parse(text);
            Assert.Equal(triggerId, json.RootElement.GetProperty("triggerId").GetString());
            Assert.Equal(requestKey, json.RootElement.GetProperty("requestKey").GetString());
            Assert.Equal("pending", json.RootElement.GetProperty("status").GetString());
            Assert.Equal(0, json.RootElement.GetProperty("attempts").GetInt32());
        }

        Assert.Equal(
            1L,
            await CountAuditEventsAsync(data.Path, "webhook.trigger.retried"));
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
            InferenceBaseAddress = new Uri("http://127.0.0.1:1"),
            McpAutoStartBridge = false,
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

    private static async Task<string> LoginOwnerAsync(HttpClient client)
    {
        using var response = await client.PostAsJsonAsync(
            "/api/auth/login",
            new { name = "owner", password = "correct horse battery" });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var cookie = response.Headers
            .GetValues("Set-Cookie")
            .SelectMany(value => value.Split(','))
            .First(value => value.TrimStart().StartsWith(
                $"{SecurityService.CsrfCookie}=",
                StringComparison.Ordinal));
        var pair = cookie.TrimStart().Split(';')[0];
        return pair[(pair.IndexOf('=') + 1)..];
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

    private static async Task<HttpResponseMessage> SendAsync(
        HttpClient client,
        HttpMethod method,
        string path,
        object? body,
        string idempotencyKey)
    {
        using var request = new HttpRequestMessage(method, path);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        request.Headers.Add("Idempotency-Key", idempotencyKey);
        return await client.SendAsync(request);
    }

    private static async Task<HttpResponseMessage> PostInboundAsync(
        HttpClient client,
        string endpointId,
        string eventId,
        string body,
        DateTimeOffset timestamp,
        string? signatureOverride = null)
    {
        var timestampText = timestamp.ToUnixTimeSeconds().ToString(
            System.Globalization.CultureInfo.InvariantCulture);
        var signature = signatureOverride
            ?? WebhookSigning.SignatureHeader(InboundSecret, timestampText, body);
        using var request = new HttpRequestMessage(
            HttpMethod.Post, $"/api/webhooks/inbound/{endpointId}");
        request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        request.Headers.Add("X-StoryForge-Event-Id", eventId);
        request.Headers.Add("X-StoryForge-Timestamp", timestampText);
        request.Headers.Add("X-StoryForge-Signature", signature);
        return await client.SendAsync(request);
    }

    private static void SeedFailedTrigger(
        string dataPath,
        string endpointId,
        string triggerId,
        string eventId,
        string projectId,
        string serviceIdentityId)
    {
        var now = DateTimeOffset.UtcNow;
        using var connection = new SqliteConnection(
            $"Data Source={Path.Combine(dataPath, "webhooks.db")};Pooling=False");
        connection.Open();
        using var transaction = connection.BeginTransaction();
        using (var receipt = connection.CreateCommand())
        {
            receipt.Transaction = transaction;
            receipt.CommandText = """
                INSERT INTO webhook_inbound_receipts (
                    receipt_id, organization_id, endpoint_id, event_id, status,
                    reason_code, payload_hash, payload_bytes, trigger_id,
                    received_at, expires_at)
                VALUES (
                    $receipt, $org, $endpoint, $event, 'accepted',
                    NULL, $hash, 12, $trigger, $now, $expires);
                """;
            receipt.Parameters.AddWithValue(
                "$receipt", "whr_" + Guid.NewGuid().ToString("N"));
            receipt.Parameters.AddWithValue("$org", Org);
            receipt.Parameters.AddWithValue("$endpoint", endpointId);
            receipt.Parameters.AddWithValue("$event", eventId);
            receipt.Parameters.AddWithValue("$hash", new string('c', 64));
            receipt.Parameters.AddWithValue("$trigger", triggerId);
            receipt.Parameters.AddWithValue("$now", now.ToString("O"));
            receipt.Parameters.AddWithValue("$expires", now.AddDays(30).ToString("O"));
            receipt.ExecuteNonQuery();
        }

        using (var trigger = connection.CreateCommand())
        {
            trigger.Transaction = transaction;
            trigger.CommandText = """
                INSERT INTO webhook_inbound_triggers (
                    trigger_id, organization_id, endpoint_id, receipt_id, event_id,
                    request_key, project_id, workflow_id, workflow_version,
                    service_identity_id, mapped_inputs_json, status, attempts,
                    lease_owner, lease_expires_at, next_attempt_at, last_error_code,
                    last_error, run_id, created_at, updated_at, completed_at, expires_at)
                VALUES (
                    $trigger, $org, $endpoint,
                    (SELECT receipt_id FROM webhook_inbound_receipts
                     WHERE trigger_id = $trigger),
                    $event, $key, $project, $workflow, $version,
                    $service, $inputs, 'failed', 1,
                    NULL, NULL, $now, 'trigger.unavailable',
                    'prior failure', NULL, $now, $now, $now, $expires);
                """;
            trigger.Parameters.AddWithValue("$trigger", triggerId);
            trigger.Parameters.AddWithValue("$org", Org);
            trigger.Parameters.AddWithValue("$endpoint", endpointId);
            trigger.Parameters.AddWithValue("$event", eventId);
            trigger.Parameters.AddWithValue(
                "$key", WebhookIds.InboundTriggerRequestKey(endpointId, eventId));
            trigger.Parameters.AddWithValue("$project", projectId);
            trigger.Parameters.AddWithValue("$workflow", WorkflowId);
            trigger.Parameters.AddWithValue("$version", WorkflowVersion);
            trigger.Parameters.AddWithValue("$service", serviceIdentityId);
            trigger.Parameters.AddWithValue("$inputs", ValidBody);
            trigger.Parameters.AddWithValue("$now", now.ToString("O"));
            trigger.Parameters.AddWithValue("$expires", now.AddDays(30).ToString("O"));
            trigger.ExecuteNonQuery();
        }

        transaction.Commit();
    }

    private static void AssertUnchangedFailed(
        WebhookInboundTriggerRecord? trigger,
        string requestKey)
    {
        Assert.NotNull(trigger);
        Assert.Equal(WebhookInboundTriggerStatuses.Failed, trigger!.Status);
        Assert.Equal(1, trigger.Attempts);
        Assert.Equal("trigger.unavailable", trigger.LastErrorCode);
        Assert.Null(trigger.RunId);
        Assert.Equal(requestKey, trigger.RequestKey);
    }

    private static async Task<long> CountAuditEventsAsync(
        string dataPath,
        string eventType)
    {
        using var connection = new SqliteConnection(
            $"Data Source={Path.Combine(dataPath, "audit.db")};Pooling=False");
        await connection.OpenAsync();
        using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT COUNT(*) FROM audit_events WHERE event_type = $type;";
        command.Parameters.AddWithValue("$type", eventType);
        return (long)(await command.ExecuteScalarAsync())!;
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
            directory?.FullName ?? AppContext.BaseDirectory,
            relative);
    }

    private sealed class LocalReverseProxy : IAsyncDisposable
    {
        private readonly WebApplication _app;
        private readonly HttpClient _forwarder;
        private readonly Uri _target;
        private int _requestCount;

        private LocalReverseProxy(
            WebApplication app,
            HttpClient forwarder,
            Uri target,
            Uri baseAddress)
        {
            _app = app;
            _forwarder = forwarder;
            _target = target;
            BaseAddress = baseAddress;
        }

        public Uri BaseAddress { get; }

        public int RequestCount => Volatile.Read(ref _requestCount);

        public string? LastHostHeader { get; private set; }

        public static async Task<LocalReverseProxy> StartAsync(
            IPAddress listenAddress,
            int port,
            X509Certificate2 certificate,
            Uri target,
            string targetFingerprint)
        {
            var handler = new HttpClientHandler
            {
                AllowAutoRedirect = false,
                UseCookies = false,
                ServerCertificateCustomValidationCallback = (_, presented, _, _) =>
                    presented is not null
                    && string.Equals(
                        TlsCertificate.Fingerprint(new X509Certificate2(presented)),
                        targetFingerprint,
                        StringComparison.Ordinal),
            };
            var forwarder = new HttpClient(handler);
            var builder = WebApplication.CreateSlimBuilder();
            builder.Logging.ClearProviders();
            builder.WebHost.ConfigureKestrel(kestrel =>
                kestrel.Listen(
                    listenAddress,
                    port,
                    listen => listen.UseHttps(certificate)));
            var app = builder.Build();
            var baseAddress = new Uri($"https://{listenAddress}:{port}");
            var proxy = new LocalReverseProxy(app, forwarder, target, baseAddress);
            app.Run(proxy.ForwardAsync);
            await app.StartAsync();
            return proxy;
        }

        public async ValueTask DisposeAsync()
        {
            await _app.StopAsync();
            await _app.DisposeAsync();
            _forwarder.Dispose();
        }

        private async Task ForwardAsync(HttpContext context)
        {
            Interlocked.Increment(ref _requestCount);
            LastHostHeader = context.Request.Host.Value;
            using var buffer = new MemoryStream();
            await context.Request.Body.CopyToAsync(buffer, context.RequestAborted);
            var body = buffer.ToArray();
            var target = new Uri(
                _target,
                $"{context.Request.Path}{context.Request.QueryString}");
            using var request = new HttpRequestMessage(
                new HttpMethod(context.Request.Method), target);
            if (body.Length > 0
                || context.Request.ContentLength is not null
                || context.Request.Headers.ContainsKey("Content-Type"))
            {
                request.Content = new ByteArrayContent(body);
            }

            foreach (var header in context.Request.Headers)
            {
                if (IsHopByHop(header.Key)
                    || string.Equals(header.Key, "Host", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(header.Key, "Content-Length", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (!request.Headers.TryAddWithoutValidation(header.Key, header.Value.ToArray()))
                {
                    request.Content?.Headers.TryAddWithoutValidation(
                        header.Key, header.Value.ToArray());
                }
            }

            request.Headers.Host = context.Request.Host.Value;

            using var response = await _forwarder.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                context.RequestAborted);
            context.Response.StatusCode = (int)response.StatusCode;
            foreach (var header in response.Headers.Concat(response.Content.Headers))
            {
                if (IsHopByHop(header.Key)
                    || string.Equals(header.Key, "Content-Length", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                context.Response.Headers.Append(header.Key, header.Value.ToArray());
            }

            await response.Content.CopyToAsync(
                context.Response.Body,
                context.RequestAborted);
        }

        private static bool IsHopByHop(string name) =>
            name.Equals("Connection", StringComparison.OrdinalIgnoreCase)
            || name.Equals("Keep-Alive", StringComparison.OrdinalIgnoreCase)
            || name.Equals("Proxy-Authenticate", StringComparison.OrdinalIgnoreCase)
            || name.Equals("Proxy-Authorization", StringComparison.OrdinalIgnoreCase)
            || name.Equals("Proxy-Connection", StringComparison.OrdinalIgnoreCase)
            || name.Equals("TE", StringComparison.OrdinalIgnoreCase)
            || name.Equals("Trailer", StringComparison.OrdinalIgnoreCase)
            || name.Equals("Transfer-Encoding", StringComparison.OrdinalIgnoreCase)
            || name.Equals("Upgrade", StringComparison.OrdinalIgnoreCase);
    }

    private sealed class FakeVaultStore
    {
        public ConcurrentDictionary<string, string> Secrets { get; } =
            new(StringComparer.Ordinal);
    }

    private sealed class FakeVaultHandler : HttpMessageHandler
    {
        private const string Prefix = "/v1/admin/webhooks/";
        private readonly FakeVaultStore _store;
        private readonly string _bearerToken;

        public FakeVaultHandler(FakeVaultStore store, string bearerToken)
        {
            _store = store;
            _bearerToken = bearerToken;
        }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            if (request.Headers.Authorization?.Scheme != "Bearer"
                || request.Headers.Authorization?.Parameter != _bearerToken)
            {
                return Task.FromResult(JsonResponse(
                    HttpStatusCode.Forbidden,
                    new { error = new { code = "forbidden", message = "Admin scope required" } }));
            }

            var path = request.RequestUri?.AbsolutePath ?? string.Empty;
            if (!path.StartsWith(Prefix, StringComparison.Ordinal))
            {
                return Task.FromResult(JsonResponse(
                    HttpStatusCode.NotFound, new { error = new { message = "not found" } }));
            }

            var parts = path[Prefix.Length..].Split(
                '/', StringSplitOptions.RemoveEmptyEntries);
            if (request.Method != HttpMethod.Post
                || parts.Length != 5
                || parts[3] != "secret"
                || parts[4] != "resolve")
            {
                return Task.FromResult(JsonResponse(
                    HttpStatusCode.NotFound, new { error = new { message = "not found" } }));
            }

            var key = $"{parts[0]}/{parts[1]}/{parts[2]}";
            if (!_store.Secrets.TryGetValue(key, out var value))
            {
                return Task.FromResult(JsonResponse(
                    HttpStatusCode.NotFound,
                    new { error = new { code = "webhook_secret_missing", message = "missing" } }));
            }

            return Task.FromResult(JsonResponse(HttpStatusCode.OK, new { secret = value }));
        }

        private static HttpResponseMessage JsonResponse(HttpStatusCode status, object value) =>
            new(status)
            {
                Content = new StringContent(
                    JsonSerializer.Serialize(value),
                    Encoding.UTF8,
                    "application/json"),
            };
    }

    private sealed class TempDir : IDisposable
    {
        public TempDir()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "storyforge-webhooks-inbound-host-" + Guid.NewGuid().ToString("N"));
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
