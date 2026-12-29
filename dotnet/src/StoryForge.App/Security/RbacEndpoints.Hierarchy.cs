using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using StoryForge.App.Audit;
using StoryForge.Core.Organizations;

namespace StoryForge.App.Security;

internal static partial class RbacEndpoints
{
    private static void MapOrganizationHierarchy(
        WebApplication app,
        RbacService rbac,
        AuditTrail? audit)
    {
        app.MapPut(
            "/api/organizations/{organizationId}/parent",
            (string organizationId, OrganizationParentRequest request, HttpContext context) =>
            {
                if (AuditEndpointSupport.EnsureAvailable(audit) is { } unavailable)
                {
                    return unavailable;
                }

                if (!RbacEndpointSupport.IsHuman(context))
                {
                    return RbacEndpointSupport.Forbidden();
                }

                var principal = RbacEndpointSupport.Principal(context);
                if (principal is null)
                {
                    return Unauthorized();
                }

                var parentOrganizationId = (request.ParentOrganizationId ?? string.Empty).Trim();
                if (parentOrganizationId.Length == 0)
                {
                    return Results.BadRequest(new { error = "parentOrganizationId is required." });
                }

                var child = rbac.Store.GetOrganization(organizationId);
                if (child is null || !rbac.CanSeeOrganization(principal, organizationId))
                {
                    return OrganizationNotFound(organizationId);
                }

                if (!rbac.HasOrganizationPermission(
                        principal,
                        organizationId,
                        RbacPermissions.OrganizationUpdate))
                {
                    return RbacEndpointSupport.Forbidden();
                }

                if (!string.IsNullOrWhiteSpace(principal.OrganizationId))
                {
                    return RbacEndpointSupport.Forbidden();
                }

                if (string.Equals(
                        organizationId,
                        OrganizationIds.LocalOrganization,
                        StringComparison.Ordinal))
                {
                    return Results.BadRequest(new
                    {
                        error = "The local organization cannot have a parent.",
                    });
                }

                if (string.Equals(parentOrganizationId, organizationId, StringComparison.Ordinal))
                {
                    return Results.BadRequest(new
                    {
                        error = "An organization cannot be its own parent.",
                    });
                }

                var parent = rbac.Store.GetOrganization(parentOrganizationId);
                if (parent is null)
                {
                    return OrganizationNotFound(parentOrganizationId);
                }

                if (string.Equals(parent.Status, "removed", StringComparison.Ordinal))
                {
                    return Results.Conflict(new
                    {
                        error = "The proposed parent organization is removed.",
                    });
                }

                if (!rbac.CanSeeOrganization(principal, parentOrganizationId))
                {
                    return OrganizationNotFound(parentOrganizationId);
                }

                if (!rbac.HasOrganizationPermission(
                        principal,
                        parentOrganizationId,
                        RbacPermissions.OrganizationUpdate))
                {
                    return RbacEndpointSupport.Forbidden();
                }

                OrganizationParentChange? change;
                try
                {
                    change = rbac.Store.SetOrganizationParentChange(
                        organizationId,
                        parentOrganizationId);
                }
                catch (ArgumentException exception)
                {
                    return Results.BadRequest(new { error = exception.Message });
                }
                catch (InvalidOperationException exception)
                {
                    return Results.Conflict(new { error = exception.Message });
                }

                if (change is null)
                {
                    return OrganizationNotFound(organizationId);
                }

                var updated = change.Organization;
                var previousParentOrganizationId = change.PreviousParentOrganizationId;
                AuditEndpointSupport.Record(
                    context,
                    audit,
                    "organization.parent.changed",
                    "administration",
                    "set_parent",
                    "success",
                    "info",
                    "organization",
                    organizationId,
                    new
                    {
                        childOrganizationId = organizationId,
                        previousParentOrganizationId,
                        newParentOrganizationId = updated.ParentOrganizationId,
                        outcome = "success",
                    },
                    rollback: () => rbac.Store.RestoreOrganizationParent(
                        organizationId,
                        previousParentOrganizationId));
                return Results.Ok(OrganizationDto(rbac, principal, updated));
            });

        app.MapDelete(
            "/api/organizations/{organizationId}/parent",
            (string organizationId, HttpContext context) =>
            {
                if (AuditEndpointSupport.EnsureAvailable(audit) is { } unavailable)
                {
                    return unavailable;
                }

                if (!RbacEndpointSupport.IsHuman(context))
                {
                    return RbacEndpointSupport.Forbidden();
                }

                var principal = RbacEndpointSupport.Principal(context);
                if (principal is null)
                {
                    return Unauthorized();
                }

                var child = rbac.Store.GetOrganization(organizationId);
                if (child is null || !rbac.CanSeeOrganization(principal, organizationId))
                {
                    return OrganizationNotFound(organizationId);
                }

                if (!rbac.HasOrganizationPermission(
                        principal,
                        organizationId,
                        RbacPermissions.OrganizationUpdate))
                {
                    return RbacEndpointSupport.Forbidden();
                }

                OrganizationParentChange? change;
                try
                {
                    change = rbac.Store.ClearOrganizationParentChange(organizationId);
                }
                catch (InvalidOperationException exception)
                {
                    return Results.Conflict(new { error = exception.Message });
                }

                if (change is null)
                {
                    return OrganizationNotFound(organizationId);
                }

                var updated = change.Organization;
                if (change.Changed)
                {
                    var previousParentOrganizationId = change.PreviousParentOrganizationId;
                    AuditEndpointSupport.Record(
                        context,
                        audit,
                        "organization.parent.changed",
                        "administration",
                        "clear_parent",
                        "success",
                        "info",
                        "organization",
                        organizationId,
                        new
                        {
                            childOrganizationId = organizationId,
                            previousParentOrganizationId,
                            newParentOrganizationId = (string?)null,
                            outcome = "success",
                        },
                        rollback: () => rbac.Store.RestoreOrganizationParent(
                            organizationId,
                            previousParentOrganizationId));
                }

                return Results.Ok(OrganizationDto(rbac, principal, updated));
            });

        app.MapGet(
            "/api/organizations/{organizationId}/children",
            (string organizationId, HttpContext context) =>
            {
                var principal = RbacEndpointSupport.Principal(context);
                if (principal is null)
                {
                    return Unauthorized();
                }

                var organization = rbac.Store.GetOrganization(organizationId);
                if (organization is null || !rbac.CanSeeOrganization(principal, organizationId))
                {
                    return OrganizationNotFound(organizationId);
                }

                if (!rbac.HasOrganizationPermission(
                        principal,
                        organizationId,
                        RbacPermissions.OrganizationRead))
                {
                    return RbacEndpointSupport.Forbidden();
                }

                var children = rbac.Store.ListChildOrganizations(organizationId)
                    .Select(child => new
                    {
                        organizationId = child.OrganizationId,
                        name = child.Name,
                        status = child.Status,
                    })
                    .ToArray();
                return Results.Ok(new { organizationId, children });
            });
    }
}
