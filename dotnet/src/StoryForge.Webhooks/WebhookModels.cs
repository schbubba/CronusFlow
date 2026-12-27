namespace StoryForge.Webhooks;

public static class WebhookSubscriptionStatuses
{
    public const string Active = "active";
    public const string Disabled = "disabled";
    public const string Deleted = "deleted";

    public static bool IsValid(string? value) => value is Active or Disabled or Deleted;

    public static bool IsManageable(string? value) => value is Active or Disabled;
}

public static class WebhookInboundEndpointStatuses
{
    public const string Active = "active";
    public const string Disabled = "disabled";
    public const string Deleted = "deleted";

    public static bool IsValid(string? value) => value is Active or Disabled or Deleted;

    public static bool IsManageable(string? value) => value is Active or Disabled;
}

public static class WebhookLimits
{
    public const int SchemaVersion = 1;
    public const int MaxEnvelopeBytes = 16384;
    public const int MaxNameLength = 120;
    public const int MaxTargetUrlLength = 1024;
    public const int MaxIdLength = 128;
    public const int MaxIdempotencyKeyLength = 128;
    public const int MaxMappingBytes = 16384;
    public const int MaxPointerLength = 256;
    public const int MaxPointerSegments = 8;
    public const int MaxConstantStringLength = 512;
    public const int MinBodyBytes = 256;
    public const int MaxBodyBytes = 1048576;
    public const int DefaultBodyBytes = 16384;
    public const int MinRateLimitPerMinute = 1;
    public const int MaxRateLimitPerMinute = 600;
    public const int DefaultRateLimitPerMinute = 60;
    public const int MinReplayWindowSeconds = 30;
    public const int MaxReplayWindowSeconds = 86400;
    public const int DefaultReplayWindowSeconds = 300;
    public const int DefaultDeliveryTimeoutSeconds = 10;
    public const int MinDeliveryTimeoutSeconds = 1;
    public const int MaxDeliveryTimeoutSeconds = 60;
    public const int MaxDeliveryAttempts = 5;
    public const int InitialRetryBackoffSeconds = 30;
    public const int MaxRetryBackoffSeconds = 900;
    public const int DefaultListLimit = 50;
    public const int MaxListLimit = 200;
    public const int MaxExceptionNoteLength = 500;
    public const int MaxEventKeyLength = 256;
    public const int MaxSafeErrorLength = 512;
}

public static class WebhookIds
{
    public static string NewSubscriptionId() => $"whs_{Guid.NewGuid():N}";

    public static string NewEndpointId() => $"whe_{Guid.NewGuid():N}";

    public static string NewEventId() => $"wevt_{Guid.NewGuid():N}";

    public static string NewDeliveryId() => $"whd_{Guid.NewGuid():N}";

    public static string NewExceptionId() => $"whx_{Guid.NewGuid():N}";

    public static string NewInboundReceiptId() => $"whr_{Guid.NewGuid():N}";

    public static string NewInboundTriggerId() => $"wht_{Guid.NewGuid():N}";

    /// <summary>
    /// Deterministic run-start request key for one inbound endpoint and event.
    /// It stays the same across trigger retries so a reused run is returned
    /// instead of starting a second run.
    /// </summary>
    public static string InboundTriggerRequestKey(string endpointId, string eventId)
    {
        var bytes = System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes($"{endpointId}:{eventId}"));
        return "whk_" + Convert.ToHexString(bytes)[..32].ToLowerInvariant();
    }

    /// <summary>Stable delivery idempotency key derived from subscription and event id.</summary>
    public static string DeliveryIdempotencyKey(string subscriptionId, string eventId)
    {
        var bytes = System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes($"{subscriptionId}:{eventId}"));
        return "whd_" + Convert.ToHexString(bytes)[..32].ToLowerInvariant();
    }
}

public sealed record WebhookSubscriptionRecord(
    string OrganizationId,
    string SubscriptionId,
    string Name,
    string? ProjectId,
    string TargetUrl,
    IReadOnlyList<string> EventTypes,
    int SchemaVersion,
    string SecretReference,
    string Status,
    int Version,
    DateTimeOffset? SecretUpdatedAt,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? DeletedAt);

public sealed record WebhookSubscriptionUpdate(
    string? Name,
    string? TargetUrl,
    IReadOnlyList<string>? EventTypes,
    int? SchemaVersion,
    string? Status);

public sealed record WebhookInboundEndpointRecord(
    string OrganizationId,
    string EndpointId,
    string Name,
    string ProjectId,
    string WorkflowId,
    string WorkflowVersion,
    string ServiceIdentityId,
    string InputMappingJson,
    string SecretReference,
    string Status,
    int MaxBodyBytes,
    int RateLimitPerMinute,
    int ReplayWindowSeconds,
    int Version,
    DateTimeOffset? SecretUpdatedAt,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? DeletedAt);

public sealed record WebhookInboundEndpointUpdate(
    string? Name,
    string? ProjectId,
    string? WorkflowId,
    string? WorkflowVersion,
    string? ServiceIdentityId,
    string? InputMappingJson,
    string? Status,
    int? MaxBodyBytes,
    int? RateLimitPerMinute,
    int? ReplayWindowSeconds);

public sealed record WebhookIdempotencyRecord(
    string OrganizationId,
    string IdempotencyKey,
    string RequestFingerprint,
    int ResponseStatus,
    string ResponseContentType,
    string? ResponseLocation,
    string? ResponseBody,
    string? ResourceId,
    DateTimeOffset CreatedAt);

public sealed record WebhookMigrationRecord(
    int Version,
    string Name,
    DateTimeOffset AppliedAt);
