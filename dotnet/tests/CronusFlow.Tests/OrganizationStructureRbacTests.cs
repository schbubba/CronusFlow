using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using CronusFlow.App.Security;
using CronusFlow.Conductor.Projects;
using CronusFlow.Core.Organizations;
using CronusFlow.Core.Users;

namespace CronusFlow.Tests;

/// <summary>
/// Organization structure permission catalog and fail-closed human-only route
/// policy. Structure handlers arrive with a later slice; unregistered routes and
/// methods deny by default.
/// </summary>
public sealed class OrganizationStructureRbacTests
{
    [Fact]
    public void Structure_permissions_follow_the_design_role_matrix()
    {
        foreach (var permission in new[]
                 {
                     RbacPermissions.OrganizationStructureRead,
                     RbacPermissions.OrganizationStructureManage,
                 })
        {
            Assert.Contains(permission, RbacPermissions.All);
            Assert.Contains(permission, RbacPermissions.OrganizationScoped);
        }

        foreach (var role in RbacRoles.All)
        {
            Assert.Contains(
                RbacPermissions.OrganizationStructureRead,
                RbacCatalog.PermissionsForRole(role));
        }

        foreach (var role in new[] { RbacRoles.Owner, RbacRoles.Administrator })
        {
            Assert.Contains(
                RbacPermissions.OrganizationStructureManage,
                RbacCatalog.PermissionsForRole(role));
        }

        foreach (var role in new[]
                 {
                     RbacRoles.Manager,
                     RbacRoles.Contributor,
                     RbacRoles.Viewer,
                 })
        {
            Assert.DoesNotContain(
                RbacPermissions.OrganizationStructureManage,
                RbacCatalog.PermissionsForRole(role));
        }

        var read = RbacCatalog.PermissionsForScopes(["read"]);
        Assert.Contains(RbacPermissions.OrganizationStructureRead, read);
        Assert.DoesNotContain(RbacPermissions.OrganizationStructureManage, read);

        var agent = RbacCatalog.PermissionsForScopes(["agent"]);
        Assert.DoesNotContain(RbacPermissions.OrganizationStructureRead, agent);
        Assert.DoesNotContain(RbacPermissions.OrganizationStructureManage, agent);

        // The admin scope carries all non-audit permissions; the human-only
        // route requirement still denies service and agent identities.
        var admin = RbacCatalog.PermissionsForScopes(["admin"]);
        Assert.Contains(RbacPermissions.OrganizationStructureRead, admin);
        Assert.Contains(RbacPermissions.OrganizationStructureManage, admin);
    }

    [Fact]
    public async Task Service_and_agent_principals_are_denied_structure_manage_routes()
    {
        using var database = new SqliteTestDatabase("cronusflow-structure-rbac");
        var store = new SecurityStore(Path.Combine(database.DataDirectory, "app.db"));
        var projects = new ProjectStore(Path.Combine(database.DataDirectory, "runs.db"));
        var rbac = new RbacService(store, projects);

        var serviceToken = "sf_svc_" + Guid.NewGuid().ToString("N");
        var service = store.CreateServiceIdentity(
            OrganizationIds.LocalOrganization,
            "structure-service",
            null,
            [RbacRoles.Administrator],
            UserIds.LocalOwner,
            "tok_" + Guid.NewGuid().ToString("N"),
            serviceToken[..11],
            PasswordHash.Hash(serviceToken),
            ["read"],
            DateTimeOffset.UtcNow.AddDays(1));
        var agentToken = "sf_svc_" + Guid.NewGuid().ToString("N");
        var agent = store.CreateAgent(
            OrganizationIds.LocalOrganization,
            "structure-agent",
            null,
            "Agent instructions",
            [RbacRoles.Administrator],
            UserIds.LocalOwner,
            "tok_" + Guid.NewGuid().ToString("N"),
            "structure-agent token",
            agentToken[..11],
            PasswordHash.Hash(agentToken),
            AgentTokenRules.FixedScopes,
            DateTimeOffset.UtcNow.AddDays(1));

        var serviceIdentity = new AuthIdentity(
            "structure-service",
            ["read", "admin"],
            "service-token",
            null,
            null,
            UserIds.LocalOwner,
            "structure-service",
            RbacPrincipal.ServiceType,
            service.ServiceIdentityId,
            UserIds.LocalOwner);
        var agentIdentity = new AuthIdentity(
            "structure-agent",
            ["read", "agent", "admin"],
            "service-token",
            null,
            null,
            UserIds.LocalOwner,
            "structure-agent",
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

        // Both principals hold the permission and role; the human-only route
        // requirement is what denies them.
        Assert.True(rbac.HasOrganizationPermission(
            RbacPrincipal.From(serviceIdentity),
            OrganizationIds.LocalOrganization,
            RbacPermissions.OrganizationStructureManage));
        Assert.True(rbac.HasOrganizationPermission(
            RbacPrincipal.From(agentIdentity),
            OrganizationIds.LocalOrganization,
            RbacPermissions.OrganizationStructureManage));

        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        await using var app = builder.Build();
        app.Use(async (context, next) =>
        {
            var principal = context.Request.Headers["X-Test-Principal"].ToString();
            context.Items["storivara.identity"] = principal switch
            {
                "service" => serviceIdentity,
                "agent" => agentIdentity,
                _ => ownerIdentity,
            };
            await next(context);
        });
        RbacAccess.UseAuthorization(app, rbac);
        app.MapPost(
            "/api/organizations/{organizationId}/units",
            () => Results.Ok(new { ok = true }));
        await app.StartAsync();

        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        foreach (var (principal, expected) in new[]
                 {
                     ("service", HttpStatusCode.Forbidden),
                     ("agent", HttpStatusCode.Forbidden),
                     ("owner", HttpStatusCode.OK),
                 })
        {
            using var request = new HttpRequestMessage(
                HttpMethod.Post,
                $"/api/organizations/{OrganizationIds.LocalOrganization}/units");
            request.Headers.Add("X-Test-Principal", principal);
            using var response = await client.SendAsync(request);
            Assert.Equal(expected, response.StatusCode);
        }
    }

    [Fact]
    public void Structure_routes_require_structure_permissions_and_manage_is_human_only()
    {
        var routes = new (string Method, string Pattern, string Permission, bool HumanOnly)[]
        {
            ("GET", "/api/organizations/{organizationId}/units",
                RbacPermissions.OrganizationStructureRead, false),
            ("POST", "/api/organizations/{organizationId}/units",
                RbacPermissions.OrganizationStructureManage, true),
            ("GET", "/api/organizations/{organizationId}/units/tree",
                RbacPermissions.OrganizationStructureRead, false),
            ("GET", "/api/organizations/{organizationId}/units/{unitId}",
                RbacPermissions.OrganizationStructureRead, false),
            ("PATCH", "/api/organizations/{organizationId}/units/{unitId}",
                RbacPermissions.OrganizationStructureManage, true),
            ("POST", "/api/organizations/{organizationId}/units/{unitId}/move",
                RbacPermissions.OrganizationStructureManage, true),
            ("POST", "/api/organizations/{organizationId}/units/{unitId}/archive",
                RbacPermissions.OrganizationStructureManage, true),
            ("GET", "/api/organizations/{organizationId}/units/{unitId}/history",
                RbacPermissions.OrganizationStructureRead, false),
            ("GET", "/api/organizations/{organizationId}/relationships",
                RbacPermissions.OrganizationStructureRead, false),
            ("POST", "/api/organizations/{organizationId}/relationships",
                RbacPermissions.OrganizationStructureManage, true),
            ("DELETE", "/api/organizations/{organizationId}/relationships",
                RbacPermissions.OrganizationStructureManage, true),
        };

        foreach (var (method, pattern, permission, humanOnly) in routes)
        {
            Assert.True(
                RbacRoutePolicy.TryGetRequirement(method, pattern, out var requirement),
                $"{method} {pattern}");
            Assert.Equal(permission, requirement.Permission);
            Assert.Equal(RbacScopeKind.Organization, requirement.Kind);
            Assert.Equal(humanOnly, requirement.HumanOnly);
        }

        foreach (var (method, pattern) in new[]
                 {
                     ("PUT", "/api/organizations/{organizationId}/units/{unitId}"),
                     ("DELETE", "/api/organizations/{organizationId}/units/{unitId}"),
                     ("POST", "/api/organizations/{organizationId}/units/tree"),
                     ("GET", "/api/organizations/{organizationId}/units/{unitId}/move"),
                     ("GET", "/api/organizations/{organizationId}/units/{unitId}/archive"),
                     ("PUT", "/api/organizations/{organizationId}/relationships"),
                     ("GET", "/api/organizations/{organizationId}/relationships/{relationshipId}"),
                 })
        {
            Assert.False(
                RbacRoutePolicy.TryGetRequirement(method, pattern, out _),
                $"{method} {pattern}");
        }
    }
}
