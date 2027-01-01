using System.Text;

using CronusFlow.Core.Compatibility;

namespace CronusFlow.Webhooks;

public static class WebhookDeliveryStatuses
{
    public const string Pending = "pending";
    public const string Dispatching = "dispatching";
    public const string Succeeded = "succeeded";
    public const string Failed = "failed";
    public const string Unknown = "unknown";

    public static bool IsValid(string? value) =>
        value is Pending or Dispatching or Succeeded or Failed or Unknown;

    public static bool IsTerminal(string? value) =>
        value is Succeeded or Failed or Unknown;
}

public static class WebhookDeliveryExceptionStatuses
{
    public const string Open = "open";
    public const string Resolved = "resolved";

    public static bool IsValid(string? value) => value is Open or Resolved;
}

public sealed record WebhookEventRecord(
    string EventId,
    string OrganizationId,
    string? ProjectId,
    string EventType,
    int SchemaVersion,
    string EventKey,
    string SubjectType,
    string SubjectId,
    string PayloadJson,
    DateTimeOffset OccurredAt,
    DateTimeOffset CapturedAt,
    DateTimeOffset ExpiresAt);

public sealed record WebhookDeliveryRecord(
    string DeliveryId,
    string OrganizationId,
    string SubscriptionId,
    string EventId,
    string IdempotencyKey,
    string Status,
    int Attempts,
    int TimeoutSeconds,
    string? LeaseOwner,
    DateTimeOffset? LeaseExpiresAt,
    DateTimeOffset NextAttemptAt,
    string? LastErrorCode,
    string? LastError,
    int? ResponseStatus,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? CompletedAt,
    DateTimeOffset ExpiresAt);

public sealed record WebhookDeliveryExceptionRecord(
    string ExceptionId,
    string OrganizationId,
    string DeliveryId,
    string SubscriptionId,
    string Status,
    string ReasonCode,
    string Detail,
    string? ResolutionNote,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ResolvedAt,
    DateTimeOffset UpdatedAt);

public sealed record WebhookDeliveryUnknownResult(
    WebhookDeliveryRecord Delivery,
    WebhookDeliveryExceptionRecord Exception);

public sealed record WebhookEventCaptureResult(
    WebhookEventRecord Event,
    IReadOnlyList<WebhookDeliveryRecord> Deliveries,
    bool CreatedEvent);

public sealed record WebhookDeliveryFilter(
    string? SubscriptionId = null,
    string? Status = null,
    DateTimeOffset? CreatedAfter = null,
    DateTimeOffset? CreatedBefore = null,
    string? Cursor = null,
    int Limit = WebhookLimits.DefaultListLimit);

public sealed record WebhookDeliveryPageRecord(
    IReadOnlyList<WebhookDeliveryRecord> Items,
    string? NextCursor);

public static class WebhookDeliveryCursor
{
    private const string Prefix = "whc:";
    private const int MaxLength = 256;

    public static string Encode(DateTimeOffset createdAt, string deliveryId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(deliveryId);
        var text = $"{Prefix}{createdAt.ToUniversalTime().Ticks}:{deliveryId}";
        return Convert.ToBase64String(Encoding.UTF8.GetBytes(text))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    public static bool TryDecode(
        string? cursor,
        out DateTimeOffset createdAt,
        out string deliveryId)
    {
        createdAt = default;
        deliveryId = string.Empty;
        if (string.IsNullOrWhiteSpace(cursor) || cursor.Length > MaxLength)
        {
            return false;
        }

        var normalized = cursor.Trim().Replace('-', '+').Replace('_', '/');
        var padding = normalized.Length % 4;
        if (padding > 0)
        {
            normalized = normalized.PadRight(normalized.Length + (4 - padding), '=');
        }

        try
        {
            var text = Encoding.UTF8.GetString(Convert.FromBase64String(normalized));
            if (!text.StartsWith(Prefix, StringComparison.Ordinal))
            {
                return false;
            }

            var parts = text[Prefix.Length..].Split(':', 2);
            if (parts.Length != 2
                || !long.TryParse(
                    parts[0],
                    System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture,
                    out var ticks)
                || ticks < DateTimeOffset.MinValue.UtcTicks
                || ticks > DateTimeOffset.MaxValue.UtcTicks
                || !WebhookSecretReferences.IsSafeId(parts[1]))
            {
                return false;
            }

            createdAt = new DateTimeOffset(ticks, TimeSpan.Zero);
            deliveryId = parts[1];
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }
}

public static class WebhookRetention
{
    public const int DefaultDays = 30;
    public const int MinDays = 1;
    public const int MaxDays = 365;
    public const string EnvironmentVariable = "CRONUSFLOW_WEBHOOK_RETENTION_DAYS";

    public static int ResolveDays(string? value)
    {
        if (!int.TryParse(
                value?.Trim(),
                System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture,
                out var days)
            || days < MinDays
            || days > MaxDays)
        {
            return DefaultDays;
        }

        return days;
    }

    public static int ResolveFromEnvironment() =>
        ResolveDays(BrandEnvironment.Get(EnvironmentVariable));

    public static int ValidateDays(int days)
    {
        if (days < MinDays || days > MaxDays)
        {
            throw new WebhookValidationException(
                $"retentionDays must be {MinDays}-{MaxDays}.");
        }

        return days;
    }

    public static DateTimeOffset ExpiryFrom(DateTimeOffset now, int days) =>
        now.ToUniversalTime().AddDays(ValidateDays(days));
}

public sealed record WebhookEnvelopeBuildResult(
    bool Success,
    string? PayloadJson,
    string? DropReason);

/// <summary>
/// Builds the one canonical platform event envelope. The exact returned bytes
/// are stored once in webhook_events.payload_json and sent unchanged on every
/// delivery attempt. Safe drop reasons let capture audit oversized or invalid
/// payloads without truncating the event.
/// </summary>
public static class WebhookEnvelope
{
    public const string DropPayloadTooLarge = "payload.too_large";
    public const string DropPayloadInvalid = "payload.invalid";

    public static WebhookEnvelopeBuildResult Build(
        string eventId,
        string eventType,
        DateTimeOffset occurredAt,
        string organizationId,
        string? projectId,
        string subjectType,
        string subjectId,
        string? correlationId,
        System.Text.Json.JsonElement data)
    {
        if (!WebhookSecretReferences.IsSafeId(eventId)
            || !WebhookEventCatalogue.Contains(eventType)
            || !WebhookSecretReferences.IsSafeId(organizationId)
            || !WebhookSecretReferences.IsSafeId(subjectType)
            || !WebhookSecretReferences.IsSafeId(subjectId)
            || (projectId is not null && !WebhookSecretReferences.IsSafeId(projectId))
            || (correlationId is not null && !WebhookSecretReferences.IsSafeId(correlationId)))
        {
            return new WebhookEnvelopeBuildResult(false, null, DropPayloadInvalid);
        }

        var catalogueEntry = WebhookEventCatalogue.Find(eventType)!;
        if (data.ValueKind != System.Text.Json.JsonValueKind.Object)
        {
            return new WebhookEnvelopeBuildResult(false, null, DropPayloadInvalid);
        }

        if (catalogueEntry.Source == WebhookEventCatalogue.SourceOperations)
        {
            if (Encoding.UTF8.GetByteCount(data.GetRawText()) > 4096)
            {
                return new WebhookEnvelopeBuildResult(false, null, DropPayloadTooLarge);
            }
        }
        else
        {
            var allowed = catalogueEntry.DataFields ?? [];
            foreach (var property in data.EnumerateObject())
            {
                if (!allowed.Contains(property.Name, StringComparer.Ordinal))
                {
                    return new WebhookEnvelopeBuildResult(false, null, DropPayloadInvalid);
                }

                if (property.Value.ValueKind is System.Text.Json.JsonValueKind.Object
                    or System.Text.Json.JsonValueKind.Array)
                {
                    return new WebhookEnvelopeBuildResult(false, null, DropPayloadInvalid);
                }

                if (property.Value.ValueKind == System.Text.Json.JsonValueKind.String)
                {
                    var text = property.Value.GetString() ?? string.Empty;
                    if (text.Length > 256 || text.Any(char.IsControl))
                    {
                        return new WebhookEnvelopeBuildResult(false, null, DropPayloadInvalid);
                    }
                }
            }
        }

        using var stream = new MemoryStream();
        using (var writer = new System.Text.Json.Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteString("id", eventId);
            writer.WriteString("type", eventType);
            writer.WriteNumber("schemaVersion", WebhookLimits.SchemaVersion);
            writer.WriteString(
                "occurredAt",
                occurredAt.ToUniversalTime().ToString(
                    "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'",
                    System.Globalization.CultureInfo.InvariantCulture));
            writer.WriteString("organizationId", organizationId);
            if (!string.IsNullOrWhiteSpace(projectId))
            {
                writer.WriteString("projectId", projectId);
            }

            if (!string.IsNullOrWhiteSpace(correlationId))
            {
                writer.WriteString("correlationId", correlationId);
            }

            writer.WritePropertyName("subject");
            writer.WriteStartObject();
            writer.WriteString("type", subjectType);
            writer.WriteString("id", subjectId);
            writer.WriteEndObject();
            writer.WritePropertyName("data");
            data.WriteTo(writer);
            writer.WriteEndObject();
        }

        if (stream.Length > WebhookLimits.MaxEnvelopeBytes)
        {
            return new WebhookEnvelopeBuildResult(false, null, DropPayloadTooLarge);
        }

        return new WebhookEnvelopeBuildResult(
            true,
            Encoding.UTF8.GetString(stream.ToArray()),
            null);
    }
}
