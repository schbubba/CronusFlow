using CronusFlow.Identity;

namespace CronusFlow.Tests;

public sealed class HostedCredentialTests
{
    private static HostedPrincipal OwnerActor(
        string accountId = "acc_demo",
        string organizationId = "org_demo") => new()
        {
            PrincipalId = "user_owner",
            PrincipalType = HostedPrincipalTypes.CustomerUser,
            AccountId = accountId,
            OrganizationId = organizationId,
            AccountRoles = [HostedAccountRoleNames.AccountOwner],
            OrganizationRoles = ["owner"],
        };

    private static HostedCredentialService CreateService(PlatformTestClock clock) =>
        new(new CredentialTestAuthorization(), clock);

    [Fact]
    public async Task Service_identity_token_is_org_bound_and_supports_rotation_and_revocation()
    {
        var clock = new PlatformTestClock(new DateTimeOffset(2027, 1, 2, 0, 0, 0, TimeSpan.Zero));
        var service = CreateService(clock);
        var actor = OwnerActor();
        var issued = await service.CreateAsync(
            new HostedCredentialCreateRequest
            {
                Kind = HostedCredentialKinds.ServiceIdentity,
                AccountId = "acc_demo",
                OrganizationId = "org_demo",
                Name = "Reporting sync",
                Scopes = ["read", "run"],
                ServiceIdentityId = "svc_reporting",
                ExpiresAt = clock.UtcNow.AddDays(10),
            },
            actor);
        Assert.StartsWith("cf_svc_", issued.Token);
        Assert.Equal(HostedCredentialStatuses.Active, issued.Record.Status);
        Assert.Equal("org_demo", issued.Record.OrganizationId);
        Assert.NotEqual(issued.Token, issued.Record.CredentialId);

        var validated = await service.ValidateAsync(issued.Token);
        Assert.Equal(issued.Record.CredentialId, validated.CredentialId);

        var rotated = await service.RotateAsync(issued.Record.CredentialId, actor);
        Assert.Equal(1, rotated.Record.RotationCount);
        Assert.NotNull(rotated.Record.RotatedAt);
        Assert.True(rotated.Record.ExpiresAt > clock.UtcNow);

        var oldToken = await Assert.ThrowsAsync<HostedIdentityException>(() =>
            service.ValidateAsync(issued.Token));
        Assert.Equal(HostedIdentityErrorCodes.CredentialInvalid, oldToken.Code);
        Assert.Equal(401, oldToken.StatusCode);

        var current = await service.ValidateAsync(rotated.Token);
        Assert.Equal(issued.Record.CredentialId, current.CredentialId);

        var revoked = await service.RevokeAsync(issued.Record.CredentialId, actor);
        Assert.Equal(HostedCredentialStatuses.Revoked, revoked.Status);
        Assert.NotNull(revoked.RevokedAt);

        var afterRevoke = await Assert.ThrowsAsync<HostedIdentityException>(() =>
            service.ValidateAsync(rotated.Token));
        Assert.Equal(HostedIdentityErrorCodes.CredentialRevoked, afterRevoke.Code);

        var rotateRevoked = await Assert.ThrowsAsync<HostedIdentityException>(() =>
            service.RotateAsync(issued.Record.CredentialId, actor));
        Assert.Equal(HostedIdentityErrorCodes.CredentialRevoked, rotateRevoked.Code);
    }

    [Fact]
    public async Task Token_expiry_is_enforced()
    {
        var clock = new PlatformTestClock(new DateTimeOffset(2027, 1, 2, 0, 0, 0, TimeSpan.Zero));
        var service = CreateService(clock);
        var issued = await service.CreateAsync(
            new HostedCredentialCreateRequest
            {
                Kind = HostedCredentialKinds.ApiToken,
                AccountId = "acc_demo",
                OrganizationId = "org_demo",
                Name = "Short lived API token",
                Scopes = ["read"],
                ExpiresAt = clock.UtcNow.AddMinutes(10),
            },
            OwnerActor());
        Assert.NotNull(await service.ValidateAsync(issued.Token));

        clock.Advance(TimeSpan.FromMinutes(11));
        var expired = await Assert.ThrowsAsync<HostedIdentityException>(() =>
            service.ValidateAsync(issued.Token));
        Assert.Equal(HostedIdentityErrorCodes.CredentialExpired, expired.Code);
        Assert.Equal(401, expired.StatusCode);

        var expiredRoute = await Assert.ThrowsAsync<HostedIdentityException>(() =>
            service.ValidateForRouteAsync(
                issued.Token,
                HostedRouteKinds.OrganizationData,
                "acc_demo",
                "org_demo",
                "project.read"));
        Assert.Equal(HostedIdentityErrorCodes.CredentialExpired, expiredRoute.Code);

        var pastExpiry = await Assert.ThrowsAsync<HostedIdentityException>(() =>
            service.CreateAsync(
                new HostedCredentialCreateRequest
                {
                    Kind = HostedCredentialKinds.ApiToken,
                    AccountId = "acc_demo",
                    OrganizationId = "org_demo",
                    Name = "Invalid expiry",
                    Scopes = ["read"],
                    ExpiresAt = clock.UtcNow,
                },
                OwnerActor()));
        Assert.Equal(HostedIdentityErrorCodes.InvalidConfiguration, pastExpiry.Code);
    }

    [Fact]
    public async Task Cross_tenant_control_plane_and_non_customer_actors_are_denied()
    {
        var clock = new PlatformTestClock(new DateTimeOffset(2027, 1, 2, 0, 0, 0, TimeSpan.Zero));
        var service = CreateService(clock);
        var issued = await service.CreateAsync(
            new HostedCredentialCreateRequest
            {
                Kind = HostedCredentialKinds.ServiceIdentity,
                AccountId = "acc_demo",
                OrganizationId = "org_demo",
                Name = "Org scoped",
                Scopes = ["read"],
            },
            OwnerActor());

        var crossOrg = await Assert.ThrowsAsync<HostedIdentityException>(() =>
            service.ValidateForRouteAsync(
                issued.Token,
                HostedRouteKinds.OrganizationData,
                "acc_demo",
                "org_other",
                "project.read"));
        Assert.Equal(HostedIdentityErrorCodes.CrossTenantDenied, crossOrg.Code);

        var crossAccount = await Assert.ThrowsAsync<HostedIdentityException>(() =>
            service.ValidateForRouteAsync(
                issued.Token,
                HostedRouteKinds.OrganizationData,
                "acc_other",
                "org_demo",
                "project.read"));
        Assert.Equal(HostedIdentityErrorCodes.CrossTenantDenied, crossAccount.Code);

        var controlPlane = await Assert.ThrowsAsync<HostedIdentityException>(() =>
            service.ValidateForRouteAsync(
                issued.Token,
                HostedRouteKinds.PlatformControlPlane));
        Assert.Equal(HostedIdentityErrorCodes.ControlPlaneForbidden, controlPlane.Code);

        var platformActor = OwnerActor() with
        {
            PrincipalType = HostedPrincipalTypes.PlatformOperator,
            PlatformRoles = ["platform_owner"],
            OrganizationRoles = [],
        };
        var platformCreate = await Assert.ThrowsAsync<HostedIdentityException>(() =>
            service.CreateAsync(
                new HostedCredentialCreateRequest
                {
                    Kind = HostedCredentialKinds.ServiceIdentity,
                    AccountId = "acc_demo",
                    OrganizationId = "org_demo",
                    Name = "Platform created",
                    Scopes = ["read"],
                },
                platformActor));
        Assert.Equal(HostedIdentityErrorCodes.ControlPlaneForbidden, platformCreate.Code);

        var accountOnlyActor = OwnerActor() with
        {
            OrganizationRoles = [],
            AccountRoles = [HostedAccountRoleNames.AccountOwner],
        };
        var accountOnlyCreate = await Assert.ThrowsAsync<HostedIdentityException>(() =>
            service.CreateAsync(
                new HostedCredentialCreateRequest
                {
                    Kind = HostedCredentialKinds.ServiceIdentity,
                    AccountId = "acc_demo",
                    OrganizationId = "org_demo",
                    Name = "Account role only",
                    Scopes = ["read"],
                },
                accountOnlyActor));
        Assert.Equal(403, accountOnlyCreate.StatusCode);

        var mismatchActor = OwnerActor(organizationId: "org_other");
        var mismatchCreate = await Assert.ThrowsAsync<HostedIdentityException>(() =>
            service.CreateAsync(
                new HostedCredentialCreateRequest
                {
                    Kind = HostedCredentialKinds.ServiceIdentity,
                    AccountId = "acc_demo",
                    OrganizationId = "org_demo",
                    Name = "Mismatch",
                    Scopes = ["read"],
                },
                mismatchActor));
        Assert.Equal(HostedIdentityErrorCodes.CrossTenantDenied, mismatchCreate.Code);
    }

    [Fact]
    public async Task Agent_tokens_have_fixed_scopes_and_cannot_approve()
    {
        var clock = new PlatformTestClock(new DateTimeOffset(2027, 1, 2, 0, 0, 0, TimeSpan.Zero));
        var service = CreateService(clock);
        var actor = OwnerActor();
        var issued = await service.CreateAsync(
            new HostedCredentialCreateRequest
            {
                Kind = HostedCredentialKinds.Agent,
                AccountId = "acc_demo",
                OrganizationId = "org_demo",
                Name = "Worker agent",
                AgentId = "agent_worker",
            },
            actor);
        Assert.Equal(new[] { "read", "agent" }, issued.Record.Scopes);
        Assert.StartsWith("cf_agt_", issued.Token);

        var requestedApprove = await Assert.ThrowsAsync<HostedIdentityException>(() =>
            service.CreateAsync(
                new HostedCredentialCreateRequest
                {
                    Kind = HostedCredentialKinds.Agent,
                    AccountId = "acc_demo",
                    OrganizationId = "org_demo",
                    Name = "Bad agent",
                    Scopes = ["approve"],
                },
                actor));
        Assert.Equal(HostedIdentityErrorCodes.ApprovalDenied, requestedApprove.Code);

        var requestedExtra = await Assert.ThrowsAsync<HostedIdentityException>(() =>
            service.CreateAsync(
                new HostedCredentialCreateRequest
                {
                    Kind = HostedCredentialKinds.Agent,
                    AccountId = "acc_demo",
                    OrganizationId = "org_demo",
                    Name = "Extra agent scope",
                    Scopes = ["run"],
                },
                actor));
        Assert.Equal(HostedIdentityErrorCodes.InvalidConfiguration, requestedExtra.Code);

        var allowedRead = await service.ValidateForRouteAsync(
            issued.Token,
            HostedRouteKinds.OrganizationData,
            "acc_demo",
            "org_demo",
            "project.read");
        Assert.Equal(HostedPrincipalTypes.Agent, allowedRead.Principal.PrincipalType);

        var approvalRoute = await Assert.ThrowsAsync<HostedIdentityException>(() =>
            service.ValidateForRouteAsync(
                issued.Token,
                HostedRouteKinds.OrganizationData,
                "acc_demo",
                "org_demo",
                "approval.review"));
        Assert.Equal(HostedIdentityErrorCodes.ApprovalDenied, approvalRoute.Code);

        var approval = await Assert.ThrowsAsync<HostedIdentityException>(() =>
            service.AuthorizeApprovalAsync(issued.Token, "acc_demo", "org_demo"));
        Assert.Equal(HostedIdentityErrorCodes.ApprovalDenied, approval.Code);

        var tokenManagement = await Assert.ThrowsAsync<HostedIdentityException>(() =>
            service.ValidateForRouteAsync(
                issued.Token,
                HostedRouteKinds.TokenManagement,
                "acc_demo",
                "org_demo"));
        Assert.Equal(403, tokenManagement.StatusCode);
    }

    [Fact]
    public async Task Api_token_scopes_narrow_permissions()
    {
        var clock = new PlatformTestClock(new DateTimeOffset(2027, 1, 2, 0, 0, 0, TimeSpan.Zero));
        var service = CreateService(clock);
        var actor = OwnerActor();
        var readOnly = await service.CreateAsync(
            new HostedCredentialCreateRequest
            {
                Kind = HostedCredentialKinds.ApiToken,
                AccountId = "acc_demo",
                OrganizationId = "org_demo",
                Name = "Read API token",
                Scopes = ["read"],
            },
            actor);
        Assert.StartsWith("cf_api_", readOnly.Token);

        var read = await service.ValidateForRouteAsync(
            readOnly.Token,
            HostedRouteKinds.OrganizationData,
            "acc_demo",
            "org_demo",
            "project.read");
        Assert.Equal(HostedPrincipalTypes.ApiToken, read.Principal.PrincipalType);

        var deniedApproval = await Assert.ThrowsAsync<HostedIdentityException>(() =>
            service.ValidateForRouteAsync(
                readOnly.Token,
                HostedRouteKinds.OrganizationData,
                "acc_demo",
                "org_demo",
                "approval.review"));
        Assert.Equal(HostedIdentityErrorCodes.ApprovalDenied, deniedApproval.Code);

        var approvalToken = await service.CreateAsync(
            new HostedCredentialCreateRequest
            {
                Kind = HostedCredentialKinds.ApiToken,
                AccountId = "acc_demo",
                OrganizationId = "org_demo",
                Name = "Approval API token",
                Scopes = ["read", "approve"],
            },
            actor);
        await service.AuthorizeApprovalAsync(approvalToken.Token, "acc_demo", "org_demo");

        var unknownScope = await Assert.ThrowsAsync<HostedIdentityException>(() =>
            service.CreateAsync(
                new HostedCredentialCreateRequest
                {
                    Kind = HostedCredentialKinds.ApiToken,
                    AccountId = "acc_demo",
                    OrganizationId = "org_demo",
                    Name = "Unknown scope",
                    Scopes = ["unbounded"],
                },
                actor));
        Assert.Equal(HostedIdentityErrorCodes.InvalidConfiguration, unknownScope.Code);
    }
}

internal sealed class CredentialTestAuthorization : IHostedAuthorizationService
{
    public HostedAuthorizationDecision Authorize(
        HostedPrincipal principal,
        string routeKind,
        string? targetAccountId = null,
        string? targetOrganizationId = null,
        string? requiredPermission = null)
    {
        if (routeKind == HostedRouteKinds.PlatformControlPlane)
        {
            return HostedAuthorizationDecision.Deny(
                HostedIdentityErrorCodes.ControlPlaneForbidden,
                "The control plane is closed to hosted organization credentials.");
        }

        if (principal.PrincipalType == HostedPrincipalTypes.CustomerUser)
        {
            if (!MatchesTenant(principal, targetAccountId, targetOrganizationId))
            {
                return HostedAuthorizationDecision.Deny(
                    HostedIdentityErrorCodes.CrossTenantDenied,
                    "The principal and target tenant do not match.");
            }

            var isOrganizationAdmin = principal.OrganizationRoles.Contains("owner", StringComparer.Ordinal)
                || principal.OrganizationRoles.Contains("administrator", StringComparer.Ordinal);
            if (routeKind == HostedRouteKinds.TokenManagement)
            {
                return isOrganizationAdmin
                    ? HostedAuthorizationDecision.Allow()
                    : HostedAuthorizationDecision.Deny(
                        HostedIdentityErrorCodes.ControlPlaneForbidden,
                        "Only an organization owner or administrator can manage credentials.");
            }

            if (routeKind == HostedRouteKinds.OrganizationData)
            {
                if (string.IsNullOrWhiteSpace(requiredPermission) || isOrganizationAdmin)
                {
                    return HostedAuthorizationDecision.Allow();
                }

                return HostedCredentialScopes.AllowsPermission(
                    principal.Permissions.Concat(principal.Scopes),
                    requiredPermission)
                    ? HostedAuthorizationDecision.Allow()
                    : HostedAuthorizationDecision.Deny(
                        HostedIdentityErrorCodes.ApprovalDenied,
                        "The organization role does not allow this permission.");
            }

            return HostedAuthorizationDecision.Deny(
                HostedIdentityErrorCodes.ControlPlaneForbidden,
                "The organization user cannot use this route.");
        }

        if (principal.PrincipalType is HostedPrincipalTypes.ServiceIdentity
            or HostedPrincipalTypes.ApiToken
            or HostedPrincipalTypes.Agent)
        {
            if (!MatchesTenant(principal, targetAccountId, targetOrganizationId))
            {
                return HostedAuthorizationDecision.Deny(
                    HostedIdentityErrorCodes.CrossTenantDenied,
                    "The credential is bound to another tenant.");
            }

            if (routeKind != HostedRouteKinds.OrganizationData)
            {
                return HostedAuthorizationDecision.Deny(
                    HostedIdentityErrorCodes.ControlPlaneForbidden,
                    "Service and agent credentials cannot use this route.");
            }

            if (principal.PrincipalType == HostedPrincipalTypes.Agent
                && string.Equals(requiredPermission, "approval.review", StringComparison.Ordinal))
            {
                return HostedAuthorizationDecision.Deny(
                    HostedIdentityErrorCodes.ApprovalDenied,
                    "Agents cannot approve.");
            }

            if (string.IsNullOrWhiteSpace(requiredPermission))
            {
                return HostedAuthorizationDecision.Allow();
            }

            return HostedCredentialScopes.AllowsPermission(principal.Scopes, requiredPermission)
                ? HostedAuthorizationDecision.Allow()
                : HostedAuthorizationDecision.Deny(
                    HostedIdentityErrorCodes.ControlPlaneForbidden,
                    "The credential scope does not allow this permission.");
        }

        return HostedAuthorizationDecision.Deny(
            HostedIdentityErrorCodes.ControlPlaneForbidden,
            "Unknown hosted principal type.");
    }

    public void Require(
        HostedPrincipal principal,
        string routeKind,
        string? targetAccountId = null,
        string? targetOrganizationId = null,
        string? requiredPermission = null)
    {
        var decision = Authorize(
            principal,
            routeKind,
            targetAccountId,
            targetOrganizationId,
            requiredPermission);
        if (!decision.Allowed)
        {
            throw new HostedIdentityException(
                decision.ErrorCode ?? HostedIdentityErrorCodes.ControlPlaneForbidden,
                403,
                decision.Reason ?? "Hosted authorization denied.");
        }
    }

    private static bool MatchesTenant(
        HostedPrincipal principal,
        string? accountId,
        string? organizationId) =>
        (accountId is null || string.Equals(principal.AccountId, accountId, StringComparison.Ordinal))
        && (organizationId is null
            || string.Equals(principal.OrganizationId, organizationId, StringComparison.Ordinal));
}
