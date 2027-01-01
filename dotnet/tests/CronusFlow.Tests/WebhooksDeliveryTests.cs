using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using CronusFlow.App.Audit;
using CronusFlow.App.Web;
using CronusFlow.App.Web.Webhooks;
using CronusFlow.Conductor.Workflows.Runs;
using CronusFlow.Core.Webhooks;
using CronusFlow.Operations;
using CronusFlow.Webhooks;

namespace CronusFlow.Tests;

/// <summary>
/// #1143 tests: canonical envelope, event capture/fan-out, delivery leases and
/// retries, unknown-outcome exceptions, retention, run observer spool/replay,
/// Operations relay cursor/allowlist, dispatcher signing/rotation/SSRF/audit
/// failure, and management delivery history routes.
/// </summary>
public sealed class WebhooksDeliveryTests
{
    private static readonly DateTimeOffset Now =
        new(2026, 12, 27, 10, 0, 0, TimeSpan.Zero);
    private const string Org = "org_local";
    private const string Project = "project_1";
    private const string TargetUrl = "https://hooks.example.com/hook";

    [Fact]
    public void Retention_days_resolve_from_environment_with_safe_default()
    {
        Assert.Equal(30, WebhookRetention.ResolveDays(null));
        Assert.Equal(30, WebhookRetention.ResolveDays(""));
        Assert.Equal(30, WebhookRetention.ResolveDays("0"));
        Assert.Equal(30, WebhookRetention.ResolveDays("366"));
        Assert.Equal(30, WebhookRetention.ResolveDays("abc"));
        Assert.Equal(1, WebhookRetention.ResolveDays("1"));
        Assert.Equal(365, WebhookRetention.ResolveDays(" 365 "));
        var previous = Environment.GetEnvironmentVariable(WebhookRetention.EnvironmentVariable);
        try
        {
            Environment.SetEnvironmentVariable(WebhookRetention.EnvironmentVariable, "7");
            Assert.Equal(7, WebhookRetention.ResolveFromEnvironment());
            Environment.SetEnvironmentVariable(WebhookRetention.EnvironmentVariable, "999");
            Assert.Equal(30, WebhookRetention.ResolveFromEnvironment());
        }
        finally
        {
            Environment.SetEnvironmentVariable(
                WebhookRetention.EnvironmentVariable, previous);
        }
    }

    [Fact]
    public void Envelope_is_canonical_and_drops_oversized_or_invalid_payloads()
    {
        using var data = JsonDocument.Parse("""
            { "runSequence": 12, "status": "waiting_for_approval", "waitingStepId": "step_1" }
            """);
        var built = WebhookEnvelope.Build(
            "wevt_123",
            "run.waiting_for_approval",
            Now,
            Org,
            Project,
            "run",
            "run_123",
            "corr_123",
            data.RootElement);
        Assert.True(built.Success);
        Assert.Null(built.DropReason);
        using var payload = JsonDocument.Parse(built.PayloadJson!);
        Assert.Equal("wevt_123", payload.RootElement.GetProperty("id").GetString());
        Assert.Equal("run.waiting_for_approval", payload.RootElement.GetProperty("type").GetString());
        Assert.Equal(1, payload.RootElement.GetProperty("schemaVersion").GetInt32());
        Assert.Equal(Org, payload.RootElement.GetProperty("organizationId").GetString());
        Assert.Equal(Project, payload.RootElement.GetProperty("projectId").GetString());
        Assert.Equal("run", payload.RootElement.GetProperty("subject").GetProperty("type").GetString());
        Assert.Equal("run_123", payload.RootElement.GetProperty("subject").GetProperty("id").GetString());
        Assert.Equal(12, payload.RootElement.GetProperty("data").GetProperty("runSequence").GetInt32());

        using var extra = JsonDocument.Parse("""{ "runSequence": 1, "secret": "x" }""");
        var invalid = WebhookEnvelope.Build(
            "wevt_124", "run.started", Now, Org, Project, "run", "run_124", null, extra.RootElement);
        Assert.False(invalid.Success);
        Assert.Equal("payload.invalid", invalid.DropReason);

        using var nested = JsonDocument.Parse("""{ "runSequence": 1, "status": { "x": 1 } }""");
        var invalidNested = WebhookEnvelope.Build(
            "wevt_125", "run.started", Now, Org, Project, "run", "run_125", null, nested.RootElement);
        Assert.False(invalidNested.Success);
        Assert.Equal("payload.invalid", invalidNested.DropReason);

        var large = JsonDocument.Parse(
            JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                ["blob"] = new string('a', 5000),
            })).RootElement;
        var tooLarge = WebhookEnvelope.Build(
            "wevt_126", "operation.created", Now, Org, null, "operation", "op_1", null, large);
        Assert.False(tooLarge.Success);
        Assert.Equal("payload.too_large", tooLarge.DropReason);

        var badSubject = WebhookEnvelope.Build(
            "wevt_127", "run.started", Now, Org, Project, "run", "../bad", null, data.RootElement);
        Assert.False(badSubject.Success);
        Assert.Equal("payload.invalid", badSubject.DropReason);
    }

    [Fact]
    public void Capture_fans_out_to_matching_active_subscriptions_idempotently()
    {
        using var temp = new TempDir();
        var store = PersistenceTestSupport.CreateWebhookStore(Path.Combine(temp.Path, "webhooks.db"));
        var matching = store.CreateSubscription(Subscription(
            "whs_match", ["run.succeeded"], projectId: Project));
        var orgWide = store.CreateSubscription(Subscription(
            "whs_org", ["run.succeeded"], projectId: null));
        var otherProject = store.CreateSubscription(Subscription(
            "whs_other", ["run.succeeded"], projectId: "project_2"));
        var otherType = store.CreateSubscription(Subscription(
            "whs_type", ["run.failed"], projectId: Project));
        var disabled = store.CreateSubscription(Subscription(
            "whs_disabled", ["run.succeeded"], projectId: Project));
        store.UpdateSubscription(
            Org, disabled.SubscriptionId,
            new WebhookSubscriptionUpdate(null, null, null, null, "disabled"),
            disabled.Version, Now);

        var captured = Capture(store, "run.succeeded", "run:run_1:1", 1, Now);
        Assert.True(captured.CreatedEvent);
        Assert.Equal(2, captured.Deliveries.Count);
        Assert.Contains(captured.Deliveries, item => item.SubscriptionId == matching.SubscriptionId);
        Assert.Contains(captured.Deliveries, item => item.SubscriptionId == orgWide.SubscriptionId);
        Assert.DoesNotContain(captured.Deliveries, item => item.SubscriptionId == otherProject.SubscriptionId);
        Assert.DoesNotContain(captured.Deliveries, item => item.SubscriptionId == otherType.SubscriptionId);
        Assert.DoesNotContain(captured.Deliveries, item => item.SubscriptionId == disabled.SubscriptionId);
        Assert.All(captured.Deliveries, item =>
        {
            Assert.Equal(WebhookDeliveryStatuses.Pending, item.Status);
            Assert.Equal(0, item.Attempts);
            Assert.Equal(WebhookLimits.DefaultDeliveryTimeoutSeconds, item.TimeoutSeconds);
            Assert.Equal(
                WebhookIds.DeliveryIdempotencyKey(item.SubscriptionId, captured.Event.EventId),
                item.IdempotencyKey);
            Assert.Equal(WebhookRetention.ExpiryFrom(Now, 30), item.ExpiresAt);
        });

        var replay = Capture(store, "run.succeeded", "run:run_1:1", 1, Now.AddMinutes(1));
        Assert.False(replay.CreatedEvent);
        Assert.Equal(captured.Event.EventId, replay.Event.EventId);
        Assert.Equal(2, replay.Deliveries.Count);
        Assert.All(captured.Deliveries, item => Assert.Equal(
            item.DeliveryId,
            replay.Deliveries.Single(other => other.SubscriptionId == item.SubscriptionId).DeliveryId));
        Assert.Equal(2, store.ListDeliveries(Org).Items.Count);
    }

    [Fact]
    public void Delivery_lifecycle_retries_unknown_exception_and_retention()
    {
        using var temp = new TempDir();
        var store = PersistenceTestSupport.CreateWebhookStore(Path.Combine(temp.Path, "webhooks.db"));
        store.CreateSubscription(Subscription("whs_one", ["run.succeeded"], projectId: Project));

        var first = Capture(store, "run.succeeded", "run:run_1:1", 1, Now).Deliveries.Single();
        var claim = Assert.Single(store.ClaimDueDeliveries("worker_1", Now.AddSeconds(30), Now));
        Assert.Equal(WebhookDeliveryStatuses.Dispatching, claim.Status);
        Assert.Equal("worker_1", claim.LeaseOwner);
        Assert.Empty(store.ClaimDueDeliveries("worker_2", Now.AddSeconds(30), Now.AddSeconds(1)));
        Assert.True(store.ScheduleDeliveryRetry(
            Org, first.DeliveryId, "worker_1", 1, "response.retryable",
            "Retryable response.", 503, Now.AddSeconds(30), Now.AddSeconds(1)));
        var pending = store.GetDelivery(Org, first.DeliveryId)!;
        Assert.Equal(WebhookDeliveryStatuses.Pending, pending.Status);
        Assert.Equal(1, pending.Attempts);
        Assert.Equal("response.retryable", pending.LastErrorCode);
        Assert.Equal(503, pending.ResponseStatus);
        Assert.Null(pending.LeaseOwner);
        Assert.Empty(store.ClaimDueDeliveries("worker_2", Now.AddSeconds(60), Now.AddSeconds(29)));
        var retryClaim = Assert.Single(
            store.ClaimDueDeliveries("worker_2", Now.AddSeconds(60), Now.AddSeconds(30)));

        var unknown = store.MarkDeliveryUnknown(
            Org, retryClaim.DeliveryId, "worker_2", 2, "delivery.timeout",
            "The delivery attempt timed out after the request was sent.",
            null, Now.AddSeconds(31))!;
        Assert.Equal(WebhookDeliveryStatuses.Unknown, unknown.Delivery.Status);
        Assert.Equal(2, unknown.Delivery.Attempts);
        Assert.Equal(WebhookDeliveryExceptionStatuses.Open, unknown.Exception.Status);
        Assert.Equal("delivery.timeout", unknown.Exception.ReasonCode);
        Assert.Null(unknown.Exception.ResolutionNote);
        Assert.Empty(store.ClaimDueDeliveries("worker_3", Now.AddSeconds(120), Now.AddSeconds(90)));
        Assert.Throws<WebhookConflictException>(() =>
            store.RetryFailedDelivery(Org, unknown.Delivery.DeliveryId, Now.AddSeconds(32), 30));

        var resolved = store.ResolveDeliveryException(
            Org, unknown.Exception.ExceptionId, "Receiver confirmed no side effect.", Now.AddSeconds(33), 30)!;
        Assert.Equal(WebhookDeliveryExceptionStatuses.Resolved, resolved.Status);
        Assert.Equal("Receiver confirmed no side effect.", resolved.ResolutionNote);
        Assert.Equal(Now.AddSeconds(33), resolved.ResolvedAt);
        Assert.Equal(
            WebhookDeliveryStatuses.Unknown,
            store.GetDelivery(Org, unknown.Delivery.DeliveryId)!.Status);
        Assert.Throws<WebhookConflictException>(() =>
            store.ResolveDeliveryException(
                Org, unknown.Exception.ExceptionId, "Again.", Now.AddSeconds(34), 30));
        Assert.Throws<WebhookValidationException>(() =>
            store.ResolveDeliveryException(
                Org, unknown.Exception.ExceptionId, " ", Now.AddSeconds(34), 30));

        // Failed delivery: manual retry keeps delivery id and resets the attempt cycle.
        var second = Capture(store, "run.succeeded", "run:run_1:2", 2, Now).Deliveries.Single();
        var secondClaim = store.ClaimDueDeliveries("worker_4", Now.AddSeconds(60), Now.AddSeconds(35));
        var claimedSecond = Assert.Single(
            secondClaim, item => item.DeliveryId == second.DeliveryId);
        Assert.True(store.FailDelivery(
            Org, claimedSecond.DeliveryId, "worker_4", 5, "response.failed",
            "The receiver returned a non-success HTTP status.", 400, Now.AddSeconds(36)));
        var retried = store.RetryFailedDelivery(
            Org, second.DeliveryId, Now.AddSeconds(37), 14)!;
        Assert.Throws<WebhookConflictException>(() =>
            store.RetryFailedDelivery(Org, second.DeliveryId, Now.AddSeconds(37), 30));
        Assert.Equal(second.DeliveryId, retried.DeliveryId);
        Assert.Equal(second.IdempotencyKey, retried.IdempotencyKey);
        Assert.Equal(second.EventId, retried.EventId);
        Assert.Equal(WebhookDeliveryStatuses.Pending, retried.Status);
        Assert.Equal(0, retried.Attempts);
        Assert.Null(retried.LastErrorCode);
        Assert.Null(retried.ResponseStatus);
        Assert.Null(retried.CompletedAt);
        Assert.Equal(WebhookRetention.ExpiryFrom(Now.AddSeconds(37), 14), retried.ExpiresAt);
        var retryClaim2 = Assert.Single(
            store.ClaimDueDeliveries("worker_4b", Now.AddSeconds(67), Now.AddSeconds(37)),
            item => item.DeliveryId == second.DeliveryId);
        Assert.True(store.FailDelivery(
            Org, retryClaim2.DeliveryId, "worker_4b", 1, "response.failed",
            "The receiver returned a non-success HTTP status.", 400, Now.AddSeconds(37)));

        // Completed delivery is retained until expiry, then purged while open
        // unknown exception and pending deliveries remain visible.
        var third = Capture(store, "run.succeeded", "run:run_1:3", 3, Now).Deliveries.Single();
        var thirdClaim = Assert.Single(
            store.ClaimDueDeliveries("worker_5", Now.AddSeconds(60), Now.AddSeconds(38)),
            item => item.DeliveryId == third.DeliveryId);
        Assert.True(store.CompleteDeliverySuccess(
            Org, thirdClaim.DeliveryId, "worker_5", 1, 200, Now.AddSeconds(39)));
        var openUnknownCapture = Capture(store, "run.succeeded", "run:run_1:5", 5, Now);
        var openUnknownClaim = Assert.Single(
            store.ClaimDueDeliveries("worker_6", Now.AddSeconds(70), Now.AddSeconds(40)),
            item => item.DeliveryId == openUnknownCapture.Deliveries.Single().DeliveryId);
        var openUnknown = store.MarkDeliveryUnknown(
            Org, openUnknownClaim.DeliveryId, "worker_6", 1, "delivery.transport_failed",
            "The transport failed after the request was sent.", null, Now.AddSeconds(41))!;
        var fourthView = Capture(store, "run.succeeded", "run:run_1:4", 4, Now);
        var fourth = fourthView.Deliveries.Single();
        var pagination = store.ListDeliveries(
            Org, new WebhookDeliveryFilter(Limit: 2));
        Assert.Equal(2, pagination.Items.Count);
        Assert.NotNull(pagination.NextCursor);
        var nextPage = store.ListDeliveries(
            Org, new WebhookDeliveryFilter(Cursor: pagination.NextCursor, Limit: 2));
        Assert.NotEmpty(nextPage.Items);
        Assert.DoesNotContain(nextPage.Items, item => pagination.Items.Any(firstPage =>
            firstPage.DeliveryId == item.DeliveryId));
        Assert.Equal(5, store.ListDeliveries(Org).Items.Count);
        Assert.Single(store.ListDeliveries(
            Org, new WebhookDeliveryFilter(Status: "failed")).Items);
        Assert.Single(store.ListDeliveries(
            Org, new WebhookDeliveryFilter(Status: "pending")).Items);
        Assert.Equal(2, store.ListDeliveries(
            Org, new WebhookDeliveryFilter(Status: "unknown")).Items.Count);
        Assert.Single(store.ListDeliveries(
            Org, new WebhookDeliveryFilter(Status: "succeeded")).Items);
        Assert.Throws<WebhookValidationException>(() => store.ListDeliveries(
            Org, new WebhookDeliveryFilter(Status: "bad")));
        Assert.Throws<WebhookValidationException>(() => store.ListDeliveries(
            Org, new WebhookDeliveryFilter(Cursor: "bad")));
        Assert.Throws<WebhookValidationException>(() => store.ListDeliveries(
            Org, new WebhookDeliveryFilter(Limit: 0)));

        var future = Now.AddDays(40);
        Assert.True(store.PurgeExpired(future, 30) >= 1);
        Assert.Null(store.GetDelivery(Org, unknown.Delivery.DeliveryId));
        Assert.Null(store.GetDeliveryException(Org, resolved.ExceptionId));
        Assert.NotNull(store.GetDelivery(Org, openUnknown.Delivery.DeliveryId));
        Assert.NotNull(store.GetDeliveryException(Org, openUnknown.Exception.ExceptionId));
        Assert.NotNull(store.GetEvent(Org, openUnknown.Delivery.EventId));
        Assert.Null(store.GetDelivery(Org, second.DeliveryId));
        Assert.Null(store.GetDelivery(Org, third.DeliveryId));
        Assert.Null(store.GetEvent(Org, second.EventId));
        Assert.NotNull(store.GetDelivery(Org, fourth.DeliveryId));
        Assert.NotNull(store.GetEvent(Org, fourth.EventId));
    }

    [Fact]
    public async Task Dispatcher_signs_rotates_and_retries_with_bounded_backoff()
    {
        using var temp = new TempDir();
        var store = PersistenceTestSupport.CreateWebhookStore(Path.Combine(temp.Path, "webhooks.db"));
        var (trail, auditStore) = NewAudit(temp.Path);
        var subscription = store.CreateSubscription(Subscription(
            "whs_one", ["run.succeeded"], projectId: Project));
        var vault = new FakeVault { Secret = "first-signing-secret" };
        var nextStatus = HttpStatusCode.ServiceUnavailable;
        var handler = new RecordingHandler((_, _) =>
        {
            var status = nextStatus;
            nextStatus = HttpStatusCode.OK;
            return Task.FromResult(new HttpResponseMessage(status));
        });
        var clock = new MutableClock(Now);
        using var http = new HttpClient(handler);
        using var dispatcher = new WebhooksOutboundDispatcher(
            store, vault, trail, http, PublicResolver, () => clock.Now);

        var captured = Capture(store, "run.succeeded", "run:run_1:1", 1, Now);
        var deliveryId = captured.Deliveries.Single().DeliveryId;
        Assert.Equal(1, await dispatcher.DispatchOnceAsync());
        var scheduled = store.GetDelivery(Org, deliveryId)!;
        Assert.Equal(WebhookDeliveryStatuses.Pending, scheduled.Status);
        Assert.Equal(1, scheduled.Attempts);
        Assert.Equal("response.retryable", scheduled.LastErrorCode);
        Assert.Equal(503, scheduled.ResponseStatus);
        Assert.Equal(Now.AddSeconds(30), scheduled.NextAttemptAt);
        Assert.Single(handler.Requests);
        var firstRequest = handler.Requests[0];
        Assert.Equal("first-signing-secret", VerifySignature(firstRequest, "first-signing-secret"));
        Assert.Equal(deliveryId, firstRequest.DeliveryId);
        Assert.Equal(captured.Event.EventId, firstRequest.EventId);
        Assert.Equal("run.succeeded", firstRequest.EventType);
        Assert.Equal(captured.Deliveries.Single().IdempotencyKey, firstRequest.IdempotencyKey);
        Assert.Equal(captured.Event.PayloadJson, firstRequest.Body);

        vault.Secret = "second-signing-secret";
        clock.Now = Now.AddSeconds(29);
        Assert.Equal(0, await dispatcher.DispatchOnceAsync());
        clock.Now = Now.AddSeconds(30);
        Assert.Equal(1, await dispatcher.DispatchOnceAsync());
        var succeeded = store.GetDelivery(Org, deliveryId)!;
        Assert.Equal(WebhookDeliveryStatuses.Succeeded, succeeded.Status);
        Assert.Equal(2, succeeded.Attempts);
        Assert.Equal(200, succeeded.ResponseStatus);
        Assert.Equal(2, handler.Requests.Count);
        var secondRequest = handler.Requests[1];
        Assert.Equal("second-signing-secret", VerifySignature(secondRequest, "second-signing-secret"));
        Assert.Equal(firstRequest.Body, secondRequest.Body);
        Assert.Equal(firstRequest.IdempotencyKey, secondRequest.IdempotencyKey);

        var events = auditStore.Query(new AuditQuery(Category: "webhooks", Limit: 100)).Items;
        Assert.Contains(events, item => item.EventType == "webhook.delivery.failed"
            && item.Metadata.GetRawText().Contains("\"retryScheduled\":true", StringComparison.Ordinal));
        Assert.Contains(events, item => item.EventType == "webhook.delivery.succeeded");
        Assert.DoesNotContain(events, item => item.Metadata.GetRawText().Contains("signing-secret", StringComparison.Ordinal));

        // Unknown outcomes create one open exception and are never retried automatically.
        handler.Next = (_, _) => throw new OperationCanceledException();
        var timedOut = Capture(store, "run.succeeded", "run:run_1:2", 2, clock.Now);
        var deliveryId2 = timedOut.Deliveries.Single().DeliveryId;
        Assert.Equal(1, await dispatcher.DispatchOnceAsync());
        var unknown = store.GetDelivery(Org, deliveryId2)!;
        Assert.Equal(WebhookDeliveryStatuses.Unknown, unknown.Status);
        Assert.Equal("delivery.timeout", unknown.LastErrorCode);
        var exception = store.GetDeliveryExceptionByDelivery(Org, deliveryId2)!;
        Assert.Equal(WebhookDeliveryExceptionStatuses.Open, exception.Status);
        var callsBefore = handler.Requests.Count;
        Assert.Equal(0, await dispatcher.DispatchOnceAsync());
        Assert.Equal(callsBefore, handler.Requests.Count);
        Assert.Throws<WebhookConflictException>(() =>
            store.RetryFailedDelivery(Org, deliveryId2, clock.Now, 30));
        Assert.Contains(
            auditStore.Query(new AuditQuery(Category: "webhooks", Limit: 100)).Items,
            item => item.EventType == "webhook.delivery.unknown");
    }

    [Fact]
    public async Task Dispatcher_fails_blocked_redirect_retry_cap_secret_and_audit_cases()
    {
        using var temp = new TempDir();
        var store = PersistenceTestSupport.CreateWebhookStore(Path.Combine(temp.Path, "webhooks.db"));
        var (trail, _) = NewAudit(temp.Path);
        var subscription = store.CreateSubscription(Subscription(
            "whs_one", ["run.succeeded"], projectId: Project));

        // Redirect refusal is final; manual retry with the cause corrected works.
        var handler = new RecordingHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.Found)));
        var vault = new FakeVault { Secret = "secret-one" };
        var clock = new MutableClock(Now);
        using (var http = new HttpClient(handler))
        using (var dispatcher = new WebhooksOutboundDispatcher(
                   store, vault, trail, http, PublicResolver, () => clock.Now))
        {
            var redirected = Capture(store, "run.succeeded", "run:run_1:1", 1, Now)
                .Deliveries.Single();
            Assert.Equal(1, await dispatcher.DispatchOnceAsync());
            var failed = store.GetDelivery(Org, redirected.DeliveryId)!;
            Assert.Equal(WebhookDeliveryStatuses.Failed, failed.Status);
            Assert.Equal("redirect.refused", failed.LastErrorCode);
            Assert.Equal(302, failed.ResponseStatus);
            Assert.Equal(1, failed.Attempts);
            Assert.Empty(store.ClaimDueDeliveries("other", clock.Now.AddSeconds(60), clock.Now));
            var retried = store.RetryFailedDelivery(Org, redirected.DeliveryId, clock.Now, 30)!;
            Assert.Equal(WebhookDeliveryStatuses.Pending, retried.Status);
            handler.Next = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest));
            Assert.Equal(1, await dispatcher.DispatchOnceAsync());
            var badRequest = store.GetDelivery(Org, redirected.DeliveryId)!;
            Assert.Equal(WebhookDeliveryStatuses.Failed, badRequest.Status);
            Assert.Equal("response.failed", badRequest.LastErrorCode);
            Assert.Equal(400, badRequest.ResponseStatus);
        }

        // Blocked destination never sends a request and fails visibly.
        var blockedHandler = new RecordingHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)));
        using (var http = new HttpClient(blockedHandler))
        using (var dispatcher = new WebhooksOutboundDispatcher(
                   store, vault, trail, http, LoopbackResolver, () => clock.Now))
        {
            var blocked = Capture(store, "run.succeeded", "run:run_1:2", 2, clock.Now)
                .Deliveries.Single();
            Assert.Equal(1, await dispatcher.DispatchOnceAsync());
            var failed = store.GetDelivery(Org, blocked.DeliveryId)!;
            Assert.Equal(WebhookDeliveryStatuses.Failed, failed.Status);
            Assert.Equal("destination.blocked", failed.LastErrorCode);
            Assert.Empty(blockedHandler.Requests);
        }

        // Disable and delete stop fan-out and fail a pending delivery visibly.
        var handler3 = new RecordingHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)));
        using (var http = new HttpClient(handler3))
        using (var dispatcher = new WebhooksOutboundDispatcher(
                   store, vault, trail, http, PublicResolver, () => clock.Now))
        {
            var disabledDelivery = Capture(
                    store, "run.succeeded", "run:run_1:3", 3, clock.Now)
                .Deliveries.Single();
            var updated = store.UpdateSubscription(
                Org, subscription.SubscriptionId,
                new WebhookSubscriptionUpdate(null, null, null, null, "disabled"),
                subscription.Version, clock.Now.AddSeconds(3))!;
            Assert.Equal(1, await dispatcher.DispatchOnceAsync());
            Assert.Equal(
                "subscription.disabled",
                store.GetDelivery(Org, disabledDelivery.DeliveryId)!.LastErrorCode);
            Assert.Empty(handler3.Requests);
            store.RetryFailedDelivery(Org, disabledDelivery.DeliveryId, clock.Now, 30);
            store.DeleteSubscription(
                Org, subscription.SubscriptionId, updated.Version, clock.Now);
            Assert.Equal(1, await dispatcher.DispatchOnceAsync());
            Assert.Equal(
                "subscription.deleted",
                store.GetDelivery(Org, disabledDelivery.DeliveryId)!.LastErrorCode);
            Assert.Empty(handler3.Requests);
        }

        // Secret unavailable retries with secret.unavailable, then fails after
        // the attempt cap. A manual retry succeeds after the secret returns.
        var active = store.CreateSubscription(Subscription(
            "whs_two", ["run.succeeded"], projectId: Project));
        var handler4 = new RecordingHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)));
        var unavailableVault = new FakeVault { Secret = "secret-two", Unavailable = true };
        using (var http = new HttpClient(handler4))
        using (var dispatcher = new WebhooksOutboundDispatcher(
                   store, unavailableVault, trail, http, PublicResolver,
                   () => clock.Now, maxAttempts: 2))
        {
            var delivery = Capture(store, "run.succeeded", "run:run_1:4", 4, clock.Now)
                .Deliveries.Single();
            Assert.Equal(1, await dispatcher.DispatchOnceAsync());
            var retry = store.GetDelivery(Org, delivery.DeliveryId)!;
            Assert.Equal(WebhookDeliveryStatuses.Pending, retry.Status);
            Assert.Equal(1, retry.Attempts);
            Assert.Equal("secret.unavailable", retry.LastErrorCode);
            Assert.Equal(clock.Now.AddSeconds(30), retry.NextAttemptAt);
            clock.Now = clock.Now.AddSeconds(30);
            Assert.Equal(1, await dispatcher.DispatchOnceAsync());
            var failed = store.GetDelivery(Org, delivery.DeliveryId)!;
            Assert.Equal(WebhookDeliveryStatuses.Failed, failed.Status);
            Assert.Equal(2, failed.Attempts);
            Assert.Equal("secret.unavailable", failed.LastErrorCode);
            Assert.Empty(handler4.Requests);

            unavailableVault.Unavailable = false;
            store.RetryFailedDelivery(Org, delivery.DeliveryId, clock.Now.AddSeconds(1), 30);
            clock.Now = clock.Now.AddSeconds(1);
            Assert.Equal(1, await dispatcher.DispatchOnceAsync());
            var succeeded = store.GetDelivery(Org, delivery.DeliveryId)!;
            Assert.Equal(WebhookDeliveryStatuses.Succeeded, succeeded.Status);
            Assert.Equal(1, succeeded.Attempts);
            Assert.Single(handler4.Requests);
            Assert.NotNull(active);
        }

        // A 2xx response is never marked succeeded when audit cannot be recorded.
        var handler5 = new RecordingHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)));
        using (var http = new HttpClient(handler5))
        using (var dispatcher = new WebhooksOutboundDispatcher(
                   store, vault, audit: null, http, PublicResolver, () => clock.Now))
        {
            var delivery = Capture(store, "run.succeeded", "run:run_1:5", 5, clock.Now)
                .Deliveries.Single();
            Assert.Equal(1, await dispatcher.DispatchOnceAsync());
            var pending = store.GetDelivery(Org, delivery.DeliveryId)!;
            Assert.Equal(WebhookDeliveryStatuses.Pending, pending.Status);
            Assert.Equal(0, pending.Attempts);
            Assert.Equal("audit.unavailable", pending.LastErrorCode);
            Assert.Single(handler5.Requests);
        }
    }

    [Fact]
    public async Task Dispatcher_reclaims_expired_lease_and_records_transport_unknown()
    {
        using var temp = new TempDir();
        var store = PersistenceTestSupport.CreateWebhookStore(Path.Combine(temp.Path, "webhooks.db"));
        var (trail, _) = NewAudit(temp.Path);
        store.CreateSubscription(Subscription("whs_one", ["run.succeeded"], projectId: Project));
        var delivery = Capture(store, "run.succeeded", "run:run_1:1", 1, Now)
            .Deliveries.Single();
        var oldClaim = Assert.Single(store.ClaimDueDeliveries("dead-worker", Now.AddSeconds(30), Now));
        Assert.Equal(delivery.DeliveryId, oldClaim.DeliveryId);
        var handler = new RecordingHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)));
        var clock = new MutableClock(Now.AddSeconds(31));
        using (var http = new HttpClient(handler))
        using (var dispatcher = new WebhooksOutboundDispatcher(
                   store,
                   new FakeVault { Secret = "secret-one" },
                   trail,
                   http,
                   PublicResolver,
                   () => clock.Now))
        {
            Assert.Equal(1, await dispatcher.DispatchOnceAsync());
            Assert.Equal(
                WebhookDeliveryStatuses.Succeeded,
                store.GetDelivery(Org, delivery.DeliveryId)!.Status);
        }

        handler.Next = (_, _) => throw new HttpRequestException("connection reset");
        using (var http = new HttpClient(handler))
        using (var dispatcher = new WebhooksOutboundDispatcher(
                   store,
                   new FakeVault { Secret = "secret-one" },
                   trail,
                   http,
                   PublicResolver,
                   () => clock.Now))
        {
            var failedTransport = Capture(store, "run.succeeded", "run:run_1:2", 2, clock.Now)
                .Deliveries.Single();
            Assert.Equal(1, await dispatcher.DispatchOnceAsync());
            var unknown = store.GetDelivery(Org, failedTransport.DeliveryId)!;
            Assert.Equal(WebhookDeliveryStatuses.Unknown, unknown.Status);
            Assert.Equal("delivery.transport_failed", unknown.LastErrorCode);
            Assert.Equal(
                "delivery.transport_failed",
                store.GetDeliveryExceptionByDelivery(Org, unknown.DeliveryId)!.ReasonCode);
        }
    }

    [Fact]
    public void Run_observer_filters_fields_spools_replays_and_audits_drops()
    {
        using var temp = new TempDir();
        var store = PersistenceTestSupport.CreateWebhookStore(Path.Combine(temp.Path, "webhooks.db"));
        store.CreateSubscription(Subscription(
            "whs_one", ["run.waiting_for_approval", "run.succeeded"], projectId: Project));
        var (trail, auditStore) = NewAudit(temp.Path);
        var observer = new WebhooksRunObserver(store, trail, temp.Path, 30);
        var waiting = new WorkflowRunLifecycleNotification(
            "run_1", Org, Project, WorkflowRunStatuses.WaitingForApproval, null, 12,
            "run.waiting_for_approval",
            """{"stepId":"step_1","secret":"must-not-appear","status":"waiting_for_approval"}""",
            Now);
        observer.RunTransitionCommitted(waiting);
        observer.RunTransitionCommitted(waiting);
        var deliveries = store.ListDeliveries(Org).Items;
        Assert.Single(deliveries);
        var capturedEvent = store.GetEvent(Org, deliveries[0].EventId)!;
        Assert.Equal("run:run_1:12", capturedEvent.EventKey);
        Assert.DoesNotContain("must-not-appear", capturedEvent.PayloadJson, StringComparison.Ordinal);
        using (var json = JsonDocument.Parse(capturedEvent.PayloadJson))
        {
            var data = json.RootElement.GetProperty("data");
            Assert.Equal(12, data.GetProperty("runSequence").GetInt64());
            Assert.Equal("waiting_for_approval", data.GetProperty("status").GetString());
            Assert.Equal("step_1", data.GetProperty("waitingStepId").GetString());
            Assert.False(data.TryGetProperty("workflowId", out _));
        }

        // Invalid safe run field is dropped with mandatory audit and no event.
        observer.RunTransitionCommitted(new WorkflowRunLifecycleNotification(
            "run_1", Org, Project, WorkflowRunStatuses.WaitingForApproval, null, 13,
            "run.waiting_for_approval",
            JsonSerializer.Serialize(new { stepId = new string('x', 300) }),
            Now.AddSeconds(1)));
        Assert.Single(store.ListDeliveries(Org).Items);
        Assert.Contains(
            auditStore.Query(new AuditQuery(Category: "webhooks", Limit: 100)).Items,
            item => item.EventType == "webhook.event.dropped"
                && item.Metadata.GetRawText().Contains("payload.invalid", StringComparison.Ordinal));

        // A spooled transition replays into the same idempotent capture path.
        var spoolLine = JsonSerializer.Serialize(new
        {
            organizationId = Org,
            projectId = Project,
            runId = "run_2",
            sequence = 1,
            eventType = "run.succeeded",
            status = "succeeded",
            waitingStepId = (string?)null,
            occurredAt = Now.AddSeconds(2),
        });
        File.WriteAllText(observer.SpoolPath, spoolLine + Environment.NewLine);
        Assert.Equal(1, observer.ReplaySpool());
        Assert.False(File.Exists(observer.SpoolPath));
        Assert.Contains(
            store.ListDeliveries(Org).Items,
            item => item.Status == WebhookDeliveryStatuses.Pending
                && store.GetEvent(Org, item.EventId)!.EventKey == "run:run_2:1");
    }

    [Fact]
    public void Operations_relay_does_not_stall_on_dropped_event_when_audit_is_unavailable()
    {
        using var temp = new TempDir();
        var operations = new OperationsStore(Path.Combine(temp.Path, "operations.db"));
        var webhooks = PersistenceTestSupport.CreateWebhookStore(Path.Combine(temp.Path, "webhooks.db"));
        PublishOperationType(operations, Org, Now);
        operations.CreateOperation(
            Org, "engagement", null, "Valid engagement", null, null, null, null,
            Json("{}"), new OperationsActor("human", "user_1"), Now);
        webhooks.CreateSubscription(Subscription("whs_one", ["operation.created"]));
        var valid = operations.ListBusinessEvents(Org, eventType: "operation.created").Single();
        using (var connection = new SqliteConnection(
                   $"Data Source={Path.Combine(temp.Path, "operations.db")}"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO business_events (
                    event_id, organization_id, event_type, subject_type,
                    subject_id, source, correlation_id, event_key,
                    payload_json, occurred_at, created_at)
                VALUES (
                    'bev_bad_test', $org, 'operation.created', 'operation',
                    'op_bad', 'internal', NULL, 'bad_test_key',
                    '{bad', '2026-12-27T10:00:00.0000000+00:00',
                    '2026-12-27T10:00:00.0000000+00:00');
                """;
            command.Parameters.AddWithValue("$org", Org);
            command.ExecuteNonQuery();
        }

        var relay = new WebhooksOperationsEventRelay(
            operations, webhooks, audit: null, 30, () => Now.AddSeconds(2));
        Assert.Equal(1, relay.RelayOnce());
        var delivery = Assert.Single(webhooks.ListDeliveries(Org).Items);
        var captured = webhooks.GetEvent(Org, delivery.EventId)!;
        Assert.Equal($"ops:{valid.EventId}", captured.EventKey);
        var lastSequence = operations
            .ListBusinessEvents(Org, eventType: "operation.created")
            .Max(item => item.Sequence);
        Assert.True(webhooks.GetEventCursor(Org, "operations") >= lastSequence);
    }

    [Fact]
    public void Operations_relay_uses_allowlist_cursor_and_idempotent_event_key()
    {
        using var temp = new TempDir();
        var operations = new OperationsStore(Path.Combine(temp.Path, "operations.db"));
        var webhooks = PersistenceTestSupport.CreateWebhookStore(Path.Combine(temp.Path, "webhooks.db"));
        var (trail, _) = NewAudit(temp.Path);
        PublishOperationType(operations, Org, Now);
        var operation = operations.CreateOperation(
            Org, "engagement", null, "Customer engagement", null, null, null, null,
            Json("{}"), new OperationsActor("human", "user_1"), Now);
        operations.RecordRunObserved(
            Org, "run_1", 1, Project, "run.queued", WorkflowRunStatuses.Queued,
            null, Now.AddSeconds(1), Now.AddSeconds(1));
        webhooks.CreateSubscription(Subscription(
            "whs_one", ["operation.created", "operation.updated"]));
        var relay = new WebhooksOperationsEventRelay(
            operations, webhooks, trail, 30, () => Now.AddSeconds(2));
        Assert.Equal(1, relay.RelayOnce());
        var events = webhooks.ListDeliveries(Org).Items;
        Assert.Single(events);
        var captured = webhooks.GetEvent(Org, events[0].EventId)!;
        Assert.Equal("operation.created", captured.EventType);
        var businessEvent = operations.ListBusinessEvents(Org, eventType: "operation.created").Single();
        Assert.Equal($"ops:{businessEvent.EventId}", captured.EventKey);
        Assert.Equal(businessEvent.PayloadJson, JsonDocument.Parse(captured.PayloadJson)
            .RootElement.GetProperty("data").GetRawText());
        var cursor = webhooks.GetEventCursor(Org, "operations");
        var allOperationsEvents = operations.ListBusinessEvents(Org);
        Assert.True(cursor >= allOperationsEvents.Max(item => item.Sequence));

        Assert.Equal(0, relay.RelayOnce());
        Assert.Single(webhooks.ListDeliveries(Org).Items);
        webhooks.CreateSubscription(Subscription(
            "whs_two", ["operation.created", "operation.updated"]));
        Assert.Equal(0, relay.RelayOnce());
        Assert.Single(webhooks.ListDeliveries(Org).Items);
        Assert.All(
            webhooks.ListDeliveries(Org).Items,
            item => Assert.Equal("whs_one", item.SubscriptionId));

        operations.UpdateOperation(
            Org,
            operation.OperationId,
            new OperationUpdateInput("Customer engagement updated", null, null, null, null, null),
            operation.UpdatedAt,
            new OperationsActor("human", "user_1"),
            Now.AddSeconds(3));
        Assert.Equal(1, relay.RelayOnce());
        Assert.Equal(3, webhooks.ListDeliveries(Org).Items.Count);
        Assert.Single(webhooks.ListDeliveries(
            Org,
            new WebhookDeliveryFilter(SubscriptionId: "whs_two")).Items);
        Assert.True(webhooks.GetEventCursor(Org, "operations") > cursor);
    }

    [Fact]
    public async Task Delivery_routes_list_detail_retry_resolve_audit_and_scoping()
    {
        using var data = new TempDir();
        var store = PersistenceTestSupport.CreateWebhookStore(Path.Combine(data.Path, "webhooks.db"));
        var subscription = store.CreateSubscription(Subscription(
            "whs_api", ["run.failed", "run.cancelled", "run.succeeded"], projectId: null));
        var unknownCaptured = Capture(store, "run.failed", "run:run_api:1", 1, Now);
        var failedCaptured = Capture(store, "run.cancelled", "run:run_api:2", 2, Now);
        var succeededCaptured = Capture(store, "run.succeeded", "run:run_api:3", 3, Now);
        var claims = store.ClaimDueDeliveries("seed-worker", Now.AddSeconds(30), Now);
        var unknownDelivery = claims.Single(item =>
            item.DeliveryId == unknownCaptured.Deliveries.Single().DeliveryId);
        var failedDelivery = claims.Single(item =>
            item.DeliveryId == failedCaptured.Deliveries.Single().DeliveryId);
        var succeededDelivery = claims.Single(item =>
            item.DeliveryId == succeededCaptured.Deliveries.Single().DeliveryId);
        var unknown = store.MarkDeliveryUnknown(
            Org, unknownDelivery.DeliveryId, "seed-worker", 1, "delivery.timeout",
            "The delivery attempt timed out after the request was sent.",
            null, Now.AddSeconds(1))!;
        store.FailDelivery(
            Org, failedDelivery.DeliveryId, "seed-worker", 5, "response.failed",
            "The receiver returned a non-success HTTP status.", 400, Now.AddSeconds(1));
        store.CompleteDeliverySuccess(
            Org, succeededDelivery.DeliveryId, "seed-worker", 1, 200, Now.AddSeconds(1));
        store.UpdateSubscription(
            Org, subscription.SubscriptionId,
            new WebhookSubscriptionUpdate(null, null, null, null, "disabled"),
            subscription.Version, Now.AddSeconds(2));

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

        using (var firstPage = await client.GetAsync("/api/webhooks/deliveries?limit=1"))
        {
            var text = await firstPage.Content.ReadAsStringAsync();
            Assert.True(firstPage.StatusCode == HttpStatusCode.OK, $"{firstPage.StatusCode}: {text}");
            using var json = JsonDocument.Parse(text);
            Assert.Single(json.RootElement.GetProperty("items").EnumerateArray());
            var cursor = json.RootElement.GetProperty("nextCursor").GetString();
            Assert.False(string.IsNullOrWhiteSpace(cursor));
            using var secondPage = await client.GetAsync(
                $"/api/webhooks/deliveries?limit=1&cursor={Uri.EscapeDataString(cursor!)}");
            Assert.Equal(HttpStatusCode.OK, secondPage.StatusCode);
            using var secondJson = JsonDocument.Parse(await secondPage.Content.ReadAsStringAsync());
            var firstId = json.RootElement.GetProperty("items")[0].GetProperty("deliveryId").GetString();
            var secondId = secondJson.RootElement.GetProperty("items")[0].GetProperty("deliveryId").GetString();
            Assert.NotEqual(firstId, secondId);
        }

        using (var filtered = await client.GetAsync("/api/webhooks/deliveries?status=failed"))
        {
            Assert.Equal(HttpStatusCode.OK, filtered.StatusCode);
            using var json = JsonDocument.Parse(await filtered.Content.ReadAsStringAsync());
            var item = Assert.Single(json.RootElement.GetProperty("items").EnumerateArray());
            Assert.Equal(failedDelivery.DeliveryId, item.GetProperty("deliveryId").GetString());
            Assert.Equal(5, item.GetProperty("attempts").GetInt32());
            Assert.Equal(400, item.GetProperty("responseStatus").GetInt32());
        }

        using (var badStatus = await client.GetAsync("/api/webhooks/deliveries?status=bad"))
        {
            Assert.Equal(HttpStatusCode.BadRequest, badStatus.StatusCode);
        }

        using (var badLimit = await client.GetAsync("/api/webhooks/deliveries?limit=0"))
        {
            Assert.Equal(HttpStatusCode.BadRequest, badLimit.StatusCode);
        }

        using (var badTime = await client.GetAsync(
                   "/api/webhooks/deliveries?createdAfter=not-a-date"))
        {
            Assert.Equal(HttpStatusCode.BadRequest, badTime.StatusCode);
        }

        using (var detail = await client.GetAsync(
                   $"/api/webhooks/deliveries/{unknownDelivery.DeliveryId}"))
        {
            var text = await detail.Content.ReadAsStringAsync();
            Assert.True(detail.StatusCode == HttpStatusCode.OK, $"{detail.StatusCode}: {text}");
            using var json = JsonDocument.Parse(text);
            Assert.Equal(
                WebhookDeliveryStatuses.Unknown,
                json.RootElement.GetProperty("delivery").GetProperty("status").GetString());
            var exception = json.RootElement.GetProperty("exception");
            Assert.Equal("open", exception.GetProperty("status").GetString());
            Assert.Equal("delivery.timeout", exception.GetProperty("reasonCode").GetString());
            Assert.Equal(unknown.Exception.ExceptionId, exception.GetProperty("exceptionId").GetString());
        }

        using (var missingDetail = await client.GetAsync("/api/webhooks/deliveries/whd_missing"))
        {
            Assert.Equal(HttpStatusCode.NotFound, missingDetail.StatusCode);
        }

        using (var retryMissingKey = await SendApiAsync(
                   client, HttpMethod.Post,
                   $"/api/webhooks/deliveries/{failedDelivery.DeliveryId}/retry",
                   body: null, idempotencyKey: null))
        {
            Assert.Equal(HttpStatusCode.BadRequest, retryMissingKey.StatusCode);
            using var json = JsonDocument.Parse(await retryMissingKey.Content.ReadAsStringAsync());
            Assert.Equal("webhooks.idempotency-key-required", json.RootElement.GetProperty("code").GetString());
        }

        using (var retryBadState = await SendApiAsync(
                   client, HttpMethod.Post,
                   $"/api/webhooks/deliveries/{unknownDelivery.DeliveryId}/retry",
                   body: null, idempotencyKey: "retry-unknown-1"))
        {
            Assert.Equal(HttpStatusCode.Conflict, retryBadState.StatusCode);
        }

        string retryBody;
        using (var retry = await SendApiAsync(
                   client, HttpMethod.Post,
                   $"/api/webhooks/deliveries/{failedDelivery.DeliveryId}/retry",
                   body: null, idempotencyKey: "retry-failed-1"))
        {
            var text = await retry.Content.ReadAsStringAsync();
            Assert.True(retry.StatusCode == HttpStatusCode.OK, $"{retry.StatusCode}: {text}");
            retryBody = text;
            using var json = JsonDocument.Parse(text);
            Assert.Equal(
                failedDelivery.DeliveryId,
                json.RootElement.GetProperty("delivery").GetProperty("deliveryId").GetString());
            Assert.Equal(
                WebhookDeliveryStatuses.Pending,
                json.RootElement.GetProperty("delivery").GetProperty("status").GetString());
            Assert.Equal(0, json.RootElement.GetProperty("delivery").GetProperty("attempts").GetInt32());
        }

        using (var replay = await SendApiAsync(
                   client, HttpMethod.Post,
                   $"/api/webhooks/deliveries/{failedDelivery.DeliveryId}/retry",
                   body: null, idempotencyKey: "retry-failed-1"))
        {
            Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
            Assert.Equal("true", replay.Headers.GetValues("Idempotency-Replayed").Single());
            Assert.Equal(retryBody, await replay.Content.ReadAsStringAsync());
        }

        using (var resolveNoKey = await SendApiAsync(
                   client, HttpMethod.Post,
                   $"/api/webhooks/delivery-exceptions/{unknown.Exception.ExceptionId}/resolve",
                   new { note = "Checked receiver logs." }, idempotencyKey: null))
        {
            Assert.Equal(HttpStatusCode.BadRequest, resolveNoKey.StatusCode);
        }

        using (var resolveEmpty = await SendApiAsync(
                   client, HttpMethod.Post,
                   $"/api/webhooks/delivery-exceptions/{unknown.Exception.ExceptionId}/resolve",
                   new { note = "" }, idempotencyKey: "resolve-empty-1"))
        {
            Assert.Equal(HttpStatusCode.BadRequest, resolveEmpty.StatusCode);
        }

        using (var resolve = await SendApiAsync(
                   client, HttpMethod.Post,
                   $"/api/webhooks/delivery-exceptions/{unknown.Exception.ExceptionId}/resolve",
                   new { note = "Receiver confirmed the outcome was not applied." },
                   idempotencyKey: "resolve-1"))
        {
            var text = await resolve.Content.ReadAsStringAsync();
            Assert.True(resolve.StatusCode == HttpStatusCode.OK, $"{resolve.StatusCode}: {text}");
            using var json = JsonDocument.Parse(text);
            Assert.Equal("resolved", json.RootElement.GetProperty("status").GetString());
            Assert.Equal(
                "Receiver confirmed the outcome was not applied.",
                json.RootElement.GetProperty("resolutionNote").GetString());
            Assert.Equal(JsonValueKind.String, json.RootElement.GetProperty("resolvedAt").ValueKind);
            Assert.Equal(
                unknownDelivery.DeliveryId,
                json.RootElement.GetProperty("deliveryId").GetString());
        }

        using (var detailAfter = await client.GetAsync(
                   $"/api/webhooks/deliveries/{unknownDelivery.DeliveryId}"))
        {
            using var json = JsonDocument.Parse(await detailAfter.Content.ReadAsStringAsync());
            Assert.Equal(
                WebhookDeliveryStatuses.Unknown,
                json.RootElement.GetProperty("delivery").GetProperty("status").GetString());
            Assert.Equal(
                "resolved",
                json.RootElement.GetProperty("exception").GetProperty("status").GetString());
        }

        using (var resolveAgain = await SendApiAsync(
                   client, HttpMethod.Post,
                   $"/api/webhooks/delivery-exceptions/{unknown.Exception.ExceptionId}/resolve",
                   new { note = "Second note." }, idempotencyKey: "resolve-2"))
        {
            Assert.Equal(HttpStatusCode.Conflict, resolveAgain.StatusCode);
        }

        var auditStore = new AuditStore(Path.Combine(data.Path, "audit.db"));
        var events = auditStore.Query(new AuditQuery(Category: "webhooks", Limit: 100)).Items;
        Assert.Contains(events, item => item.EventType == "webhook.delivery.retried"
            && item.Target?.Id == failedDelivery.DeliveryId);
        Assert.Contains(events, item => item.EventType == "webhook.delivery_exception.resolved"
            && item.Target?.Id == unknown.Exception.ExceptionId);
        Assert.DoesNotContain(events, item =>
            item.Metadata.GetRawText().Contains(
                "Receiver confirmed the outcome was not applied.",
                StringComparison.Ordinal));
    }

    [Fact]
    public void Retention_extends_terminal_expiry_and_keeps_resolved_history_consistent()
    {
        using var temp = new TempDir();
        var store = PersistenceTestSupport.CreateWebhookStore(Path.Combine(temp.Path, "webhooks.db"));
        store.CreateSubscription(Subscription("whs_one", ["run.succeeded"], projectId: Project));

        // A delivery that waited a long time keeps a full retention window after
        // it reaches a terminal state.
        var delayed = Capture(store, "run.succeeded", "run:run_1:1", 1, Now).Deliveries.Single();
        var claim = Assert.Single(store.ClaimDueDeliveries("worker_1", Now.AddDays(35), Now));
        Assert.True(store.CompleteDeliverySuccess(
            Org, claim.DeliveryId, "worker_1", 1, 200, Now.AddDays(35), 30));
        var completed = store.GetDelivery(Org, delayed.DeliveryId)!;
        Assert.Equal(WebhookRetention.ExpiryFrom(Now.AddDays(35), 30), completed.ExpiresAt);
        store.PurgeExpired(Now.AddDays(65).AddSeconds(-1), 30);
        Assert.NotNull(store.GetDelivery(Org, delayed.DeliveryId));
        store.PurgeExpired(Now.AddDays(65).AddSeconds(1), 30);
        Assert.Null(store.GetDelivery(Org, delayed.DeliveryId));
        Assert.Null(store.GetEvent(Org, delayed.EventId));

        // Resolved unknown history stays consistent when retention is lowered:
        // the exception is not deleted while its delivery still exists.
        var unknownCapture = Capture(store, "run.succeeded", "run:run_1:2", 2, Now);
        var unknownClaim = Assert.Single(
            store.ClaimDueDeliveries("worker_2", Now.AddSeconds(60), Now.AddSeconds(1)));
        var unknown = store.MarkDeliveryUnknown(
            Org, unknownClaim.DeliveryId, "worker_2", 1, "delivery.timeout",
            "The delivery attempt timed out after the request was sent.", null,
            Now.AddSeconds(2))!;
        var resolved = store.ResolveDeliveryException(
            Org, unknown.Exception.ExceptionId, "Receiver confirmed the outcome.",
            Now.AddSeconds(3), 30)!;
        store.PurgeExpired(Now.AddDays(10), 1);
        Assert.NotNull(store.GetDelivery(Org, unknown.Delivery.DeliveryId));
        Assert.NotNull(store.GetDeliveryException(Org, resolved.ExceptionId));
        store.PurgeExpired(Now.AddDays(31), 1);
        Assert.Null(store.GetDelivery(Org, unknown.Delivery.DeliveryId));
        Assert.Null(store.GetDeliveryException(Org, resolved.ExceptionId));
        Assert.Null(store.GetEvent(Org, unknownCapture.Event.EventId));
    }

    [Fact]
    public async Task Dispatcher_marks_post_send_cancellation_and_unexpected_transport_errors_unknown()
    {
        using var temp = new TempDir();
        var store = PersistenceTestSupport.CreateWebhookStore(Path.Combine(temp.Path, "webhooks.db"));
        var (trail, auditStore) = NewAudit(temp.Path);
        store.CreateSubscription(Subscription("whs_one", ["run.succeeded"], projectId: Project));

        using var cts = new CancellationTokenSource();
        var handler = new RecordingHandler((_, token) =>
        {
            cts.Cancel();
            return Task.FromException<HttpResponseMessage>(new OperationCanceledException(token));
        });
        using var http = new HttpClient(handler);
        using var dispatcher = new WebhooksOutboundDispatcher(
            store, new FakeVault { Secret = "secret-one" }, trail, http,
            PublicResolver, () => Now);

        var cancelledDelivery = Capture(
            store, "run.succeeded", "run:run_1:1", 1, Now).Deliveries.Single();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => dispatcher.DispatchOnceAsync(cts.Token));
        var cancelled = store.GetDelivery(Org, cancelledDelivery.DeliveryId)!;
        Assert.Equal(WebhookDeliveryStatuses.Unknown, cancelled.Status);
        Assert.Equal("delivery.unknown", cancelled.LastErrorCode);
        Assert.NotNull(store.GetDeliveryExceptionByDelivery(Org, cancelled.DeliveryId));

        handler.Next = (_, _) =>
            Task.FromException<HttpResponseMessage>(new InvalidOperationException("boom"));
        var genericDelivery = Capture(
            store, "run.succeeded", "run:run_1:2", 2, Now).Deliveries.Single();
        Assert.Equal(1, await dispatcher.DispatchOnceAsync());
        var generic = store.GetDelivery(Org, genericDelivery.DeliveryId)!;
        Assert.Equal(WebhookDeliveryStatuses.Unknown, generic.Status);
        Assert.Equal("delivery.transport_failed", generic.LastErrorCode);
        Assert.NotNull(store.GetDeliveryExceptionByDelivery(Org, generic.DeliveryId));
        Assert.Equal(
            2,
            auditStore.Query(new AuditQuery(Category: "webhooks", Limit: 100)).Items
                .Count(item => item.EventType == "webhook.delivery.unknown"));
    }

    [Fact]
    public async Task Dispatcher_reverts_retry_and_final_failure_when_audit_is_unavailable_and_retries_pre_send_connect_failure()
    {
        using var temp = new TempDir();
        var store = PersistenceTestSupport.CreateWebhookStore(Path.Combine(temp.Path, "webhooks.db"));
        var (trail, _) = NewAudit(temp.Path);
        store.CreateSubscription(Subscription("whs_one", ["run.succeeded"], projectId: Project));
        var clock = new MutableClock(Now);

        // Retry state is reverted to pending when its background audit fails.
        var retryHandler = new RecordingHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)));
        using (var http = new HttpClient(retryHandler))
        using (var dispatcher = new WebhooksOutboundDispatcher(
                   store, new FakeVault { Secret = "secret-one" }, audit: null, http,
                   PublicResolver, () => clock.Now, maxAttempts: 2))
        {
            var delivery = Capture(
                store, "run.succeeded", "run:run_1:1", 1, clock.Now).Deliveries.Single();
            Assert.Equal(1, await dispatcher.DispatchOnceAsync());
            var pending = store.GetDelivery(Org, delivery.DeliveryId)!;
            Assert.Equal(WebhookDeliveryStatuses.Pending, pending.Status);
            Assert.Equal(0, pending.Attempts);
            Assert.Equal("audit.unavailable", pending.LastErrorCode);
            Assert.Equal(clock.Now.AddSeconds(1), pending.NextAttemptAt);
        }

        // Final failure state is reverted to pending when audit is unavailable.
        var finalHandler = new RecordingHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest)));
        using (var http = new HttpClient(finalHandler))
        using (var dispatcher = new WebhooksOutboundDispatcher(
                   store, new FakeVault { Secret = "secret-one" }, audit: null, http,
                   PublicResolver, () => clock.Now, maxAttempts: 1))
        {
            var delivery = Capture(
                store, "run.succeeded", "run:run_1:2", 2, clock.Now).Deliveries.Single();
            Assert.Equal(1, await dispatcher.DispatchOnceAsync());
            var pending = store.GetDelivery(Org, delivery.DeliveryId)!;
            Assert.Equal(WebhookDeliveryStatuses.Pending, pending.Status);
            Assert.Equal(0, pending.Attempts);
            Assert.Equal("audit.unavailable", pending.LastErrorCode);
        }

        // A connection failure before request bytes are sent stays retryable.
        var connectHandler = new RecordingHandler((_, _) =>
            Task.FromException<HttpResponseMessage>(
                new HttpRequestException(HttpRequestError.ConnectionError, "connect failed")));
        using (var http = new HttpClient(connectHandler))
        using (var dispatcher = new WebhooksOutboundDispatcher(
                   store, new FakeVault { Secret = "secret-one" }, trail, http,
                   PublicResolver, () => clock.Now))
        {
            var delivery = Capture(
                store, "run.succeeded", "run:run_1:3", 3, clock.Now).Deliveries.Single();
            Assert.Equal(1, await dispatcher.DispatchOnceAsync());
            var pending = store.GetDelivery(Org, delivery.DeliveryId)!;
            Assert.Equal(WebhookDeliveryStatuses.Pending, pending.Status);
            Assert.Equal(1, pending.Attempts);
            Assert.Equal("delivery.transport_failed", pending.LastErrorCode);
            Assert.Equal(clock.Now.AddSeconds(30), pending.NextAttemptAt);
        }
    }

    [Fact]
    public async Task Dispatcher_skips_audit_when_lease_is_lost_before_state_write()
    {
        using var temp = new TempDir();
        var store = PersistenceTestSupport.CreateWebhookStore(Path.Combine(temp.Path, "webhooks.db"));
        var (trail, auditStore) = NewAudit(temp.Path);
        store.CreateSubscription(Subscription("whs_one", ["run.succeeded"], projectId: Project));
        var clock = new MutableClock(Now);
        var status = HttpStatusCode.OK;
        var handler = new RecordingHandler((request, _) =>
        {
            var deliveryId = request.Headers.GetValues("X-StoryForge-Delivery-Id").Single();
            clock.Now = clock.Now.AddSeconds(31);
            var claimed = store.ClaimDueDeliveries(
                "other-worker", clock.Now.AddSeconds(30), clock.Now);
            Assert.Contains(claimed, item => item.DeliveryId == deliveryId);
            return Task.FromResult(new HttpResponseMessage(status));
        });
        using var http = new HttpClient(handler);
        using var dispatcher = new WebhooksOutboundDispatcher(
            store, new FakeVault { Secret = "secret-one" }, trail, http,
            PublicResolver, () => clock.Now, leaseDuration: TimeSpan.FromSeconds(30));

        var successDelivery = Capture(
            store, "run.succeeded", "run:run_1:1", 1, clock.Now).Deliveries.Single();
        Assert.Equal(1, await dispatcher.DispatchOnceAsync());
        var successRow = store.GetDelivery(Org, successDelivery.DeliveryId)!;
        Assert.Equal(WebhookDeliveryStatuses.Dispatching, successRow.Status);
        Assert.Equal("other-worker", successRow.LeaseOwner);

        status = HttpStatusCode.ServiceUnavailable;
        var retryDelivery = Capture(
            store, "run.succeeded", "run:run_1:2", 2, clock.Now).Deliveries.Single();
        Assert.Equal(1, await dispatcher.DispatchOnceAsync());
        Assert.Equal(
            WebhookDeliveryStatuses.Dispatching,
            store.GetDelivery(Org, retryDelivery.DeliveryId)!.Status);

        status = HttpStatusCode.BadRequest;
        var failedDelivery = Capture(
            store, "run.succeeded", "run:run_1:3", 3, clock.Now).Deliveries.Single();
        Assert.Equal(1, await dispatcher.DispatchOnceAsync());
        Assert.Equal(
            WebhookDeliveryStatuses.Dispatching,
            store.GetDelivery(Org, failedDelivery.DeliveryId)!.Status);

        var events = auditStore.Query(new AuditQuery(Category: "webhooks", Limit: 100)).Items;
        foreach (var deliveryId in new[]
                 {
                     successDelivery.DeliveryId,
                     retryDelivery.DeliveryId,
                     failedDelivery.DeliveryId,
                 })
        {
            Assert.DoesNotContain(events, item => item.Target?.Id == deliveryId);
        }
    }

    [Fact]
    public async Task Dispatcher_uses_latest_subscription_url_after_vault_resolution()
    {
        using var temp = new TempDir();
        var store = PersistenceTestSupport.CreateWebhookStore(Path.Combine(temp.Path, "webhooks.db"));
        var (trail, _) = NewAudit(temp.Path);
        var subscription = store.CreateSubscription(Subscription(
            "whs_one", ["run.succeeded"], projectId: Project));
        const string updatedUrl = "https://hooks.example.com/new-hook";
        var vault = new FakeVault
        {
            Secret = "secret-one",
            OnResolve = () => store.UpdateSubscription(
                Org,
                subscription.SubscriptionId,
                new WebhookSubscriptionUpdate(null, updatedUrl, null, null, null),
                subscription.Version,
                Now),
        };
        Uri? sentUri = null;
        var handler = new RecordingHandler((request, _) =>
        {
            sentUri = request.RequestUri;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        });
        using var http = new HttpClient(handler);
        using var dispatcher = new WebhooksOutboundDispatcher(
            store, vault, trail, http, PublicResolver, () => Now);

        var delivery = Capture(
            store, "run.succeeded", "run:run_1:1", 1, Now).Deliveries.Single();
        Assert.Equal(1, await dispatcher.DispatchOnceAsync());
        Assert.Equal(new Uri(updatedUrl), sentUri);
        Assert.Equal(
            WebhookDeliveryStatuses.Succeeded,
            store.GetDelivery(Org, delivery.DeliveryId)!.Status);
    }

    [Fact]
    public async Task Delivery_retry_and_resolve_routes_restore_store_when_audit_fails_after_mutation()
    {
        using var temp = new TempDir();
        var store = PersistenceTestSupport.CreateWebhookStore(Path.Combine(temp.Path, "webhooks.db"));
        store.CreateSubscription(Subscription(
            "whs_one", ["run.failed", "run.succeeded"], projectId: Project));
        var failedCapture = Capture(
            store, "run.failed", "run:run_rollback:1", 1, Now);
        var unknownCapture = Capture(
            store, "run.succeeded", "run:run_rollback:2", 2, Now);
        var claims = store.ClaimDueDeliveries("seed-worker", Now.AddSeconds(60), Now);
        var failedClaim = claims.Single(item =>
            item.DeliveryId == failedCapture.Deliveries.Single().DeliveryId);
        var unknownClaim = claims.Single(item =>
            item.DeliveryId == unknownCapture.Deliveries.Single().DeliveryId);
        Assert.True(store.FailDelivery(
            Org, failedClaim.DeliveryId, "seed-worker", 5, "response.failed",
            "The receiver returned a non-success HTTP status.", 400, Now.AddSeconds(1)));
        var unknown = store.MarkDeliveryUnknown(
            Org, unknownClaim.DeliveryId, "seed-worker", 1, "delivery.timeout",
            "The delivery attempt timed out after the request was sent.",
            null, Now.AddSeconds(1))!;

        await using var server = await new WebCommand().StartAsync(new WebCommandOptions
        {
            Host = "127.0.0.1",
            Port = 0,
            DataDirectory = temp.Path,
            WorkflowsDirectory = RepositoryPath("workflows"),
            UiDirectory = Path.Combine(temp.Path, "no-ui"),
            InferenceBaseAddress = new Uri("http://127.0.0.1:1"),
        });
        using var client = server.CreateClient();
        using (var auditDb = new SqliteConnection(
                   $"Data Source={Path.Combine(temp.Path, "audit.db")}"))
        {
            auditDb.Open();
            using var trigger = auditDb.CreateCommand();
            trigger.CommandText = """
                CREATE TRIGGER fail_audit_insert BEFORE INSERT ON audit_events
                BEGIN
                    SELECT RAISE(ABORT, 'audit insert blocked');
                END;
                """;
            trigger.ExecuteNonQuery();
        }
        Directory.CreateDirectory(Path.Combine(temp.Path, "audit-outbox.ndjson"));

        using (var retry = await SendApiAsync(
                   client, HttpMethod.Post,
                   $"/api/webhooks/deliveries/{failedClaim.DeliveryId}/retry",
                   body: null, idempotencyKey: "retry-rollback-1"))
        {
            Assert.Equal(HttpStatusCode.ServiceUnavailable, retry.StatusCode);
        }

        var failedAfter = store.GetDelivery(Org, failedClaim.DeliveryId)!;
        Assert.Equal(WebhookDeliveryStatuses.Failed, failedAfter.Status);
        Assert.Equal(5, failedAfter.Attempts);
        Assert.Equal("response.failed", failedAfter.LastErrorCode);

        using (var resolve = await SendApiAsync(
                   client, HttpMethod.Post,
                   $"/api/webhooks/delivery-exceptions/{unknown.Exception.ExceptionId}/resolve",
                   new { note = "Rollback check." },
                   idempotencyKey: "resolve-rollback-1"))
        {
            Assert.Equal(HttpStatusCode.ServiceUnavailable, resolve.StatusCode);
        }

        var exceptionAfter = store.GetDeliveryException(
            Org, unknown.Exception.ExceptionId)!;
        Assert.Equal(WebhookDeliveryExceptionStatuses.Open, exceptionAfter.Status);
        Assert.Null(exceptionAfter.ResolvedAt);
        Assert.Null(exceptionAfter.ResolutionNote);
        Assert.Equal(
            WebhookDeliveryStatuses.Unknown,
            store.GetDelivery(Org, unknownClaim.DeliveryId)!.Status);
    }

    [Fact]
    public void Webhooks_audit_recorder_runs_rollback_when_audit_fails_after_preflight()
    {
        using var temp = new TempDir();
        var database = Path.Combine(temp.Path, "audit.db");
        var trail = new AuditTrail(new AuditService(new AuditStore(database)));
        var recorder = new WebhooksAuditRecorder(trail);
        Assert.Null(recorder.Preflight());
        File.Move(database, database + ".bak");
        Directory.CreateDirectory(database);
        var context = new DefaultHttpContext();
        context.Request.Method = "POST";
        context.Request.Path = "/api/webhooks/deliveries/whd_test/retry";
        context.Request.Headers["Idempotency-Key"] = "rollback-test";
        var rolledBack = false;
        Assert.Throws<AuditUnavailableException>(() => recorder.RecordMandatory(
            context,
            WebhooksAuditEvents.DeliveryRetried,
            WebhooksAuditEvents.WebhooksCategory,
            "retry",
            "webhook_delivery",
            "whd_test",
            new Dictionary<string, object?> { ["deliveryId"] = "whd_test" },
            () => rolledBack = true));
        Assert.True(rolledBack);
    }

    [Fact]
    public async Task Delivery_retry_and_resolve_fail_closed_when_audit_is_unavailable()
    {
        using var temp = new TempDir();
        var store = PersistenceTestSupport.CreateWebhookStore(Path.Combine(temp.Path, "webhooks.db"));
        store.CreateSubscription(Subscription(
            "whs_one", ["run.failed", "run.succeeded"], projectId: Project));
        var failedCapture = Capture(store, "run.failed", "run:run_audit:1", 1, Now);
        var unknownCapture = Capture(store, "run.succeeded", "run:run_audit:2", 2, Now);
        var claims = store.ClaimDueDeliveries("seed-worker", Now.AddSeconds(60), Now);
        var failedClaim = claims.Single(item =>
            item.DeliveryId == failedCapture.Deliveries.Single().DeliveryId);
        var unknownClaim = claims.Single(item =>
            item.DeliveryId == unknownCapture.Deliveries.Single().DeliveryId);
        Assert.True(store.FailDelivery(
            Org, failedClaim.DeliveryId, "seed-worker", 5, "response.failed",
            "The receiver returned a non-success HTTP status.", 400, Now.AddSeconds(1)));
        var unknown = store.MarkDeliveryUnknown(
            Org, unknownClaim.DeliveryId, "seed-worker", 1, "delivery.timeout",
            "The delivery attempt timed out after the request was sent.",
            null, Now.AddSeconds(1))!;

        await using var server = await new WebCommand().StartAsync(new WebCommandOptions
        {
            Host = "127.0.0.1",
            Port = 0,
            DataDirectory = temp.Path,
            WorkflowsDirectory = RepositoryPath("workflows"),
            UiDirectory = Path.Combine(temp.Path, "no-ui"),
            InferenceBaseAddress = new Uri("http://127.0.0.1:1"),
        });
        using var client = server.CreateClient();
        using (var auditDb = new SqliteConnection(
                   $"Data Source={Path.Combine(temp.Path, "audit.db")}"))
        {
            auditDb.Open();
            using var command = auditDb.CreateCommand();
            command.CommandText = "ALTER TABLE audit_control RENAME TO audit_control_offline";
            command.ExecuteNonQuery();
        }

        using (var retry = await SendApiAsync(
                   client, HttpMethod.Post,
                   $"/api/webhooks/deliveries/{failedClaim.DeliveryId}/retry",
                   body: null, idempotencyKey: "retry-audit-unavailable"))
        {
            Assert.Equal(HttpStatusCode.ServiceUnavailable, retry.StatusCode);
        }

        using (var resolve = await SendApiAsync(
                   client, HttpMethod.Post,
                   $"/api/webhooks/delivery-exceptions/{unknown.Exception.ExceptionId}/resolve",
                   new { note = "Checked receiver." },
                   idempotencyKey: "resolve-audit-unavailable"))
        {
            Assert.Equal(HttpStatusCode.ServiceUnavailable, resolve.StatusCode);
        }

        Assert.Equal(
            WebhookDeliveryStatuses.Failed,
            store.GetDelivery(Org, failedClaim.DeliveryId)!.Status);
        Assert.Equal(
            WebhookDeliveryExceptionStatuses.Open,
            store.GetDeliveryException(Org, unknown.Exception.ExceptionId)!.Status);
    }

    private static WebhookEventCaptureResult Capture(
        WebhookStore store,
        string eventType,
        string eventKey,
        long runSequence,
        DateTimeOffset now)
    {
        var eventId = WebhookIds.NewEventId();
        using var data = JsonDocument.Parse(JsonSerializer.Serialize(new
        {
            runSequence,
            status = eventType switch
            {
                "run.succeeded" => "succeeded",
                "run.failed" => "failed",
                "run.cancelled" => "cancelled",
                _ => "running",
            },
        }));
        var built = WebhookEnvelope.Build(
            eventId, eventType, now, Org, Project, "run", $"run_{runSequence}", null, data.RootElement);
        Assert.True(built.Success);
        return store.CaptureEvent(
            new WebhookEventRecord(
                eventId,
                Org,
                Project,
                eventType,
                WebhookLimits.SchemaVersion,
                eventKey,
                "run",
                $"run_{runSequence}",
                built.PayloadJson!,
                now,
                now,
                WebhookRetention.ExpiryFrom(now, 30)),
            now,
            30);
    }

    private static WebhookSubscriptionRecord Subscription(
        string subscriptionId,
        IReadOnlyList<string> eventTypes,
        string? projectId = null) =>
        new(
            Org,
            subscriptionId,
            "Hook " + subscriptionId,
            projectId,
            TargetUrl,
            eventTypes,
            WebhookLimits.SchemaVersion,
            WebhookSecretReferences.ForSubscription(Org, subscriptionId),
            WebhookSubscriptionStatuses.Active,
            1,
            null,
            Now,
            Now,
            null);

    private static (AuditTrail Trail, AuditStore Store) NewAudit(string dataDirectory)
    {
        var store = new AuditStore(Path.Combine(dataDirectory, "audit.db"));
        var trail = new AuditTrail(new AuditService(store), dataDirectory);
        return (trail, store);
    }

    private static Task<IReadOnlyList<IPAddress>> PublicResolver(
        string host,
        CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<IPAddress>>([IPAddress.Parse("93.184.216.34")]);

    private static Task<IReadOnlyList<IPAddress>> LoopbackResolver(
        string host,
        CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<IPAddress>>([IPAddress.Loopback]);

    private static string VerifySignature(RecordedRequest request, string secret)
    {
        var expected = WebhookSigning.SignatureHeader(secret, request.Timestamp, request.Body);
        Assert.Equal(expected, request.Signature);
        return secret;
    }

    private static JsonElement Json(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    private static void PublishOperationType(OperationsStore store, string organizationId, DateTimeOffset now)
    {
        var draft = new OperationTypeDefinitionDraft(
            "engagement",
            "Engagement",
            null,
            new OperationTypeDefinitionSchema(
                "intake",
                ["intake", "active", "closed", "cancelled"],
                new Dictionary<string, IReadOnlyList<string>>
                {
                    ["intake"] = ["active", "closed", "cancelled"],
                    ["active"] = ["closed", "cancelled"],
                    ["closed"] = [],
                    ["cancelled"] = [],
                },
                [],
                [],
                null,
                null,
                null));
        var created = store.CreateOperationTypeDraft(organizationId, draft, now);
        store.PublishOperationType(organizationId, draft.TypeKey, created.Version, now);
    }

    private static async Task<HttpResponseMessage> SendApiAsync(
        HttpClient client,
        HttpMethod method,
        string path,
        object? body,
        string? idempotencyKey)
    {
        using var request = new HttpRequestMessage(method, path);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        if (idempotencyKey is not null)
        {
            request.Headers.TryAddWithoutValidation("Idempotency-Key", idempotencyKey);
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

    private sealed class MutableClock
    {
        public MutableClock(DateTimeOffset now) => Now = now;

        public DateTimeOffset Now { get; set; }
    }

    private sealed class FakeVault : IWebhookSecretVault
    {
        public string? Secret { get; set; }

        public bool Unavailable { get; set; }

        public Action? OnResolve { get; set; }

        public Task<WebhookSecretVaultStatus> GetStatusAsync(
            string kind,
            string organizationId,
            string webhookId,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<WebhookSecretVaultStatus> SetAsync(
            string kind,
            string organizationId,
            string webhookId,
            string secret,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<WebhookSecretVaultStatus> RemoveAsync(
            string kind,
            string organizationId,
            string webhookId,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<string?> ResolveAsync(
            string kind,
            string organizationId,
            string webhookId,
            CancellationToken cancellationToken)
        {
            Assert.Equal(WebhookSecretReferences.SubscriptionsKind, kind);
            if (Unavailable)
            {
                throw new WebhooksVaultException("The credential vault is not available.");
            }

            OnResolve?.Invoke();
            return Task.FromResult(Secret);
        }
    }

    private sealed record RecordedRequest(
        string DeliveryId,
        string EventId,
        string EventType,
        string Timestamp,
        string Signature,
        string? IdempotencyKey,
        string Body);

    private sealed class RecordingHandler : HttpMessageHandler
    {
        public RecordingHandler(
            Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> next) =>
            Next = next;

        public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> Next { get; set; }

        public List<RecordedRequest> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var body = request.Content is null
                ? string.Empty
                : await request.Content.ReadAsStringAsync(cancellationToken);
            Requests.Add(new RecordedRequest(
                request.Headers.TryGetValues("X-StoryForge-Delivery-Id", out var deliveryIds)
                    ? deliveryIds.Single()
                    : string.Empty,
                request.Headers.TryGetValues("X-StoryForge-Event-Id", out var eventIds)
                    ? eventIds.Single()
                    : string.Empty,
                request.Headers.TryGetValues("X-StoryForge-Event-Type", out var eventTypes)
                    ? eventTypes.Single()
                    : string.Empty,
                request.Headers.TryGetValues("X-StoryForge-Timestamp", out var timestamps)
                    ? timestamps.Single()
                    : string.Empty,
                request.Headers.TryGetValues("X-StoryForge-Signature", out var signatures)
                    ? signatures.Single()
                    : string.Empty,
                request.Headers.TryGetValues("Idempotency-Key", out var keys)
                    ? keys.Single()
                    : null,
                body));
            return await Next(request, cancellationToken);
        }
    }

    private sealed class TempDir : IDisposable
    {
        public TempDir()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "cronusflow-webhooks-delivery-" + Guid.NewGuid().ToString("N"));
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
