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
        Route("POST", org + "/workforce/members/{memberId}/end", RbacPermissions.WorkforceManage, humanOnly: true);
        Route("POST", org + "/workforce/members/{memberId}/link-user", RbacPermissions.WorkforceManage, humanOnly: true);
        Route("GET", org + "/workforce/members/{memberId}/engagements", RbacPermissions.WorkforceRead);
        Route("POST", org + "/workforce/members/{memberId}/engagements", RbacPermissions.WorkforceManage, humanOnly: true);
        Route("POST", org + "/workforce/members/{memberId}/engagements/{engagementId}/end", RbacPermissions.WorkforceManage, humanOnly: true);
        Route("GET", org + "/workforce/members/{memberId}/contacts", RbacPermissions.WorkforceRead);
        Route("POST", org + "/workforce/members/{memberId}/contacts", RbacPermissions.WorkforceManage, humanOnly: true);

        // AI workforce.
        Route("GET", org + "/workforce/agent-definitions", RbacPermissions.WorkforceRead);
        Route("POST", org + "/workforce/agent-definitions", RbacPermissions.WorkforceManage, humanOnly: true);
        Route("GET", org + "/workforce/agent-definitions/{definitionId}", RbacPermissions.WorkforceRead);
        Route("POST", org + "/workforce/agent-definitions/{definitionId}/publish", RbacPermissions.WorkforceManage, humanOnly: true);
        Route("POST", org + "/workforce/agent-definitions/{definitionId}/deprecate", RbacPermissions.WorkforceManage, humanOnly: true);
        Route("GET", org + "/workforce/agents", RbacPermissions.WorkforceRead);
        Route("POST", org + "/workforce/agents", RbacPermissions.WorkforceManage, humanOnly: true);
        Route("GET", org + "/workforce/agents/{agentId}", RbacPermissions.WorkforceRead);
        Route("PATCH", org + "/workforce/agents/{agentId}", RbacPermissions.WorkforceManage, humanOnly: true);
        Route("POST", org + "/workforce/agents/{agentId}/activate", RbacPermissions.WorkforceManage, humanOnly: true);
        Route("POST", org + "/workforce/agents/{agentId}/suspend", RbacPermissions.WorkforceManage, humanOnly: true);
        Route("POST", org + "/workforce/agents/{agentId}/resume", RbacPermissions.WorkforceManage, humanOnly: true);
        Route("POST", org + "/workforce/agents/{agentId}/retire", RbacPermissions.WorkforceManage, humanOnly: true);
        Route("POST", org + "/workforce/agents/{agentId}/replace", RbacPermissions.WorkforceManage, humanOnly: true);
        Route("GET", org + "/workforce/agents/{agentId}/lifecycle-events", RbacPermissions.WorkforceRead);
        Route("GET", org + "/workforce/agents/{agentId}/capabilities", RbacPermissions.WorkforceRead);
        Route("POST", org + "/workforce/agents/{agentId}/capabilities", RbacPermissions.WorkforceManage, humanOnly: true);
        Route("DELETE", org + "/workforce/agents/{agentId}/capabilities/{capabilityCode}", RbacPermissions.WorkforceManage, humanOnly: true);
        Route("GET", org + "/workforce/agents/{agentId}/service-bindings", RbacPermissions.WorkforceRead);
        Route("POST", org + "/workforce/agents/{agentId}/service-bindings", RbacPermissions.WorkforceManage, humanOnly: true);
        Route("DELETE", org + "/workforce/agents/{agentId}/service-bindings/{bindingId}", RbacPermissions.WorkforceManage, humanOnly: true);
        Route("GET", org + "/workforce/agents/{agentId}/assignments", RbacPermissions.WorkforceRead);
        Route("POST", org + "/workforce/agents/{agentId}/assignments", RbacPermissions.WorkforceManage, humanOnly: true);
        Route("POST", org + "/workforce/agents/{agentId}/assignments/{assignmentId}/end", RbacPermissions.WorkforceManage, humanOnly: true);

        // Job definitions.
        Route("GET", org + "/workforce/job-definitions", RbacPermissions.WorkforceRead);
        Route("POST", org + "/workforce/job-definitions", RbacPermissions.WorkforceManage, humanOnly: true);
        Route("GET", org + "/workforce/job-definitions/{jobDefinitionId}", RbacPermissions.WorkforceRead);
        Route("PATCH", org + "/workforce/job-definitions/{jobDefinitionId}", RbacPermissions.WorkforceManage, humanOnly: true);
        Route("GET", org + "/workforce/job-definitions/{jobDefinitionId}/versions", RbacPermissions.WorkforceRead);
        Route("POST", org + "/workforce/job-definitions/{jobDefinitionId}/versions", RbacPermissions.WorkforceManage, humanOnly: true);
        Route("GET", org + "/workforce/job-definitions/{jobDefinitionId}/versions/{jobVersionId}", RbacPermissions.WorkforceRead);
        Route("PATCH", org + "/workforce/job-definitions/{jobDefinitionId}/versions/{jobVersionId}", RbacPermissions.WorkforceManage, humanOnly: true);
        Route("POST", org + "/workforce/job-definitions/{jobDefinitionId}/versions/{jobVersionId}/publish", RbacPermissions.WorkforceManage, humanOnly: true);
        Route("POST", org + "/workforce/job-definitions/{jobDefinitionId}/versions/{jobVersionId}/end", RbacPermissions.WorkforceManage, humanOnly: true);

        // Positions, assignments and reporting.
        Route("GET", org + "/workforce/positions", RbacPermissions.WorkforceRead);
        Route("POST", org + "/workforce/positions", RbacPermissions.WorkforceManage, humanOnly: true);
        Route("GET", org + "/workforce/positions/vacancies", RbacPermissions.WorkforceRead);
        Route("GET", org + "/workforce/positions/{positionId}", RbacPermissions.WorkforceRead);
        Route("GET", org + "/workforce/positions/{positionId}/history", RbacPermissions.WorkforceRead);
        Route("POST", org + "/workforce/positions/{positionId}/version", RbacPermissions.WorkforceManage, humanOnly: true);
        Route("POST", org + "/workforce/positions/{positionId}/move", RbacPermissions.WorkforceManage, humanOnly: true);
        Route("POST", org + "/workforce/positions/{positionId}/close", RbacPermissions.WorkforceManage, humanOnly: true);
        Route("GET", org + "/workforce/positions/{positionId}/responsibilities", RbacPermissions.WorkforceRead);
        Route("POST", org + "/workforce/positions/{positionId}/responsibilities", RbacPermissions.WorkforceManage, humanOnly: true);
        Route("POST", org + "/workforce/positions/{positionId}/responsibilities/{positionResponsibilityId}/end", RbacPermissions.WorkforceManage, humanOnly: true);
        Route("GET", org + "/workforce/positions/{positionId}/reporting-relationships", RbacPermissions.WorkforceRead);
        Route("POST", org + "/workforce/positions/{positionId}/reporting-relationships", RbacPermissions.WorkforceManage, humanOnly: true);
        Route("POST", org + "/workforce/positions/{positionId}/reporting-relationships/{positionReportingId}/end", RbacPermissions.WorkforceManage, humanOnly: true);
        Route("GET", org + "/workforce/positions/{positionId}/assignments", RbacPermissions.WorkforceRead);
        Route("POST", org + "/workforce/positions/{positionId}/assignments", RbacPermissions.WorkforceManage, humanOnly: true);
        Route("POST", org + "/workforce/positions/{positionId}/assignments/{assignmentId}/end", RbacPermissions.WorkforceManage, humanOnly: true);
        Route("POST", org + "/workforce/assignments/{assignmentId}/activate", RbacPermissions.WorkforceManage, humanOnly: true);
        Route("POST", org + "/workforce/assignments/{assignmentId}/cancel", RbacPermissions.WorkforceManage, humanOnly: true);
        Route("GET", org + "/workforce/positions/{positionId}/vacancy", RbacPermissions.WorkforceRead);
        Route("GET", org + "/workforce/assignments", RbacPermissions.WorkforceRead);
        Route("GET", org + "/workforce/reporting-lines", RbacPermissions.WorkforceRead);
        Route("POST", org + "/workforce/reporting-lines", RbacPermissions.WorkforceManage, humanOnly: true);
        Route("GET", org + "/workforce/reporting-lines/resolve", RbacPermissions.WorkforceRead);
        Route("POST", org + "/workforce/reporting-lines/{reportingLineId}/end", RbacPermissions.WorkforceManage, humanOnly: true);

        // Governance definitions and assignments.
        Route("GET", org + "/organizational-roles", RbacPermissions.OrganizationStructureRead);
        Route("POST", org + "/organizational-roles", RbacPermissions.GovernanceManage, humanOnly: true);
        Route("GET", org + "/organizational-roles/{roleId}", RbacPermissions.OrganizationStructureRead);
        Route("POST", org + "/organizational-roles/{roleId}/archive", RbacPermissions.GovernanceManage, humanOnly: true);
        Route("GET", org + "/organizational-roles/{roleId}/authorities", RbacPermissions.OrganizationStructureRead);
        Route("PUT", org + "/organizational-roles/{roleId}/authorities", RbacPermissions.GovernanceManage, humanOnly: true);
        Route("DELETE", org + "/organizational-roles/{roleId}/authorities", RbacPermissions.GovernanceManage, humanOnly: true);
        Route("GET", org + "/organizational-roles/{roleId}/responsibilities", RbacPermissions.OrganizationStructureRead);
        Route("PUT", org + "/organizational-roles/{roleId}/responsibilities", RbacPermissions.GovernanceManage, humanOnly: true);
        Route("DELETE", org + "/organizational-roles/{roleId}/responsibilities", RbacPermissions.GovernanceManage, humanOnly: true);
        Route("GET", org + "/organizational-roles/assignments", RbacPermissions.OrganizationStructureRead);
        Route("POST", org + "/organizational-roles/assignments", RbacPermissions.GovernanceManage, humanOnly: true);
        Route("GET", org + "/organizational-roles/assignments/{assignmentId}", RbacPermissions.OrganizationStructureRead);
        Route("POST", org + "/organizational-roles/assignments/{assignmentId}/end", RbacPermissions.GovernanceManage, humanOnly: true);
        Route("GET", org + "/responsibilities", RbacPermissions.OrganizationStructureRead);
        Route("POST", org + "/responsibilities", RbacPermissions.GovernanceManage, humanOnly: true);
        Route("GET", org + "/responsibilities/{responsibilityId}", RbacPermissions.OrganizationStructureRead);
        Route("POST", org + "/responsibilities/{responsibilityId}/archive", RbacPermissions.GovernanceManage, humanOnly: true);
        Route("GET", org + "/responsibility-assignments", RbacPermissions.OrganizationStructureRead);
        Route("POST", org + "/responsibility-assignments", RbacPermissions.GovernanceManage, humanOnly: true);
        Route("GET", org + "/responsibility-assignments/{assignmentId}", RbacPermissions.OrganizationStructureRead);
        Route("POST", org + "/responsibility-assignments/{assignmentId}/end", RbacPermissions.GovernanceManage, humanOnly: true);
        Route("GET", org + "/governance/authorities", RbacPermissions.GovernanceManage, humanOnly: true);
        Route("POST", org + "/governance/authorities", RbacPermissions.GovernanceManage, humanOnly: true);
        Route("GET", org + "/governance/authorities/{authorityId}", RbacPermissions.GovernanceManage, humanOnly: true);
        Route("POST", org + "/governance/authorities/{authorityId}/archive", RbacPermissions.GovernanceManage, humanOnly: true);
        Route("POST", org + "/governance/authority-check", RbacPermissions.GovernanceManage, humanOnly: true);

        void PlatformRead(string method, string pattern) =>
            map[Key(method, pattern)] = new RbacRequirement(
                RbacScopeKind.AnyOrganization,
                RbacPermissions.OrganizationTemplateRead,
                false);

        // Organization templates.
        Route("GET", org + "/templates", RbacPermissions.OrganizationTemplateRead);
        Route("POST", org + "/templates", RbacPermissions.OrganizationTemplateManage, humanOnly: true);
        Route("GET", org + "/templates/{templateId}", RbacPermissions.OrganizationTemplateRead);
        Route("PATCH", org + "/templates/{templateId}", RbacPermissions.OrganizationTemplateManage, humanOnly: true);
        Route("POST", org + "/templates/import", RbacPermissions.OrganizationTemplateManage, humanOnly: true);
        Route("GET", org + "/templates/{templateId}/versions", RbacPermissions.OrganizationTemplateRead);
        Route("POST", org + "/templates/{templateId}/versions", RbacPermissions.OrganizationTemplateManage, humanOnly: true);
        Route("GET", org + "/templates/{templateId}/versions/{templateVersionId}", RbacPermissions.OrganizationTemplateRead);
        Route("DELETE", org + "/templates/{templateId}/versions/{templateVersionId}", RbacPermissions.OrganizationTemplateManage, humanOnly: true);
        Route("GET", org + "/templates/{templateId}/versions/{templateVersionId}/content", RbacPermissions.OrganizationTemplateRead);
        Route("PUT", org + "/templates/{templateId}/versions/{templateVersionId}/content", RbacPermissions.OrganizationTemplateManage, humanOnly: true);
        Route("POST", org + "/templates/{templateId}/versions/{templateVersionId}/draft", RbacPermissions.OrganizationTemplateManage, humanOnly: true);
        Route("GET", org + "/templates/{templateId}/versions/{templateVersionId}/export", RbacPermissions.OrganizationTemplateRead);
        Route("POST", org + "/templates/{templateId}/versions/{templateVersionId}/publish", RbacPermissions.OrganizationTemplateManage, humanOnly: true);
        Route("POST", org + "/templates/{templateId}/instantiate/preview", RbacPermissions.OrganizationTemplateManage, humanOnly: true);
        Route("POST", org + "/templates/{templateId}/instantiate/apply", RbacPermissions.OrganizationTemplateManage, humanOnly: true);
        Route("GET", org + "/template-adoptions", RbacPermissions.OrganizationTemplateRead);
        Route("POST", org + "/template-adoptions", RbacPermissions.OrganizationTemplateManage, humanOnly: true);
        Route("POST", org + "/template-adoptions/{adoptionId}/withdraw", RbacPermissions.OrganizationTemplateManage, humanOnly: true);
        Route("GET", org + "/template-update-proposals", RbacPermissions.OrganizationTemplateRead);
        Route("GET", org + "/template-update-proposals/{proposalId}", RbacPermissions.OrganizationTemplateRead);
        Route("POST", org + "/template-update-proposals", RbacPermissions.OrganizationTemplateManage, humanOnly: true);
        Route("POST", org + "/template-update-proposals/{proposalId}/preview", RbacPermissions.OrganizationTemplateManage, humanOnly: true);
        Route("POST", org + "/template-update-proposals/{proposalId}/approve", RbacPermissions.OrganizationTemplateManage, humanOnly: true);
        Route("POST", org + "/template-update-proposals/{proposalId}/apply", RbacPermissions.OrganizationTemplateManage, humanOnly: true);
        PlatformRead("GET", "/api/templates");
        PlatformRead("GET", "/api/templates/{templateId}");
        PlatformRead("GET", "/api/templates/{templateId}/versions");
        PlatformRead("GET", "/api/templates/{templateId}/versions/{templateVersionId}");
        PlatformRead("GET", "/api/templates/{templateId}/versions/{templateVersionId}/content");
        PlatformRead("GET", "/api/templates/{templateId}/versions/{templateVersionId}/export");
    }
}
