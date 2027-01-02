using System.Collections.Concurrent;
using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CronusFlow.Platform;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace CronusFlow.Identity;

public sealed record OidcHttpResponse(int StatusCode, string Body);

public interface IOidcHttpTransport
{
    Task<OidcHttpResponse> SendAsync(
        HttpMethod method,
        Uri uri,
        string? body = null,
        string? contentType = null,
        CancellationToken cancellationToken = default);
}

public sealed class HttpClientOidcTransport : IOidcHttpTransport
{
    private readonly HttpClient _client;
    private readonly TimeSpan _requestTimeout;

    public HttpClientOidcTransport(HttpClient client, TimeSpan? requestTimeout = null)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _requestTimeout = requestTimeout ?? TimeSpan.FromSeconds(10);
        if (_requestTimeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(requestTimeout));
        }
    }

    public async Task<OidcHttpResponse> SendAsync(
        HttpMethod method,
        Uri uri,
        string? body = null,
        string? contentType = null,
        CancellationToken cancellationToken = default)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_requestTimeout);
        try
        {
            using var request = new HttpRequestMessage(method, uri);
            if (body is not null)
            {
                request.Content = new StringContent(body, Encoding.UTF8);
                if (!string.IsNullOrWhiteSpace(contentType))
                {
                    request.Content.Headers.ContentType = MediaTypeHeaderValue.Parse(contentType);
                }
            }

            using var response = await _client.SendAsync(request, timeout.Token).ConfigureAwait(false);
            var text = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
            return new OidcHttpResponse((int)response.StatusCode, text);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("The OIDC provider request timed out.");
        }
    }
}

public sealed record HostedOidcProviderMetadata(
    string Issuer,
    string AuthorizationEndpoint,
    string TokenEndpoint,
    string JwksUri,
    IReadOnlyList<SecurityKey> SigningKeys);

public sealed record HostedOidcAuthorizeRequest(
    string AuthorizationUrl,
    string State,
    string Nonce,
    string CodeChallenge,
    string CodeChallengeMethod,
    string RedirectUri,
    string CallbackOrigin,
    DateTimeOffset ExpiresAt);

public static class HostedIdentityTrustPaths
{
    public static void ValidatePair(
        HostedOidcProviderConfig customer,
        HostedOidcProviderConfig operatorConfig)
    {
        ArgumentNullException.ThrowIfNull(customer);
        ArgumentNullException.ThrowIfNull(operatorConfig);
        ValidatePlane(customer, IdentityPlanes.Customer);
        ValidatePlane(operatorConfig, IdentityPlanes.Operator);

        var sameAuthority = string.Equals(
            NormalizeEndpoint(customer.Authority),
            NormalizeEndpoint(operatorConfig.Authority),
            StringComparison.OrdinalIgnoreCase);
        var sameIssuer = string.Equals(
            NormalizeEndpoint(customer.Issuer),
            NormalizeEndpoint(operatorConfig.Issuer),
            StringComparison.OrdinalIgnoreCase);
        var sameAudience = string.Equals(
            customer.Audience.Trim(),
            operatorConfig.Audience.Trim(),
            StringComparison.OrdinalIgnoreCase);
        if (sameAuthority || sameIssuer || sameAudience)
        {
            throw new HostedIdentityException(
                HostedIdentityErrorCodes.TrustPathConflict,
                500,
                "Customer and operator OIDC trust paths must use separate authorities, issuers and audiences.");
        }
    }

    public static void ValidatePlane(HostedOidcProviderConfig config, string expectedPlane)
    {
        ArgumentNullException.ThrowIfNull(config);
        config.Validate();
        if (!string.Equals(config.Plane, expectedPlane, StringComparison.Ordinal))
        {
            throw new HostedIdentityException(
                HostedIdentityErrorCodes.TrustPathConflict,
                500,
                "The OIDC provider configuration belongs to a different identity plane.");
        }
    }

    private static string NormalizeEndpoint(string value) =>
        value.Trim().TrimEnd('/');
}

public sealed class OidcClient
{
    private static readonly string[] AllowedAlgorithms =
    [
        SecurityAlgorithms.RsaSha256,
        SecurityAlgorithms.RsaSha384,
        SecurityAlgorithms.RsaSha512,
    ];

    private readonly IOidcHttpTransport _transport;
    private readonly IPlatformClock _clock;
    private readonly TimeSpan _metadataCacheLifetime;
    private readonly ConcurrentDictionary<string, MetadataCacheEntry> _metadata = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, PendingSignIn> _pending = new(StringComparer.Ordinal);

    public OidcClient(
        IOidcHttpTransport transport,
        IPlatformClock clock,
        TimeSpan? metadataCacheLifetime = null)
    {
        _transport = transport ?? throw new ArgumentNullException(nameof(transport));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _metadataCacheLifetime = metadataCacheLifetime ?? TimeSpan.FromMinutes(5);
        if (_metadataCacheLifetime <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(metadataCacheLifetime));
        }
    }

    public async Task<HostedOidcProviderMetadata> DiscoverAsync(
        HostedOidcProviderConfig config,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(config);
        config.Validate();
        var cacheKey = $"{config.Authority.Trim().TrimEnd('/')}|{config.Issuer.Trim()}";
        if (_metadata.TryGetValue(cacheKey, out var cached))
        {
            if (cached.ExpiresAt > _clock.UtcNow)
            {
                return cached.Metadata;
            }

            _metadata.TryRemove(cacheKey, out _);
        }

        var discoveryUri = new Uri(
            $"{config.Authority.Trim().TrimEnd('/')}/.well-known/openid-configuration",
            UriKind.Absolute);
        var response = await SendTransportAsync(
            HttpMethod.Get,
            discoveryUri,
            cancellationToken: cancellationToken).ConfigureAwait(false);
        if (response.StatusCode != 200)
        {
            _metadata.TryRemove(cacheKey, out _);
            throw new HostedIdentityException(
                response.StatusCode >= 500 ? HostedIdentityErrorCodes.IdpUnavailable : HostedIdentityErrorCodes.InvalidConfiguration,
                response.StatusCode >= 500 ? 503 : 502,
                response.StatusCode >= 500
                    ? "The identity provider is unavailable."
                    : "OIDC discovery failed.");
        }

        string issuer;
        string authorizationEndpoint;
        string tokenEndpoint;
        string jwksUri;
        try
        {
            using var document = JsonDocument.Parse(response.Body);
            var root = document.RootElement;
            issuer = RequireString(root, "issuer");
            authorizationEndpoint = RequireString(root, "authorization_endpoint");
            tokenEndpoint = RequireString(root, "token_endpoint");
            jwksUri = RequireString(root, "jwks_uri");
        }
        catch (JsonException)
        {
            throw new HostedIdentityException(
                HostedIdentityErrorCodes.InvalidConfiguration,
                502,
                "OIDC discovery returned invalid JSON.");
        }
        catch (InvalidOperationException)
        {
            throw new HostedIdentityException(
                HostedIdentityErrorCodes.InvalidConfiguration,
                502,
                "OIDC discovery is missing required metadata.");
        }

        if (!string.Equals(issuer, config.Issuer, StringComparison.Ordinal))
        {
            throw new HostedIdentityException(
                HostedIdentityErrorCodes.IssuerMismatch,
                401,
                "OIDC discovery issuer does not match the configured issuer.");
        }

        if (!IsAllowedDiscoveryEndpoint(config, authorizationEndpoint)
            || !IsAllowedDiscoveryEndpoint(config, tokenEndpoint)
            || !IsAllowedDiscoveryEndpoint(config, jwksUri))
        {
            throw new HostedIdentityException(
                HostedIdentityErrorCodes.InvalidConfiguration,
                502,
                "OIDC discovery returned an invalid endpoint.");
        }

        OidcHttpResponse jwksResponse;
        try
        {
            jwksResponse = await SendTransportAsync(
                HttpMethod.Get,
                new Uri(jwksUri, UriKind.Absolute),
                cancellationToken: cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            _metadata.TryRemove(cacheKey, out _);
            throw;
        }

        if (jwksResponse.StatusCode != 200)
        {
            _metadata.TryRemove(cacheKey, out _);
            throw new HostedIdentityException(
                jwksResponse.StatusCode >= 500 ? HostedIdentityErrorCodes.IdpUnavailable : HostedIdentityErrorCodes.InvalidConfiguration,
                jwksResponse.StatusCode >= 500 ? 503 : 502,
                jwksResponse.StatusCode >= 500
                    ? "The identity provider is unavailable."
                    : "OIDC signing keys could not be loaded.");
        }

        var keys = ParseJwks(jwksResponse.Body);
        if (keys.Count == 0)
        {
            _metadata.TryRemove(cacheKey, out _);
            throw new HostedIdentityException(
                HostedIdentityErrorCodes.InvalidConfiguration,
                502,
                "OIDC signing keys are empty.");
        }

        var metadata = new HostedOidcProviderMetadata(
            issuer,
            authorizationEndpoint,
            tokenEndpoint,
            jwksUri,
            keys);
        _metadata[cacheKey] = new MetadataCacheEntry(
            metadata,
            _clock.UtcNow.Add(_metadataCacheLifetime));
        return metadata;
    }

    public async Task<HostedOidcAuthorizeRequest> BeginSignInAsync(
        HostedOidcProviderConfig config,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(config);
        config.Validate();
        var metadata = await DiscoverAsync(config, cancellationToken).ConfigureAwait(false);
        PruneExpiredPending();

        var now = _clock.UtcNow;
        var state = Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
        var nonce = Base64UrlEncode(RandomNumberGenerator.GetBytes(24));
        var codeVerifier = Base64UrlEncode(RandomNumberGenerator.GetBytes(48));
        var codeChallenge = Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(codeVerifier)));
        var callbackOrigin = new Uri(config.RedirectUri, UriKind.Absolute)
            .GetLeftPart(UriPartial.Authority);
        var expiresAt = now.AddMinutes(10);
        var pending = new PendingSignIn(
            config.Plane,
            config.Issuer,
            config.Audience,
            config.ClientId,
            config.RedirectUri,
            callbackOrigin,
            nonce,
            codeVerifier,
            expiresAt);
        if (!_pending.TryAdd(state, pending))
        {
            throw new HostedIdentityException(
                HostedIdentityErrorCodes.InvalidState,
                500,
                "A unique sign-in state could not be created.");
        }

        var query = new StringBuilder();
        AppendQuery(query, "client_id", config.ClientId);
        AppendQuery(query, "response_type", "code");
        AppendQuery(query, "redirect_uri", config.RedirectUri);
        AppendQuery(query, "scope", string.Join(' ', config.Scopes));
        AppendQuery(query, "state", state);
        AppendQuery(query, "nonce", nonce);
        AppendQuery(query, "code_challenge", codeChallenge);
        AppendQuery(query, "code_challenge_method", "S256");
        var separator = metadata.AuthorizationEndpoint.Contains('?', StringComparison.Ordinal) ? "&" : "?";
        return new HostedOidcAuthorizeRequest(
            $"{metadata.AuthorizationEndpoint}{separator}{query}",
            state,
            nonce,
            codeChallenge,
            "S256",
            config.RedirectUri,
            callbackOrigin,
            expiresAt);
    }

    public async Task<HostedOidcIdentity> CompleteSignInAsync(
        HostedOidcProviderConfig config,
        string code,
        string state,
        string callbackOrigin,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(config);
        config.Validate();
        if (string.IsNullOrWhiteSpace(code))
        {
            throw new HostedIdentityException(
                HostedIdentityErrorCodes.InvalidState,
                400,
                "The authorization code is missing.");
        }

        if (string.IsNullOrWhiteSpace(state)
            || !_pending.TryRemove(state, out var pending))
        {
            throw new HostedIdentityException(
                HostedIdentityErrorCodes.InvalidState,
                400,
                "The sign-in state is invalid or has already been used.");
        }

        var now = _clock.UtcNow;
        if (pending.ExpiresAt <= now
            || !string.Equals(pending.Plane, config.Plane, StringComparison.Ordinal)
            || !string.Equals(pending.Issuer, config.Issuer, StringComparison.Ordinal)
            || !string.Equals(pending.Audience, config.Audience, StringComparison.Ordinal)
            || !string.Equals(pending.ClientId, config.ClientId, StringComparison.Ordinal)
            || !string.Equals(pending.RedirectUri, config.RedirectUri, StringComparison.Ordinal))
        {
            throw new HostedIdentityException(
                HostedIdentityErrorCodes.InvalidState,
                400,
                "The sign-in state is invalid or has expired.");
        }

        if (!ValidateCallbackOrigin(config, pending, callbackOrigin))
        {
            throw new HostedIdentityException(
                HostedIdentityErrorCodes.CallbackOriginDenied,
                400,
                "The sign-in callback origin is not allowed.");
        }

        var metadata = await DiscoverAsync(config, cancellationToken).ConfigureAwait(false);
        var form = new StringBuilder();
        AppendQuery(form, "grant_type", "authorization_code");
        AppendQuery(form, "code", code);
        AppendQuery(form, "redirect_uri", pending.RedirectUri);
        AppendQuery(form, "client_id", config.ClientId);
        AppendQuery(form, "code_verifier", pending.CodeVerifier);
        OidcHttpResponse tokenResponse;
        try
        {
            tokenResponse = await SendTransportAsync(
                HttpMethod.Post,
                new Uri(metadata.TokenEndpoint, UriKind.Absolute),
                form.ToString(),
                "application/x-www-form-urlencoded",
                cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            ClearMetadataCache(config);
            throw;
        }

        if (tokenResponse.StatusCode != 200)
        {
            if (tokenResponse.StatusCode >= 500)
            {
                ClearMetadataCache(config);
                throw new HostedIdentityException(
                    HostedIdentityErrorCodes.IdpUnavailable,
                    503,
                    "The identity provider is unavailable.");
            }

            var error = TryReadJsonString(tokenResponse.Body, "error");
            if (string.Equals(error, "invalid_grant", StringComparison.Ordinal))
            {
                throw new HostedIdentityException(
                    HostedIdentityErrorCodes.PkceFailed,
                    400,
                    "The PKCE code exchange was rejected.");
            }

            throw new HostedIdentityException(
                HostedIdentityErrorCodes.InvalidState,
                401,
                "The authorization code exchange failed.");
        }

        string idToken;
        try
        {
            using var document = JsonDocument.Parse(tokenResponse.Body);
            idToken = RequireString(document.RootElement, "id_token");
        }
        catch (JsonException)
        {
            throw new HostedIdentityException(
                HostedIdentityErrorCodes.InvalidState,
                401,
                "The token endpoint returned invalid JSON.");
        }
        catch (InvalidOperationException)
        {
            throw new HostedIdentityException(
                HostedIdentityErrorCodes.InvalidState,
                401,
                "The token endpoint response has no ID token.");
        }

        return await ValidateIdTokenAsync(
            config,
            metadata,
            idToken,
            pending.Nonce,
            cancellationToken).ConfigureAwait(false);
    }

    public async Task<HostedOidcIdentity> ValidateIdTokenAsync(
        HostedOidcProviderConfig config,
        HostedOidcProviderMetadata metadata,
        string idToken,
        string expectedNonce,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(metadata);
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(idToken))
        {
            throw new HostedIdentityException(
                HostedIdentityErrorCodes.InvalidState,
                401,
                "The ID token is missing.");
        }

        var validation = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = config.Issuer,
            ValidateAudience = true,
            ValidAudience = config.Audience,
            ValidateLifetime = true,
            RequireExpirationTime = true,
            RequireSignedTokens = true,
            ValidateIssuerSigningKey = true,
            IssuerSigningKeys = metadata.SigningKeys,
            ValidAlgorithms = AllowedAlgorithms,
            ClockSkew = TimeSpan.Zero,
            LifetimeValidator = (notBefore, expires, _, _) =>
            {
                if (expires is null)
                {
                    return false;
                }

                var now = _clock.UtcNow;
                if (expires.Value <= now)
                {
                    return false;
                }

                return !notBefore.HasValue || notBefore.Value <= now;
            },
        };

        TokenValidationResult result;
        try
        {
            var handler = new JsonWebTokenHandler { MapInboundClaims = false };
            result = await handler.ValidateTokenAsync(idToken, validation).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            throw MapValidationFailure(exception);
        }

        if (!result.IsValid)
        {
            throw MapValidationFailure(result.Exception);
        }

        var identity = result.ClaimsIdentity;
        var subject = identity?.FindFirst("sub")?.Value;
        var email = identity?.FindFirst("email")?.Value;
        if (string.IsNullOrWhiteSpace(subject) || string.IsNullOrWhiteSpace(email))
        {
            throw new HostedIdentityException(
                HostedIdentityErrorCodes.InvalidState,
                401,
                "The ID token is missing a subject or email.");
        }

        var nonce = identity!.FindFirst("nonce")?.Value;
        if (!string.Equals(nonce, expectedNonce, StringComparison.Ordinal))
        {
            throw new HostedIdentityException(
                HostedIdentityErrorCodes.NonceMismatch,
                401,
                "The ID token nonce does not match.");
        }

        var verifiedClaim = identity.FindFirst("email_verified")?.Value;
        var emailVerified = string.Equals(verifiedClaim, "true", StringComparison.OrdinalIgnoreCase)
            || string.Equals(verifiedClaim, "1", StringComparison.Ordinal);
        var displayName = identity.FindFirst("name")?.Value
            ?? identity.FindFirst("preferred_username")?.Value
            ?? email;
        var mfaVerified = HasMfa(identity);
        DateTimeOffset? authTime = null;
        var authTimeClaim = identity.FindFirst("auth_time")?.Value;
        if (long.TryParse(authTimeClaim, NumberStyles.Integer, CultureInfo.InvariantCulture, out var authSeconds))
        {
            authTime = DateTimeOffset.FromUnixTimeSeconds(authSeconds);
        }

        DateTimeOffset? expiresAt = null;
        var expClaim = identity.FindFirst("exp")?.Value;
        if (long.TryParse(expClaim, NumberStyles.Integer, CultureInfo.InvariantCulture, out var expSeconds))
        {
            expiresAt = DateTimeOffset.FromUnixTimeSeconds(expSeconds);
        }

        var roles = identity.FindAll("roles")
            .Concat(identity.FindAll("role"))
            .Select(claim => claim.Value)
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        return new HostedOidcIdentity
        {
            Plane = config.Plane,
            Issuer = config.Issuer,
            Subject = subject,
            Email = email,
            EmailVerified = emailVerified,
            DisplayName = displayName,
            MfaVerified = mfaVerified,
            AuthTime = authTime,
            ExpiresAt = expiresAt,
            Roles = roles,
        };
    }

    private bool ValidateCallbackOrigin(
        HostedOidcProviderConfig config,
        PendingSignIn pending,
        string callbackOrigin)
    {
        if (string.IsNullOrWhiteSpace(callbackOrigin)
            || !Uri.TryCreate(callbackOrigin, UriKind.Absolute, out var callbackUri)
            || callbackUri.Scheme is not ("https" or "http"))
        {
            return false;
        }

        var normalized = callbackUri.GetLeftPart(UriPartial.Authority);
        if (!string.Equals(normalized, pending.CallbackOrigin, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return config.AllowedCallbackOrigins.Any(allowed =>
            string.Equals(allowed.Trim().TrimEnd('/'), normalized, StringComparison.OrdinalIgnoreCase));
    }

    private static bool HasMfa(ClaimsIdentity identity)
    {
        var amr = identity.FindAll("amr")
            .Select(claim => claim.Value)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (amr.Contains("mfa")
            || amr.Contains("otp")
            || amr.Contains("hwk")
            || amr.Contains("swk")
            || amr.Contains("fido"))
        {
            return true;
        }

        var acr = identity.FindFirst("acr")?.Value?.Trim();
        if (!string.IsNullOrWhiteSpace(acr)
            && (acr.Equals("mfa", StringComparison.OrdinalIgnoreCase)
                || acr.Equals("urn:mfa", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        var mfaClaim = identity.FindFirst("mfa_verified")?.Value
            ?? identity.FindFirst("mfa")?.Value;
        return string.Equals(mfaClaim, "true", StringComparison.OrdinalIgnoreCase)
            || string.Equals(mfaClaim, "1", StringComparison.Ordinal);
    }

    private static HostedIdentityException MapValidationFailure(Exception? exception)
    {
        return exception switch
        {
            SecurityTokenInvalidAudienceException => new HostedIdentityException(
                HostedIdentityErrorCodes.AudienceMismatch,
                401,
                "The ID token audience does not match."),
            SecurityTokenInvalidIssuerException => new HostedIdentityException(
                HostedIdentityErrorCodes.IssuerMismatch,
                401,
                "The ID token issuer does not match."),
            SecurityTokenExpiredException or SecurityTokenInvalidLifetimeException => new HostedIdentityException(
                HostedIdentityErrorCodes.TokenExpired,
                401,
                "The ID token is expired or not yet valid."),
            _ => new HostedIdentityException(
                HostedIdentityErrorCodes.InvalidState,
                401,
                "The ID token failed validation."),
        };
    }

    private static IReadOnlyList<SecurityKey> ParseJwks(string json)
    {
        var keys = new List<SecurityKey>();
        try
        {
            using var document = JsonDocument.Parse(json);
            if (!document.RootElement.TryGetProperty("keys", out var keyArray)
                || keyArray.ValueKind != JsonValueKind.Array)
            {
                return keys;
            }

            foreach (var keyElement in keyArray.EnumerateArray())
            {
                var kty = keyElement.TryGetProperty("kty", out var ktyElement)
                    ? ktyElement.GetString()
                    : null;
                if (!string.Equals(kty, "RSA", StringComparison.Ordinal))
                {
                    continue;
                }

                if (!keyElement.TryGetProperty("n", out var modulusElement)
                    || !keyElement.TryGetProperty("e", out var exponentElement))
                {
                    continue;
                }

                var modulus = modulusElement.GetString();
                var exponent = exponentElement.GetString();
                if (string.IsNullOrWhiteSpace(modulus) || string.IsNullOrWhiteSpace(exponent))
                {
                    continue;
                }

                var rsa = RSA.Create();
                rsa.ImportParameters(new RSAParameters
                {
                    Modulus = Base64UrlDecode(modulus),
                    Exponent = Base64UrlDecode(exponent),
                });
                var kid = keyElement.TryGetProperty("kid", out var kidElement)
                    ? kidElement.GetString()
                    : null;
                keys.Add(new RsaSecurityKey(rsa) { KeyId = kid });
            }
        }
        catch (JsonException)
        {
            return [];
        }
        catch (FormatException)
        {
            return [];
        }
        catch (CryptographicException)
        {
            return [];
        }

        return keys;
    }

    private void PruneExpiredPending()
    {
        var now = _clock.UtcNow;
        foreach (var entry in _pending)
        {
            if (entry.Value.ExpiresAt <= now)
            {
                _pending.TryRemove(entry.Key, out _);
            }
        }
    }

    private static string RequireString(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var property)
            || property.ValueKind != JsonValueKind.String)
        {
            throw new InvalidOperationException($"Missing JSON string '{name}'.");
        }

        var value = property.GetString();
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new InvalidOperationException($"Empty JSON string '{name}'.");
        }

        return value;
    }

    private static string? TryReadJsonString(string json, string name)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.TryGetProperty(name, out var property)
                && property.ValueKind == JsonValueKind.String
                ? property.GetString()
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private async Task<OidcHttpResponse> SendTransportAsync(
        HttpMethod method,
        Uri uri,
        string? body = null,
        string? contentType = null,
        CancellationToken cancellationToken = default)
    {
        try
        {
            return await _transport.SendAsync(
                method,
                uri,
                body,
                contentType,
                cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            throw new HostedIdentityException(
                HostedIdentityErrorCodes.IdpUnavailable,
                503,
                "The identity provider request timed out.");
        }
        catch (TimeoutException)
        {
            throw new HostedIdentityException(
                HostedIdentityErrorCodes.IdpUnavailable,
                503,
                "The identity provider request timed out.");
        }
        catch (HttpRequestException)
        {
            throw new HostedIdentityException(
                HostedIdentityErrorCodes.IdpUnavailable,
                503,
                "The identity provider is unavailable.");
        }
        catch (IOException)
        {
            throw new HostedIdentityException(
                HostedIdentityErrorCodes.IdpUnavailable,
                503,
                "The identity provider is unavailable.");
        }
    }

    private void ClearMetadataCache(HostedOidcProviderConfig config)
    {
        var cacheKey = $"{config.Authority.Trim().TrimEnd('/')}|{config.Issuer.Trim()}";
        _metadata.TryRemove(cacheKey, out _);
    }

    private static bool IsAllowedDiscoveryEndpoint(
        HostedOidcProviderConfig config,
        string value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri)
            || !HostedOidcProviderConfig.IsSecureEndpoint(uri)
            || !Uri.TryCreate(config.Authority, UriKind.Absolute, out var authority))
        {
            return false;
        }

        return string.Equals(
            uri.GetLeftPart(UriPartial.Authority),
            authority.GetLeftPart(UriPartial.Authority),
            StringComparison.OrdinalIgnoreCase);
    }

    private static void AppendQuery(StringBuilder builder, string name, string value)
    {
        if (builder.Length > 0)
        {
            builder.Append('&');
        }

        builder.Append(Uri.EscapeDataString(name));
        builder.Append('=');
        builder.Append(Uri.EscapeDataString(value));
    }

    internal static string Base64UrlEncode(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static byte[] Base64UrlDecode(string value)
    {
        var padded = value.Replace('-', '+').Replace('_', '/');
        padded += (padded.Length % 4) switch
        {
            2 => "==",
            3 => "=",
            _ => string.Empty,
        };
        return Convert.FromBase64String(padded);
    }

    private sealed record PendingSignIn(
        string Plane,
        string Issuer,
        string Audience,
        string ClientId,
        string RedirectUri,
        string CallbackOrigin,
        string Nonce,
        string CodeVerifier,
        DateTimeOffset ExpiresAt);

    private sealed record MetadataCacheEntry(
        HostedOidcProviderMetadata Metadata,
        DateTimeOffset ExpiresAt);
}
