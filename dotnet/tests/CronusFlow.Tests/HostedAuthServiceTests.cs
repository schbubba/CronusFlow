using System.Security.Cryptography;
using CronusFlow.Identity;
using CronusFlow.Platform;

namespace CronusFlow.Tests;

public sealed class HostedAuthServiceTests
{
    private static readonly DateTimeOffset Start = new(2027, 1, 2, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Customer_sign_in_projects_memberships_orgs_permissions_and_signs_out()
    {
        var clock = new PlatformTestClock(Start);
        var idp = new HostedInMemoryTestIdP("https://idp.example/customer", "cronusflow-customer")
        {
            Now = clock.UtcNow,
        };
        var config = HostedOidcTests.Config(IdentityPlanes.Customer, idp.Authority, idp.Issuer, idp.Audience);
        var store = new HostedTestSessionStore(clock);
        var memberships = new HostedTestMembershipQuery(
        [
            new HostedMeMembership(
                "acc_demo",
                "Demo Account",
                "amem_owner",
                "active",
                ["account_member"],
                [
                    new HostedMeOrganization(
                        "org_demo",
                        "Demo Organization",
                        "Demo",
                        "user_owner",
                        "active",
                        null,
                        true,
                        ["viewer"]),
                ]),
        ]);
        var service = new HostedCustomerAuthService(
            new OidcClient(idp, clock),
            store,
            config,
            clock,
            memberships,
            new HostedMfaPolicy(clock));

        var authorize = await service.BeginSignInAsync();
        var code = idp.AuthorizeCode(
            authorize.Nonce,
            authorize.CodeChallenge,
            new TestIdpUser
            {
                Subject = "customer-1",
                Email = "owner@example.com",
                DisplayName = "Customer One",
                Mfa = true,
                Roles = ["owner"],
                AuthTime = clock.UtcNow,
            });
        var signIn = await service.CompleteSignInAsync(
            code,
            authorize.State,
            "https://app.example");

        Assert.Equal(IdentityPlanes.Customer, signIn.Tokens.Session.Plane);
        Assert.Equal(HostedUserIds.Derive(idp.Issuer, "customer-1"), signIn.Tokens.Session.UserId);
        Assert.True(signIn.Tokens.Session.MfaVerified);

        var me = await service.BuildMeAsync(signIn.Tokens.SessionToken);
        Assert.Equal("Network", me.Mode);
        Assert.Equal(HostedPrincipalTypes.CustomerUser, me.PrincipalType);
        Assert.NotNull(me.HostedIdentity);
        Assert.Equal("owner@example.com", me.HostedIdentity!.Email);
        Assert.True(me.HostedIdentity.EmailVerified);
        Assert.True(me.HostedIdentity.MfaVerified);
        Assert.Single(me.AccountMemberships!);
        Assert.Equal("acc_demo", me.AccountMemberships![0].AccountId);
        Assert.Single(me.Organizations!);
        Assert.Equal("org_demo", me.Organizations![0].OrganizationId);
        Assert.Equal("org_demo", me.ActiveOrganizationId);
        Assert.Contains("account.read", me.Permissions!);

        Assert.True(await service.ValidateCsrfAsync(
            signIn.Tokens.SessionToken,
            signIn.Tokens.CsrfToken));
        var rotated = await service.RotateSessionAsync(signIn.Tokens.SessionToken);
        Assert.Null(await store.GetByTokenAsync(signIn.Tokens.SessionToken));
        Assert.False(await service.ValidateCsrfAsync(
            signIn.Tokens.SessionToken,
            signIn.Tokens.CsrfToken));
        Assert.NotNull(await store.GetByTokenAsync(rotated.SessionToken));
        Assert.True(await service.ValidateCsrfAsync(rotated.SessionToken, rotated.CsrfToken));

        Assert.True(await service.SignOutAsync(rotated.SessionToken));
        var invalid = await Assert.ThrowsAsync<HostedIdentityException>(() =>
            service.BuildMeAsync(rotated.SessionToken));
        Assert.Equal(HostedIdentityErrorCodes.SessionInvalid, invalid.Code);
        Assert.Empty(await store.ListActiveAsync(IdentityPlanes.Customer, signIn.Tokens.Session.UserId));
    }

    [Fact]
    public async Task Customer_sign_in_denies_unverified_email_and_privileged_missing_mfa()
    {
        var clock = new PlatformTestClock(Start);
        var idp = new HostedInMemoryTestIdP("https://idp.example/customer", "cronusflow-customer")
        {
            Now = clock.UtcNow,
        };
        var config = HostedOidcTests.Config(IdentityPlanes.Customer, idp.Authority, idp.Issuer, idp.Audience);
        var store = new HostedTestSessionStore(clock);
        var service = new HostedCustomerAuthService(
            new OidcClient(idp, clock),
            store,
            config,
            clock,
            new HostedTestMembershipQuery(
            [
                new HostedMeMembership(
                    "acc_demo",
                    "Demo Account",
                    "amem_owner",
                    "active",
                    [HostedAccountRoleNames.AccountOwner],
                    []),
            ]),
            new HostedMfaPolicy(clock));

        var unverifiedAuthorize = await service.BeginSignInAsync();
        var unverifiedCode = idp.AuthorizeCode(
            unverifiedAuthorize.Nonce,
            unverifiedAuthorize.CodeChallenge,
            new TestIdpUser
            {
                Subject = "customer-1",
                Email = "unverified@example.com",
                EmailVerified = false,
                Mfa = true,
                AuthTime = clock.UtcNow,
            });
        var unverified = await Assert.ThrowsAsync<HostedIdentityException>(() =>
            service.CompleteSignInAsync(
                unverifiedCode,
                unverifiedAuthorize.State,
                "https://app.example"));
        Assert.Equal(HostedIdentityErrorCodes.EmailUnverified, unverified.Code);
        Assert.Empty(await store.ListActiveAsync(
            IdentityPlanes.Customer,
            HostedUserIds.Derive(idp.Issuer, "customer-1")));

        var noMfaAuthorize = await service.BeginSignInAsync();
        var noMfaCode = idp.AuthorizeCode(
            noMfaAuthorize.Nonce,
            noMfaAuthorize.CodeChallenge,
            new TestIdpUser
            {
                Subject = "customer-1",
                Email = "owner@example.com",
                Mfa = false,
                AuthTime = clock.UtcNow,
            });
        var noMfaSignIn = await service.CompleteSignInAsync(
            noMfaCode,
            noMfaAuthorize.State,
            "https://app.example");
        var mfaError = await Assert.ThrowsAsync<HostedIdentityException>(() =>
            service.BuildMeAsync(noMfaSignIn.Tokens.SessionToken));
        Assert.Equal(HostedIdentityErrorCodes.MfaRequired, mfaError.Code);
    }

    [Fact]
    public async Task Operator_sign_in_maps_assigned_platform_roles_and_audits_sign_in()
    {
        using var fixture = new PlatformTestFixture();
        await fixture.BootstrapOwnerAsync();
        var idp = new HostedInMemoryTestIdP("https://idp.example/operators", "cronusflow-operators")
        {
            Now = fixture.Clock.UtcNow,
        };
        var config = HostedOidcTests.Config(IdentityPlanes.Operator, idp.Authority, idp.Issuer, idp.Audience);
        var store = new HostedTestSessionStore(fixture.Clock);
        var service = new HostedOperatorAuthService(
            new OidcClient(idp, fixture.Clock),
            store,
            config,
            fixture.Store,
            fixture.Clock,
            new HostedMfaPolicy(fixture.Clock));

        var authorize = await service.BeginSignInAsync();
        var code = idp.AuthorizeCode(
            authorize.Nonce,
            authorize.CodeChallenge,
            new TestIdpUser
            {
                Subject = "owner-subject",
                Email = "owner@example.com",
                DisplayName = "Platform Owner",
                Mfa = true,
                Roles = [PlatformRoles.PlatformOwner, PlatformRoles.PlatformSupport],
                AuthTime = fixture.Clock.UtcNow,
            });
        var signIn = await service.CompleteSignInAsync(
            code,
            authorize.State,
            "https://app.example");

        Assert.Equal(IdentityPlanes.Operator, signIn.Tokens.Session.Plane);
        Assert.Equal("op_owner", signIn.Tokens.Session.UserId);
        Assert.True(signIn.Tokens.Session.MfaVerified);
        Assert.Equal("op_owner", signIn.Operator.OperatorId);
        Assert.Contains(PlatformRoles.PlatformOwner, signIn.Roles);
        Assert.DoesNotContain(PlatformRoles.PlatformSupport, signIn.Roles);

        var activeRoles = await fixture.Store.ListActiveRolesAsync("op_owner", CancellationToken.None);
        Assert.Contains(activeRoles, assignment => assignment.Role == PlatformRoles.PlatformOwner);
        Assert.DoesNotContain(activeRoles, assignment => assignment.Role == PlatformRoles.PlatformSupport);
        var audit = await fixture.Store.ListAuditEventsAsync(100, CancellationToken.None);
        Assert.Contains(audit, item =>
            item.Action == "platform_operator.signed_in"
            && item.TargetId == "op_owner"
            && item.Outcome == PlatformAuditOutcomes.Succeeded);
        Assert.DoesNotContain(audit, item => item.Action == "platform_operator.role_changed");
    }

    [Fact]
    public async Task Operator_sign_in_denies_missing_mfa_and_unknown_roles_and_audits_denials()
    {
        using var fixture = new PlatformTestFixture();
        await fixture.BootstrapOwnerAsync();
        var idp = new HostedInMemoryTestIdP("https://idp.example/operators", "cronusflow-operators")
        {
            Now = fixture.Clock.UtcNow,
        };
        var config = HostedOidcTests.Config(IdentityPlanes.Operator, idp.Authority, idp.Issuer, idp.Audience);
        var store = new HostedTestSessionStore(fixture.Clock);
        var service = new HostedOperatorAuthService(
            new OidcClient(idp, fixture.Clock),
            store,
            config,
            fixture.Store,
            fixture.Clock,
            new HostedMfaPolicy(fixture.Clock));

        var noMfaAuthorize = await service.BeginSignInAsync();
        var noMfaCode = idp.AuthorizeCode(
            noMfaAuthorize.Nonce,
            noMfaAuthorize.CodeChallenge,
            new TestIdpUser
            {
                Subject = "owner-subject",
                Email = "owner@example.com",
                Mfa = false,
                Roles = [PlatformRoles.PlatformOwner],
                AuthTime = fixture.Clock.UtcNow,
            });
        var mfaError = await Assert.ThrowsAsync<HostedIdentityException>(() =>
            service.CompleteSignInAsync(
                noMfaCode,
                noMfaAuthorize.State,
                "https://app.example"));
        Assert.Equal(HostedIdentityErrorCodes.MfaRequired, mfaError.Code);

        var unknownAuthorize = await service.BeginSignInAsync();
        var unknownCode = idp.AuthorizeCode(
            unknownAuthorize.Nonce,
            unknownAuthorize.CodeChallenge,
            new TestIdpUser
            {
                Subject = "owner-subject",
                Email = "owner@example.com",
                Mfa = true,
                Roles = [PlatformRoles.PlatformOwner, AccountRoles.AccountOwner],
                AuthTime = fixture.Clock.UtcNow,
            });
        var roleError = await Assert.ThrowsAsync<HostedIdentityException>(() =>
            service.CompleteSignInAsync(
                unknownCode,
                unknownAuthorize.State,
                "https://app.example"));
        Assert.Equal(HostedIdentityErrorCodes.UnknownRole, roleError.Code);
        Assert.Empty(await store.ListActiveAsync(IdentityPlanes.Operator, "op_owner"));

        var audit = await fixture.Store.ListAuditEventsAsync(100, CancellationToken.None);
        Assert.Contains(audit, item =>
            item.Action == "platform_operator.sign_in"
            && item.TargetId == "op_owner"
            && item.Outcome == PlatformAuditOutcomes.Denied
            && item.Reason == "mfa_required");
        Assert.Contains(audit, item =>
            item.Action == "platform_operator.sign_in"
            && item.TargetId == "op_owner"
            && item.Outcome == PlatformAuditOutcomes.Denied
            && item.Reason == "unknown_role");
    }

    [Fact]
    public void Operator_service_rejects_customer_configuration_plane()
    {
        var clock = new PlatformTestClock(Start);
        var idp = new HostedInMemoryTestIdP("https://idp.example/customer", "cronusflow-customer")
        {
            Now = clock.UtcNow,
        };
        var customerConfig = HostedOidcTests.Config(
            IdentityPlanes.Customer,
            idp.Authority,
            idp.Issuer,
            idp.Audience);
        using var fixture = new PlatformTestFixture();
        var error = Assert.Throws<HostedIdentityException>(() =>
            new HostedOperatorAuthService(
                new OidcClient(idp, clock),
                new HostedTestSessionStore(clock),
                customerConfig,
                fixture.Store,
                clock));
        Assert.Equal(HostedIdentityErrorCodes.TrustPathConflict, error.Code);
    }

    [Fact]
    public void Mfa_policy_covers_all_protected_routes_and_denies_missing_expired_and_unverified_mfa()
    {
        var clock = new PlatformTestClock(Start);
        var policy = new HostedMfaPolicy(clock);
        Assert.NotEmpty(HostedMfaPolicy.RouteCoverage);
        Assert.True(policy.RequiresMfaForRoute(HostedRouteKinds.PlatformControlPlane));
        Assert.True(policy.RequiresMfaForRoute(HostedRouteKinds.TokenManagement));
        Assert.True(policy.RequiresMfaForRoute(HostedRouteKinds.SupportAccess));

        foreach (var rule in HostedMfaPolicy.RouteCoverage)
        {
            var missing = Session(clock, mfaVerified: false, authTime: null);
            var missingError = Assert.Throws<HostedIdentityException>(() =>
                policy.RequireMfa(missing, ["viewer"], rule.RouteKind, rule.RequiredPermission));
            Assert.Equal(HostedIdentityErrorCodes.MfaRequired, missingError.Code);

            var fresh = Session(clock, mfaVerified: true, authTime: clock.UtcNow);
            policy.RequireMfa(fresh, ["viewer"], rule.RouteKind, rule.RequiredPermission);
        }

        string[] privilegedRoles =
        [
            HostedAccountRoleNames.AccountOwner,
            HostedAccountRoleNames.AccountAdmin,
            "owner",
            "administrator",
            PlatformRoles.PlatformOwner,
            PlatformRoles.PlatformAdmin,
            PlatformRoles.PlatformSupport,
            PlatformRoles.PlatformBilling,
            PlatformRoles.PlatformReadonly,
        ];
        foreach (var role in privilegedRoles)
        {
            var noMfa = Session(clock, mfaVerified: false, authTime: null);
            var error = Assert.Throws<HostedIdentityException>(() =>
                policy.RequireMfa(noMfa, [role], HostedRouteKinds.OrganizationData, "organization.read"));
            Assert.Equal(HostedIdentityErrorCodes.MfaRequired, error.Code);

            var fresh = Session(clock, mfaVerified: true, authTime: clock.UtcNow);
            policy.RequireMfa(fresh, [role], HostedRouteKinds.OrganizationData, "organization.read");
        }

        var unverified = Session(clock, mfaVerified: false, authTime: clock.UtcNow);
        var unverifiedError = Assert.Throws<HostedIdentityException>(() =>
            policy.RequireMfa(unverified, ["owner"], HostedRouteKinds.OrganizationData));
        Assert.Equal(HostedIdentityErrorCodes.MfaRequired, unverifiedError.Code);

        var noAuthTime = Session(clock, mfaVerified: true, authTime: null);
        var noAuthTimeError = Assert.Throws<HostedIdentityException>(() =>
            policy.RequireMfa(noAuthTime, ["owner"], HostedRouteKinds.OrganizationData));
        Assert.Equal(HostedIdentityErrorCodes.MfaRequired, noAuthTimeError.Code);

        var expired = Session(clock, mfaVerified: true, authTime: clock.UtcNow.AddHours(-9));
        var expiredError = Assert.Throws<HostedIdentityException>(() =>
            policy.RequireMfa(expired, ["owner"], HostedRouteKinds.OrganizationData));
        Assert.Equal(HostedIdentityErrorCodes.MfaRequired, expiredError.Code);

        var freshBeforeAdvance = Session(clock, mfaVerified: true, authTime: clock.UtcNow);
        clock.Advance(TimeSpan.FromHours(8).Add(TimeSpan.FromSeconds(1)));
        var agedError = Assert.Throws<HostedIdentityException>(() =>
            policy.RequireMfa(freshBeforeAdvance, ["owner"], HostedRouteKinds.OrganizationData));
        Assert.Equal(HostedIdentityErrorCodes.MfaRequired, agedError.Code);

        var viewerSession = Session(new PlatformTestClock(Start), mfaVerified: false, authTime: null);
        new HostedMfaPolicy(new PlatformTestClock(Start)).RequireMfa(
            viewerSession,
            ["viewer"],
            HostedRouteKinds.OrganizationData,
            "organization.read");

        var identityWithoutMfa = new HostedOidcIdentity
        {
            Plane = IdentityPlanes.Operator,
            Issuer = "https://idp.example/operators",
            Subject = "operator",
            Email = "operator@example.com",
            EmailVerified = true,
            DisplayName = "Operator",
            MfaVerified = false,
            AuthTime = null,
        };
        var identityError = Assert.Throws<HostedIdentityException>(() =>
            policy.RequireMfaForIdentity(identityWithoutMfa));
        Assert.Equal(HostedIdentityErrorCodes.MfaRequired, identityError.Code);
        policy.RequireMfaForIdentity(identityWithoutMfa with
        {
            MfaVerified = true,
            AuthTime = clock.UtcNow,
        });
    }

    [Fact]
    public void Mfa_policy_enforce_blocks_privileged_principal_without_verified_mfa()
    {
        var clock = new PlatformTestClock(Start);
        var policy = new HostedMfaPolicy(clock);
        var principal = new HostedPrincipal
        {
            PrincipalId = "user_owner",
            PrincipalType = HostedPrincipalTypes.CustomerUser,
            OrganizationRoles = ["owner"],
        };
        var noMfa = Session(clock, mfaVerified: false, authTime: null);
        var error = Assert.Throws<HostedIdentityException>(() =>
            policy.Enforce(noMfa, principal, HostedRouteKinds.OrganizationData, "organization.read"));
        Assert.Equal(HostedIdentityErrorCodes.MfaRequired, error.Code);

        var fresh = Session(clock, mfaVerified: true, authTime: clock.UtcNow);
        policy.Enforce(fresh, principal, HostedRouteKinds.OrganizationData, "organization.read");
    }

    private static HostedSessionRecord Session(
        PlatformTestClock clock,
        bool mfaVerified,
        DateTimeOffset? authTime)
    {
        return new HostedSessionRecord
        {
            SessionId = "sess_test",
            Plane = IdentityPlanes.Customer,
            Issuer = "https://idp.example/customer",
            Subject = "subject",
            UserId = "user_test",
            Email = "user@example.com",
            EmailVerified = true,
            DisplayName = "Test User",
            MfaVerified = mfaVerified,
            AuthTime = authTime,
            CreatedAt = clock.UtcNow,
            ExpiresAt = clock.UtcNow.AddHours(24),
            LastRotatedAt = clock.UtcNow,
        };
    }

    private sealed class HostedTestMembershipQuery(IReadOnlyList<HostedMeMembership> memberships)
        : IHostedMembershipQuery
    {
        public Task<IReadOnlyList<HostedMeMembership>> ListForUserAsync(
            string userId,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(memberships);
        }
    }

    private sealed class HostedTestSessionStore : IHostedSessionStore
    {
        private readonly PlatformTestClock _clock;
        private readonly Dictionary<string, SessionEntry> _entries = new(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _tokenToId = new(StringComparer.Ordinal);

        public HostedTestSessionStore(PlatformTestClock clock)
        {
            _clock = clock;
        }

        public Task InitializeAsync(CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task<HostedSessionTokens> CreateAsync(
            CreateHostedSessionRequest request,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var now = _clock.UtcNow;
            var session = new HostedSessionRecord
            {
                SessionId = $"sess_{Guid.NewGuid():N}",
                Plane = request.Plane,
                Issuer = request.Issuer,
                Subject = request.Subject,
                UserId = request.UserId,
                Email = request.Email,
                EmailVerified = request.EmailVerified,
                DisplayName = request.DisplayName,
                MfaVerified = request.MfaVerified,
                AuthTime = request.AuthTime,
                CreatedAt = now,
                ExpiresAt = now.Add(request.Lifetime ?? TimeSpan.FromHours(12)),
                LastRotatedAt = now,
                RotationCount = 0,
            };
            var tokens = AddTokens(session);
            return Task.FromResult(tokens);
        }

        public Task<HostedSessionRecord?> GetByTokenAsync(
            string sessionToken,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var entry = FindActive(sessionToken);
            return Task.FromResult(entry?.Session);
        }

        public Task<HostedSessionTokens> RotateAsync(
            string sessionToken,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var entry = FindActive(sessionToken)
                ?? throw new HostedIdentityException(
                    HostedIdentityErrorCodes.SessionInvalid,
                    401,
                    "Session is invalid.");
            _tokenToId.Remove(sessionToken);
            var now = _clock.UtcNow;
            entry.Session = entry.Session with
            {
                LastRotatedAt = now,
                RotationCount = entry.Session.RotationCount + 1,
            };
            var tokens = AddTokens(entry.Session);
            return Task.FromResult(tokens);
        }

        public Task<bool> ValidateCsrfAsync(
            string sessionToken,
            string csrfToken,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var entry = FindActive(sessionToken);
            return Task.FromResult(entry is not null
                && string.Equals(entry.CsrfToken, csrfToken, StringComparison.Ordinal));
        }

        public Task<bool> RevokeAsync(
            string sessionToken,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!_tokenToId.TryGetValue(sessionToken, out var id)
                || !_entries.TryGetValue(id, out var entry)
                || entry.Session.RevokedAt is not null)
            {
                return Task.FromResult(false);
            }

            entry.Session = entry.Session with { RevokedAt = _clock.UtcNow };
            return Task.FromResult(true);
        }

        public Task<bool> RevokeByIdAsync(
            string sessionId,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!_entries.TryGetValue(sessionId, out var entry)
                || entry.Session.RevokedAt is not null)
            {
                return Task.FromResult(false);
            }

            entry.Session = entry.Session with { RevokedAt = _clock.UtcNow };
            return Task.FromResult(true);
        }

        public Task<int> RevokeAllForPrincipalAsync(
            string plane,
            string userId,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var count = 0;
            foreach (var entry in _entries.Values)
            {
                if (entry.Session.Plane == plane
                    && entry.Session.UserId == userId
                    && entry.Session.RevokedAt is null)
                {
                    entry.Session = entry.Session with { RevokedAt = _clock.UtcNow };
                    count += 1;
                }
            }

            return Task.FromResult(count);
        }

        public Task<IReadOnlyList<HostedSessionRecord>> ListActiveAsync(
            string plane,
            string userId,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var now = _clock.UtcNow;
            IReadOnlyList<HostedSessionRecord> items = _entries.Values
                .Where(entry => entry.Session.Plane == plane
                    && entry.Session.UserId == userId
                    && entry.Session.RevokedAt is null
                    && entry.Session.ExpiresAt > now)
                .Select(entry => entry.Session)
                .ToArray();
            return Task.FromResult(items);
        }

        private HostedSessionTokens AddTokens(HostedSessionRecord session)
        {
            var sessionToken = Token();
            var csrfToken = Token();
            _entries[session.SessionId] = new SessionEntry(session, csrfToken, sessionToken);
            _tokenToId[sessionToken] = session.SessionId;
            return new HostedSessionTokens(sessionToken, csrfToken, session);
        }

        private SessionEntry? FindActive(string sessionToken)
        {
            if (!_tokenToId.TryGetValue(sessionToken, out var id)
                || !_entries.TryGetValue(id, out var entry)
                || !string.Equals(entry.SessionToken, sessionToken, StringComparison.Ordinal)
                || entry.Session.RevokedAt is not null
                || entry.Session.ExpiresAt <= _clock.UtcNow)
            {
                return null;
            }

            return entry;
        }

        private static string Token() =>
            Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
                .TrimEnd('=')
                .Replace('+', '-')
                .Replace('/', '_');

        private sealed class SessionEntry(
            HostedSessionRecord session,
            string csrfToken,
            string sessionToken)
        {
            public HostedSessionRecord Session { get; set; } = session;

            public string CsrfToken { get; } = csrfToken;

            public string SessionToken { get; } = sessionToken;
        }
    }
}
