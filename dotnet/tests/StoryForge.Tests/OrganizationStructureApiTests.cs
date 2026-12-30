using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using StoryForge.App.Security;
using StoryForge.App.Web;

namespace StoryForge.Tests;

public sealed class OrganizationStructureApiTests
{
    private static readonly object OwnerCredentials = new
    {
        name = "owner",
        password = "correct horse battery",
    };

    [Fact]
    public async Task Structure_api_lifecycle_audit_projection_relationships_and_scope()
    {
        using var temp = new StructureTempDirectory();
        await SetupOwnerAsync(temp.Path);
        await using var server = await StartNetworkAsync(temp.Path);
        using var owner = Client(server);
        var csrf = await LoginAsync(owner, "owner", "correct horse battery");

        var alpha = await CreateOrganizationAsync(owner, csrf, "Alpha Org");
        var beta = await CreateOrganizationAsync(owner, csrf, "Beta Org");
        await WaitForOrganizationProjectionAsync(temp.Path, alpha);
        await WaitForOrganizationProjectionAsync(temp.Path, beta);

        using (var createRoot = await SendAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/organizations/{alpha}/units",
                   new
                   {
                       unitType = "division",
                       name = "Operations",
                       code = "OPS",
                       effectiveFrom = "2026-01-01",
                   },
                   csrf))
        {
            Assert.Equal(HttpStatusCode.Created, createRoot.StatusCode);
            using var json = JsonDocument.Parse(await createRoot.Content.ReadAsStringAsync());
            Assert.Equal("Operations", json.RootElement.GetProperty("name").GetString());
            Assert.Equal(1, json.RootElement.GetProperty("rowVersion").GetInt32());
        }

        string rootId;
        using (var tree = JsonDocument.Parse(
                   await owner.GetStringAsync($"/api/organizations/{alpha}/units/tree")))
        {
            rootId = tree.RootElement.GetProperty("tree")[0].GetProperty("unitId").GetString()!;
        }

        using var createChild = await SendAsync(
            owner,
            HttpMethod.Post,
            $"/api/organizations/{alpha}/units",
            new
            {
                parentUnitId = rootId,
                unitType = "department",
                name = "Support",
                code = "SUP",
                effectiveFrom = "2026-02-01",
            },
            csrf);
        Assert.Equal(HttpStatusCode.Created, createChild.StatusCode);
        string childId;
        using (var childJson = JsonDocument.Parse(await createChild.Content.ReadAsStringAsync()))
        {
            childId = childJson.RootElement.GetProperty("unitId").GetString()!;
        }

        using (var tree = JsonDocument.Parse(
                   await owner.GetStringAsync($"/api/organizations/{alpha}/units/tree")))
        {
            var root = tree.RootElement.GetProperty("tree")[0];
            var child = root.GetProperty("children")[0];
            Assert.Equal(rootId, root.GetProperty("unitId").GetString());
            Assert.Equal(childId, child.GetProperty("unitId").GetString());
        }

        using (var rename = await SendAsync(
                   owner,
                   HttpMethod.Patch,
                   $"/api/organizations/{alpha}/units/{childId}",
                   new
                   {
                       unitType = "department",
                       name = "Customer Support",
                       code = "SUP",
                       description = "Front line",
                       effectiveFrom = "2026-03-01",
                       expectedRowVersion = 1,
                       changeReason = "Rename for audit",
                   },
                   csrf))
        {
            Assert.Equal(HttpStatusCode.OK, rename.StatusCode);
            using var json = JsonDocument.Parse(await rename.Content.ReadAsStringAsync());
            Assert.Equal("Customer Support", json.RootElement.GetProperty("name").GetString());
            Assert.Equal(2, json.RootElement.GetProperty("rowVersion").GetInt32());
        }

        string otherRoot;
        using (var createOther = await SendAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/organizations/{alpha}/units",
                   new
                   {
                       unitType = "team",
                       name = "Other",
                       effectiveFrom = "2026-01-15",
                   },
                   csrf))
        {
            Assert.Equal(HttpStatusCode.Created, createOther.StatusCode);
            using var json = JsonDocument.Parse(await createOther.Content.ReadAsStringAsync());
            otherRoot = json.RootElement.GetProperty("unitId").GetString()!;
        }

        using (var move = await SendAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/organizations/{alpha}/units/{childId}/move",
                   new
                   {
                       parentUnitId = otherRoot,
                       effectiveFrom = "2026-04-01",
                       expectedRowVersion = 2,
                       changeReason = "Move for audit",
                   },
                   csrf))
        {
            Assert.Equal(HttpStatusCode.OK, move.StatusCode);
            using var json = JsonDocument.Parse(await move.Content.ReadAsStringAsync());
            Assert.Equal(otherRoot, json.RootElement.GetProperty("parentUnitId").GetString());
            Assert.Equal(3, json.RootElement.GetProperty("rowVersion").GetInt32());
        }

        var staleMove = await SendAsync(
            owner,
            HttpMethod.Post,
            $"/api/organizations/{alpha}/units/{childId}/move",
            new
            {
                parentUnitId = rootId,
                effectiveFrom = "2026-04-02",
                expectedRowVersion = 2,
            },
            csrf);
        Assert.Equal(HttpStatusCode.Conflict, staleMove.StatusCode);
        staleMove.Dispose();

        using (var asOf = JsonDocument.Parse(
                   await owner.GetStringAsync(
                       $"/api/organizations/{alpha}/units/{childId}?asOf=2026-02-15")))
        {
            Assert.Equal("Support", asOf.RootElement.GetProperty("name").GetString());
            Assert.Equal(rootId, asOf.RootElement.GetProperty("parentUnitId").GetString());
        }

        using (var history = JsonDocument.Parse(
                   await owner.GetStringAsync(
                       $"/api/organizations/{alpha}/units/{childId}/history")))
        {
            Assert.Equal(3, history.RootElement.GetProperty("history").GetArrayLength());
        }

        using (var blockedArchive = await SendAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/organizations/{alpha}/units/{otherRoot}/archive",
                   new { effectiveFrom = "2026-05-01", expectedRowVersion = 1 },
                   csrf))
        {
            Assert.Equal(HttpStatusCode.Conflict, blockedArchive.StatusCode);
        }

        using (var archive = await SendAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/organizations/{alpha}/units/{childId}/archive",
                   new
                   {
                       effectiveFrom = "2026-05-01",
                       expectedRowVersion = 3,
                       changeReason = "Archive for audit",
                   },
                   csrf))
        {
            Assert.Equal(HttpStatusCode.OK, archive.StatusCode);
            using var json = JsonDocument.Parse(await archive.Content.ReadAsStringAsync());
            Assert.Equal("archived", json.RootElement.GetProperty("status").GetString());
            Assert.Equal("2026-05-01", json.RootElement.GetProperty("effectiveTo").GetString());
        }

        using (var tree = JsonDocument.Parse(
                   await owner.GetStringAsync($"/api/organizations/{alpha}/units/tree")))
        {
            var roots = tree.RootElement.GetProperty("tree").EnumerateArray().ToArray();
            Assert.Equal(2, roots.Length);
            Assert.All(
                roots,
                root => Assert.Equal(0, root.GetProperty("children").GetArrayLength()));
        }

        using (var treeAll = JsonDocument.Parse(
                   await owner.GetStringAsync(
                       $"/api/organizations/{alpha}/units/tree?includeArchived=true")))
        {
            var roots = treeAll.RootElement.GetProperty("tree").EnumerateArray().ToArray();
            Assert.Equal(2, roots.Length);
            Assert.Contains(
                roots.SelectMany(item => item.GetProperty("children").EnumerateArray()),
                child => child.GetProperty("unitId").GetString() == childId);
        }

        using (var duplicate = await SendAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/organizations/{alpha}/units",
                   new
                   {
                       unitType = "team",
                       name = " operations ",
                       effectiveFrom = "2026-01-01",
                   },
                   csrf))
        {
            Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        }

        // A unit in beta makes the audit projection distinguish organizations.
        using (var betaUnit = await SendAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/organizations/{beta}/units",
                   new
                   {
                       unitType = "team",
                       name = "Beta team",
                       effectiveFrom = "2026-01-01",
                   },
                   csrf))
        {
            Assert.Equal(HttpStatusCode.Created, betaUnit.StatusCode);
        }

        // Relationship endpoints.
        using (var relationship = await SendAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/organizations/{alpha}/relationships",
                   new
                   {
                       targetOrganizationId = beta,
                       relationshipType = "partner",
                       effectiveFrom = "2026-01-01",
                       notes = "Channel partner",
                   },
                   csrf))
        {
            Assert.Equal(HttpStatusCode.Created, relationship.StatusCode);
            using var json = JsonDocument.Parse(await relationship.Content.ReadAsStringAsync());
            Assert.Equal(beta, json.RootElement.GetProperty("targetOrganizationId").GetString());
        }

        using (var self = await SendAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/organizations/{alpha}/relationships",
                   new
                   {
                       targetOrganizationId = alpha,
                       relationshipType = "partner",
                       effectiveFrom = "2026-01-01",
                   },
                   csrf))
        {
            Assert.Equal(HttpStatusCode.BadRequest, self.StatusCode);
        }

        using (var duplicateRelationship = await SendAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/organizations/{alpha}/relationships",
                   new
                   {
                       targetOrganizationId = beta,
                       relationshipType = "partner",
                       effectiveFrom = "2026-02-01",
                   },
                   csrf))
        {
            Assert.Equal(HttpStatusCode.Conflict, duplicateRelationship.StatusCode);
        }

        string relationshipId;
        int relationshipRowVersion;
        using (var listed = JsonDocument.Parse(
                   await owner.GetStringAsync(
                       $"/api/organizations/{alpha}/relationships")))
        {
            var relationship = listed.RootElement.GetProperty("relationships")[0];
            relationshipId = relationship.GetProperty("relationshipId").GetString()!;
            relationshipRowVersion = relationship.GetProperty("rowVersion").GetInt32();
        }

        using (var ended = await SendAsync(
                   owner,
                   HttpMethod.Delete,
                   $"/api/organizations/{alpha}/relationships"
                   + $"?relationshipId={relationshipId}&effectiveTo=2026-06-01"
                   + $"&rowVersion={relationshipRowVersion}",
                   null,
                   csrf))
        {
            Assert.Equal(HttpStatusCode.OK, ended.StatusCode);
            using var json = JsonDocument.Parse(await ended.Content.ReadAsStringAsync());
            Assert.Equal("ended", json.RootElement.GetProperty("status").GetString());
            Assert.Equal("2026-06-01", json.RootElement.GetProperty("effectiveTo").GetString());
        }

        // Organization-scoped audit filtering uses the projection and never leaks beta.
        using (var alphaAudit = JsonDocument.Parse(
                   await owner.GetStringAsync(
                       $"/api/audit/events?organizationId={alpha}"
                       + "&eventType=organization.unit.created")))
        {
            var items = alphaAudit.RootElement.GetProperty("items").EnumerateArray().ToArray();
            Assert.NotEmpty(items);
            Assert.All(
                items,
                item => Assert.Equal(
                    alpha,
                    item.GetProperty("metadata").GetProperty("organizationId").GetString()));
            Assert.Contains(
                items,
                item => item.GetProperty("target").GetProperty("id").GetString() == rootId
                    && item.GetProperty("outcome").GetString() == "success"
                    && !string.IsNullOrWhiteSpace(item.GetProperty("actor").GetProperty("name").GetString()));
            Assert.DoesNotContain(
                items,
                item => item.GetProperty("metadata").GetProperty("organizationId").GetString() == beta);
        }

        foreach (var (eventType, expectedTarget, expectedAction) in new[]
                 {
                     ("organization.unit.moved", childId, "move"),
                     ("organization.unit.archived", childId, "archive"),
                     ("organization.relationship.added", relationshipId, "add"),
                     ("organization.relationship.ended", relationshipId, "end"),
                 })
        {
            using var audit = JsonDocument.Parse(
                await owner.GetStringAsync(
                    $"/api/audit/events?organizationId={alpha}"
                    + $"&eventType={eventType}"));
            var item = Assert.Single(
                audit.RootElement.GetProperty("items").EnumerateArray());
            Assert.Equal(
                expectedTarget,
                item.GetProperty("target").GetProperty("id").GetString());
            Assert.Equal(expectedAction, item.GetProperty("action").GetString());
            Assert.Equal("success", item.GetProperty("outcome").GetString());
            Assert.Equal(
                alpha,
                item.GetProperty("metadata").GetProperty("organizationId").GetString());
            Assert.False(string.IsNullOrWhiteSpace(
                item.GetProperty("actor").GetProperty("name").GetString()));
        }

        using (var renamedAudit = JsonDocument.Parse(
                   await owner.GetStringAsync(
                       $"/api/audit/events?organizationId={alpha}"
                       + "&eventType=organization.unit.renamed")))
        {
            var item = Assert.Single(
                renamedAudit.RootElement.GetProperty("items").EnumerateArray());
            var metadata = item.GetProperty("metadata");
            Assert.Equal("2026-03-01", metadata.GetProperty("effectiveFrom").GetString());
            Assert.Equal("SUP", metadata.GetProperty("code").GetString());
            Assert.Equal(
                "Rename for audit",
                metadata.GetProperty("changeReason").GetString());
        }

        using (var movedAudit = JsonDocument.Parse(
                   await owner.GetStringAsync(
                       $"/api/audit/events?organizationId={alpha}"
                       + "&eventType=organization.unit.moved")))
        {
            var item = Assert.Single(
                movedAudit.RootElement.GetProperty("items").EnumerateArray());
            var metadata = item.GetProperty("metadata");
            Assert.Equal("2026-04-01", metadata.GetProperty("effectiveFrom").GetString());
            Assert.Equal("SUP", metadata.GetProperty("code").GetString());
            Assert.Equal(
                "Move for audit",
                metadata.GetProperty("changeReason").GetString());
        }

        using (var archivedAudit = JsonDocument.Parse(
                   await owner.GetStringAsync(
                       $"/api/audit/events?organizationId={alpha}"
                       + "&eventType=organization.unit.archived")))
        {
            var item = Assert.Single(
                archivedAudit.RootElement.GetProperty("items").EnumerateArray());
            var metadata = item.GetProperty("metadata");
            Assert.Equal("2026-05-01", metadata.GetProperty("effectiveTo").GetString());
            Assert.Equal("Customer Support", metadata.GetProperty("name").GetString());
            Assert.Equal("SUP", metadata.GetProperty("code").GetString());
            Assert.Equal(
                "Archive for audit",
                metadata.GetProperty("changeReason").GetString());
        }

        using (var addedAudit = JsonDocument.Parse(
                   await owner.GetStringAsync(
                       $"/api/audit/events?organizationId={alpha}"
                       + "&eventType=organization.relationship.added")))
        {
            var metadata = Assert.Single(
                    addedAudit.RootElement.GetProperty("items").EnumerateArray())
                .GetProperty("metadata");
            Assert.Equal("2026-01-01", metadata.GetProperty("effectiveFrom").GetString());
            Assert.Equal("partner", metadata.GetProperty("relationshipType").GetString());
        }

        using (var endedAudit = JsonDocument.Parse(
                   await owner.GetStringAsync(
                       $"/api/audit/events?organizationId={alpha}"
                       + "&eventType=organization.relationship.ended")))
        {
            var metadata = Assert.Single(
                    endedAudit.RootElement.GetProperty("items").EnumerateArray())
                .GetProperty("metadata");
            Assert.Equal("2026-01-01", metadata.GetProperty("effectiveFrom").GetString());
            Assert.Equal("2026-06-01", metadata.GetProperty("effectiveTo").GetString());
            Assert.Equal("partner", metadata.GetProperty("relationshipType").GetString());
        }

        using (var connection = new SqliteConnection(
                   new SqliteConnectionStringBuilder
                   {
                       DataSource = Path.Combine(temp.Path, "audit.db"),
                       Pooling = false,
                   }.ToString()))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText =
                "SELECT COUNT(*) FROM audit_events WHERE organization_id = $org AND event_type LIKE 'organization.unit.%';";
            command.Parameters.AddWithValue("$org", alpha);
            Assert.True(Convert.ToInt64(command.ExecuteScalar()) >= 5);
            using var index = connection.CreateCommand();
            index.CommandText =
                "SELECT COUNT(*) FROM sqlite_master WHERE type = 'index' AND name = 'audit_events_organization';";
            Assert.Equal(1L, Convert.ToInt64(index.ExecuteScalar()));
        }

        // Existing hierarchy remains separate from organization relationships.
        using (var alphaOrganization = JsonDocument.Parse(
                   await owner.GetStringAsync($"/api/organizations/{alpha}")))
        {
            Assert.Equal(
                JsonValueKind.Null,
                alphaOrganization.RootElement.GetProperty("parentOrganizationId").ValueKind);
        }

        // Viewer reads structure, cannot manage it, and cannot see beta through a relationship.
        await CreateUserAsync(owner, csrf, alpha, "alpha-viewer", "viewer");
        using var viewerClient = Client(server);
        var viewerCsrf = await LoginAsync(viewerClient, "alpha-viewer", "member-pass-12345");
        using (var readTree = await viewerClient.GetAsync(
                   $"/api/organizations/{alpha}/units/tree"))
        {
            Assert.Equal(HttpStatusCode.OK, readTree.StatusCode);
        }

        using (var viewerCreate = await SendAsync(
                   viewerClient,
                   HttpMethod.Post,
                   $"/api/organizations/{alpha}/units",
                   new
                   {
                       unitType = "team",
                       name = "Viewer unit",
                       effectiveFrom = "2026-01-01",
                   },
                   viewerCsrf))
        {
            Assert.Equal(HttpStatusCode.Forbidden, viewerCreate.StatusCode);
        }

        using (var viewerRelationship = await SendAsync(
                   viewerClient,
                   HttpMethod.Post,
                   $"/api/organizations/{alpha}/relationships",
                   new
                   {
                       targetOrganizationId = beta,
                       relationshipType = "supplier",
                       effectiveFrom = "2026-01-01",
                   },
                   viewerCsrf))
        {
            Assert.Equal(HttpStatusCode.Forbidden, viewerRelationship.StatusCode);
        }

        Assert.Equal(
            HttpStatusCode.NotFound,
            (await viewerClient.GetAsync($"/api/organizations/{beta}")).StatusCode);
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await viewerClient.GetAsync($"/api/organizations/{beta}/units")).StatusCode);

        // A service identity cannot call human-only structure manage routes.
        using (var createService = await SendAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/organizations/{alpha}/service-identities",
                   new
                   {
                       name = "structure-service",
                       roles = new[] { "administrator" },
                       scopes = new[] { "read", "run" },
                   },
                   csrf))
        {
            Assert.Equal(HttpStatusCode.Created, createService.StatusCode);
            using var serviceJson = JsonDocument.Parse(
                await createService.Content.ReadAsStringAsync());
            using var serviceClient = Client(server);
            serviceClient.DefaultRequestHeaders.Authorization =
                new System.Net.Http.Headers.AuthenticationHeaderValue(
                    "Bearer",
                    serviceJson.RootElement.GetProperty("token").GetString()!);
            using var response = await serviceClient.PostAsJsonAsync(
                $"/api/organizations/{alpha}/units",
                new
                {
                    unitType = "team",
                    name = "Service unit",
                    effectiveFrom = "2026-01-01",
                });
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }

        Assert.Equal(alpha, await ReadOrganizationIdAsync(owner, alpha));
    }

    [Fact]
    public async Task Audit_failure_rolls_back_unit_and_relationship_mutations()
    {
        using var temp = new StructureTempDirectory();
        await SetupOwnerAsync(temp.Path);
        await using var server = await StartAsync(temp.Path);
        using var owner = Client(server);
        var csrf = await LoginAsync(owner, "owner", "correct horse battery");
        var alpha = await CreateOrganizationAsync(owner, csrf, "Rollback Org");
        var beta = await CreateOrganizationAsync(owner, csrf, "Rollback Partner");
        var gamma = await CreateOrganizationAsync(owner, csrf, "Rollback Other Partner");
        await WaitForOrganizationProjectionAsync(temp.Path, alpha);
        await WaitForOrganizationProjectionAsync(temp.Path, beta);
        await WaitForOrganizationProjectionAsync(temp.Path, gamma);

        string rootId;
        using (var createRoot = await SendAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/organizations/{alpha}/units",
                   new { unitType = "division", name = "Root", effectiveFrom = "2026-01-01" },
                   csrf))
        {
            Assert.Equal(HttpStatusCode.Created, createRoot.StatusCode);
            using var json = JsonDocument.Parse(await createRoot.Content.ReadAsStringAsync());
            rootId = json.RootElement.GetProperty("unitId").GetString()!;
        }

        string childId;
        using (var createChild = await SendAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/organizations/{alpha}/units",
                   new
                   {
                       parentUnitId = rootId,
                       unitType = "team",
                       name = "Child",
                       effectiveFrom = "2026-02-01",
                   },
                   csrf))
        {
            Assert.Equal(HttpStatusCode.Created, createChild.StatusCode);
            using var json = JsonDocument.Parse(await createChild.Content.ReadAsStringAsync());
            childId = json.RootElement.GetProperty("unitId").GetString()!;
        }

        string relationshipId;
        int relationshipRowVersion;
        using (var createRelationship = await SendAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/organizations/{alpha}/relationships",
                   new
                   {
                       targetOrganizationId = beta,
                       relationshipType = "partner",
                       effectiveFrom = "2026-01-01",
                   },
                   csrf))
        {
            Assert.Equal(HttpStatusCode.Created, createRelationship.StatusCode);
            using var json = JsonDocument.Parse(await createRelationship.Content.ReadAsStringAsync());
            relationshipId = json.RootElement.GetProperty("relationshipId").GetString()!;
            relationshipRowVersion = json.RootElement.GetProperty("rowVersion").GetInt32();
        }

        using (var auditDb = new SqliteConnection(
                   new SqliteConnectionStringBuilder
                   {
                       DataSource = Path.Combine(temp.Path, "audit.db"),
                       Pooling = false,
                   }.ToString()))
        {
            auditDb.Open();
            using var trigger = auditDb.CreateCommand();
            trigger.CommandText = """
                CREATE TRIGGER fail_structure_audit BEFORE INSERT ON audit_events
                WHEN NEW.event_type LIKE 'organization.unit.%'
                   OR NEW.event_type LIKE 'organization.relationship.%'
                BEGIN
                    SELECT RAISE(ABORT, 'structure audit insert blocked');
                END;
                """;
            trigger.ExecuteNonQuery();
        }

        // Force the audit outbox fallback to fail too, so the mandatory write fails.
        Directory.CreateDirectory(Path.Combine(temp.Path, "audit-outbox.ndjson"));

        using (var failedCreate = await SendAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/organizations/{alpha}/units",
                   new { unitType = "team", name = "Should rollback", effectiveFrom = "2026-01-01" },
                   csrf))
        {
            Assert.Equal(HttpStatusCode.ServiceUnavailable, failedCreate.StatusCode);
        }

        using (var units = JsonDocument.Parse(
                   await owner.GetStringAsync(
                       $"/api/organizations/{alpha}/units?includeArchived=true")))
        {
            var names = units.RootElement.GetProperty("units").EnumerateArray()
                .Select(item => item.GetProperty("name").GetString() ?? string.Empty)
                .ToArray();
            Assert.Equal(new[] { "Child", "Root" }, names.Order().ToArray());
        }

        using (var failedMove = await SendAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/organizations/{alpha}/units/{childId}/move",
                   new
                   {
                       parentUnitId = (string?)null,
                       effectiveFrom = "2026-03-01",
                       expectedRowVersion = 1,
                   },
                   csrf))
        {
            Assert.Equal(HttpStatusCode.ServiceUnavailable, failedMove.StatusCode);
        }

        using (var failedUpdate = await SendAsync(
                   owner,
                   HttpMethod.Patch,
                   $"/api/organizations/{alpha}/units/{childId}",
                   new
                   {
                       unitType = "team",
                       name = "Should rollback update",
                       effectiveFrom = "2026-04-01",
                       expectedRowVersion = 1,
                   },
                   csrf))
        {
            Assert.Equal(HttpStatusCode.ServiceUnavailable, failedUpdate.StatusCode);
        }

        using (var failedArchive = await SendAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/organizations/{alpha}/units/{childId}/archive",
                   new { effectiveFrom = "2026-05-01", expectedRowVersion = 1 },
                   csrf))
        {
            Assert.Equal(HttpStatusCode.ServiceUnavailable, failedArchive.StatusCode);
        }

        using (var failedRelationship = await SendAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/organizations/{alpha}/relationships",
                   new
                   {
                       targetOrganizationId = gamma,
                       relationshipType = "supplier",
                       effectiveFrom = "2026-01-01",
                   },
                   csrf))
        {
            Assert.Equal(HttpStatusCode.ServiceUnavailable, failedRelationship.StatusCode);
        }

        using (var failedEnd = await SendAsync(
                   owner,
                   HttpMethod.Delete,
                   $"/api/organizations/{alpha}/relationships"
                   + $"?relationshipId={relationshipId}&effectiveTo=2026-06-01"
                   + $"&rowVersion={relationshipRowVersion}",
                   null,
                   csrf))
        {
            Assert.Equal(HttpStatusCode.ServiceUnavailable, failedEnd.StatusCode);
        }

        using (var child = JsonDocument.Parse(
                   await owner.GetStringAsync(
                       $"/api/organizations/{alpha}/units/{childId}?asOf=2026-03-15")))
        {
            Assert.Equal("Child", child.RootElement.GetProperty("name").GetString());
            Assert.Equal("active", child.RootElement.GetProperty("status").GetString());
            Assert.Equal(rootId, child.RootElement.GetProperty("parentUnitId").GetString());
            Assert.Equal(1, child.RootElement.GetProperty("rowVersion").GetInt32());
        }

        using (var history = JsonDocument.Parse(
                   await owner.GetStringAsync(
                       $"/api/organizations/{alpha}/units/{childId}/history")))
        {
            Assert.Equal(1, history.RootElement.GetProperty("history").GetArrayLength());
        }

        using (var relationships = JsonDocument.Parse(
                   await owner.GetStringAsync(
                       $"/api/organizations/{alpha}/relationships")))
        {
            var item = Assert.Single(
                relationships.RootElement.GetProperty("relationships").EnumerateArray());
            Assert.Equal(beta, item.GetProperty("targetOrganizationId").GetString());
            Assert.Equal("active", item.GetProperty("status").GetString());
            Assert.Equal(JsonValueKind.Null, item.GetProperty("effectiveTo").ValueKind);
            Assert.Equal(1, item.GetProperty("rowVersion").GetInt32());
        }
    }

    [Fact]
    public async Task Structure_routes_enforce_role_matrix_and_human_only_manage_principals()
    {
        using var temp = new StructureTempDirectory();
        await SetupOwnerAsync(temp.Path);
        await using var server = await StartNetworkAsync(temp.Path);
        using var owner = Client(server);
        var ownerCsrf = await LoginAsync(owner, "owner", "correct horse battery");
        var alpha = await CreateOrganizationAsync(owner, ownerCsrf, "Matrix Alpha");
        var beta = await CreateOrganizationAsync(owner, ownerCsrf, "Matrix Beta");
        var gamma = await CreateOrganizationAsync(owner, ownerCsrf, "Matrix Gamma");
        await WaitForOrganizationProjectionAsync(temp.Path, alpha);
        await WaitForOrganizationProjectionAsync(temp.Path, beta);
        await WaitForOrganizationProjectionAsync(temp.Path, gamma);

        string rootId;
        using (var createRoot = await SendAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/organizations/{alpha}/units",
                   new
                   {
                       unitType = "division",
                       name = "Matrix root",
                       effectiveFrom = "2026-01-01",
                   },
                   ownerCsrf))
        {
            Assert.Equal(HttpStatusCode.Created, createRoot.StatusCode);
            using var json = JsonDocument.Parse(await createRoot.Content.ReadAsStringAsync());
            rootId = json.RootElement.GetProperty("unitId").GetString()!;
        }

        string childId;
        using (var createChild = await SendAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/organizations/{alpha}/units",
                   new
                   {
                       parentUnitId = rootId,
                       unitType = "team",
                       name = "Matrix child",
                       effectiveFrom = "2026-02-01",
                   },
                   ownerCsrf))
        {
            Assert.Equal(HttpStatusCode.Created, createChild.StatusCode);
            using var json = JsonDocument.Parse(await createChild.Content.ReadAsStringAsync());
            childId = json.RootElement.GetProperty("unitId").GetString()!;
        }

        string relationshipId;
        int relationshipRowVersion;
        using (var createRelationship = await SendAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/organizations/{alpha}/relationships",
                   new
                   {
                       targetOrganizationId = beta,
                       relationshipType = "partner",
                       effectiveFrom = "2026-01-01",
                   },
                   ownerCsrf))
        {
            Assert.Equal(HttpStatusCode.Created, createRelationship.StatusCode);
            using var json = JsonDocument.Parse(await createRelationship.Content.ReadAsStringAsync());
            relationshipId = json.RootElement.GetProperty("relationshipId").GetString()!;
            relationshipRowVersion = json.RootElement.GetProperty("rowVersion").GetInt32();
        }

        await CreateUserAsync(owner, ownerCsrf, beta, "matrix-foreign", "viewer");
        using var foreignClient = Client(server);
        var foreignCsrf = await LoginAsync(
            foreignClient, "matrix-foreign", "member-pass-12345");

        var clients = new Dictionary<
            string,
            (HttpClient Client, string Csrf)>(StringComparer.Ordinal);
        foreach (var (role, login) in new[]
                 {
                     ("administrator", "matrix-admin"),
                     ("manager", "matrix-manager"),
                     ("contributor", "matrix-contributor"),
                     ("viewer", "matrix-viewer"),
                 })
        {
            await CreateUserAsync(owner, ownerCsrf, alpha, login, role);
            var client = Client(server);
            var csrf = await LoginAsync(client, login, "member-pass-12345");
            clients[role] = (client, csrf);
        }

        string serviceToken;
        using (var createService = await SendAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/organizations/{alpha}/service-identities",
                   new
                   {
                       name = "matrix-structure-service",
                       roles = new[] { "administrator" },
                       scopes = new[] { "read", "run" },
                   },
                   ownerCsrf))
        {
            Assert.Equal(HttpStatusCode.Created, createService.StatusCode);
            using var json = JsonDocument.Parse(await createService.Content.ReadAsStringAsync());
            serviceToken = json.RootElement.GetProperty("token").GetString()!;
        }

        using var serviceClient = Client(server);
        serviceClient.DefaultRequestHeaders.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue(
                "Bearer", serviceToken);

        string agentToken;
        using (var createAgent = await SendAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/organizations/{alpha}/agents",
                   new
                   {
                       name = "matrix-structure-agent",
                       description = "Test",
                       instructions = "Test instructions",
                       roles = new[] { "administrator" },
                   },
                   ownerCsrf))
        {
            Assert.Equal(HttpStatusCode.Created, createAgent.StatusCode);
            using var json = JsonDocument.Parse(await createAgent.Content.ReadAsStringAsync());
            agentToken = json.RootElement.GetProperty("token")
                .GetProperty("token").GetString()!;
        }

        using var agentClient = Client(server);
        agentClient.DefaultRequestHeaders.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue(
                "Bearer", agentToken);

        var readRoutes = new[]
        {
            $"/api/organizations/{alpha}/units",
            $"/api/organizations/{alpha}/units/tree",
            $"/api/organizations/{alpha}/units/{rootId}",
            $"/api/organizations/{alpha}/units/{childId}/history",
            $"/api/organizations/{alpha}/relationships",
        };
        foreach (var path in readRoutes)
        {
            foreach (var role in new[]
                     {
                         "administrator",
                         "manager",
                         "contributor",
                         "viewer",
                     })
            {
                var (client, _) = clients[role];
                using var response = await client.GetAsync(path);
                Assert.Equal(
                    HttpStatusCode.OK,
                    response.StatusCode);
            }

            using var ownerResponse = await owner.GetAsync(path);
            Assert.Equal(HttpStatusCode.OK, ownerResponse.StatusCode);
            using var foreignResponse = await foreignClient.GetAsync(path);
            Assert.Equal(HttpStatusCode.NotFound, foreignResponse.StatusCode);
            using var anonymousResponse = await Client(server).GetAsync(path);
            Assert.Equal(HttpStatusCode.Unauthorized, anonymousResponse.StatusCode);
        }

        async Task AssertManageDeniedAsync(
            HttpMethod method,
            string path,
            object? body)
        {
            foreach (var role in new[] { "viewer", "manager", "contributor" })
            {
                var (client, csrf) = clients[role];
                using var response = await SendAsync(
                    client, method, path, body, csrf);
                Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            }

            using var foreign = await SendAsync(
                foreignClient, method, path, body, foreignCsrf);
            Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
            foreach (var bearer in new[] { serviceClient, agentClient })
            {
                using var request = new HttpRequestMessage(method, path);
                if (body is not null)
                {
                    request.Content = JsonContent.Create(body);
                }

                using var response = await bearer.SendAsync(request);
                Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            }
        }

        async Task<HttpResponseMessage> SendAdminAsync(
            HttpMethod method,
            string path,
            object? body)
        {
            var (client, csrf) = clients["administrator"];
            return await SendAsync(client, method, path, body, csrf);
        }

        var unitsPath = $"/api/organizations/{alpha}/units";
        await AssertManageDeniedAsync(
            HttpMethod.Post,
            unitsPath,
            new
            {
                unitType = "team",
                name = "Denied create",
                effectiveFrom = "2026-01-01",
            });
        using (var created = await SendAdminAsync(
                   HttpMethod.Post,
                   unitsPath,
                   new
                   {
                       unitType = "team",
                       name = "Admin created",
                       effectiveFrom = "2026-01-01",
                   }))
        {
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        }

        var patchBody = new
        {
            unitType = "division",
            name = "Denied root update",
            effectiveFrom = "2026-03-01",
            expectedRowVersion = 1,
        };
        await AssertManageDeniedAsync(
            HttpMethod.Patch,
            $"/api/organizations/{alpha}/units/{rootId}",
            patchBody);
        using (var updated = await SendAdminAsync(
                   HttpMethod.Patch,
                   $"/api/organizations/{alpha}/units/{rootId}",
                   new
                   {
                       unitType = "division",
                       name = "Admin root update",
                       effectiveFrom = "2026-03-01",
                       expectedRowVersion = 1,
                   }))
        {
            Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        }

        await AssertManageDeniedAsync(
            HttpMethod.Post,
            $"/api/organizations/{alpha}/units/{childId}/move",
            new
            {
                parentUnitId = (string?)null,
                effectiveFrom = "2026-03-02",
                expectedRowVersion = 1,
            });
        using (var moved = await SendAdminAsync(
                   HttpMethod.Post,
                   $"/api/organizations/{alpha}/units/{childId}/move",
                   new
                   {
                       parentUnitId = (string?)null,
                       effectiveFrom = "2026-03-02",
                       expectedRowVersion = 1,
                   }))
        {
            Assert.Equal(HttpStatusCode.OK, moved.StatusCode);
        }

        await AssertManageDeniedAsync(
            HttpMethod.Post,
            $"/api/organizations/{alpha}/units/{childId}/archive",
            new { effectiveFrom = "2026-04-01", expectedRowVersion = 2 });
        using (var archived = await SendAdminAsync(
                   HttpMethod.Post,
                   $"/api/organizations/{alpha}/units/{childId}/archive",
                   new { effectiveFrom = "2026-04-01", expectedRowVersion = 2 }))
        {
            Assert.Equal(HttpStatusCode.OK, archived.StatusCode);
        }

        var relationshipsPath = $"/api/organizations/{alpha}/relationships";
        await AssertManageDeniedAsync(
            HttpMethod.Post,
            relationshipsPath,
            new
            {
                targetOrganizationId = gamma,
                relationshipType = "supplier",
                effectiveFrom = "2026-01-01",
            });
        using (var createdRelationship = await SendAdminAsync(
                   HttpMethod.Post,
                   relationshipsPath,
                   new
                   {
                       targetOrganizationId = gamma,
                       relationshipType = "supplier",
                       effectiveFrom = "2026-01-01",
                   }))
        {
            Assert.Equal(HttpStatusCode.Created, createdRelationship.StatusCode);
        }

        var endPath = $"{relationshipsPath}?relationshipId={relationshipId}"
            + $"&effectiveTo=2026-06-01&rowVersion={relationshipRowVersion}";
        await AssertManageDeniedAsync(HttpMethod.Delete, endPath, null);
        using (var ended = await SendAdminAsync(HttpMethod.Delete, endPath, null))
        {
            Assert.Equal(HttpStatusCode.OK, ended.StatusCode);
        }
    }

    [Fact]
    public async Task Cross_organization_unit_and_relationship_identifiers_are_rejected()
    {
        using var temp = new StructureTempDirectory();
        await SetupOwnerAsync(temp.Path);
        await using var server = await StartNetworkAsync(temp.Path);
        using var owner = Client(server);
        var csrf = await LoginAsync(owner, "owner", "correct horse battery");
        var alpha = await CreateOrganizationAsync(owner, csrf, "Isolation Alpha");
        var beta = await CreateOrganizationAsync(owner, csrf, "Isolation Beta");
        var gamma = await CreateOrganizationAsync(owner, csrf, "Isolation Gamma");
        await WaitForOrganizationProjectionAsync(temp.Path, alpha);
        await WaitForOrganizationProjectionAsync(temp.Path, beta);
        await WaitForOrganizationProjectionAsync(temp.Path, gamma);

        string alphaRoot;
        using (var createAlphaRoot = await SendAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/organizations/{alpha}/units",
                   new
                   {
                       unitType = "division",
                       name = "Alpha root",
                       effectiveFrom = "2026-01-01",
                   },
                   csrf))
        {
            Assert.Equal(HttpStatusCode.Created, createAlphaRoot.StatusCode);
            using var json = JsonDocument.Parse(
                await createAlphaRoot.Content.ReadAsStringAsync());
            alphaRoot = json.RootElement.GetProperty("unitId").GetString()!;
        }

        string betaRoot;
        using (var createBetaRoot = await SendAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/organizations/{beta}/units",
                   new
                   {
                       unitType = "division",
                       name = "Beta root",
                       effectiveFrom = "2026-01-01",
                   },
                   csrf))
        {
            Assert.Equal(HttpStatusCode.Created, createBetaRoot.StatusCode);
            using var json = JsonDocument.Parse(
                await createBetaRoot.Content.ReadAsStringAsync());
            betaRoot = json.RootElement.GetProperty("unitId").GetString()!;
        }

        string betaRelationshipId;
        int betaRelationshipRowVersion;
        using (var createBetaRelationship = await SendAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/organizations/{beta}/relationships",
                   new
                   {
                       targetOrganizationId = alpha,
                       relationshipType = "partner",
                       effectiveFrom = "2026-01-01",
                   },
                   csrf))
        {
            Assert.Equal(HttpStatusCode.Created, createBetaRelationship.StatusCode);
            using var json = JsonDocument.Parse(
                await createBetaRelationship.Content.ReadAsStringAsync());
            betaRelationshipId = json.RootElement
                .GetProperty("relationshipId").GetString()!;
            betaRelationshipRowVersion = json.RootElement
                .GetProperty("rowVersion").GetInt32();
        }

        using (var getBetaUnit = await owner.GetAsync(
                   $"/api/organizations/{alpha}/units/{betaRoot}"))
        {
            Assert.Equal(HttpStatusCode.NotFound, getBetaUnit.StatusCode);
        }

        using (var getBetaHistory = await owner.GetAsync(
                   $"/api/organizations/{alpha}/units/{betaRoot}/history"))
        {
            Assert.Equal(HttpStatusCode.NotFound, getBetaHistory.StatusCode);
        }

        using (var updateBetaUnit = await SendAsync(
                   owner,
                   HttpMethod.Patch,
                   $"/api/organizations/{alpha}/units/{betaRoot}",
                   new
                   {
                       unitType = "division",
                       name = "Cross update",
                       effectiveFrom = "2026-02-01",
                       expectedRowVersion = 1,
                   },
                   csrf))
        {
            Assert.Equal(HttpStatusCode.NotFound, updateBetaUnit.StatusCode);
        }

        using (var moveBetaUnit = await SendAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/organizations/{alpha}/units/{betaRoot}/move",
                   new
                   {
                       parentUnitId = alphaRoot,
                       effectiveFrom = "2026-02-01",
                       expectedRowVersion = 1,
                   },
                   csrf))
        {
            Assert.Equal(HttpStatusCode.NotFound, moveBetaUnit.StatusCode);
        }

        using (var archiveBetaUnit = await SendAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/organizations/{alpha}/units/{betaRoot}/archive",
                   new { effectiveFrom = "2026-02-01", expectedRowVersion = 1 },
                   csrf))
        {
            Assert.Equal(HttpStatusCode.NotFound, archiveBetaUnit.StatusCode);
        }

        using (var createUnderBetaParent = await SendAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/organizations/{alpha}/units",
                   new
                   {
                       parentUnitId = betaRoot,
                       unitType = "team",
                       name = "Cross parent",
                       effectiveFrom = "2026-01-01",
                   },
                   csrf))
        {
            Assert.Equal(HttpStatusCode.NotFound, createUnderBetaParent.StatusCode);
        }

        using (var createBetaUnderAlphaParent = await SendAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/organizations/{beta}/units",
                   new
                   {
                       parentUnitId = alphaRoot,
                       unitType = "team",
                       name = "Cross parent beta",
                       effectiveFrom = "2026-01-01",
                   },
                   csrf))
        {
            Assert.Equal(HttpStatusCode.NotFound, createBetaUnderAlphaParent.StatusCode);
        }

        using (var moveUnderBetaParent = await SendAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/organizations/{alpha}/units/{alphaRoot}/move",
                   new
                   {
                       parentUnitId = betaRoot,
                       effectiveFrom = "2026-02-01",
                       expectedRowVersion = 1,
                   },
                   csrf))
        {
            Assert.Equal(HttpStatusCode.NotFound, moveUnderBetaParent.StatusCode);
        }

        using (var listed = JsonDocument.Parse(
                   await owner.GetStringAsync(
                       $"/api/organizations/{alpha}/relationships")))
        {
            Assert.DoesNotContain(
                listed.RootElement.GetProperty("relationships").EnumerateArray(),
                item => item.GetProperty("relationshipId").GetString()
                    == betaRelationshipId);
        }

        using (var endBetaRelationship = await SendAsync(
                   owner,
                   HttpMethod.Delete,
                   $"/api/organizations/{alpha}/relationships"
                   + $"?relationshipId={betaRelationshipId}"
                   + $"&effectiveTo=2026-06-01"
                   + $"&rowVersion={betaRelationshipRowVersion}",
                   null,
                   csrf))
        {
            Assert.Equal(HttpStatusCode.NotFound, endBetaRelationship.StatusCode);
        }

        // The beta rows are unchanged after all rejected cross-organization calls.
        using (var betaUnit = JsonDocument.Parse(
                   await owner.GetStringAsync(
                       $"/api/organizations/{beta}/units/{betaRoot}")))
        {
            Assert.Equal(
                "Beta root",
                betaUnit.RootElement.GetProperty("name").GetString());
            Assert.Equal(1, betaUnit.RootElement.GetProperty("rowVersion").GetInt32());
        }

        using (var betaRelationships = JsonDocument.Parse(
                   await owner.GetStringAsync(
                       $"/api/organizations/{beta}/relationships")))
        {
            var relationship = Assert.Single(
                betaRelationships.RootElement.GetProperty("relationships")
                    .EnumerateArray());
            Assert.Equal(betaRelationshipId, relationship
                .GetProperty("relationshipId").GetString());
            Assert.Equal("active", relationship.GetProperty("status").GetString());
        }
    }

    private static async Task<string> ReadOrganizationIdAsync(
        HttpClient client,
        string organizationId)
    {
        using var response = await client.GetAsync($"/api/organizations/{organizationId}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return json.RootElement.GetProperty("organizationId").GetString()!;
    }

    private static async Task CreateUserAsync(
        HttpClient owner,
        string csrf,
        string organizationId,
        string loginName,
        string role)
    {
        using var response = await SendAsync(
            owner,
            HttpMethod.Post,
            $"/api/organizations/{organizationId}/users",
            new
            {
                displayName = loginName,
                loginName,
                password = "member-pass-12345",
                roles = new[] { role },
            },
            csrf);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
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

    private static async Task WaitForOrganizationProjectionAsync(
        string dataDirectory,
        string organizationId)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(10);
        while (DateTimeOffset.UtcNow < deadline)
        {
            using (var connection = new SqliteConnection(
                       new SqliteConnectionStringBuilder
                       {
                           DataSource = Path.Combine(dataDirectory, "organization.db"),
                           Pooling = false,
                       }.ToString()))
            {
                await connection.OpenAsync();
                using var command = connection.CreateCommand();
                command.CommandText =
                    "SELECT COUNT(*) FROM organizations WHERE organization_id = $id;";
                command.Parameters.AddWithValue("$id", organizationId);
                if (Convert.ToInt64(await command.ExecuteScalarAsync()) > 0)
                {
                    return;
                }
            }

            await Task.Delay(100);
        }

        Assert.Fail($"Organization '{organizationId}' was not projected into organization.db.");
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

    private static async Task SetupOwnerAsync(string data)
    {
        await using var local = await StartAsync(data);
        using var client = local.CreateClient();
        using var response = await client.PostAsJsonAsync(
            "/api/auth/setup",
            new
            {
                token = local.SetupToken,
                name = "owner",
                password = "correct horse battery",
            });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static Task<WebServerHandle> StartAsync(string data) =>
        new WebCommand().StartAsync(new WebCommandOptions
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

    private static async Task<string> LoginAsync(
        HttpClient client,
        string name,
        string password)
    {
        using var response = await client.PostAsJsonAsync(
            "/api/auth/login",
            new { name, password });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var cookies = response.Headers
            .GetValues("Set-Cookie")
            .SelectMany(value => value.Split(','))
            .Select(value => value.TrimStart())
            .ToArray();
        var csrf = cookies.First(value => value.StartsWith(
            $"{SecurityService.CsrfCookie}=",
            StringComparison.Ordinal));
        var pair = csrf.Split(';')[0];
        return pair[(pair.IndexOf('=') + 1)..];
    }

    private sealed class StructureTempDirectory : IDisposable
    {
        public StructureTempDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "storyforge-structure-api-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            SqliteConnection.ClearAllPools();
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
