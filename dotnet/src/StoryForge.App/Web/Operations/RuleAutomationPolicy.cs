using System.Text.Json;
using StoryForge.App.Security;
using StoryForge.App.Web.Reporting;
using StoryForge.Operations;
using StoryForge.Reporting;

namespace StoryForge.App.Web.Operations;

/// <summary>
/// Least-privilege rules for the organization automation identity. The same
/// checks run when a rule is enabled and when a rule run executes.
/// </summary>
internal static class RuleAutomationPolicy
{
    private static readonly HashSet<string> AllowedRoles = new(StringComparer.Ordinal)
    {
        RbacRoles.Viewer,
        RbacRoles.Contributor,
        RbacRoles.Manager,
    };

    private static readonly HashSet<string> AllowedTokenScopes = new(StringComparer.Ordinal)
    {
        "read",
        "run",
    };

    public static string? ValidateIdentityForDesignation(
        RbacService rbac,
        string organizationId,
        string serviceIdentityId)
    {
        var identity = rbac.Store.GetServiceIdentity(organizationId, serviceIdentityId);
        if (identity is null)
        {
            return "identity.missing";
        }

        if (!string.Equals(identity.Status, "active", StringComparison.Ordinal))
        {
            return "identity.inactive";
        }

        if (rbac.Store.GetAgentIdForServiceIdentity(identity.ServiceIdentityId) is not null)
        {
            return "identity.agent";
        }

        if (identity.OrganizationRoles.Count == 0
            || identity.OrganizationRoles.Any(role =>
                !RbacRoles.TryNormalize(role, out var normalized)
                || !AllowedRoles.Contains(normalized)))
        {
            return "identity.role";
        }

        var tokens = rbac.Store.ListServiceIdentityTokens(identity.ServiceIdentityId);
        if (tokens.Any(token =>
                !token.RevokedAt.HasValue
                && token.Scopes.Any(scope => !AllowedTokenScopes.Contains(scope))))
        {
            return "identity.scope";
        }

        return null;
    }

    public static string? ValidateRuleIdentity(
        IOperationsStore store,
        RbacService rbac,
        string organizationId,
        RuleRecord rule,
        out string? identityProblem,
        IReportingRuleAuthorityValidator? reportingAuthorityValidator = null)
    {
        identityProblem = null;
        var designation = store.GetAutomationIdentityDesignation(organizationId);
        if (designation is null
            || !string.Equals(
                designation.ServiceIdentityId,
                rule.AutomationIdentityId,
                StringComparison.Ordinal))
        {
            identityProblem = "identity.not-designated";
            return "identity.not-designated";
        }

        identityProblem = ValidateIdentityForDesignation(
            rbac, organizationId, rule.AutomationIdentityId);
        if (identityProblem is not null)
        {
            return identityProblem;
        }

        var principal = new RbacPrincipal(
            RbacPrincipal.ServiceType,
            rule.AutomationIdentityId,
            null,
            organizationId);
        foreach (var action in rule.Actions)
        {
            var projectId = LiteralString(action.Target, "projectId");
            if (string.Equals(
                    action.Kind,
                    RuleCatalogue.ReportGenerateAction,
                    StringComparison.Ordinal))
            {
                if (reportingAuthorityValidator is null
                    || string.IsNullOrWhiteSpace(rule.ReportingAuthorityUserId))
                {
                    identityProblem = ReportingErrorCodes.GenerationForbidden;
                    return identityProblem;
                }

                var problem = reportingAuthorityValidator.ValidateAuthority(
                    organizationId, rule.ReportingAuthorityUserId!, projectId);
                if (problem is not null)
                {
                    identityProblem = problem;
                    return problem;
                }

                continue;
            }

            if (!CanPerformAction(
                    rbac, principal, organizationId, action.Kind, projectId,
                    out var reason, allowMappedProject: true))
            {
                identityProblem = reason;
                return reason;
            }
        }

        return null;
    }

    public static void EnsureRuleCanEnable(
        IOperationsStore store,
        RbacService rbac,
        string organizationId,
        RuleRecord rule,
        IReportingRuleAuthorityValidator? reportingAuthorityValidator = null)
    {
        var problem = ValidateRuleIdentity(
            store, rbac, organizationId, rule, out _, reportingAuthorityValidator);
        if (problem is not null)
        {
            var reportProblem = problem.StartsWith("report.", StringComparison.Ordinal)
                || problem.StartsWith("project.", StringComparison.Ordinal);
            var code = problem == "identity.not-designated"
                ? "operations.automation-identity-required"
                : reportProblem
                    ? problem
                    : "operations.automation-identity-invalid";
            throw new OperationsValidationException(
                problem == "identity.not-designated"
                    ? "The rule requires the matching designated active automation identity."
                    : reportProblem
                        ? "The stored human reporting authority is not permitted for the report action."
                        : "The designated automation identity is not sufficient for the rule actions.",
                code);
        }
    }

    public static bool CanPerformAction(
        RbacService rbac,
        RbacPrincipal principal,
        string organizationId,
        string actionKind,
        string? projectId,
        out string reasonCode,
        bool allowMappedProject = false,
        IReportingRuleAuthorityValidator? reportingAuthorityValidator = null,
        string? authorityUserId = null)
    {
        reasonCode = "permission.denied";
        if (!RuleCatalogue.IsValidActionKind(actionKind))
        {
            reasonCode = "action.unknown";
            return false;
        }

        if (string.Equals(
                actionKind,
                RuleCatalogue.ReportGenerateAction,
                StringComparison.Ordinal))
        {
            if (reportingAuthorityValidator is null
                || string.IsNullOrWhiteSpace(authorityUserId))
            {
                reasonCode = ReportingErrorCodes.GenerationForbidden;
                return false;
            }

            var problem = reportingAuthorityValidator.ValidateAuthority(
                organizationId, authorityUserId!, projectId);
            if (problem is not null)
            {
                reasonCode = problem;
                return false;
            }

            return true;
        }

        if (string.Equals(actionKind, "workflow.run.request", StringComparison.Ordinal))
        {
            if (string.IsNullOrWhiteSpace(projectId))
            {
                if (allowMappedProject
                    && rbac.HasAnyPermission(principal, RbacPermissions.WorkflowExecute))
                {
                    return true;
                }

                reasonCode = "target.missing";
                return false;
            }

            var project = rbac.GetProject(projectId);
            if (project is null
                || !string.Equals(
                    RbacService.EffectiveOrganizationId(project),
                    organizationId,
                    StringComparison.Ordinal))
            {
                reasonCode = "project.denied";
                return false;
            }

            if (!rbac.HasProjectPermission(principal, projectId, RbacPermissions.WorkflowExecute))
            {
                reasonCode = "project.denied";
                return false;
            }

            return true;
        }

        var permission = RequiredPermission(actionKind);
        if (permission is null || !rbac.HasAnyPermission(principal, permission))
        {
            reasonCode = permission is null ? "action.unknown" : "permission.denied";
            return false;
        }

        return true;
    }

    public static string? RequiredPermission(string actionKind) => actionKind switch
    {
        "work_item.create" or "work_item.update" or "work_item.transition"
            or "work_item.set_priority" or "work_item.set_due" =>
            RbacPermissions.OperationsWorkWrite,
        "work_item.assign" => RbacPermissions.OperationsWorkAssign,
        "event.emit" => RbacPermissions.OperationsWorkWrite,
        "operation.transition" or "record.update" or "record.transition"
            or "commitment.create" or "commitment.change_due"
            or "commitment.fulfill" or "commitment.cancel"
            => RbacPermissions.OperationsWrite,
        "workflow.run.request" => RbacPermissions.WorkflowExecute,
        "reservation.request" => RbacPermissions.OperationsReservationsWrite,
        _ => null,
    };

    private static string? LiteralString(
        IReadOnlyDictionary<string, JsonElement>? mappings,
        string key)
    {
        if (mappings is null
            || !mappings.TryGetValue(key, out var value)
            || value.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        return value.GetString();
    }
}
