using Microsoft.AspNetCore.Http;

namespace StoryForge.App.Security;

/// <summary>Handler-side authorization helpers for body-based and ambiguous resources.</summary>
internal static class RbacEndpointSupport
{
    public static AuthIdentity? Identity(HttpContext context) =>
        context.Items["storivara.identity"] as AuthIdentity;

    public static bool IsHuman(HttpContext context) =>
        Identity(context) is { PrincipalType: RbacPrincipal.HumanType };

    public static string? UserId(HttpContext context) =>
        IsHuman(context) ? Identity(context)?.UserId : null;

    public static RbacPrincipal? Principal(HttpContext context) =>
        Identity(context) is { } identity ? RbacPrincipal.From(identity) : null;

    public static IResult Forbidden() =>
        Results.Json(
            new { error = "You do not have permission to perform this action." },
            statusCode: StatusCodes.Status403Forbidden);

    public static IResult NotFound(string message) =>
        Results.NotFound(new { error = message });

    public static IResult? RequireOrganization(
        HttpContext context,
        RbacService rbac,
        string? organizationId,
        string permission)
    {
        if (Principal(context) is not { } principal)
        {
            return Results.Json(
                new { error = "Authentication required." },
                statusCode: StatusCodes.Status401Unauthorized);
        }

        var organization = string.IsNullOrWhiteSpace(organizationId)
            ? null
            : rbac.Store.GetOrganization(organizationId);
        if (organization is null
            || !rbac.CanSeeOrganization(principal, organization.OrganizationId))
        {
            return Results.NotFound(new
            {
                error = $"Organization '{organizationId}' was not found.",
            });
        }

        if (!rbac.HasOrganizationPermission(
                principal,
                organization.OrganizationId,
                permission))
        {
            return Forbidden();
        }

        return null;
    }

    public static IResult? RequireProject(
        HttpContext context,
        RbacService rbac,
        string? projectId,
        string permission)
    {
        if (Principal(context) is not { } principal)
        {
            return Results.Json(
                new { error = "Authentication required." },
                statusCode: StatusCodes.Status401Unauthorized);
        }

        var project = rbac.GetProject(projectId ?? string.Empty);
        if (project is null || !rbac.IsProjectVisible(principal, project))
        {
            return Results.NotFound(new
            {
                error = $"Project '{projectId}' was not found.",
            });
        }

        if (!rbac.HasProjectPermission(principal, project, permission))
        {
            return Forbidden();
        }

        return null;
    }

    public static IResult? ResolveOrganizationForCreate(
        HttpContext context,
        RbacService rbac,
        string? requestedOrganizationId,
        out string organizationId)
    {
        organizationId = string.Empty;
        if (Principal(context) is not { } principal)
        {
            return Results.Json(
                new { error = "Authentication required." },
                statusCode: StatusCodes.Status401Unauthorized);
        }

        var activeOrganizationId = rbac.EffectiveActiveOrganizationId(principal);
        if (!string.IsNullOrWhiteSpace(requestedOrganizationId))
        {
            if (RequireOrganization(
                    context,
                    rbac,
                    requestedOrganizationId,
                    RbacPermissions.ProjectCreate) is { } problem)
            {
                return problem;
            }

            if (activeOrganizationId is not null
                && !string.Equals(
                    requestedOrganizationId.Trim(),
                    activeOrganizationId,
                    StringComparison.Ordinal))
            {
                return Results.BadRequest(new
                {
                    error = "organizationId must match the active organization.",
                });
            }

            organizationId = requestedOrganizationId.Trim();
            return null;
        }

        if (activeOrganizationId is null
            || !rbac.HasOrganizationPermission(
                principal,
                activeOrganizationId,
                RbacPermissions.ProjectCreate))
        {
            return Forbidden();
        }

        organizationId = activeOrganizationId;
        return null;
    }

    public static string? OwnerIdOf(AuthIdentity? identity) =>
        identity is null
            ? null
            : string.Equals(identity.PrincipalType, RbacPrincipal.ServiceType,
                StringComparison.Ordinal)
                ? identity.DelegatedByUserId
                : identity.UserId;

    public static string? ExecutingServiceIdOf(AuthIdentity? identity) =>
        identity is not null
        && string.Equals(identity.PrincipalType, RbacPrincipal.ServiceType, StringComparison.Ordinal)
            ? identity.ServiceIdentityId
            : null;

    public static RunAgentAttribution RunAgentAttributionOf(
        RbacService? rbac,
        AuthIdentity? identity)
    {
        if (rbac is null
            || identity is null
            || string.IsNullOrWhiteSpace(identity.AgentId)
            || string.IsNullOrWhiteSpace(identity.ServiceIdentityId))
        {
            return RunAgentAttribution.Empty;
        }

        var agent = rbac.Store.GetAgentByServiceIdentityId(identity.ServiceIdentityId);
        if (agent is null
            || !string.Equals(agent.AgentId, identity.AgentId, StringComparison.Ordinal))
        {
            return RunAgentAttribution.Empty;
        }

        return new RunAgentAttribution(
            agent.AgentId,
            agent.Name,
            agent.CurrentInstructionRevision,
            agent.InstructionsSha256);
    }
}

public sealed record RunAgentAttribution(
    string? AgentId,
    string? AgentName,
    int? InstructionRevision,
    string? InstructionsSha256)
{
    public static readonly RunAgentAttribution Empty = new(null, null, null, null);
}
