namespace CronusFlow.App.Security;

/// <summary>
/// Organization-scoped database management route policies. Every route is
/// human-only in the first slice; databases.execute stays an internal check and
/// has no public execution route.
/// </summary>
internal static partial class RbacRoutePolicy
{
    private static void AddDatabaseRoutes(Dictionary<string, RbacRequirement> map)
    {
        void Route(string method, string pattern, string permission) =>
            map[Key(method, pattern)] = new RbacRequirement(
                RbacScopeKind.Organization,
                permission,
                HumanOnly: true);

        Route("GET", "/api/organizations/{organizationId}/databases/connections",
            RbacPermissions.DatabasesRead);
        Route("POST", "/api/organizations/{organizationId}/databases/connections",
            RbacPermissions.DatabasesManage);
        Route("GET", "/api/organizations/{organizationId}/databases/connections/{connectionId}",
            RbacPermissions.DatabasesRead);
        Route("PATCH", "/api/organizations/{organizationId}/databases/connections/{connectionId}",
            RbacPermissions.DatabasesManage);
        Route("DELETE", "/api/organizations/{organizationId}/databases/connections/{connectionId}",
            RbacPermissions.DatabasesManage);
        Route("GET", "/api/organizations/{organizationId}/databases/connections/{connectionId}/secret",
            RbacPermissions.DatabasesRead);
        Route("PUT", "/api/organizations/{organizationId}/databases/connections/{connectionId}/secret",
            RbacPermissions.DatabasesManage);
        Route("DELETE", "/api/organizations/{organizationId}/databases/connections/{connectionId}/secret",
            RbacPermissions.DatabasesManage);
        Route("POST", "/api/organizations/{organizationId}/databases/connections/{connectionId}/verify",
            RbacPermissions.DatabasesManage);
        Route("GET", "/api/organizations/{organizationId}/databases/connections/{connectionId}/schema",
            RbacPermissions.DatabasesRead);
        Route("GET", "/api/organizations/{organizationId}/databases/queries",
            RbacPermissions.DatabasesRead);
        Route("POST", "/api/organizations/{organizationId}/databases/queries",
            RbacPermissions.DatabasesManage);
        Route("GET", "/api/organizations/{organizationId}/databases/queries/{queryId}",
            RbacPermissions.DatabasesRead);
        Route("PATCH", "/api/organizations/{organizationId}/databases/queries/{queryId}",
            RbacPermissions.DatabasesManage);
        Route("DELETE", "/api/organizations/{organizationId}/databases/queries/{queryId}",
            RbacPermissions.DatabasesManage);
        Route("POST", "/api/organizations/{organizationId}/databases/queries/{queryId}/versions",
            RbacPermissions.DatabasesManage);
        Route("GET", "/api/organizations/{organizationId}/databases/queries/{queryId}/versions/{version:int}",
            RbacPermissions.DatabasesRead);
        Route("PUT", "/api/organizations/{organizationId}/databases/queries/{queryId}/versions/{version:int}",
            RbacPermissions.DatabasesManage);
        Route("POST", "/api/organizations/{organizationId}/databases/queries/{queryId}/versions/{version:int}/publish",
            RbacPermissions.DatabasesManage);
        Route("POST", "/api/organizations/{organizationId}/databases/queries/{queryId}/versions/{version:int}/archive",
            RbacPermissions.DatabasesManage);
        Route("POST", "/api/organizations/{organizationId}/databases/queries/{queryId}/versions/{version:int}/test",
            RbacPermissions.DatabasesManage);
    }
}
