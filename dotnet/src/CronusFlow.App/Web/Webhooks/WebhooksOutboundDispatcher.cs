using System.Globalization;
using System.Net;
using CronusFlow.App.Audit;
using CronusFlow.Core.Webhooks;
using CronusFlow.Webhooks;

namespace CronusFlow.App.Web.Webhooks;

/// <summary>
/// Claims due outbound deliveries with a lease, resolves the current signing
/// secret from the managed vault at each attempt, sends one signed HTTPS POST
/// through the shared pinned transport, and records bounded retries, final
/// failures and visible unknown-outcome exceptions.
/// </summary>
internal sealed class WebhooksOutboundDispatcher : IDisposable
{
    private readonly IWebhooksStore _store;
    private readonly IWebhookSecretVault _vault;
    private readonly WebhooksAuditRecorder _audit;
    private readonly HttpClient _http;
    private readonly bool _ownsHttp;
    private readonly Func<string, CancellationToken, Task<IReadOnlyList<IPAddress>>> _resolver;
    private readonly Func<DateTimeOffset> _clock;
    private readonly TimeSpan _leaseDuration;
    private readonly TimeSpan _initialRetryDelay;
    private readonly TimeSpan _maxRetryBackoff;
    private readonly int _maxAttempts;
    private readonly int _retentionDays;
    private readonly string _leaseOwner =
        $"webhook-worker:{Environment.ProcessId}:{Guid.NewGuid():N}";

    public WebhooksOutboundDispatcher(
        IWebhooksStore store,
        IWebhookSecretVault vault,
        AuditTrail? audit,
        HttpClient? httpClient = null,
        Func<string, CancellationToken, Task<IReadOnlyList<IPAddress>>>? addressResolver = null,
        Func<DateTimeOffset>? clock = null,
        TimeSpan? leaseDuration = null,
        TimeSpan? initialRetryDelay = null,
        TimeSpan? maxRetryBackoff = null,
        int maxAttempts = WebhookLimits.MaxDeliveryAttempts,
        int retentionDays = WebhookRetention.DefaultDays)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(vault);
        _store = store;
        _vault = vault;
        _audit = new WebhooksAuditRecorder(audit);
        _resolver = addressResolver ?? PublicWebhookPolicy.DefaultResolver;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        _leaseDuration = leaseDuration ?? TimeSpan.FromSeconds(
            WebhookLimits.MaxDeliveryTimeoutSeconds + 30);
        _initialRetryDelay = initialRetryDelay ?? TimeSpan.FromSeconds(
            WebhookLimits.InitialRetryBackoffSeconds);
        _maxRetryBackoff = maxRetryBackoff ?? TimeSpan.FromSeconds(
            WebhookLimits.MaxRetryBackoffSeconds);
        _maxAttempts = Math.Clamp(maxAttempts, 1, WebhookLimits.MaxDeliveryAttempts);
        _retentionDays = WebhookRetention.ValidateDays(retentionDays);
        if (httpClient is null)
        {
            _http = new HttpClient(WebhookHttpTransport.CreatePinnedHandler(_resolver))
            {
                Timeout = Timeout.InfiniteTimeSpan,
            };
            _ownsHttp = true;
        }
        else
        {
            _http = httpClient;
            _ownsHttp = false;
        }
    }

    public async Task RunLoopAsync(TimeSpan interval, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await DispatchOnceAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception)
            {
                // A transient storage or audit failure must not stop the host
                // loop; uncommitted claims become due again after lease expiry.
            }

            try
            {
                await Task.Delay(interval, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    public async Task<int> DispatchOnceAsync(CancellationToken cancellationToken = default)
    {
        var processed = 0;
        for (var batch = 0; batch < 10; batch++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var now = _clock();
            var claimed = _store.ClaimDueDeliveries(
                _leaseOwner, now + _leaseDuration, now, 20);
            if (claimed.Count == 0)
            {
                break;
            }

            foreach (var delivery in claimed)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await DispatchOneAsync(delivery, cancellationToken).ConfigureAwait(false);
                processed++;
            }
        }

        return processed;
    }

    public void Dispose()
    {
        if (_ownsHttp)
        {
            _http.Dispose();
        }
    }

    private async Task DispatchOneAsync(
        WebhookDeliveryRecord delivery,
        CancellationToken cancellationToken)
    {
        var subscription = _store.GetSubscription(
            delivery.OrganizationId, delivery.SubscriptionId, includeDeleted: true);
        if (subscription is null
            || subscription.Status == WebhookSubscriptionStatuses.Deleted)
        {
            FinalFailure(
                delivery,
                delivery.Attempts + 1,
                "subscription.deleted",
                "The subscription was deleted.",
                null,
                cancellationToken);
            return;
        }

        if (subscription.Status != WebhookSubscriptionStatuses.Active)
        {
            FinalFailure(
                delivery,
                delivery.Attempts + 1,
                "subscription.disabled",
                "The subscription is disabled.",
                null,
                cancellationToken);
            return;
        }

        var secret = await ResolveSecretAsync(delivery, cancellationToken).ConfigureAwait(false);
        var completedAt = _clock();
        var newAttempts = delivery.Attempts + 1;
        if (secret is null)
        {
            RetryOrFail(
                delivery,
                newAttempts,
                "secret.unavailable",
                "The webhook signing secret is unavailable.",
                null,
                completedAt,
                cancellationToken);
            return;
        }

        var eventRecord = _store.GetEvent(delivery.OrganizationId, delivery.EventId);
        if (eventRecord is null)
        {
            FinalFailure(
                delivery,
                newAttempts,
                "event.missing",
                "The captured event is no longer available.",
                null,
                cancellationToken);
            return;
        }

        // Re-check the subscription immediately before send so a disable,
        // delete or destination change during vault resolution never uses the
        // stale snapshot or fans out a new request.
        var latestSubscription = _store.GetSubscription(
            delivery.OrganizationId, delivery.SubscriptionId, includeDeleted: true);
        if (latestSubscription is null
            || latestSubscription.Status == WebhookSubscriptionStatuses.Deleted)
        {
            FinalFailure(
                delivery,
                newAttempts,
                "subscription.deleted",
                "The subscription was deleted.",
                null,
                cancellationToken);
            return;
        }

        if (latestSubscription.Status != WebhookSubscriptionStatuses.Active)
        {
            FinalFailure(
                delivery,
                newAttempts,
                "subscription.disabled",
                "The subscription is disabled.",
                null,
                cancellationToken);
            return;
        }

        if (!PublicWebhookPolicy.TryParseOutboundEndpointUrl(
                latestSubscription.TargetUrl, out var targetUrl, out _))
        {
            FinalFailure(
                delivery,
                newAttempts,
                "configuration.invalid",
                "The subscription target URL is not allowed.",
                null,
                cancellationToken);
            return;
        }

        var attemptTime = _clock();
        var timestamp = attemptTime.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["X-StoryForge-Delivery-Id"] = delivery.DeliveryId,
            ["X-StoryForge-Event-Id"] = eventRecord.EventId,
            ["X-StoryForge-Event-Type"] = eventRecord.EventType,
        };
        var timeoutSeconds = Math.Clamp(
            delivery.TimeoutSeconds,
            WebhookLimits.MinDeliveryTimeoutSeconds,
            WebhookLimits.MaxDeliveryTimeoutSeconds);
        WebhookSignedPostResult result;
        try
        {
            result = await WebhookHttpTransport.SendSignedPostAsync(
                    _http,
                    new WebhookSignedPostRequest(
                        targetUrl!,
                        eventRecord.PayloadJson,
                        timestamp,
                        secret,
                        delivery.IdempotencyKey,
                        headers,
                        TimeSpan.FromSeconds(timeoutSeconds)),
                    _resolver,
                    cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            ReleaseClaim(
                delivery,
                "delivery.cancelled",
                "The host stopped before the delivery completed.");
            throw;
        }
        catch (Exception)
        {
            // An unexpected transport exception is ambiguous: treat it as a
            // possible post-send failure so it becomes visible instead of
            // being retried automatically.
            result = new WebhookSignedPostResult(
                RequestSent: true,
                Blocked: false,
                Redirected: false,
                TimedOut: false,
                TransportFailed: true,
                StatusCode: null,
                ResponseHeaders: new Dictionary<string, string>());
        }

        completedAt = _clock();
        if (result.Cancelled)
        {
            if (result.RequestSent)
            {
                MarkUnknown(
                    delivery,
                    newAttempts,
                    "delivery.unknown",
                    "The host stopped after the request was sent.",
                    null);
            }
            else
            {
                ReleaseClaim(
                    delivery,
                    "delivery.cancelled",
                    "The host stopped before the request was sent.");
            }

            cancellationToken.ThrowIfCancellationRequested();
            return;
        }

        if (result.Blocked)
        {
            FinalFailure(
                delivery,
                newAttempts,
                "destination.blocked",
                "The webhook destination is blocked by the public-address policy.",
                result.StatusCode,
                cancellationToken);
            return;
        }

        if (result.Redirected)
        {
            FinalFailure(
                delivery,
                newAttempts,
                "redirect.refused",
                "The webhook destination returned a redirect; redirects are refused.",
                result.StatusCode,
                cancellationToken);
            return;
        }

        if (result.TimedOut)
        {
            if (result.RequestSent)
            {
                MarkUnknown(
                    delivery,
                    newAttempts,
                    "delivery.timeout",
                    "The delivery attempt timed out after the request was sent.",
                    null);
                return;
            }

            RetryOrFail(
                delivery,
                newAttempts,
                "delivery.timeout",
                "The delivery attempt timed out before the request was sent.",
                null,
                completedAt,
                cancellationToken);
            return;
        }

        if (result.TransportFailed)
        {
            if (result.RequestSent)
            {
                MarkUnknown(
                    delivery,
                    newAttempts,
                    "delivery.transport_failed",
                    "The transport failed after the request was sent.",
                    null);
                return;
            }

            RetryOrFail(
                delivery,
                newAttempts,
                "delivery.transport_failed",
                "The request could not be sent.",
                null,
                completedAt,
                cancellationToken);
            return;
        }

        if (result.StatusCode is int status)
        {
            if (status is >= 200 and < 300)
            {
                Succeed(delivery, newAttempts, status);
                return;
            }

            if (status is 408 or 429 or (>= 500 and < 600))
            {
                RetryOrFail(
                    delivery,
                    newAttempts,
                    "response.retryable",
                    "The receiver returned a retryable HTTP status.",
                    status,
                    completedAt,
                    cancellationToken);
                return;
            }

            FinalFailure(
                delivery,
                newAttempts,
                "response.failed",
                "The receiver returned a non-success HTTP status.",
                status,
                cancellationToken);
            return;
        }

        RetryOrFail(
            delivery,
            newAttempts,
            "delivery.transport_failed",
            "The delivery attempt did not produce a response.",
            null,
            completedAt,
            cancellationToken);
    }

    private async Task<string?> ResolveSecretAsync(
        WebhookDeliveryRecord delivery,
        CancellationToken cancellationToken)
    {
        try
        {
            var secret = await _vault.ResolveAsync(
                    WebhookSecretReferences.SubscriptionsKind,
                    delivery.OrganizationId,
                    delivery.SubscriptionId,
                    cancellationToken)
                .ConfigureAwait(false);
            return string.IsNullOrWhiteSpace(secret) ? null : secret;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private void Succeed(WebhookDeliveryRecord delivery, int attempts, int responseStatus)
    {
        bool completed;
        try
        {
            completed = _store.CompleteDeliverySuccess(
                delivery.OrganizationId,
                delivery.DeliveryId,
                delivery.LeaseOwner!,
                attempts,
                responseStatus,
                _clock(),
                _retentionDays);
        }
        catch (Exception)
        {
            MarkUnknown(
                delivery,
                attempts,
                "delivery.unknown",
                "The successful response could not be recorded.",
                responseStatus);
            return;
        }

        if (!completed)
        {
            // The claim was lost or the row moved on; never write a success
            // audit for a state this worker did not record.
            return;
        }

        var audited = TryAudit(
            WebhooksAuditEvents.DeliverySucceeded,
            "deliver",
            delivery,
            new Dictionary<string, object?>
            {
                ["deliveryId"] = delivery.DeliveryId,
                ["subscriptionId"] = delivery.SubscriptionId,
                ["eventId"] = delivery.EventId,
                ["status"] = WebhookDeliveryStatuses.Succeeded,
                ["attempts"] = attempts,
                ["responseStatus"] = responseStatus,
            });
        if (!audited)
        {
            try
            {
                var now = _clock();
                _ = _store.ReleaseSuccessfulDeliveryForAuditFailure(
                    delivery.OrganizationId,
                    delivery.DeliveryId,
                    attempts,
                    Math.Max(0, attempts - 1),
                    responseStatus,
                    now,
                    now.AddSeconds(1));
            }
            catch (Exception)
            {
            }
        }
    }

    private void RetryOrFail(
        WebhookDeliveryRecord delivery,
        int attempts,
        string errorCode,
        string errorText,
        int? responseStatus,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (attempts < _maxAttempts)
        {
            var nextAttempt = now + BackoffDelay(attempts);
            bool scheduled;
            try
            {
                scheduled = _store.ScheduleDeliveryRetry(
                    delivery.OrganizationId,
                    delivery.DeliveryId,
                    delivery.LeaseOwner!,
                    attempts,
                    errorCode,
                    errorText,
                    responseStatus,
                    nextAttempt,
                    now);
            }
            catch (Exception)
            {
                return;
            }

            if (!scheduled)
            {
                // The claim was lost; do not audit a state this worker did not write.
                return;
            }

            var audited = TryAudit(
                WebhooksAuditEvents.DeliveryFailed,
                "retry",
                delivery,
                new Dictionary<string, object?>
                {
                    ["deliveryId"] = delivery.DeliveryId,
                    ["subscriptionId"] = delivery.SubscriptionId,
                    ["eventId"] = delivery.EventId,
                    ["status"] = WebhookDeliveryStatuses.Pending,
                    ["attempts"] = attempts,
                    ["responseStatus"] = responseStatus,
                    ["reasonCode"] = errorCode,
                    ["retryScheduled"] = true,
                });
            if (!audited)
            {
                try
                {
                    var errorNow = _clock();
                    _store.RevertDeliveryRetryForAuditFailure(
                        delivery.OrganizationId,
                        delivery.DeliveryId,
                        attempts,
                        Math.Max(0, attempts - 1),
                        errorCode,
                        nextAttempt,
                        errorNow,
                        errorNow.AddSeconds(1));
                }
                catch (Exception)
                {
                }
            }

            return;
        }

        FinalFailure(delivery, attempts, errorCode, errorText, responseStatus, cancellationToken, now);
    }

    private void FinalFailure(
        WebhookDeliveryRecord delivery,
        int attempts,
        string errorCode,
        string errorText,
        int? responseStatus,
        CancellationToken cancellationToken,
        DateTimeOffset? now = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var completedAt = now ?? _clock();
        bool failed;
        try
        {
            failed = _store.FailDelivery(
                delivery.OrganizationId,
                delivery.DeliveryId,
                delivery.LeaseOwner!,
                attempts,
                errorCode,
                errorText,
                responseStatus,
                completedAt,
                _retentionDays);
        }
        catch (Exception)
        {
            return;
        }

        if (!failed)
        {
            // The claim was lost; do not audit a state this worker did not write.
            return;
        }

        var audited = TryAudit(
            WebhooksAuditEvents.DeliveryFailed,
            "fail",
            delivery,
            new Dictionary<string, object?>
            {
                ["deliveryId"] = delivery.DeliveryId,
                ["subscriptionId"] = delivery.SubscriptionId,
                ["eventId"] = delivery.EventId,
                ["status"] = WebhookDeliveryStatuses.Failed,
                ["attempts"] = attempts,
                ["responseStatus"] = responseStatus,
                ["reasonCode"] = errorCode,
                ["retryScheduled"] = false,
            });
        if (!audited)
        {
            try
            {
                var errorNow = _clock();
                _store.RevertFailedDeliveryForAuditFailure(
                    delivery.OrganizationId,
                    delivery.DeliveryId,
                    attempts,
                    Math.Max(0, attempts - 1),
                    errorCode,
                    responseStatus,
                    errorNow,
                    errorNow.AddSeconds(1));
            }
            catch (Exception)
            {
            }
        }
    }

    private void MarkUnknown(
        WebhookDeliveryRecord delivery,
        int attempts,
        string reasonCode,
        string detail,
        int? responseStatus)
    {
        WebhookDeliveryUnknownResult? result;
        try
        {
            result = _store.MarkDeliveryUnknown(
                delivery.OrganizationId,
                delivery.DeliveryId,
                delivery.LeaseOwner!,
                attempts,
                reasonCode,
                detail,
                responseStatus,
                _clock());
        }
        catch (Exception)
        {
            return;
        }

        if (result is null)
        {
            return;
        }

        TryAudit(
            WebhooksAuditEvents.DeliveryUnknown,
            "unknown",
            result.Delivery,
            new Dictionary<string, object?>
            {
                ["deliveryId"] = result.Delivery.DeliveryId,
                ["subscriptionId"] = result.Delivery.SubscriptionId,
                ["eventId"] = result.Delivery.EventId,
                ["exceptionId"] = result.Exception.ExceptionId,
                ["status"] = WebhookDeliveryStatuses.Unknown,
                ["attempts"] = attempts,
                ["responseStatus"] = responseStatus,
                ["reasonCode"] = reasonCode,
            });
    }

    private bool TryAudit(
        string eventType,
        string action,
        WebhookDeliveryRecord delivery,
        Dictionary<string, object?> metadata)
    {
        try
        {
            _audit.RecordMandatoryBackground(
                eventType,
                WebhooksAuditEvents.WebhooksCategory,
                action,
                "webhook_delivery",
                delivery.DeliveryId,
                metadata,
                requestId: delivery.DeliveryId);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private void ReleaseClaim(
        WebhookDeliveryRecord delivery,
        string errorCode,
        string errorText)
    {
        var now = _clock();
        try
        {
            _store.ReleaseDeliveryClaim(
                delivery.OrganizationId,
                delivery.DeliveryId,
                delivery.LeaseOwner!,
                errorCode,
                errorText,
                now,
                now.AddSeconds(1));
        }
        catch (Exception)
        {
        }
    }

    private TimeSpan BackoffDelay(int attempts)
    {
        var seconds = _initialRetryDelay.TotalSeconds
            * Math.Pow(2, Math.Max(0, attempts - 1));
        return TimeSpan.FromSeconds(Math.Min(_maxRetryBackoff.TotalSeconds, seconds));
    }
}
