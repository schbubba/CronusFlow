using Microsoft.Data.Sqlite;
using StoryForge.App.Security;
using StoryForge.Conductor.Projects;
using StoryForge.Core.Organizations;
using StoryForge.Core.Users;

namespace StoryForge.Tests;

/// <summary>
/// Email permission catalog, projection onto project roles, human-only scope
/// intent and default-deny route policy for the connection foundation.
/// </summary>
public sealed class EmailRbacTests
{
    private static readonly string[] EmailPermissions =
    [
        RbacPermissions.EmailRead,
        RbacPermissions.EmailWrite,
        RbacPermissions.EmailSend,
        RbacPermissions.EmailConnectionsManage,
    ];

    [Fact]
    public void Email_permissions_follow_the_design_role_matrix_and_scopes()
    {
        foreach (var permission in EmailPermissions)
        {
            Assert.Contains(permission, RbacPermissions.All);
            Assert.Contains(permission, RbacPermissions.OrganizationScoped);
        }

        foreach (var permission in new[]
                 {
                     RbacPermissions.EmailRead,
                     RbacPermissions.EmailWrite,
                     RbacPermissions.EmailSend,
                 })
        {
            Assert.Contains(permission, RbacPermissions.ProjectScoped);
        }

        Assert.DoesNotContain(
            RbacPermissions.EmailConnectionsManage,
            RbacPermissions.ProjectScoped);

        AssertEmailRole(
            RbacRoles.Owner,
            read: true,
            write: true,
            send: true,
            connections: true);
        AssertEmailRole(
            RbacRoles.Administrator,
            read: true,
            write: true,
            send: true,
            connections: true);
        AssertEmailRole(
            RbacRoles.Manager,
            read: true,
            write: true,
            send: true,
            connections: false);
        AssertEmailRole(
            RbacRoles.Contributor,
            read: true,
            write: true,
            send: false,
            connections: false);
        AssertEmailRole(
            RbacRoles.Viewer,
            read: true,
            write: false,
            send: false,
            connections: false);
    }

    [Fact]
    public void Project_roles_grant_project_scoped_email_permissions_only()
    {
        var root = Path.Combine(
            Path.GetTempPath(),
            $"storyforge-email-rbac-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            var security = new SecurityStore(Path.Combine(root, "app.db"));
            var projects = new ProjectStore(Path.Combine(root, "runs.db"));
            var rbac = new RbacService(security, projects);
            var project = projects.CreateInOrganization(
                "Email project",
                null,
                null,
                UserIds.LocalOwner,
                OrganizationIds.LocalOrganization);
            var manager = security.CreateUserAccount(
                "Email project manager",
                "emailprojectmanager",
                "salt",
                "hash");
            security.AddOrganizationMemberRoles(
                OrganizationIds.LocalOrganization,
                manager.UserId,
                [RbacRoles.Viewer],
                UserIds.LocalOwner);
            security.SetProjectRoleAssignments(
                OrganizationIds.LocalOrganization,
                project.ProjectId,
                RbacPrincipal.UserType,
                manager.UserId,
                [RbacRoles.Manager],
                UserIds.LocalOwner);
            var managerPrincipal = new RbacPrincipal(RbacPrincipal.UserType, manager.UserId);

            Assert.True(rbac.HasProjectPermission(
                managerPrincipal, project.ProjectId, RbacPermissions.EmailRead));
            Assert.True(rbac.HasProjectPermission(
                managerPrincipal, project.ProjectId, RbacPermissions.EmailWrite));
            Assert.True(rbac.HasProjectPermission(
                managerPrincipal, project.ProjectId, RbacPermissions.EmailSend));
            Assert.False(rbac.HasProjectPermission(
                managerPrincipal, project.ProjectId, RbacPermissions.EmailConnectionsManage));

            var viewer = security.CreateUserAccount(
                "Email project viewer",
                "emailprojectviewer",
                "salt",
                "hash");
            security.AddOrganizationMemberRoles(
                OrganizationIds.LocalOrganization,
                viewer.UserId,
                [RbacRoles.Viewer],
                UserIds.LocalOwner);
            security.SetProjectRoleAssignments(
                OrganizationIds.LocalOrganization,
                project.ProjectId,
                RbacPrincipal.UserType,
                viewer.UserId,
                [RbacRoles.Viewer],
                UserIds.LocalOwner);
            var viewerPrincipal = new RbacPrincipal(RbacPrincipal.UserType, viewer.UserId);
            Assert.True(rbac.HasProjectPermission(
                viewerPrincipal, project.ProjectId, RbacPermissions.EmailRead));
            Assert.False(rbac.HasProjectPermission(
                viewerPrincipal, project.ProjectId, RbacPermissions.EmailWrite));
            Assert.False(rbac.HasProjectPermission(
                viewerPrincipal, project.ProjectId, RbacPermissions.EmailSend));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try
            {
                Directory.Delete(root, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    [Fact]
    public void Service_and_agent_scopes_never_grant_email_permissions()
    {
        foreach (var scopes in new[]
                 {
                     new[] { "read" },
                     new[] { "run" },
                     new[] { "approve" },
                     new[] { "agent" },
                     new[] { "audit-read" },
                     new[] { "audit-export" },
                     new[] { "audit-admin" },
                     new[] { "read", "run", "approve" },
                     new[] { "read", "agent" },
                     new[] { "read", "run", "approve", "agent" },
                 })
        {
            var permissions = RbacCatalog.PermissionsForScopes(scopes);
            foreach (var permission in EmailPermissions)
            {
                Assert.DoesNotContain(permission, permissions);
            }
        }

        // Human login sessions and admin-scoped human tokens carry the admin
        // scope; the human-only route policy still rejects service identities.
        var admin = RbacCatalog.PermissionsForScopes(["admin"]);
        foreach (var permission in EmailPermissions)
        {
            Assert.Contains(permission, admin);
        }
    }

    [Fact]
    public void Email_routes_are_human_only_and_unknown_email_routes_deny_by_default()
    {
        var routes = new (string Method, string Pattern, string Permission)[]
        {
            ("GET", "/api/email/overview", RbacPermissions.EmailRead),
            ("GET", "/api/email/connections", RbacPermissions.EmailRead),
            ("POST", "/api/email/connections", RbacPermissions.EmailConnectionsManage),
            ("GET", "/api/email/connections/{connectionId}", RbacPermissions.EmailRead),
            ("PATCH", "/api/email/connections/{connectionId}",
                RbacPermissions.EmailConnectionsManage),
            ("DELETE", "/api/email/connections/{connectionId}",
                RbacPermissions.EmailConnectionsManage),
            ("GET", "/api/email/connections/{connectionId}/secret",
                RbacPermissions.EmailRead),
            ("PUT", "/api/email/connections/{connectionId}/secret",
                RbacPermissions.EmailConnectionsManage),
            ("DELETE", "/api/email/connections/{connectionId}/secret",
                RbacPermissions.EmailConnectionsManage),
            ("PUT", "/api/email/connections/{connectionId}/projects/{projectId}",
                RbacPermissions.EmailConnectionsManage),
            ("DELETE", "/api/email/connections/{connectionId}/projects/{projectId}",
                RbacPermissions.EmailConnectionsManage),
        };

        foreach (var (method, pattern, permission) in routes)
        {
            Assert.True(
                RbacRoutePolicy.TryGetRequirement(method, pattern, out var requirement),
                $"{method} {pattern}");
            Assert.Equal(permission, requirement.Permission);
            Assert.Equal(RbacScopeKind.ActiveOrganization, requirement.Kind);
            Assert.True(requirement.HumanOnly, $"{method} {pattern}");
        }

        foreach (var (method, pattern) in new[]
                 {
                     ("POST", "/api/email/overview"),
                     ("PUT", "/api/email/connections"),
                     ("GET", "/api/email/connections/{connectionId}/resolve"),
                     ("POST", "/api/email/connections/{connectionId}/send"),
                     ("GET", "/api/email/admin"),
                     ("POST", "/api/email/connections/{connectionId}/projects"),
                     ("PUT", "/api/email/connections/{connectionId}/secret/extra"),
                 })
        {
            Assert.False(
                RbacRoutePolicy.TryGetRequirement(method, pattern, out _),
                $"{method} {pattern}");
        }
    }

    private static void AssertEmailRole(
        string role,
        bool read,
        bool write,
        bool send,
        bool connections)
    {
        var permissions = RbacCatalog.PermissionsForRole(role);
        Assert.Equal(read, permissions.Contains(RbacPermissions.EmailRead));
        Assert.Equal(write, permissions.Contains(RbacPermissions.EmailWrite));
        Assert.Equal(send, permissions.Contains(RbacPermissions.EmailSend));
        Assert.Equal(
            connections,
            permissions.Contains(RbacPermissions.EmailConnectionsManage));
    }
}
