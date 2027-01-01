using System.Text;
using System.Text.Json;

namespace CronusFlow.Webhooks;

/// <summary>Shared record validation rules for the Webhooks persistence adapters.</summary>
internal static class WebhookStoreRules
{
    internal static string RequireOrganization(string? value) =>
        WebhookValidation.RequireSafeId(value, "organizationId");

    internal static string RequireId(string? value, string parameter)
    {
        if (!WebhookSecretReferences.IsSafeId(value))
        {
            throw new WebhookValidationException(
                $"{parameter} must be a bounded safe identifier.");
        }

        return value!;
    }

    internal static string RequireIdempotencyKey(string? value)
    {
        var key = RequireId(value, "idempotencyKey");
        if (key.Length > WebhookLimits.MaxIdempotencyKeyLength)
        {
            throw new WebhookValidationException(
                $"idempotencyKey must be at most {WebhookLimits.MaxIdempotencyKeyLength} characters.");
        }

        return key;
    }

    internal static string? OptionalProjectId(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        return WebhookValidation.RequireSafeId(value, "projectId");
    }

    internal static string NormalizeTargetUrl(string? value)
    {
        WebhookValidation.ValidateTargetUrl(value);
        return value!.Trim();
    }

    internal static string ValidateStoredMapping(string? mappingJson)
    {
        if (string.IsNullOrWhiteSpace(mappingJson))
        {
            throw new WebhookValidationException("inputMapping is required.");
        }

        var bytes = Encoding.UTF8.GetByteCount(mappingJson);
        if (bytes > WebhookLimits.MaxMappingBytes)
        {
            throw new WebhookValidationException(
                $"inputMapping must be at most {WebhookLimits.MaxMappingBytes} UTF-8 bytes.");
        }

        try
        {
            using var document = JsonDocument.Parse(mappingJson);
            if (document.RootElement.ValueKind != JsonValueKind.Object
                || document.RootElement.EnumerateObject().Count() != 1
                || !document.RootElement.TryGetProperty("inputs", out var inputs)
                || inputs.ValueKind != JsonValueKind.Object)
            {
                throw new WebhookValidationException(
                    "inputMapping must contain only the 'inputs' object.");
            }
        }
        catch (JsonException)
        {
            throw new WebhookValidationException("inputMapping must be valid JSON.");
        }

        return mappingJson;
    }

    internal static string NormalizeManageableStatus(string? value)
    {
        var status = value?.Trim().ToLowerInvariant() ?? string.Empty;
        if (status is not (WebhookSubscriptionStatuses.Active
            or WebhookSubscriptionStatuses.Disabled))
        {
            throw new WebhookValidationException("status must be active or disabled.");
        }

        return status;
    }

    internal static string RequireEventKey(string? value)
    {
        var text = value?.Trim() ?? string.Empty;
        if (text.Length == 0
            || text.Length > WebhookLimits.MaxEventKeyLength
            || text.Any(char.IsControl))
        {
            throw new WebhookValidationException(
                $"eventKey must be 1-{WebhookLimits.MaxEventKeyLength} printable characters.");
        }

        return text;
    }

    internal static string ValidateEventPayload(string? payloadJson)
    {
        if (string.IsNullOrWhiteSpace(payloadJson))
        {
            throw new WebhookValidationException("payloadJson is required.");
        }

        if (Encoding.UTF8.GetByteCount(payloadJson) > WebhookLimits.MaxEnvelopeBytes)
        {
            throw new WebhookValidationException(
                $"payloadJson must be at most {WebhookLimits.MaxEnvelopeBytes} UTF-8 bytes.");
        }

        try
        {
            using var document = JsonDocument.Parse(payloadJson);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                throw new WebhookValidationException("payloadJson must be a JSON object.");
            }
        }
        catch (JsonException)
        {
            throw new WebhookValidationException("payloadJson must be valid JSON.");
        }

        return payloadJson;
    }

    internal static void ValidateAttempts(int attempts)
    {
        if (attempts < 0)
        {
            throw new WebhookValidationException("attempts must not be negative.");
        }
    }

    internal static void ValidateResponseStatus(int responseStatus)
    {
        if (responseStatus < 100 || responseStatus > 599)
        {
            throw new WebhookValidationException("responseStatus must be 100-599.");
        }
    }

    internal static void ValidateError(string? errorCode, string? errorText, int? responseStatus)
    {
        if (string.IsNullOrWhiteSpace(errorCode)
            || !WebhookSecretReferences.IsSafeId(errorCode)
            || errorCode.Length > 64)
        {
            throw new WebhookValidationException(
                "errorCode must be a bounded safe identifier.");
        }

        if (errorText is not null)
        {
            if (errorText.Length > WebhookLimits.MaxSafeErrorLength
                || errorText.Any(char.IsControl))
            {
                throw new WebhookValidationException(
                    $"errorText must be at most {WebhookLimits.MaxSafeErrorLength} printable characters.");
            }
        }

        if (responseStatus is not null)
        {
            ValidateResponseStatus(responseStatus.Value);
        }
    }

    internal static string ValidateNote(string? note)
    {
        var text = note?.Trim() ?? string.Empty;
        if (text.Length == 0
            || text.Length > WebhookLimits.MaxExceptionNoteLength
            || text.Any(char.IsControl))
        {
            throw new WebhookValidationException(
                $"note must be 1-{WebhookLimits.MaxExceptionNoteLength} printable characters.");
        }

        return text;
    }

    internal static string RequireCursorSource(string? value)
    {
        var text = value?.Trim() ?? string.Empty;
        if (text.Length == 0 || text.Length > 64 || !WebhookSecretReferences.IsSafeId(text))
        {
            throw new WebhookValidationException("source must be a bounded safe identifier.");
        }

        return text;
    }

    internal static string? ValidatePayloadHash(string? payloadHash)
    {
        if (payloadHash is null)
        {
            return null;
        }

        if (payloadHash.Length != 64
            || !payloadHash.All(character => char.IsAsciiHexDigitLower(character)))
        {
            throw new WebhookValidationException(
                "payloadHash must be 64 lowercase hexadecimal characters.");
        }

        return payloadHash;
    }

    internal static string ValidateRequiredPayloadHash(string? payloadHash) =>
        ValidatePayloadHash(payloadHash)
        ?? throw new WebhookValidationException("payloadHash is required.");

    internal static string ValidateMappedInputs(string? mappedInputsJson)
    {
        if (string.IsNullOrWhiteSpace(mappedInputsJson))
        {
            throw new WebhookValidationException("mappedInputsJson is required.");
        }

        if (Encoding.UTF8.GetByteCount(mappedInputsJson) > WebhookLimits.MaxMappingBytes)
        {
            throw new WebhookValidationException(
                $"mappedInputsJson must be at most {WebhookLimits.MaxMappingBytes} UTF-8 bytes.");
        }

        try
        {
            using var document = JsonDocument.Parse(mappedInputsJson);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                throw new WebhookValidationException(
                    "mappedInputsJson must be a JSON object.");
            }
        }
        catch (JsonException)
        {
            throw new WebhookValidationException("mappedInputsJson must be valid JSON.");
        }

        return mappedInputsJson;
    }

    internal static void ValidateInboundRateLimit(int? rateLimitPerMinute)
    {
        if (rateLimitPerMinute is not null
            && rateLimitPerMinute is < 1 or > 600)
        {
            throw new WebhookValidationException(
                "rateLimitPerMinute must be 1-600.");
        }
    }
}
