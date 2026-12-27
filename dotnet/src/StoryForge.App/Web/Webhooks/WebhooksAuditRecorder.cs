using Microsoft.AspNetCore.Http;
using StoryForge.App.Audit;

namespace StoryForge.App.Web.Webhooks;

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

    public const string WebhooksCategory = "webhooks";
    public const string CredentialsCategory = "credentials";
}

/// <summary>
/// Host adapter that writes approved webhook audit events under the webhooks
/// and credentials categories. Management mutations preflight audit and record
/// with a rollback action so a failed audit never reports success.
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
}
