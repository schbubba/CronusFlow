using System.Text.Json;
using Microsoft.Extensions.Configuration;
using CronusFlow.App.Compatibility;
using CronusFlow.Email;

namespace CronusFlow.App.Web.Email;

public sealed record EmailGoogleOptions
{
    public bool Enabled { get; init; }
    public string ClientId { get; init; } = string.Empty;
    public string RedirectUri { get; init; } = string.Empty;

    /// <summary>Inbound Gmail read polling is disabled unless explicitly enabled.</summary>
    public bool InboundReadEnabled { get; init; }

    /// <summary>
    /// Confirms the operator accepted the restricted-scope review/CASA path
    /// before requesting gmail.readonly.
    /// </summary>
    public bool RestrictedScopeReviewAccepted { get; init; }
}

public sealed record EmailMicrosoftOptions
{
    public bool Enabled { get; init; }
    public string ClientId { get; init; } = string.Empty;
    public string RedirectUri { get; init; } = string.Empty;
    public string TenantId { get; init; } = string.Empty;

    /// <summary>Inbound delegated Mail.Read polling is disabled unless explicitly enabled.</summary>
    public bool InboundReadEnabled { get; init; }
}

/// <summary>
/// Email provider gates and the operator-owned local SMTP/IMAP allowlist.
/// Email is disabled by default: Gmail and Microsoft Graph need explicit
/// enablement and local hosts need exact host:port allowlist entries.
/// </summary>
public sealed record EmailOptions
{
    public const string Section = "CronusFlow:Email";

    public EmailGoogleOptions Google { get; init; } = new();
    public EmailMicrosoftOptions Microsoft { get; init; } = new();
    public IReadOnlyList<string> LocalHosts { get; init; } = [];

    /// <summary>
    /// Operator-trusted Authentication-Results authserv-id values. Inbound
    /// sender authentication is fail-closed unless the topmost Received header
    /// and first Authentication-Results authserv-id both match this list.
    /// </summary>
    public IReadOnlyList<string> TrustedRelayAuthServIds { get; init; } = [];

    /// <summary>Returns true when the host operator has enabled a provider.</summary>
    public bool IsProviderEnabled(string providerKind) => providerKind switch
    {
        EmailProviderKinds.LocalSmtpImap => LocalHosts.Count > 0,
        EmailProviderKinds.Gmail => Google.Enabled,
        EmailProviderKinds.MicrosoftGraph => Microsoft.Enabled,
        _ => false,
    };

    public bool IsProviderConfigured(string providerKind) => providerKind switch
    {
        EmailProviderKinds.LocalSmtpImap => LocalHosts.Count > 0,
        EmailProviderKinds.Gmail => Google.Enabled
            && !string.IsNullOrWhiteSpace(Google.ClientId)
            && IsAllowedRedirectUri(Google.RedirectUri),
        EmailProviderKinds.MicrosoftGraph => Microsoft.Enabled
            && !string.IsNullOrWhiteSpace(Microsoft.ClientId)
            && !string.IsNullOrWhiteSpace(Microsoft.TenantId)
            && IsAllowedRedirectUri(Microsoft.RedirectUri),
        _ => false,
    };

    public string? ProviderConfigurationError(string providerKind) => providerKind switch
    {
        EmailProviderKinds.LocalSmtpImap => LocalHosts.Count > 0
            ? null
            : "The local email provider is disabled.",
        EmailProviderKinds.Gmail => !Google.Enabled
            ? "The Gmail provider is disabled."
            : string.IsNullOrWhiteSpace(Google.ClientId)
                || !IsAllowedRedirectUri(Google.RedirectUri)
                    ? "The Gmail provider configuration is incomplete."
                    : null,
        EmailProviderKinds.MicrosoftGraph => !Microsoft.Enabled
            ? "The Microsoft Graph provider is disabled."
            : string.IsNullOrWhiteSpace(Microsoft.ClientId)
                || string.IsNullOrWhiteSpace(Microsoft.TenantId)
                || !IsAllowedRedirectUri(Microsoft.RedirectUri)
                    ? "The Microsoft Graph provider configuration is incomplete."
                    : null,
        _ => "The email provider is not supported.",
    };

    public EmailOptions Validate()
    {
        foreach (var entry in LocalHosts)
        {
            if (!TryParseHostPort(entry, out _, out var port) || !IsSupportedLocalPort(port))
            {
                throw new ArgumentException(
                    "Email LocalHosts entries must be exact host:port values without wildcards and use supported TLS ports 465, 587, 143 or 993.");
            }
        }

        if (TrustedRelayAuthServIds.Count > 20
            || TrustedRelayAuthServIds.Any(id => string.IsNullOrWhiteSpace(id)
                || id.Trim().Length > 253
                || !id.Trim().All(character => char.IsAsciiLetterOrDigit(character)
                    || character is '.' or '-' or '_')))
        {
            throw new ArgumentException(
                "Email TrustedRelayAuthServIds entries must be 1 to 20 exact authserv-id host names.");
        }

        if (Google.Enabled && ProviderConfigurationError(EmailProviderKinds.Gmail) is { } googleError)
        {
            throw new ArgumentException(googleError);
        }

        if (Microsoft.Enabled
            && ProviderConfigurationError(EmailProviderKinds.MicrosoftGraph) is { } microsoftError)
        {
            throw new ArgumentException(microsoftError);
        }

        if (Google.InboundReadEnabled && !Google.RestrictedScopeReviewAccepted)
        {
            throw new ArgumentException(
                "Gmail inbound read requires RestrictedScopeReviewAccepted=true after the restricted-scope review path is accepted.");
        }

        if (Google.InboundReadEnabled && !Google.Enabled
            || Microsoft.InboundReadEnabled && !Microsoft.Enabled)
        {
            throw new ArgumentException("Inbound email polling requires the provider to be enabled.");
        }

        return this;
    }

    public static EmailOptions FromConfiguration(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var section = BrandConfiguration.Wrap(configuration).GetSection(Section);
        var google = section.GetSection("Google");
        var microsoft = section.GetSection("Microsoft");
        foreach (var key in new[]
                 {
                     "Google:ClientSecret", "Microsoft:ClientSecret",
                     "Google:ClientSecretPath", "Microsoft:ClientSecretPath",
                 })
        {
            if (!string.IsNullOrWhiteSpace(section[key]))
            {
                throw new ArgumentException(
                    "Email client secrets must not be stored in configuration files.");
            }
        }

        return new EmailOptions
        {
            Google = new EmailGoogleOptions
            {
                Enabled = ParseBool(google["Enabled"], "CronusFlow:Email:Google:Enabled"),
                ClientId = google["ClientId"]?.Trim() ?? string.Empty,
                RedirectUri = google["RedirectUri"]?.Trim() ?? string.Empty,
                InboundReadEnabled = ParseBool(google["InboundReadEnabled"], "CronusFlow:Email:Google:InboundReadEnabled"),
                RestrictedScopeReviewAccepted = ParseBool(google["RestrictedScopeReviewAccepted"], "CronusFlow:Email:Google:RestrictedScopeReviewAccepted"),
            },
            Microsoft = new EmailMicrosoftOptions
            {
                Enabled = ParseBool(microsoft["Enabled"], "CronusFlow:Email:Microsoft:Enabled"),
                ClientId = microsoft["ClientId"]?.Trim() ?? string.Empty,
                RedirectUri = microsoft["RedirectUri"]?.Trim() ?? string.Empty,
                TenantId = microsoft["TenantId"]?.Trim() ?? string.Empty,
                InboundReadEnabled = ParseBool(microsoft["InboundReadEnabled"], "CronusFlow:Email:Microsoft:InboundReadEnabled"),
            },
            LocalHosts = section.GetSection("LocalHosts")
                .GetChildren()
                .Select(child => child.Value?.Trim() ?? string.Empty)
                .Where(value => value.Length > 0)
                .ToArray(),
            TrustedRelayAuthServIds = section.GetSection("TrustedRelayAuthServIds")
                .GetChildren()
                .Select(child => child.Value?.Trim() ?? string.Empty)
                .Where(value => value.Length > 0)
                .ToArray(),
        }.Validate();
    }

    /// <summary>Applies operator gates to a closed, already canonical config.</summary>
    public void ValidateConnectionConfig(string providerKind, string canonicalConfigJson)
    {
        if (ProviderConfigurationError(providerKind) is { } error)
        {
            throw new EmailValidationException(error);
        }

        if (providerKind != EmailProviderKinds.LocalSmtpImap)
        {
            return;
        }

        using var document = JsonDocument.Parse(canonicalConfigJson);
        var root = document.RootElement;
        var smtpHost = root.GetProperty("smtpHost").GetString()!;
        var smtpPort = root.GetProperty("smtpPort").GetInt32();
        var imapHost = root.GetProperty("imapHost").GetString()!;
        var imapPort = root.GetProperty("imapPort").GetInt32();
        var tlsMode = root.GetProperty("tlsMode").GetString()!;
        if (!IsLocalHostAllowed(smtpHost, smtpPort) || !IsLocalHostAllowed(imapHost, imapPort))
        {
            throw new EmailValidationException(
                "The SMTP or IMAP host:port is not in the operator allowlist.");
        }

        ValidateTlsMode(tlsMode, smtpPort, "smtp");
        ValidateTlsMode(tlsMode, imapPort, "imap");
    }

    public IReadOnlyDictionary<string, bool> ProviderAvailability() =>
        new Dictionary<string, bool>(StringComparer.Ordinal)
        {
            [EmailProviderKinds.LocalSmtpImap] = IsProviderConfigured(EmailProviderKinds.LocalSmtpImap),
            [EmailProviderKinds.Gmail] = IsProviderConfigured(EmailProviderKinds.Gmail),
            [EmailProviderKinds.MicrosoftGraph] = IsProviderConfigured(EmailProviderKinds.MicrosoftGraph),
        };

    private bool IsLocalHostAllowed(string host, int port) =>
        LocalHosts.Any(entry =>
            TryParseHostPort(entry, out var allowedHost, out var allowedPort)
            && string.Equals(allowedHost, host, StringComparison.OrdinalIgnoreCase)
            && allowedPort == port);

    private static bool IsSupportedLocalPort(int port) =>
        port is 465 or 587 or 143 or 993;

    private static void ValidateTlsMode(string tlsMode, int port, string protocol)
    {
        var expected = protocol switch
        {
            "smtp" when port == 465 => "implicit",
            "smtp" when port == 587 => "starttls",
            "imap" when port == 993 => "implicit",
            "imap" when port == 143 => "starttls",
            _ => string.Empty,
        };
        if (expected.Length == 0)
        {
            throw new EmailValidationException(
                $"The {protocol} port {port} is not supported; use 465/993 with implicit TLS or 587/143 with STARTTLS.");
        }

        if (!string.Equals(tlsMode, expected, StringComparison.Ordinal))
        {
            throw new EmailValidationException(
                expected == "implicit"
                    ? $"The {protocol} port {port} requires implicit TLS."
                    : $"The {protocol} port {port} requires STARTTLS.");
        }
    }

    private static bool TryParseHostPort(string? entry, out string host, out int port)
    {
        host = string.Empty;
        port = 0;
        if (string.IsNullOrWhiteSpace(entry))
        {
            return false;
        }

        var trimmed = entry.Trim().ToLowerInvariant();
        if (trimmed.Contains('*') || trimmed.Contains('/') || trimmed.Contains('@')
            || trimmed.Contains("://", StringComparison.Ordinal))
        {
            return false;
        }

        var separator = trimmed.LastIndexOf(':');
        if (separator <= 0 || separator != trimmed.IndexOf(':')
            || !int.TryParse(trimmed[(separator + 1)..], out port)
            || port is < 1 or > 65535)
        {
            return false;
        }

        host = trimmed[..separator];
        return host.Length is > 0 and <= 253
            && host.All(character =>
                char.IsAsciiLetterOrDigit(character) || character is '.' or '-');
    }

    private static bool IsAllowedRedirectUri(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)
            || !Uri.TryCreate(value, UriKind.Absolute, out var uri)
            || uri.Fragment.Length > 0
            || !string.IsNullOrEmpty(uri.UserInfo))
        {
            return false;
        }

        if (uri.Scheme == Uri.UriSchemeHttps)
        {
            return true;
        }

        return uri.Scheme == Uri.UriSchemeHttp
            && (uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
                || uri.Host == "127.0.0.1"
                || uri.Host == "::1"
                || uri.Host == "[::1]");
    }

    private static bool ParseBool(string? value, string key)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        return bool.TryParse(value.Trim(), out var parsed)
            ? parsed
            : throw new ArgumentException($"{key} must be true or false.");
    }
}
