using System.Text.Json;
using StoryForge.Webhooks;

namespace StoryForge.App.Web.Webhooks;

internal sealed record WebhookSubscriptionDto(
    string OrganizationId,
    string SubscriptionId,
    string Name,
    string? ProjectId,
    string TargetUrl,
    IReadOnlyList<string> EventTypes,
    int SchemaVersion,
    string Status,
    int Version,
    DateTimeOffset? SecretUpdatedAt,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? DeletedAt);

internal sealed record WebhookInboundEndpointDto(
    string OrganizationId,
    string EndpointId,
    string Name,
    string ProjectId,
    string WorkflowId,
    string WorkflowVersion,
    string ServiceIdentityId,
    JsonElement InputMapping,
    string Status,
    int MaxBodyBytes,
    int RateLimitPerMinute,
    int ReplayWindowSeconds,
    int Version,
    DateTimeOffset? SecretUpdatedAt,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? DeletedAt);

internal sealed record WebhookCatalogueEventDto(
    string Type,
    string Source,
    string Description,
    IReadOnlyList<string>? DataFields);

internal sealed record WebhookEventCatalogueDto(
    int SchemaVersion,
    int MaxEnvelopeBytes,
    IReadOnlyList<WebhookCatalogueEventDto> Events);

internal sealed record WebhookSecretStatusDto(
    string Kind,
    string WebhookId,
    bool SecretSet,
    bool RestartRequired,
    string? Warning,
    DateTimeOffset? SecretUpdatedAt);

internal sealed record WebhookOverviewCountsDto(int Active, int Disabled, int Total);

internal sealed record WebhookOverviewDto(
    DateTimeOffset AsOf,
    int CatalogueSchemaVersion,
    WebhookOverviewCountsDto Subscriptions,
    WebhookOverviewCountsDto Endpoints,
    IReadOnlyList<WebhookSubscriptionDto> RecentSubscriptions,
    IReadOnlyList<WebhookInboundEndpointDto> RecentEndpoints);

internal sealed record WebhookDeliveryDto(
    string OrganizationId,
    string DeliveryId,
    string SubscriptionId,
    string EventId,
    string Status,
    int Attempts,
    int TimeoutSeconds,
    DateTimeOffset NextAttemptAt,
    string? LastErrorCode,
    string? LastError,
    int? ResponseStatus,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? CompletedAt,
    DateTimeOffset ExpiresAt);

internal sealed record WebhookDeliveryExceptionDto(
    string OrganizationId,
    string ExceptionId,
    string DeliveryId,
    string SubscriptionId,
    string Status,
    string ReasonCode,
    string Detail,
    string? ResolutionNote,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ResolvedAt,
    DateTimeOffset UpdatedAt);

internal sealed record WebhookDeliveryListDto(
    IReadOnlyList<WebhookDeliveryDto> Items,
    string? NextCursor);

internal sealed record WebhookDeliveryDetailDto(
    WebhookDeliveryDto Delivery,
    WebhookDeliveryExceptionDto? Exception);

internal sealed record WebhookInboundReceiptDto(
    string OrganizationId,
    string ReceiptId,
    string EndpointId,
    string? EventId,
    string Status,
    string? ReasonCode,
    string? PayloadHash,
    int? PayloadBytes,
    string? TriggerId,
    DateTimeOffset ReceivedAt,
    DateTimeOffset ExpiresAt);

internal sealed record WebhookInboundReceiptListDto(
    IReadOnlyList<WebhookInboundReceiptDto> Items,
    string? NextCursor);

internal sealed record WebhookInboundTriggerDto(
    string OrganizationId,
    string TriggerId,
    string EndpointId,
    string ReceiptId,
    string EventId,
    string RequestKey,
    string ProjectId,
    string WorkflowId,
    string WorkflowVersion,
    string ServiceIdentityId,
    string Status,
    int Attempts,
    DateTimeOffset NextAttemptAt,
    string? LastErrorCode,
    string? LastError,
    string? RunId,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? CompletedAt,
    DateTimeOffset ExpiresAt);

internal sealed record WebhookInboundTriggerListDto(
    IReadOnlyList<WebhookInboundTriggerDto> Items,
    string? NextCursor);

internal sealed record WebhookInboundReceiverResponseDto(
    bool Accepted,
    bool Duplicate,
    string ReceiptId,
    string? TriggerId);

internal static class WebhooksDtoMapper
{
    public static WebhookSubscriptionDto ToDto(WebhookSubscriptionRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        return new WebhookSubscriptionDto(
            record.OrganizationId,
            record.SubscriptionId,
            record.Name,
            record.ProjectId,
            record.TargetUrl,
            record.EventTypes,
            record.SchemaVersion,
            record.Status,
            record.Version,
            record.SecretUpdatedAt,
            record.CreatedAt,
            record.UpdatedAt,
            record.DeletedAt);
    }

    public static WebhookInboundEndpointDto ToDto(WebhookInboundEndpointRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        using var document = JsonDocument.Parse(record.InputMappingJson);
        return new WebhookInboundEndpointDto(
            record.OrganizationId,
            record.EndpointId,
            record.Name,
            record.ProjectId,
            record.WorkflowId,
            record.WorkflowVersion,
            record.ServiceIdentityId,
            document.RootElement.Clone(),
            record.Status,
            record.MaxBodyBytes,
            record.RateLimitPerMinute,
            record.ReplayWindowSeconds,
            record.Version,
            record.SecretUpdatedAt,
            record.CreatedAt,
            record.UpdatedAt,
            record.DeletedAt);
    }

    public static WebhookEventCatalogueDto ToDto() =>
        new(
            WebhookEventCatalogue.SchemaVersion,
            WebhookEventCatalogue.MaxEnvelopeBytes,
            WebhookEventCatalogue.Entries
                .Select(entry => new WebhookCatalogueEventDto(
                    entry.Type,
                    entry.Source,
                    entry.Description,
                    entry.DataFields))
                .ToArray());

    public static WebhookDeliveryDto ToDto(WebhookDeliveryRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        return new WebhookDeliveryDto(
            record.OrganizationId,
            record.DeliveryId,
            record.SubscriptionId,
            record.EventId,
            record.Status,
            record.Attempts,
            record.TimeoutSeconds,
            record.NextAttemptAt,
            record.LastErrorCode,
            record.LastError,
            record.ResponseStatus,
            record.CreatedAt,
            record.UpdatedAt,
            record.CompletedAt,
            record.ExpiresAt);
    }

    public static WebhookDeliveryExceptionDto ToDto(WebhookDeliveryExceptionRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        return new WebhookDeliveryExceptionDto(
            record.OrganizationId,
            record.ExceptionId,
            record.DeliveryId,
            record.SubscriptionId,
            record.Status,
            record.ReasonCode,
            record.Detail,
            record.ResolutionNote,
            record.CreatedAt,
            record.ResolvedAt,
            record.UpdatedAt);
    }

    public static WebhookInboundReceiptDto ToDto(WebhookInboundReceiptRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        return new WebhookInboundReceiptDto(
            record.OrganizationId,
            record.ReceiptId,
            record.EndpointId,
            record.EventId,
            record.Status,
            record.ReasonCode,
            record.PayloadHash,
            record.PayloadBytes,
            record.TriggerId,
            record.ReceivedAt,
            record.ExpiresAt);
    }

    public static WebhookInboundTriggerDto ToDto(WebhookInboundTriggerRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        return new WebhookInboundTriggerDto(
            record.OrganizationId,
            record.TriggerId,
            record.EndpointId,
            record.ReceiptId,
            record.EventId,
            record.RequestKey,
            record.ProjectId,
            record.WorkflowId,
            record.WorkflowVersion,
            record.ServiceIdentityId,
            record.Status,
            record.Attempts,
            record.NextAttemptAt,
            record.LastErrorCode,
            record.LastError,
            record.RunId,
            record.CreatedAt,
            record.UpdatedAt,
            record.CompletedAt,
            record.ExpiresAt);
    }

    public static WebhookSecretStatusDto ToStatusDto(
        string kind,
        string webhookId,
        WebhookSecretVaultStatus status,
        DateTimeOffset? secretUpdatedAt) =>
        new(
            kind,
            webhookId,
            status.SecretSet,
            status.RestartRequired,
            status.Warning,
            secretUpdatedAt);
}
