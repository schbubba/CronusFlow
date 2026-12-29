namespace StoryForge.App.Security;

/// <summary>
/// Organization structure route policies. Read routes require the organization
/// scope and organization.structure.read. Unit and relationship mutations are
/// human-only and require organization.structure.manage. Handlers arrive with
/// later slices; an unregistered structure route or method stays denied by
/// default.
/// </summary>
internal static partial class RbacRoutePolicy
{
    private static void AddOrganizationStructureRoutes(Dictionary<string, RbacRequirement> map)
    {
        void Route(
            string method,
            string pattern,
            string permission,
            bool humanOnly = false) =>
            map[Key(method, pattern)] = new RbacRequirement(
                RbacScopeKind.Organization,
                permission,
                humanOnly);

        // Units.
        Route(
            "GET",
            "/api/organizations/{organizationId}/units",
            RbacPermissions.OrganizationStructureRead);
        Route(
            "POST",
            "/api/organizations/{organizationId}/units",
            RbacPermissions.OrganizationStructureManage,
            humanOnly: true);
        Route(
            "GET",
            "/api/organizations/{organizationId}/units/tree",
            RbacPermissions.OrganizationStructureRead);
        Route(
            "GET",
            "/api/organizations/{organizationId}/units/{unitId}",
            RbacPermissions.OrganizationStructureRead);
        Route(
            "PATCH",
            "/api/organizations/{organizationId}/units/{unitId}",
            RbacPermissions.OrganizationStructureManage,
            humanOnly: true);
        Route(
            "POST",
            "/api/organizations/{organizationId}/units/{unitId}/move",
            RbacPermissions.OrganizationStructureManage,
            humanOnly: true);
        Route(
            "POST",
            "/api/organizations/{organizationId}/units/{unitId}/archive",
            RbacPermissions.OrganizationStructureManage,
            humanOnly: true);
        Route(
            "GET",
            "/api/organizations/{organizationId}/units/{unitId}/history",
            RbacPermissions.OrganizationStructureRead);

        // Separate-organization relationships.
        Route(
            "GET",
            "/api/organizations/{organizationId}/relationships",
            RbacPermissions.OrganizationStructureRead);
        Route(
            "POST",
            "/api/organizations/{organizationId}/relationships",
            RbacPermissions.OrganizationStructureManage,
            humanOnly: true);
        Route(
            "DELETE",
            "/api/organizations/{organizationId}/relationships",
            RbacPermissions.OrganizationStructureManage,
            humanOnly: true);
    }
}
