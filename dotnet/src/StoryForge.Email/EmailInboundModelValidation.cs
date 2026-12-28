using System.Text.Json;

namespace StoryForge.Email;

public sealed record EmailInboundCommitResult(
    int ReceiptCount,
    int TriggerCount,
    EmailInboundCursorRecord? Cursor,
    EmailInboundReceiptRecord? Receipt = null,
    EmailTriggerJobRecord? Trigger = null);

public static class EmailInboundModelValidation
{
    private static readonly System.Text.RegularExpressions.Regex AddressPattern = new(
        "^[a-z0-9.!#$%&'*+/=?^_`{|}~-]+@[a-z0-9.-]+\\.[a-z]{2,}$",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    private static readonly System.Text.RegularExpressions.Regex DomainPattern = new(
        "^[a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?(\\.[a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?)+$",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    public static bool TryValidateAllowlist(string? json, out string normalized)
    {
        normalized = "[]";
        if (string.IsNullOrWhiteSpace(json))
        {
            return false;
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Array)
            {
                return false;
            }

            var entries = new List<string>();
            foreach (var item in document.RootElement.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String)
                {
                    return false;
                }

                var raw = (item.GetString() ?? string.Empty).Trim().ToLowerInvariant();
                if (raw.StartsWith('@'))
                {
                    raw = raw[1..];
                }

                if (raw.Length is < 3 or > 254
                    || raw.Any(character => char.IsControl(character) || char.IsWhiteSpace(character)))
                {
                    return false;
                }

                if (raw.Contains('@'))
                {
                    if (!AddressPattern.IsMatch(raw))
                    {
                        return false;
                    }
                }
                else if (!DomainPattern.IsMatch(raw))
                {
                    return false;
                }

                if (!entries.Contains(raw, StringComparer.Ordinal))
                {
                    entries.Add(raw);
                }
            }

            if (entries.Count is < 1 or > EmailInboundLimits.MaxAllowlistEntries)
            {
                return false;
            }

            normalized = JsonSerializer.Serialize(entries);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    public static bool AllowlistMatches(string allowlistJson, string senderAddress)
    {
        var sender = (senderAddress ?? string.Empty).Trim().ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(sender) || !sender.Contains('@'))
        {
            return false;
        }

        var domain = sender[(sender.LastIndexOf('@') + 1)..];
        try
        {
            var entries = JsonSerializer.Deserialize<List<string>>(allowlistJson) ?? [];
            return entries.Any(entry =>
                string.Equals(entry, sender, StringComparison.Ordinal)
                || string.Equals(entry, domain, StringComparison.Ordinal));
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
