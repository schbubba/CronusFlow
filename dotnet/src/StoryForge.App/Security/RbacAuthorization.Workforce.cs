namespace StoryForge.App.Security;

/// <summary>
/// Workforce, governance and template route policies. Handlers arrive with
/// later slices; manage routes are human-only and unregistered routes stay
/// denied by default.
/// </summary>
internal static partial class RbacRoutePolicy
{
    private static void AddWorkforceRoutes(Dictionary<string, RbacRequirement> map)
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

        const string org = "/api/organizations/{organizationId}";

        // Human workforce.
        Route("GET", org + "/workforce/members", RbacPermissions.WorkforceRead);
        Route("POST", org + "/workforce/members", RbacPermissions.WorkforceManage, humanOnly: true);
        Route("GET", org + "/workforce/members/{memberId}", RbacPermissions.WorkforceRead);
        Route("PATCH", org + "/workforce/members/{memberId}", RbacPermissions.WorkforceManage, humanOnly: true);
        Route("POST", org + "/workforce/members/{memberId}/link-user", RbacPermissions.WorkforceManage, humanOnly: true);
        Route("GET", org + "/workforce/members/{memberId}/engagements", RbacPermissions.WorkforceRead);
        Route("POST", org + "/workforce/members/{memberId}/engagements", RbacPermissions.WorkforceManage, humanOnly: true);
        Route("GET", org + "/workforce/members/{memberId}/contacts", RbacPermissions.WorkforceRead);
        Route("POST", org + "/workforce/members/{memberId}/contacts", RbacPermissions.WorkforceManage, humanOnly: true);

        // AI workforce.
        Route("GET", org + "/workforce/agents", RbacPermissions.WorkforceRead);
        Route("POST", org + "/workforce/agents", RbacPermissions.WorkforceManage, humanOnly: true);
        Route("GET", org + "/workforce/agents/{agentId}", RbacPermissions.WorkforceRead);
        Route("PATCH", org + "/workforce/agents/{agentId}", RbacPermissions.WorkforceManage, humanOnly: true);
        Route("POST", org + "/workforce/agents/{agentId}/suspend", RbacPermissions.WorkforceManage, humanOnly: true);
        Route("POST", org + "/workforce/agents/{agentId}/resume", RbacPermissions.WorkforceManage, humanOnly: true);
        Route("POST", org + "/workforce/agents/{agentId}/retire", RbacPermissions.WorkforceManage, humanOnly: true);
        Route("POST", org + "/workforce/agents/{agentId}/replace", RbacPermissions.WorkforceManage, humanOnly: true);
        Route("GET", org + "/workforce/agents/{agentId}/lifecycle-events", RbacPermissions.WorkforceRead);
        Route("GET", org + "/workforce/agents/{agentId}/capabilities", RbacPermissions.WorkforceRead);
        Route("POST", org + "/workforce/agents/{agentId}/capabilities", RbacPermissions.WorkforceManage, humanOnly: true);
        Route("GET", org + "/workforce/agents/{agentId}/service-bindings", RbacPermissions.WorkforceRead);
        Route("POST", org + "/workforce/agents/{agentId}/service-bindings", RbacPermissions.WorkforceManage, humanOnly: true);
        Route("DELETE", org + "/workforce/agents/{agentId}/service-bindings/{bindingId}", RbacPermissions.WorkforceManage, humanOnly: true);

        // Job definitions.
        Route("GET", org + "/workforce/job-definitions", RbacPermissions.WorkforceRead);
        Route("POST", org + "/workforce/job-definitions", RbacPermissions.WorkforceManage, humanOnly: true);
        Route("GET", org + "/workforce/job-definitions/{jobDefinitionId}", RbacPermissions.WorkforceRead);
        Route("PATCH", org + "/workforce/job-definitions/{jobDefinitionId}", RbacPermissions.WorkforceManage, humanOnly: true);
        Route("GET", org + "/workforce/job-definitions/{jobDefinitionId}/versions", RbacPermissions.WorkforceRead);
        Route("POST", org + "/workforce/job-definitions/{jobDefinitionId}/versions", RbacPermissions.WorkforceManage, humanOnly: true);
        Route("PATCH", org + "/workforce/job-definitions/{jobDefinitionId}/versions/{jobVersionId}", RbacPermissions.WorkforceManage, humanOnly: true);
        Route("POST", org + "/workforce/job-definitions/{jobDefinitionId}/versions/{jobVersionId}/publish", RbacPermissions.WorkforceManage, humanOnly: true);
        Route("POST", org + "/workforce/job-definitions/{jobDefinitionId}/versions/{jobVersionId}/end", RbacPermissions.WorkforceManage, humanOnly: true);

        // Governance.
        Route("GET", org + "/governance/authorities", RbacPermissions.GovernanceManage, humanOnly: true);
        Route("POST", org + "/governance/authority-check", RbacPermissions.GovernanceManage, humanOnly: true);

        // Organization templates.
        Route("GET", org + "/templates", RbacPermissions.OrganizationTemplateRead);
        Route("POST", org + "/templates", RbacPermissions.OrganizationTemplateManage, humanOnly: true);
        Route("GET", org + "/templates/{templateId}", RbacPermissions.OrganizationTemplateRead);
        Route("PATCH", org + "/templates/{templateId}", RbacPermissions.OrganizationTemplateManage, humanOnly: true);
        Route("GET", org + "/templates/{templateId}/versions", RbacPermissions.OrganizationTemplateRead);
        Route("POST", org + "/templates/{templateId}/versions", RbacPermissions.OrganizationTemplateManage, humanOnly: true);
        Route("POST", org + "/templates/{templateId}/versions/{templateVersionId}/publish", RbacPermissions.OrganizationTemplateManage, humanOnly: true);
        Route("POST", org + "/templates/{templateId}/instantiate/preview", RbacPermissions.OrganizationTemplateManage, humanOnly: true);
        Route("POST", org + "/templates/{templateId}/instantiate/apply", RbacPermissions.OrganizationTemplateManage, humanOnly: true);
    }
}
