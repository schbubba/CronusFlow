using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using CronusFlow.App.Audit;
using CronusFlow.App.Security;
using CronusFlow.App.Web;
using CronusFlow.Core.Organizations;
using CronusFlow.Core.Users;

namespace CronusFlow.Tests;

public sealed class OrganizationHierarchyTests
{
    [Fact]
    public void Older_organizations_table_fails_closed_without_mutating_rows()
    {
        using var data = new TempDirectory();
        var appDb = Path.Combine(data.Path, "app.db");
        using (var connection = new SqliteConnection($"Data Source={appDb}"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                CREATE TABLE organizations (
                    organization_id TEXT PRIMARY KEY,
                    name TEXT NOT NULL,
                    description TEXT NULL,
                    owner_user_id TEXT NOT NULL,
                    status TEXT NOT NULL,
                    created_at TEXT NOT NULL,
                    updated_at TEXT NOT NULL
                );
                INSERT INTO organizations (
                    organization_id, name, description, owner_user_id, status,
                    created_at, updated_at)
                VALUES ('org_legacy', 'Legacy org', NULL, 'user_legacy', 'active',
                    '2026-01-01T00:00:00.0000000+00:00',
                    '2026-01-01T00:00:00.0000000+00:00');
                """;
            command.ExecuteNonQuery();
        }

        var exception = Assert.Throws<InvalidOperationException>(
            () => new SecurityStore(appDb));
        Assert.Contains("organizations", exception.Message, StringComparison.Ordinal);

        using (var connection = new SqliteConnection($"Data Source={appDb}"))
        {
            connection.Open();
            using var row = connection.CreateCommand();
            row.CommandText = "SELECT name FROM organizations WHERE organization_id = 'org_legacy';";
            Assert.Equal("Legacy org", row.ExecuteScalar());

            using var columns = connection.CreateCommand();
            columns.CommandText = "PRAGMA table_info(organizations);";
            var names = new List<string>();
            using (var reader = columns.ExecuteReader())
            {
                while (reader.Read())
                {
                    names.Add(reader.GetString(1));
                }
            }

            Assert.Contains("description", names);
            Assert.DoesNotContain("parent_organization_id", names);

            using var index = connection.CreateCommand();
            index.CommandText = """
                SELECT COUNT(*) FROM sqlite_master
                WHERE type = 'index' AND name = 'organizations_parent';
                """;
            Assert.Equal(0L, (long)index.ExecuteScalar()!);
        }
    }

    [Fact]
    public void Store_enforces_parent_invariants_depth_and_rollback()
    {
        using var data = new TempDirectory();
        var store = new SecurityStore(Path.Combine(data.Path, "app.db"));
        var parent = store.CreateOrganization("Parent", null, UserIds.LocalOwner);
        var child = store.CreateOrganization("Child", null, UserIds.LocalOwner);
        var third = store.CreateOrganization("Third", null, UserIds.LocalOwner);

        Assert.Throws<ArgumentException>(() =>
            store.SetOrganizationParent(OrganizationIds.LocalOrganization, parent.OrganizationId));
        Assert.Throws<ArgumentException>(() =>
            store.SetOrganizationParent(child.OrganizationId, child.OrganizationId));

        var linked = store.SetOrganizationParent(child.OrganizationId, parent.OrganizationId)!;
        Assert.Equal(parent.OrganizationId, linked.ParentOrganizationId);
        var moved = store.SetOrganizationParentChange(child.OrganizationId, parent.OrganizationId)!;
        Assert.True(moved.Changed);
        Assert.Equal(parent.OrganizationId, moved.PreviousParentOrganizationId);
        var cleared = store.ClearOrganizationParentChange(child.OrganizationId)!;
        Assert.True(cleared.Changed);
        Assert.Equal(parent.OrganizationId, cleared.PreviousParentOrganizationId);
        Assert.Null(cleared.Organization.ParentOrganizationId);
        var unchanged = store.ClearOrganizationParentChange(child.OrganizationId)!;
        Assert.False(unchanged.Changed);
        Assert.Null(unchanged.PreviousParentOrganizationId);
        Assert.Null(unchanged.Organization.ParentOrganizationId);

        store.SetOrganizationParent(child.OrganizationId, parent.OrganizationId);
        Assert.Throws<InvalidOperationException>(() =>
            store.SetOrganizationParent(parent.OrganizationId, child.OrganizationId));

        store.RestoreOrganizationParent(child.OrganizationId, third.OrganizationId);
        Assert.Equal(
            third.OrganizationId,
            store.GetOrganization(child.OrganizationId)!.ParentOrganizationId);

        var root = store.CreateOrganization("Depth root", null, UserIds.LocalOwner);
        var chain = new List<string> { root.OrganizationId };
        for (var index = 0; index < 7; index++)
        {
            var next = store.CreateOrganization($"Depth {index + 1}", null, UserIds.LocalOwner);
            store.SetOrganizationParent(next.OrganizationId, chain[^1]);
            chain.Add(next.OrganizationId);
        }

        var extra = store.CreateOrganization("Depth extra", null, UserIds.LocalOwner);
        Assert.Throws<InvalidOperationException>(() =>
            store.SetOrganizationParent(extra.OrganizationId, chain[^1]));

        var subtreeRoot = store.CreateOrganization("Subtree root", null, UserIds.LocalOwner);
        var subtreeChild = store.CreateOrganization("Subtree child", null, UserIds.LocalOwner);
        store.SetOrganizationParent(subtreeChild.OrganizationId, subtreeRoot.OrganizationId);
        Assert.Throws<InvalidOperationException>(() =>
            store.SetOrganizationParent(subtreeRoot.OrganizationId, chain[^1]));
        Assert.Equal(8, chain.Count);
    }

    [Fact]
    public async Task Hierarchy_api_permissions_metadata_and_audit()
    {
        using var data = new TempDirectory();
        await SetupOwnerAsync(data.Path);
        await using var server = await StartNetworkAsync(data.Path);

        using var owner = Client(server);
        var (_, ownerCsrf) = await LoginAsync(owner, "owner", "correct horse battery");

        var parent = await CreateOrganizationAsync(owner, ownerCsrf, "Parent Org");
        var beta = await CreateOrganizationAsync(owner, ownerCsrf, "Beta Child");
        var alpha = await CreateOrganizationAsync(owner, ownerCsrf, "Alpha Child");

        using (var setBeta = await SendAsync(
                   owner,
                   HttpMethod.Put,
                   $"/api/organizations/{beta}/parent",
                   new { parentOrganizationId = parent },
                   ownerCsrf))
        {
            Assert.Equal(HttpStatusCode.OK, setBeta.StatusCode);
            using var json = JsonDocument.Parse(await setBeta.Content.ReadAsStringAsync());
            Assert.Equal(parent, json.RootElement.GetProperty("parentOrganizationId").GetString());
            AssertParentSummary(json.RootElement.GetProperty("parent"), parent);
        }

        using (var setAlpha = await SendAsync(
                   owner,
                   HttpMethod.Put,
                   $"/api/organizations/{alpha}/parent",
                   new { parentOrganizationId = parent },
                   ownerCsrf))
        {
            Assert.Equal(HttpStatusCode.OK, setAlpha.StatusCode);
        }

        using (var listed = JsonDocument.Parse(
                   await owner.GetStringAsync($"/api/organizations/{parent}/children")))
        {
            Assert.Equal(parent, listed.RootElement.GetProperty("organizationId").GetString());
            var children = listed.RootElement.GetProperty("children").EnumerateArray().ToArray();
            Assert.Equal(
                new[] { alpha, beta },
                children.Select(item => item.GetProperty("organizationId").GetString()).ToArray());
            foreach (var child in children)
            {
                Assert.Equal(
                    new[] { "name", "organizationId", "status" },
                    child.EnumerateObject().Select(property => property.Name).Order().ToArray());
            }
        }

        using (var me = JsonDocument.Parse(await owner.GetStringAsync("/api/auth/me")))
        {
            var entry = me.RootElement.GetProperty("organizations").EnumerateArray()
                .Single(item => item.GetProperty("organizationId").GetString() == alpha);
            Assert.Equal(parent, entry.GetProperty("parentOrganizationId").GetString());
        }

        using (var beforeFailure = await CountParentAuditEventsAsync(owner))
        {
            using var cycle = await SendAsync(
                owner,
                HttpMethod.Put,
                $"/api/organizations/{parent}/parent",
                new { parentOrganizationId = alpha },
                ownerCsrf);
            Assert.Equal(HttpStatusCode.Conflict, cycle.StatusCode);
            using var afterFailure = await CountParentAuditEventsAsync(owner);
            Assert.Equal(
                beforeFailure.RootElement.GetProperty("items").GetArrayLength(),
                afterFailure.RootElement.GetProperty("items").GetArrayLength());
        }

        foreach (var bad in new[]
                 {
                     (OrganizationIds.LocalOrganization, parent, HttpStatusCode.BadRequest),
                     (alpha, alpha, HttpStatusCode.BadRequest),
                     (alpha, "org_unknown", HttpStatusCode.NotFound),
                 })
        {
            using var response = await SendAsync(
                owner,
                HttpMethod.Put,
                $"/api/organizations/{bad.Item1}/parent",
                new { parentOrganizationId = bad.Item2 },
                ownerCsrf);
            Assert.Equal(bad.Item3, response.StatusCode);
        }

        using (var missingBody = await SendAsync(
                   owner,
                   HttpMethod.Put,
                   $"/api/organizations/{alpha}/parent",
                   new { },
                   ownerCsrf))
        {
            Assert.Equal(HttpStatusCode.BadRequest, missingBody.StatusCode);
        }

        using (var underLocal = await SendAsync(
                   owner,
                   HttpMethod.Put,
                   $"/api/organizations/{alpha}/parent",
                   new { parentOrganizationId = OrganizationIds.LocalOrganization },
                   ownerCsrf))
        {
            Assert.Equal(HttpStatusCode.OK, underLocal.StatusCode);
            using var json = JsonDocument.Parse(await underLocal.Content.ReadAsStringAsync());
            Assert.Equal(
                OrganizationIds.LocalOrganization,
                json.RootElement.GetProperty("parentOrganizationId").GetString());
            Assert.Equal(
                OrganizationIds.LocalOrganization,
                json.RootElement.GetProperty("parent").GetProperty("organizationId").GetString());
        }

        using (var restoreParent = await SendAsync(
                   owner,
                   HttpMethod.Put,
                   $"/api/organizations/{alpha}/parent",
                   new { parentOrganizationId = parent },
                   ownerCsrf))
        {
            Assert.Equal(HttpStatusCode.OK, restoreParent.StatusCode);
        }

        using (var clear = await SendAsync(
                   owner,
                   HttpMethod.Delete,
                   $"/api/organizations/{beta}/parent",
                   null,
                   ownerCsrf))
        {
            Assert.Equal(HttpStatusCode.OK, clear.StatusCode);
            using var json = JsonDocument.Parse(await clear.Content.ReadAsStringAsync());
            Assert.Equal(JsonValueKind.Null, json.RootElement.GetProperty("parentOrganizationId").ValueKind);
            Assert.Equal(JsonValueKind.Null, json.RootElement.GetProperty("parent").ValueKind);
        }

        using (var beforeRootClear = await CountParentAuditEventsAsync(owner))
        using (var clearRoot = await SendAsync(
                   owner,
                   HttpMethod.Delete,
                   $"/api/organizations/{beta}/parent",
                   null,
                   ownerCsrf))
        {
            Assert.Equal(HttpStatusCode.OK, clearRoot.StatusCode);
            using (var json = JsonDocument.Parse(await clearRoot.Content.ReadAsStringAsync()))
            {
                Assert.Equal(JsonValueKind.Null, json.RootElement.GetProperty("parentOrganizationId").ValueKind);
            }

            using var afterRootClear = await CountParentAuditEventsAsync(owner);
            Assert.Equal(
                beforeRootClear.RootElement.GetProperty("items").GetArrayLength(),
                afterRootClear.RootElement.GetProperty("items").GetArrayLength());
        }

        using (var json = JsonDocument.Parse(await owner.GetStringAsync(
                   "/api/audit/events?eventType=organization.parent.changed")))
        {
            var items = json.RootElement.GetProperty("items").EnumerateArray().ToArray();
            Assert.NotEmpty(items);
            var eventItem = items.First(
                item => item.GetProperty("target").GetProperty("id").GetString() == alpha
                    && item.GetProperty("action").GetString() == "set_parent"
                    && item.GetProperty("metadata")
                           .GetProperty("previousParentOrganizationId").ValueKind
                        == JsonValueKind.Null
                    && item.GetProperty("metadata")
                           .GetProperty("newParentOrganizationId").GetString() == parent);
            var metadata = eventItem.GetProperty("metadata");
            Assert.Equal(alpha, metadata.GetProperty("childOrganizationId").GetString());
            Assert.Equal(JsonValueKind.Null, metadata.GetProperty("previousParentOrganizationId").ValueKind);
            Assert.Equal(parent, metadata.GetProperty("newParentOrganizationId").GetString());
            Assert.Equal("success", metadata.GetProperty("outcome").GetString());
            Assert.Contains(
                items,
                item => item.GetProperty("target").GetProperty("id").GetString() == beta
                    && item.GetProperty("action").GetString() == "clear_parent"
                    && item.GetProperty("metadata").GetProperty("newParentOrganizationId").ValueKind
                        == JsonValueKind.Null);
        }

        // All built-in roles receive only the direct parent summary on the child.
        var childMembers = new List<HttpClient>();
        try
        {
            foreach (var role in new[] { "viewer", "contributor", "manager", "administrator" })
            {
                var loginName = $"child-{role}";
                await CreateUserAsync(
                    owner,
                    ownerCsrf,
                    alpha,
                    loginName,
                    "member-pass-12345",
                    [role]);
                var member = Client(server);
                childMembers.Add(member);
                await LoginAsync(member, loginName, "member-pass-12345");
                using var detail = JsonDocument.Parse(
                    await member.GetStringAsync($"/api/organizations/{alpha}"));
                AssertParentSummary(detail.RootElement.GetProperty("parent"), parent);
                Assert.Equal(
                    HttpStatusCode.NotFound,
                    (await member.GetAsync($"/api/organizations/{parent}")).StatusCode);
            }
        }
        finally
        {
            foreach (var member in childMembers)
            {
                member.Dispose();
            }
        }

        // A viewer on the parent sees direct child metadata without child access.
        await CreateUserAsync(
            owner,
            ownerCsrf,
            parent,
            "parent-viewer",
            "member-pass-12345",
            ["viewer"]);
        using var parentViewer = Client(server);
        await LoginAsync(parentViewer, "parent-viewer", "member-pass-12345");
        using (var children = JsonDocument.Parse(
                   await parentViewer.GetStringAsync($"/api/organizations/{parent}/children")))
        {
            var child = children.RootElement.GetProperty("children").EnumerateArray()
                .Single(item => item.GetProperty("organizationId").GetString() == alpha);
            Assert.Equal("Alpha Child", child.GetProperty("name").GetString());
            Assert.Equal("active", child.GetProperty("status").GetString());
            Assert.Equal(
                new[] { "name", "organizationId", "status" },
                child.EnumerateObject().Select(property => property.Name).Order().ToArray());
        }

        Assert.Equal(
            HttpStatusCode.NotFound,
            (await parentViewer.GetAsync($"/api/organizations/{alpha}")).StatusCode);

        // A child administrator without parent permission gets 404; a viewer on
        // the parent gets 403.
        var dualInfo = await CreateUserAsync(
            owner,
            ownerCsrf,
            beta,
            "dual-member",
            "member-pass-12345",
            ["administrator"]);
        var dualUserId = dualInfo.GetProperty("userId").GetString()!;
        using (var addParentViewer = await SendAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/organizations/{parent}/members",
                   new { userId = dualUserId, roles = new[] { "viewer" } },
                   ownerCsrf))
        {
            Assert.Equal(HttpStatusCode.OK, addParentViewer.StatusCode);
        }

        using var dual = Client(server);
        var (_, dualCsrf) = await LoginAsync(dual, "dual-member", "member-pass-12345");
        using var dualForbidden = await SendAsync(
            dual,
            HttpMethod.Put,
            $"/api/organizations/{beta}/parent",
            new { parentOrganizationId = parent },
            dualCsrf);
        Assert.Equal(HttpStatusCode.Forbidden, dualForbidden.StatusCode);

        var childOnlyInfo = await CreateUserAsync(
            owner,
            ownerCsrf,
            beta,
            "child-only-admin",
            "member-pass-12345",
            ["administrator"]);
        using var childOnly = Client(server);
        var (_, childOnlyCsrf) = await LoginAsync(
            childOnly,
            "child-only-admin",
            "member-pass-12345");
        using var hiddenParent = await SendAsync(
            childOnly,
            HttpMethod.Put,
            $"/api/organizations/{beta}/parent",
            new { parentOrganizationId = parent },
            childOnlyCsrf);
        Assert.Equal(HttpStatusCode.NotFound, hiddenParent.StatusCode);

        // A bound credential cannot satisfy the two-organization permission check.
        var store = new SecurityStore(Path.Combine(data.Path, "app.db"));
        var boundToken = "sf_" + Guid.NewGuid().ToString("N");
        var now = DateTimeOffset.UtcNow;
        store.CreateToken(
            new TokenRecord(
                "tok_" + Guid.NewGuid().ToString("N"),
                "hierarchy-bound",
                boundToken[..11],
                ["read", "run", "admin"],
                now,
                now.AddDays(1),
                null,
                null,
                childOnlyInfo.GetProperty("userId").GetString()!,
                beta),
            PasswordHash.Hash(boundToken));
        using var boundClient = Client(server);
        boundClient.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", boundToken);
        using var boundPut = await boundClient.PutAsJsonAsync(
            $"/api/organizations/{beta}/parent",
            new { parentOrganizationId = parent });
        Assert.Equal(HttpStatusCode.Forbidden, boundPut.StatusCode);

        // A service identity is non-human and cannot change hierarchy.
        using var createService = await SendAsync(
            owner,
            HttpMethod.Post,
            $"/api/organizations/{beta}/service-identities",
            new
            {
                name = "hierarchy-service",
                roles = new[] { "administrator" },
                scopes = new[] { "read", "run" },
            },
            ownerCsrf);
        Assert.Equal(HttpStatusCode.Created, createService.StatusCode);
        using var serviceJson = JsonDocument.Parse(
            await createService.Content.ReadAsStringAsync());
        using var serviceClient = Client(server);
        serviceClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            serviceJson.RootElement.GetProperty("token").GetString()!);
        using var servicePut = await serviceClient.PutAsJsonAsync(
            $"/api/organizations/{beta}/parent",
            new { parentOrganizationId = parent });
        Assert.Equal(HttpStatusCode.Forbidden, servicePut.StatusCode);
    }

    [Fact]
    public async Task Hierarchy_lifecycle_disabled_parent_removal_and_removed_parent()
    {
        using var data = new TempDirectory();
        await SetupOwnerAsync(data.Path);
        await using var server = await StartNetworkAsync(data.Path);

        using var owner = Client(server);
        var (_, ownerCsrf) = await LoginAsync(owner, "owner", "correct horse battery");

        var disabledParent = await CreateOrganizationAsync(owner, ownerCsrf, "Disabled Parent");
        var disabledChild = await CreateOrganizationAsync(owner, ownerCsrf, "Disabled Child");
        Assert.Equal(
            HttpStatusCode.OK,
            (await SendAsync(
                owner,
                HttpMethod.Put,
                $"/api/organizations/{disabledChild}/parent",
                new { parentOrganizationId = disabledParent },
                ownerCsrf)).StatusCode);

        using (var disable = await SendAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/organizations/{disabledParent}/disable",
                   null,
                   ownerCsrf))
        {
            Assert.Equal(HttpStatusCode.OK, disable.StatusCode);
        }

        using (var child = JsonDocument.Parse(
                   await owner.GetStringAsync($"/api/organizations/{disabledChild}")))
        {
            Assert.Equal("active", child.RootElement.GetProperty("status").GetString());
            Assert.Equal(
                disabledParent,
                child.RootElement.GetProperty("parentOrganizationId").GetString());
        }

        var newChild = await CreateOrganizationAsync(owner, ownerCsrf, "New Child");
        using (var conflict = await SendAsync(
                   owner,
                   HttpMethod.Put,
                   $"/api/organizations/{newChild}/parent",
                   new { parentOrganizationId = disabledParent },
                   ownerCsrf))
        {
            Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        }

        using (var clearDisabledParent = await SendAsync(
                   owner,
                   HttpMethod.Delete,
                   $"/api/organizations/{disabledChild}/parent",
                   null,
                   ownerCsrf))
        {
            Assert.Equal(HttpStatusCode.OK, clearDisabledParent.StatusCode);
        }

        var blockParent = await CreateOrganizationAsync(owner, ownerCsrf, "Block Parent");
        var blockChild = await CreateOrganizationAsync(owner, ownerCsrf, "Block Child");
        Assert.Equal(
            HttpStatusCode.OK,
            (await SendAsync(
                owner,
                HttpMethod.Put,
                $"/api/organizations/{blockChild}/parent",
                new { parentOrganizationId = blockParent },
                ownerCsrf)).StatusCode);

        using (var blocked = await SendAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/organizations/{blockParent}/remove",
                   null,
                   ownerCsrf))
        {
            Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
        }

        using (var parentAfterBlock = JsonDocument.Parse(
                   await owner.GetStringAsync($"/api/organizations/{blockParent}")))
        {
            Assert.Equal("active", parentAfterBlock.RootElement.GetProperty("status").GetString());
        }

        using (var childAfterBlock = JsonDocument.Parse(
                   await owner.GetStringAsync($"/api/organizations/{blockChild}")))
        {
            Assert.Equal("active", childAfterBlock.RootElement.GetProperty("status").GetString());
            Assert.Equal(
                blockParent,
                childAfterBlock.RootElement.GetProperty("parentOrganizationId").GetString());
        }

        using (var clearBlock = await SendAsync(
                   owner,
                   HttpMethod.Delete,
                   $"/api/organizations/{blockChild}/parent",
                   null,
                   ownerCsrf))
        {
            Assert.Equal(HttpStatusCode.OK, clearBlock.StatusCode);
        }

        using (var allowRemove = await SendAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/organizations/{blockParent}/remove",
                   null,
                   ownerCsrf))
        {
            Assert.Equal(HttpStatusCode.OK, allowRemove.StatusCode);
        }

        var removedParent = await CreateOrganizationAsync(owner, ownerCsrf, "Removed Parent");
        var removedChild = await CreateOrganizationAsync(owner, ownerCsrf, "Removed Child");
        Assert.Equal(
            HttpStatusCode.OK,
            (await SendAsync(
                owner,
                HttpMethod.Put,
                $"/api/organizations/{removedChild}/parent",
                new { parentOrganizationId = removedParent },
                ownerCsrf)).StatusCode);
        Assert.Equal(
            HttpStatusCode.OK,
            (await SendAsync(
                owner,
                HttpMethod.Post,
                $"/api/organizations/{removedChild}/remove",
                null,
                ownerCsrf)).StatusCode);
        using (var removedChildPut = await SendAsync(
                   owner,
                   HttpMethod.Put,
                   $"/api/organizations/{removedChild}/parent",
                   new { parentOrganizationId = removedParent },
                   ownerCsrf))
        {
            Assert.Equal(HttpStatusCode.NotFound, removedChildPut.StatusCode);
        }

        using (var removedChildClear = await SendAsync(
                   owner,
                   HttpMethod.Delete,
                   $"/api/organizations/{removedChild}/parent",
                   null,
                   ownerCsrf))
        {
            Assert.Equal(HttpStatusCode.NotFound, removedChildClear.StatusCode);
        }

        Assert.Equal(
            HttpStatusCode.OK,
            (await SendAsync(
                owner,
                HttpMethod.Post,
                $"/api/organizations/{removedParent}/remove",
                null,
                ownerCsrf)).StatusCode);

        var target = await CreateOrganizationAsync(owner, ownerCsrf, "Target Child");
        using (var removedParentConflict = await SendAsync(
                   owner,
                   HttpMethod.Put,
                   $"/api/organizations/{target}/parent",
                   new { parentOrganizationId = removedParent },
                   ownerCsrf))
        {
            Assert.Equal(HttpStatusCode.Conflict, removedParentConflict.StatusCode);
        }

        var disabledChildParent = await CreateOrganizationAsync(
            owner,
            ownerCsrf,
            "Disabled Child Parent");
        var inactiveChild = await CreateOrganizationAsync(owner, ownerCsrf, "Inactive Child");
        Assert.Equal(
            HttpStatusCode.OK,
            (await SendAsync(
                owner,
                HttpMethod.Put,
                $"/api/organizations/{inactiveChild}/parent",
                new { parentOrganizationId = disabledChildParent },
                ownerCsrf)).StatusCode);
        Assert.Equal(
            HttpStatusCode.OK,
            (await SendAsync(
                owner,
                HttpMethod.Post,
                $"/api/organizations/{inactiveChild}/disable",
                null,
                ownerCsrf)).StatusCode);
        using (var disabledChildPut = await SendAsync(
                   owner,
                   HttpMethod.Put,
                   $"/api/organizations/{inactiveChild}/parent",
                   new { parentOrganizationId = target },
                   ownerCsrf))
        {
            Assert.Equal(HttpStatusCode.Conflict, disabledChildPut.StatusCode);
        }

        using (var disabledChildClear = await SendAsync(
                   owner,
                   HttpMethod.Delete,
                   $"/api/organizations/{inactiveChild}/parent",
                   null,
                   ownerCsrf))
        {
            Assert.Equal(HttpStatusCode.OK, disabledChildClear.StatusCode);
        }

        var cycleParent = await CreateOrganizationAsync(owner, ownerCsrf, "Cycle Parent");
        var cycleChild = await CreateOrganizationAsync(owner, ownerCsrf, "Cycle Child");
        Assert.Equal(
            HttpStatusCode.OK,
            (await SendAsync(
                owner,
                HttpMethod.Put,
                $"/api/organizations/{cycleChild}/parent",
                new { parentOrganizationId = cycleParent },
                ownerCsrf)).StatusCode);
        using (var cycle = await SendAsync(
                   owner,
                   HttpMethod.Put,
                   $"/api/organizations/{cycleParent}/parent",
                   new { parentOrganizationId = cycleChild },
                   ownerCsrf))
        {
            Assert.Equal(HttpStatusCode.Conflict, cycle.StatusCode);
        }
    }

    [Fact]
    public void OpenApi_app_contract_documents_hierarchy_routes_and_fields()
    {
        using var document = JsonDocument.Parse(
            File.ReadAllText(Path.Combine(RepositoryRoot(), "openapi.app.json")));
        var paths = document.RootElement.GetProperty("paths");
        Assert.True(paths.TryGetProperty("/api/organizations/{organizationId}/children", out _));
        Assert.True(paths.TryGetProperty("/api/organizations/{organizationId}/parent", out var parentPath));
        Assert.True(parentPath.TryGetProperty("put", out _));
        Assert.True(parentPath.TryGetProperty("delete", out _));

        var schemas = document.RootElement.GetProperty("components").GetProperty("schemas");
        var organization = schemas.GetProperty("Organization").GetProperty("properties");
        Assert.True(organization.TryGetProperty("parentOrganizationId", out _));
        Assert.True(organization.TryGetProperty("parent", out _));
        var authMeOrganizations = schemas.GetProperty("AuthMe")
            .GetProperty("properties").GetProperty("organizations")
            .GetProperty("items").GetProperty("properties");
        Assert.True(authMeOrganizations.TryGetProperty("parentOrganizationId", out _));
    }

    [Fact]
    public void Audit_endpoint_rollback_restores_previous_parent()
    {
        using var data = new TempDirectory();
        var store = new SecurityStore(Path.Combine(data.Path, "app.db"));
        var first = store.CreateOrganization("First parent", null, UserIds.LocalOwner);
        var second = store.CreateOrganization("Second parent", null, UserIds.LocalOwner);
        var child = store.CreateOrganization("Rollback child", null, UserIds.LocalOwner);
        store.SetOrganizationParent(child.OrganizationId, first.OrganizationId);
        store.SetOrganizationParent(child.OrganizationId, second.OrganizationId);
        store.RestoreOrganizationParent(child.OrganizationId, first.OrganizationId);
        Assert.Equal(
            first.OrganizationId,
            store.GetOrganization(child.OrganizationId)!.ParentOrganizationId);

        var context = new DefaultHttpContext();
        var rolledBack = false;
        AuditEndpointSupport.Record(
            context,
            audit: null,
            "organization.parent.changed",
            "administration",
            "set_parent",
            "success",
            "info",
            "organization",
            child.OrganizationId,
            new
            {
                childOrganizationId = child.OrganizationId,
                previousParentOrganizationId = second.OrganizationId,
                newParentOrganizationId = first.OrganizationId,
                outcome = "success",
            },
            rollback: () =>
            {
                rolledBack = true;
                store.RestoreOrganizationParent(child.OrganizationId, second.OrganizationId);
            });
        Assert.True(rolledBack);
        Assert.Equal(
            second.OrganizationId,
            store.GetOrganization(child.OrganizationId)!.ParentOrganizationId);
    }

    private static async Task<JsonDocument> CountParentAuditEventsAsync(HttpClient owner) =>
        JsonDocument.Parse(await owner.GetStringAsync(
            "/api/audit/events?eventType=organization.parent.changed"));

    private static void AssertParentSummary(JsonElement parent, string parentOrganizationId)
    {
        Assert.Equal(parentOrganizationId, parent.GetProperty("organizationId").GetString());
        Assert.Equal("Parent Org", parent.GetProperty("name").GetString());
        Assert.Equal("active", parent.GetProperty("status").GetString());
        Assert.Equal(
            new[] { "name", "organizationId", "status" },
            parent.EnumerateObject().Select(property => property.Name).Order().ToArray());
    }

    private static async Task<string> CreateOrganizationAsync(
        HttpClient owner,
        string csrf,
        string name)
    {
        using var response = await SendAsync(
            owner,
            HttpMethod.Post,
            "/api/organizations",
            new { name },
            csrf);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return json.RootElement.GetProperty("organizationId").GetString()!;
    }

    private static async Task<JsonElement> CreateUserAsync(
        HttpClient owner,
        string csrf,
        string organizationId,
        string loginName,
        string password,
        string[] roles)
    {
        using var response = await SendAsync(
            owner,
            HttpMethod.Post,
            $"/api/organizations/{organizationId}/users",
            new
            {
                displayName = loginName,
                loginName,
                password,
                roles,
            },
            csrf);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return json.RootElement.Clone();
    }

    private static async Task<HttpResponseMessage> SendAsync(
        HttpClient client,
        HttpMethod method,
        string path,
        object? body,
        string csrf)
    {
        using var request = new HttpRequestMessage(method, path);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        request.Headers.Add("X-CSRF-Token", csrf);
        return await client.SendAsync(request);
    }

    private static async Task<(HttpResponseMessage Response, string Csrf)> LoginAsync(
        HttpClient client,
        string name,
        string password)
    {
        var response = await client.PostAsJsonAsync(
            "/api/auth/login",
            new { name, password });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var cookie = response.Headers
            .GetValues("Set-Cookie")
            .SelectMany(value => value.Split(','))
            .First(value => value.TrimStart().StartsWith(
                $"{SecurityService.CsrfCookie}=",
                StringComparison.Ordinal));
        var pair = cookie.TrimStart().Split(';')[0];
        return (response, pair[(pair.IndexOf('=') + 1)..]);
    }

    private static async Task SetupOwnerAsync(string data)
    {
        await using var local = await StartLocalAsync(data);
        using var client = local.CreateClient();
        var response = await client.PostAsJsonAsync(
            "/api/auth/setup",
            new
            {
                token = local.SetupToken,
                name = "owner",
                password = "correct horse battery",
            });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static async Task<WebServerHandle> StartLocalAsync(string data) =>
        await new WebCommand().StartAsync(new WebCommandOptions
        {
            Host = "127.0.0.1",
            Port = 0,
            DataDirectory = data,
            WorkflowsDirectory = TestWorkflowPackages.AllDirectory,
            UiDirectory = Path.Combine(data, "no-ui"),
        });

    private static Task<WebServerHandle> StartNetworkAsync(string data) =>
        new WebCommand().StartAsync(new WebCommandOptions
        {
            Host = "127.0.0.1",
            Port = 0,
            Mode = SecurityMode.Network,
            CreateCertificate = true,
            DataDirectory = data,
            WorkflowsDirectory = TestWorkflowPackages.AllDirectory,
            UiDirectory = Path.Combine(data, "no-ui"),
        });

    private static HttpClient Client(WebServerHandle server)
    {
        var handler = new HttpClientHandler
        {
            CookieContainer = new CookieContainer(),
            AllowAutoRedirect = true,
            ServerCertificateCustomValidationCallback = (_, certificate, _, _) =>
                certificate is not null
                && string.Equals(
                    TlsCertificate.Fingerprint(
                        new System.Security.Cryptography.X509Certificates.X509Certificate2(
                            certificate)),
                    server.Fingerprint,
                    StringComparison.Ordinal),
        };
        return new HttpClient(handler) { BaseAddress = server.BaseAddress };
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null
            && !File.Exists(Path.Combine(directory.FullName, "AGENTS.md")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName
            ?? throw new InvalidOperationException("The repository root was not found.");
    }

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "cronusflow-hierarchy-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            try
            {
                Directory.Delete(Path, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}
