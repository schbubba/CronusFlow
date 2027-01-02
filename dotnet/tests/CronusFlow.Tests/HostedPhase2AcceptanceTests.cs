using CronusFlow.Identity;
using CronusFlow.Platform;

namespace CronusFlow.Tests;

[Collection("EfCorePersistenceSequential")]
public sealed class HostedPhase2AcceptanceTests
{
    private static readonly DateTimeOffset Start = new(2027, 1, 2, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Customer_and_operator_sign_in_audit_success_denial_and_sign_out()
    {
        using var fixture = new PlatformTestFixture();
        await fixture.CreateAccountAsync();
        var actor = PlatformTestFixture.PlatformOperator("op_owner");
        await fixture.Admin.TransitionAccountAsync(
            new AccountTransitionRequest("acc_demo", TenantLifecycleActions.ActivateAccount, actor),
            CancellationToken.None);
        await fixture.Admin.LinkOrganizationAsync(
            new LinkOrganizationRequest(
                actor,
                "acc_demo",
                "org_demo",
                AccountOrganizationRelationships.Primary),
            CancellationToken.None);
        var customerIdp = new HostedInMemoryTestIdP(
            "https://idp.example/customer",
            "cronusflow-customer")
        {
            Now = fixture.Clock.UtcNow,
        };
        var userId = HostedUserIds.Derive(customerIdp.Issuer, "customer-1");
        await fixture.Plane.Accounts.GrantRoleAsync(
            new GrantAccountRoleRequest(
                PlatformActor.System("hosted-test"),
                "acc_demo",
                "amem_owner",
                AccountRoles.AccountOwner),
            CancellationToken.None);
        await fixture.Admin.AddAccountMemberAsync(
            new AddAccountMemberRequest(actor, "acc_demo", "amem_customer", userId),
            CancellationToken.None);
        await fixture.Admin.AcceptAccountMembershipAsync(
            new AcceptAccountMembershipRequest(actor, "acc_demo", "amem_customer"),
            CancellationToken.None);
        await fixture.Plane.Accounts.GrantRoleAsync(
            new GrantAccountRoleRequest(
                PlatformActor.System("hosted-test"),
                "acc_demo",
                "amem_customer",
                AccountRoles.AccountOwner),
            CancellationToken.None);

        var sink = new PlatformHostedAuditSink(fixture.Store);
        var limiter = new HostedAuthRateLimiter(fixture.Clock);
        var sessionStore = new HostedSessionStore(
            Path.Combine(fixture.DataDirectory, "hosted-sessions.db"),
            fixture.Clock);
        await sessionStore.InitializeAsync();
        var membershipService = new HostedMembershipService(
            fixture.Plane.Accounts,
            fixture.Clock,
            sink);

        var customerConfig = HostedOidcTests.Config(
            IdentityPlanes.Customer,
            customerIdp.Authority,
            customerIdp.Issuer,
            customerIdp.Audience);
        var customerAuth = new HostedCustomerAuthService(
            new OidcClient(customerIdp, fixture.Clock),
            sessionStore,
            customerConfig,
            fixture.Clock,
            membershipService,
            new HostedMfaPolicy(fixture.Clock),
            rateLimiter: limiter,
            auditSink: sink);

        var authorize = await customerAuth.BeginSignInAsync("customer-client");
        var code = customerIdp.AuthorizeCode(
            authorize.Nonce,
            authorize.CodeChallenge,
            new TestIdpUser
            {
                Subject = "customer-1",
                Email = "owner@example.com",
                DisplayName = "Owner One",
                Mfa = true,
                AuthTime = fixture.Clock.UtcNow,
            });
        var signIn = await customerAuth.CompleteSignInAsync(
            code,
            authorize.State,
            "https://app.example",
            "customer-client");

        var audit = await fixture.Store.ListAuditEventsAsync(1000, CancellationToken.None);
        Assert.Contains(audit, item =>
            item.Action == "hosted.customer.signed_in"
            && item.TargetId == userId
            && item.AccountId == "acc_demo"
            && item.OrganizationId == "org_demo"
            && item.Outcome == PlatformAuditOutcomes.Succeeded
            && item.ActorType == PlatformActorTypes.Customer);

        var failedAuthorize = await customerAuth.BeginSignInAsync("customer-client");
        var failure = await Assert.ThrowsAsync<HostedIdentityException>(() =>
            customerAuth.CompleteSignInAsync(
                "unused-code",
                "wrong-state",
                "https://app.example",
                "customer-client"));
        Assert.Equal(HostedIdentityErrorCodes.InvalidState, failure.Code);
        Assert.NotEmpty(failedAuthorize.State);

        audit = await fixture.Store.ListAuditEventsAsync(1000, CancellationToken.None);
        Assert.Contains(audit, item =>
            item.Action == "hosted.customer.sign_in"
            && item.Outcome == PlatformAuditOutcomes.Denied
            && item.Reason == failure.Code);

        Assert.True(await customerAuth.SignOutAsync(signIn.Tokens.SessionToken));
        audit = await fixture.Store.ListAuditEventsAsync(1000, CancellationToken.None);
        Assert.Contains(audit, item =>
            item.Action == "hosted.customer.signed_out"
            && item.TargetId == userId
            && item.Outcome == PlatformAuditOutcomes.Succeeded);

        var operatorIdp = new HostedInMemoryTestIdP(
            "https://idp.example/operators",
            "cronusflow-operators")
        {
            Now = fixture.Clock.UtcNow,
        };
        var operatorConfig = HostedOidcTests.Config(
            IdentityPlanes.Operator,
            operatorIdp.Authority,
            operatorIdp.Issuer,
            operatorIdp.Audience);
        var operatorAuth = new HostedOperatorAuthService(
            new OidcClient(operatorIdp, fixture.Clock),
            sessionStore,
            operatorConfig,
            fixture.Store,
            fixture.Clock,
            new HostedMfaPolicy(fixture.Clock),
            rateLimiter: limiter);

        var operatorAuthorize = await operatorAuth.BeginSignInAsync("operator-client");
        var operatorCode = operatorIdp.AuthorizeCode(
            operatorAuthorize.Nonce,
            operatorAuthorize.CodeChallenge,
            new TestIdpUser
            {
                Subject = "owner-subject",
                Email = "owner@example.com",
                DisplayName = "Platform Owner",
                Mfa = true,
                Roles = [PlatformRoles.PlatformOwner],
                AuthTime = fixture.Clock.UtcNow,
            });
        _ = await operatorAuth.CompleteSignInAsync(
            operatorCode,
            operatorAuthorize.State,
            "https://app.example",
            "operator-client");

        var deniedOperator = await Assert.ThrowsAsync<HostedIdentityException>(() =>
            operatorAuth.CompleteSignInAsync(
                "unused-code",
                "wrong-state",
                "https://app.example",
                "operator-client"));
        Assert.Equal(HostedIdentityErrorCodes.InvalidState, deniedOperator.Code);

        audit = await fixture.Store.ListAuditEventsAsync(1000, CancellationToken.None);
        Assert.Contains(audit, item =>
            item.Action == "platform_operator.signed_in"
            && item.TargetId == "op_owner"
            && item.Outcome == PlatformAuditOutcomes.Succeeded);
        Assert.Contains(audit, item =>
            item.Action == "platform_operator.sign_in"
            && item.Outcome == PlatformAuditOutcomes.Denied
            && item.Reason == HostedIdentityErrorCodes.InvalidState);
    }

    [Fact]
    public async Task Hosted_auth_rate_limit_and_lockout_fail_closed_for_customer_and_operator()
    {
        using var fixture = new PlatformTestFixture();
        await fixture.CreateAccountAsync();
        var sink = new PlatformHostedAuditSink(fixture.Store);
        var options = new HostedAuthProtectionOptions
        {
            MaxRequestsPerWindow = 20,
            RequestWindow = TimeSpan.FromMinutes(1),
            MaxFailedAttempts = 2,
            FailureWindow = TimeSpan.FromMinutes(1),
            LockoutDuration = TimeSpan.FromMinutes(5),
        };
        var limiter = new HostedAuthRateLimiter(fixture.Clock, options);
        var sessionStore = new HostedSessionStore(
            Path.Combine(fixture.DataDirectory, "hosted-rate-limit-sessions.db"),
            fixture.Clock);
        await sessionStore.InitializeAsync();

        var idp = new HostedInMemoryTestIdP(
            "https://idp.example/customer",
            "cronusflow-customer")
        {
            Now = fixture.Clock.UtcNow,
        };
        var config = HostedOidcTests.Config(
            IdentityPlanes.Customer,
            idp.Authority,
            idp.Issuer,
            idp.Audience);
        var customerAuth = new HostedCustomerAuthService(
            new OidcClient(idp, fixture.Clock),
            sessionStore,
            config,
            fixture.Clock,
            rateLimiter: limiter,
            auditSink: sink);

        for (var attempt = 0; attempt < options.MaxFailedAttempts; attempt++)
        {
            var authorize = await customerAuth.BeginSignInAsync("lockout-client");
            var failure = await Assert.ThrowsAsync<HostedIdentityException>(() =>
                customerAuth.CompleteSignInAsync(
                    "unused-code",
                    "wrong-state",
                    "https://app.example",
                    "lockout-client"));
            Assert.Equal(HostedIdentityErrorCodes.InvalidState, failure.Code);
            Assert.NotEmpty(authorize.State);
        }

        Assert.True(limiter.IsLocked(IdentityPlanes.Customer, "lockout-client"));
        var locked = await Assert.ThrowsAsync<HostedIdentityException>(() =>
            customerAuth.BeginSignInAsync("lockout-client"));
        Assert.Equal(HostedIdentityErrorCodes.RateLimited, locked.Code);
        Assert.Equal(429, locked.StatusCode);
        var audit = await fixture.Store.ListAuditEventsAsync(1000, CancellationToken.None);
        Assert.Contains(audit, item =>
            item.Action == "hosted.customer.sign_in"
            && item.Outcome == PlatformAuditOutcomes.Denied
            && item.Reason == HostedIdentityErrorCodes.RateLimited);

        fixture.Clock.Advance(options.LockoutDuration.Add(TimeSpan.FromSeconds(1)));
        Assert.False(limiter.IsLocked(IdentityPlanes.Customer, "lockout-client"));
        _ = await customerAuth.BeginSignInAsync("lockout-client");

        var resetAuthorize = await customerAuth.BeginSignInAsync("reset-client");
        _ = await Assert.ThrowsAsync<HostedIdentityException>(() =>
            customerAuth.CompleteSignInAsync(
                "unused-code",
                "wrong-state",
                "https://app.example",
                "reset-client"));
        Assert.Equal(1, limiter.FailureCount(IdentityPlanes.Customer, "reset-client"));
        var goodAuthorize = await customerAuth.BeginSignInAsync("reset-client");
        idp.Now = fixture.Clock.UtcNow;
        var goodCode = idp.AuthorizeCode(
            goodAuthorize.Nonce,
            goodAuthorize.CodeChallenge,
            new TestIdpUser
            {
                Subject = "customer-reset",
                Email = "reset@example.com",
                Mfa = true,
                AuthTime = fixture.Clock.UtcNow,
            });
        _ = await customerAuth.CompleteSignInAsync(
            goodCode,
            goodAuthorize.State,
            "https://app.example",
            "reset-client");
        Assert.Equal(0, limiter.FailureCount(IdentityPlanes.Customer, "reset-client"));
        Assert.NotEmpty(resetAuthorize.State);

        var floodLimiter = new HostedAuthRateLimiter(
            fixture.Clock,
            new HostedAuthProtectionOptions
            {
                MaxRequestsPerWindow = 2,
                RequestWindow = TimeSpan.FromMinutes(1),
            });
        var floodAuth = new HostedCustomerAuthService(
            new OidcClient(idp, fixture.Clock),
            sessionStore,
            config,
            fixture.Clock,
            rateLimiter: floodLimiter);
        _ = await floodAuth.BeginSignInAsync("flood-client");
        _ = await floodAuth.BeginSignInAsync("flood-client");
        var flood = await Assert.ThrowsAsync<HostedIdentityException>(() =>
            floodAuth.BeginSignInAsync("flood-client"));
        Assert.Equal(HostedIdentityErrorCodes.RateLimited, flood.Code);
        Assert.Equal(429, flood.StatusCode);

        var operatorIdp = new HostedInMemoryTestIdP(
            "https://idp.example/operators",
            "cronusflow-operators")
        {
            Now = fixture.Clock.UtcNow,
        };
        var operatorConfig = HostedOidcTests.Config(
            IdentityPlanes.Operator,
            operatorIdp.Authority,
            operatorIdp.Issuer,
            operatorIdp.Audience);
        var operatorLimiter = new HostedAuthRateLimiter(fixture.Clock, options);
        var operatorAuth = new HostedOperatorAuthService(
            new OidcClient(operatorIdp, fixture.Clock),
            sessionStore,
            operatorConfig,
            fixture.Store,
            fixture.Clock,
            new HostedMfaPolicy(fixture.Clock),
            rateLimiter: operatorLimiter);
        for (var attempt = 0; attempt < options.MaxFailedAttempts; attempt++)
        {
            _ = await operatorAuth.BeginSignInAsync("operator-lock-client");
            _ = await Assert.ThrowsAsync<HostedIdentityException>(() =>
                operatorAuth.CompleteSignInAsync(
                    "unused-code",
                    "wrong-state",
                    "https://app.example",
                    "operator-lock-client"));
        }

        Assert.True(operatorLimiter.IsLocked(IdentityPlanes.Operator, "operator-lock-client"));
        var operatorLocked = await Assert.ThrowsAsync<HostedIdentityException>(() =>
            operatorAuth.BeginSignInAsync("operator-lock-client"));
        Assert.Equal(HostedIdentityErrorCodes.RateLimited, operatorLocked.Code);
        Assert.Equal(429, operatorLocked.StatusCode);
        audit = await fixture.Store.ListAuditEventsAsync(1000, CancellationToken.None);
        Assert.Contains(audit, item =>
            item.Action == "platform_operator.sign_in"
            && item.Outcome == PlatformAuditOutcomes.Denied
            && item.Reason == HostedIdentityErrorCodes.RateLimited);

        var outageIdp = new HostedInMemoryTestIdP(
            "https://idp.example/customer",
            "cronusflow-customer")
        {
            Now = fixture.Clock.UtcNow,
            DiscoveryUnavailable = true,
        };
        var outageConfig = HostedOidcTests.Config(
            IdentityPlanes.Customer,
            outageIdp.Authority,
            outageIdp.Issuer,
            outageIdp.Audience);
        var outageLimiter = new HostedAuthRateLimiter(fixture.Clock, options);
        var outageAuth = new HostedCustomerAuthService(
            new OidcClient(outageIdp, fixture.Clock),
            sessionStore,
            outageConfig,
            fixture.Clock,
            rateLimiter: outageLimiter,
            auditSink: sink);
        for (var attempt = 0; attempt < options.MaxFailedAttempts + 1; attempt++)
        {
            var outage = await Assert.ThrowsAsync<HostedIdentityException>(() =>
                outageAuth.BeginSignInAsync("outage-client"));
            Assert.Equal(HostedIdentityErrorCodes.IdpUnavailable, outage.Code);
        }

        Assert.False(outageLimiter.IsLocked(IdentityPlanes.Customer, "outage-client"));
        Assert.Equal(0, outageLimiter.FailureCount(IdentityPlanes.Customer, "outage-client"));
    }

    [Fact]
    public async Task Oidc_discovery_jwks_token_outages_timeouts_and_stale_metadata_fail_closed()
    {
        var clock = new PlatformTestClock(Start);

        var discoveryDown = new HostedInMemoryTestIdP(
            "https://idp.example/customer",
            "cronusflow-customer")
        {
            Now = clock.UtcNow,
            DiscoveryUnavailable = true,
        };
        var discoveryConfig = HostedOidcTests.Config(
            IdentityPlanes.Customer,
            discoveryDown.Authority,
            discoveryDown.Issuer,
            discoveryDown.Audience);
        var discoveryError = await Assert.ThrowsAsync<HostedIdentityException>(() =>
            new OidcClient(discoveryDown, clock).BeginSignInAsync(discoveryConfig));
        Assert.Equal(HostedIdentityErrorCodes.IdpUnavailable, discoveryError.Code);
        Assert.Equal(503, discoveryError.StatusCode);

        var jwksDown = new HostedInMemoryTestIdP(
            "https://idp.example/customer",
            "cronusflow-customer")
        {
            Now = clock.UtcNow,
            JwksUnavailable = true,
        };
        var jwksConfig = HostedOidcTests.Config(
            IdentityPlanes.Customer,
            jwksDown.Authority,
            jwksDown.Issuer,
            jwksDown.Audience);
        var jwksClient = new OidcClient(jwksDown, clock);
        var jwksError = await Assert.ThrowsAsync<HostedIdentityException>(() =>
            jwksClient.BeginSignInAsync(jwksConfig));
        Assert.Equal(HostedIdentityErrorCodes.IdpUnavailable, jwksError.Code);
        Assert.Equal(503, jwksError.StatusCode);
        Assert.Equal(1, jwksDown.JwksCalls);


        var tokenDown = new HostedInMemoryTestIdP(
            "https://idp.example/customer",
            "cronusflow-customer")
        {
            Now = clock.UtcNow,
            TokenUnavailable = true,
        };
        var tokenConfig = HostedOidcTests.Config(
            IdentityPlanes.Customer,
            tokenDown.Authority,
            tokenDown.Issuer,
            tokenDown.Audience);
        var tokenClient = new OidcClient(tokenDown, clock);
        var tokenAuthorize = await tokenClient.BeginSignInAsync(tokenConfig);
        var tokenCode = tokenDown.AuthorizeCode(
            tokenAuthorize.Nonce,
            tokenAuthorize.CodeChallenge,
            new TestIdpUser { Subject = "token-subject", Email = "token@example.com" });
        var tokenError = await Assert.ThrowsAsync<HostedIdentityException>(() =>
            tokenClient.CompleteSignInAsync(
                tokenConfig,
                tokenCode,
                tokenAuthorize.State,
                "https://app.example"));
        Assert.Equal(HostedIdentityErrorCodes.IdpUnavailable, tokenError.Code);
        Assert.Equal(503, tokenError.StatusCode);

        tokenDown.TokenUnavailable = false;
        var recoveredAuthorize = await tokenClient.BeginSignInAsync(tokenConfig);
        var recoveredCode = tokenDown.AuthorizeCode(
            recoveredAuthorize.Nonce,
            recoveredAuthorize.CodeChallenge,
            new TestIdpUser { Subject = "token-subject", Email = "token@example.com" });
        var recovered = await tokenClient.CompleteSignInAsync(
            tokenConfig,
            recoveredCode,
            recoveredAuthorize.State,
            "https://app.example");
        Assert.Equal("token-subject", recovered.Subject);
        Assert.True(tokenDown.DiscoveryCalls >= 2);
        Assert.True(tokenDown.JwksCalls >= 2);

        var offline = new HostedInMemoryTestIdP(
            "https://idp.example/customer",
            "cronusflow-customer")
        {
            Now = clock.UtcNow,
            ThrowNetworkError = true,
        };
        var offlineConfig = HostedOidcTests.Config(
            IdentityPlanes.Customer,
            offline.Authority,
            offline.Issuer,
            offline.Audience);
        var offlineError = await Assert.ThrowsAsync<HostedIdentityException>(() =>
            new OidcClient(offline, clock).BeginSignInAsync(offlineConfig));
        Assert.Equal(HostedIdentityErrorCodes.IdpUnavailable, offlineError.Code);
        Assert.Equal(503, offlineError.StatusCode);

        var timeout = new HostedInMemoryTestIdP(
            "https://idp.example/customer",
            "cronusflow-customer")
        {
            Now = clock.UtcNow,
            ThrowTimeout = true,
        };
        var timeoutConfig = HostedOidcTests.Config(
            IdentityPlanes.Customer,
            timeout.Authority,
            timeout.Issuer,
            timeout.Audience);
        var timeoutError = await Assert.ThrowsAsync<HostedIdentityException>(() =>
            new OidcClient(timeout, clock).BeginSignInAsync(timeoutConfig));
        Assert.Equal(HostedIdentityErrorCodes.IdpUnavailable, timeoutError.Code);
        Assert.Equal(503, timeoutError.StatusCode);

        var staleIdp = new HostedInMemoryTestIdP(
            "https://idp.example/customer",
            "cronusflow-customer")
        {
            Now = clock.UtcNow,
        };
        var staleConfig = HostedOidcTests.Config(
            IdentityPlanes.Customer,
            staleIdp.Authority,
            staleIdp.Issuer,
            staleIdp.Audience);
        var staleClock = new PlatformTestClock(Start);
        var staleClient = new OidcClient(staleIdp, staleClock);
        var warmAuthorize = await staleClient.BeginSignInAsync(staleConfig);
        var warmCode = staleIdp.AuthorizeCode(
            warmAuthorize.Nonce,
            warmAuthorize.CodeChallenge,
            new TestIdpUser { Subject = "warm-subject", Email = "warm@example.com" });
        _ = await staleClient.CompleteSignInAsync(
            staleConfig,
            warmCode,
            warmAuthorize.State,
            "https://app.example");
        var discoveryCallsBeforeExpiry = staleIdp.DiscoveryCalls;
        staleClock.Advance(TimeSpan.FromMinutes(6));
        staleIdp.DiscoveryUnavailable = true;
        var staleError = await Assert.ThrowsAsync<HostedIdentityException>(() =>
            staleClient.BeginSignInAsync(staleConfig));
        Assert.Equal(HostedIdentityErrorCodes.IdpUnavailable, staleError.Code);
        Assert.Equal(503, staleError.StatusCode);
        Assert.Equal(discoveryCallsBeforeExpiry + 1, staleIdp.DiscoveryCalls);
    }

    [Fact]
    public async Task Membership_invitation_role_and_provisioning_events_include_tenant_and_outcome()
    {
        using var fixture = new PlatformTestFixture();
        await fixture.CreateAccountAsync();
        var sink = new PlatformHostedAuditSink(fixture.Store);
        var service = new HostedMembershipService(fixture.Plane.Accounts, fixture.Clock, sink);
        await fixture.Plane.Accounts.GrantRoleAsync(
            new GrantAccountRoleRequest(
                PlatformActor.System("hosted-test"),
                "acc_demo",
                "amem_owner",
                AccountRoles.AccountOwner),
            CancellationToken.None);

        var provisioned = await service.ProvisionFromClaimsAsync(
            Claims("subject-provisioned", "new@example.com"),
            "acc_demo",
            "org_demo",
            AccountRoles.AccountMember,
            cancellationToken: CancellationToken.None);
        Assert.True(provisioned.MemberCreated);
        Assert.True(provisioned.RoleCreated);
        Assert.True(provisioned.OrganizationLinked);

        var invited = await service.CreateInvitationAsync(
            new CreateHostedInvitationRequest
            {
                AccountId = "acc_demo",
                OrganizationId = "org_demo",
                Email = "invited@example.com",
                Role = AccountRoles.AccountMember,
                InvitedByMemberId = "amem_owner",
            },
            CancellationToken.None);
        Assert.True(invited.Created);
        var accepted = await service.AcceptInvitationAsync(
            invited.Token!,
            Claims("subject-invited", "invited@example.com"),
            CancellationToken.None);
        Assert.True(accepted.RoleCreated);

        var revoked = await service.CreateInvitationAsync(
            new CreateHostedInvitationRequest
            {
                AccountId = "acc_demo",
                OrganizationId = "org_demo",
                Email = "revoked@example.com",
                Role = AccountRoles.AccountMember,
                InvitedByMemberId = "amem_owner",
            },
            CancellationToken.None);
        _ = await service.RevokeInvitationAsync(
            revoked.Invitation.InvitationId,
            "amem_owner",
            CancellationToken.None);

        var audit = await fixture.Store.ListAuditEventsAsync(1000, CancellationToken.None);
        Assert.Contains(audit, item =>
            item.Action == "hosted.membership.provisioned"
            && item.TargetId == provisioned.MemberId
            && item.AccountId == "acc_demo"
            && item.OrganizationId == "org_demo"
            && item.Outcome == PlatformAuditOutcomes.Succeeded
            && item.MetadataJson?.Contains("\"roleCreated\":true", StringComparison.Ordinal) == true);
        Assert.Contains(audit, item =>
            item.Action == "account.role_granted"
            && item.AccountId == "acc_demo"
            && item.Outcome == PlatformAuditOutcomes.Succeeded);
        Assert.Contains(audit, item =>
            item.Action == "hosted.invitation.created"
            && item.TargetId == invited.Invitation.InvitationId
            && item.AccountId == "acc_demo"
            && item.OrganizationId == "org_demo"
            && item.Outcome == PlatformAuditOutcomes.Succeeded);
        Assert.Contains(audit, item =>
            item.Action == "hosted.invitation.accepted"
            && item.TargetId == invited.Invitation.InvitationId
            && item.AccountId == "acc_demo"
            && item.OrganizationId == "org_demo"
            && item.Outcome == PlatformAuditOutcomes.Succeeded);
        Assert.Contains(audit, item =>
            item.Action == "hosted.invitation.revoked"
            && item.TargetId == revoked.Invitation.InvitationId
            && item.AccountId == "acc_demo"
            && item.OrganizationId == "org_demo"
            && item.Outcome == PlatformAuditOutcomes.Succeeded);
    }

    [Fact]
    public async Task Cross_tenant_denials_are_audited_for_tenant_resolution_credentials_and_support()
    {
        using var fixture = new PlatformTestFixture();
        await fixture.CreateAccountAsync();
        var actor = PlatformTestFixture.PlatformOperator("op_owner");
        await fixture.Admin.TransitionAccountAsync(
            new AccountTransitionRequest("acc_demo", TenantLifecycleActions.ActivateAccount, actor),
            CancellationToken.None);
        await fixture.Admin.LinkOrganizationAsync(
            new LinkOrganizationRequest(
                actor,
                "acc_demo",
                "org_demo",
                AccountOrganizationRelationships.Primary),
            CancellationToken.None);
        var sink = new PlatformHostedAuditSink(fixture.Store);

        var tenant = new TenantResolutionService(
            fixture.Plane.Accounts,
            fixture.Clock,
            sink);
        var tenantError = await Assert.ThrowsAsync<HostedIdentityException>(() =>
            tenant.ResolveAsync(
                new TenantResolutionRequest
                {
                    AccountId = "acc_demo",
                    OrganizationId = "org_demo",
                    PrincipalId = "user_other",
                },
                CancellationToken.None));
        Assert.Equal(HostedIdentityErrorCodes.TenantForbidden, tenantError.Code);

        var credentialService = new HostedCredentialService(
            new HostedAuthorizationService(),
            fixture.Clock,
            sink);
        var owner = new HostedPrincipal
        {
            PrincipalId = "user_owner",
            PrincipalType = HostedPrincipalTypes.CustomerUser,
            AccountId = "acc_demo",
            OrganizationId = "org_demo",
            AccountRoles = [HostedAccountRoleNames.AccountOwner],
            OrganizationRoles = ["owner"],
        };
        var issued = await credentialService.CreateAsync(
            new HostedCredentialCreateRequest
            {
                Kind = HostedCredentialKinds.ServiceIdentity,
                AccountId = "acc_demo",
                OrganizationId = "org_demo",
                Name = "Acceptance credential",
                Scopes = ["read"],
            },
            owner);
        var credentialError = await Assert.ThrowsAsync<HostedIdentityException>(() =>
            credentialService.ValidateForRouteAsync(
                issued.Token,
                HostedRouteKinds.OrganizationData,
                "acc_other",
                "org_demo",
                "project.read",
                CancellationToken.None));
        Assert.Equal(HostedIdentityErrorCodes.CrossTenantDenied, credentialError.Code);

        var wrongAdmin = owner with
        {
            AccountId = "acc_other",
            OrganizationId = "org_other",
        };
        var adminError = await Assert.ThrowsAsync<HostedIdentityException>(() =>
            credentialService.CreateAsync(
                new HostedCredentialCreateRequest
                {
                    Kind = HostedCredentialKinds.ServiceIdentity,
                    AccountId = "acc_demo",
                    OrganizationId = "org_demo",
                    Name = "Cross tenant admin",
                    Scopes = ["read"],
                },
                wrongAdmin));
        Assert.Equal(HostedIdentityErrorCodes.CrossTenantDenied, adminError.Code);

        await fixture.Admin.BootstrapOperatorAsync(
            new BootstrapOperatorRequest(
                "op_admin",
                "https://idp.example/operators",
                "admin-subject",
                "Admin Operator",
                "admin@example.com",
                "op_owner"),
            CancellationToken.None);
        _ = await fixture.Plane.Support.RequestAsync(
            new RequestSupportAccessRequest(
                actor,
                "sup_1",
                "acc_demo",
                "org_demo",
                SupportAccessScopes.OrganizationRead,
                "Acceptance support check"),
            CancellationToken.None);
        _ = await fixture.Plane.Support.ApproveAsync(
            new SupportAccessActionRequest(
                PlatformTestFixture.PlatformOperator("op_admin"),
                "sup_1",
                "Approved for acceptance test"),
            CancellationToken.None);
        _ = await fixture.Plane.Support.ActivateAsync(
            new ActivateSupportAccessRequest(
                PlatformActor.System("support-runner"),
                "sup_1",
                fixture.Clock.UtcNow.AddHours(2)),
            CancellationToken.None);
        var support = new HostedSupportSessionService(fixture.Store, fixture.Store, fixture.Clock);
        var issuedSupport = await support.IssueAsync("op_owner", "sup_1");
        var supportError = await Assert.ThrowsAsync<HostedIdentityException>(() =>
            support.ValidateForOrganizationAsync(
                issuedSupport.Token,
                "acc_other",
                "org_other",
                CancellationToken.None));
        Assert.Equal(HostedIdentityErrorCodes.CrossTenantDenied, supportError.Code);

        var audit = await fixture.Store.ListAuditEventsAsync(1000, CancellationToken.None);
        Assert.Contains(audit, item =>
            item.Action == "hosted.tenant.resolve"
            && item.AccountId == "acc_demo"
            && item.OrganizationId == "org_demo"
            && item.Outcome == PlatformAuditOutcomes.Denied
            && item.Reason == HostedIdentityErrorCodes.TenantForbidden);
        Assert.Contains(audit, item =>
            item.Action == "hosted.credential.access"
            && item.AccountId == "acc_demo"
            && item.OrganizationId == "org_demo"
            && item.Outcome == PlatformAuditOutcomes.Denied
            && item.Reason == HostedIdentityErrorCodes.CrossTenantDenied);
        Assert.Contains(audit, item =>
            item.Action == "hosted.credential.access"
            && item.TargetId == "credential_create"
            && item.AccountId == "acc_demo"
            && item.OrganizationId == "org_demo"
            && item.Outcome == PlatformAuditOutcomes.Denied
            && item.Reason == HostedIdentityErrorCodes.CrossTenantDenied);
        Assert.Contains(audit, item =>
            item.Action == "support_session.access"
            && item.AccountId == "acc_demo"
            && item.OrganizationId == "org_demo"
            && item.Outcome == PlatformAuditOutcomes.Denied
            && item.Reason == HostedIdentityErrorCodes.CrossTenantDenied);
    }

    [Fact]
    public async Task Authorization_matrix_tenant_resolution_and_credential_lifecycle_boundaries()
    {
        using var fixture = new PlatformTestFixture();
        await fixture.CreateAccountAsync();
        var actor = PlatformTestFixture.PlatformOperator("op_owner");
        await fixture.Admin.TransitionAccountAsync(
            new AccountTransitionRequest("acc_demo", TenantLifecycleActions.ActivateAccount, actor),
            CancellationToken.None);
        await fixture.Admin.LinkOrganizationAsync(
            new LinkOrganizationRequest(
                actor,
                "acc_demo",
                "org_demo",
                AccountOrganizationRelationships.Primary),
            CancellationToken.None);
        var authorization = new HostedAuthorizationService();
        var customerOwner = new HostedPrincipal
        {
            PrincipalId = "user_owner",
            PrincipalType = HostedPrincipalTypes.CustomerUser,
            AccountId = "acc_demo",
            OrganizationId = "org_demo",
            AccountRoles = [HostedAccountRoleNames.AccountOwner],
            OrganizationRoles = ["owner"],
        };
        Assert.True(authorization.Authorize(
            customerOwner,
            HostedRouteKinds.OrganizationData,
            "acc_demo",
            "org_demo",
            "project.read").Allowed);
        Assert.False(authorization.Authorize(
            customerOwner with { OrganizationRoles = [] },
            HostedRouteKinds.OrganizationData,
            "acc_demo",
            "org_demo",
            "project.read").Allowed);
        var platformOperator = new HostedPrincipal
        {
            PrincipalId = "op_owner",
            PrincipalType = HostedPrincipalTypes.PlatformOperator,
            PlatformRoles = [PlatformRoles.PlatformOwner],
        };
        Assert.True(authorization.Authorize(
            platformOperator,
            HostedRouteKinds.PlatformControlPlane).Allowed);
        Assert.False(authorization.Authorize(
            platformOperator,
            HostedRouteKinds.OrganizationData,
            "acc_demo",
            "org_demo",
            "project.read").Allowed);

        var tenant = new TenantResolutionService(fixture.Plane.Accounts, fixture.Clock);
        var context = await tenant.ResolveAsync(
            new TenantResolutionRequest
            {
                AccountId = "acc_demo",
                OrganizationId = "org_demo",
                PrincipalId = "user_owner",
                AccountMemberId = "amem_owner",
            },
            CancellationToken.None);
        Assert.Equal("acc_demo", context.AccountId);
        Assert.Equal("org_demo", context.OrganizationId);

        var credentials = new HostedCredentialService(authorization, fixture.Clock);
        var issued = await credentials.CreateAsync(
            new HostedCredentialCreateRequest
            {
                Kind = HostedCredentialKinds.ServiceIdentity,
                AccountId = "acc_demo",
                OrganizationId = "org_demo",
                Name = "Lifecycle credential",
                Scopes = ["read", "run"],
            },
            customerOwner);
        var validated = await credentials.ValidateForRouteAsync(
            issued.Token,
            HostedRouteKinds.OrganizationData,
            "acc_demo",
            "org_demo",
            "project.read");
        Assert.Equal(issued.Record.CredentialId, validated.Credential.CredentialId);
        var controlPlane = await Assert.ThrowsAsync<HostedIdentityException>(() =>
            credentials.ValidateForRouteAsync(issued.Token, HostedRouteKinds.PlatformControlPlane));
        Assert.Equal(HostedIdentityErrorCodes.ControlPlaneForbidden, controlPlane.Code);
        var rotated = await credentials.RotateAsync(issued.Record.CredentialId, customerOwner);
        var revoked = await credentials.RevokeAsync(issued.Record.CredentialId, customerOwner);
        Assert.Equal(HostedCredentialStatuses.Revoked, revoked.Status);
        var revokedError = await Assert.ThrowsAsync<HostedIdentityException>(() =>
            credentials.ValidateAsync(rotated.Token));
        Assert.Equal(HostedIdentityErrorCodes.CredentialRevoked, revokedError.Code);
    }

    [Fact]
    public async Task HttpClientOidcTransport_maps_request_timeout_to_timeout_exception()
    {
        using var client = new HttpClient(new DelayedHandler());
        var transport = new HttpClientOidcTransport(client, TimeSpan.FromMilliseconds(50));
        var error = await Assert.ThrowsAsync<TimeoutException>(() =>
            transport.SendAsync(HttpMethod.Get, new Uri("https://idp.example/slow")));
        Assert.Contains("timed out", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Self_hosted_auth_protection_is_optional_and_does_not_introduce_an_idp_requirement()
    {
        var options = new HostedAuthProtectionOptions();
        options.Validate();
        var clock = new PlatformTestClock(Start);
        var limiter = new HostedAuthRateLimiter(clock);
        limiter.EnsureAllowed("self_hosted", "owner");
        var customerAuth = typeof(HostedCustomerAuthService).GetConstructors()
            .Single(constructor => constructor.GetParameters().Length >= 6);
        var auditSinkParameter = customerAuth.GetParameters()
            .Single(parameter => parameter.ParameterType == typeof(IHostedAuditSink));
        Assert.True(auditSinkParameter.IsOptional);
        Assert.Null(auditSinkParameter.DefaultValue);
    }

    private static HostedUserClaims Claims(string subject, string email) =>
        new("https://idp.example/customers", subject, email, EmailVerified: true, DisplayName: "Hosted User");

    private sealed class DelayedHandler : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
            return new HttpResponseMessage(System.Net.HttpStatusCode.OK);
        }
    }
}
