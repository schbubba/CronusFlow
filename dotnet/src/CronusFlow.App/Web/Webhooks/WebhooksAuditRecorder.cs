using System.Text.Json;
using Microsoft.AspNetCore.Http;
using CronusFlow.App.Audit;

namespace CronusFlow.App.Web.Webhooks;

internal static class WebhooksAuditEvents
{
    public const string SubscriptionCreated = "webhook.subscription.created";
    public const string SubscriptionUpdated = "webhook.subscription.updated";
    public const string SubscriptionDisabled = "webhook.subscription.disabled";
    public const string SubscriptionEnabled = "webhook.subscription.enabled";
    public const string SubscriptionDeleted = "webhook.subscription.deleted";
    public const string EndpointCreated = "webhook.endpoint.created";
    public const string EndpointUpdated = "webhook.endpoint.updated";
    public const string EndpointDisabled = "webhook.endpoint.disabled";
    public const string EndpointEnabled = "webhook.endpoint.enabled";
    public const string EndpointDeleted = "webhook.endpoint.deleted";
    public const string SecretUpdated = "webhook.secret.updated";
    public const string DeliverySucceeded = "webhook.delivery.succeeded";
    public const string DeliveryFailed = "webhook.delivery.failed";
    public const string DeliveryUnknown = "webhook.delivery.unknown";
    public const string DeliveryRetried = "webhook.delivery.retried";
    public const string DeliveryExceptionResolved = "webhook.delivery_exception.resolved";
    public const string EventDropped = "webhook.event.dropped";
    public const string InboundAccepted = "webhook.inbound.accepted";
    public const string InboundDuplicate = "webhook.inbound.duplicate";
    public const string InboundRejected = "webhook.inbound.rejected";
    public const string TriggerDispatched = "webhook.trigger.dispatched";
    public const string TriggerFailed = "webhook.trigger.failed";
    public const string TriggerRetried = "webhook.trigger.retried";

    public const string WebhooksCategory = "webhooks";
    public const string CredentialsCategory = "credentials";
}

/// <summary>
/// Host adapter that writes approved webhook audit events under the webhooks
/// and credentials categories. Management mutations preflight audit and record
/// with a rollback action so a failed audit never reports success. Background
/// workers use mandatory-background audit and never mark success without it.
/// </summary>
internal sealed class WebhooksAuditRecorder
{
    private readonly AuditTrail? _audit;

    public WebhooksAuditRecorder(AuditTrail? audit) => _audit = audit;

    public IResult? Preflight() => AuditEndpointSupport.EnsureAvailable(_audit);

    public void RecordMandatory(
        HttpContext context,
        string eventType,
        string category,
        string action,
        string targetType,
        string targetId,
        object metadata,
        Action? rollback = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentException.ThrowIfNullOrWhiteSpace(eventType);
        ArgumentException.ThrowIfNullOrWhiteSpace(category);
        ArgumentException.ThrowIfNullOrWhiteSpace(action);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetType);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetId);
        ArgumentNullException.ThrowIfNull(metadata);
        if (_audit is null)
        {
            rollback?.Invoke();
            throw new AuditUnavailableException("Audit is not configured.");
        }

        AuditEndpointSupport.Record(
            context,
            _audit,
            eventType,
            category,
            action,
            "success",
            "info",
            targetType,
            targetId,
            metadata,
            rollback: rollback,
            actorType: "human");
    }

    public void RecordMandatoryBackground(
        string eventType,
        string category,
        string action,
        string targetType,
        string targetId,
        object metadata,
        string? requestId = null) =>
        RecordBackground(
            requireAvailable: true,
            eventType,
            category,
            action,
            targetType,
            targetId,
            metadata,
            requestId);

    /// <summary>
    /// Records a dropped-event audit. It uses the audit trail's durable outbox
    /// when the store is unavailable so one dropped event cannot stall the
    /// source cursor; callers treat a hard audit failure as best effort.
    /// </summary>
    public void RecordDroppedBackground(
        string eventType,
        string category,
        string action,
        string targetType,
        string targetId,
        object metadata,
        string? requestId = null) =>
        RecordBackground(
            requireAvailable: false,
            eventType,
            category,
            action,
            targetType,
            targetId,
            metadata,
            requestId);

    private void RecordBackground(
        bool requireAvailable,
        string eventType,
        string category,
        string action,
        string targetType,
        string targetId,
        object metadata,
        string? requestId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(eventType);
        ArgumentException.ThrowIfNullOrWhiteSpace(category);
        ArgumentException.ThrowIfNullOrWhiteSpace(action);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetType);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetId);
        ArgumentNullException.ThrowIfNull(metadata);
        if (_audit is null)
        {
            throw new AuditUnavailableException("Audit is not configured.");
        }

        if (requireAvailable)
        {
            _audit.RequireAvailable();
        }

        var element = JsonSerializer.SerializeToElement(metadata, AuditContract.Json);
        var name = string.IsNullOrWhiteSpace(requestId) ? "webhook-worker" : requestId.Trim();
        if (name.Length > 128)
        {
            name = name[..128];
        }

        _audit.Record(new AuditEventSubmission(
            AuditContract.SchemaVersion,
            null,
            eventType,
            category,
            DateTimeOffset.UtcNow,
            "success",
            "info",
            new AuditActorRef("service", AuditService.HostProducer, name),
            null,
            new AuditTargetRef(targetType, targetId),
            action,
            null,
            element,
            new AuditSourceRef(
                AuditService.HostProducer,
                RequestId: requestId,
                CorrelationId: requestId)));
    }
}
