using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using StoryForge.App.Security;
using StoryForge.Core.Webhooks;
using StoryForge.Data;
using StoryForge.Webhooks;
using StoryForge.Webhooks.Data;

namespace StoryForge.Tests;

/// <summary>
/// Foundation tests for StoryForge.Webhooks and the shared webhook transport:
/// closed catalogue, validation, vault references, SQLite migrations, scoping,
/// idempotency, purge, signing, egress policy and bounded HTTP transport.
/// </summary>
public sealed class WebhooksDomainTests
{
    private static readonly DateTimeOffset Now =
        new(2026, 12, 27, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Catalogue_is_closed_and_excludes_internal_event_types()
    {
        Assert.Equal(1, WebhookEventCatalogue.SchemaVersion);
        Assert.Equal(16384, WebhookEventCatalogue.MaxEnvelopeBytes);
        Assert.Equal(45, WebhookEventCatalogue.Entries.Count);
        Assert.Equal(
            WebhookEventCatalogue.Entries.Count,
            WebhookEventCatalogue.Entries.Select(entry => entry.Type).Distinct(StringComparer.Ordinal).Count());

        foreach (var type in new[]
                 {
                     "run.queued",
                     "run.started",
                     "run.waiting_for_approval",
                     "run.resumed",
                     "run.changes_requested",
                     "run.succeeded",
                     "run.failed",
                     "run.cancelled",
                     "operation.created",
                     "work_item.created",
                     "commitment.at_risk",
                     "reservation.created",
                     "trigger.failed",
                     "rule.run.failed",
                 })
        {
            Assert.True(WebhookEventCatalogue.Contains(type), type);
            Assert.NotNull(WebhookEventCatalogue.Find(type));
        }

        foreach (var excluded in new[]
                 {
                     "integration.event.received",
                     "notification.requested",
                     "work_item.run_requested",
                     "outbox.dispatch.failed",
                     "run.retry_requested",
                     "run.resume_requested",
                     "trigger.fired",
                     "run.reconciled",
                 })
        {
            Assert.False(WebhookEventCatalogue.Contains(excluded), excluded);
            Assert.Null(WebhookEventCatalogue.Find(excluded));
        }

        foreach (var entry in WebhookEventCatalogue.Entries)
        {
            Assert.Contains(entry.Source, new[] { "run", "operations" });
            Assert.False(string.IsNullOrWhiteSpace(entry.Description));
        }

        Assert.All(
            WebhookEventCatalogue.Entries.Where(entry => entry.Source == "run"),
            entry => Assert.NotNull(entry.DataFields));
        Assert.All(
            WebhookEventCatalogue.Entries.Where(entry => entry.Source == "operations"),
            entry => Assert.Null(entry.DataFields));
    }

    [Fact]
    public void App_openapi_contract_covers_webhook_routes_and_schemas()
    {
        using var document = JsonDocument.Parse(
            File.ReadAllText(RepositoryPath("openapi.app.json")));
        var paths = document.RootElement.GetProperty("paths");
        foreach (var path in new[]
                 {
                     "/api/webhooks",
                     "/api/webhooks/event-catalogue",
                     "/api/webhooks/deliveries",
                     "/api/webhooks/deliveries/{deliveryId}",
                     "/api/webhooks/deliveries/{deliveryId}/retry",
                     "/api/webhooks/delivery-exceptions/{exceptionId}/resolve",
                     "/api/webhooks/subscriptions",
                     "/api/webhooks/subscriptions/{subscriptionId}",
                     "/api/webhooks/subscriptions/{subscriptionId}/secret",
                     "/api/webhooks/inbound-endpoints",
                     "/api/webhooks/inbound-endpoints/{endpointId}",
                     "/api/webhooks/inbound-endpoints/{endpointId}/secret",
                     "/api/webhooks/inbound/{endpointId}",
                     "/api/webhooks/inbound-receipts",
                     "/api/webhooks/inbound-triggers",
                     "/api/webhooks/inbound-triggers/{triggerId}/retry",
                 })
        {
            Assert.True(paths.TryGetProperty(path, out _), path);
        }

        var schemas = document.RootElement
            .GetProperty("components")
            .GetProperty("schemas");
        foreach (var schema in new[]
                 {
                     "WebhookProblem",
                     "WebhookSubscription",
                     "WebhookSubscriptionList",
                     "WebhookSubscriptionWriteRequest",
                     "WebhookSubscriptionUpdateRequest",
                     "WebhookInboundEndpoint",
                     "WebhookInboundEndpointList",
                     "WebhookInboundEndpointWriteRequest",
                     "WebhookInboundEndpointUpdateRequest",
                     "WebhookEventCatalogueEntry",
                     "WebhookEventCatalogue",
                     "WebhookSecretUpdateRequest",
                     "WebhookSecretStatus",
                     "WebhookOverviewCounts",
                     "WebhookOverview",
                     "WebhookDelivery",
                     "WebhookDeliveryList",
                     "WebhookDeliveryDetail",
                     "WebhookDeliveryException",
                     "WebhookDeliveryExceptionResolveRequest",
                     "WebhookInboundReceipt",
                     "WebhookInboundReceiptList",
                     "WebhookInboundTrigger",
                     "WebhookInboundTriggerList",
                     "WebhookInboundReceiverResponse",
                 })
        {
            Assert.True(schemas.TryGetProperty(schema, out _), schema);
        }

        foreach (var schema in new[]
                 {
                     "WebhookInboundEndpoint",
                     "WebhookInboundEndpointWriteRequest",
                     "WebhookInboundEndpointUpdateRequest",
                 })
        {
            var workflowVersion = schemas.GetProperty(schema)
                .GetProperty("properties")
                .GetProperty("workflowVersion");
            Assert.Equal("string", workflowVersion.GetProperty("type").GetString());
            Assert.Equal(64, workflowVersion.GetProperty("maxLength").GetInt32());
        }
    }

    [Fact]
    public void Event_validation_rejects_empty_unknown_and_duplicate_types()
    {
        var valid = WebhookValidation.NormalizeEventTypes(
            ["run.succeeded", "operation.created", "run.succeeded".Replace("succeeded", "failed")]);
        Assert.Equal(["operation.created", "run.failed", "run.succeeded"], valid);
        Assert.Throws<WebhookValidationException>(
            () => WebhookValidation.NormalizeEventTypes(null));
        Assert.Throws<WebhookValidationException>(
            () => WebhookValidation.NormalizeEventTypes([]));
        Assert.Throws<WebhookValidationException>(
            () => WebhookValidation.NormalizeEventTypes(["run.unknown"]));
        Assert.Throws<WebhookValidationException>(
            () => WebhookValidation.NormalizeEventTypes(["run.succeeded", "run.succeeded"]));
        Assert.Throws<WebhookValidationException>(
            () => WebhookValidation.ValidateSchemaVersion(2));
        Assert.Equal(1, WebhookValidation.ValidateSchemaVersion(1));
    }

    [Fact]
    public void Secret_references_are_canonical_and_never_secret_values()
    {
        var subscription = WebhookSecretReferences.ForSubscription("org_a", "whs_123");
        var endpoint = WebhookSecretReferences.ForInboundEndpoint("org_b", "whe_456");
        Assert.Equal("vault://webhooks/subscriptions/org_a/whs_123", subscription);
        Assert.Equal("vault://webhooks/inbound/org_b/whe_456", endpoint);
        Assert.True(WebhookSecretReferences.TryParse(
            subscription, out var kind, out var org, out var id));
        Assert.Equal("subscriptions", kind);
        Assert.Equal("org_a", org);
        Assert.Equal("whs_123", id);
        Assert.True(WebhookSecretReferences.IsValidForSubscription(
            subscription, "org_a", "whs_123"));
        Assert.False(WebhookSecretReferences.IsValidForSubscription(
            subscription, "org_b", "whs_123"));
        Assert.True(WebhookSecretReferences.IsValidForInboundEndpoint(
            endpoint, "org_b", "whe_456"));
        Assert.False(WebhookSecretReferences.TryParse("raw-secret-value", out _, out _, out _));
        Assert.False(WebhookSecretReferences.TryParse(
            "vault://webhooks/other/org_a/whs_123", out _, out _, out _));
        Assert.False(WebhookSecretReferences.TryParse(
            "vault://webhooks/subscriptions/org_a", out _, out _, out _));
        Assert.False(WebhookSecretReferences.IsValidKind("other"));
    }

    [Fact]
    public void Target_url_policy_blocks_private_and_non_https_destinations()
    {
        static bool Try(string? url) =>
            PublicWebhookPolicy.TryParseOutboundEndpointUrl(url, out _, out _);

        Assert.True(Try("https://93.184.216.34/hook"));
        Assert.True(Try("https://example.com/hook"));
        Assert.False(Try("http://example.com/hook"));
        Assert.False(Try("https://user:pass@example.com/hook"));
        Assert.False(Try("https://example.com/hook#fragment"));
        Assert.False(Try("https://example.com/" + new string('a', 1100)));
        Assert.False(Try("https://127.0.0.1/hook"));
        Assert.False(Try("https://10.0.0.1/hook"));
        Assert.False(Try("https://169.254.169.254/latest/meta-data"));
        Assert.False(Try("https://[::1]/hook"));
        Assert.False(Try("https://localhost/hook"));
        Assert.False(Try("https://service.internal/hook"));
        Assert.False(Try("https://metadata.google.internal/hook"));
        Assert.True(Try("https://example.com.evil?x=1"));

        Assert.True(PublicWebhookPolicy.IsPublicAddress(IPAddress.Parse("93.184.216.34")));
        Assert.True(PublicWebhookPolicy.IsPublicAddress(IPAddress.Parse("2606:2800:220:1:248:1893:25c8:1946")));
        Assert.False(PublicWebhookPolicy.IsPublicAddress(IPAddress.Parse("192.168.1.1")));
        Assert.False(PublicWebhookPolicy.IsPublicAddress(IPAddress.Parse("172.16.0.1")));
        Assert.False(PublicWebhookPolicy.IsPublicAddress(IPAddress.Parse("100.64.0.1")));
        Assert.False(PublicWebhookPolicy.IsPublicAddress(IPAddress.Parse("198.18.0.1")));
        Assert.False(PublicWebhookPolicy.IsPublicAddress(IPAddress.Parse("2001:db8::1")));
        Assert.False(PublicWebhookPolicy.IsPublicAddress(IPAddress.Parse("fe80::1")));
        Assert.False(PublicWebhookPolicy.IsPublicAddress(IPAddress.Parse("fc00::1")));
    }

    [Fact]
    public async Task Target_policy_resolves_dns_at_save_and_dispatch()
    {
        static Task<IReadOnlyList<IPAddress>> Private(
            string host, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<IPAddress>>([IPAddress.Parse("10.0.0.5")]);

        static Task<IReadOnlyList<IPAddress>> Public(
            string host, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<IPAddress>>([IPAddress.Parse("93.184.216.34")]);

        var uri = WebhookValidation.ValidateTargetUrl("https://hooks.example.com/events");
        await Assert.ThrowsAsync<WebhookValidationException>(() =>
            WebhookValidation.ValidateTargetUrlAsync(uri.AbsoluteUri, CancellationToken.None, Private));
        await WebhookValidation.ValidateTargetUrlAsync(
            uri.AbsoluteUri, CancellationToken.None, Public);
        Assert.False(await PublicWebhookPolicy.IsAllowedForDispatchAsync(
            uri, Private, CancellationToken.None));
        Assert.True(await PublicWebhookPolicy.IsAllowedForDispatchAsync(
            uri, Public, CancellationToken.None));

        static Task<IReadOnlyList<IPAddress>> Failing(
            string host, CancellationToken cancellationToken) =>
            throw new SocketException((int)SocketError.HostNotFound);
        await WebhookValidation.ValidateTargetUrlAsync(
            uri.AbsoluteUri, CancellationToken.None, Failing);
        Assert.False(await PublicWebhookPolicy.IsAllowedForDispatchAsync(
            uri, Failing, CancellationToken.None));

        await Assert.ThrowsAsync<PublicWebhookBlockedException>(() =>
            PublicWebhookPolicy.ConnectPublicAsync(
                "127.0.0.1",
                443,
                Public,
                CancellationToken.None,
                (address, port, token) => Task.FromResult<Stream>(new MemoryStream())));
        using var stream = await PublicWebhookPolicy.ConnectPublicAsync(
            "hooks.example.com",
            443,
            Public,
            CancellationToken.None,
            (address, port, token) => Task.FromResult<Stream>(new MemoryStream([1, 2, 3])));
        Assert.Equal(3, stream.Length);
    }

    [Fact]
    public void Mapping_grammar_is_closed_and_requires_declared_inputs()
    {
        WebhookWorkflowInput[] inputs =
        [
            new("customerId", true),
            new("priority", false),
        ];
        var valid = WebhookInputMapping.ValidateAndNormalize(
            """
            {
              "inputs": {
                "priority": { "from": "body", "path": "/priority" },
                "customerId": { "from": "constant", "value": "external" }
              }
            }
            """,
            inputs);
        Assert.Equal(
            "{\"inputs\":{\"customerId\":{\"from\":\"constant\",\"value\":\"external\"},\"priority\":{\"from\":\"body\",\"path\":\"/priority\"}}}",
            valid);

        var parsed = WebhookInputMapping.Parse(valid);
        Assert.Equal("constant", parsed["customerId"].From);
        Assert.Equal("body", parsed["priority"].From);

        static void Invalid(string mapping, WebhookWorkflowInput[] declared)
        {
            Assert.Throws<WebhookValidationException>(
                () => WebhookInputMapping.ValidateAndNormalize(mapping, declared));
        }

        Invalid("""{ "inputs": { "priority": { "from": "body", "path": "/p" } } }""", inputs);
        Invalid("""{ "inputs": { "unknown": { "from": "body", "path": "/p" } } }""", inputs);
        Invalid("""{ "inputs": { "customerId": { "from": "body", "path": "p" } } }""", inputs);
        Invalid("""{ "inputs": { "customerId": { "from": "body", "path": "/~2" } } }""", inputs);
        Invalid("""{ "inputs": { "customerId": { "from": "body", "path": "/a/b/c/d/e/f/g/h/i" } } }""", inputs);
        Invalid("""{ "inputs": { "customerId": { "from": "constant", "value": {"x":1} } } }""", inputs);
        Invalid("""{ "inputs": { "customerId": { "from": "constant", "value": null } } }""", inputs);
        Invalid("""{ "inputs": { "customerId": { "from": "template", "value": "x" } } }""", inputs);
        Invalid("""{ "inputs": { "customerId": { "from": "constant", "value": "x" } }, "extra": true }""", inputs);
        Invalid("""{ "inputs": { "customerId": { "from": "body", "path": "/a", "extra": "x" } } }""", inputs);
        Invalid("not json", inputs);
    }

    [Fact]
    public void Store_migrations_are_idempotent_and_reopen_without_data_loss()
    {
        using var temp = new TempDirectory();
        var path = Path.Combine(temp.Path, "webhooks.db");
        var store = PersistenceTestSupport.CreateWebhookStore(path);
        Assert.True(File.Exists(path));
        Assert.Equal(3, store.SchemaVersion);
        var migrations = store.AppliedMigrations();
        Assert.Equal(3, migrations.Count);
        Assert.Equal("webhooks_foundation", migrations[0].Name);
        Assert.Equal("webhooks_delivery_history", migrations[1].Name);
        Assert.Equal("webhooks_inbound_receipts_triggers", migrations[2].Name);

        var subscription = Subscription("org_a", "whs_one", "Order hook", null, Now);
        var created = store.CreateSubscription(subscription);
        Assert.Equal(["operation.created", "run.succeeded"], created.EventTypes);
        Assert.Equal(
            "vault://webhooks/subscriptions/org_a/whs_one",
            created.SecretReference);
        Assert.Equal(1, created.Version);

        var endpoint = store.CreateInboundEndpoint(Endpoint(
            "org_a", "whe_one", "Order trigger", "project_a", Now));
        Assert.Equal("1.0.0", endpoint.WorkflowVersion);
        Assert.Equal(16384, endpoint.MaxBodyBytes);

        var reopened = PersistenceTestSupport.CreateWebhookStore(path);
        AssertSubscriptionEqual(created, reopened.GetSubscription("org_a", "whs_one")!);
        AssertEndpointEqual(endpoint, reopened.GetInboundEndpoint("org_a", "whe_one")!);
        Assert.Null(reopened.GetSubscription("org_b", "whs_one"));
        Assert.Empty(reopened.ListSubscriptions("org_b"));
    }

    [Fact]
    public async Task Store_baselines_existing_v3_database_without_data_loss()
    {
        using var temp = new TempDirectory();
        var path = Path.Combine(temp.Path, "webhooks.db");
        var store = PersistenceTestSupport.CreateWebhookStore(path);
        var subscription = store.CreateSubscription(
            Subscription("org_a", "whs_one", "Order hook", null, Now));
        var endpoint = store.CreateInboundEndpoint(Endpoint(
            "org_a", "whe_one", "Order trigger", "project_a", Now));

        using (var connection = new SqliteConnection($"Data Source={path}"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "DROP TABLE \"__EFMigrationsHistory\";";
            command.ExecuteNonQuery();
        }

        var coordinator = new StoryForgeMigrationCoordinator(
            new StoryForgeDataOptions(StoryForgeDataProvider.Sqlite, temp.Path));
        var results = await coordinator.MigrateAsync(
            [WebhooksModuleDatabase.CreateDescriptor()],
            CancellationToken.None);
        Assert.Equal(StoryForgeMigrationResultKind.Baseline, results[0].Kind);
        var upgraded = PersistenceTestSupport.CreateWebhookStore(path);
        Assert.Equal(3, upgraded.SchemaVersion);
        var migrations = upgraded.AppliedMigrations();
        Assert.Equal(3, migrations.Count);
        Assert.Equal("webhooks_delivery_history", migrations[1].Name);
        Assert.Equal("webhooks_inbound_receipts_triggers", migrations[2].Name);
        AssertSubscriptionEqual(subscription, upgraded.GetSubscription("org_a", "whs_one")!);
        AssertEndpointEqual(endpoint, upgraded.GetInboundEndpoint("org_a", "whe_one")!);
        upgraded.SaveEventCursor("org_a", "operations", 5, Now);
        Assert.Equal(5, upgraded.GetEventCursor("org_a", "operations"));
    }

    [Fact]
    public void Store_enforces_unique_names_versions_soft_delete_rollback_and_purge()
    {
        using var temp = new TempDirectory();
        var store = PersistenceTestSupport.CreateWebhookStore(Path.Combine(temp.Path, "webhooks.db"));
        var created = store.CreateSubscription(
            Subscription("org_a", "whs_one", "Order hook", "project_a", Now));
        Assert.Throws<WebhookConflictException>(() => store.CreateSubscription(
            Subscription("org_a", "whs_two", "order HOOK", "project_a", Now)));
        // A deleted name can be reused without losing the soft-deleted row.
        var second = store.CreateSubscription(
            Subscription("org_a", "whs_two", "Other hook", null, Now));
        Assert.Throws<WebhookVersionConflictException>(() => store.UpdateSubscription(
            "org_a", "whs_one",
            new WebhookSubscriptionUpdate("Renamed", null, null, null, "disabled"),
            expectedVersion: 99,
            Now));

        var updated = store.UpdateSubscription(
            "org_a", "whs_one",
            new WebhookSubscriptionUpdate("Renamed", null, null, null, "disabled"),
            created.Version, Now)!;
        Assert.Equal("Renamed", updated.Name);
        Assert.Equal("disabled", updated.Status);
        Assert.Equal(2, updated.Version);
        Assert.Equal(created.CreatedAt, updated.CreatedAt);

        var secretSet = store.SetSubscriptionSecretState(
            "org_a", "whs_one", Now.AddMinutes(1), Now.AddMinutes(1))!;
        Assert.Equal(Now.AddMinutes(1), secretSet.SecretUpdatedAt);
        Assert.Equal(3, secretSet.Version);

        var deleted = store.DeleteSubscription("org_a", "whs_one", secretSet.Version, Now.AddMinutes(2))!;
        Assert.Equal("deleted", deleted.Status);
        Assert.Equal(Now.AddMinutes(2), deleted.DeletedAt);
        Assert.Null(store.GetSubscription("org_a", "whs_one"));
        Assert.NotNull(store.GetSubscription("org_a", "whs_one", includeDeleted: true));
        Assert.DoesNotContain(
            store.ListSubscriptions("org_a"),
            item => item.SubscriptionId == "whs_one");

        // Rollback restores the previous state.
        store.RestoreSubscription(secretSet);
        AssertSubscriptionEqual(secretSet, store.GetSubscription("org_a", "whs_one")!);

        // Endpoint CRUD and purge.
        var endpoint = store.CreateInboundEndpoint(Endpoint(
            "org_a", "whe_one", "Order trigger", "project_a", Now));
        Assert.Throws<WebhookConflictException>(() => store.CreateInboundEndpoint(
            Endpoint("org_a", "whe_two", "order TRIGGER", "project_a", Now)));
        var endpointUpdated = store.UpdateInboundEndpoint(
            "org_a", "whe_one",
            new WebhookInboundEndpointUpdate(
                "Renamed trigger", null, null, null, null, null,
                "disabled", 4096, 10, 120),
            endpoint.Version, Now.AddMinutes(3))!;
        Assert.Equal("Renamed trigger", endpointUpdated.Name);
        Assert.Equal(4096, endpointUpdated.MaxBodyBytes);
        Assert.Equal(2, endpointUpdated.Version);
        Assert.Equal(
            "deleted",
            store.DeleteInboundEndpoint(
                "org_a", "whe_one", endpointUpdated.Version, Now.AddMinutes(4))!.Status);
        Assert.Null(store.GetInboundEndpoint("org_a", "whe_one"));
        Assert.NotNull(store.GetInboundEndpoint("org_a", "whe_one", includeDeleted: true));
        store.RestoreInboundEndpoint(endpoint);
        AssertEndpointEqual(endpoint, store.GetInboundEndpoint("org_a", "whe_one")!);

        // Another organization is untouched by purge.
        store.CreateSubscription(Subscription("org_b", "whs_b", "B hook", null, Now));
        Assert.True(store.PurgeOrganization("org_a") >= 2);
        Assert.Empty(store.ListSubscriptions("org_a"));
        Assert.Empty(store.ListInboundEndpoints("org_a"));
        Assert.Single(store.ListSubscriptions("org_b"));
        Assert.True(store.PurgeAllData() >= 1);
        Assert.Empty(store.ListSubscriptions("org_b"));

        // Validation of bounds and references.
        Assert.Throws<WebhookValidationException>(() => store.CreateInboundEndpoint(
            Endpoint("org_a", "whe_bad", "Bad", "project_a", Now) with { MaxBodyBytes = 100 }));
        Assert.Throws<WebhookValidationException>(() => store.CreateInboundEndpoint(
            Endpoint("org_a", "whe_bad", "Bad", "project_a", Now) with { RateLimitPerMinute = 0 }));
        Assert.Throws<WebhookValidationException>(() => store.CreateInboundEndpoint(
            Endpoint("org_a", "whe_bad", "Bad", "project_a", Now) with { ReplayWindowSeconds = 5 }));
        Assert.Throws<WebhookValidationException>(() => store.CreateSubscription(
            Subscription("org_a", "whs_bad", "Bad", null, Now) with
            {
                TargetUrl = "http://example.com/hook",
            }));
    }

    [Fact]
    public void Store_idempotency_round_trips_and_purges()
    {
        using var temp = new TempDirectory();
        var store = PersistenceTestSupport.CreateWebhookStore(Path.Combine(temp.Path, "webhooks.db"));
        var record = new WebhookIdempotencyRecord(
            "org_a", "key-1", "fingerprint-1", 201, "application/json; charset=utf-8",
            "/api/webhooks/subscriptions/whs_one", "{\"ok\":true}", "whs_one", Now);
        store.SaveIdempotency(record);
        Assert.True(store.TryGetIdempotency("org_a", "key-1", out var loaded));
        Assert.Equal(record, loaded);
        Assert.False(store.TryGetIdempotency("org_b", "key-1", out _));
        Assert.Equal(0, store.PurgeIdempotencyBefore("org_a", Now.AddSeconds(-1)));
        Assert.Equal(1, store.PurgeIdempotencyBefore("org_a", Now.AddSeconds(1)));
        Assert.False(store.TryGetIdempotency("org_a", "key-1", out _));

        store.SaveIdempotency(record with { OrganizationId = "org_a" });
        store.SaveIdempotency(record with { OrganizationId = "org_b", IdempotencyKey = "key-2" });
        Assert.Equal(2, store.PurgeAllIdempotencyBefore(Now.AddSeconds(1)));
        Assert.False(store.TryGetIdempotency("org_b", "key-2", out _));
        store.SaveIdempotency(record with
        {
            OrganizationId = "org_c",
            IdempotencyKey = "key-3",
            CreatedAt = Now.AddHours(2),
        });
        Assert.Equal(1, store.PurgeAllIdempotencyBefore(Now.AddHours(3)));
        Assert.False(store.TryGetIdempotency("org_c", "key-3", out _));
    }

    [Fact]
    public void Signing_is_hmac_sha256_over_timestamp_and_payload()
    {
        const string secret = "test-signing-secret";
        const string timestamp = "1766829600";
        const string payload = "{\"id\":\"wevt_1\"}";
        var expected = Convert.ToHexString(
                new HMACSHA256(Encoding.UTF8.GetBytes(secret)).ComputeHash(
                    Encoding.UTF8.GetBytes($"{timestamp}.{payload}")))
            .ToLowerInvariant();
        Assert.Equal(expected, WebhookSigning.ComputeSignature(secret, timestamp, payload));
        Assert.Equal(
            $"sha256={expected}",
            WebhookSigning.SignatureHeader(secret, timestamp, payload));
        Assert.True(WebhookSigning.VerifySignature(
            secret, timestamp, payload, $"sha256={expected}"));
        Assert.True(WebhookSigning.VerifySignature(
            secret, timestamp, payload, expected.ToUpperInvariant()));
        Assert.False(WebhookSigning.VerifySignature(
            secret, timestamp, payload + " ", $"sha256={expected}"));
        Assert.False(WebhookSigning.VerifySignature(
            "other", timestamp, payload, $"sha256={expected}"));
        Assert.False(WebhookSigning.VerifySignature(secret, timestamp, payload, null));
        Assert.False(WebhookSigning.VerifySignature(secret, timestamp, payload, "sha256="));
    }

    [Fact]
    public async Task Signed_transport_signs_bounds_and_refuses_redirect_or_private_socket()
    {
        static Task<IReadOnlyList<IPAddress>> Public(
            string host, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<IPAddress>>([IPAddress.Parse("93.184.216.34")]);

        static Task<IReadOnlyList<IPAddress>> Private(
            string host, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<IPAddress>>([IPAddress.Parse("127.0.0.1")]);

        const string payload = "{\"id\":\"wevt_1\",\"type\":\"run.succeeded\"}";
        const string secret = "transport-secret";
        var handler = new RecordingHandler(HttpStatusCode.OK, new Dictionary<string, string>
        {
            ["X-External-Id"] = "ext_1",
            ["X-Unsafe"] = "ignored",
        });
        using var client = new HttpClient(handler);
        var result = await WebhookHttpTransport.SendSignedPostAsync(
            client,
            new WebhookSignedPostRequest(
                new Uri("https://hooks.example.com/events"),
                payload,
                "1766829600",
                secret,
                "delivery-key-1",
                new Dictionary<string, string> { ["X-StoryForge-Operation"] = "test.op" },
                TimeSpan.FromSeconds(2),
                ["X-External-Id"]),
            Public,
            CancellationToken.None);
        Assert.True(result.RequestSent);
        Assert.False(result.Blocked);
        Assert.False(result.Redirected);
        Assert.False(result.TimedOut);
        Assert.False(result.TransportFailed);
        Assert.Equal(200, result.StatusCode);
        Assert.Equal("ext_1", result.ResponseHeaders["X-External-Id"]);
        Assert.False(result.ResponseHeaders.ContainsKey("X-Unsafe"));
        Assert.Equal(1, handler.Calls);
        Assert.Equal("delivery-key-1", handler.LastRequest?.Headers.GetValues("Idempotency-Key").Single());
        Assert.Equal(
            "test.op",
            handler.LastRequest?.Headers.GetValues("X-StoryForge-Operation").Single());
        Assert.Equal(
            WebhookSigning.SignatureHeader(secret, "1766829600", payload),
            handler.LastRequest?.Headers.GetValues("X-StoryForge-Signature").Single());
        Assert.Equal(payload, handler.LastBody);

        var blocked = await WebhookHttpTransport.SendSignedPostAsync(
            client,
            new WebhookSignedPostRequest(
                new Uri("https://hooks.example.com/events"),
                payload, "1766829600", secret, "delivery-key-1", null,
                TimeSpan.FromSeconds(2)),
            Private,
            CancellationToken.None);
        Assert.True(blocked.Blocked);
        Assert.False(blocked.RequestSent);
        Assert.Equal(1, handler.Calls);

        var redirectHandler = new RecordingHandler(
            HttpStatusCode.Found,
            new Dictionary<string, string> { ["Location"] = "https://evil.example/" });
        using var redirectClient = new HttpClient(redirectHandler);
        var redirected = await WebhookHttpTransport.SendSignedPostAsync(
            redirectClient,
            new WebhookSignedPostRequest(
                new Uri("https://hooks.example.com/events"),
                payload, "1766829600", secret, "delivery-key-1", null,
                TimeSpan.FromSeconds(2)),
            Public,
            CancellationToken.None);
        Assert.True(redirected.Redirected);
        Assert.Equal(302, redirected.StatusCode);
        Assert.Equal(1, redirectHandler.Calls);

        using var slowHandler = new SlowHandler();
        using var slowClient = new HttpClient(slowHandler);
        var timedOut = await WebhookHttpTransport.SendSignedPostAsync(
            slowClient,
            new WebhookSignedPostRequest(
                new Uri("https://hooks.example.com/events"),
                payload, "1766829600", secret, "delivery-key-1", null,
                TimeSpan.FromMilliseconds(50)),
            Public,
            CancellationToken.None);
        Assert.True(timedOut.TimedOut);
        Assert.True(timedOut.RequestSent);
        Assert.False(timedOut.Blocked);
    }

    [Fact]
    public void Webhook_rbac_permission_is_human_only_and_route_policy_is_explicit()
    {
        Assert.Contains(RbacPermissions.WebhooksManage, RbacPermissions.All);
        Assert.Contains(RbacPermissions.WebhooksManage, RbacPermissions.OrganizationScoped);
        Assert.DoesNotContain(RbacPermissions.WebhooksManage, RbacPermissions.ProjectScoped);

        Assert.Contains(
            RbacPermissions.WebhooksManage,
            RbacCatalog.PermissionsForRole(RbacRoles.Owner));
        Assert.Contains(
            RbacPermissions.WebhooksManage,
            RbacCatalog.PermissionsForRole(RbacRoles.Administrator));
        foreach (var role in new[]
                 {
                     RbacRoles.Manager,
                     RbacRoles.Contributor,
                     RbacRoles.Viewer,
                 })
        {
            Assert.DoesNotContain(
                RbacPermissions.WebhooksManage,
                RbacCatalog.PermissionsForRole(role));
        }

        foreach (var scope in new[] { "read", "run", "agent", "approve" })
        {
            Assert.DoesNotContain(
                RbacPermissions.WebhooksManage,
                RbacCatalog.PermissionsForScopes([scope]));
        }

        // Human owner/administrator credentials with the admin scope can manage
        // webhooks; Manager/Contributor/Viewer role checks still deny them.
        Assert.Contains(
            RbacPermissions.WebhooksManage,
            RbacCatalog.PermissionsForScopes(["admin"]));

        var routes = new[]
        {
            ("GET", "/api/webhooks/"),
            ("GET", "/api/webhooks/event-catalogue"),
            ("GET", "/api/webhooks/deliveries"),
            ("GET", "/api/webhooks/deliveries/{deliveryId}"),
            ("POST", "/api/webhooks/deliveries/{deliveryId}/retry"),
            ("POST", "/api/webhooks/delivery-exceptions/{exceptionId}/resolve"),
            ("GET", "/api/webhooks/subscriptions"),
            ("POST", "/api/webhooks/subscriptions"),
            ("GET", "/api/webhooks/subscriptions/{subscriptionId}"),
            ("PATCH", "/api/webhooks/subscriptions/{subscriptionId}"),
            ("DELETE", "/api/webhooks/subscriptions/{subscriptionId}"),
            ("GET", "/api/webhooks/subscriptions/{subscriptionId}/secret"),
            ("PUT", "/api/webhooks/subscriptions/{subscriptionId}/secret"),
            ("DELETE", "/api/webhooks/subscriptions/{subscriptionId}/secret"),
            ("GET", "/api/webhooks/inbound-endpoints"),
            ("POST", "/api/webhooks/inbound-endpoints"),
            ("GET", "/api/webhooks/inbound-endpoints/{endpointId}"),
            ("PATCH", "/api/webhooks/inbound-endpoints/{endpointId}"),
            ("DELETE", "/api/webhooks/inbound-endpoints/{endpointId}"),
            ("GET", "/api/webhooks/inbound-endpoints/{endpointId}/secret"),
            ("PUT", "/api/webhooks/inbound-endpoints/{endpointId}/secret"),
            ("DELETE", "/api/webhooks/inbound-endpoints/{endpointId}/secret"),
            ("GET", "/api/webhooks/inbound-receipts"),
            ("GET", "/api/webhooks/inbound-triggers"),
            ("POST", "/api/webhooks/inbound-triggers/{triggerId}/retry"),
        };
        foreach (var (method, pattern) in routes)
        {
            Assert.True(
                RbacRoutePolicy.TryGetRequirement(method, pattern, out var requirement),
                $"{method} {pattern}");
            Assert.Equal(RbacPermissions.WebhooksManage, requirement.Permission);
            Assert.Equal(RbacScopeKind.AnyOrganization, requirement.Kind);
            Assert.True(requirement.HumanOnly, $"{method} {pattern}");
        }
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

    private static void AssertSubscriptionEqual(
        WebhookSubscriptionRecord expected,
        WebhookSubscriptionRecord actual)
    {
        Assert.Equal(expected.OrganizationId, actual.OrganizationId);
        Assert.Equal(expected.SubscriptionId, actual.SubscriptionId);
        Assert.Equal(expected.Name, actual.Name);
        Assert.Equal(expected.ProjectId, actual.ProjectId);
        Assert.Equal(expected.TargetUrl, actual.TargetUrl);
        Assert.Equal(expected.EventTypes, actual.EventTypes);
        Assert.Equal(expected.SchemaVersion, actual.SchemaVersion);
        Assert.Equal(expected.SecretReference, actual.SecretReference);
        Assert.Equal(expected.Status, actual.Status);
        Assert.Equal(expected.Version, actual.Version);
        Assert.Equal(expected.SecretUpdatedAt, actual.SecretUpdatedAt);
        Assert.Equal(expected.CreatedAt, actual.CreatedAt);
        Assert.Equal(expected.UpdatedAt, actual.UpdatedAt);
        Assert.Equal(expected.DeletedAt, actual.DeletedAt);
    }

    private static void AssertEndpointEqual(
        WebhookInboundEndpointRecord expected,
        WebhookInboundEndpointRecord actual)
    {
        Assert.Equal(expected.OrganizationId, actual.OrganizationId);
        Assert.Equal(expected.EndpointId, actual.EndpointId);
        Assert.Equal(expected.Name, actual.Name);
        Assert.Equal(expected.ProjectId, actual.ProjectId);
        Assert.Equal(expected.WorkflowId, actual.WorkflowId);
        Assert.Equal(expected.WorkflowVersion, actual.WorkflowVersion);
        Assert.Equal(expected.ServiceIdentityId, actual.ServiceIdentityId);
        Assert.Equal(expected.InputMappingJson, actual.InputMappingJson);
        Assert.Equal(expected.SecretReference, actual.SecretReference);
        Assert.Equal(expected.Status, actual.Status);
        Assert.Equal(expected.MaxBodyBytes, actual.MaxBodyBytes);
        Assert.Equal(expected.RateLimitPerMinute, actual.RateLimitPerMinute);
        Assert.Equal(expected.ReplayWindowSeconds, actual.ReplayWindowSeconds);
        Assert.Equal(expected.Version, actual.Version);
        Assert.Equal(expected.SecretUpdatedAt, actual.SecretUpdatedAt);
        Assert.Equal(expected.CreatedAt, actual.CreatedAt);
        Assert.Equal(expected.UpdatedAt, actual.UpdatedAt);
        Assert.Equal(expected.DeletedAt, actual.DeletedAt);
    }

    private static WebhookSubscriptionRecord Subscription(
        string organizationId,
        string subscriptionId,
        string name,
        string? projectId,
        DateTimeOffset now) =>
        new(
            organizationId,
            subscriptionId,
            name,
            projectId,
            "https://93.184.216.34/hook",
            ["operation.created", "run.succeeded"],
            1,
            WebhookSecretReferences.ForSubscription(organizationId, subscriptionId),
            WebhookSubscriptionStatuses.Active,
            1,
            null,
            now,
            now,
            null);

    private static WebhookInboundEndpointRecord Endpoint(
        string organizationId,
        string endpointId,
        string name,
        string projectId,
        DateTimeOffset now) =>
        new(
            organizationId,
            endpointId,
            name,
            projectId,
            "workflow_a",
            "1.0.0",
            "svc_a",
            "{\"inputs\":{\"brief\":{\"from\":\"body\",\"path\":\"/brief\"}}}",
            WebhookSecretReferences.ForInboundEndpoint(organizationId, endpointId),
            WebhookInboundEndpointStatuses.Active,
            WebhookLimits.DefaultBodyBytes,
            WebhookLimits.DefaultRateLimitPerMinute,
            WebhookLimits.DefaultReplayWindowSeconds,
            1,
            null,
            now,
            now,
            null);

    private sealed class RecordingHandler : HttpMessageHandler
    {
        private readonly HttpStatusCode _status;
        private readonly Dictionary<string, string> _headers;

        public RecordingHandler(HttpStatusCode status, Dictionary<string, string> headers)
        {
            _status = status;
            _headers = headers;
        }

        public int Calls { get; private set; }

        public HttpRequestMessage? LastRequest { get; private set; }

        public string LastBody { get; private set; } = string.Empty;

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Calls++;
            LastRequest = request;
            LastBody = request.Content is null
                ? string.Empty
                : await request.Content.ReadAsStringAsync(cancellationToken);
            var response = new HttpResponseMessage(_status)
            {
                Content = new StringContent("{\"error\":\"unused\"}", Encoding.UTF8, "application/json"),
            };
            foreach (var pair in _headers)
            {
                response.Headers.TryAddWithoutValidation(pair.Key, pair.Value);
            }

            return response;
        }
    }

    private sealed class SlowHandler : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK);
        }
    }

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "storyforge-webhooks-" + Guid.NewGuid().ToString("N"));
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
