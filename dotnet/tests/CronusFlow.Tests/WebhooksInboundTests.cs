using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using CronusFlow.App.Audit;
using CronusFlow.App.Security;
using CronusFlow.App.Web;
using CronusFlow.App.Web.Webhooks;
using CronusFlow.App.Web.Workflows;
using CronusFlow.Conductor.Projects;
using CronusFlow.Conductor.Workflows;
using CronusFlow.Conductor.Workflows.Runs;
using CronusFlow.Core.Organizations;
using CronusFlow.Core.Webhooks;
using CronusFlow.Webhooks;

namespace CronusFlow.Tests;

/// <summary>
/// #1144 tests: inbound receipts/triggers schema, closed mapping application,
/// receiver check order and signatures, duplicates/conflicts/rate limits,
/// mandatory audit fail-closed and rollback, trigger worker service identity,
/// retry/leases/backoff, history routes, retention and organization purge.
/// </summary>
public sealed class WebhooksInboundTests
{
    private static readonly DateTimeOffset Now =
        new(2026, 12, 27, 10, 0, 0, TimeSpan.Zero);
    private const string Org = "org_local";
    private const string ValidBody =
        "{\"brief\":{\"productName\":\"Build a launch kit\",\"audience\":\"Freelancers\",\"tone\":\"Friendly\"}}";
    private const string Project = "project_1";
    private const string WorkflowId = "freelancer-onboarding-kit";
    private const string WorkflowVersion = "1.0.0";
    private const string InboundSecret = "inbound-test-secret-value";
    private const string MappingJson =
        "{\"inputs\":{\"brief\":{\"from\":\"body\",\"path\":\"/brief\"}}}";
    private const string MappedInputsJson = "{\"brief\":\"hello\"}";

    [Fact]
    public void Schema_includes_receipts_triggers_indexes_and_partial_uniqueness()
    {
        using var temp = new TempDir();
        var store = PersistenceTestSupport.CreateWebhookStore(Path.Combine(temp.Path, "webhooks.db"));
        Assert.Equal(1, store.SchemaVersion);

        using (var connection = new SqliteConnection(
                   $"Data Source={Path.Combine(temp.Path, "webhooks.db")}"))
        {
            connection.Open();
            using var tables = connection.CreateCommand();
            tables.CommandText = """
                SELECT COUNT(*) FROM sqlite_master
                WHERE type = 'table'
                  AND name IN ('webhook_inbound_receipts', 'webhook_inbound_triggers');
                """;
            Assert.Equal(2L, tables.ExecuteScalar());
            using var index = connection.CreateCommand();
            index.CommandText = """
                SELECT COUNT(*) FROM sqlite_master
                WHERE type = 'index'
                  AND name = 'webhook_inbound_receipts_accepted_event';
                """;
            Assert.Equal(1L, index.ExecuteScalar());
        }

        store.CreateInboundEndpoint(Endpoint("whe_schema"));
        var accepted = store.AcceptInboundEvent(
            Org, "whe_schema", "evt_1", Hash("body-a"), 6, MappedInputsJson,
            Project, WorkflowId, WorkflowVersion, "svc_1",
            WebhookIds.InboundTriggerRequestKey("whe_schema", "evt_1"), Now);
        Assert.Equal(WebhookInboundAcceptOutcome.Accepted, accepted.Outcome);

        // Duplicate and rejected rows may reuse the event id; a second accepted
        // row violates the partial unique index.
        var duplicate = store.RecordInboundDuplicateOrConflict(
            Org, "whe_schema", "evt_1", Hash("body-a"), 6, Now.AddSeconds(1));
        Assert.Equal(WebhookInboundAcceptOutcome.Duplicate, duplicate!.Outcome);
        var conflict = store.RecordInboundDuplicateOrConflict(
            Org, "whe_schema", "evt_1", Hash("body-b"), 6, Now.AddSeconds(2));
        Assert.Equal(WebhookInboundAcceptOutcome.Conflict, conflict!.Outcome);
        var rejected = store.RecordInboundRejected(
            Org, "whe_schema", "evt_1", "endpoint.disabled", null, null, Now.AddSeconds(3));
        Assert.Equal(WebhookInboundReceiptStatuses.Rejected, rejected.Status);

        using (var connection = new SqliteConnection(
                   $"Data Source={Path.Combine(temp.Path, "webhooks.db")}"))
        {
            connection.Open();
            using var direct = connection.CreateCommand();
            direct.CommandText = """
                INSERT INTO webhook_inbound_receipts (
                    receipt_id, organization_id, endpoint_id, event_id, status,
                    reason_code, payload_hash, payload_bytes, trigger_id,
                    received_at, expires_at)
                VALUES (
                    'whr_direct', $org, 'whe_schema', 'evt_1', 'accepted',
                    NULL, $hash, 6, 'wht_direct', $now, $expires);
                """;
            direct.Parameters.AddWithValue("$org", Org);
            direct.Parameters.AddWithValue("$hash", Hash("body-a"));
            direct.Parameters.AddWithValue("$now", Now.ToString("O"));
            direct.Parameters.AddWithValue("$expires", Now.AddDays(30).ToString("O"));
            Assert.Throws<SqliteException>(() => direct.ExecuteNonQuery());
        }
    }

    [Fact]
    public void Mapping_applies_pointers_constants_optional_and_size_cap()
    {
        using var body = JsonDocument.Parse("""
            { "customer": { "id": "cus_1", "a/b": "escaped", "m~n": 7 },
              "items": [{ "name": "first" }], "note": null }
            """);
        var declared = new[]
        {
            new WebhookWorkflowInput("customerId", Required: true),
            new WebhookWorkflowInput("slash", Required: true),
            new WebhookWorkflowInput("tilde", Required: true),
            new WebhookWorkflowInput("item", Required: true),
            new WebhookWorkflowInput("source", Required: true),
            new WebhookWorkflowInput("optional", Required: false),
        };
        var mapping = """
            {"inputs":{
              "customerId":{"from":"body","path":"/customer/id"},
              "slash":{"from":"body","path":"/customer/a~1b"},
              "tilde":{"from":"body","path":"/customer/m~0n"},
              "item":{"from":"body","path":"/items/0/name"},
              "source":{"from":"constant","value":"external-webhook"},
              "optional":{"from":"body","path":"/note"}
            }}
            """;
        var applied = WebhookInputMapping.Apply(mapping, body.RootElement, declared);
        using (var mapped = JsonDocument.Parse(applied))
        {
            var root = mapped.RootElement;
            Assert.Equal("cus_1", root.GetProperty("customerId").GetString());
            Assert.Equal("escaped", root.GetProperty("slash").GetString());
            Assert.Equal(7, root.GetProperty("tilde").GetInt32());
            Assert.Equal("first", root.GetProperty("item").GetString());
            Assert.Equal("external-webhook", root.GetProperty("source").GetString());
            Assert.False(root.TryGetProperty("optional", out _));
        }

        var missingRequired = new[]
        {
            new WebhookWorkflowInput("customerId", Required: true),
        };
        Assert.Throws<WebhookValidationException>(() =>
            WebhookInputMapping.Apply(
                """{"inputs":{"customerId":{"from":"body","path":"/missing"}}}""",
                body.RootElement,
                missingRequired));
        Assert.Throws<WebhookValidationException>(() =>
            WebhookInputMapping.Apply(
                """{"inputs":{"customerId":{"from":"body","path":"/note"}}}""",
                body.RootElement,
                missingRequired));
        Assert.Throws<WebhookValidationException>(() =>
            WebhookInputMapping.Apply(
                """{"inputs":{}}""",
                body.RootElement,
                missingRequired));

        var optionalMissing = new[]
        {
            new WebhookWorkflowInput("optional", Required: false),
        };
        Assert.Equal("{}", WebhookInputMapping.Apply(
            """{"inputs":{"optional":{"from":"body","path":"/missing"}}}""",
            body.RootElement,
            optionalMissing));

        var large = JsonDocument.Parse(
            JsonSerializer.Serialize(new { value = new string('x', 17000) })).RootElement;
        Assert.Throws<WebhookValidationException>(() =>
            WebhookInputMapping.Apply(
                """{"inputs":{"value":{"from":"body","path":"/value"}}}""",
                large,
                [new WebhookWorkflowInput("value", Required: true)]));
    }

    [Fact]
    public void Store_dedupe_conflict_rate_trigger_leases_retry_and_cleanup()
    {
        using var temp = new TempDir();
        var store = PersistenceTestSupport.CreateWebhookStore(Path.Combine(temp.Path, "webhooks.db"));
        var created = store.CreateInboundEndpoint(Endpoint("whe_store"));
        var found = store.FindInboundEndpoint("whe_store");
        Assert.NotNull(found);
        Assert.Equal(created.EndpointId, found.EndpointId);
        Assert.Equal(created.OrganizationId, found.OrganizationId);
        Assert.Null(store.FindInboundEndpoint("bad/id"));

        var first = store.AcceptInboundEvent(
            Org, "whe_store", "evt_1", Hash("payload-1"), 9, MappedInputsJson,
            Project, WorkflowId, WorkflowVersion, "svc_1",
            WebhookIds.InboundTriggerRequestKey("whe_store", "evt_1"), Now);
        Assert.Equal(WebhookInboundAcceptOutcome.Accepted, first.Outcome);
        Assert.Equal(first.Trigger!.TriggerId, first.Receipt.TriggerId);
        Assert.Equal(WebhookInboundTriggerStatuses.Pending, first.Trigger.Status);
        Assert.Equal(0, first.Trigger.Attempts);

        var duplicate = store.RecordInboundDuplicateOrConflict(
            Org, "whe_store", "evt_1", Hash("payload-1"), 9, Now.AddSeconds(1))!;
        Assert.Equal(WebhookInboundAcceptOutcome.Duplicate, duplicate.Outcome);
        Assert.Equal(first.Receipt.ReceiptId, duplicate.ExistingReceipt!.ReceiptId);
        Assert.Equal(first.Trigger.TriggerId, duplicate.ExistingReceipt.TriggerId);
        Assert.Equal(first.Trigger.TriggerId, duplicate.ExistingTrigger!.TriggerId);
        Assert.Null(duplicate.Trigger);
        Assert.Equal(2, store.CountRecentInboundReceipts(Org, "whe_store", Now.AddSeconds(-60)));

        var conflict = store.AcceptInboundEvent(
            Org, "whe_store", "evt_1", Hash("payload-2"), 9, MappedInputsJson,
            Project, WorkflowId, WorkflowVersion, "svc_1",
            WebhookIds.InboundTriggerRequestKey("whe_store", "evt_1"), Now.AddSeconds(2));
        Assert.Equal(WebhookInboundAcceptOutcome.Conflict, conflict.Outcome);
        Assert.Equal(WebhookInboundReasons.EventConflict, conflict.Receipt.ReasonCode);
        Assert.Equal(first.Receipt.ReceiptId, conflict.ExistingReceipt!.ReceiptId);

        var rejected = store.RecordInboundRejected(
            Org, "whe_store", null, WebhookInboundReasons.EndpointDisabled,
            null, null, Now.AddSeconds(3));
        Assert.Null(rejected.PayloadHash);
        Assert.Null(rejected.EventId);

        // Claim with a lease; a second worker cannot claim until the lease ends.
        var claim = Assert.Single(store.ClaimDueInboundTriggers(
            "worker_1", Now.AddSeconds(60), Now.AddSeconds(4)));
        Assert.Equal(WebhookInboundTriggerStatuses.Dispatching, claim.Status);
        Assert.Empty(store.ClaimDueInboundTriggers(
            "worker_2", Now.AddSeconds(120), Now.AddSeconds(5)));
        Assert.True(store.ScheduleInboundTriggerRetry(
            Org, claim.TriggerId, "worker_1", 1, "trigger.unavailable",
            "Temporary failure.", Now.AddSeconds(34), Now.AddSeconds(4)));
        var pending = store.GetInboundTrigger(Org, claim.TriggerId)!;
        Assert.Equal(WebhookInboundTriggerStatuses.Pending, pending.Status);
        Assert.Equal(1, pending.Attempts);
        Assert.Equal("trigger.unavailable", pending.LastErrorCode);
        Assert.Empty(store.ClaimDueInboundTriggers(
            "worker_2", Now.AddSeconds(120), Now.AddSeconds(33)));
        Assert.True(store.RevertInboundTriggerRetryForAuditFailure(
            Org, claim.TriggerId, 1, 0, "trigger.unavailable",
            Now.AddSeconds(34), Now.AddSeconds(5), Now.AddSeconds(6)));
        var reverted = store.GetInboundTrigger(Org, claim.TriggerId)!;
        Assert.Equal(0, reverted.Attempts);
        Assert.Equal("audit.unavailable", reverted.LastErrorCode);

        var reclaimed = Assert.Single(store.ClaimDueInboundTriggers(
            "worker_2", Now.AddSeconds(120), Now.AddSeconds(10)));
        Assert.Equal("worker_2", reclaimed.LeaseOwner);
        Assert.True(store.CompleteInboundTriggerSuccess(
            Org, reclaimed.TriggerId, "worker_2", 1, "run_123",
            Now.AddSeconds(11), retentionDays: 60));
        var succeeded = store.GetInboundTrigger(Org, reclaimed.TriggerId)!;
        Assert.Equal(WebhookInboundTriggerStatuses.Succeeded, succeeded.Status);
        Assert.Equal("run_123", succeeded.RunId);
        Assert.Equal(WebhookRetention.ExpiryFrom(Now.AddSeconds(11), 60), succeeded.ExpiresAt);
        Assert.True(store.GetInboundReceipt(Org, first.Receipt.ReceiptId)!.ExpiresAt >=
            succeeded.ExpiresAt);

        // Only failed triggers can be manually retried; retry keeps the id and key.
        Assert.Throws<WebhookConflictException>(() =>
            store.RetryFailedInboundTrigger(Org, reclaimed.TriggerId, Now.AddSeconds(12)));
        var second = store.AcceptInboundEvent(
            Org, "whe_store", "evt_2", Hash("payload-3"), 9, MappedInputsJson,
            Project, WorkflowId, WorkflowVersion, "svc_1",
            WebhookIds.InboundTriggerRequestKey("whe_store", "evt_2"), Now.AddSeconds(20));
        var failClaim = store.ClaimDueInboundTriggers(
                "worker_3", Now.AddSeconds(90), Now.AddSeconds(21))
            .Single(item => item.TriggerId == second.Trigger!.TriggerId);
        Assert.True(store.FailInboundTrigger(
            Org, failClaim.TriggerId, "worker_3", 5, "trigger.unavailable",
            "Refused.", Now.AddSeconds(22), retentionDays: 30));
        var failed = store.GetInboundTrigger(Org, failClaim.TriggerId)!;
        Assert.Equal(WebhookInboundTriggerStatuses.Failed, failed.Status);
        var retried = store.RetryFailedInboundTrigger(
            Org, failClaim.TriggerId, Now.AddSeconds(23))!;
        Assert.Equal(failClaim.TriggerId, retried.TriggerId);
        Assert.Equal(failClaim.RequestKey, retried.RequestKey);
        Assert.Equal(0, retried.Attempts);
        Assert.Equal(WebhookInboundTriggerStatuses.Pending, retried.Status);

        // History lists are scoped, filtered and cursor-paged.
        var page1 = store.ListInboundReceipts(
            Org, new WebhookInboundReceiptFilter(EndpointId: "whe_store", Limit: 2));
        Assert.Equal(2, page1.Items.Count);
        Assert.NotNull(page1.NextCursor);
        var page2 = store.ListInboundReceipts(
            Org,
            new WebhookInboundReceiptFilter(
                EndpointId: "whe_store", Cursor: page1.NextCursor, Limit: 2));
        Assert.NotEmpty(page2.Items);
        Assert.Empty(store.ListInboundReceipts("org_other").Items);
        Assert.NotNull(store.ListInboundTriggers(
            Org, new WebhookInboundTriggerFilter(EndpointId: "whe_store")).Items[0].TriggerId);
        Assert.Empty(store.ListInboundTriggers("org_other").Items);
        Assert.Throws<WebhookValidationException>(() =>
            store.ListInboundReceipts(
                Org, new WebhookInboundReceiptFilter(Status: "bogus")));
        Assert.Throws<WebhookValidationException>(() =>
            store.ListInboundTriggers(
                Org, new WebhookInboundTriggerFilter(Status: "bogus")));

        // Cleanup keeps pending work and its receipt/endpoint, removes expired
        // terminal history, then lets a deleted endpoint purge.
        store.DeleteInboundEndpoint(Org, "whe_store", created.Version, Now.AddSeconds(30));
        Assert.Null(store.FindInboundEndpoint("whe_store"));
        Assert.NotNull(store.GetInboundEndpoint(Org, "whe_store", includeDeleted: true));
        var future = Now.AddDays(70);
        var purged = store.PurgeExpired(future, retentionDays: 30);
        Assert.True(purged > 0);
        Assert.Null(store.GetInboundReceipt(Org, first.Receipt.ReceiptId));
        Assert.Null(store.GetInboundReceipt(Org, rejected.ReceiptId));
        Assert.NotNull(store.GetInboundReceipt(Org, second.Receipt.ReceiptId));
        Assert.NotNull(store.GetInboundTrigger(Org, retried.TriggerId));
        Assert.NotNull(store.GetInboundEndpoint(Org, "whe_store", includeDeleted: true));
        var due = Assert.Single(store.ClaimDueInboundTriggers(
            "worker_4", future.AddMinutes(2), future.AddSeconds(1)));
        Assert.Equal(retried.TriggerId, due.TriggerId);

        // Complete the pending trigger, then cleanup removes trigger, receipt and
        // the soft-deleted endpoint.
        Assert.True(store.CompleteInboundTriggerSuccess(
            Org, retried.TriggerId, "worker_4", due.Attempts + 1, "run_456",
            future, retentionDays: 30));
        var cleanupTime = future.AddDays(31);
        Assert.True(store.PurgeExpired(cleanupTime, retentionDays: 30) > 0);
        Assert.Null(store.GetInboundTrigger(Org, retried.TriggerId));
        Assert.Null(store.GetInboundReceipt(Org, second.Receipt.ReceiptId));
        Assert.Null(store.GetInboundEndpoint(Org, "whe_store", includeDeleted: true));

        store.CreateInboundEndpoint(Endpoint("whe_purge"));
        store.AcceptInboundEvent(
            Org, "whe_purge", "evt_purge", Hash("payload"), 7, MappedInputsJson,
            Project, WorkflowId, WorkflowVersion, "svc_1",
            WebhookIds.InboundTriggerRequestKey("whe_purge", "evt_purge"), Now);
        store.PurgeOrganization(Org);
        Assert.Empty(store.ListInboundReceipts(Org).Items);
        Assert.Empty(store.ListInboundTriggers(Org).Items);
    }

    [Fact]
    public async Task Store_concurrent_rate_limit_allows_only_the_configured_cap()
    {
        using var temp = new TempDir();
        var path = Path.Combine(temp.Path, "webhooks.db");
        var setup = PersistenceTestSupport.CreateWebhookStore(path);
        setup.CreateInboundEndpoint(Endpoint("whe_concurrent"));
        var stores = Enumerable.Range(0, 8)
            .Select(_ => PersistenceTestSupport.CreateWebhookStore(path))
            .ToArray();
        var results = new System.Collections.Concurrent.ConcurrentBag<string>();
        var tasks = Enumerable.Range(0, 8).Select(index => Task.Run(() =>
        {
            try
            {
                stores[index].AcceptInboundEvent(
                    Org,
                    "whe_concurrent",
                    $"evt_concurrent_{index}",
                    Hash($"concurrent-{index}"),
                    6,
                    MappedInputsJson,
                    Project,
                    WorkflowId,
                    WorkflowVersion,
                    "svc_1",
                    WebhookIds.InboundTriggerRequestKey(
                        "whe_concurrent", $"evt_concurrent_{index}"),
                    Now,
                    rateLimitPerMinute: 2);
                results.Add("ok");
            }
            catch (WebhookRateLimitedException)
            {
                results.Add("limited");
            }
        })).ToArray();
        await Task.WhenAll(tasks);

        Assert.Equal(2, results.Count(result => result == "ok"));
        Assert.Equal(6, results.Count(result => result == "limited"));
        Assert.Equal(
            2, setup.CountRecentInboundReceipts(Org, "whe_concurrent", Now.AddSeconds(-60)));
        Assert.Equal(
            2, setup.ListInboundTriggers(
                Org, new WebhookInboundTriggerFilter(EndpointId: "whe_concurrent")).Items.Count);
    }

    [Fact]
    public void Store_rate_limit_is_atomic_with_receipt_insert_and_audit_failure_rolls_back()
    {
        using var temp = new TempDir();
        var store = PersistenceTestSupport.CreateWebhookStore(Path.Combine(temp.Path, "webhooks.db"));
        store.CreateInboundEndpoint(Endpoint("whe_limit"));

        // The rate limit is checked in the same write transaction as the
        // receipt insert, so a request that loses the race writes nothing.
        var first = store.AcceptInboundEvent(
            Org, "whe_limit", "evt_limit_1", Hash("one"), 3, MappedInputsJson,
            Project, WorkflowId, WorkflowVersion, "svc_1",
            WebhookIds.InboundTriggerRequestKey("whe_limit", "evt_limit_1"), Now,
            rateLimitPerMinute: 1);
        Assert.Equal(WebhookInboundAcceptOutcome.Accepted, first.Outcome);
        Assert.Throws<WebhookRateLimitedException>(() =>
            store.AcceptInboundEvent(
                Org, "whe_limit", "evt_limit_2", Hash("two"), 3, MappedInputsJson,
                Project, WorkflowId, WorkflowVersion, "svc_1",
                WebhookIds.InboundTriggerRequestKey("whe_limit", "evt_limit_2"),
                Now.AddSeconds(1), rateLimitPerMinute: 1));
        Assert.Throws<WebhookRateLimitedException>(() =>
            store.RecordInboundRejected(
                Org, "whe_limit", "evt_limit_3", WebhookInboundReasons.SignatureInvalid,
                null, null, Now.AddSeconds(2), rateLimitPerMinute: 1));
        Assert.Throws<WebhookRateLimitedException>(() =>
            store.RecordInboundDuplicateOrConflict(
                Org, "whe_limit", "evt_limit_1", Hash("one"), 3,
                Now.AddSeconds(3), rateLimitPerMinute: 1));
        Assert.Equal(
            1, store.CountRecentInboundReceipts(Org, "whe_limit", Now.AddSeconds(-60)));

        // A failed mandatory audit callback rolls back the receipt and trigger
        // before the worker can claim them.
        store.CreateInboundEndpoint(Endpoint("whe_rollback"));
        Assert.Throws<InvalidOperationException>(() =>
            store.AcceptInboundEvent(
                Org, "whe_rollback", "evt_rollback", Hash("rollback"), 8,
                MappedInputsJson, Project, WorkflowId, WorkflowVersion, "svc_1",
                WebhookIds.InboundTriggerRequestKey("whe_rollback", "evt_rollback"), Now,
                beforeCommit: _ => throw new InvalidOperationException("audit failed")));
        Assert.Empty(store.ListInboundReceipts(
            Org, new WebhookInboundReceiptFilter(EndpointId: "whe_rollback")).Items);
        Assert.Empty(store.ListInboundTriggers(
            Org, new WebhookInboundTriggerFilter(EndpointId: "whe_rollback")).Items);

        // The same callback rollback protects manual trigger retry.
        var claimed = store.ClaimDueInboundTriggers(
            "worker_audit", Now.AddMinutes(1), Now).Single();
        Assert.True(store.FailInboundTrigger(
            Org, claimed.TriggerId, "worker_audit", 1,
            WebhookInboundReasons.TriggerUnavailable, null, Now.AddSeconds(1)));
        Assert.Throws<InvalidOperationException>(() =>
            store.RetryFailedInboundTrigger(
                Org, claimed.TriggerId, Now.AddSeconds(2),
                beforeCommit: _ => throw new InvalidOperationException("audit failed")));
        var unchanged = store.GetInboundTrigger(Org, claimed.TriggerId)!;
        Assert.Equal(WebhookInboundTriggerStatuses.Failed, unchanged.Status);
        Assert.Equal(1, unchanged.Attempts);
    }

    [Fact]
    public async Task Receiver_fails_closed_when_audit_is_unavailable_and_records_nothing()
    {
        using var temp = new TempDir();
        var store = PersistenceTestSupport.CreateWebhookStore(Path.Combine(temp.Path, "webhooks.db"));
        store.CreateInboundEndpoint(Endpoint("whe_audit"));
        var vault = new FakeVault();
        vault.Secrets[$"inbound/{Org}/whe_audit"] = InboundSecret;
        var receiver = new WebhooksInboundReceiver(
            store,
            vault,
            new WorkflowCatalog(RepositoryPath("workflows")),
            new WebhooksAuditRecorder(null),
            () => Now);
        var body = "{\"brief\":\"hello\"}";
        var context = ContextForInbound("POST", body, "evt_audit", Now);
        var result = await receiver.HandleAsync(context, "whe_audit", CancellationToken.None);
        Assert.Equal(StatusCodes.Status503ServiceUnavailable, await StatusOf(result));
        Assert.Empty(store.ListInboundReceipts(Org).Items);
        Assert.Empty(store.ListInboundTriggers(Org).Items);
    }

    [Fact]
    public async Task Receiver_rejects_disabled_and_deleted_endpoints_with_403_and_no_ids()
    {
        using var temp = new TempDir();
        var store = PersistenceTestSupport.CreateWebhookStore(Path.Combine(temp.Path, "webhooks.db"));
        var audit = new WebhooksAuditRecorder(new AuditTrail(
            new AuditService(new AuditStore(Path.Combine(temp.Path, "audit.db")))));
        var receiver = new WebhooksInboundReceiver(
            store,
            new FakeVault(),
            new WorkflowCatalog(RepositoryPath("workflows")),
            audit,
            () => Now);

        var created = store.CreateInboundEndpoint(Endpoint("whe_disabled"));
        store.UpdateInboundEndpoint(
            Org,
            "whe_disabled",
            new WebhookInboundEndpointUpdate(
                null, null, null, null, null, null, "disabled", null, null, null),
            created.Version,
            Now);
        var disabled = await receiver.HandleAsync(
            ContextForInbound("POST", "", "evt_disabled", Now),
            "whe_disabled",
            CancellationToken.None);
        Assert.Equal(StatusCodes.Status403Forbidden, await StatusOf(disabled));

        var live = store.CreateInboundEndpoint(Endpoint("whe_deleted"));
        var deleted = store.DeleteInboundEndpoint(
            Org, "whe_deleted", live.Version, Now.AddSeconds(1))!;
        Assert.Equal(WebhookInboundEndpointStatuses.Deleted, deleted.Status);
        var deletedResult = await receiver.HandleAsync(
            ContextForInbound("POST", "", "evt_deleted", Now.AddSeconds(2)),
            "whe_deleted",
            CancellationToken.None);
        Assert.Equal(StatusCodes.Status403Forbidden, await StatusOf(deletedResult));

        var receipts = store.ListInboundReceipts(Org).Items
            .Where(receipt => receipt.Status == WebhookInboundReceiptStatuses.Rejected)
            .ToArray();
        Assert.Equal(2, receipts.Length);
        Assert.All(receipts, receipt =>
        {
            Assert.Equal(WebhookInboundReasons.EndpointDisabled, receipt.ReasonCode);
            Assert.Null(receipt.TriggerId);
        });
        Assert.Empty(store.ListInboundTriggers(Org).Items);
    }

    [Fact]
    public async Task Trigger_worker_uses_service_identity_request_key_retry_and_audit()
    {
        using var temp = new TempDir();
        var kit = CreateWorkerKit(temp.Path);
        var trigger = kit.Accept("whe_worker", "evt_worker");
        var clock = Now;
        var starter = new FakeRunStarter(
            _ => HostRunStartOutcome.Refused(Results.StatusCode(
                StatusCodes.Status503ServiceUnavailable)),
            _ => HostRunStartOutcome.Started(
                new WorkflowRunStartResponseDto("run_123", WorkflowRunStatuses.Queued, null, false)));
        var worker = new WebhooksInboundTriggerWorker(
            kit.Store,
            starter,
            kit.Projects,
            kit.Rbac,
            kit.Catalog,
            kit.Audit,
            () => clock,
            leaseDuration: TimeSpan.FromSeconds(60),
            initialRetryDelay: TimeSpan.FromSeconds(30),
            maxRetryBackoff: TimeSpan.FromSeconds(900),
            maxAttempts: 5,
            retentionDays: 30);

        Assert.Equal(1, await worker.DispatchOnceAsync());
        var afterFirst = kit.Store.GetInboundTrigger(kit.OrganizationId, trigger.TriggerId)!;
        Assert.Equal(WebhookInboundTriggerStatuses.Pending, afterFirst.Status);
        Assert.Equal(1, afterFirst.Attempts);
        Assert.Equal(Now.AddSeconds(30), afterFirst.NextAttemptAt);
        Assert.Single(starter.Calls);
        Assert.Equal(trigger.RequestKey, starter.Commands[0].RequestKey);

        clock = Now.AddSeconds(31);
        Assert.Equal(1, await worker.DispatchOnceAsync());
        var succeeded = kit.Store.GetInboundTrigger(kit.OrganizationId, trigger.TriggerId)!;
        Assert.Equal(WebhookInboundTriggerStatuses.Succeeded, succeeded.Status);
        Assert.Equal(2, succeeded.Attempts);
        Assert.Equal("run_123", succeeded.RunId);
        Assert.Equal(2, starter.Calls.Count);
        Assert.Equal(trigger.RequestKey, starter.Commands[1].RequestKey);
        Assert.Equal(trigger.RequestKey, starter.Commands[0].RequestKey);
        Assert.Equal($"webhook:{trigger.TriggerId}", starter.RequestIds[1]);

        var actor = starter.Actors[1];
        Assert.Equal(RbacPrincipal.ServiceType, actor.ActorType);
        Assert.Equal(kit.ServiceIdentityId, actor.ActorId);
        Assert.Equal(kit.ServiceIdentityId, actor.ServiceIdentityId);
        Assert.Equal(kit.ServiceIdentityName, actor.Name);
        Assert.Equal(["read", "run"], actor.Scopes);
        Assert.Equal(kit.OrganizationId, actor.OrganizationId);
        var command = starter.Commands[1];
        Assert.Equal(kit.ProjectId, command.ProjectId);
        Assert.Equal(WorkflowId, command.WorkflowId);
        Assert.Equal(WorkflowVersion, command.Version);
        Assert.Equal("hello", command.Inputs!.Value.GetProperty("brief").GetString());
        Assert.Null(command.Provider);
        Assert.Null(command.Model);
        Assert.Null(command.Connections);

        // Audit trail carries safe trigger events and never mapped input values.
        using var audit = new SqliteConnection(
            $"Data Source={Path.Combine(temp.Path, "audit.db")}");
        audit.Open();
        using var auditCommand = audit.CreateCommand();
        auditCommand.CommandText = """
            SELECT event_type, metadata_json FROM audit_events
            WHERE event_type LIKE 'webhook.trigger.%'
            ORDER BY sequence;
            """;
        using var reader = auditCommand.ExecuteReader();
        var events = new List<(string Type, string Metadata)>();
        while (reader.Read())
        {
            events.Add((reader.GetString(0), reader.GetString(1)));
            Assert.DoesNotContain("hello", reader.GetString(1), StringComparison.Ordinal);
            Assert.DoesNotContain(InboundSecret, reader.GetString(1), StringComparison.Ordinal);
        }

        Assert.Contains(events, item => item.Type == "webhook.trigger.failed");
        Assert.Contains(events, item => item.Type == "webhook.trigger.dispatched");

        // A succeeded trigger cannot be retried.
        Assert.Throws<WebhookConflictException>(() =>
            kit.Store.RetryFailedInboundTrigger(kit.OrganizationId, trigger.TriggerId, clock));
    }

    [Fact]
    public async Task Trigger_worker_final_failure_manual_retry_and_disabled_endpoint()
    {
        using var temp = new TempDir();
        var kit = CreateWorkerKit(temp.Path);
        var trigger = kit.Accept("whe_final", "evt_final");
        var starter = new FakeRunStarter(
            _ => HostRunStartOutcome.Refused(
                Results.BadRequest(new WorkflowErrorResponseDto("bad", []))));
        var worker = new WebhooksInboundTriggerWorker(
            kit.Store, starter, kit.Projects, kit.Rbac, kit.Catalog, kit.Audit,
            () => Now, maxAttempts: 5, retentionDays: 30);
        Assert.Equal(1, await worker.DispatchOnceAsync());
        var failed = kit.Store.GetInboundTrigger(kit.OrganizationId, trigger.TriggerId)!;
        Assert.Equal(WebhookInboundTriggerStatuses.Failed, failed.Status);
        Assert.Equal(1, failed.Attempts);
        Assert.Equal(WebhookInboundReasons.TriggerUnavailable, failed.LastErrorCode);

        var retried = kit.Store.RetryFailedInboundTrigger(
            kit.OrganizationId, trigger.TriggerId, Now.AddSeconds(5))!;
        Assert.Equal(trigger.TriggerId, retried.TriggerId);
        Assert.Equal(trigger.RequestKey, retried.RequestKey);
        Assert.Equal(0, retried.Attempts);
        Assert.Equal(WebhookInboundTriggerStatuses.Pending, retried.Status);

        var second = kit.Accept("whe_final_disabled", "evt_disabled");
        var endpoint = kit.Store.GetInboundEndpoint(kit.OrganizationId, "whe_final_disabled")!;
        kit.Store.UpdateInboundEndpoint(
            kit.OrganizationId,
            "whe_final_disabled",
            new WebhookInboundEndpointUpdate(
                null, null, null, null, null, null, "disabled", null, null, null),
            endpoint.Version,
            Now.AddSeconds(10));
        var callsBefore = starter.Calls.Count;
        Assert.Equal(1, await worker.DispatchOnceAsync());
        var disabled = kit.Store.GetInboundTrigger(kit.OrganizationId, second.TriggerId)!;
        Assert.Equal(WebhookInboundTriggerStatuses.Failed, disabled.Status);
        Assert.Equal(WebhookInboundReasons.EndpointDisabled, disabled.LastErrorCode);
        Assert.Equal(callsBefore, starter.Calls.Count);
    }

    [Fact]
    public async Task Trigger_worker_reverts_success_to_pending_when_audit_fails()
    {
        using var temp = new TempDir();
        var kit = CreateWorkerKit(temp.Path);
        var trigger = kit.Accept("whe_noaudit", "evt_noaudit");
        var starter = new FakeRunStarter(
            _ => HostRunStartOutcome.Started(
                new WorkflowRunStartResponseDto("run_9", WorkflowRunStatuses.Queued, null, false)));
        var worker = new WebhooksInboundTriggerWorker(
            kit.Store, starter, kit.Projects, kit.Rbac, kit.Catalog,
            audit: null, () => Now, retentionDays: 30);
        Assert.Equal(1, await worker.DispatchOnceAsync());
        var reverted = kit.Store.GetInboundTrigger(kit.OrganizationId, trigger.TriggerId)!;
        Assert.Equal(WebhookInboundTriggerStatuses.Pending, reverted.Status);
        Assert.Equal(0, reverted.Attempts);
        Assert.Null(reverted.RunId);
        Assert.Equal("audit.unavailable", reverted.LastErrorCode);
    }

    [Fact]
    public async Task Trigger_worker_releases_claim_when_host_stops_during_start()
    {
        using var temp = new TempDir();
        var kit = CreateWorkerKit(temp.Path);
        var trigger = kit.Accept("whe_cancel", "evt_cancel");
        using var cts = new CancellationTokenSource();
        var starter = new CancellingRunStarter(cts);
        var worker = new WebhooksInboundTriggerWorker(
            kit.Store, starter, kit.Projects, kit.Rbac, kit.Catalog, kit.Audit,
            () => Now, maxAttempts: 5, retentionDays: 30);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => worker.DispatchOnceAsync(cts.Token));
        Assert.Equal(1, starter.Calls);
        var released = kit.Store.GetInboundTrigger(kit.OrganizationId, trigger.TriggerId)!;
        Assert.Equal(WebhookInboundTriggerStatuses.Pending, released.Status);
        Assert.Equal(0, released.Attempts);
        Assert.Null(released.LeaseOwner);
        Assert.Null(released.LeaseExpiresAt);
        Assert.Equal("trigger.cancelled", released.LastErrorCode);
        Assert.Equal(Now.AddSeconds(1), released.NextAttemptAt);
    }

    [Fact]
    public async Task Trigger_worker_rechecks_changed_target_and_inactive_identity_before_start()
    {
        using var temp = new TempDir();
        var kit = CreateWorkerKit(temp.Path);
        var starter = new FakeRunStarter(
            _ => HostRunStartOutcome.Started(
                new WorkflowRunStartResponseDto("run_recheck", WorkflowRunStatuses.Queued, null, false)));
        var worker = new WebhooksInboundTriggerWorker(
            kit.Store, starter, kit.Projects, kit.Rbac, kit.Catalog, kit.Audit,
            () => Now, maxAttempts: 5, retentionDays: 30);

        var changed = kit.Accept("whe_changed_target", "evt_changed");
        var endpoint = kit.Store.GetInboundEndpoint(kit.OrganizationId, "whe_changed_target")!;
        kit.Store.UpdateInboundEndpoint(
            kit.OrganizationId,
            "whe_changed_target",
            new WebhookInboundEndpointUpdate(
                null, null, null, null, "svc_changed", null, null, null, null, null),
            endpoint.Version,
            Now.AddSeconds(1));
        Assert.Equal(1, await worker.DispatchOnceAsync());
        var changedResult = kit.Store.GetInboundTrigger(
            kit.OrganizationId, changed.TriggerId)!;
        Assert.Equal(WebhookInboundTriggerStatuses.Failed, changedResult.Status);
        Assert.Equal(WebhookInboundReasons.TriggerUnavailable, changedResult.LastErrorCode);
        Assert.Empty(starter.Calls);

        var inactive = kit.Accept("whe_inactive_identity", "evt_inactive");
        Assert.True(kit.Rbac.Store.SetServiceIdentityStatus(
            kit.OrganizationId, kit.ServiceIdentityId, "disabled", revokeTokens: true));
        Assert.Equal(1, await worker.DispatchOnceAsync());
        var inactiveResult = kit.Store.GetInboundTrigger(
            kit.OrganizationId, inactive.TriggerId)!;
        Assert.Equal(WebhookInboundTriggerStatuses.Failed, inactiveResult.Status);
        Assert.Equal(WebhookInboundReasons.TriggerUnavailable, inactiveResult.LastErrorCode);
        Assert.Empty(starter.Calls);
    }

    [Fact]
    public async Task Trigger_worker_reverts_retry_and_final_failure_when_audit_fails()
    {
        using var temp = new TempDir();
        var kit = CreateWorkerKit(temp.Path);
        var trigger = kit.Accept("whe_auditfail", "evt_auditfail");
        var starter = new FakeRunStarter(
            _ => HostRunStartOutcome.Refused(Results.StatusCode(
                StatusCodes.Status503ServiceUnavailable)));
        var worker = new WebhooksInboundTriggerWorker(
            kit.Store, starter, kit.Projects, kit.Rbac, kit.Catalog,
            audit: null, () => Now, initialRetryDelay: TimeSpan.FromSeconds(30),
            maxAttempts: 5, retentionDays: 30);

        // A retry schedule reverts to pending at the prior attempt count when
        // audit fails.
        Assert.Equal(1, await worker.DispatchOnceAsync());
        var retryReverted = kit.Store.GetInboundTrigger(kit.OrganizationId, trigger.TriggerId)!;
        Assert.Equal(WebhookInboundTriggerStatuses.Pending, retryReverted.Status);
        Assert.Equal(0, retryReverted.Attempts);
        Assert.Equal("audit.unavailable", retryReverted.LastErrorCode);
        Assert.Equal(Now.AddSeconds(1), retryReverted.NextAttemptAt);

        // A terminal failure also reverts to pending without a completed time
        // when audit fails.
        var finalTrigger = kit.Accept("whe_auditfinal", "evt_auditfinal");
        var finalWorker = new WebhooksInboundTriggerWorker(
            kit.Store, starter, kit.Projects, kit.Rbac, kit.Catalog,
            audit: null, () => Now, maxAttempts: 1, retentionDays: 30);
        Assert.Equal(1, await finalWorker.DispatchOnceAsync());
        var finalReverted = kit.Store.GetInboundTrigger(
            kit.OrganizationId, finalTrigger.TriggerId)!;
        Assert.Equal(WebhookInboundTriggerStatuses.Pending, finalReverted.Status);
        Assert.Equal(0, finalReverted.Attempts);
        Assert.Equal("audit.unavailable", finalReverted.LastErrorCode);
        Assert.Null(finalReverted.CompletedAt);
    }

    [Fact]
    public async Task Host_receiver_enforces_order_signature_dedupe_conflict_rate_and_history()
    {
        using var data = new TempDir();
        var vaultStore = new FakeVaultStore();
        using var runtimeClient = new HttpClient(
            new FakeVaultHandler(vaultStore, "runtime-admin-token"),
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

        string projectId;
        using (var project = await client.PostAsJsonAsync(
                   "/api/projects", new { name = "Inbound receiver project" }))
        {
            Assert.Equal(HttpStatusCode.Created, project.StatusCode);
            using var json = JsonDocument.Parse(await project.Content.ReadAsStringAsync());
            projectId = json.RootElement.GetProperty("projectId").GetString()!;
        }

        string serviceIdentityId;
        using (var identity = await client.PostAsJsonAsync(
                   "/api/organizations/org_local/service-identities",
                   new
                   {
                       name = "Inbound receiver service",
                       roles = new[] { "contributor" },
                       scopes = new[] { "run" },
                   }))
        {
            Assert.Equal(HttpStatusCode.Created, identity.StatusCode);
            using var json = JsonDocument.Parse(await identity.Content.ReadAsStringAsync());
            serviceIdentityId = json.RootElement.GetProperty("serviceIdentityId").GetString()!;
        }

        using (var assign = await SendAsync(
                   client,
                   HttpMethod.Put,
                   $"/api/projects/{projectId}/service-identities/{serviceIdentityId}",
                   new { roles = new[] { "contributor" } },
                   "inbound-assign-" + Guid.NewGuid().ToString("N")))
        {
            Assert.Equal(HttpStatusCode.OK, assign.StatusCode);
        }

        var endpointId = await CreateEndpointAsync(
            client, "Receiver endpoint", projectId, serviceIdentityId,
            rateLimitPerMinute: 20);
        vaultStore.Secrets[$"inbound/org_local/{endpointId}"] = InboundSecret;
        var receivedBefore = await CountReceiptsAsync(data.Path, endpointId);
        var auditBefore = await CountInboundAuditAsync(data.Path);

        // Unknown endpoint: generic 404, no receipt, no audit.
        using (var unknown = await PostInboundAsync(
                   client, "whe_unknown_endpoint_000000000000", "evt_unknown",
                   "{\"brief\":\"hello\"}", Now))
        {
            Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        }

        Assert.Equal(receivedBefore, await CountReceiptsAsync(data.Path, endpointId));
        Assert.Equal(auditBefore, await CountInboundAuditAsync(data.Path));

        // Signed accepted event.
        var body = ValidBody;
        string acceptedReceiptId;
        string acceptedTriggerId;
        using (var accepted = await PostInboundAsync(
                   client, endpointId, "evt_1", body, DateTimeOffset.UtcNow))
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
            acceptedReceiptId = json.RootElement.GetProperty("receiptId").GetString()!;
            acceptedTriggerId = json.RootElement.GetProperty("triggerId").GetString()!;
            Assert.StartsWith("whr_", acceptedReceiptId, StringComparison.Ordinal);
            Assert.StartsWith("wht_", acceptedTriggerId, StringComparison.Ordinal);
        }

        // History APIs expose safe receipts and triggers, never mapped inputs.
        using (var receipts = await client.GetAsync(
                   $"/api/webhooks/inbound-receipts?endpointId={endpointId}"))
        {
            var text = await receipts.Content.ReadAsStringAsync();
            Assert.Equal(HttpStatusCode.OK, receipts.StatusCode);
            Assert.DoesNotContain("Build a launch kit", text, StringComparison.Ordinal);
            Assert.DoesNotContain(InboundSecret, text, StringComparison.Ordinal);
            using var json = JsonDocument.Parse(text);
            var item = json.RootElement.GetProperty("items").EnumerateArray()
                .Single(entry => entry.GetProperty("receiptId").GetString() == acceptedReceiptId);
            Assert.Equal("accepted", item.GetProperty("status").GetString());
            Assert.Equal(acceptedTriggerId, item.GetProperty("triggerId").GetString());
            Assert.Equal("evt_1", item.GetProperty("eventId").GetString());
        }

        using (var triggers = await client.GetAsync(
                   $"/api/webhooks/inbound-triggers?endpointId={endpointId}"))
        {
            var text = await triggers.Content.ReadAsStringAsync();
            Assert.Equal(HttpStatusCode.OK, triggers.StatusCode);
            Assert.DoesNotContain("Build a launch kit", text, StringComparison.Ordinal);
            Assert.DoesNotContain("mappedInputs", text, StringComparison.Ordinal);
            using var json = JsonDocument.Parse(text);
            var item = json.RootElement.GetProperty("items").EnumerateArray()
                .Single(entry => entry.GetProperty("triggerId").GetString() == acceptedTriggerId);
            Assert.Equal("evt_1", item.GetProperty("eventId").GetString());
            Assert.False(item.TryGetProperty("mappedInputsJson", out _));
        }

        // The real host worker starts a run through the host run boundary with
        // the endpoint service identity and the deterministic request key.
        string? runId = null;
        var deadline = DateTimeOffset.UtcNow.AddSeconds(15);
        while (DateTimeOffset.UtcNow < deadline)
        {
            using var triggers = await client.GetAsync(
                $"/api/webhooks/inbound-triggers?endpointId={endpointId}");
            using var json = JsonDocument.Parse(await triggers.Content.ReadAsStringAsync());
            var item = json.RootElement.GetProperty("items").EnumerateArray()
                .Single(entry => entry.GetProperty("triggerId").GetString() == acceptedTriggerId);
            var status = item.GetProperty("status").GetString();
            if (status == WebhookInboundTriggerStatuses.Succeeded)
            {
                runId = item.GetProperty("runId").GetString();
                Assert.Equal(
                    WebhookIds.InboundTriggerRequestKey(endpointId, "evt_1"),
                    item.GetProperty("requestKey").GetString());
                break;
            }

            Assert.NotEqual(WebhookInboundTriggerStatuses.Failed, status);
            await Task.Delay(200);
        }

        Assert.NotNull(runId);
        using (var run = await client.GetAsync($"/api/runs/{runId}"))
        {
            Assert.Equal(HttpStatusCode.OK, run.StatusCode);
            using var json = JsonDocument.Parse(await run.Content.ReadAsStringAsync());
            Assert.Equal(
                serviceIdentityId,
                json.RootElement.GetProperty("executingServiceIdentityId").GetString());
        }

        // Same event and payload: 200 duplicate with the existing accepted ids.
        using (var duplicate = await PostInboundAsync(
                   client, endpointId, "evt_1", body, DateTimeOffset.UtcNow))
        {
            var text = await duplicate.Content.ReadAsStringAsync();
            Assert.Equal(HttpStatusCode.OK, duplicate.StatusCode);
            using var json = JsonDocument.Parse(text);
            Assert.True(json.RootElement.GetProperty("accepted").GetBoolean());
            Assert.True(json.RootElement.GetProperty("duplicate").GetBoolean());
            Assert.Equal(acceptedReceiptId, json.RootElement.GetProperty("receiptId").GetString());
            Assert.Equal(acceptedTriggerId, json.RootElement.GetProperty("triggerId").GetString());
        }

        // Same event id, different payload: 409 conflict with no ids in response.
        using (var conflict = await PostInboundAsync(
                   client, endpointId, "evt_1",
                   "{\"brief\":{\"productName\":\"Different payload\",\"audience\":\"A\",\"tone\":\"B\"}}",
                   DateTimeOffset.UtcNow))
        {
            var text = await conflict.Content.ReadAsStringAsync();
            Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
            Assert.DoesNotContain(acceptedReceiptId, text, StringComparison.Ordinal);
            Assert.DoesNotContain(acceptedTriggerId, text, StringComparison.Ordinal);
            Assert.DoesNotContain("Different payload", text, StringComparison.Ordinal);
        }

        // The failed-only retry route resets a failed trigger with the same
        // trigger id and request key, replays idempotently, starts a real run
        // after retry, and rejects non-failed or missing triggers.
        var retryEndpointId = await CreateEndpointAsync(
            client, "Retry endpoint", projectId, serviceIdentityId,
            rateLimitPerMinute: 10);
        vaultStore.Secrets[$"inbound/org_local/{retryEndpointId}"] = InboundSecret;
        var retryTriggerId = "wht_" + Guid.NewGuid().ToString("N");
        var retryKey = WebhookIds.InboundTriggerRequestKey(retryEndpointId, "evt_retry");
        var retryNow = DateTimeOffset.UtcNow;
        using (var connection = new SqliteConnection(
                   $"Data Source={Path.Combine(data.Path, "webhooks.db")};Pooling=False"))
        {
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
                        $receipt, 'org_local', $endpoint, 'evt_retry', 'accepted',
                        NULL, $hash, 12, $trigger, $now, $expires);
                    """;
                receipt.Parameters.AddWithValue("$receipt", "whr_" + Guid.NewGuid().ToString("N"));
                receipt.Parameters.AddWithValue("$endpoint", retryEndpointId);
                receipt.Parameters.AddWithValue(
                    "$hash", new string('c', 64));
                receipt.Parameters.AddWithValue("$trigger", retryTriggerId);
                receipt.Parameters.AddWithValue("$now", retryNow.ToString("O"));
                receipt.Parameters.AddWithValue(
                    "$expires", retryNow.AddDays(30).ToString("O"));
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
                        $trigger, 'org_local', $endpoint,
                        (SELECT receipt_id FROM webhook_inbound_receipts
                         WHERE trigger_id = $trigger),
                        'evt_retry', $key, $project, $workflow, $version,
                        $service, $inputs, 'failed', 1,
                        NULL, NULL, $now, 'trigger.unavailable',
                        'prior failure', NULL, $now, $now, $now, $expires);
                    """;
                trigger.Parameters.AddWithValue("$trigger", retryTriggerId);
                trigger.Parameters.AddWithValue("$endpoint", retryEndpointId);
                trigger.Parameters.AddWithValue("$key", retryKey);
                trigger.Parameters.AddWithValue("$project", projectId);
                trigger.Parameters.AddWithValue("$workflow", WorkflowId);
                trigger.Parameters.AddWithValue("$version", WorkflowVersion);
                trigger.Parameters.AddWithValue("$service", serviceIdentityId);
                trigger.Parameters.AddWithValue("$inputs", ValidBody);
                trigger.Parameters.AddWithValue("$now", retryNow.ToString("O"));
                trigger.Parameters.AddWithValue(
                    "$expires", retryNow.AddDays(30).ToString("O"));
                trigger.ExecuteNonQuery();
            }

            transaction.Commit();
        }

        var manualRetryKey = "inbound-retry-" + Guid.NewGuid().ToString("N");
        using (var manualRetry = await SendAsync(
                   client,
                   HttpMethod.Post,
                   $"/api/webhooks/inbound-triggers/{retryTriggerId}/retry",
                   body: null,
                   manualRetryKey))
        {
            var text = await manualRetry.Content.ReadAsStringAsync();
            Assert.True(
                manualRetry.StatusCode == HttpStatusCode.OK,
                $"{manualRetry.StatusCode}: {text}");
            using var json = JsonDocument.Parse(text);
            Assert.Equal(retryTriggerId, json.RootElement.GetProperty("triggerId").GetString());
            Assert.Equal(retryKey, json.RootElement.GetProperty("requestKey").GetString());
            Assert.Equal(0, json.RootElement.GetProperty("attempts").GetInt32());
            Assert.Equal("pending", json.RootElement.GetProperty("status").GetString());
        }

        using (var replay = await SendAsync(
                   client,
                   HttpMethod.Post,
                   $"/api/webhooks/inbound-triggers/{retryTriggerId}/retry",
                   body: null,
                   manualRetryKey))
        {
            Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
            using var json = JsonDocument.Parse(await replay.Content.ReadAsStringAsync());
            Assert.Equal(retryTriggerId, json.RootElement.GetProperty("triggerId").GetString());
        }

        string? retryRunId = null;
        var retryDeadline = DateTimeOffset.UtcNow.AddSeconds(15);
        while (DateTimeOffset.UtcNow < retryDeadline)
        {
            using var triggers = await client.GetAsync(
                $"/api/webhooks/inbound-triggers?endpointId={retryEndpointId}");
            using var json = JsonDocument.Parse(await triggers.Content.ReadAsStringAsync());
            var item = json.RootElement.GetProperty("items").EnumerateArray()
                .Single(entry => entry.GetProperty("triggerId").GetString() == retryTriggerId);
            var status = item.GetProperty("status").GetString();
            if (status == WebhookInboundTriggerStatuses.Succeeded)
            {
                retryRunId = item.GetProperty("runId").GetString();
                break;
            }

            Assert.NotEqual(WebhookInboundTriggerStatuses.Failed, status);
            await Task.Delay(200);
        }

        Assert.NotNull(retryRunId);
        using (var run = await client.GetAsync($"/api/runs/{retryRunId}"))
        {
            Assert.Equal(HttpStatusCode.OK, run.StatusCode);
            using var json = JsonDocument.Parse(await run.Content.ReadAsStringAsync());
            Assert.Equal(
                serviceIdentityId,
                json.RootElement.GetProperty("executingServiceIdentityId").GetString());
        }

        using (var notFailed = await SendAsync(
                   client,
                   HttpMethod.Post,
                   $"/api/webhooks/inbound-triggers/{retryTriggerId}/retry",
                   body: null,
                   "inbound-retry-conflict-" + Guid.NewGuid().ToString("N")))
        {
            Assert.Equal(HttpStatusCode.Conflict, notFailed.StatusCode);
        }

        using (var missingTrigger = await SendAsync(
                   client,
                   HttpMethod.Post,
                   "/api/webhooks/inbound-triggers/wht_missing_trigger_000000000000/retry",
                   body: null,
                   "inbound-retry-missing-" + Guid.NewGuid().ToString("N")))
        {
            Assert.Equal(HttpStatusCode.NotFound, missingTrigger.StatusCode);
        }

        // Invalid signature: 401, no receipt/trigger ids in the response.
        using (var badSignature = await PostInboundAsync(
                   client, endpointId, "evt_bad_sig", "{\"brief\":\"hello\"}",
                   DateTimeOffset.UtcNow, signatureOverride: "sha256=deadbeef"))
        {
            var text = await badSignature.Content.ReadAsStringAsync();
            Assert.Equal(HttpStatusCode.Unauthorized, badSignature.StatusCode);
            Assert.DoesNotContain("receiptId", text, StringComparison.Ordinal);
            Assert.DoesNotContain("triggerId", text, StringComparison.Ordinal);
        }

        // Expired timestamp: 401 timestamp.expired.
        using (var expired = await PostInboundAsync(
                   client, endpointId, "evt_expired", "{\"brief\":\"hello\"}",
                   DateTimeOffset.UtcNow.AddHours(-1)))
        {
            var text = await expired.Content.ReadAsStringAsync();
            Assert.Equal(HttpStatusCode.Unauthorized, expired.StatusCode);
            Assert.Contains("timestamp.expired", text, StringComparison.Ordinal);
        }

        // Oversized body: 413 payload.too_large.
        using (var tooLarge = await PostInboundAsync(
                   client, endpointId, "evt_large",
                   "{\"brief\":\"" + new string('x', 5000) + "\"}",
                   DateTimeOffset.UtcNow))
        {
            var text = await tooLarge.Content.ReadAsStringAsync();
            Assert.Equal(HttpStatusCode.RequestEntityTooLarge, tooLarge.StatusCode);
            Assert.Contains("payload.too_large", text, StringComparison.Ordinal);
        }

        // Invalid mapped input type: 400 trigger.invalid_input and no trigger.
        using (var badInput = await PostInboundAsync(
                   client, endpointId, "evt_bad_input", "{\"brief\":123}",
                   DateTimeOffset.UtcNow))
        {
            var text = await badInput.Content.ReadAsStringAsync();
            Assert.Equal(HttpStatusCode.BadRequest, badInput.StatusCode);
            Assert.Contains("trigger.invalid_input", text, StringComparison.Ordinal);
        }

        // Missing vault secret: 503 secret.unavailable.
        vaultStore.Secrets.TryRemove($"inbound/org_local/{endpointId}", out _);
        using (var missingSecret = await PostInboundAsync(
                   client, endpointId, "evt_no_secret", "{\"brief\":\"hello\"}",
                   DateTimeOffset.UtcNow))
        {
            var text = await missingSecret.Content.ReadAsStringAsync();
            Assert.Equal(HttpStatusCode.ServiceUnavailable, missingSecret.StatusCode);
            Assert.Contains("secret.unavailable", text, StringComparison.Ordinal);
        }

        vaultStore.Secrets[$"inbound/org_local/{endpointId}"] = InboundSecret;
        vaultStore.Unavailable = true;
        using (var unavailable = await PostInboundAsync(
                   client, endpointId, "evt_vault_down", "{\"brief\":\"hello\"}",
                   DateTimeOffset.UtcNow))
        {
            Assert.Equal(HttpStatusCode.ServiceUnavailable, unavailable.StatusCode);
        }

        vaultStore.Unavailable = false;

        // Disabled endpoint: 403 endpoint.disabled.
        using (var disable = await SendAsync(
                   client, HttpMethod.Patch,
                   $"/api/webhooks/inbound-endpoints/{endpointId}",
                   new { status = "disabled" },
                   "inbound-disable-" + Guid.NewGuid().ToString("N")))
        {
            Assert.Equal(HttpStatusCode.OK, disable.StatusCode);
        }

        using (var disabled = await PostInboundAsync(
                   client, endpointId, "evt_disabled", "{\"brief\":\"hello\"}",
                   DateTimeOffset.UtcNow))
        {
            var text = await disabled.Content.ReadAsStringAsync();
            Assert.Equal(HttpStatusCode.Forbidden, disabled.StatusCode);
            Assert.Contains("endpoint.disabled", text, StringComparison.Ordinal);
            Assert.DoesNotContain("receiptId", text, StringComparison.Ordinal);
        }

        // Rate limit: 429 writes no receipt and no audit row.
        var rateEndpointId = await CreateEndpointAsync(
            client, "Rate limited endpoint", projectId, serviceIdentityId,
            rateLimitPerMinute: 1);
        vaultStore.Secrets[$"inbound/org_local/{rateEndpointId}"] = InboundSecret;
        using (var first = await PostInboundAsync(
                   client, rateEndpointId, "evt_rate_1",
                   "{\"brief\":{\"productName\":\"one\",\"audience\":\"A\",\"tone\":\"B\"}}",
                   DateTimeOffset.UtcNow))
        {
            Assert.Equal(HttpStatusCode.Accepted, first.StatusCode);
        }

        var rateReceipts = await CountReceiptsAsync(data.Path, rateEndpointId);
        var rateAudit = await CountInboundAuditAsync(data.Path);
        using (var limited = await PostInboundAsync(
                   client, rateEndpointId, "evt_rate_2",
                   "{\"brief\":{\"productName\":\"two\",\"audience\":\"A\",\"tone\":\"B\"}}",
                   DateTimeOffset.UtcNow))
        {
            var text = await limited.Content.ReadAsStringAsync();
            Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
            Assert.Contains("rate.limited", text, StringComparison.Ordinal);
        }

        Assert.Equal(rateReceipts, await CountReceiptsAsync(data.Path, rateEndpointId));
        Assert.Equal(rateAudit, await CountInboundAuditAsync(data.Path));

        // Audit carries inbound outcomes with safe metadata only, never payload
        // values, signatures or secrets.
        using (var audit = new SqliteConnection(
                   $"Data Source={Path.Combine(data.Path, "audit.db")}"))
        {
            audit.Open();
            using var command = audit.CreateCommand();
            command.CommandText = """
                SELECT event_type, category, target_type, target_id, metadata_json
                FROM audit_events
                WHERE event_type LIKE 'webhook.inbound.%'
                ORDER BY sequence;
                """;
            using var reader = command.ExecuteReader();
            var types = new List<string>();
            while (reader.Read())
            {
                types.Add(reader.GetString(0));
                Assert.Equal("webhooks", reader.GetString(1));
                Assert.Equal("webhook_inbound_endpoint", reader.GetString(2));
                var metadata = reader.GetString(4);
                Assert.DoesNotContain("Build a launch kit", metadata, StringComparison.Ordinal);
                Assert.DoesNotContain("Different payload", metadata, StringComparison.Ordinal);
                Assert.DoesNotContain(InboundSecret, metadata, StringComparison.Ordinal);
            }

            Assert.Contains("webhook.inbound.accepted", types);
            Assert.Contains("webhook.inbound.duplicate", types);
            Assert.Contains("webhook.inbound.rejected", types);
            Assert.True(
                types.Count(type => type == "webhook.inbound.rejected") >= 5,
                "rejected count");
        }
    }

    private static async Task<string> CreateEndpointAsync(
        HttpClient client,
        string name,
        string projectId,
        string serviceIdentityId,
        int rateLimitPerMinute)
    {
        using var response = await SendAsync(
            client,
            HttpMethod.Post,
            "/api/webhooks/inbound-endpoints",
            new
            {
                name,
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
                rateLimitPerMinute,
                replayWindowSeconds = 120,
            },
            "inbound-endpoint-" + Guid.NewGuid().ToString("N"));
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"{response.StatusCode}: {text}");
        using var json = JsonDocument.Parse(text);
        return json.RootElement.GetProperty("endpointId").GetString()!;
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
        var request = new HttpRequestMessage(
            HttpMethod.Post, $"/api/webhooks/inbound/{endpointId}");
        request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        request.Headers.Add("X-StoryForge-Event-Id", eventId);
        request.Headers.Add("X-StoryForge-Timestamp", timestampText);
        request.Headers.Add("X-StoryForge-Signature", signature);
        return await client.SendAsync(request);
    }

    private static async Task<HttpResponseMessage> SendAsync(
        HttpClient client,
        HttpMethod method,
        string path,
        object? body,
        string idempotencyKey,
        string? etag = null)
    {
        var request = new HttpRequestMessage(method, path);
        request.Headers.Add("Idempotency-Key", idempotencyKey);
        if (etag is not null)
        {
            request.Headers.TryAddWithoutValidation("If-Match", etag);
        }

        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        return await client.SendAsync(request);
    }

    private static async Task<long> CountReceiptsAsync(string dataPath, string endpointId)
    {
        using var connection = new SqliteConnection(
            $"Data Source={Path.Combine(dataPath, "webhooks.db")}");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT COUNT(*) FROM webhook_inbound_receipts
            WHERE organization_id = 'org_local' AND endpoint_id = $endpoint;
            """;
        command.Parameters.AddWithValue("$endpoint", endpointId);
        return (long)(await command.ExecuteScalarAsync())!;
    }

    private static async Task<long> CountInboundAuditAsync(string dataPath)
    {
        using var connection = new SqliteConnection(
            $"Data Source={Path.Combine(dataPath, "audit.db")}");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT COUNT(*) FROM audit_events
            WHERE event_type LIKE 'webhook.inbound.%';
            """;
        return (long)(await command.ExecuteScalarAsync())!;
    }

    private static WebhookInboundEndpointRecord Endpoint(string endpointId) =>
        new(
            Org,
            endpointId,
            "Inbound " + endpointId,
            Project,
            WorkflowId,
            WorkflowVersion,
            "svc_1",
            MappingJson,
            WebhookSecretReferences.ForInboundEndpoint(Org, endpointId),
            WebhookInboundEndpointStatuses.Active,
            WebhookLimits.DefaultBodyBytes,
            WebhookLimits.DefaultRateLimitPerMinute,
            WebhookLimits.DefaultReplayWindowSeconds,
            1,
            null,
            Now,
            Now,
            null);

    private static string Hash(string value) =>
        Convert.ToHexString(
                System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(value)))
            .ToLowerInvariant();

    private static DefaultHttpContext ContextForInbound(
        string method,
        string body,
        string eventId,
        DateTimeOffset timestamp)
    {
        var context = new DefaultHttpContext();
        context.Request.Method = method;
        context.Request.Path = "/api/webhooks/inbound/whe_audit";
        context.Request.ContentType = "application/json";
        context.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(body));
        var timestampText = timestamp.ToUnixTimeSeconds().ToString(
            System.Globalization.CultureInfo.InvariantCulture);
        context.Request.Headers["X-StoryForge-Event-Id"] = eventId;
        context.Request.Headers["X-StoryForge-Timestamp"] = timestampText;
        context.Request.Headers["X-StoryForge-Signature"] =
            WebhookSigning.SignatureHeader(InboundSecret, timestampText, body);
        return context;
    }

    private static async Task<int> StatusOf(IResult result)
    {
        using var services = new ServiceCollection().AddLogging().BuildServiceProvider();
        var context = new DefaultHttpContext { RequestServices = services };
        await result.ExecuteAsync(context);
        return context.Response.StatusCode;
    }

    private static string RepositoryPath(string relative)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null
            && !File.Exists(Path.Combine(directory.FullName, "AGENTS.md")))
        {
            directory = directory.Parent;
        }

        return Path.Combine(directory?.FullName ?? AppContext.BaseDirectory, relative);
    }

    private static WorkerKit CreateWorkerKit(string dataPath)
    {
        var security = new SecurityStore(Path.Combine(dataPath, "app.db"));
        var projects = new ProjectStore(Path.Combine(dataPath, "runs.db"));
        var rbac = new RbacService(security, projects);
        var organization = security.CreateOrganization("Inbound org", null, "user_owner");
        var project = projects.CreateInOrganization(
            "Inbound project", null, null, "user_owner", organization.OrganizationId);
        var identity = security.CreateServiceIdentity(
            organization.OrganizationId,
            "Inbound trigger service",
            null,
            [RbacRoles.Contributor],
            "user_owner",
            "tok_inbound",
            "sf_test",
            "hash_inbound",
            ["read", "run"],
            null);
        security.SetProjectRoleAssignments(
            organization.OrganizationId,
            project.ProjectId,
            RbacPrincipal.ServiceType,
            identity.ServiceIdentityId,
            [RbacRoles.Contributor],
            "user_owner");
        var database = Path.Combine(dataPath, "audit.db");
        var trail = new AuditTrail(new AuditService(new AuditStore(database)));
        var store = PersistenceTestSupport.CreateWebhookStore(Path.Combine(dataPath, "webhooks.db"));
        var catalog = new WorkflowCatalog(RepositoryPath("workflows"));
        return new WorkerKit(
            store,
            projects,
            rbac,
            catalog,
            trail,
            organization.OrganizationId,
            project.ProjectId,
            identity.ServiceIdentityId,
            identity.Name);
    }

    private sealed record WorkerKit(
        WebhookStore Store,
        ProjectStore Projects,
        RbacService Rbac,
        WorkflowCatalog Catalog,
        AuditTrail Audit,
        string OrganizationId,
        string ProjectId,
        string ServiceIdentityId,
        string ServiceIdentityName)
    {
        public WebhookInboundTriggerRecord Accept(string endpointId, string eventId)
        {
            Store.CreateInboundEndpoint(new WebhookInboundEndpointRecord(
                OrganizationId,
                endpointId,
                "Inbound " + endpointId,
                ProjectId,
                WorkflowId,
                WorkflowVersion,
                ServiceIdentityId,
                MappingJson,
                WebhookSecretReferences.ForInboundEndpoint(OrganizationId, endpointId),
                WebhookInboundEndpointStatuses.Active,
                WebhookLimits.DefaultBodyBytes,
                WebhookLimits.DefaultRateLimitPerMinute,
                WebhookLimits.DefaultReplayWindowSeconds,
                1,
                null,
                Now,
                Now,
                null));
            var accepted = Store.AcceptInboundEvent(
                OrganizationId,
                endpointId,
                eventId,
                Hash("body-" + eventId),
                11,
                MappedInputsJson,
                ProjectId,
                WorkflowId,
                WorkflowVersion,
                ServiceIdentityId,
                WebhookIds.InboundTriggerRequestKey(endpointId, eventId),
                Now);
            return accepted.Trigger!;
        }
    }

    private sealed class FakeRunStarter : IHostRunStarter
    {
        private readonly Func<int, HostRunStartOutcome> _first;
        private readonly Func<int, HostRunStartOutcome>? _next;

        public FakeRunStarter(
            Func<int, HostRunStartOutcome> first,
            Func<int, HostRunStartOutcome>? next = null)
        {
            _first = first;
            _next = next;
        }

        public List<HostRunStartActor> Actors { get; } = [];

        public List<HostRunStartCommand> Commands { get; } = [];

        public List<string> RequestIds { get; } = [];

        public List<int> Calls { get; } = [];

        public Task<HostRunStartOutcome> StartAsync(
            HttpContext context,
            HostRunStartCommand command,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<HostRunStartOutcome> StartForActorAsync(
            HostRunStartActor actor,
            HostRunStartCommand command,
            string requestId,
            CancellationToken cancellationToken = default)
        {
            Calls.Add(1);
            Actors.Add(actor);
            Commands.Add(command);
            RequestIds.Add(requestId);
            var outcome = Calls.Count == 1 ? _first(Calls.Count) : (_next ?? _first)(Calls.Count);
            return Task.FromResult(outcome);
        }
    }

    private sealed class CancellingRunStarter : IHostRunStarter
    {
        private readonly CancellationTokenSource _cts;

        public CancellingRunStarter(CancellationTokenSource cts) => _cts = cts;

        public int Calls { get; private set; }

        public Task<HostRunStartOutcome> StartAsync(
            HttpContext context,
            HostRunStartCommand command,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<HostRunStartOutcome> StartForActorAsync(
            HostRunStartActor actor,
            HostRunStartCommand command,
            string requestId,
            CancellationToken cancellationToken = default)
        {
            Calls++;
            _cts.Cancel();
            throw new OperationCanceledException(_cts.Token);
        }
    }

    private sealed class FakeVault : IWebhookSecretVault
    {
        public Dictionary<string, string> Secrets { get; } = new(StringComparer.Ordinal);

        public Task<WebhookSecretVaultStatus> GetStatusAsync(
            string kind,
            string organizationId,
            string webhookId,
            CancellationToken cancellationToken) =>
            Task.FromResult(new WebhookSecretVaultStatus(
                Secrets.ContainsKey($"{kind}/{organizationId}/{webhookId}"),
                false,
                false,
                null));

        public Task<WebhookSecretVaultStatus> SetAsync(
            string kind,
            string organizationId,
            string webhookId,
            string secret,
            CancellationToken cancellationToken)
        {
            Secrets[$"{kind}/{organizationId}/{webhookId}"] = secret;
            return Task.FromResult(new WebhookSecretVaultStatus(true, false, false, null));
        }

        public Task<WebhookSecretVaultStatus> RemoveAsync(
            string kind,
            string organizationId,
            string webhookId,
            CancellationToken cancellationToken)
        {
            Secrets.Remove($"{kind}/{organizationId}/{webhookId}");
            return Task.FromResult(new WebhookSecretVaultStatus(false, true, false, null));
        }

        public Task<string?> ResolveAsync(
            string kind,
            string organizationId,
            string webhookId,
            CancellationToken cancellationToken) =>
            Task.FromResult(
                Secrets.TryGetValue(
                    $"{kind}/{organizationId}/{webhookId}", out var secret)
                    ? secret
                    : null);
    }

    private sealed class FakeVaultStore
    {
        public System.Collections.Concurrent.ConcurrentDictionary<string, string> Secrets { get; } =
            new(StringComparer.Ordinal);

        public volatile bool Unavailable;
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

            if (_store.Unavailable)
            {
                return Task.FromResult(JsonResponse(
                    HttpStatusCode.ServiceUnavailable,
                    new
                    {
                        error = new
                        {
                            code = "secret_vault_unavailable",
                            message = "The credential vault is not available",
                        },
                    }));
            }

            var path = request.RequestUri?.AbsolutePath ?? string.Empty;
            if (!path.StartsWith(Prefix, StringComparison.Ordinal))
            {
                return Task.FromResult(JsonResponse(
                    HttpStatusCode.NotFound, new { error = new { message = "not found" } }));
            }

            var parts = path[Prefix.Length..].Split('/', StringSplitOptions.RemoveEmptyEntries);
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
                    JsonSerializer.Serialize(value), Encoding.UTF8, "application/json"),
            };
    }

    private sealed class TempDir : IDisposable
    {
        public TempDir()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "cronusflow-webhooks-inbound-" + Guid.NewGuid().ToString("N"));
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
