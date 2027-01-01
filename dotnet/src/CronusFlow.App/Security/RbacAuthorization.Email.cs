namespace CronusFlow.App.Security;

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
        Route("POST", "/api/email/connections/{connectionId}/verify",
            RbacPermissions.EmailConnectionsManage);
        Route("POST", "/api/email/connections/{provider}/start",
            RbacPermissions.EmailConnectionsManage);
        Route("GET", "/api/email/connections/{provider}/callback",
            RbacPermissions.EmailConnectionsManage);
        Route("GET", "/api/email/inbound-bindings", RbacPermissions.EmailRead);
        Route("POST", "/api/email/inbound-bindings", RbacPermissions.EmailConnectionsManage);
        Route("GET", "/api/email/inbound-bindings/{bindingId}", RbacPermissions.EmailRead);
        Route("PATCH", "/api/email/inbound-bindings/{bindingId}",
            RbacPermissions.EmailConnectionsManage);
        Route("DELETE", "/api/email/inbound-bindings/{bindingId}",
            RbacPermissions.EmailConnectionsManage);
        Route("GET", "/api/email/inbound-receipts", RbacPermissions.EmailRead);
        Route("GET", "/api/email/inbound-triggers", RbacPermissions.EmailRead);
        Route("GET", "/api/email/inbound-quarantine", RbacPermissions.EmailRead);
        Route("POST", "/api/email/inbound-receipts/{receiptId}/release",
            RbacPermissions.EmailConnectionsManage);
        Route("POST", "/api/email/inbound-receipts/{receiptId}/reject",
            RbacPermissions.EmailConnectionsManage);
        Route("POST", "/api/email/inbound-triggers/{triggerId}/retry",
            RbacPermissions.EmailWrite);
        Route("GET", "/api/email/drafts", RbacPermissions.EmailRead);
        Route("POST", "/api/email/drafts", RbacPermissions.EmailWrite);
        Route("GET", "/api/email/drafts/{draftId}", RbacPermissions.EmailRead);
        Route("PATCH", "/api/email/drafts/{draftId}", RbacPermissions.EmailWrite);
        Route("POST", "/api/email/drafts/{draftId}/submit", RbacPermissions.EmailWrite);
        Route("POST", "/api/email/drafts/{draftId}/approve", RbacPermissions.EmailSend);
        Route("POST", "/api/email/drafts/{draftId}/reject", RbacPermissions.EmailSend);
        Route("POST", "/api/email/drafts/{draftId}/cancel", RbacPermissions.EmailWrite);
        Route("GET", "/api/email/sends", RbacPermissions.EmailRead);
        Route("GET", "/api/email/sends/{sendId}", RbacPermissions.EmailRead);
        Route("POST", "/api/email/sends/{sendId}/retry", RbacPermissions.EmailSend);
        Route("GET", "/api/email/send-exceptions", RbacPermissions.EmailRead);
        Route("POST", "/api/email/send-exceptions/{exceptionId}/resolve",
            RbacPermissions.EmailSend);
    }
}
