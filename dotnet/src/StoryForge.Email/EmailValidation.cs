using System.Text.Json;
using System.Text.RegularExpressions;

namespace StoryForge.Email;

/// <summary>Closed validation for safe email metadata and provider configuration.</summary>
public static partial class EmailValidation
{
    [GeneratedRegex("^[a-z0-9]([a-z0-9.-]{0,251}[a-z0-9])?$", RegexOptions.CultureInvariant)]
    private static partial Regex HostPattern();

    [GeneratedRegex("^[A-Za-z0-9.!#$%&'*+/=?^_`{|}~-]+@[A-Za-z0-9.-]+\\.[A-Za-z]{2,}$", RegexOptions.CultureInvariant)]
    private static partial Regex AddressPattern();

    public static string RequireSafeId(string? value, string parameter)
    {
        if (!EmailSecretReferences.IsSafeSegment(value))
        {
            throw new EmailValidationException($"{parameter} must be a bounded safe identifier.");
        }

        return value!;
    }

    public static string NormalizeName(string? value)
    {
        var name = (value ?? string.Empty).Trim();
        if (name.Length is < 1 or > EmailLimits.MaxNameLength)
        {
            throw new EmailValidationException(
                $"name must be between 1 and {EmailLimits.MaxNameLength} characters.");
        }

        if (name.Any(character => char.IsControl(character)))
        {
            throw new EmailValidationException("name must not contain control characters.");
        }

        return name;
    }

    public static string ValidateProviderKind(string? value) =>
        EmailProviderKinds.IsValid(value)
            ? value!
            : throw new EmailValidationException(
                "providerKind must be local_smtp_imap, gmail or microsoft_graph.");

    public static string ValidateConnectionStatus(string? value) =>
        EmailConnectionStatuses.IsValid(value)
            ? value!
            : throw new EmailValidationException(
                "status must be pending, active, needs_reauth, disabled or revoked.");

    public static IReadOnlyList<string> NormalizeGrantOperations(IEnumerable<string>? operations)
    {
        if (operations is null)
        {
            throw new EmailValidationException("operations is required.");
        }

        var raw = operations
            .Select(value => (value ?? string.Empty).Trim().ToLowerInvariant())
            .ToArray();
        var normalized = raw
            .Distinct(StringComparer.Ordinal)
            .OrderBy(value => value, StringComparer.Ordinal)
            .ToArray();
        if (normalized.Length != raw.Length
            || normalized.Length < EmailLimits.MinGrantOperations
            || normalized.Length > EmailLimits.MaxGrantOperations
            || normalized.Any(value => !EmailGrantOperations.IsValid(value)))
        {
            throw new EmailValidationException(
                "operations must contain unique values from draft, send and inbound.");
        }

        return normalized;
    }

    /// <summary>Validates and canonicalizes closed provider config.</summary>
    public static string CanonicalConfigJson(string providerKind, JsonElement config)
    {
        ValidateProviderKind(providerKind);
        if (config.ValueKind != JsonValueKind.Object)
        {
            throw new EmailValidationException("config must be a JSON object.");
        }

        var properties = config.EnumerateObject()
            .OrderBy(item => item.Name, StringComparer.Ordinal)
            .ToDictionary(item => item.Name, item => item.Value, StringComparer.Ordinal);
        var values = new SortedDictionary<string, object?>(StringComparer.Ordinal);
        if (providerKind == EmailProviderKinds.LocalSmtpImap)
        {
            AllowOnly(properties, "smtpHost", "smtpPort", "imapHost", "imapPort",
                "tlsMode", "fromAddress", "fromName", "folder");
            var smtpHost = RequireHost(properties, "smtpHost");
            var smtpPort = RequirePort(properties, "smtpPort");
            var imapHost = RequireHost(properties, "imapHost");
            var imapPort = RequirePort(properties, "imapPort");
            var tlsMode = RequireString(properties, "tlsMode", 1, 16).ToLowerInvariant();
            if (tlsMode is not ("starttls" or "implicit"))
            {
                throw new EmailValidationException("tlsMode must be starttls or implicit.");
            }

            var fromAddress = RequireString(properties, "fromAddress", 3, 320).ToLowerInvariant();
            if (!AddressPattern().IsMatch(fromAddress))
            {
                throw new EmailValidationException("fromAddress must be a valid mailbox address.");
            }

            values["smtpHost"] = smtpHost;
            values["smtpPort"] = smtpPort;
            values["imapHost"] = imapHost;
            values["imapPort"] = imapPort;
            values["tlsMode"] = tlsMode;
            values["fromAddress"] = fromAddress;
            if (properties.TryGetValue("fromName", out var fromNameValue))
            {
                values["fromName"] = ValidateOptionalText(fromNameValue, "fromName", 120);
            }

            if (properties.TryGetValue("folder", out var folderValue))
            {
                values["folder"] = ValidateOptionalText(folderValue, "folder", 200);
            }
        }
        else if (providerKind == EmailProviderKinds.Gmail)
        {
            AllowOnly(properties);
        }
        else
        {
            AllowOnly(properties, "tenantId");
            if (properties.TryGetValue("tenantId", out var tenantValue))
            {
                values["tenantId"] = ValidateOptionalText(tenantValue, "tenantId", 128);
            }
        }

        var json = JsonSerializer.Serialize(values);
        if (System.Text.Encoding.UTF8.GetByteCount(json) > EmailLimits.MaxConfigBytes)
        {
            throw new EmailValidationException("config is too large.");
        }

        return json;
    }

    public static string ValidateSecretString(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > EmailLimits.MaxSecretLength
            || value.Contains('\0'))
        {
            throw new EmailValidationException("secret must be a non-empty bounded string.");
        }

        return value;
    }

    private static void AllowOnly(
        IReadOnlyDictionary<string, JsonElement> properties,
        params string[] allowed)
    {
        foreach (var name in properties.Keys)
        {
            if (!allowed.Contains(name, StringComparer.Ordinal))
            {
                throw new EmailValidationException($"config field '{name}' is not allowed.");
            }
        }
    }

    private static string RequireString(
        IReadOnlyDictionary<string, JsonElement> properties,
        string name,
        int minimum,
        int maximum)
    {
        if (!properties.TryGetValue(name, out var value)
            || value.ValueKind != JsonValueKind.String)
        {
            throw new EmailValidationException($"config.{name} is required.");
        }

        return ValidateText(value, $"config.{name}", minimum, maximum);
    }

    private static string RequireHost(
        IReadOnlyDictionary<string, JsonElement> properties,
        string name)
    {
        var host = RequireString(properties, name, 1, 253).ToLowerInvariant();
        if (host.StartsWith('*') || host.Contains('/') || host.Contains('@')
            || host.Contains(':') || host.Contains(' ') || !HostPattern().IsMatch(host))
        {
            throw new EmailValidationException(
                $"config.{name} must be an exact hostname or IP address.");
        }

        return host;
    }

    private static int RequirePort(
        IReadOnlyDictionary<string, JsonElement> properties,
        string name)
    {
        if (!properties.TryGetValue(name, out var value)
            || value.ValueKind != JsonValueKind.Number
            || !value.TryGetInt32(out var port)
            || port is < 1 or > 65535)
        {
            throw new EmailValidationException($"config.{name} must be a valid port.");
        }

        return port;
    }

    private static string ValidateOptionalText(JsonElement value, string name, int maximum)
    {
        if (value.ValueKind != JsonValueKind.String)
        {
            throw new EmailValidationException($"{name} must be a string.");
        }

        return ValidateText(value, name, 1, maximum);
    }

    private static string ValidateText(
        JsonElement value,
        string name,
        int minimum,
        int maximum)
    {
        var text = value.GetString()?.Trim() ?? string.Empty;
        if (text.Length < minimum || text.Length > maximum
            || text.Any(character => char.IsControl(character) && character is not '\t'))
        {
            throw new EmailValidationException(
                $"{name} must be between {minimum} and {maximum} printable characters.");
        }

        return text;
    }
}
