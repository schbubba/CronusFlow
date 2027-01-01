using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using CronusFlow.App.Audit;
using CronusFlow.App.Security;
using CronusFlow.App.Web.Workflows;
using CronusFlow.Email;

namespace CronusFlow.App.Web.Email;

/// <summary>
/// Leases pending inbound email trigger jobs, re-checks the binding,
/// connection, project, workflow package and service identity, and starts runs
/// only through <see cref="IHostRunStarter.StartForActorAsync"/> with the stored
/// mapped-input snapshot and deterministic request key.
/// </summary>
internal sealed class EmailInboundTriggerWorker
{
    private readonly IEmailStore _store;
    private readonly IHostRunStarter _runs;
    private readonly IEmailInboundTargetValidator _targets;
    private readonly EmailWorkflowAudit _audit;
    private readonly TimeProvider _time;
    private readonly string _leaseOwner =
        $"email-trigger-worker:{Environment.ProcessId}:{Guid.NewGuid():N}";

    public EmailInboundTriggerWorker(
        IEmailStore store,
        IHostRunStarter runs,
        IEmailInboundTargetValidator targets,
        AuditTrail? audit = null,
        EmailWorkflowAudit? auditSink = null,
        TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(runs);
        ArgumentNullException.ThrowIfNull(targets);
        _store = store;
        _runs = runs;
        _targets = targets;
        _audit = auditSink ?? new EmailWorkflowAudit(audit);
        _time = time ?? TimeProvider.System;
    }

    public async Task<int> DispatchOnceAsync(CancellationToken cancellationToken = default)
    {
        _ = _store.ReapExpiredInboundTriggerLeases(_time.GetUtcNow());
        var due = _store.ListDueInboundTriggers(_time.GetUtcNow(), 20);
        var processed = 0;
        foreach (var dueTrigger in due)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var leased = _store.TryLeaseInboundTrigger(
                dueTrigger.OrganizationId, dueTrigger.TriggerId, _leaseOwner, _time.GetUtcNow());
            if (leased is null)
            {
                continue;
            }

            await DispatchOneAsync(leased, cancellationToken).ConfigureAwait(false);
            processed++;
        }

        return processed;
    }

    private async Task DispatchOneAsync(
        EmailTriggerJobRecord trigger,
        CancellationToken cancellationToken)
    {
        if (!_audit.Enabled)
        {
            return;
        }

        var binding = _store.GetInboundBinding(trigger.OrganizationId, trigger.BindingId);
        if (binding is null || binding.Status != EmailInboundBindingStatuses.Active)
        {
            FinalFailure(trigger, EmailInboundReasons.EndpointDisabled,
                "The inbound binding is disabled or missing.");
            return;
        }

        if (!string.Equals(binding.ProjectId, trigger.ProjectId, StringComparison.Ordinal)
            || !string.Equals(binding.WorkflowId, trigger.WorkflowId, StringComparison.Ordinal)
            || !string.Equals(binding.WorkflowVersion, trigger.WorkflowVersion, StringComparison.Ordinal)
            || !string.Equals(binding.ServiceIdentityId, trigger.ServiceIdentityId, StringComparison.Ordinal))
        {
            FinalFailure(trigger, EmailInboundReasons.TriggerUnavailable,
                "The inbound binding target changed.");
            return;
        }

        var connection = _store.GetConnection(trigger.OrganizationId, binding.ConnectionId);
        if (connection is null || connection.Status != EmailConnectionStatuses.Active)
        {
            FinalFailure(trigger, EmailInboundReasons.ConnectionDisabled,
                "The email connection is not active.");
            return;
        }

        var grant = _store.GetGrant(
            trigger.OrganizationId, binding.ConnectionId, binding.ProjectId);
        if (grant is null
            || !grant.Operations.Contains(EmailGrantOperations.Inbound, StringComparer.Ordinal))
        {
            FinalFailure(trigger, EmailInboundReasons.TriggerUnavailable,
                "The connection has no active inbound grant.");
            return;
        }

        var target = _targets.Validate(
            trigger.OrganizationId, trigger.ProjectId, trigger.WorkflowId,
            trigger.WorkflowVersion, trigger.ServiceIdentityId);
        if (!target.Valid)
        {
            FinalFailure(trigger, target.ReasonCode ?? EmailInboundReasons.TriggerUnavailable,
                target.SafeError ?? "The inbound target is not available.");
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
            FinalFailure(trigger, EmailInboundReasons.InputInvalid,
                "The stored mapped inputs are not valid.");
            return;
        }

        var identity = target.Package is null
            ? null
            : new HostRunStartActor(
                RbacPrincipal.ServiceType,
                trigger.ServiceIdentityId,
                trigger.ServiceIdentityId,
                UserId: null,
                trigger.ServiceIdentityId,
                AgentId: null,
                Scopes: ["read", "run"],
                OrganizationId: trigger.OrganizationId);
        if (identity is null)
        {
            FinalFailure(trigger, EmailInboundReasons.TriggerUnavailable,
                "The inbound target is not available.");
            return;
        }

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
                    identity, command, $"email:{trigger.TriggerId}", cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            _ = _store.RecordInboundTriggerFailure(
                trigger.OrganizationId, trigger.TriggerId, trigger.LeaseOwner ?? _leaseOwner,
                EmailInboundReasons.TriggerUnavailable,
                "The host stopped before the workflow start completed.",
                retryable: true, _time.GetUtcNow());
            throw;
        }
        catch (Exception)
        {
            RetryOrFail(trigger, EmailInboundReasons.TriggerUnavailable,
                "The workflow start failed with a transient host error.");
            return;
        }

        if (outcome.Response is not null)
        {
            var succeeded = _store.CompleteInboundTriggerSuccess(
                trigger.OrganizationId,
                trigger.TriggerId,
                trigger.LeaseOwner ?? _leaseOwner,
                outcome.Response.RunId,
                _time.GetUtcNow());
            if (succeeded)
            {
                RecordSafe(EmailAuditEvents.TriggerStarted, trigger, new Dictionary<string, object?>
                {
                    ["triggerId"] = trigger.TriggerId,
                    ["bindingId"] = trigger.BindingId,
                    ["receiptId"] = trigger.ReceiptId,
                    ["projectId"] = trigger.ProjectId,
                    ["runId"] = outcome.Response.RunId,
                    ["status"] = EmailTriggerStatuses.Succeeded,
                    ["attemptCount"] = trigger.Attempts,
                });
            }

            return;
        }

        var statusCode = ReadStatusCode(outcome.Problem);
        if (statusCode == 408 || statusCode == 429 || statusCode == 0 || statusCode >= 500)
        {
            RetryOrFail(trigger, EmailInboundReasons.TriggerUnavailable,
                "The workflow start is temporarily unavailable.");
            return;
        }

        FinalFailure(trigger, EmailInboundReasons.TriggerUnavailable,
            "The workflow start was refused by the host.");
    }

    private void RetryOrFail(
        EmailTriggerJobRecord trigger,
        string reasonCode,
        string detail)
    {
        var updated = _store.RecordInboundTriggerFailure(
            trigger.OrganizationId,
            trigger.TriggerId,
            trigger.LeaseOwner ?? _leaseOwner,
            reasonCode,
            detail,
            retryable: true,
            _time.GetUtcNow());
        if (updated.Status == EmailTriggerStatuses.Failed)
        {
            RecordSafe(EmailAuditEvents.TriggerFailed, updated, new Dictionary<string, object?>
            {
                ["triggerId"] = updated.TriggerId,
                ["bindingId"] = updated.BindingId,
                ["receiptId"] = updated.ReceiptId,
                ["projectId"] = updated.ProjectId,
                ["status"] = updated.Status,
                ["reasonCode"] = updated.LastErrorCode,
                ["attemptCount"] = updated.Attempts,
            });
        }
    }

    private void FinalFailure(
        EmailTriggerJobRecord trigger,
        string reasonCode,
        string detail)
    {
        var updated = _store.RecordInboundTriggerFailure(
            trigger.OrganizationId,
            trigger.TriggerId,
            trigger.LeaseOwner ?? _leaseOwner,
            reasonCode,
            detail,
            retryable: false,
            _time.GetUtcNow());
        RecordSafe(EmailAuditEvents.TriggerFailed, updated, new Dictionary<string, object?>
        {
            ["triggerId"] = updated.TriggerId,
            ["bindingId"] = updated.BindingId,
            ["receiptId"] = updated.ReceiptId,
            ["projectId"] = updated.ProjectId,
            ["status"] = updated.Status,
            ["reasonCode"] = updated.LastErrorCode,
            ["attemptCount"] = updated.Attempts,
        });
    }

    private void RecordSafe(
        string eventType,
        EmailTriggerJobRecord trigger,
        IReadOnlyDictionary<string, object?> metadata)
    {
        try
        {
            _audit.Record(
                eventType,
                "dispatch",
                "email_trigger",
                trigger.TriggerId,
                metadata,
                actorType: "system",
                bestEffort: true);
        }
        catch (Exception)
        {
            // A worker audit failure must not replay a successful host run.
        }
    }

    private static int ReadStatusCode(IResult? problem)
    {
        if (problem is null)
        {
            return 0;
        }

        if (problem is IStatusCodeHttpResult status && status.StatusCode is int declared)
        {
            return declared;
        }

        try
        {
            using var services = new ServiceCollection()
                .AddLogging()
                .BuildServiceProvider();
            var probe = new DefaultHttpContext { RequestServices = services };
            problem.ExecuteAsync(probe).GetAwaiter().GetResult();
            return probe.Response.StatusCode;
        }
        catch (Exception)
        {
            return 0;
        }
    }
}
