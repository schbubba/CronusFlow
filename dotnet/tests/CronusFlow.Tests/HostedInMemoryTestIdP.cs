using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CronusFlow.Identity;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace CronusFlow.Tests;

internal sealed record TestIdpUser
{
    public required string Subject { get; init; }

    public required string Email { get; init; }

    public bool EmailVerified { get; init; } = true;

    public string? DisplayName { get; init; }

    public bool Mfa { get; init; } = true;

    public IReadOnlyList<string> Roles { get; init; } = [];

    public DateTimeOffset? AuthTime { get; init; }
}

internal sealed class HostedInMemoryTestIdP : IOidcHttpTransport
{
    private readonly RSA _rsa = RSA.Create(2048);
    private readonly ConcurrentDictionary<string, AuthorizationCodeGrant> _codes = new(StringComparer.Ordinal);
    private readonly string _kid = $"kid-{Guid.NewGuid():N}";

    public HostedInMemoryTestIdP(string issuer, string audience, string? authority = null)
    {
        Issuer = issuer;
        Audience = audience;
        Authority = authority ?? issuer;
    }

    public string Issuer { get; }

    public string Audience { get; }

    public string Authority { get; }

    public DateTimeOffset Now { get; set; } = new(2027, 1, 2, 0, 0, 0, TimeSpan.Zero);

    public string? IssuerOverride { get; set; }

    public string? AudienceOverride { get; set; }

    public string? NonceOverride { get; set; }

    public DateTimeOffset? ExpiresAtOverride { get; set; }

    public bool UnsignedToken { get; set; }

    public bool UntrustedSigningKey { get; set; }

    public bool TamperPkceChallenge { get; set; }

    public bool DiscoveryIssuerMismatch { get; set; }

    public bool DiscoveryUnavailable { get; set; }

    public bool JwksUnavailable { get; set; }

    public bool TokenUnavailable { get; set; }

    public bool ThrowNetworkError { get; set; }

    public bool ThrowTimeout { get; set; }

    public int AuthorizeCalls { get; private set; }

    public int TokenEndpointCalls { get; private set; }

    public int JwksCalls { get; private set; }

    public int DiscoveryCalls { get; private set; }

    public string AuthorizeCode(string nonce, string codeChallenge, TestIdpUser user, string? code = null)
    {
        AuthorizeCalls += 1;
        var value = code ?? $"code_{Guid.NewGuid():N}";
        _codes[value] = new AuthorizationCodeGrant(nonce, codeChallenge, user);
        return value;
    }

    public Task<OidcHttpResponse> SendAsync(
        HttpMethod method,
        Uri uri,
        string? body = null,
        string? contentType = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (ThrowTimeout)
        {
            throw new TaskCanceledException("The test identity provider timed out.");
        }

        if (ThrowNetworkError)
        {
            throw new HttpRequestException("The test identity provider is unreachable.");
        }

        var baseUri = Authority.TrimEnd('/');
        var target = uri.GetLeftPart(UriPartial.Path);
        if (method == HttpMethod.Get
            && string.Equals(target, $"{baseUri}/.well-known/openid-configuration", StringComparison.Ordinal))
        {
            DiscoveryCalls += 1;
            if (DiscoveryUnavailable)
            {
                return Task.FromResult(new OidcHttpResponse(503, "{\"error\":\"unavailable\"}"));
            }

            return Task.FromResult(DiscoveryResponse());
        }

        if (method == HttpMethod.Get
            && string.Equals(target, $"{Issuer.TrimEnd('/')}/jwks", StringComparison.Ordinal))
        {
            JwksCalls += 1;
            if (JwksUnavailable)
            {
                return Task.FromResult(new OidcHttpResponse(503, "{\"error\":\"unavailable\"}"));
            }

            return Task.FromResult(JwksResponse());
        }

        if (method == HttpMethod.Post
            && string.Equals(target, $"{Issuer.TrimEnd('/')}/token", StringComparison.Ordinal))
        {
            TokenEndpointCalls += 1;
            if (TokenUnavailable)
            {
                return Task.FromResult(new OidcHttpResponse(503, "{\"error\":\"unavailable\"}"));
            }

            return Task.FromResult(TokenResponse(body));
        }

        return Task.FromResult(new OidcHttpResponse(404, "{\"error\":\"not_found\"}"));
    }

    private OidcHttpResponse DiscoveryResponse()
    {
        var issuer = DiscoveryIssuerMismatch ? "https://evil.example/issuer" : Issuer;
        var payload = new Dictionary<string, object>
        {
            ["issuer"] = issuer,
            ["authorization_endpoint"] = $"{Issuer.TrimEnd('/')}/authorize",
            ["token_endpoint"] = $"{Issuer.TrimEnd('/')}/token",
            ["jwks_uri"] = $"{Issuer.TrimEnd('/')}/jwks",
            ["response_types_supported"] = new[] { "code" },
            ["subject_types_supported"] = new[] { "public" },
            ["id_token_signing_alg_values_supported"] = new[] { "RS256" },
        };
        return new OidcHttpResponse(200, JsonSerializer.Serialize(payload));
    }

    private OidcHttpResponse JwksResponse()
    {
        var parameters = _rsa.ExportParameters(false);
        var payload = new Dictionary<string, object>
        {
            ["keys"] = new object[]
            {
                new Dictionary<string, object?>
                {
                    ["kty"] = "RSA",
                    ["kid"] = _kid,
                    ["use"] = "sig",
                    ["alg"] = "RS256",
                    ["n"] = Base64UrlEncode(parameters.Modulus!),
                    ["e"] = Base64UrlEncode(parameters.Exponent!),
                },
            },
        };
        return new OidcHttpResponse(200, JsonSerializer.Serialize(payload));
    }

    private OidcHttpResponse TokenResponse(string? body)
    {
        var form = ParseForm(body);
        if (!form.TryGetValue("code", out var code)
            || string.IsNullOrWhiteSpace(code)
            || !_codes.TryRemove(code, out var grant))
        {
            return new OidcHttpResponse(400, "{\"error\":\"invalid_grant\"}");
        }

        if (!form.TryGetValue("code_verifier", out var verifier)
            || string.IsNullOrWhiteSpace(verifier))
        {
            return new OidcHttpResponse(400, "{\"error\":\"invalid_grant\"}");
        }

        var challenge = Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        var expected = TamperPkceChallenge ? "tampered-challenge" : grant.CodeChallenge;
        if (!string.Equals(challenge, expected, StringComparison.Ordinal))
        {
            return new OidcHttpResponse(400, "{\"error\":\"invalid_grant\"}");
        }

        var idToken = CreateIdToken(grant.User, grant.Nonce);
        var payload = new Dictionary<string, object>
        {
            ["access_token"] = $"at_{Guid.NewGuid():N}",
            ["token_type"] = "Bearer",
            ["expires_in"] = 300,
            ["id_token"] = idToken,
        };
        return new OidcHttpResponse(200, JsonSerializer.Serialize(payload));
    }

    private string CreateIdToken(TestIdpUser user, string nonce)
    {
        var authTime = user.AuthTime ?? Now;
        var expires = ExpiresAtOverride ?? Now.AddMinutes(5);
        if (UnsignedToken)
        {
            var header = Base64UrlEncode(Encoding.UTF8.GetBytes("{\"alg\":\"none\",\"typ\":\"JWT\"}"));
            var payload = new Dictionary<string, object?>
            {
                ["iss"] = IssuerOverride ?? Issuer,
                ["aud"] = AudienceOverride ?? Audience,
                ["sub"] = user.Subject,
                ["email"] = user.Email,
                ["email_verified"] = user.EmailVerified,
                ["name"] = user.DisplayName ?? user.Email,
                ["nonce"] = NonceOverride ?? nonce,
                ["exp"] = expires.ToUnixTimeSeconds(),
                ["iat"] = Now.ToUnixTimeSeconds(),
                ["auth_time"] = authTime.ToUnixTimeSeconds(),
                ["amr"] = user.Mfa ? new[] { "pwd", "mfa" } : new[] { "pwd" },
                ["roles"] = user.Roles.ToArray(),
            };
            return $"{header}.{Base64UrlEncode(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload)))}.";
        }

        var signingKey = UntrustedSigningKey
            ? new RsaSecurityKey(RSA.Create(2048))
            : new RsaSecurityKey(_rsa) { KeyId = _kid };
        var claims = new Dictionary<string, object>
        {
            ["sub"] = user.Subject,
            ["email"] = user.Email,
            ["email_verified"] = user.EmailVerified,
            ["name"] = user.DisplayName ?? user.Email,
            ["nonce"] = NonceOverride ?? nonce,
            ["auth_time"] = authTime.ToUnixTimeSeconds(),
            ["amr"] = user.Mfa ? new[] { "pwd", "mfa" } : new[] { "pwd" },
            ["roles"] = user.Roles.ToArray(),
        };
        if (user.Mfa)
        {
            claims["acr"] = "mfa";
        }

        var descriptor = new SecurityTokenDescriptor
        {
            Issuer = IssuerOverride ?? Issuer,
            Audience = AudienceOverride ?? Audience,
            Claims = claims,
            NotBefore = Now.AddMinutes(-1).UtcDateTime,
            Expires = expires.UtcDateTime,
            SigningCredentials = new SigningCredentials(signingKey, SecurityAlgorithms.RsaSha256),
        };
        return new JsonWebTokenHandler().CreateToken(descriptor);
    }

    private static Dictionary<string, string> ParseForm(string? body)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(body))
        {
            return result;
        }

        foreach (var part in body.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var index = part.IndexOf('=', StringComparison.Ordinal);
            var key = index < 0 ? part : part[..index];
            var value = index < 0 ? string.Empty : part[(index + 1)..];
            result[Uri.UnescapeDataString(key.Replace('+', ' '))] =
                Uri.UnescapeDataString(value.Replace('+', ' '));
        }

        return result;
    }

    private static string Base64UrlEncode(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private sealed record AuthorizationCodeGrant(
        string Nonce,
        string CodeChallenge,
        TestIdpUser User);
}
