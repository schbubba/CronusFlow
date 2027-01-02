using CronusFlow.App.Security;
using CronusFlow.Identity;
using CronusFlow.Platform;

namespace CronusFlow.Tests;

public sealed class HostedAuthorizationTests
{
    private readonly HostedAuthorizationService _service = new();

    [Fact]
    public void Unknown_routes_principals_and_permissions_are_denied_by_default()
    {
        var customer = Customer(orgRoles: ["owner"]);
        AssertDenied(
            _service.Authorize(customer, "unknown_route"),
            HostedIdentityErrorCodes.TenantForbidden);
        AssertDenied(
            _service.Authorize(customer, HostedRouteKinds.OrganizationData, "acc_demo", "org_main", "unknown.permission"),
            HostedIdentityErrorCodes.TenantForbidden);
        AssertDenied(
            _service.Authorize(
                new HostedPrincipal
                {
                    PrincipalId = "user_unknown",
                    PrincipalType = "unknown_principal",
                    AccountId = "acc_demo",
                    OrganizationId = "org_main",
                },
                HostedRouteKinds.OrganizationData),
            HostedIdentityErrorCodes.TenantForbidden);
    }

    [Fact]
    public void Platform_operator_uses_only_valid_phase_one_platform_roles_on_control_plane()
    {
        foreach (var role in new[] { PlatformRoles.PlatformOwner, PlatformRoles.PlatformAdmin })
        {
            var decision = _service.Authorize(Operator(role), HostedRouteKinds.PlatformControlPlane);
            Assert.True(decision.Allowed, $"Platform role {role} should authorize the control plane.");
        }

        foreach (var role in new[]
                 {
                     PlatformRoles.PlatformSupport,
                     PlatformRoles.PlatformBilling,
                     PlatformRoles.PlatformReadonly,
                 })
        {
            AssertDenied(
                _service.Authorize(Operator(role), HostedRouteKinds.PlatformControlPlane),
                HostedIdentityErrorCodes.TenantForbidden);
            Assert.True(
                _service.Authorize(Operator(role), HostedRouteKinds.PlatformControlPlane, requiredPermission: "organization.read").Allowed,
                $"Platform role {role} should allow read permissions.");
            AssertDenied(
                _service.Authorize(Operator(role), HostedRouteKinds.PlatformControlPlane, requiredPermission: "organization.update"),
                HostedIdentityErrorCodes.TenantForbidden);
        }

        Assert.True(
            _service.Authorize(Operator(PlatformRoles.PlatformReadonly), HostedRouteKinds.PlatformControlPlane, requiredPermission: "audit.read").Allowed);
        AssertDenied(
            _service.Authorize(Operator(PlatformRoles.PlatformAdmin), HostedRouteKinds.PlatformControlPlane, requiredPermission: "auth.manage"),
            HostedIdentityErrorCodes.TenantForbidden);
        AssertDenied(
            _service.Authorize(Operator(), HostedRouteKinds.PlatformControlPlane),
            HostedIdentityErrorCodes.ControlPlaneForbidden);
        AssertDenied(
            _service.Authorize(Operator(AccountRoles.AccountOwner), HostedRouteKinds.PlatformControlPlane),
            HostedIdentityErrorCodes.ControlPlaneForbidden);
        AssertDenied(
            _service.Authorize(Operator(PlatformRoles.PlatformReadonly), HostedRouteKinds.PlatformControlPlane, requiredPermission: "organization.remove"),
            HostedIdentityErrorCodes.TenantForbidden);
        AssertDenied(
            _service.Authorize(Customer(orgRoles: ["owner"]), HostedRouteKinds.PlatformControlPlane),
            HostedIdentityErrorCodes.ControlPlaneForbidden);
    }

    [Fact]
    public void Platform_roles_and_account_roles_never_grant_organization_data()
    {
        var operatorWithRoles = new HostedPrincipal
        {
            PrincipalId = "op_1",
            PrincipalType = HostedPrincipalTypes.PlatformOperator,
            AccountId = "acc_demo",
            OrganizationId = "org_main",
            PlatformRoles = [PlatformRoles.PlatformOwner],
            AccountRoles = [AccountRoles.AccountOwner],
            OrganizationRoles = ["owner"],
        };
        AssertDenied(
            _service.Authorize(
                operatorWithRoles,
                HostedRouteKinds.OrganizationData,
                "acc_demo",
                "org_main",
                "organization.read"),
            HostedIdentityErrorCodes.CrossTenantDenied);

        var accountOnly = Customer(accountRoles: [AccountRoles.AccountOwner]);
        AssertDenied(
            _service.Authorize(
                accountOnly,
                HostedRouteKinds.OrganizationData,
                "acc_demo",
                "org_main",
                "organization.read"),
            HostedIdentityErrorCodes.TenantForbidden);
    }

    [Fact]
    public void Customer_organization_roles_and_cross_tenant_checks_work()
    {
        var viewer = Customer(orgRoles: ["viewer"]);
        Assert.True(
            _service.Authorize(
                viewer,
                HostedRouteKinds.OrganizationData,
                "acc_demo",
                "org_main",
                "organization.read").Allowed);
        AssertDenied(
            _service.Authorize(
                viewer,
                HostedRouteKinds.OrganizationData,
                "acc_demo",
                "org_main",
                "organization.update"),
            HostedIdentityErrorCodes.TenantForbidden);
        AssertDenied(
            _service.Authorize(
                viewer,
                HostedRouteKinds.OrganizationData,
                "acc_other",
                "org_main",
                "organization.read"),
            HostedIdentityErrorCodes.CrossTenantDenied);
        AssertDenied(
            _service.Authorize(
                viewer,
                HostedRouteKinds.OrganizationData,
                "acc_demo",
                "org_other",
                "organization.read"),
            HostedIdentityErrorCodes.CrossTenantDenied);
        AssertDenied(
            _service.Authorize(
                Customer(orgRoles: []),
                HostedRouteKinds.OrganizationData,
                "acc_demo",
                "org_main",
                "organization.read"),
            HostedIdentityErrorCodes.TenantForbidden);
        AssertDenied(
            _service.Authorize(
                Customer(orgRoles: ["owner"], accountId: null),
                HostedRouteKinds.OrganizationData,
                "acc_demo",
                "org_main",
                "organization.read"),
            HostedIdentityErrorCodes.TenantForbidden);
    }

    [Fact]
    public void Hosted_role_matrix_matches_existing_five_role_catalog_for_all_permissions()
    {
        foreach (var role in RbacRoles.All)
        {
            var expectedPermissions = RbacCatalog.PermissionsForRole(role);
            var principal = Customer(orgRoles: [role]);
            foreach (var permission in RbacPermissions.All)
            {
                var decision = _service.Authorize(
                    principal,
                    HostedRouteKinds.OrganizationData,
                    "acc_demo",
                    "org_main",
                    permission);
                var expected = expectedPermissions.Contains(permission);
                Assert.True(
                    decision.Allowed == expected,
                    $"Role {role}, permission {permission}: expected {expected}, got {decision.Allowed}.");
            }
        }
    }

    [Fact]
    public void Account_metadata_requires_account_role_or_scoped_support_grant()
    {
        var accountOwner = Customer(
            accountRoles: [AccountRoles.AccountOwner],
            orgRoles: ["owner"]);
        Assert.True(
            _service.Authorize(accountOwner, HostedRouteKinds.AccountMetadata, "acc_demo").Allowed);
        AssertDenied(
            _service.Authorize(accountOwner, HostedRouteKinds.AccountMetadata, "acc_other"),
            HostedIdentityErrorCodes.CrossTenantDenied);
        AssertDenied(
            _service.Authorize(Customer(orgRoles: ["owner"]), HostedRouteKinds.AccountMetadata, "acc_demo"),
            HostedIdentityErrorCodes.TenantForbidden);
        AssertDenied(
            _service.Authorize(Operator(PlatformRoles.PlatformOwner), HostedRouteKinds.AccountMetadata, "acc_demo"),
            HostedIdentityErrorCodes.TenantForbidden);

        var support = Support(scopes: [SupportAccessScopes.AccountMetadata]);
        Assert.True(
            _service.Authorize(support, HostedRouteKinds.AccountMetadata, "acc_demo", "org_main").Allowed);
        AssertDenied(
            _service.Authorize(Support(scopes: []), HostedRouteKinds.AccountMetadata, "acc_demo"),
            HostedIdentityErrorCodes.TenantForbidden);
        AssertDenied(
            _service.Authorize(support, HostedRouteKinds.AccountMetadata, "acc_other"),
            HostedIdentityErrorCodes.CrossTenantDenied);
        AssertDenied(
            _service.Authorize(Support(grantId: null, scopes: [SupportAccessScopes.AccountMetadata]), HostedRouteKinds.AccountMetadata, "acc_demo"),
            HostedIdentityErrorCodes.SupportGrantRequired);

        var accountAdmin = Customer(accountRoles: [AccountRoles.AccountAdmin]);
        Assert.True(
            _service.Authorize(accountAdmin, HostedRouteKinds.AccountMetadata, "acc_demo", requiredPermission: "account.members.manage").Allowed);
        AssertDenied(
            _service.Authorize(accountAdmin, HostedRouteKinds.AccountMetadata, "acc_demo", requiredPermission: "account.ownership.transfer"),
            HostedIdentityErrorCodes.TenantForbidden);
        var billing = Customer(accountRoles: [AccountRoles.AccountBilling]);
        Assert.True(
            _service.Authorize(billing, HostedRouteKinds.AccountMetadata, "acc_demo", requiredPermission: "account.billing.manage").Allowed);
        AssertDenied(
            _service.Authorize(billing, HostedRouteKinds.AccountMetadata, "acc_demo", requiredPermission: "account.members.manage"),
            HostedIdentityErrorCodes.TenantForbidden);
        var member = Customer(accountRoles: [AccountRoles.AccountMember]);
        AssertDenied(
            _service.Authorize(member, HostedRouteKinds.AccountMetadata, "acc_demo", requiredPermission: "account.update"),
            HostedIdentityErrorCodes.TenantForbidden);
        AssertDenied(
            _service.Authorize(support, HostedRouteKinds.AccountMetadata, "acc_demo", requiredPermission: "account.update"),
            HostedIdentityErrorCodes.TenantForbidden);
    }

    [Fact]
    public void Agent_credentials_are_org_bound_and_cannot_approve_or_use_human_only_permissions()
    {
        var agent = Token(
            HostedPrincipalTypes.Agent,
            scopes: ["read", "agent", "approve", "admin"],
            orgRoles: ["owner"]);
        Assert.True(
            _service.Authorize(
                agent,
                HostedRouteKinds.OrganizationData,
                "acc_demo",
                "org_main",
                "workflow.read").Allowed);
        Assert.True(
            _service.Authorize(
                agent,
                HostedRouteKinds.OrganizationData,
                "acc_demo",
                "org_main",
                "workflow.execute").Allowed);
        AssertDenied(
            _service.Authorize(
                agent,
                HostedRouteKinds.OrganizationData,
                "acc_demo",
                "org_main",
                "approval.review"),
            HostedIdentityErrorCodes.ApprovalDenied);
        AssertDenied(
            _service.Authorize(
                agent,
                HostedRouteKinds.OrganizationData,
                "acc_demo",
                "org_main",
                "workforce.manage"),
            HostedIdentityErrorCodes.TenantForbidden);
        AssertDenied(
            _service.Authorize(
                agent,
                HostedRouteKinds.OrganizationData,
                "acc_other",
                "org_main",
                "workflow.read"),
            HostedIdentityErrorCodes.CrossTenantDenied);
        AssertDenied(
            _service.Authorize(
                Token(HostedPrincipalTypes.Agent, scopes: ["read"]),
                HostedRouteKinds.OrganizationData,
                "acc_demo",
                "org_main",
                "workflow.read"),
            HostedIdentityErrorCodes.TenantForbidden);
        AssertDenied(
            _service.Authorize(agent, HostedRouteKinds.PlatformControlPlane),
            HostedIdentityErrorCodes.ControlPlaneForbidden);
        AssertDenied(
            _service.Authorize(agent, HostedRouteKinds.TokenManagement, "acc_demo", "org_main"),
            HostedIdentityErrorCodes.ControlPlaneForbidden);
    }

    [Fact]
    public void Service_identity_and_api_tokens_are_org_bound_scoped_and_never_control_plane()
    {
        var readToken = Token(HostedPrincipalTypes.ServiceIdentity, scopes: ["read"]);
        Assert.True(
            _service.Authorize(
                readToken,
                HostedRouteKinds.OrganizationData,
                "acc_demo",
                "org_main",
                "organization.read").Allowed);
        AssertDenied(
            _service.Authorize(
                readToken,
                HostedRouteKinds.OrganizationData,
                "acc_demo",
                "org_main",
                "organization.update"),
            HostedIdentityErrorCodes.TenantForbidden);
        AssertDenied(
            _service.Authorize(
                readToken,
                HostedRouteKinds.OrganizationData,
                "acc_other",
                "org_main",
                "organization.read"),
            HostedIdentityErrorCodes.CrossTenantDenied);
        AssertDenied(
            _service.Authorize(readToken, HostedRouteKinds.PlatformControlPlane),
            HostedIdentityErrorCodes.ControlPlaneForbidden);
        AssertDenied(
            _service.Authorize(readToken, HostedRouteKinds.TokenManagement, "acc_demo", "org_main"),
            HostedIdentityErrorCodes.ControlPlaneForbidden);
        AssertDenied(
            _service.Authorize(
                Token(HostedPrincipalTypes.ServiceIdentity, scopes: []),
                HostedRouteKinds.OrganizationData,
                "acc_demo",
                "org_main"),
            HostedIdentityErrorCodes.TenantForbidden);

        var approveToken = Token(HostedPrincipalTypes.ApiToken, scopes: ["approve"]);
        Assert.True(
            _service.Authorize(
                approveToken,
                HostedRouteKinds.OrganizationData,
                "acc_demo",
                "org_main",
                "approval.review").Allowed);
        var adminToken = Token(HostedPrincipalTypes.ApiToken, scopes: ["admin"]);
        AssertDenied(
            _service.Authorize(
                adminToken,
                HostedRouteKinds.OrganizationData,
                "acc_demo",
                "org_main",
                "workforce.manage"),
            HostedIdentityErrorCodes.TenantForbidden);
    }

    [Fact]
    public void Token_management_is_limited_to_customer_owner_or_administrator()
    {
        foreach (var role in new[] { "owner", "administrator" })
        {
            var decision = _service.Authorize(
                Customer(orgRoles: [role]),
                HostedRouteKinds.TokenManagement,
                "acc_demo",
                "org_main");
            Assert.True(decision.Allowed, $"Role {role} should manage hosted tokens.");
        }

        foreach (var role in new[] { "manager", "contributor", "viewer" })
        {
            AssertDenied(
                _service.Authorize(
                    Customer(orgRoles: [role]),
                    HostedRouteKinds.TokenManagement,
                    "acc_demo",
                    "org_main"),
                HostedIdentityErrorCodes.TenantForbidden);
        }

        AssertDenied(
            _service.Authorize(
                Customer(orgRoles: ["owner"], accountRoles: [AccountRoles.AccountOwner]),
                HostedRouteKinds.TokenManagement,
                "acc_demo",
                "org_other"),
            HostedIdentityErrorCodes.CrossTenantDenied);
        AssertDenied(
            _service.Authorize(Customer(accountRoles: [AccountRoles.AccountOwner]), HostedRouteKinds.TokenManagement, "acc_demo", "org_main"),
            HostedIdentityErrorCodes.TenantForbidden);
        AssertDenied(
            _service.Authorize(Operator(PlatformRoles.PlatformOwner), HostedRouteKinds.TokenManagement, "acc_demo", "org_main"),
            HostedIdentityErrorCodes.ControlPlaneForbidden);
        AssertDenied(
            _service.Authorize(Support(scopes: [SupportAccessScopes.OrganizationWrite]), HostedRouteKinds.TokenManagement, "acc_demo", "org_main"),
            HostedIdentityErrorCodes.ControlPlaneForbidden);
    }

    [Fact]
    public void Support_sessions_use_grant_scopes_and_never_organization_roles()
    {
        var readSupport = Support(
            scopes: [SupportAccessScopes.OrganizationRead],
            orgRoles: []);
        Assert.True(
            _service.Authorize(
                readSupport,
                HostedRouteKinds.OrganizationData,
                "acc_demo",
                "org_main",
                "organization.read").Allowed);
        AssertDenied(
            _service.Authorize(
                readSupport,
                HostedRouteKinds.OrganizationData,
                "acc_demo",
                "org_main",
                "organization.update"),
            HostedIdentityErrorCodes.TenantForbidden);
        AssertDenied(
            _service.Authorize(
                readSupport,
                HostedRouteKinds.OrganizationData,
                "acc_demo",
                "org_main",
                "approval.review"),
            HostedIdentityErrorCodes.ApprovalDenied);
        AssertDenied(
            _service.Authorize(
                readSupport,
                HostedRouteKinds.OrganizationData,
                "acc_demo",
                "org_main",
                "workforce.manage"),
            HostedIdentityErrorCodes.TenantForbidden);
        AssertDenied(
            _service.Authorize(
                readSupport,
                HostedRouteKinds.OrganizationData,
                "acc_other",
                "org_main",
                "organization.read"),
            HostedIdentityErrorCodes.CrossTenantDenied);
        AssertDenied(
            _service.Authorize(
                Support(grantId: null, scopes: [SupportAccessScopes.OrganizationRead]),
                HostedRouteKinds.OrganizationData,
                "acc_demo",
                "org_main",
                "organization.read"),
            HostedIdentityErrorCodes.SupportGrantRequired);

        var writeSupport = Support(
            scopes: [SupportAccessScopes.OrganizationWrite],
            orgRoles: ["owner"],
            accountRoles: [AccountRoles.AccountOwner]);
        Assert.True(
            _service.Authorize(
                writeSupport,
                HostedRouteKinds.OrganizationData,
                "acc_demo",
                "org_main",
                "organization.update").Allowed);
        AssertDenied(
            _service.Authorize(
                writeSupport,
                HostedRouteKinds.OrganizationData,
                "acc_demo",
                "org_main",
                "approval.review"),
            HostedIdentityErrorCodes.ApprovalDenied);
        AssertDenied(
            _service.Authorize(
                writeSupport,
                HostedRouteKinds.OrganizationData,
                "acc_demo",
                "org_main",
                "workforce.manage"),
            HostedIdentityErrorCodes.TenantForbidden);
        AssertDenied(
            _service.Authorize(
                writeSupport,
                HostedRouteKinds.OrganizationData,
                "acc_demo",
                "org_main",
                "organization.remove"),
            HostedIdentityErrorCodes.TenantForbidden);
        AssertDenied(
            _service.Authorize(
                writeSupport,
                HostedRouteKinds.OrganizationData,
                "acc_demo",
                "org_main",
                "organization.ownership.transfer"),
            HostedIdentityErrorCodes.TenantForbidden);
        AssertDenied(
            _service.Authorize(
                writeSupport,
                HostedRouteKinds.OrganizationData,
                "acc_demo",
                "org_main",
                "organization.members.manage"),
            HostedIdentityErrorCodes.TenantForbidden);
        AssertDenied(
            _service.Authorize(
                writeSupport,
                HostedRouteKinds.OrganizationData,
                "acc_demo",
                "org_main",
                "organization.service_identities.manage"),
            HostedIdentityErrorCodes.TenantForbidden);
        AssertDenied(
            _service.Authorize(writeSupport, HostedRouteKinds.PlatformControlPlane),
            HostedIdentityErrorCodes.ControlPlaneForbidden);
        AssertDenied(
            _service.Authorize(writeSupport, HostedRouteKinds.TokenManagement, "acc_demo", "org_main"),
            HostedIdentityErrorCodes.ControlPlaneForbidden);
    }

    [Fact]
    public void Support_access_routes_require_support_authorized_operator_or_grant_bound_session()
    {
        foreach (var role in new[]
                 {
                     PlatformRoles.PlatformOwner,
                     PlatformRoles.PlatformAdmin,
                     PlatformRoles.PlatformSupport,
                 })
        {
            Assert.True(
                _service.Authorize(Operator(role), HostedRouteKinds.SupportAccess).Allowed,
                $"Platform role {role} should use support access routes.");
        }

        AssertDenied(
            _service.Authorize(Operator(PlatformRoles.PlatformReadonly), HostedRouteKinds.SupportAccess),
            HostedIdentityErrorCodes.ControlPlaneForbidden);
        AssertDenied(
            _service.Authorize(Customer(orgRoles: ["owner"]), HostedRouteKinds.SupportAccess),
            HostedIdentityErrorCodes.TenantForbidden);
        Assert.True(
            _service.Authorize(
                Support(scopes: [SupportAccessScopes.OrganizationRead]),
                HostedRouteKinds.SupportAccess,
                "acc_demo",
                "org_main").Allowed);
        AssertDenied(
            _service.Authorize(
                Support(grantId: null),
                HostedRouteKinds.SupportAccess,
                "acc_demo",
                "org_main"),
            HostedIdentityErrorCodes.SupportGrantRequired);
        AssertDenied(
            _service.Authorize(
                Support(scopes: []),
                HostedRouteKinds.SupportAccess,
                "acc_demo",
                "org_main"),
            HostedIdentityErrorCodes.SupportGrantInvalid);
        AssertDenied(
            _service.Authorize(
                Support(scopes: [SupportAccessScopes.OrganizationRead]),
                HostedRouteKinds.SupportAccess,
                "acc_other",
                "org_main"),
            HostedIdentityErrorCodes.CrossTenantDenied);
    }

    [Fact]
    public void Require_throws_a_403_hosted_identity_exception_with_the_denial_code()
    {
        var error = Assert.Throws<HostedIdentityException>(() =>
            _service.Require(
                Customer(orgRoles: ["viewer"]),
                HostedRouteKinds.OrganizationData,
                "acc_demo",
                "org_main",
                "organization.update"));
        Assert.Equal(HostedIdentityErrorCodes.TenantForbidden, error.Code);
        Assert.Equal(403, error.StatusCode);

        _service.Require(
            Customer(orgRoles: ["viewer"]),
            HostedRouteKinds.OrganizationData,
            "acc_demo",
            "org_main",
            "organization.read");
    }

    private static HostedPrincipal Customer(
        string[]? orgRoles = null,
        string[]? accountRoles = null,
        string? accountId = "acc_demo",
        string? organizationId = "org_main") =>
        new()
        {
            PrincipalId = "user_1",
            PrincipalType = HostedPrincipalTypes.CustomerUser,
            AccountId = accountId,
            OrganizationId = organizationId,
            AccountRoles = accountRoles ?? [],
            OrganizationRoles = orgRoles ?? [],
        };

    private static HostedPrincipal Operator(params string[] roles) =>
        new()
        {
            PrincipalId = "op_1",
            PrincipalType = HostedPrincipalTypes.PlatformOperator,
            PlatformRoles = roles,
        };

    private static HostedPrincipal Token(
        string principalType,
        string[] scopes,
        string[]? orgRoles = null,
        string[]? accountRoles = null) =>
        new()
        {
            PrincipalId = "credential_1",
            PrincipalType = principalType,
            AccountId = "acc_demo",
            OrganizationId = "org_main",
            AccountRoles = accountRoles ?? [],
            OrganizationRoles = orgRoles ?? [],
            Scopes = scopes,
            ServiceIdentityId = principalType == HostedPrincipalTypes.ServiceIdentity ? "svc_1" : null,
            AgentId = principalType == HostedPrincipalTypes.Agent ? "agent_1" : null,
        };

    private static HostedPrincipal Support(
        string? grantId = "sup_1",
        string[]? scopes = null,
        string[]? orgRoles = null,
        string[]? accountRoles = null) =>
        new()
        {
            PrincipalId = "op_support",
            PrincipalType = HostedPrincipalTypes.SupportSession,
            AccountId = "acc_demo",
            OrganizationId = "org_main",
            AccountRoles = accountRoles ?? [],
            OrganizationRoles = orgRoles ?? [],
            Scopes = scopes ?? [],
            SupportGrantId = grantId,
        };

    private static void AssertDenied(
        HostedAuthorizationDecision decision,
        string errorCode)
    {
        Assert.False(decision.Allowed);
        Assert.Equal(errorCode, decision.ErrorCode);
    }
}
