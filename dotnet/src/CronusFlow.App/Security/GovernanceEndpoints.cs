using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using CronusFlow.App.Audit;
using CronusFlow.Data;
using CronusFlow.Organization;
using CronusFlow.Organization.Data;

namespace CronusFlow.App.Security;

internal sealed record GovernanceRoleCreateRequest(
    string? Code,
    string? Name,
    string? Description,
    string? ScopeKind,
    string? SourceTemplateVersionId,
    string? SourceTemplateElementKey);

internal sealed record GovernanceArchiveRequest(int? ExpectedRowVersion);

internal sealed record GovernanceRoleAuthorityBindingRequest(
    string? AuthorityId,
    string? ConstraintJson);

internal sealed record GovernanceRoleAuthoritiesReplaceRequest(
    IReadOnlyList<GovernanceRoleAuthorityBindingRequest>? Authorities);

internal sealed record GovernanceRoleResponsibilitiesReplaceRequest(
    IReadOnlyList<string>? ResponsibilityIds);

internal sealed record GovernanceRoleAssignmentCreateRequest(
    string? OrgRoleId,
    string? HolderKind,
    string? HumanMemberId,
    string? AgentId,
    string? ScopeKind,
    string? ScopeUnitId,
    string? EffectiveFrom,
    string? EffectiveTo,
    string? Notes);

internal sealed record GovernanceRoleAssignmentEndRequest(
    string? EffectiveTo,
    int? ExpectedRowVersion,
    string? Reason);

internal sealed record GovernanceResponsibilityCreateRequest(
    string? Code,
    string? Title,
    string? Description,
    string? Category);

internal sealed record GovernanceResponsibilityAssignmentCreateRequest(
    string? ResponsibilityId,
    string? TargetKind,
    string? OrgRoleId,
    string? ScopeUnitId,
    string? PositionId,
    string? HumanMemberId,
    string? AgentId,
    string? EffectiveFrom,
    string? EffectiveTo,
    string? Source);

internal sealed record GovernanceResponsibilityAssignmentEndRequest(
    string? EffectiveTo,
    int? ExpectedRowVersion);

internal sealed record GovernanceAuthorityCreateRequest(
    string? AuthorityCode,
    string? Title,
    string? Description,
    string? ActionScope,
    bool? RequiresHuman,
    bool? IncludeAncestorUnitScopes);

internal sealed record GovernanceAuthorityCheckApiRequest(
    string? ActorKind,
    string? ActorId,
    string? AuthorityCode,
    string? TargetKind,
    string? TargetUnitId,
    string? ConstraintsJson,
    string? AsOfDate);

/// <summary>Additive organizational role, responsibility and authority routes.</summary>
internal static partial class GovernanceEndpoints
{
    private const string Org = "/api/organizations/{organizationId}";

    public static void Map(
        WebApplication app,
        RbacService rbac,
        AuditTrail? audit)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(rbac);

        MapOrganizationalRoles(app, rbac, audit);
        MapResponsibilities(app, rbac, audit);
        MapAuthorities(app, rbac, audit);
    }

    private static IResult? Require(
        HttpContext context,
        RbacService rbac,
        string organizationId,
        string permission,
        bool humanOnly = false)
    {
        if (RbacEndpointSupport.RequireOrganization(
                context,
                rbac,
                organizationId,
                permission) is { } failure)
        {
            return failure;
        }

        if (humanOnly && !RbacEndpointSupport.IsHuman(context))
        {
            return RbacEndpointSupport.Forbidden();
        }

        return null;
    }

    private static void Scope(
        OrganizationDbContext organizationDb,
        string organizationId) =>
        organizationDb.UseScope(DataScope.ForOrganization(organizationId));

    private static string PrincipalId(HttpContext context)
    {
        var identity = RbacEndpointSupport.Identity(context);
        if (identity is null)
        {
            return "unknown";
        }

        return RbacEndpointSupport.OwnerIdOf(identity)
            ?? identity.ServiceIdentityId
            ?? identity.UserId
            ?? identity.Actor;
    }

    private static async Task<IResult> ExecuteAsync(Func<Task<IResult>> action)
    {
        try
        {
            return await action().ConfigureAwait(false);
        }
        catch (OrganizationException exception)
        {
            return Results.Json(
                new { error = exception.Message, code = exception.Code },
                statusCode: exception.StatusCode);
        }
        catch (AuditUnavailableException)
        {
            return AuditEndpointSupport.Unavailable();
        }
    }

    private static void RecordGovernanceEvent(
        HttpContext context,
        AuditTrail? audit,
        OrganizationGovernanceDomainEvent domainEvent)
    {
        AuditEndpointSupport.Record(
            context,
            audit,
            domainEvent.EventType,
            "workforce",
            domainEvent.Action,
            "success",
            "info",
            domainEvent.EntityType,
            domainEvent.EntityId,
            new
            {
                organizationId = domainEvent.OrganizationId,
                entityType = domainEvent.EntityType,
                entityId = domainEvent.EntityId,
                action = domainEvent.Action,
                actorPrincipalId = domainEvent.ActorPrincipalId,
                outcome = "success",
            },
            domainEvent.Reason,
            organizationId: domainEvent.OrganizationId);
    }

    private static bool TryParseDate(string? value, out DateOnly date) =>
        DateOnly.TryParseExact(
            value?.Trim(),
            "yyyy-MM-dd",
            System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None,
            out date);

    private static bool TryRequiredDate(
        string? value,
        string field,
        out DateOnly date,
        out IResult? error)
    {
        if (TryParseDate(value, out date))
        {
            error = null;
            return true;
        }

        error = Results.BadRequest(new
        {
            error = $"{field} must be a date in YYYY-MM-DD format.",
        });
        return false;
    }

    private static bool TryOptionalDate(
        string? value,
        string field,
        out DateOnly? date,
        out IResult? error)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            date = null;
            error = null;
            return true;
        }

        if (TryParseDate(value, out var parsed))
        {
            date = parsed;
            error = null;
            return true;
        }

        date = null;
        error = Results.BadRequest(new
        {
            error = $"{field} must be a date in YYYY-MM-DD format.",
        });
        return false;
    }

    private static IResult? RequireAudit(AuditTrail? audit) =>
        AuditEndpointSupport.EnsureAvailable(audit);

    private static IResult? RequireRowVersion(int? expectedRowVersion) =>
        expectedRowVersion is null
            ? Results.BadRequest(new { error = "expectedRowVersion is required." })
            : null;


    private static IResult NotFound(string kind, string id) =>
        Results.NotFound(new
        {
            error = $"The {kind} '{id}' was not found.",
            code = GovernanceErrorCodes.NotFound,
        });

    private static object RoleDto(OrganizationalRoleRecord role) => new
    {
        orgRoleId = role.OrgRoleId,
        organizationId = role.OrganizationId,
        code = role.Code,
        name = role.Name,
        description = role.Description,
        scopeKind = role.ScopeKind,
        status = role.Status,
        sourceTemplateVersionId = role.SourceTemplateVersionId,
        sourceTemplateElementKey = role.SourceTemplateElementKey,
        createdAt = role.CreatedAt,
        updatedAt = role.UpdatedAt,
        rowVersion = role.RowVersion,
    };

    private static object RoleAuthorityDto(RoleAuthorityRecord binding) => new
    {
        orgRoleId = binding.OrgRoleId,
        authorityId = binding.AuthorityId,
        organizationId = binding.OrganizationId,
        constraintJson = binding.ConstraintJson,
        createdAt = binding.CreatedAt,
    };

    private static object RoleResponsibilityDto(RoleResponsibilityRecord binding) => new
    {
        orgRoleId = binding.OrgRoleId,
        responsibilityId = binding.ResponsibilityId,
        organizationId = binding.OrganizationId,
        createdAt = binding.CreatedAt,
    };

    private static object RoleAssignmentDto(OrganizationalRoleAssignmentRecord assignment) => new
    {
        assignmentId = assignment.AssignmentId,
        organizationId = assignment.OrganizationId,
        orgRoleId = assignment.OrgRoleId,
        holderKind = assignment.HolderKind,
        humanMemberId = assignment.HumanMemberId,
        agentId = assignment.AgentId,
        scopeKind = assignment.ScopeKind,
        scopeUnitId = assignment.ScopeUnitId,
        effectiveFrom = assignment.EffectiveFrom,
        effectiveTo = assignment.EffectiveTo,
        status = assignment.Status,
        assignedByPrincipalId = assignment.AssignedByPrincipalId,
        notes = assignment.Notes,
        createdAt = assignment.CreatedAt,
        updatedAt = assignment.UpdatedAt,
        rowVersion = assignment.RowVersion,
    };

    private static object ResponsibilityDto(ResponsibilityDefinitionRecord responsibility) => new
    {
        responsibilityId = responsibility.ResponsibilityId,
        organizationId = responsibility.OrganizationId,
        code = responsibility.Code,
        title = responsibility.Title,
        description = responsibility.Description,
        category = responsibility.Category,
        status = responsibility.Status,
        createdAt = responsibility.CreatedAt,
        updatedAt = responsibility.UpdatedAt,
        rowVersion = responsibility.RowVersion,
    };

    private static object ResponsibilityAssignmentDto(ResponsibilityAssignmentRecord assignment) => new
    {
        assignmentId = assignment.AssignmentId,
        organizationId = assignment.OrganizationId,
        responsibilityId = assignment.ResponsibilityId,
        targetKind = assignment.TargetKind,
        orgRoleId = assignment.OrgRoleId,
        scopeUnitId = assignment.ScopeUnitId,
        positionId = assignment.PositionId,
        humanMemberId = assignment.HumanMemberId,
        agentId = assignment.AgentId,
        effectiveFrom = assignment.EffectiveFrom,
        effectiveTo = assignment.EffectiveTo,
        status = assignment.Status,
        source = assignment.Source,
        createdAt = assignment.CreatedAt,
        updatedAt = assignment.UpdatedAt,
        rowVersion = assignment.RowVersion,
    };

    private static object AuthorityDto(ApprovalAuthorityRecord authority) => new
    {
        authorityId = authority.AuthorityId,
        organizationId = authority.OrganizationId,
        authorityCode = authority.AuthorityCode,
        title = authority.Title,
        description = authority.Description,
        actionScope = authority.ActionScope,
        requiresHuman = authority.RequiresHuman,
        includeAncestorUnitScopes = authority.IncludeAncestorUnitScopes,
        status = authority.Status,
        createdAt = authority.CreatedAt,
        updatedAt = authority.UpdatedAt,
        rowVersion = authority.RowVersion,
    };
}
