using CronusFlow.Identity;

namespace CronusFlow.Tests;

public sealed class HostedOidcTests
{
    private static readonly DateTimeOffset Start = new(2027, 1, 2, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Customer_oidc_flow_uses_pkce_state_nonce_and_maps_claims()
    {
        var clock = new PlatformTestClock(Start);
        var idp = new HostedInMemoryTestIdP(
            "https://idp.example/customer",
            "cronusflow-customer")
        {
            Now = clock.UtcNow,
        };
        var config = Config(IdentityPlanes.Customer, idp.Authority, idp.Issuer, idp.Audience);
        var client = new OidcClient(idp, clock);

        var authorize = await client.BeginSignInAsync(config);
        var query = ParseQuery(authorize.AuthorizationUrl);
        Assert.Equal("code", query["response_type"]);
        Assert.Equal(config.ClientId, query["client_id"]);
        Assert.Equal("S256", query["code_challenge_method"]);
        Assert.Equal(authorize.State, query["state"]);
        Assert.Equal(authorize.Nonce, query["nonce"]);
        Assert.Equal(authorize.CodeChallenge, query["code_challenge"]);
        Assert.Equal("https://app.example", authorize.CallbackOrigin);

        var code = idp.AuthorizeCode(
            authorize.Nonce,
            authorize.CodeChallenge,
            new TestIdpUser
            {
                Subject = "customer-1",
                Email = "owner@example.com",
                DisplayName = "Customer Owner",
                Mfa = true,
                Roles = ["owner", "viewer"],
                AuthTime = clock.UtcNow,
            });
        var identity = await client.CompleteSignInAsync(
            config,
            code,
            authorize.State,
            "https://app.example");

        Assert.Equal(IdentityPlanes.Customer, identity.Plane);
        Assert.Equal(idp.Issuer, identity.Issuer);
        Assert.Equal("customer-1", identity.Subject);
        Assert.Equal("owner@example.com", identity.Email);
        Assert.True(identity.EmailVerified);
        Assert.Equal("Customer Owner", identity.DisplayName);
        Assert.True(identity.MfaVerified);
        Assert.Equal(new[] { "owner", "viewer" }, identity.Roles);
        Assert.Equal(clock.UtcNow, identity.AuthTime);
        Assert.Equal(1, idp.TokenEndpointCalls);
    }

    [Fact]
    public void Trust_paths_must_use_separate_authorities_issuers_and_audiences()
    {
        var customer = Config(
            IdentityPlanes.Customer,
            "https://customer-idp.example",
            "https://customer-idp.example",
            "cronusflow-customer");
        var validOperator = Config(
            IdentityPlanes.Operator,
            "https://operator-idp.example",
            "https://operator-idp.example",
            "cronusflow-operators");
        HostedIdentityTrustPaths.ValidatePair(customer, validOperator);

        var sameIssuer = validOperator with { Issuer = customer.Issuer };
        var sameIssuerError = Assert.Throws<HostedIdentityException>(() =>
            HostedIdentityTrustPaths.ValidatePair(customer, sameIssuer));
        Assert.Equal(HostedIdentityErrorCodes.TrustPathConflict, sameIssuerError.Code);

        var sameAuthority = validOperator with { Authority = customer.Authority };
        var sameAuthorityError = Assert.Throws<HostedIdentityException>(() =>
            HostedIdentityTrustPaths.ValidatePair(customer, sameAuthority));
        Assert.Equal(HostedIdentityErrorCodes.TrustPathConflict, sameAuthorityError.Code);

        var sameAudience = validOperator with { Audience = customer.Audience };
        var sameAudienceError = Assert.Throws<HostedIdentityException>(() =>
            HostedIdentityTrustPaths.ValidatePair(customer, sameAudience));
        Assert.Equal(HostedIdentityErrorCodes.TrustPathConflict, sameAudienceError.Code);
    }

    [Fact]
    public async Task Callback_origin_is_checked_before_token_exchange()
    {
        var clock = new PlatformTestClock(Start);
        var idp = new HostedInMemoryTestIdP("https://idp.example/customer", "cronusflow-customer")
        {
            Now = clock.UtcNow,
        };
        var config = Config(IdentityPlanes.Customer, idp.Authority, idp.Issuer, idp.Audience);
        var client = new OidcClient(idp, clock);
        var authorize = await client.BeginSignInAsync(config);
        var code = idp.AuthorizeCode(
            authorize.Nonce,
            authorize.CodeChallenge,
            new TestIdpUser { Subject = "s", Email = "user@example.com" });

        var error = await Assert.ThrowsAsync<HostedIdentityException>(() =>
            client.CompleteSignInAsync(config, code, authorize.State, "https://evil.example"));

        Assert.Equal(HostedIdentityErrorCodes.CallbackOriginDenied, error.Code);
        Assert.Equal(0, idp.TokenEndpointCalls);
    }

    [Fact]
    public async Task State_is_single_use_and_rejects_unknown_replays()
    {
        var clock = new PlatformTestClock(Start);
        var idp = new HostedInMemoryTestIdP("https://idp.example/customer", "cronusflow-customer")
        {
            Now = clock.UtcNow,
        };
        var config = Config(IdentityPlanes.Customer, idp.Authority, idp.Issuer, idp.Audience);
        var client = new OidcClient(idp, clock);
        var authorize = await client.BeginSignInAsync(config);

        var unknown = await Assert.ThrowsAsync<HostedIdentityException>(() =>
            client.CompleteSignInAsync(config, "code", "not-the-state", "https://app.example"));
        Assert.Equal(HostedIdentityErrorCodes.InvalidState, unknown.Code);

        var code = idp.AuthorizeCode(
            authorize.Nonce,
            authorize.CodeChallenge,
            new TestIdpUser { Subject = "s", Email = "user@example.com" });
        await client.CompleteSignInAsync(config, code, authorize.State, "https://app.example");

        var replay = await Assert.ThrowsAsync<HostedIdentityException>(() =>
            client.CompleteSignInAsync(config, code, authorize.State, "https://app.example"));
        Assert.Equal(HostedIdentityErrorCodes.InvalidState, replay.Code);
    }

    [Fact]
    public async Task Pkce_tampering_fails_closed()
    {
        var clock = new PlatformTestClock(Start);
        var idp = new HostedInMemoryTestIdP("https://idp.example/customer", "cronusflow-customer")
        {
            Now = clock.UtcNow,
            TamperPkceChallenge = true,
        };
        var config = Config(IdentityPlanes.Customer, idp.Authority, idp.Issuer, idp.Audience);
        var client = new OidcClient(idp, clock);
        var authorize = await client.BeginSignInAsync(config);
        var code = idp.AuthorizeCode(
            authorize.Nonce,
            authorize.CodeChallenge,
            new TestIdpUser { Subject = "s", Email = "user@example.com" });

        var error = await Assert.ThrowsAsync<HostedIdentityException>(() =>
            client.CompleteSignInAsync(config, code, authorize.State, "https://app.example"));
        Assert.Equal(HostedIdentityErrorCodes.PkceFailed, error.Code);
    }

    [Fact]
    public async Task Nonce_issuer_and_audience_mismatches_fail_closed()
    {
        var clock = new PlatformTestClock(Start);
        var idp = new HostedInMemoryTestIdP("https://idp.example/customer", "cronusflow-customer")
        {
            Now = clock.UtcNow,
            NonceOverride = "other-nonce",
        };
        var config = Config(IdentityPlanes.Customer, idp.Authority, idp.Issuer, idp.Audience);
        var client = new OidcClient(idp, clock);
        var authorize = await client.BeginSignInAsync(config);
        var code = idp.AuthorizeCode(
            authorize.Nonce,
            authorize.CodeChallenge,
            new TestIdpUser { Subject = "s", Email = "user@example.com" });
        var nonceError = await Assert.ThrowsAsync<HostedIdentityException>(() =>
            client.CompleteSignInAsync(config, code, authorize.State, "https://app.example"));
        Assert.Equal(HostedIdentityErrorCodes.NonceMismatch, nonceError.Code);

        var issuerIdp = new HostedInMemoryTestIdP("https://idp.example/customer", "cronusflow-customer")
        {
            Now = clock.UtcNow,
            IssuerOverride = "https://evil.example/issuer",
        };
        var issuerClient = new OidcClient(issuerIdp, clock);
        var issuerAuthorize = await issuerClient.BeginSignInAsync(config);
        var issuerCode = issuerIdp.AuthorizeCode(
            issuerAuthorize.Nonce,
            issuerAuthorize.CodeChallenge,
            new TestIdpUser { Subject = "s", Email = "user@example.com" });
        var issuerError = await Assert.ThrowsAsync<HostedIdentityException>(() =>
            issuerClient.CompleteSignInAsync(
                config,
                issuerCode,
                issuerAuthorize.State,
                "https://app.example"));
        Assert.Equal(HostedIdentityErrorCodes.IssuerMismatch, issuerError.Code);

        var audienceIdp = new HostedInMemoryTestIdP("https://idp.example/customer", "cronusflow-customer")
        {
            Now = clock.UtcNow,
            AudienceOverride = "wrong-audience",
        };
        var audienceClient = new OidcClient(audienceIdp, clock);
        var audienceAuthorize = await audienceClient.BeginSignInAsync(config);
        var audienceCode = audienceIdp.AuthorizeCode(
            audienceAuthorize.Nonce,
            audienceAuthorize.CodeChallenge,
            new TestIdpUser { Subject = "s", Email = "user@example.com" });
        var audienceError = await Assert.ThrowsAsync<HostedIdentityException>(() =>
            audienceClient.CompleteSignInAsync(
                config,
                audienceCode,
                audienceAuthorize.State,
                "https://app.example"));
        Assert.Equal(HostedIdentityErrorCodes.AudienceMismatch, audienceError.Code);
    }

    [Fact]
    public async Task Discovery_issuer_mismatch_fails_closed_at_begin()
    {
        var clock = new PlatformTestClock(Start);
        var idp = new HostedInMemoryTestIdP("https://idp.example/customer", "cronusflow-customer")
        {
            Now = clock.UtcNow,
            DiscoveryIssuerMismatch = true,
        };
        var config = Config(IdentityPlanes.Customer, idp.Authority, idp.Issuer, idp.Audience);
        var client = new OidcClient(idp, clock);

        var error = await Assert.ThrowsAsync<HostedIdentityException>(() =>
            client.BeginSignInAsync(config));
        Assert.Equal(HostedIdentityErrorCodes.IssuerMismatch, error.Code);
    }

    [Fact]
    public async Task Expired_unsigned_and_untrusted_tokens_fail_closed()
    {
        var clock = new PlatformTestClock(Start);
        var idp = new HostedInMemoryTestIdP("https://idp.example/customer", "cronusflow-customer")
        {
            Now = clock.UtcNow,
            ExpiresAtOverride = clock.UtcNow.AddSeconds(-1),
        };
        var config = Config(IdentityPlanes.Customer, idp.Authority, idp.Issuer, idp.Audience);
        var client = new OidcClient(idp, clock);
        var authorize = await client.BeginSignInAsync(config);
        var code = idp.AuthorizeCode(
            authorize.Nonce,
            authorize.CodeChallenge,
            new TestIdpUser { Subject = "s", Email = "user@example.com" });
        var expired = await Assert.ThrowsAsync<HostedIdentityException>(() =>
            client.CompleteSignInAsync(config, code, authorize.State, "https://app.example"));
        Assert.Equal(HostedIdentityErrorCodes.TokenExpired, expired.Code);

        var unsignedIdp = new HostedInMemoryTestIdP("https://idp.example/customer", "cronusflow-customer")
        {
            Now = clock.UtcNow,
            UnsignedToken = true,
        };
        var unsignedError = await CompleteWithTamperedToken(unsignedIdp, config, clock);
        Assert.Equal(HostedIdentityErrorCodes.InvalidState, unsignedError.Code);

        var untrustedIdp = new HostedInMemoryTestIdP("https://idp.example/customer", "cronusflow-customer")
        {
            Now = clock.UtcNow,
            UntrustedSigningKey = true,
        };
        var untrustedError = await CompleteWithTamperedToken(untrustedIdp, config, clock);
        Assert.Equal(HostedIdentityErrorCodes.InvalidState, untrustedError.Code);
    }

    [Fact]
    public async Task Operator_token_is_rejected_on_customer_trust_path()
    {
        var clock = new PlatformTestClock(Start);
        var idp = new HostedInMemoryTestIdP("https://idp.example/customer", "cronusflow-customer")
        {
            Now = clock.UtcNow,
        };
        var customerConfig = Config(IdentityPlanes.Customer, idp.Authority, idp.Issuer, idp.Audience);
        var operatorConfig = Config(
            IdentityPlanes.Operator,
            "https://idp.example/operators",
            "https://idp.example/operators",
            "cronusflow-operators");
        idp.IssuerOverride = operatorConfig.Issuer;
        idp.AudienceOverride = operatorConfig.Audience;
        var client = new OidcClient(idp, clock);
        var authorize = await client.BeginSignInAsync(customerConfig);
        var code = idp.AuthorizeCode(
            authorize.Nonce,
            authorize.CodeChallenge,
            new TestIdpUser
            {
                Subject = "operator",
                Email = "operator@example.com",
                Roles = ["platform_owner"],
            });
        var error = await Assert.ThrowsAsync<HostedIdentityException>(() =>
            client.CompleteSignInAsync(customerConfig, code, authorize.State, "https://app.example"));
        Assert.True(error.Code is HostedIdentityErrorCodes.IssuerMismatch
            or HostedIdentityErrorCodes.AudienceMismatch);
        Assert.NotEqual(customerConfig.Issuer, operatorConfig.Issuer);
        Assert.NotEqual(customerConfig.Audience, operatorConfig.Audience);
    }

    private static async Task<HostedIdentityException> CompleteWithTamperedToken(
        HostedInMemoryTestIdP idp,
        HostedOidcProviderConfig config,
        PlatformTestClock clock)
    {
        var client = new OidcClient(idp, clock);
        var authorize = await client.BeginSignInAsync(config);
        var code = idp.AuthorizeCode(
            authorize.Nonce,
            authorize.CodeChallenge,
            new TestIdpUser { Subject = "s", Email = "user@example.com" });
        return await Assert.ThrowsAsync<HostedIdentityException>(() =>
            client.CompleteSignInAsync(config, code, authorize.State, "https://app.example"));
    }

    internal static HostedOidcProviderConfig Config(
        string plane,
        string authority,
        string issuer,
        string audience)
    {
        return new HostedOidcProviderConfig(
            plane,
            authority,
            issuer,
            $"{plane}-client",
            audience,
            "https://app.example/auth/callback",
            ["https://app.example"],
            ["openid", "profile", "email"]);
    }

    private static Dictionary<string, string> ParseQuery(string url)
    {
        var uri = new Uri(url, UriKind.Absolute);
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var part in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var index = part.IndexOf('=', StringComparison.Ordinal);
            var key = index < 0 ? part : part[..index];
            var value = index < 0 ? string.Empty : part[(index + 1)..];
            result[Uri.UnescapeDataString(key)] = Uri.UnescapeDataString(value);
        }

        return result;
    }
}
