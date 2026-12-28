using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using StoryForge.App.Audit;
using StoryForge.App.Security;
using StoryForge.App.Web.Workflows;
using StoryForge.Conductor.Projects;
using StoryForge.Core.Projects;
using StoryForge.Webhooks;

namespace StoryForge.App.Web.Webhooks;

/// <summary>
/// Claims due inbound trigger jobs with a lease, re-checks the endpoint,
/// project, workflow package and service identity, and starts runs only
/// through <see cref="IHostRunStarter.StartForActorAsync"/> with the
/// deterministic request key. Retryable host failures use bounded backoff;
/// permanent refusals fail visibly with a safe code.
/// </summary>
internal sealed class WebhooksInboundTriggerWorker
{
    private const string TriggerTarget = "webhook_inbound_trigger";

    private readonly IWebhooksStore _store;
    private readonly IHostRunStarter _runs;
    private readonly ProjectStore _projects;
    private readonly RbacService _rbac;
    private readonly WorkflowCatalog? _catalog;
    private readonly WebhooksAuditRecorder _audit;
    private readonly Func<DateTimeOffset> _clock;
    private readonly TimeSpan _leaseDuration;
    private readonly TimeSpan _initialRetryDelay;
    private readonly TimeSpan _maxRetryBackoff;
    private readonly int _maxAttempts;
    private readonly int _retentionDays;
    private readonly string _leaseOwner =
        $"webhook-trigger-worker:{Environment.ProcessId}:{Guid.NewGuid():N}";

    public WebhooksInboundTriggerWorker(
        IWebhooksStore store,
        IHostRunStarter runs,
        ProjectStore projects,
        RbacService rbac,
        WorkflowCatalog? catalog,
        AuditTrail? audit,
        Func<DateTimeOffset>? clock = null,
        TimeSpan? leaseDuration = null,
        TimeSpan? initialRetryDelay = null,
        TimeSpan? maxRetryBackoff = null,
        int maxAttempts = WebhookLimits.MaxDeliveryAttempts,
        int retentionDays = WebhookRetention.DefaultDays)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(runs);
        ArgumentNullException.ThrowIfNull(projects);
        ArgumentNullException.ThrowIfNull(rbac);
        _store = store;
        _runs = runs;
        _projects = projects;
        _rbac = rbac;
        _catalog = catalog;
        _audit = new WebhooksAuditRecorder(audit);
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        _leaseDuration = leaseDuration ?? TimeSpan.FromSeconds(60);
        _initialRetryDelay = initialRetryDelay ?? TimeSpan.FromSeconds(
            WebhookLimits.InitialRetryBackoffSeconds);
        _maxRetryBackoff = maxRetryBackoff ?? TimeSpan.FromSeconds(
            WebhookLimits.MaxRetryBackoffSeconds);
        _maxAttempts = Math.Clamp(maxAttempts, 1, WebhookLimits.MaxDeliveryAttempts);
        _retentionDays = WebhookRetention.ValidateDays(retentionDays);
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
            var claimed = _store.ClaimDueInboundTriggers(
                _leaseOwner, now + _leaseDuration, now, 20);
            if (claimed.Count == 0)
            {
                break;
            }

            foreach (var trigger in claimed)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await DispatchOneAsync(trigger, cancellationToken).ConfigureAwait(false);
                processed++;
            }
        }

        return processed;
    }

    private async Task DispatchOneAsync(
        WebhookInboundTriggerRecord trigger,
        CancellationToken cancellationToken)
    {
        var newAttempts = trigger.Attempts + 1;
        var endpoint = _store.GetInboundEndpoint(
            trigger.OrganizationId, trigger.EndpointId, includeDeleted: true);
        if (endpoint is null)
        {
            FinalFailure(
                trigger,
                newAttempts,
                WebhookInboundReasons.TriggerUnavailable,
                "The inbound endpoint is no longer available.",
                cancellationToken);
            return;
        }

        if (endpoint.Status is WebhookInboundEndpointStatuses.Disabled
            or WebhookInboundEndpointStatuses.Deleted)
        {
            FinalFailure(
                trigger,
                newAttempts,
                WebhookInboundReasons.EndpointDisabled,
                "The inbound endpoint is disabled or deleted.",
                cancellationToken);
            return;
        }

        if (endpoint.Status != WebhookInboundEndpointStatuses.Active)
        {
            FinalFailure(
                trigger,
                newAttempts,
                WebhookInboundReasons.TriggerUnavailable,
                "The inbound endpoint target is unavailable.",
                cancellationToken);
            return;
        }

        if (!string.Equals(endpoint.ProjectId, trigger.ProjectId, StringComparison.Ordinal)
            || !string.Equals(endpoint.WorkflowId, trigger.WorkflowId, StringComparison.Ordinal)
            || !string.Equals(endpoint.WorkflowVersion, trigger.WorkflowVersion, StringComparison.Ordinal)
            || !string.Equals(
                endpoint.ServiceIdentityId, trigger.ServiceIdentityId, StringComparison.Ordinal))
        {
            FinalFailure(
                trigger,
                newAttempts,
                WebhookInboundReasons.TriggerUnavailable,
                "The inbound endpoint target changed.",
                cancellationToken);
            return;
        }

        var project = _projects.Get(endpoint.ProjectId);
        if (project is null
            || !string.Equals(
                RbacService.EffectiveOrganizationId(project),
                trigger.OrganizationId,
                StringComparison.Ordinal)
            || !string.Equals(project.Status, ProjectStatuses.Active, StringComparison.Ordinal))
        {
            FinalFailure(
                trigger,
                newAttempts,
                WebhookInboundReasons.TriggerUnavailable,
                "The target project is not active in the endpoint organization.",
                cancellationToken);
            return;
        }

        if (_catalog is null
            || _catalog.FindPackage(
                trigger.OrganizationId, endpoint.WorkflowId, endpoint.WorkflowVersion) is null)
        {
            FinalFailure(
                trigger,
                newAttempts,
                WebhookInboundReasons.TriggerUnavailable,
                "The published workflow version is not available.",
                cancellationToken);
            return;
        }

        var identity = _rbac.Store.GetServiceIdentity(
            trigger.OrganizationId, endpoint.ServiceIdentityId);
        if (identity is null
            || !string.Equals(identity.OrganizationId, trigger.OrganizationId, StringComparison.Ordinal)
            || !string.Equals(identity.Status, "active", StringComparison.Ordinal))
        {
            FinalFailure(
                trigger,
                newAttempts,
                WebhookInboundReasons.TriggerUnavailable,
                "The service identity is not active in the endpoint organization.",
                cancellationToken);
            return;
        }

        JsonElement inputs;
        try
        {
            using var document = JsonDocument.Parse(trigger.MappedInputsJson);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                throw new JsonException("Mapped inputs must be an object.");
            }

            inputs = document.RootElement.Clone();
        }
        catch (JsonException)
        {
            FinalFailure(
                trigger,
                newAttempts,
                WebhookInboundReasons.TriggerUnavailable,
                "The stored workflow inputs are not valid.",
                cancellationToken);
            return;
        }

        var actor = new HostRunStartActor(
            RbacPrincipal.ServiceType,
            identity.ServiceIdentityId,
            identity.Name,
            UserId: null,
            identity.ServiceIdentityId,
            AgentId: null,
            Scopes: ["read", "run"],
            OrganizationId: trigger.OrganizationId);
        var command = new HostRunStartCommand(
            trigger.ProjectId,
            trigger.WorkflowId,
            trigger.WorkflowVersion,
            inputs,
            Provider: null,
            Model: null,
            Connections: null,
            RequestKey: trigger.RequestKey);
        HostRunStartOutcome outcome;
        try
        {
            outcome = await _runs.StartForActorAsync(
                    actor, command, $"webhook:{trigger.TriggerId}", cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            ReleaseClaim(
                trigger,
                "trigger.cancelled",
                "The host stopped before the workflow start completed.");
            throw;
        }
        catch (Exception)
        {
            RetryOrFail(
                trigger,
                newAttempts,
                WebhookInboundReasons.TriggerUnavailable,
                "The workflow start failed with a transient host error.",
                cancellationToken);
            return;
        }

        var completedAt = _clock();
        if (outcome.Response is not null)
        {
            Succeed(trigger, newAttempts, outcome.Response.RunId, outcome.Response.Reused);
            return;
        }

        var statusCode = 0;
        if (outcome.Problem is not null)
        {
            if (outcome.Problem is IStatusCodeHttpResult status
                && status.StatusCode is int declaredStatus)
            {
                statusCode = declaredStatus;
            }
            else
            {
                try
                {
                    using var services = new ServiceCollection()
                        .AddLogging()
                        .BuildServiceProvider();
                    var probe = new DefaultHttpContext { RequestServices = services };
                    await outcome.Problem.ExecuteAsync(probe).ConfigureAwait(false);
                    statusCode = probe.Response.StatusCode;
                }
                catch (Exception)
                {
                    statusCode = 0;
                }
            }
        }

        if (statusCode == 408 || statusCode == 429 || statusCode == 0 || statusCode >= 500)
        {
            RetryOrFail(
                trigger,
                newAttempts,
                WebhookInboundReasons.TriggerUnavailable,
                "The workflow start is temporarily unavailable.",
                cancellationToken,
                completedAt);
            return;
        }

        FinalFailure(
            trigger,
            newAttempts,
            WebhookInboundReasons.TriggerUnavailable,
            "The workflow start was refused by the host.",
            cancellationToken,
            completedAt);
    }

    private void Succeed(
        WebhookInboundTriggerRecord trigger,
        int attempts,
        string runId,
        bool reused)
    {
        bool completed;
        try
        {
            completed = _store.CompleteInboundTriggerSuccess(
                trigger.OrganizationId,
                trigger.TriggerId,
                trigger.LeaseOwner!,
                attempts,
                runId,
                _clock(),
                _retentionDays);
        }
        catch (Exception)
        {
            return;
        }

        if (!completed)
        {
            return;
        }

        var audited = TryAudit(
            WebhooksAuditEvents.TriggerDispatched,
            "dispatch",
            trigger,
            new Dictionary<string, object?>
            {
                ["triggerId"] = trigger.TriggerId,
                ["endpointId"] = trigger.EndpointId,
                ["receiptId"] = trigger.ReceiptId,
                ["eventId"] = trigger.EventId,
                ["projectId"] = trigger.ProjectId,
                ["workflowId"] = trigger.WorkflowId,
                ["workflowVersion"] = trigger.WorkflowVersion,
                ["serviceIdentityId"] = trigger.ServiceIdentityId,
                ["status"] = WebhookInboundTriggerStatuses.Succeeded,
                ["attempts"] = attempts,
                ["runId"] = runId,
                ["reused"] = reused,
            });
        if (!audited)
        {
            try
            {
                var now = _clock();
                _ = _store.ReleaseSuccessfulInboundTriggerForAuditFailure(
                    trigger.OrganizationId,
                    trigger.TriggerId,
                    attempts,
                    Math.Max(0, attempts - 1),
                    runId,
                    now,
                    now.AddSeconds(1));
            }
            catch (Exception)
            {
            }
        }
    }

    private void RetryOrFail(
        WebhookInboundTriggerRecord trigger,
        int attempts,
        string errorCode,
        string errorText,
        CancellationToken cancellationToken,
        DateTimeOffset? now = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (attempts < _maxAttempts)
        {
            var attemptNow = now ?? _clock();
            var nextAttempt = attemptNow + BackoffDelay(attempts);
            bool scheduled;
            try
            {
                scheduled = _store.ScheduleInboundTriggerRetry(
                    trigger.OrganizationId,
                    trigger.TriggerId,
                    trigger.LeaseOwner!,
                    attempts,
                    errorCode,
                    errorText,
                    nextAttempt,
                    attemptNow);
            }
            catch (Exception)
            {
                return;
            }

            if (!scheduled)
            {
                return;
            }

            var audited = TryAudit(
                WebhooksAuditEvents.TriggerFailed,
                "retry",
                trigger,
                new Dictionary<string, object?>
                {
                    ["triggerId"] = trigger.TriggerId,
                    ["endpointId"] = trigger.EndpointId,
                    ["receiptId"] = trigger.ReceiptId,
                    ["eventId"] = trigger.EventId,
                    ["projectId"] = trigger.ProjectId,
                    ["workflowId"] = trigger.WorkflowId,
                    ["workflowVersion"] = trigger.WorkflowVersion,
                    ["serviceIdentityId"] = trigger.ServiceIdentityId,
                    ["status"] = WebhookInboundTriggerStatuses.Pending,
                    ["attempts"] = attempts,
                    ["reasonCode"] = errorCode,
                    ["retryScheduled"] = true,
                });
            if (!audited)
            {
                try
                {
                    var errorNow = _clock();
                    _store.RevertInboundTriggerRetryForAuditFailure(
                        trigger.OrganizationId,
                        trigger.TriggerId,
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

        FinalFailure(trigger, attempts, errorCode, errorText, cancellationToken, now);
    }

    private void FinalFailure(
        WebhookInboundTriggerRecord trigger,
        int attempts,
        string errorCode,
        string errorText,
        CancellationToken cancellationToken,
        DateTimeOffset? now = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var completedAt = now ?? _clock();
        bool failed;
        try
        {
            failed = _store.FailInboundTrigger(
                trigger.OrganizationId,
                trigger.TriggerId,
                trigger.LeaseOwner!,
                attempts,
                errorCode,
                errorText,
                completedAt,
                _retentionDays);
        }
        catch (Exception)
        {
            return;
        }

        if (!failed)
        {
            return;
        }

        var audited = TryAudit(
            WebhooksAuditEvents.TriggerFailed,
            "fail",
            trigger,
            new Dictionary<string, object?>
            {
                ["triggerId"] = trigger.TriggerId,
                ["endpointId"] = trigger.EndpointId,
                ["receiptId"] = trigger.ReceiptId,
                ["eventId"] = trigger.EventId,
                ["projectId"] = trigger.ProjectId,
                ["workflowId"] = trigger.WorkflowId,
                ["workflowVersion"] = trigger.WorkflowVersion,
                ["serviceIdentityId"] = trigger.ServiceIdentityId,
                ["status"] = WebhookInboundTriggerStatuses.Failed,
                ["attempts"] = attempts,
                ["reasonCode"] = errorCode,
                ["retryScheduled"] = false,
            });
        if (!audited)
        {
            try
            {
                var errorNow = _clock();
                _store.RevertFailedInboundTriggerForAuditFailure(
                    trigger.OrganizationId,
                    trigger.TriggerId,
                    attempts,
                    Math.Max(0, attempts - 1),
                    errorCode,
                    errorNow,
                    errorNow.AddSeconds(1));
            }
            catch (Exception)
            {
            }
        }
    }

    private bool TryAudit(
        string eventType,
        string action,
        WebhookInboundTriggerRecord trigger,
        Dictionary<string, object?> metadata)
    {
        try
        {
            _audit.RecordMandatoryBackground(
                eventType,
                WebhooksAuditEvents.WebhooksCategory,
                action,
                TriggerTarget,
                trigger.TriggerId,
                metadata,
                requestId: trigger.TriggerId);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private void ReleaseClaim(
        WebhookInboundTriggerRecord trigger,
        string errorCode,
        string errorText)
    {
        var now = _clock();
        try
        {
            _store.ReleaseInboundTriggerClaim(
                trigger.OrganizationId,
                trigger.TriggerId,
                trigger.LeaseOwner!,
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
