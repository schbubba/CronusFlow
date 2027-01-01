using System.Text;

namespace CronusFlow.Webhooks;

public static class WebhookInboundReceiptStatuses
{
    public const string Accepted = "accepted";
    public const string Duplicate = "duplicate";
    public const string Rejected = "rejected";

    public static bool IsValid(string? value) =>
        value is Accepted or Duplicate or Rejected;
}

public static class WebhookInboundTriggerStatuses
{
    public const string Pending = "pending";
    public const string Dispatching = "dispatching";
    public const string Succeeded = "succeeded";
    public const string Failed = "failed";

    public static bool IsValid(string? value) =>
        value is Pending or Dispatching or Succeeded or Failed;

    public static bool IsTerminal(string? value) =>
        value is Succeeded or Failed;
}

public sealed class WebhookRateLimitedException : Exception
{
    public WebhookRateLimitedException()
        : base("The inbound endpoint rate limit was exceeded.")
    {
    }
}

public static class WebhookInboundReasons
{
    public const string EndpointDisabled = "endpoint.disabled";
    public const string PayloadTooLarge = "payload.too_large";
    public const string SecretUnavailable = "secret.unavailable";
    public const string SignatureInvalid = "signature.invalid";
    public const string TimestampExpired = "timestamp.expired";
    public const string EventConflict = "event.conflict";
    public const string TriggerInvalidInput = "trigger.invalid_input";
    public const string TriggerUnavailable = "trigger.unavailable";
    public const string RateLimited = "rate.limited";
}

public sealed record WebhookInboundReceiptRecord(
    string ReceiptId,
    string OrganizationId,
    string EndpointId,
    string? EventId,
    string Status,
    string? ReasonCode,
    string? PayloadHash,
    int? PayloadBytes,
    string? TriggerId,
    DateTimeOffset ReceivedAt,
    DateTimeOffset ExpiresAt);

public sealed record WebhookInboundTriggerRecord(
    string TriggerId,
    string OrganizationId,
    string EndpointId,
    string ReceiptId,
    string EventId,
    string RequestKey,
    string ProjectId,
    string WorkflowId,
    string WorkflowVersion,
    string ServiceIdentityId,
    string MappedInputsJson,
    string Status,
    int Attempts,
    string? LeaseOwner,
    DateTimeOffset? LeaseExpiresAt,
    DateTimeOffset NextAttemptAt,
    string? LastErrorCode,
    string? LastError,
    string? RunId,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? CompletedAt,
    DateTimeOffset ExpiresAt);

public enum WebhookInboundAcceptOutcome
{
    Accepted,
    Duplicate,
    Conflict,
}

public sealed record WebhookInboundAcceptResult(
    WebhookInboundAcceptOutcome Outcome,
    WebhookInboundReceiptRecord Receipt,
    WebhookInboundTriggerRecord? Trigger,
    WebhookInboundReceiptRecord? ExistingReceipt,
    WebhookInboundTriggerRecord? ExistingTrigger);

public sealed record WebhookInboundReceiptFilter(
    string? EndpointId = null,
    string? Status = null,
    DateTimeOffset? ReceivedAfter = null,
    DateTimeOffset? ReceivedBefore = null,
    string? Cursor = null,
    int Limit = WebhookLimits.DefaultListLimit);

public sealed record WebhookInboundReceiptPageRecord(
    IReadOnlyList<WebhookInboundReceiptRecord> Items,
    string? NextCursor);

public sealed record WebhookInboundTriggerFilter(
    string? EndpointId = null,
    string? Status = null,
    DateTimeOffset? CreatedAfter = null,
    DateTimeOffset? CreatedBefore = null,
    string? Cursor = null,
    int Limit = WebhookLimits.DefaultListLimit);

public sealed record WebhookInboundTriggerPageRecord(
    IReadOnlyList<WebhookInboundTriggerRecord> Items,
    string? NextCursor);

public static class WebhookInboundReceiptCursor
{
    private const string Prefix = "whr:";

    public static string Encode(DateTimeOffset receivedAt, string receiptId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(receiptId);
        var text = $"{Prefix}{receivedAt.ToUniversalTime().Ticks}:{receiptId}";
        return Convert.ToBase64String(Encoding.UTF8.GetBytes(text))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    public static bool TryDecode(
        string? cursor,
        out DateTimeOffset receivedAt,
        out string receiptId)
    {
        receivedAt = default;
        receiptId = string.Empty;
        if (!WebhookInboundCursor.TryDecode(cursor, Prefix, out var ticks, out var id)
            || !WebhookSecretReferences.IsSafeId(id))
        {
            return false;
        }

        receivedAt = new DateTimeOffset(ticks, TimeSpan.Zero);
        receiptId = id;
        return true;
    }
}

public static class WebhookInboundTriggerCursor
{
    private const string Prefix = "wht:";

    public static string Encode(DateTimeOffset createdAt, string triggerId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(triggerId);
        var text = $"{Prefix}{createdAt.ToUniversalTime().Ticks}:{triggerId}";
        return Convert.ToBase64String(Encoding.UTF8.GetBytes(text))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    public static bool TryDecode(
        string? cursor,
        out DateTimeOffset createdAt,
        out string triggerId)
    {
        createdAt = default;
        triggerId = string.Empty;
        if (!WebhookInboundCursor.TryDecode(cursor, Prefix, out var ticks, out var id)
            || !WebhookSecretReferences.IsSafeId(id))
        {
            return false;
        }

        createdAt = new DateTimeOffset(ticks, TimeSpan.Zero);
        triggerId = id;
        return true;
    }
}

internal static class WebhookInboundCursor
{
    private const int MaxLength = 256;

    public static bool TryDecode(
        string? cursor,
        string prefix,
        out long ticks,
        out string id)
    {
        ticks = 0;
        id = string.Empty;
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
            if (!text.StartsWith(prefix, StringComparison.Ordinal))
            {
                return false;
            }

            var parts = text[prefix.Length..].Split(':', 2);
            if (parts.Length != 2
                || !long.TryParse(
                    parts[0],
                    System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture,
                    out ticks)
                || ticks < DateTimeOffset.MinValue.UtcTicks
                || ticks > DateTimeOffset.MaxValue.UtcTicks)
            {
                return false;
            }

            id = parts[1];
            return id.Length > 0;
        }
        catch (FormatException)
        {
            return false;
        }
    }
}
