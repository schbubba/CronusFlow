using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using CronusFlow.Core.Compatibility;
using CronusFlow.Email;

namespace CronusFlow.App.Web.Email;

internal static class EmailOAuthScopes
{
    public const string GmailSend = "https://www.googleapis.com/auth/gmail.send";
    public const string GmailReadOnly = "https://www.googleapis.com/auth/gmail.readonly";

    public const string MicrosoftOpenId = "openid";
    public const string MicrosoftProfile = "profile";
    public const string MicrosoftEmail = "email";
    public const string MicrosoftOfflineAccess = "offline_access";
    public const string MicrosoftMailSend = "Mail.Send";
    public const string MicrosoftMailRead = "Mail.Read";

    public const string GoogleClientSecretEnvironment = "CRONUSFLOW_EMAIL_GOOGLE_CLIENT_SECRET";
    public const string MicrosoftClientSecretEnvironment = "CRONUSFLOW_EMAIL_MICROSOFT_CLIENT_SECRET";

    public static IReadOnlyList<string> Approved(EmailOptions options, string providerKind)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (providerKind == EmailProviderKinds.Gmail)
        {
            return options.Google.InboundReadEnabled && options.Google.RestrictedScopeReviewAccepted
                ? [GmailSend, GmailReadOnly]
                : [GmailSend];
        }

        if (providerKind == EmailProviderKinds.MicrosoftGraph)
        {
            var scopes = new List<string>
            {
                MicrosoftOpenId,
                MicrosoftProfile,
                MicrosoftEmail,
                MicrosoftOfflineAccess,
                MicrosoftMailSend,
            };
            if (options.Microsoft.InboundReadEnabled)
            {
                scopes.Add(MicrosoftMailRead);
            }

            return scopes;
        }

        return [];
    }

    public static bool ScopeSetMatches(IEnumerable<string>? granted, IReadOnlyList<string> approved)
    {
        var grantedSet = new HashSet<string>(
            (granted ?? []).Where(value => !string.IsNullOrWhiteSpace(value)),
            StringComparer.Ordinal);
        return grantedSet.SetEquals(approved);
    }
}

internal sealed record EmailOAuthSecret(
    string ProviderKind,
    string AccessToken,
    string? RefreshToken,
    DateTimeOffset ExpiresAt,
    IReadOnlyList<string> GrantedScopes,
    string? AccountLabel = null)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    public static EmailOAuthSecret Parse(string secretJson, string expectedProviderKind)
    {
        if (string.IsNullOrWhiteSpace(secretJson))
        {
            throw new EmailValidationException("The OAuth credential bundle is missing.");
        }

        try
        {
            using var document = JsonDocument.Parse(secretJson);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                throw new EmailValidationException("The OAuth credential bundle must be a JSON object.");
            }

            var provider = root.TryGetProperty("providerKind", out var providerValue)
                ? providerValue.GetString() ?? string.Empty
                : string.Empty;
            var access = root.TryGetProperty("accessToken", out var accessValue)
                ? accessValue.GetString() ?? string.Empty
                : string.Empty;
            if (!string.Equals(provider, expectedProviderKind, StringComparison.Ordinal)
                || string.IsNullOrWhiteSpace(access)
                || access.Length > 32768
                || access.Any(char.IsControl))
            {
                throw new EmailValidationException("The OAuth credential bundle is invalid.");
            }

            var refresh = root.TryGetProperty("refreshToken", out var refreshValue)
                && refreshValue.ValueKind == JsonValueKind.String
                    ? refreshValue.GetString()
                    : null;
            if (refresh is { Length: > 32768 } || refresh?.Any(char.IsControl) == true)
            {
                throw new EmailValidationException("The OAuth credential bundle is invalid.");
            }

            var expires = root.TryGetProperty("expiresAt", out var expiresValue)
                && expiresValue.ValueKind == JsonValueKind.String
                && DateTimeOffset.TryParse(expiresValue.GetString(), out var parsedExpiry)
                    ? parsedExpiry.ToUniversalTime()
                    : DateTimeOffset.MinValue;
            if (expires == DateTimeOffset.MinValue)
            {
                throw new EmailValidationException("The OAuth credential bundle has no valid expiry.");
            }

            var scopes = root.TryGetProperty("grantedScopes", out var scopesValue)
                && scopesValue.ValueKind == JsonValueKind.Array
                    ? scopesValue.EnumerateArray()
                        .Where(item => item.ValueKind == JsonValueKind.String)
                        .Select(item => item.GetString() ?? string.Empty)
                        .Where(value => value.Length > 0)
                        .ToArray()
                    : [];
            var label = root.TryGetProperty("accountLabel", out var labelValue)
                && labelValue.ValueKind == JsonValueKind.String
                    ? labelValue.GetString()
                    : null;
            if (label is { Length: > 200 } || label?.Any(char.IsControl) == true)
            {
                label = null;
            }

            return new EmailOAuthSecret(
                provider,
                access,
                string.IsNullOrWhiteSpace(refresh) ? null : refresh,
                expires,
                scopes,
                string.IsNullOrWhiteSpace(label) ? null : label);
        }
        catch (JsonException)
        {
            throw new EmailValidationException("The OAuth credential bundle is not valid JSON.");
        }
    }

    public string ToJson() => JsonSerializer.Serialize(this, JsonOptions);

    public bool NeedsRefresh(DateTimeOffset now) =>
        ExpiresAt <= now.ToUniversalTime().AddSeconds(60);

    public override string ToString() => "EmailOAuthSecret(redacted)";
}

internal static class EmailOAuthSupport
{
    public static string? ClientSecret(string providerKind)
    {
        var name = providerKind switch
        {
            EmailProviderKinds.Gmail => EmailOAuthScopes.GoogleClientSecretEnvironment,
            EmailProviderKinds.MicrosoftGraph => EmailOAuthScopes.MicrosoftClientSecretEnvironment,
            _ => string.Empty,
        };
        if (name.Length == 0)
        {
            return null;
        }

        var value = BrandEnvironment.Get(name);
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    public static async Task<EmailOAuthSecret> TokenExchangeAsync(
        HttpClient http,
        EmailOptions options,
        string providerKind,
        string tokenEndpoint,
        Dictionary<string, string> form,
        string? fallbackRefreshToken,
        TimeSpan timeout,
        CancellationToken cancellationToken,
        bool requireScope = true,
        IReadOnlyList<string>? fallbackScopes = null,
        string? clientSecret = null)
    {
        if (options.ProviderConfigurationError(providerKind) is { } configurationError)
        {
            throw new EmailOAuthException("email.oauth.not_configured", configurationError);
        }

        var resolvedSecret = clientSecret ?? ClientSecret(providerKind);
        if (resolvedSecret is null)
        {
            throw new EmailOAuthException(
                "email.oauth.not_configured",
                "The OAuth client secret is not configured in the environment.");
        }

        form["client_id"] = providerKind == EmailProviderKinds.Gmail
            ? options.Google.ClientId
            : options.Microsoft.ClientId;
        form["client_secret"] = resolvedSecret;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        linked.CancelAfter(timeout);
        using var request = new HttpRequestMessage(HttpMethod.Post, tokenEndpoint)
        {
            Content = new FormUrlEncodedContent(form),
        };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        try
        {
            using var response = await http.SendAsync(request, linked.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                var code = response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized
                    ? "connection.auth_failed"
                    : response.StatusCode == HttpStatusCode.TooManyRequests
                        ? "provider.rate_limited"
                        : (int)response.StatusCode >= 500
                            ? "provider.unavailable"
                            : "email.oauth.exchange_failed";
                throw new EmailOAuthException(
                    code,
                    response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized
                        ? "The provider rejected the OAuth grant."
                        : "The OAuth token exchange failed.");
            }

            await using var stream = await response.Content.ReadAsStreamAsync(linked.Token)
                .ConfigureAwait(false);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: linked.Token)
                .ConfigureAwait(false);
            return ParseTokenResponse(
                providerKind,
                document.RootElement,
                fallbackRefreshToken,
                options,
                DateTimeOffset.UtcNow,
                requireScope,
                fallbackScopes);
        }
        catch (EmailOAuthException)
        {
            throw;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new EmailOAuthException("provider.timeout", "The OAuth token exchange timed out.");
        }
        catch (HttpRequestException)
        {
            throw new EmailOAuthException("provider.network", "The OAuth token endpoint could not be reached.");
        }
        catch (JsonException)
        {
            throw new EmailOAuthException("provider.invalid_response", "The OAuth token response was invalid.");
        }
    }

    public static async Task<EmailOAuthSecret> RefreshAsync(
        HttpClient http,
        EmailOptions options,
        string providerKind,
        string tokenEndpoint,
        EmailOAuthSecret current,
        TimeSpan timeout,
        CancellationToken cancellationToken,
        Func<string, Task>? persistSecretAsync = null,
        string? clientSecret = null)
    {
        if (string.IsNullOrWhiteSpace(current.RefreshToken))
        {
            throw new EmailOAuthException(
                "connection.auth_failed",
                "The OAuth token expired and no refresh token is available.");
        }

        var form = new Dictionary<string, string>
        {
            ["refresh_token"] = current.RefreshToken,
            ["grant_type"] = "refresh_token",
        };
        var updated = await TokenExchangeAsync(
                http, options, providerKind, tokenEndpoint, form, current.RefreshToken,
                timeout, cancellationToken, requireScope: false,
                fallbackScopes: current.GrantedScopes, clientSecret: clientSecret)
            .ConfigureAwait(false);
        if (updated.AccountLabel is null && current.AccountLabel is not null)
        {
            updated = updated with { AccountLabel = current.AccountLabel };
        }

        if (persistSecretAsync is not null)
        {
            await persistSecretAsync(updated.ToJson()).ConfigureAwait(false);
        }

        return updated;
    }

    public static EmailOAuthSecret ParseTokenResponse(
        string providerKind,
        JsonElement root,
        string? fallbackRefreshToken,
        EmailOptions options,
        DateTimeOffset now,
        bool requireScope,
        IReadOnlyList<string>? fallbackScopes = null)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new EmailOAuthException("provider.invalid_response", "The OAuth token response was invalid.");
        }

        var access = root.TryGetProperty("access_token", out var accessValue)
            ? accessValue.GetString() ?? string.Empty
            : string.Empty;
        if (string.IsNullOrWhiteSpace(access) || access.Length > 32768 || access.Any(char.IsControl))
        {
            throw new EmailOAuthException("provider.invalid_response", "The OAuth token response has no access token.");
        }

        var refresh = root.TryGetProperty("refresh_token", out var refreshValue)
            && refreshValue.ValueKind == JsonValueKind.String
                ? refreshValue.GetString()
                : null;
        refresh = string.IsNullOrWhiteSpace(refresh) ? fallbackRefreshToken : refresh;
        if (refresh is { Length: > 32768 } || refresh?.Any(char.IsControl) == true)
        {
            throw new EmailOAuthException("provider.invalid_response", "The OAuth refresh token was invalid.");
        }

        var seconds = root.TryGetProperty("expires_in", out var expiresValue)
            && expiresValue.TryGetInt32(out var parsedSeconds)
                ? parsedSeconds
                : 3600;
        if (seconds is < 30 or > 86400 * 7)
        {
            seconds = 3600;
        }

        var granted = root.TryGetProperty("scope", out var scopeValue)
            && scopeValue.ValueKind == JsonValueKind.String
                ? (scopeValue.GetString() ?? string.Empty)
                    .Split(' ', StringSplitOptions.RemoveEmptyEntries)
                : [];
        var approved = EmailOAuthScopes.Approved(options, providerKind);
        if (granted.Length == 0 && !requireScope && fallbackScopes is not null)
        {
            granted = fallbackScopes.ToArray();
        }

        if (!EmailOAuthScopes.ScopeSetMatches(granted, approved))
        {
            throw new EmailOAuthException(
                "email.oauth.scope-not-approved",
                "The OAuth provider granted scopes that do not match the approved scope set.");
        }

        if (providerKind == EmailProviderKinds.MicrosoftGraph)
        {
            ValidateMicrosoftDelegated(access, root, approved);
        }

        var label = providerKind == EmailProviderKinds.MicrosoftGraph
            ? ClaimValue(access, "upn", "unique_name", "preferred_username", "email")
            : null;
        return new EmailOAuthSecret(
            providerKind,
            access,
            refresh,
            now.ToUniversalTime().AddSeconds(seconds),
            approved,
            label);
    }

    public static EmailOAuthSecret ParseStored(EmailOptions options, string providerKind, string secretJson)
    {
        var parsed = EmailOAuthSecret.Parse(secretJson, providerKind);
        var approved = EmailOAuthScopes.Approved(options, providerKind);
        if (!EmailOAuthScopes.ScopeSetMatches(parsed.GrantedScopes, approved))
        {
            throw new EmailOAuthException(
                "email.oauth.scope-not-approved",
                "The stored OAuth scopes no longer match the approved scope set.");
        }

        if (providerKind == EmailProviderKinds.MicrosoftGraph)
        {
            ValidateMicrosoftDelegated(parsed.AccessToken, null, approved);
        }

        return parsed;
    }

    public static string? ClaimValue(string? jwt, params string[] names)
    {
        var payload = ReadJwtPayload(jwt);
        if (payload is null)
        {
            return null;
        }

        foreach (var name in names)
        {
            if (payload.Value.TryGetProperty(name, out var value)
                && value.ValueKind == JsonValueKind.String
                && !string.IsNullOrWhiteSpace(value.GetString()))
            {
                var text = value.GetString()!.Trim();
                if (text.Length <= 200 && !text.Any(char.IsControl))
                {
                    return text;
                }
            }
        }

        return null;
    }

    public static bool HasApplicationRoles(string? jwt)
    {
        var payload = ReadJwtPayload(jwt);
        return payload is not null
            && payload.Value.TryGetProperty("roles", out var roles)
            && roles.ValueKind == JsonValueKind.Array
            && roles.GetArrayLength() > 0;
    }

    private static void ValidateMicrosoftDelegated(
        string accessToken,
        JsonElement? tokenRoot,
        IReadOnlyList<string> approved)
    {
        if (HasApplicationRoles(accessToken))
        {
            throw new EmailOAuthException(
                "email.oauth.application-permissions-rejected",
                "Application permissions are not allowed for email connections.");
        }

        var forbidden = new[]
        {
            "Mail.Send.Shared", "Mail.ReadWrite", "Mail.ReadWrite.Shared",
            "Mail.Read.Shared", ".default",
        };
        var requested = tokenRoot is { } root
            && root.TryGetProperty("scope", out var scopeValue)
            && scopeValue.ValueKind == JsonValueKind.String
                ? (scopeValue.GetString() ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries)
                : approved;
        if (requested.Any(value => forbidden.Contains(value, StringComparer.OrdinalIgnoreCase)))
        {
            throw new EmailOAuthException(
                "email.oauth.scope-not-approved",
                "The Microsoft Graph scope set is not approved.");
        }
    }

    private static JsonElement? ReadJwtPayload(string? jwt)
    {
        if (string.IsNullOrWhiteSpace(jwt))
        {
            return null;
        }

        var parts = jwt.Split('.');
        if (parts.Length != 3)
        {
            return null;
        }

        try
        {
            var segment = parts[1].Replace('-', '+').Replace('_', '/');
            segment = segment.PadRight(segment.Length + ((4 - segment.Length % 4) % 4), '=');
            var bytes = Convert.FromBase64String(segment);
            using var document = JsonDocument.Parse(bytes);
            return document.RootElement.Clone();
        }
        catch (Exception exception) when (exception is FormatException or JsonException)
        {
            return null;
        }
    }

    public static TimeSpan? ParseRetryAfter(HttpResponseMessage response)
    {
        var retry = response.Headers.RetryAfter;
        if (retry?.Delta is { } delta && delta > TimeSpan.Zero)
        {
            return TimeSpan.FromSeconds(Math.Min(delta.TotalSeconds, 900));
        }

        if (retry?.Date is { } date)
        {
            var wait = date - DateTimeOffset.UtcNow;
            if (wait > TimeSpan.Zero)
            {
                return TimeSpan.FromSeconds(Math.Min(wait.TotalSeconds, 900));
            }
        }

        return null;
    }

    public static async Task<JsonDocument?> TryReadJsonAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        try
        {
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken)
                .ConfigureAwait(false);
            return await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is JsonException or IOException
            or InvalidOperationException)
        {
            return null;
        }
    }

    public static string? ReadErrorCode(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        if (root.TryGetProperty("error", out var error))
        {
            if (error.ValueKind == JsonValueKind.String)
            {
                return error.GetString();
            }

            if (error.ValueKind == JsonValueKind.Object)
            {
                if (error.TryGetProperty("code", out var code)
                    && code.ValueKind == JsonValueKind.String)
                {
                    return code.GetString();
                }

                if (error.TryGetProperty("status", out var status)
                    && status.ValueKind == JsonValueKind.String)
                {
                    return status.GetString();
                }

                if (error.TryGetProperty("errors", out var errors)
                    && errors.ValueKind == JsonValueKind.Array
                    && errors.GetArrayLength() > 0
                    && errors[0].TryGetProperty("reason", out var reason)
                    && reason.ValueKind == JsonValueKind.String)
                {
                    return reason.GetString();
                }

                if (error.TryGetProperty("message", out var message)
                    && message.ValueKind == JsonValueKind.String)
                {
                    var text = message.GetString() ?? string.Empty;
                    return text.Length <= 64 ? text : null;
                }
            }
        }

        return null;
    }
}
