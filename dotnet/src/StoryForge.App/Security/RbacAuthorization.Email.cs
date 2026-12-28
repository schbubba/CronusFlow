namespace StoryForge.App.Security;

/// <summary>
/// Email route policies. Every email route is human-only, scoped to the
/// active organization and denied by default when unregistered. Handlers check
/// the exact permission on the active organization and never role names.
/// </summary>
internal static partial class RbacRoutePolicy
{
    private static void AddEmailRoutes(Dictionary<string, RbacRequirement> map)
    {
        void Route(string method, string pattern, string permission) =>
            map[Key(method, pattern)] = new RbacRequirement(
                RbacScopeKind.ActiveOrganization,
                permission,
                HumanOnly: true);

        Route("GET", "/api/email/overview", RbacPermissions.EmailRead);
        Route("GET", "/api/email/connections", RbacPermissions.EmailRead);
        Route("POST", "/api/email/connections", RbacPermissions.EmailConnectionsManage);
        Route("GET", "/api/email/connections/{connectionId}", RbacPermissions.EmailRead);
        Route("PATCH", "/api/email/connections/{connectionId}",
            RbacPermissions.EmailConnectionsManage);
        Route("DELETE", "/api/email/connections/{connectionId}",
            RbacPermissions.EmailConnectionsManage);
        Route("GET", "/api/email/connections/{connectionId}/secret", RbacPermissions.EmailRead);
        Route("PUT", "/api/email/connections/{connectionId}/secret",
            RbacPermissions.EmailConnectionsManage);
        Route("DELETE", "/api/email/connections/{connectionId}/secret",
            RbacPermissions.EmailConnectionsManage);
        Route("PUT", "/api/email/connections/{connectionId}/projects/{projectId}",
            RbacPermissions.EmailConnectionsManage);
        Route("DELETE", "/api/email/connections/{connectionId}/projects/{projectId}",
            RbacPermissions.EmailConnectionsManage);
    }
}
