using StoryForge.App.Security;
using StoryForge.Conductor.Projects;
using StoryForge.Core.Organizations;
using StoryForge.Core.Users;

namespace StoryForge.Tests;

public sealed class WorkforceRbacTests
{
    [Fact]
    public async Task Service_and_agent_principals_are_denied_human_only_workforce_permissions()
    {
        using var database = new SqliteTestDatabase("storyforge-workforce-rbac");
        var store = new SecurityStore(Path.Combine(database.DataDirectory, "app.db"));
        var projects = new ProjectStore(Path.Combine(database.DataDirectory, "runs.db"));
        var rbac = new RbacService(store, projects);

        var serviceToken = "sf_svc_" + Guid.NewGuid().ToString("N");
        var service = store.CreateServiceIdentity(
            OrganizationIds.LocalOrganization,
            "workforce-service",
            null,
            [RbacRoles.Administrator],
            UserIds.LocalOwner,
            "tok_" + Guid.NewGuid().ToString("N"),
            serviceToken[..11],
            PasswordHash.Hash(serviceToken),
            ["read", "admin"],
            DateTimeOffset.UtcNow.AddDays(1));
        var agentToken = "sf_svc_" + Guid.NewGuid().ToString("N");
        var agent = store.CreateAgent(
            OrganizationIds.LocalOrganization,
            "workforce-agent",
            null,
            "Agent instructions",
            [RbacRoles.Administrator],
            UserIds.LocalOwner,
            "tok_" + Guid.NewGuid().ToString("N"),
            "workforce-agent token",
            agentToken[..11],
            PasswordHash.Hash(agentToken),
            AgentTokenRules.FixedScopes,
            DateTimeOffset.UtcNow.AddDays(1));

        var serviceIdentity = new AuthIdentity(
            "workforce-service",
            ["read", "admin"],
            "service-token",
            null,
            null,
            UserIds.LocalOwner,
            "workforce-service",
            RbacPrincipal.ServiceType,
            service.ServiceIdentityId,
            UserIds.LocalOwner);
        var agentIdentity = new AuthIdentity(
            "workforce-agent",
            ["read", "agent", "admin"],
            "service-token",
            null,
            null,
            UserIds.LocalOwner,
            "workforce-agent",
            RbacPrincipal.ServiceType,
            agent.ServiceIdentityId,
            UserIds.LocalOwner,
            AgentId: agent.AgentId);
        var ownerIdentity = new AuthIdentity(
            "owner",
            ["read", "admin"],
            "session",
            "session",
            null,
            UserIds.LocalOwner,
            "Owner",
            RbacPrincipal.HumanType);

        foreach (var permission in RbacPermissions.HumanOnly)
        {
            Assert.False(rbac.HasOrganizationPermission(
                RbacPrincipal.From(serviceIdentity),
                OrganizationIds.LocalOrganization,
                permission));
            Assert.False(rbac.HasOrganizationPermission(
                RbacPrincipal.From(agentIdentity),
                OrganizationIds.LocalOrganization,
                permission));
            Assert.Contains(permission, RbacPermissions.HumanOnly);
        }

        var servicePermissions = rbac.OrganizationPermissions(
            RbacPrincipal.From(serviceIdentity),
            OrganizationIds.LocalOrganization);
        foreach (var permission in new[]
                 {
                     RbacPermissions.WorkforceManage,
                     RbacPermissions.GovernanceManage,
                     RbacPermissions.OrganizationTemplateManage,
                 })
        {
            Assert.DoesNotContain(permission, servicePermissions);
        }

        Assert.True(rbac.HasOrganizationPermission(
            RbacPrincipal.From(ownerIdentity),
            OrganizationIds.LocalOrganization,
            RbacPermissions.WorkforceManage));
        await Task.CompletedTask;
    }

    [Fact]
    public void Workforce_and_template_routes_map_to_permissions_with_human_only_manage()
    {
        Assert.True(RbacRoutePolicy.TryGetRequirement(
            "GET",
            "/api/organizations/{organizationId}/workforce/members",
            out var read));
        Assert.Equal(RbacPermissions.WorkforceRead, read.Permission);
        Assert.False(read.HumanOnly);

        Assert.True(RbacRoutePolicy.TryGetRequirement(
            "POST",
            "/api/organizations/{organizationId}/workforce/members",
            out var manage));
        Assert.Equal(RbacPermissions.WorkforceManage, manage.Permission);
        Assert.True(manage.HumanOnly);

        Assert.True(RbacRoutePolicy.TryGetRequirement(
            "POST",
            "/api/organizations/{organizationId}/workforce/agents/{agentId}/suspend",
            out var suspend));
        Assert.Equal(RbacPermissions.WorkforceManage, suspend.Permission);
        Assert.True(suspend.HumanOnly);

        Assert.True(RbacRoutePolicy.TryGetRequirement(
            "GET",
            "/api/organizations/{organizationId}/templates",
            out var templateRead));
        Assert.Equal(RbacPermissions.OrganizationTemplateRead, templateRead.Permission);
        Assert.False(templateRead.HumanOnly);

        Assert.True(RbacRoutePolicy.TryGetRequirement(
            "POST",
            "/api/organizations/{organizationId}/templates",
            out var templateManage));
        Assert.Equal(RbacPermissions.OrganizationTemplateManage, templateManage.Permission);
        Assert.True(templateManage.HumanOnly);

        Assert.True(RbacRoutePolicy.TryGetRequirement(
            "POST",
            "/api/organizations/{organizationId}/governance/authority-check",
            out var governance));
        Assert.Equal(RbacPermissions.GovernanceManage, governance.Permission);
        Assert.True(governance.HumanOnly);
    }

    [Fact]
    public void Workforce_and_template_permissions_follow_the_design_role_matrix()
    {
        foreach (var permission in new[]
                 {
                     RbacPermissions.WorkforceRead,
                     RbacPermissions.WorkforceManage,
                     RbacPermissions.GovernanceManage,
                     RbacPermissions.OrganizationTemplateRead,
                     RbacPermissions.OrganizationTemplateManage,
                 })
        {
            Assert.Contains(permission, RbacPermissions.All);
            Assert.Contains(permission, RbacPermissions.OrganizationScoped);
        }

        Assert.Contains(RbacPermissions.WorkforceManage, RbacPermissions.HumanOnly);
        Assert.Contains(RbacPermissions.GovernanceManage, RbacPermissions.HumanOnly);
        Assert.Contains(RbacPermissions.OrganizationTemplateManage, RbacPermissions.HumanOnly);

        foreach (var role in RbacRoles.All)
        {
            Assert.Contains(
                RbacPermissions.OrganizationTemplateRead,
                RbacCatalog.PermissionsForRole(role));
        }

        foreach (var role in new[]
                 {
                     RbacRoles.Owner,
                     RbacRoles.Administrator,
                     RbacRoles.Manager,
                 })
        {
            Assert.Contains(
                RbacPermissions.WorkforceRead,
                RbacCatalog.PermissionsForRole(role));
        }

        foreach (var role in new[] { RbacRoles.Contributor, RbacRoles.Viewer })
        {
            Assert.DoesNotContain(
                RbacPermissions.WorkforceRead,
                RbacCatalog.PermissionsForRole(role));
        }

        foreach (var role in new[] { RbacRoles.Owner, RbacRoles.Administrator })
        {
            foreach (var permission in new[]
                     {
                         RbacPermissions.WorkforceManage,
                         RbacPermissions.GovernanceManage,
                         RbacPermissions.OrganizationTemplateManage,
                     })
            {
                Assert.Contains(permission, RbacCatalog.PermissionsForRole(role));
            }
        }

        foreach (var role in new[]
                 {
                     RbacRoles.Manager,
                     RbacRoles.Contributor,
                     RbacRoles.Viewer,
                 })
        {
            foreach (var permission in new[]
                     {
                         RbacPermissions.WorkforceManage,
                         RbacPermissions.GovernanceManage,
                         RbacPermissions.OrganizationTemplateManage,
                     })
            {
                Assert.DoesNotContain(permission, RbacCatalog.PermissionsForRole(role));
            }
        }

        var read = RbacCatalog.PermissionsForScopes(["read"]);
        Assert.Contains(RbacPermissions.WorkforceRead, read);
        Assert.Contains(RbacPermissions.OrganizationTemplateRead, read);
        Assert.DoesNotContain(RbacPermissions.WorkforceManage, read);
        Assert.DoesNotContain(RbacPermissions.GovernanceManage, read);
        Assert.DoesNotContain(RbacPermissions.OrganizationTemplateManage, read);

        var agent = RbacCatalog.PermissionsForScopes(["agent"]);
        foreach (var permission in new[]
                 {
                     RbacPermissions.WorkforceRead,
                     RbacPermissions.WorkforceManage,
                     RbacPermissions.GovernanceManage,
                     RbacPermissions.OrganizationTemplateRead,
                     RbacPermissions.OrganizationTemplateManage,
                 })
        {
            Assert.DoesNotContain(permission, agent);
        }
    }
}
