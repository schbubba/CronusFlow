using System.Net;
using CronusFlow.Core.Webhooks;

namespace CronusFlow.Webhooks;

public sealed class WebhookValidationException : Exception
{
    public WebhookValidationException(string message)
        : base(message)
    {
    }

    public WebhookValidationException(string message, Exception? innerException)
        : base(message, innerException)
    {
    }
}

public sealed class WebhookConflictException : Exception
{
    public WebhookConflictException(string message)
        : base(message)
    {
    }
}

public sealed class WebhookVersionConflictException : Exception
{
    public WebhookVersionConflictException(string message)
        : base(message)
    {
    }
}

/// <summary>Record-level validation for subscriptions and inbound endpoints.</summary>
public static class WebhookValidation
{
    public static string NormalizeName(string? value, string parameter = "name")
    {
        var text = value?.Trim() ?? string.Empty;
        if (text.Length == 0
            || text.Length > WebhookLimits.MaxNameLength
            || text.Any(character => char.IsControl(character)))
        {
            throw new WebhookValidationException(
                $"{parameter} must be 1-{WebhookLimits.MaxNameLength} printable characters.");
        }

        return text;
    }

    public static Uri ValidateTargetUrl(string? value)
    {
        if (!PublicWebhookPolicy.TryParseOutboundEndpointUrl(value, out var uri, out var error))
        {
            throw new WebhookValidationException(error ?? "targetUrl is not allowed.");
        }

        return uri!;
    }

    public static async Task<Uri> ValidateTargetUrlAsync(
        string? value,
        CancellationToken cancellationToken,
        Func<string, CancellationToken, Task<IReadOnlyList<IPAddress>>>? resolver = null)
    {
        var uri = ValidateTargetUrl(value);
        try
        {
            await PublicWebhookPolicy.ValidateForSaveAsync(
                    uri,
                    cancellationToken,
                    resolver)
                .ConfigureAwait(false);
        }
        catch (PublicWebhookBlockedException exception)
        {
            throw new WebhookValidationException(exception.Message, exception);
        }

        return uri;
    }

    public static IReadOnlyList<string> NormalizeEventTypes(IReadOnlyList<string>? eventTypes)
    {
        if (eventTypes is null || eventTypes.Count == 0)
        {
            throw new WebhookValidationException(
                "eventTypes must contain at least one approved event type.");
        }

        if (eventTypes.Count > WebhookEventCatalogue.Entries.Count)
        {
            throw new WebhookValidationException("eventTypes contains too many entries.");
        }

        var result = new List<string>(eventTypes.Count);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var value in eventTypes)
        {
            var type = value?.Trim() ?? string.Empty;
            if (!WebhookEventCatalogue.Contains(type))
            {
                throw new WebhookValidationException(
                    $"eventTypes contains unknown event type '{type}'.");
            }

            if (!seen.Add(type))
            {
                throw new WebhookValidationException(
                    $"eventTypes repeats event type '{type}'.");
            }

            result.Add(type);
        }

        result.Sort(StringComparer.Ordinal);
        return result;
    }

    public static int ValidateSchemaVersion(int? value)
    {
        if (value != WebhookLimits.SchemaVersion)
        {
            throw new WebhookValidationException(
                $"schemaVersion must be {WebhookLimits.SchemaVersion}.");
        }

        return WebhookLimits.SchemaVersion;
    }

    public static string RequireSafeId(string? value, string parameter)
    {
        if (!WebhookSecretReferences.IsSafeId(value))
        {
            throw new WebhookValidationException(
                $"{parameter} must be a bounded safe identifier.");
        }

        return value!;
    }

    public static string ValidateWorkflowVersion(string? value)
    {
        var text = value?.Trim() ?? string.Empty;
        if (text.Length == 0
            || text.Length > 64
            || text.Any(character =>
                !(char.IsAsciiLetterOrDigit(character)
                    || character is '.' or '-' or '_' or '+')))
        {
            throw new WebhookValidationException(
                "workflowVersion must be a bounded version string.");
        }

        return text;
    }

    public static int ValidateBodyBytes(int? value)
    {
        var bytes = value ?? WebhookLimits.DefaultBodyBytes;
        if (bytes < WebhookLimits.MinBodyBytes || bytes > WebhookLimits.MaxBodyBytes)
        {
            throw new WebhookValidationException(
                $"maxBodyBytes must be {WebhookLimits.MinBodyBytes}-{WebhookLimits.MaxBodyBytes}.");
        }

        return bytes;
    }

    public static int ValidateRateLimit(int? value)
    {
        var rate = value ?? WebhookLimits.DefaultRateLimitPerMinute;
        if (rate < WebhookLimits.MinRateLimitPerMinute
            || rate > WebhookLimits.MaxRateLimitPerMinute)
        {
            throw new WebhookValidationException(
                $"rateLimitPerMinute must be {WebhookLimits.MinRateLimitPerMinute}-{WebhookLimits.MaxRateLimitPerMinute}.");
        }

        return rate;
    }

    public static int ValidateReplayWindow(int? value)
    {
        var seconds = value ?? WebhookLimits.DefaultReplayWindowSeconds;
        if (seconds < WebhookLimits.MinReplayWindowSeconds
            || seconds > WebhookLimits.MaxReplayWindowSeconds)
        {
            throw new WebhookValidationException(
                $"replayWindowSeconds must be {WebhookLimits.MinReplayWindowSeconds}-{WebhookLimits.MaxReplayWindowSeconds}.");
        }

        return seconds;
    }

    public static DateTimeOffset? ValidateSecretUpdatedAt(DateTimeOffset? value) =>
        value?.ToUniversalTime();
}
