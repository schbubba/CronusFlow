using CronusFlow.Platform;

namespace CronusFlow.Identity;

/// <summary>
/// Hosted authorization matrix. It is default-deny and keeps platform roles,
/// account roles, organization roles, service/API credentials, AI agents and
/// support sessions on separate authorization paths.
/// </summary>
public sealed class HostedAuthorizationService : IHostedAuthorizationService
{
    private static readonly IReadOnlySet<string> HumanOnlyPermissions =
        new HashSet<string>(StringComparer.Ordinal)
        {
            "workforce.manage",
            "governance.manage",
            "organization.template.manage",
        };

    private static readonly IReadOnlySet<string> ApprovalPermission =
        new HashSet<string>(StringComparer.Ordinal) { "approval.review" };

    private static readonly IReadOnlySet<string> AccountMetadataPermissions =
        new HashSet<string>(StringComparer.Ordinal)
        {
            "account.read",
            "account.update",
            "account.members.manage",
            "account.roles.manage",
            "account.ownership.transfer",
            "account.billing.manage",
            "account.delete",
        };

    private static readonly IReadOnlySet<string> SupportForbiddenPermissions =
        new HashSet<string>(StringComparer.Ordinal)
        {
            "approval.review",
            "workforce.manage",
            "governance.manage",
            "organization.template.manage",
            "organization.ownership.transfer",
            "organization.remove",
            "organization.members.manage",
            "organization.service_identities.manage",
            "organization.agents.manage",
        };

    public HostedAuthorizationDecision Authorize(
        HostedPrincipal principal,
        string routeKind,
        string? targetAccountId = null,
        string? targetOrganizationId = null,
        string? requiredPermission = null)
    {
        ArgumentNullException.ThrowIfNull(principal);

        if (string.IsNullOrWhiteSpace(routeKind)
            || !HostedRouteKinds.All.Contains(routeKind, StringComparer.Ordinal)
            || !HostedPrincipalTypes.All.Contains(principal.PrincipalType, StringComparer.Ordinal))
        {
            return HostedAuthorizationDecision.Deny(
                HostedIdentityErrorCodes.TenantForbidden,
                "Unknown route kinds and principal types are denied by default.");
        }

        if (!string.IsNullOrWhiteSpace(requiredPermission)
            && !HostedRbacMirror.AllPermissions.Contains(requiredPermission)
            && !AccountMetadataPermissions.Contains(requiredPermission))
        {
            return HostedAuthorizationDecision.Deny(
                HostedIdentityErrorCodes.TenantForbidden,
                "Unknown permissions are denied by default.");
        }

        return routeKind switch
        {
            HostedRouteKinds.PlatformControlPlane =>
                AuthorizePlatformControlPlane(principal, requiredPermission),
            HostedRouteKinds.AccountMetadata =>
                AuthorizeAccountMetadata(
                    principal,
                    targetAccountId,
                    targetOrganizationId,
                    requiredPermission),
            HostedRouteKinds.OrganizationData =>
                AuthorizeOrganizationData(
                    principal,
                    targetAccountId,
                    targetOrganizationId,
                    requiredPermission),
            HostedRouteKinds.TokenManagement =>
                AuthorizeTokenManagement(
                    principal,
                    targetAccountId,
                    targetOrganizationId,
                    requiredPermission),
            HostedRouteKinds.SupportAccess =>
                AuthorizeSupportAccess(principal, targetAccountId, targetOrganizationId),
            _ => HostedAuthorizationDecision.Deny(
                HostedIdentityErrorCodes.TenantForbidden,
                "Unknown route kinds are denied by default."),
        };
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
                decision.ErrorCode ?? HostedIdentityErrorCodes.TenantForbidden,
                403,
                decision.Reason ?? "Hosted authorization denied.");
        }
    }

    private static HostedAuthorizationDecision AuthorizePlatformControlPlane(
        HostedPrincipal principal,
        string? requiredPermission)
    {
        if (!string.Equals(
                principal.PrincipalType,
                HostedPrincipalTypes.PlatformOperator,
                StringComparison.Ordinal))
        {
            return Deny(
                HostedIdentityErrorCodes.ControlPlaneForbidden,
                "Only a platform operator with a valid platform role can use control-plane routes.");
        }

        var roles = principal.PlatformRoles
            .Where(role => PlatformRoles.All.Contains(role, StringComparer.Ordinal))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (roles.Length == 0)
        {
            return Deny(
                HostedIdentityErrorCodes.ControlPlaneForbidden,
                "A valid Phase 1 platform role is required.");
        }

        if (string.IsNullOrWhiteSpace(requiredPermission))
        {
            return roles.Any(role => role is PlatformRoles.PlatformOwner or PlatformRoles.PlatformAdmin)
                ? HostedAuthorizationDecision.Allow()
                : Deny(
                    HostedIdentityErrorCodes.TenantForbidden,
                    "This platform role requires an explicit read-only permission.");
        }

        return roles.Any(role => PlatformRoleAllowsPermission(role, requiredPermission))
            ? HostedAuthorizationDecision.Allow()
            : Deny(
                HostedIdentityErrorCodes.TenantForbidden,
                "The platform role does not include the required permission.");
    }

    private static bool PlatformRoleAllowsPermission(string role, string permission) =>
        role switch
        {
            PlatformRoles.PlatformOwner => HostedRbacMirror.AllPermissions.Contains(permission),
            PlatformRoles.PlatformAdmin => HostedRbacMirror.AllPermissions.Contains(permission)
                && permission is not ("installation.manage" or "auth.manage" or "audit.manage"),
            PlatformRoles.PlatformSupport
                or PlatformRoles.PlatformBilling
                or PlatformRoles.PlatformReadonly =>
                permission.EndsWith(".read", StringComparison.Ordinal)
                || permission is "audit.read" or "audit.export",
            _ => false,
        };

    private static HostedAuthorizationDecision AuthorizeAccountMetadata(
        HostedPrincipal principal,
        string? targetAccountId,
        string? targetOrganizationId,
        string? requiredPermission)
    {
        if (string.Equals(
                principal.PrincipalType,
                HostedPrincipalTypes.CustomerUser,
                StringComparison.Ordinal))
        {
            var scopeDecision = RequireAccountScope(principal, targetAccountId, targetOrganizationId);
            if (!scopeDecision.Allowed)
            {
                return scopeDecision;
            }

            var accountRoles = principal.AccountRoles
                .Where(role => HostedAccountRoleNames.All.Contains(role, StringComparer.Ordinal))
                .ToArray();
            if (accountRoles.Length == 0)
            {
                return Deny(
                    HostedIdentityErrorCodes.TenantForbidden,
                    "An account role is required for account metadata.");
            }

            if (string.IsNullOrWhiteSpace(requiredPermission))
            {
                return HostedAuthorizationDecision.Allow();
            }

            if (!AccountMetadataPermissions.Contains(requiredPermission))
            {
                return Deny(
                    HostedIdentityErrorCodes.TenantForbidden,
                    "The permission is not an account metadata permission.");
            }

            return accountRoles.Any(role => AccountRoleAllowsPermission(role, requiredPermission))
                ? HostedAuthorizationDecision.Allow()
                : Deny(
                    HostedIdentityErrorCodes.TenantForbidden,
                    "The account role does not include the required permission.");
        }

        if (string.Equals(
                principal.PrincipalType,
                HostedPrincipalTypes.SupportSession,
                StringComparison.Ordinal))
        {
            if (string.IsNullOrWhiteSpace(principal.SupportGrantId))
            {
                return Deny(
                    HostedIdentityErrorCodes.SupportGrantRequired,
                    "A support session must be bound to an approved support grant.");
            }

            var scopeDecision = RequireSupportScope(principal, targetAccountId, targetOrganizationId);
            if (!scopeDecision.Allowed)
            {
                return scopeDecision;
            }

            if (!HasScope(principal, SupportAccessScopes.AccountMetadata))
            {
                return Deny(
                    HostedIdentityErrorCodes.TenantForbidden,
                    "The support grant does not include account metadata access.");
            }

            if (!string.IsNullOrWhiteSpace(requiredPermission)
                && !string.Equals(requiredPermission, "account.read", StringComparison.Ordinal))
            {
                return Deny(
                    HostedIdentityErrorCodes.TenantForbidden,
                    "A support session can only read account metadata.");
            }

            return HostedAuthorizationDecision.Allow();
        }

        return Deny(
            HostedIdentityErrorCodes.TenantForbidden,
            "Account metadata is limited to customer account roles or a scoped support session.");
    }

    private static HostedAuthorizationDecision AuthorizeOrganizationData(
        HostedPrincipal principal,
        string? targetAccountId,
        string? targetOrganizationId,
        string? requiredPermission)
    {
        if (string.Equals(
                principal.PrincipalType,
                HostedPrincipalTypes.PlatformOperator,
                StringComparison.Ordinal))
        {
            return Deny(
                HostedIdentityErrorCodes.CrossTenantDenied,
                "Platform operators and platform roles never grant customer organization data access.");
        }

        if (string.Equals(
                principal.PrincipalType,
                HostedPrincipalTypes.SupportSession,
                StringComparison.Ordinal))
        {
            return AuthorizeSupportOrganizationData(
                principal,
                targetAccountId,
                targetOrganizationId,
                requiredPermission);
        }

        var scopeDecision = RequireOrganizationScope(
            principal,
            targetAccountId,
            targetOrganizationId);
        if (!scopeDecision.Allowed)
        {
            return scopeDecision;
        }

        if (string.Equals(
                principal.PrincipalType,
                HostedPrincipalTypes.CustomerUser,
                StringComparison.Ordinal))
        {
            if (principal.AccountRoles.Count > 0
                && !principal.OrganizationRoles.Any(role =>
                    HostedRbacMirror.Roles.Contains(role, StringComparer.Ordinal)))
            {
                return Deny(
                    HostedIdentityErrorCodes.TenantForbidden,
                    "Account roles never grant organization business data access.");
            }

            var allowed = HostedRbacMirror.PermissionsForRoles(principal.OrganizationRoles);
            if (allowed.Count == 0)
            {
                return Deny(
                    HostedIdentityErrorCodes.TenantForbidden,
                    "An active organization role is required.");
            }

            if (requiredPermission is null)
            {
                return Deny(
                    HostedIdentityErrorCodes.TenantForbidden,
                    "A permission is required for organization data access.");
            }

            return allowed.Contains(requiredPermission)
                ? HostedAuthorizationDecision.Allow()
                : Deny(
                    HostedIdentityErrorCodes.TenantForbidden,
                    "The organization role does not include the required permission.");
        }

        if (string.Equals(principal.PrincipalType, HostedPrincipalTypes.Agent, StringComparison.Ordinal))
        {
            if (!HasScope(principal, "agent"))
            {
                return Deny(
                    HostedIdentityErrorCodes.TenantForbidden,
                    "An agent credential must carry the fixed agent scope.");
            }

            if (requiredPermission is not null
                && ApprovalPermission.Contains(requiredPermission))
            {
                return Deny(
                    HostedIdentityErrorCodes.ApprovalDenied,
                    "AI agents cannot approve work.");
            }

            if (requiredPermission is not null
                && HumanOnlyPermissions.Contains(requiredPermission))
            {
                return Deny(
                    HostedIdentityErrorCodes.TenantForbidden,
                    "Human-only permissions cannot be exercised by an AI agent.");
            }

            var fixedAgentScopes = principal.Scopes
                .Where(scope => scope is "read" or "agent")
                .ToArray();
            var allowed = HostedRbacMirror.PermissionsForScopes(fixedAgentScopes)
                .Where(permission => !HumanOnlyPermissions.Contains(permission)
                    && !ApprovalPermission.Contains(permission))
                .ToHashSet(StringComparer.Ordinal);
            if (allowed.Count == 0)
            {
                return Deny(
                    HostedIdentityErrorCodes.TenantForbidden,
                    "The agent scope grants no organization data permission.");
            }

            if (requiredPermission is null || !allowed.Contains(requiredPermission))
            {
                return Deny(
                    HostedIdentityErrorCodes.TenantForbidden,
                    "The agent scopes do not include the required permission.");
            }

            return HostedAuthorizationDecision.Allow();
        }

        if (string.Equals(
                principal.PrincipalType,
                HostedPrincipalTypes.ServiceIdentity,
                StringComparison.Ordinal)
            || string.Equals(
                principal.PrincipalType,
                HostedPrincipalTypes.ApiToken,
                StringComparison.Ordinal))
        {
            if (principal.Scopes.Count == 0)
            {
                return Deny(
                    HostedIdentityErrorCodes.TenantForbidden,
                    "A service or API token requires scopes.");
            }

            if (requiredPermission is not null
                && HumanOnlyPermissions.Contains(requiredPermission))
            {
                return Deny(
                    HostedIdentityErrorCodes.TenantForbidden,
                    "Human-only permissions cannot be exercised by a non-human credential.");
            }

            var allowed = HostedRbacMirror.PermissionsForScopes(principal.Scopes)
                .Where(permission => !HumanOnlyPermissions.Contains(permission))
                .ToHashSet(StringComparer.Ordinal);
            if (allowed.Count == 0)
            {
                return Deny(
                    HostedIdentityErrorCodes.TenantForbidden,
                    "The credential scopes grant no organization data permission.");
            }

            if (requiredPermission is null || !allowed.Contains(requiredPermission))
            {
                return Deny(
                    HostedIdentityErrorCodes.TenantForbidden,
                    "The credential scopes do not include the required permission.");
            }

            return HostedAuthorizationDecision.Allow();
        }

        return Deny(
            HostedIdentityErrorCodes.TenantForbidden,
            "The principal type is not allowed on organization data routes.");
    }

    private static HostedAuthorizationDecision AuthorizeSupportOrganizationData(
        HostedPrincipal principal,
        string? targetAccountId,
        string? targetOrganizationId,
        string? requiredPermission)
    {
        if (string.IsNullOrWhiteSpace(principal.SupportGrantId))
        {
            return Deny(
                HostedIdentityErrorCodes.SupportGrantRequired,
                "A support session must be bound to an approved support grant.");
        }

        var scopeDecision = RequireSupportScope(principal, targetAccountId, targetOrganizationId);
        if (!scopeDecision.Allowed)
        {
            return scopeDecision;
        }

        if (requiredPermission is not null && ApprovalPermission.Contains(requiredPermission))
        {
            return Deny(
                HostedIdentityErrorCodes.ApprovalDenied,
                "Support sessions cannot approve work.");
        }

        if (requiredPermission is not null && SupportForbiddenPermissions.Contains(requiredPermission))
        {
            return Deny(
                HostedIdentityErrorCodes.TenantForbidden,
                "The permission is outside the support access boundary.");
        }

        var readAllowed = HasScope(principal, SupportAccessScopes.OrganizationRead);
        var writeAllowed = HasScope(principal, SupportAccessScopes.OrganizationWrite);
        if (!readAllowed && !writeAllowed)
        {
            return Deny(
                HostedIdentityErrorCodes.TenantForbidden,
                "The support grant does not include organization data access.");
        }

        if (requiredPermission is null)
        {
            return Deny(
                HostedIdentityErrorCodes.TenantForbidden,
                "A permission is required for support organization data access.");
        }

        if (!HostedRbacMirror.IsOrganizationDataPermission(requiredPermission))
        {
            return Deny(
                HostedIdentityErrorCodes.TenantForbidden,
                "The permission is outside support organization data access.");
        }

        if (writeAllowed)
        {
            return HostedAuthorizationDecision.Allow();
        }

        return HostedRbacMirror.ScopePermissions("read").Contains(requiredPermission)
            ? HostedAuthorizationDecision.Allow()
            : Deny(
                HostedIdentityErrorCodes.TenantForbidden,
                "The support grant allows read access only.");
    }

    private static HostedAuthorizationDecision AuthorizeTokenManagement(
        HostedPrincipal principal,
        string? targetAccountId,
        string? targetOrganizationId,
        string? requiredPermission)
    {
        if (!string.Equals(
                principal.PrincipalType,
                HostedPrincipalTypes.CustomerUser,
                StringComparison.Ordinal))
        {
            return Deny(
                HostedIdentityErrorCodes.ControlPlaneForbidden,
                "Token management is limited to an authorized customer organization role.");
        }

        var scopeDecision = RequireOrganizationScope(
            principal,
            targetAccountId,
            targetOrganizationId);
        if (!scopeDecision.Allowed)
        {
            return scopeDecision;
        }

        var permission = string.IsNullOrWhiteSpace(requiredPermission)
            ? "organization.service_identities.manage"
            : requiredPermission;
        if (!HostedRbacMirror.PermissionsForRoles(principal.OrganizationRoles)
                .Contains(permission))
        {
            return Deny(
                HostedIdentityErrorCodes.TenantForbidden,
                "The organization role cannot manage hosted tokens.");
        }

        return HostedAuthorizationDecision.Allow();
    }

    private static HostedAuthorizationDecision AuthorizeSupportAccess(
        HostedPrincipal principal,
        string? targetAccountId,
        string? targetOrganizationId)
    {
        if (string.Equals(
                principal.PrincipalType,
                HostedPrincipalTypes.PlatformOperator,
                StringComparison.Ordinal))
        {
            if (principal.PlatformRoles.Any(role =>
                    role is PlatformRoles.PlatformOwner
                        or PlatformRoles.PlatformAdmin
                        or PlatformRoles.PlatformSupport))
            {
                return HostedAuthorizationDecision.Allow();
            }

            return Deny(
                HostedIdentityErrorCodes.ControlPlaneForbidden,
                "A support-authorized platform role is required.");
        }

        if (string.Equals(
                principal.PrincipalType,
                HostedPrincipalTypes.SupportSession,
                StringComparison.Ordinal))
        {
            if (string.IsNullOrWhiteSpace(principal.SupportGrantId))
            {
                return Deny(
                    HostedIdentityErrorCodes.SupportGrantRequired,
                    "A support session must be bound to an approved support grant.");
            }

            var scopeDecision = RequireSupportScope(principal, targetAccountId, targetOrganizationId);
            if (!scopeDecision.Allowed)
            {
                return scopeDecision;
            }

            return principal.Scopes.Any(scope =>
                    SupportAccessScopes.All.Contains(scope, StringComparer.Ordinal))
                ? HostedAuthorizationDecision.Allow()
                : Deny(
                    HostedIdentityErrorCodes.SupportGrantInvalid,
                    "The support session has no granted scope.");
        }

        return Deny(
            HostedIdentityErrorCodes.TenantForbidden,
            "Support access routes require a platform support role or a grant-bound session.");
    }

    private static HostedAuthorizationDecision RequireOrganizationScope(
        HostedPrincipal principal,
        string? targetAccountId,
        string? targetOrganizationId)
    {
        if (string.IsNullOrWhiteSpace(principal.AccountId)
            || string.IsNullOrWhiteSpace(principal.OrganizationId))
        {
            return Deny(
                HostedIdentityErrorCodes.TenantForbidden,
                "A verified account and organization are required.");
        }

        if (!string.IsNullOrWhiteSpace(targetAccountId)
            && !string.Equals(targetAccountId, principal.AccountId, StringComparison.Ordinal))
        {
            return Deny(
                HostedIdentityErrorCodes.CrossTenantDenied,
                "The target account does not match the verified membership.");
        }

        if (!string.IsNullOrWhiteSpace(targetOrganizationId)
            && !string.Equals(
                targetOrganizationId,
                principal.OrganizationId,
                StringComparison.Ordinal))
        {
            return Deny(
                HostedIdentityErrorCodes.CrossTenantDenied,
                "The target organization does not match the verified membership.");
        }

        return HostedAuthorizationDecision.Allow();
    }

    private static HostedAuthorizationDecision RequireSupportScope(
        HostedPrincipal principal,
        string? targetAccountId,
        string? targetOrganizationId)
    {
        if (string.IsNullOrWhiteSpace(principal.AccountId)
            || string.IsNullOrWhiteSpace(principal.OrganizationId))
        {
            return Deny(
                HostedIdentityErrorCodes.SupportGrantInvalid,
                "The support session is not bound to an account and organization.");
        }

        if (!string.IsNullOrWhiteSpace(targetAccountId)
            && !string.Equals(targetAccountId, principal.AccountId, StringComparison.Ordinal))
        {
            return Deny(
                HostedIdentityErrorCodes.CrossTenantDenied,
                "The support session cannot cross the account grant boundary.");
        }

        if (!string.IsNullOrWhiteSpace(targetOrganizationId)
            && !string.Equals(
                targetOrganizationId,
                principal.OrganizationId,
                StringComparison.Ordinal))
        {
            return Deny(
                HostedIdentityErrorCodes.CrossTenantDenied,
                "The support session cannot cross the organization grant boundary.");
        }

        return HostedAuthorizationDecision.Allow();
    }

    private static HostedAuthorizationDecision RequireAccountScope(
        HostedPrincipal principal,
        string? targetAccountId,
        string? targetOrganizationId)
    {
        if (string.IsNullOrWhiteSpace(principal.AccountId))
        {
            return Deny(
                HostedIdentityErrorCodes.TenantForbidden,
                "A verified customer account is required.");
        }

        if (!string.IsNullOrWhiteSpace(targetAccountId)
            && !string.Equals(targetAccountId, principal.AccountId, StringComparison.Ordinal))
        {
            return Deny(
                HostedIdentityErrorCodes.CrossTenantDenied,
                "The target account does not match the verified account membership.");
        }

        if (!string.IsNullOrWhiteSpace(targetOrganizationId)
            && !string.IsNullOrWhiteSpace(principal.OrganizationId)
            && !string.Equals(
                targetOrganizationId,
                principal.OrganizationId,
                StringComparison.Ordinal))
        {
            return Deny(
                HostedIdentityErrorCodes.CrossTenantDenied,
                "The target organization does not match the verified membership.");
        }

        return HostedAuthorizationDecision.Allow();
    }

    private static bool AccountRoleAllowsPermission(string role, string permission) =>
        role switch
        {
            HostedAccountRoleNames.AccountOwner => AccountMetadataPermissions.Contains(permission),
            HostedAccountRoleNames.AccountAdmin => permission is not
                ("account.ownership.transfer" or "account.delete" or "account.billing.manage"),
            HostedAccountRoleNames.AccountBilling => permission is
                "account.read" or "account.billing.manage",
            HostedAccountRoleNames.AccountMember => permission == "account.read",
            _ => false,
        };

    private static bool HasScope(HostedPrincipal principal, string scope) =>
        principal.Scopes.Contains(scope, StringComparer.Ordinal);

    private static HostedAuthorizationDecision Deny(string code, string reason) =>
        HostedAuthorizationDecision.Deny(code, reason);
}

/// <summary>
/// A mirror of the existing built-in five-role and credential-scope permission
/// catalog. Tests compare it with CronusFlow.App.Security.RbacCatalog so hosted
/// authorization cannot drift from the self-hosted role matrix.
/// </summary>
internal static class HostedRbacMirror
{
    public static readonly IReadOnlyList<string> Roles =
        ["owner", "administrator", "manager", "contributor", "viewer"];

    public static readonly IReadOnlySet<string> AllPermissions =
        Set(
            "organization.create",
            "organization.read",
            "organization.update",
            "organization.members.read",
            "organization.members.manage",
            "organization.ownership.transfer",
            "organization.remove",
            "organization.service_identities.read",
            "organization.service_identities.manage",
            "organization.agents.read",
            "organization.agents.manage",
            "organization.structure.read",
            "organization.structure.manage",
            "workforce.read",
            "workforce.manage",
            "governance.manage",
            "organization.template.read",
            "organization.template.manage",
            "project.create",
            "project.read",
            "project.update",
            "project.archive",
            "project.restore",
            "project.members.read",
            "project.members.manage",
            "project.ownership.transfer",
            "project.export",
            "project.connections.read",
            "project.connections.manage",
            "workflow.read",
            "workflow.write",
            "workflow.execute",
            "artifact.read",
            "artifact.write",
            "approval.review",
            "reporting.read",
            "reporting.manage",
            "reporting.generate",
            "calendar.read",
            "calendar.write",
            "calendar.manage",
            "calendar.connections.manage",
            "email.read",
            "email.write",
            "email.send",
            "email.connections.manage",
            "operations.read",
            "operations.write",
            "operations.work.write",
            "operations.work.assign",
            "operations.decision.review",
            "operations.definitions.read",
            "operations.definitions.manage",
            "operations.rules.read",
            "operations.rules.manage",
            "operations.resources.manage",
            "operations.reservations.write",
            "operations.integrations.manage",
            "webhooks.manage",
            "databases.read",
            "databases.manage",
            "databases.execute",
            "installation.read",
            "installation.manage",
            "auth.manage",
            "connection.read",
            "connection.manage",
            "audit.read",
            "audit.export",
            "audit.manage");

    private static readonly IReadOnlySet<string> InstallationScoped =
        Set(
            "installation.read",
            "installation.manage",
            "auth.manage",
            "audit.read",
            "audit.export",
            "audit.manage");

    private static readonly IReadOnlyDictionary<string, IReadOnlySet<string>> RolePermissions =
        BuildRolePermissions();

    private static readonly IReadOnlyDictionary<string, IReadOnlySet<string>> ScopePermissionsMap =
        BuildScopePermissions();

    public static IReadOnlySet<string> PermissionsForRoles(IEnumerable<string> roles)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        foreach (var role in roles)
        {
            if (RolePermissions.TryGetValue(role, out var permissions))
            {
                result.UnionWith(permissions);
            }
        }

        return result;
    }

    public static IReadOnlySet<string> PermissionsForScopes(IEnumerable<string> scopes)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        foreach (var scope in scopes)
        {
            if (ScopePermissionsMap.TryGetValue(scope, out var permissions))
            {
                result.UnionWith(permissions);
            }
        }

        return result;
    }

    public static IReadOnlySet<string> ScopePermissions(string scope) =>
        ScopePermissionsMap.TryGetValue(scope, out var permissions)
            ? permissions
            : new HashSet<string>(StringComparer.Ordinal);

    public static bool IsOrganizationDataPermission(string permission) =>
        AllPermissions.Contains(permission) && !InstallationScoped.Contains(permission);

    private static IReadOnlyDictionary<string, IReadOnlySet<string>> BuildRolePermissions()
    {
        var owner = AllPermissions
            .Where(permission => !InstallationScoped.Contains(permission))
            .ToHashSet(StringComparer.Ordinal);
        var administrator = owner
            .Where(permission => permission != "organization.ownership.transfer"
                && permission != "organization.remove")
            .ToHashSet(StringComparer.Ordinal);
        var manager = Set(
            "organization.create",
            "organization.read",
            "organization.members.read",
            "organization.structure.read",
            "workforce.read",
            "organization.template.read",
            "project.create",
            "project.read",
            "project.update",
            "project.archive",
            "project.restore",
            "project.members.read",
            "project.members.manage",
            "project.export",
            "project.connections.read",
            "project.connections.manage",
            "workflow.read",
            "workflow.write",
            "workflow.execute",
            "artifact.read",
            "artifact.write",
            "approval.review",
            "reporting.read",
            "reporting.generate",
            "connection.read",
            "connection.manage",
            "operations.read",
            "operations.write",
            "operations.work.write",
            "operations.work.assign",
            "operations.decision.review",
            "operations.definitions.read",
            "operations.rules.read",
            "operations.resources.manage",
            "operations.reservations.write",
            "calendar.read",
            "calendar.write",
            "calendar.manage",
            "databases.read",
            "databases.execute",
            "email.read",
            "email.write",
            "email.send");
        var contributor = Set(
            "organization.create",
            "organization.read",
            "organization.structure.read",
            "organization.template.read",
            "project.read",
            "project.export",
            "project.connections.read",
            "workflow.read",
            "workflow.execute",
            "artifact.read",
            "artifact.write",
            "reporting.read",
            "reporting.generate",
            "connection.read",
            "connection.manage",
            "operations.read",
            "operations.work.write",
            "calendar.read",
            "calendar.write",
            "databases.read",
            "databases.execute",
            "email.read",
            "email.write");
        var viewer = Set(
            "organization.create",
            "organization.read",
            "organization.members.read",
            "organization.structure.read",
            "organization.template.read",
            "project.read",
            "project.members.read",
            "project.connections.read",
            "workflow.read",
            "artifact.read",
            "reporting.read",
            "connection.read",
            "operations.read",
            "calendar.read",
            "email.read");
        return new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal)
        {
            ["owner"] = owner,
            ["administrator"] = administrator,
            ["manager"] = manager,
            ["contributor"] = contributor,
            ["viewer"] = viewer,
        };
    }

    private static IReadOnlyDictionary<string, IReadOnlySet<string>> BuildScopePermissions()
    {
        var read = Set(
            "organization.read",
            "organization.members.read",
            "organization.service_identities.read",
            "organization.structure.read",
            "workforce.read",
            "organization.template.read",
            "project.read",
            "project.members.read",
            "project.connections.read",
            "workflow.read",
            "artifact.read",
            "reporting.read",
            "connection.read",
            "operations.read",
            "operations.definitions.read",
            "operations.rules.read",
            "databases.read");
        var run = Set(
            "project.create",
            "project.update",
            "project.export",
            "workflow.execute",
            "artifact.write",
            "databases.execute");
        var agent = Set(
            "workflow.read",
            "workflow.execute",
            "project.read",
            "artifact.read",
            "reporting.read");
        var approve = Set("approval.review");
        var admin = AllPermissions
            .Where(permission => permission is not (
                "audit.read" or "audit.export" or "audit.manage"))
            .ToHashSet(StringComparer.Ordinal);
        return new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal)
        {
            ["read"] = read,
            ["run"] = run,
            ["agent"] = agent,
            ["approve"] = approve,
            ["admin"] = admin,
            ["audit-read"] = Set("audit.read"),
            ["audit-export"] = Set("audit.read", "audit.export"),
            ["audit-admin"] = Set("audit.read", "audit.export", "audit.manage"),
        };
    }

    private static HashSet<string> Set(params string[] values) =>
        new(values, StringComparer.Ordinal);
}
