using System.Text;
using System.Text.Json;
using StoryForge.Email;

namespace StoryForge.App.Web.Email;

internal sealed partial class GmailEmailProvider
{
    private static bool IsPlainTextOnly(JsonElement payload, out string reason)
    {
        reason = string.Empty;
        if (payload.ValueKind != JsonValueKind.Object)
        {
            return true;
        }

        var count = 0;
        var result = InspectParts(payload, ref count, out var failure);
        if (!result)
        {
            reason = failure;
            return false;
        }

        if (count > 20)
        {
            reason = "email.fetch.too_many_parts";
            return false;
        }

        return true;
    }

    private static bool InspectParts(JsonElement part, ref int count, out string reason)
    {
        reason = string.Empty;
        count++;
        if (count > 20)
        {
            reason = "email.fetch.too_many_parts";
            return false;
        }

        var mime = part.TryGetProperty("mimeType", out var mimeValue)
            ? (mimeValue.GetString() ?? string.Empty).Trim().ToLowerInvariant()
            : string.Empty;
        var filename = part.TryGetProperty("filename", out var filenameValue)
            ? (filenameValue.GetString() ?? string.Empty).Trim()
            : string.Empty;
        if (filename.Length > 0
            || mime is "application/octet-stream" or "image/png" or "image/jpeg"
                or "application/pdf" or "application/zip")
        {
            reason = "email.fetch.attachments_not_allowed";
            return false;
        }

        if (part.TryGetProperty("headers", out var headers)
            && headers.ValueKind == JsonValueKind.Array)
        {
            foreach (var header in headers.EnumerateArray())
            {
                if (header.TryGetProperty("name", out var nameValue)
                    && string.Equals(nameValue.GetString(), "Content-Disposition",
                        StringComparison.OrdinalIgnoreCase)
                    && header.TryGetProperty("value", out var value)
                    && (value.GetString() ?? string.Empty)
                        .StartsWith("attachment", StringComparison.OrdinalIgnoreCase))
                {
                    reason = "email.fetch.attachments_not_allowed";
                    return false;
                }
            }
        }

        if (part.TryGetProperty("parts", out var parts) && parts.ValueKind == JsonValueKind.Array)
        {
            foreach (var child in parts.EnumerateArray())
            {
                if (!InspectParts(child, ref count, out reason))
                {
                    return false;
                }
            }

            return true;
        }

        if (mime.Length > 0 && mime is not ("text/plain" or "text/html"))
        {
            reason = mime == "multipart/mixed"
                ? "email.fetch.attachments_not_allowed"
                : "email.fetch.unsupported_part";
            return false;
        }

        return true;
    }

    private static string? ExtractTextBody(JsonElement root, int maxBytes, out string? error)
    {
        error = null;
        if (!root.TryGetProperty("payload", out var payload))
        {
            error = "email.mime.malformed";
            return null;
        }

        string? plain = null;
        string? html = null;
        CollectBody(payload, ref plain, ref html);
        if (!string.IsNullOrWhiteSpace(plain))
        {
            return plain;
        }

        if (!string.IsNullOrWhiteSpace(html))
        {
            return EmailMime.HtmlToText(html, maxBytes);
        }

        error = "email.mime.malformed";
        return null;
    }

    private static void CollectBody(JsonElement part, ref string? plain, ref string? html)
    {
        var mime = part.TryGetProperty("mimeType", out var mimeValue)
            ? (mimeValue.GetString() ?? string.Empty).Trim().ToLowerInvariant()
            : string.Empty;
        if (part.TryGetProperty("body", out var body)
            && body.ValueKind == JsonValueKind.Object
            && body.TryGetProperty("data", out var dataValue)
            && dataValue.ValueKind == JsonValueKind.String)
        {
            var text = DecodeBase64Url(dataValue.GetString()!);
            if (mime is "text/plain" or "" && plain is null)
            {
                plain = text;
            }
            else if (mime == "text/html" && html is null)
            {
                html = text;
            }
        }

        if (part.TryGetProperty("parts", out var parts) && parts.ValueKind == JsonValueKind.Array)
        {
            foreach (var child in parts.EnumerateArray())
            {
                CollectBody(child, ref plain, ref html);
            }
        }
    }

    private static string DecodeBase64Url(string value)
    {
        try
        {
            var normalized = value.Replace('-', '+').Replace('_', '/');
            normalized = normalized.PadRight(normalized.Length + ((4 - normalized.Length % 4) % 4), '=');
            return Encoding.UTF8.GetString(Convert.FromBase64String(normalized));
        }
        catch (FormatException)
        {
            return string.Empty;
        }
    }

    private static Dictionary<string, string> ReadHeaders(
        JsonElement root,
        out List<KeyValuePair<string, string>> ordered)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        ordered = [];
        if (root.TryGetProperty("payload", out var payload)
            && payload.TryGetProperty("headers", out var headers)
            && headers.ValueKind == JsonValueKind.Array)
        {
            foreach (var header in headers.EnumerateArray())
            {
                if (header.TryGetProperty("name", out var name)
                    && header.TryGetProperty("value", out var value)
                    && name.GetString() is { Length: > 0 and <= 128 } nameText
                    && value.GetString() is { Length: <= 4096 } valueText)
                {
                    ordered.Add(new KeyValuePair<string, string>(nameText, valueText));
                    if (!result.ContainsKey(nameText))
                    {
                        result[nameText] = valueText;
                    }
                }
            }
        }

        return result;
    }

    private static string ExtractAddress(string header)
    {
        var start = header.LastIndexOf('<');
        var end = header.LastIndexOf('>');
        var candidate = start >= 0 && end > start
            ? header[(start + 1)..end].Trim()
            : header.Trim();
        try
        {
            return EmailValidation.ValidateEmailAddress(candidate, "from");
        }
        catch (EmailValidationException)
        {
            return string.Empty;
        }
    }

    private static string? ParseCanonicalId(string canonicalId)
    {
        if (!canonicalId.StartsWith("gmail:", StringComparison.Ordinal))
        {
            return null;
        }

        var id = canonicalId["gmail:".Length..];
        return id.Length is > 0 and <= 256
            && id.All(character => char.IsAsciiLetterOrDigit(character)
                || character is '-' or '_' or ':' or '.')
                ? id
                : null;
    }

    private static string Cursor(string? historyId) =>
        string.IsNullOrWhiteSpace(historyId)
            ? "{}"
            : JsonSerializer.Serialize(new { historyId });
}
