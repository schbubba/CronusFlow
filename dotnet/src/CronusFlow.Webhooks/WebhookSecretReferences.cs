namespace CronusFlow.Webhooks;

/// <summary>
/// Canonical, non-secret vault references for platform webhook secrets.
/// Values never belong in webhooks.db, API responses, logs or audit.
/// </summary>
public static class WebhookSecretReferences
{
    public const string SubscriptionsKind = "subscriptions";
    public const string InboundKind = "inbound";

    public const string Prefix = "vault://webhooks/";

    public static bool IsValidKind(string? kind) =>
        kind is SubscriptionsKind or InboundKind;

    public static string ForSubscription(string organizationId, string subscriptionId) =>
        $"{Prefix}{SubscriptionsKind}/{RequireId(organizationId, "organizationId")}/{RequireId(subscriptionId, "subscriptionId")}";

    public static string ForInboundEndpoint(string organizationId, string endpointId) =>
        $"{Prefix}{InboundKind}/{RequireId(organizationId, "organizationId")}/{RequireId(endpointId, "endpointId")}";

    public static bool TryParse(
        string? reference,
        out string kind,
        out string organizationId,
        out string webhookId)
    {
        kind = string.Empty;
        organizationId = string.Empty;
        webhookId = string.Empty;
        if (string.IsNullOrWhiteSpace(reference)
            || !reference.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return false;
        }

        var parts = reference[Prefix.Length..].Split('/');
        if (parts.Length != 3
            || !IsValidKind(parts[0])
            || !IsSafeId(parts[1])
            || !IsSafeId(parts[2]))
        {
            return false;
        }

        kind = parts[0];
        organizationId = parts[1];
        webhookId = parts[2];
        return true;
    }

    public static bool IsValidForSubscription(
        string? reference,
        string organizationId,
        string subscriptionId) =>
        TryParse(reference, out var kind, out var org, out var id)
        && kind == SubscriptionsKind
        && string.Equals(org, organizationId, StringComparison.Ordinal)
        && string.Equals(id, subscriptionId, StringComparison.Ordinal);

    public static bool IsValidForInboundEndpoint(
        string? reference,
        string organizationId,
        string endpointId) =>
        TryParse(reference, out var kind, out var org, out var id)
        && kind == InboundKind
        && string.Equals(org, organizationId, StringComparison.Ordinal)
        && string.Equals(id, endpointId, StringComparison.Ordinal);

    public static bool IsSafeId(string? value) =>
        !string.IsNullOrEmpty(value)
        && value.Length <= WebhookLimits.MaxIdLength
        && value.All(character =>
            char.IsAsciiLetterOrDigit(character)
            || character is '_' or '-' or '.' or ':');

    private static string RequireId(string? value, string parameter)
    {
        if (!IsSafeId(value))
        {
            throw new WebhookValidationException(
                $"{parameter} must be a bounded safe identifier.");
        }

        return value!;
    }
}
