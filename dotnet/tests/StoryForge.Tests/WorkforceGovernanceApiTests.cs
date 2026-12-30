using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using StoryForge.App.Security;
using StoryForge.App.Web;
using StoryForge.Conductor.Projects;
using StoryForge.Core.Organizations;
using StoryForge.Core.Users;

namespace StoryForge.Tests;

public sealed class WorkforceGovernanceApiTests
{
    [Fact]
    public async Task Workforce_api_lifecycle_positions_assignments_reporting_and_audit()
    {
        using var temp = new ApiTempDirectory();
        await SetupOwnerAsync(temp.Path);
        await using var server = await StartNetworkAsync(temp.Path);
        using var owner = Client(server);
        var csrf = await LoginAsync(owner, "owner", "correct horse battery");

        var alpha = await CreateOrganizationAsync(owner, csrf, "Workforce Alpha");
        var beta = await CreateOrganizationAsync(owner, csrf, "Workforce Beta");
        await WaitForOrganizationProjectionAsync(temp.Path, alpha);
        await WaitForOrganizationProjectionAsync(temp.Path, beta);

        var alphaUnit = await CreateUnitAsync(owner, csrf, alpha, null, "Analysis", "ANL");
        var betaUnit = await CreateUnitAsync(owner, csrf, beta, null, "Beta Ops", "BOP");

        var jobDefinitionId = await CreateJsonAsync(
            owner,
            csrf,
            HttpMethod.Post,
            $"/api/organizations/{alpha}/workforce/job-definitions",
            new { code = "ENG", jobFamily = "Engineering" },
            HttpStatusCode.Created,
            "jobDefinitionId");
        var jobVersionId = await CreateJsonAsync(
            owner,
            csrf,
            HttpMethod.Post,
            $"/api/organizations/{alpha}/workforce/job-definitions/{jobDefinitionId}/versions",
            new
            {
                versionNo = 1,
                title = "Engineer",
                effectiveFrom = "2026-01-01",
                duties = new[] { "Build products" },
            },
            HttpStatusCode.Created,
            "jobVersionId");
        using (var publish = await SendAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/organizations/{alpha}/workforce/job-definitions/{jobDefinitionId}/versions/{jobVersionId}/publish",
                   new { expectedRowVersion = 1 },
                   csrf))
        {
            Assert.Equal(HttpStatusCode.OK, publish.StatusCode);
        }

        // Cross-organization unit is rejected before the position write.
        using (var crossUnit = await SendAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/organizations/{alpha}/workforce/positions",
                   new
                   {
                       unitId = betaUnit,
                       jobDefinitionId,
                       jobVersionId,
                       code = "SE-BAD",
                       headcount = 1,
                       status = "active",
                       effectiveFrom = "2026-01-01",
                   },
                   csrf))
        {
            Assert.Equal(HttpStatusCode.BadRequest, crossUnit.StatusCode);
        }

        using (var positions = JsonDocument.Parse(
                   await owner.GetStringAsync(
                       $"/api/organizations/{alpha}/workforce/positions")))
        {
            Assert.Empty(positions.RootElement.GetProperty("positions").EnumerateArray());
        }

        var positionId = await CreateJsonAsync(
            owner,
            csrf,
            HttpMethod.Post,
            $"/api/organizations/{alpha}/workforce/positions",
            new
            {
                unitId = alphaUnit,
                jobDefinitionId,
                jobVersionId,
                code = "SE-1",
                headcount = 1,
                status = "active",
                effectiveFrom = "2026-01-01",
            },
            HttpStatusCode.Created,
            "positionId");
        var managerPositionId = await CreateJsonAsync(
            owner,
            csrf,
            HttpMethod.Post,
            $"/api/organizations/{alpha}/workforce/positions",
            new
            {
                unitId = alphaUnit,
                jobDefinitionId,
                jobVersionId,
                code = "SE-2",
                headcount = 1,
                status = "active",
                effectiveFrom = "2026-01-01",
            },
            HttpStatusCode.Created,
            "positionId");

        using (var reporting = await SendAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/organizations/{alpha}/workforce/positions/{positionId}/reporting-relationships",
                   new
                   {
                       reportsToPositionId = managerPositionId,
                       relationshipType = "administrative",
                       effectiveFrom = "2026-01-01",
                   },
                   csrf))
        {
            Assert.Equal(HttpStatusCode.Created, reporting.StatusCode);
        }

        // Host archive pre-check blocks archiving a unit with an open position.
        using (var blockedArchive = await SendAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/organizations/{alpha}/units/{alphaUnit}/archive",
                   new { effectiveFrom = "2026-06-01", expectedRowVersion = 1 },
                   csrf))
        {
            Assert.Equal(HttpStatusCode.Conflict, blockedArchive.StatusCode);
        }

        var memberId = await CreateJsonAsync(
            owner,
            csrf,
            HttpMethod.Post,
            $"/api/organizations/{alpha}/workforce/members",
            new
            {
                givenName = "Ada",
                familyName = "Lovelace",
                primaryEngagementType = "employee",
            },
            HttpStatusCode.Created,
            "memberId");
        var otherMemberId = await CreateJsonAsync(
            owner,
            csrf,
            HttpMethod.Post,
            $"/api/organizations/{alpha}/workforce/members",
            new { givenName = "Grace", familyName = "Hopper" },
            HttpStatusCode.Created,
            "memberId");

        using (var engagement = await SendAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/organizations/{alpha}/workforce/members/{memberId}/engagements",
                   new
                   {
                       engagementType = "employee",
                       startDate = "2026-01-01",
                       jobTitleText = "Engineer",
                   },
                   csrf))
        {
            Assert.Equal(HttpStatusCode.Created, engagement.StatusCode);
        }

        using (var contact = await SendAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/organizations/{alpha}/workforce/members/{memberId}/contacts",
                   new { kind = "work_email", value = "ada@example.com", isPrimary = true },
                   csrf))
        {
            Assert.Equal(HttpStatusCode.Created, contact.StatusCode);
        }

        using (var link = await SendAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/organizations/{alpha}/workforce/members/{memberId}/link-user",
                   new { userId = "user_ada", expectedRowVersion = 1 },
                   csrf))
        {
            Assert.Equal(HttpStatusCode.OK, link.StatusCode);
            using var json = JsonDocument.Parse(await link.Content.ReadAsStringAsync());
            Assert.Equal("user_ada", json.RootElement.GetProperty("userId").GetString());
        }

        // A governance responsibility can be attached to a position.
        var responsibilityId = await CreateJsonAsync(
            owner,
            csrf,
            HttpMethod.Post,
            $"/api/organizations/{alpha}/responsibilities",
            new { code = "analysis", title = "Analysis", category = "technical" },
            HttpStatusCode.Created,
            "responsibilityId");
        using (var positionResponsibility = await SendAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/organizations/{alpha}/workforce/positions/{positionId}/responsibilities",
                   new { responsibilityId, effectiveFrom = "2026-01-01" },
                   csrf))
        {
            Assert.Equal(HttpStatusCode.Created, positionResponsibility.StatusCode);
        }

        // Primary headcount is enforced; concurrent assignment does not fill vacancy.
        var assignmentId = await CreateJsonAsync(
            owner,
            csrf,
            HttpMethod.Post,
            $"/api/organizations/{alpha}/workforce/positions/{positionId}/assignments",
            new
            {
                holderKind = "human",
                humanMemberId = memberId,
                assignmentType = "primary",
                startDate = "2026-01-01",
            },
            HttpStatusCode.Created,
            "assignmentId");
        using (var secondPrimary = await SendAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/organizations/{alpha}/workforce/positions/{positionId}/assignments",
                   new
                   {
                       holderKind = "human",
                       humanMemberId = otherMemberId,
                       assignmentType = "primary",
                       startDate = "2026-02-01",
                   },
                   csrf))
        {
            Assert.Equal(HttpStatusCode.Conflict, secondPrimary.StatusCode);
        }

        using (var concurrent = await SendAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/organizations/{alpha}/workforce/positions/{positionId}/assignments",
                   new
                   {
                       holderKind = "human",
                       humanMemberId = otherMemberId,
                       assignmentType = "concurrent",
                       startDate = "2026-01-01",
                   },
                   csrf))
        {
            Assert.Equal(HttpStatusCode.Created, concurrent.StatusCode);
        }

        using (var vacancy = JsonDocument.Parse(
                   await owner.GetStringAsync(
                       $"/api/organizations/{alpha}/workforce/positions/{positionId}/vacancy?asOf=2026-02-01")))
        {
            Assert.False(vacancy.RootElement.GetProperty("vacant").GetBoolean());
            Assert.Equal(1, vacancy.RootElement.GetProperty("coveringCount").GetInt32());
        }

        // Planned assignments do not fill a vacancy until activated, and can be cancelled.
        var plannedAssignmentId = await CreateJsonAsync(
            owner,
            csrf,
            HttpMethod.Post,
            $"/api/organizations/{alpha}/workforce/positions/{managerPositionId}/assignments",
            new
            {
                holderKind = "human",
                humanMemberId = memberId,
                assignmentType = "acting",
                startDate = "2026-01-01",
                status = "planned",
            },
            HttpStatusCode.Created,
            "assignmentId");
        using (var plannedVacancy = JsonDocument.Parse(
                   await owner.GetStringAsync(
                       $"/api/organizations/{alpha}/workforce/positions/{managerPositionId}/vacancy?asOf=2026-02-01")))
        {
            Assert.True(plannedVacancy.RootElement.GetProperty("vacant").GetBoolean());
            Assert.Equal(0, plannedVacancy.RootElement.GetProperty("coveringCount").GetInt32());
        }

        using (var activatePlanned = await SendAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/organizations/{alpha}/workforce/assignments/{plannedAssignmentId}/activate",
                   new { expectedRowVersion = 1, reason = "Start coverage" },
                   csrf))
        {
            Assert.Equal(HttpStatusCode.OK, activatePlanned.StatusCode);
            using var json = JsonDocument.Parse(await activatePlanned.Content.ReadAsStringAsync());
            Assert.Equal("active", json.RootElement.GetProperty("status").GetString());
        }

        using (var activatedVacancy = JsonDocument.Parse(
                   await owner.GetStringAsync(
                       $"/api/organizations/{alpha}/workforce/positions/{managerPositionId}/vacancy?asOf=2026-02-01")))
        {
            Assert.False(activatedVacancy.RootElement.GetProperty("vacant").GetBoolean());
            Assert.Equal(1, activatedVacancy.RootElement.GetProperty("coveringCount").GetInt32());
        }

        var plannedToCancelId = await CreateJsonAsync(
            owner,
            csrf,
            HttpMethod.Post,
            $"/api/organizations/{alpha}/workforce/positions/{managerPositionId}/assignments",
            new
            {
                holderKind = "human",
                humanMemberId = otherMemberId,
                assignmentType = "deputy",
                startDate = "2026-01-01",
                status = "planned",
            },
            HttpStatusCode.Created,
            "assignmentId");
        using (var cancelPlanned = await SendAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/organizations/{alpha}/workforce/assignments/{plannedToCancelId}/cancel",
                   new { expectedRowVersion = 1 },
                   csrf))
        {
            Assert.Equal(HttpStatusCode.OK, cancelPlanned.StatusCode);
            using var json = JsonDocument.Parse(await cancelPlanned.Content.ReadAsStringAsync());
            Assert.Equal("cancelled", json.RootElement.GetProperty("status").GetString());
        }

        // Position-derived reporting at a historical date.
        using (var beforeExplicit = JsonDocument.Parse(
                   await owner.GetStringAsync(
                       $"/api/organizations/{alpha}/workforce/reporting-lines/resolve"
                       + $"?reportsKind=human&humanMemberId={memberId}&asOf=2026-01-15")))
        {
            var resolution = beforeExplicit.RootElement.GetProperty("resolution");
            Assert.Equal("position", resolution.GetProperty("source").GetString());
            Assert.Equal(managerPositionId, resolution.GetProperty("managerPositionId").GetString());
        }

        using (var explicitLine = await SendAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/organizations/{alpha}/workforce/reporting-lines",
                   new
                   {
                       reportsKind = "human",
                       reportsHumanMemberId = memberId,
                       managerKind = "human",
                       managerHumanMemberId = otherMemberId,
                       relationshipType = "administrative",
                       effectiveFrom = "2026-02-01",
                   },
                   csrf))
        {
            Assert.Equal(HttpStatusCode.Created, explicitLine.StatusCode);
        }

        using (var overridden = JsonDocument.Parse(
                   await owner.GetStringAsync(
                       $"/api/organizations/{alpha}/workforce/reporting-lines/resolve"
                       + $"?reportsKind=human&humanMemberId={memberId}&asOf=2026-03-01")))
        {
            var resolution = overridden.RootElement.GetProperty("resolution");
            Assert.Equal("explicit", resolution.GetProperty("source").GetString());
            Assert.Equal(otherMemberId, resolution.GetProperty("managerHumanMemberId").GetString());
        }

        using (var ended = await SendAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/organizations/{alpha}/workforce/positions/{positionId}/assignments/{assignmentId}/end",
                   new { endDate = "2026-05-01", expectedRowVersion = 1 },
                   csrf))
        {
            Assert.Equal(HttpStatusCode.OK, ended.StatusCode);
            using var json = JsonDocument.Parse(await ended.Content.ReadAsStringAsync());
            Assert.Equal("ended", json.RootElement.GetProperty("status").GetString());
        }

        using (var vacancyAfter = JsonDocument.Parse(
                   await owner.GetStringAsync(
                       $"/api/organizations/{alpha}/workforce/positions/{positionId}/vacancy?asOf=2026-06-01")))
        {
            Assert.True(vacancyAfter.RootElement.GetProperty("vacant").GetBoolean());
        }

        using (var assignments = JsonDocument.Parse(
                   await owner.GetStringAsync(
                       $"/api/organizations/{alpha}/workforce/positions/{positionId}/assignments?includeEnded=true")))
        {
            var rows = assignments.RootElement.GetProperty("assignments").EnumerateArray().ToArray();
            Assert.Contains(rows, item => item.GetProperty("status").GetString() == "ended");
        }

        // Version preserves the old row and works as an as-of history.
        using (var versioned = await SendAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/organizations/{alpha}/workforce/positions/{positionId}/version",
                   new
                   {
                       newUnitId = alphaUnit,
                       newJobVersionId = jobVersionId,
                       effectiveFrom = "2026-07-01",
                       expectedRowVersion = 1,
                       reason = "Reorganization",
                   },
                   csrf))
        {
            Assert.Equal(HttpStatusCode.OK, versioned.StatusCode);
            using var json = JsonDocument.Parse(await versioned.Content.ReadAsStringAsync());
            Assert.Equal(positionId, json.RootElement.GetProperty("supersedesPositionId").GetString());
            Assert.Equal(1, json.RootElement.GetProperty("rowVersion").GetInt32());
        }

        using (var history = JsonDocument.Parse(
                   await owner.GetStringAsync(
                       $"/api/organizations/{alpha}/workforce/positions/{positionId}/history")))
        {
            Assert.Equal(2, history.RootElement.GetProperty("history").GetArrayLength());
        }

        using (var audit = JsonDocument.Parse(
                   await owner.GetStringAsync(
                       "/api/audit/events?eventType=workforce.position.created&limit=200")))
        {
            var items = audit.RootElement.GetProperty("items").EnumerateArray().ToArray();
            Assert.NotEmpty(items);
            Assert.All(
                items,
                item => Assert.Equal(
                    alpha,
                    item.GetProperty("metadata").GetProperty("organizationId").GetString()));
        }

        using (var audit = JsonDocument.Parse(
                   await owner.GetStringAsync(
                       "/api/audit/events?eventType=workforce.position_assignment.created&limit=200")))
        {
            Assert.NotEmpty(audit.RootElement.GetProperty("items").EnumerateArray());
        }
    }

    [Fact]
    public async Task Governance_api_lifecycle_assignments_authority_checks_and_audit()
    {
        using var temp = new ApiTempDirectory();
        await SetupOwnerAsync(temp.Path);
        await using var server = await StartNetworkAsync(temp.Path);
        using var owner = Client(server);
        var csrf = await LoginAsync(owner, "owner", "correct horse battery");

        var alpha = await CreateOrganizationAsync(owner, csrf, "Governance Alpha");
        await WaitForOrganizationProjectionAsync(temp.Path, alpha);
        var unitId = await CreateUnitAsync(owner, csrf, alpha, null, "Branch", "BR");

        var memberId = await CreateJsonAsync(
            owner,
            csrf,
            HttpMethod.Post,
            $"/api/organizations/{alpha}/workforce/members",
            new { givenName = "Dana", familyName = "Manager" },
            HttpStatusCode.Created,
            "memberId");
        var unassignedMemberId = await CreateJsonAsync(
            owner,
            csrf,
            HttpMethod.Post,
            $"/api/organizations/{alpha}/workforce/members",
            new { givenName = "Una", familyName = "Assigned" },
            HttpStatusCode.Created,
            "memberId");

        var definitionId = await CreateJsonAsync(
            owner,
            csrf,
            HttpMethod.Post,
            $"/api/organizations/{alpha}/workforce/agent-definitions",
            new
            {
                key = "approver",
                name = "Approver agent",
                purpose = "Evaluate approvals",
                definitionVersion = "1.0.0",
            },
            HttpStatusCode.Created,
            "definitionId");
        using (var publishDefinition = await SendAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/organizations/{alpha}/workforce/agent-definitions/{definitionId}/publish",
                   new { expectedRowVersion = 1 },
                   csrf))
        {
            Assert.Equal(HttpStatusCode.OK, publishDefinition.StatusCode);
        }

        var agentId = await CreateJsonAsync(
            owner,
            csrf,
            HttpMethod.Post,
            $"/api/organizations/{alpha}/workforce/agents",
            new { definitionId, displayName = "Agent Approver" },
            HttpStatusCode.Created,
            "agentId");
        var transitions = new[]
        {
            ($"/api/organizations/{alpha}/workforce/agents/{agentId}/activate", 1),
            ($"/api/organizations/{alpha}/workforce/agents/{agentId}/suspend", 2),
            ($"/api/organizations/{alpha}/workforce/agents/{agentId}/resume", 3),
        };
        foreach (var (path, expectedRowVersion) in transitions)
        {
            using var transition = await SendAsync(
                owner,
                HttpMethod.Post,
                path,
                new { expectedRowVersion, reason = "lifecycle test" },
                csrf);
            Assert.Equal(HttpStatusCode.OK, transition.StatusCode);
        }

        using (var capability = await SendAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/organizations/{alpha}/workforce/agents/{agentId}/capabilities",
                   new { capabilityCode = "finance.review" },
                   csrf))
        {
            Assert.Equal(HttpStatusCode.Created, capability.StatusCode);
        }

        using (var capabilities = JsonDocument.Parse(
                   await owner.GetStringAsync(
                       $"/api/organizations/{alpha}/workforce/agents/{agentId}/capabilities")))
        {
            Assert.Single(capabilities.RootElement.GetProperty("capabilities").EnumerateArray());
        }

        using (var removeCapability = await SendAsync(
                   owner,
                   HttpMethod.Delete,
                   $"/api/organizations/{alpha}/workforce/agents/{agentId}/capabilities/finance.review",
                   null,
                   csrf))
        {
            Assert.Equal(HttpStatusCode.NoContent, removeCapability.StatusCode);
        }

        using (var binding = await SendAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/organizations/{alpha}/workforce/agents/{agentId}/service-bindings",
                   new { serviceIdentityId = "svc_demo", bindingRole = "execution" },
                   csrf))
        {
            Assert.Equal(HttpStatusCode.Created, binding.StatusCode);
            using var json = JsonDocument.Parse(await binding.Content.ReadAsStringAsync());
            var bindingId = json.RootElement.GetProperty("bindingId").GetString()!;
            using var unbind = await SendAsync(
                owner,
                HttpMethod.Delete,
                $"/api/organizations/{alpha}/workforce/agents/{agentId}/service-bindings/{bindingId}",
                null,
                csrf);
            Assert.Equal(HttpStatusCode.OK, unbind.StatusCode);
        }

        using (var lifecycle = JsonDocument.Parse(
                   await owner.GetStringAsync(
                       $"/api/organizations/{alpha}/workforce/agents/{agentId}/lifecycle-events")))
        {
            Assert.True(
                lifecycle.RootElement.GetProperty("lifecycleEvents").GetArrayLength() >= 4);
        }

        var responsibilityId = await CreateJsonAsync(
            owner,
            csrf,
            HttpMethod.Post,
            $"/api/organizations/{alpha}/responsibilities",
            new
            {
                code = "fin.approve",
                title = "Approve finance",
                description = "Approve spending",
                category = "financial",
            },
            HttpStatusCode.Created,
            "responsibilityId");
        var roleId = await CreateJsonAsync(
            owner,
            csrf,
            HttpMethod.Post,
            $"/api/organizations/{alpha}/organizational-roles",
            new
            {
                code = "branch.manager",
                name = "Branch Manager",
                scopeKind = "organization",
            },
            HttpStatusCode.Created,
            "orgRoleId");
        var authorityId = await CreateJsonAsync(
            owner,
            csrf,
            HttpMethod.Post,
            $"/api/organizations/{alpha}/governance/authorities",
            new
            {
                authorityCode = "purchase.approve",
                title = "Purchase approval",
                actionScope = "purchase",
                requiresHuman = true,
            },
            HttpStatusCode.Created,
            "authorityId");
        var agentAuthorityId = await CreateJsonAsync(
            owner,
            csrf,
            HttpMethod.Post,
            $"/api/organizations/{alpha}/governance/authorities",
            new
            {
                authorityCode = "leave.approve",
                title = "Leave approval",
                actionScope = "leave",
                requiresHuman = false,
            },
            HttpStatusCode.Created,
            "authorityId");

        using (var replaceAuthorities = await SendAsync(
                   owner,
                   HttpMethod.Put,
                   $"/api/organizations/{alpha}/organizational-roles/{roleId}/authorities",
                   new
                   {
                       authorities = new object[]
                       {
                           new { authorityId, constraintJson = "{\"limit\":500}" },
                           new { authorityId = agentAuthorityId, constraintJson = (string?)null },
                       },
                   },
                   csrf))
        {
            Assert.Equal(HttpStatusCode.OK, replaceAuthorities.StatusCode);
            using var json = JsonDocument.Parse(await replaceAuthorities.Content.ReadAsStringAsync());
            Assert.Equal(2, json.RootElement.GetProperty("authorities").GetArrayLength());
        }

        using (var replaceResponsibilities = await SendAsync(
                   owner,
                   HttpMethod.Put,
                   $"/api/organizations/{alpha}/organizational-roles/{roleId}/responsibilities",
                   new { responsibilityIds = new[] { responsibilityId } },
                   csrf))
        {
            Assert.Equal(HttpStatusCode.OK, replaceResponsibilities.StatusCode);
        }

        var humanAssignmentId = await CreateJsonAsync(
            owner,
            csrf,
            HttpMethod.Post,
            $"/api/organizations/{alpha}/organizational-roles/assignments",
            new
            {
                orgRoleId = roleId,
                holderKind = "human",
                humanMemberId = memberId,
                scopeKind = "organization",
                effectiveFrom = "2026-01-01",
            },
            HttpStatusCode.Created,
            "assignmentId");
        using (var agentAssignment = await SendAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/organizations/{alpha}/organizational-roles/assignments",
                   new
                   {
                       orgRoleId = roleId,
                       holderKind = "agent",
                       agentId,
                       scopeKind = "organization",
                       effectiveFrom = "2026-01-01",
                   },
                   csrf))
        {
            Assert.Equal(HttpStatusCode.Created, agentAssignment.StatusCode);
        }

        using (var allowed = await SendAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/organizations/{alpha}/governance/authority-check",
                   new
                   {
                       actorKind = "human",
                       actorId = memberId,
                       authorityCode = "purchase.approve",
                       targetKind = "organization",
                       constraintsJson = "{\"amount\":250}",
                   },
                   csrf))
        {
            Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
            using var json = JsonDocument.Parse(await allowed.Content.ReadAsStringAsync());
            Assert.True(json.RootElement.GetProperty("allowed").GetBoolean());
            Assert.Equal(humanAssignmentId, json.RootElement.GetProperty("matchedAssignmentId").GetString());
            Assert.Equal("{\"limit\":500}", json.RootElement.GetProperty("constraintJson").GetString());
            Assert.Equal("{\"amount\":250}", json.RootElement.GetProperty("constraintsJson").GetString());
            Assert.NotEmpty(json.RootElement.GetProperty("decisionTrace").EnumerateArray());
        }

        // A member without a governance assignment is denied even in the organization.
        using (var unassigned = await SendAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/organizations/{alpha}/governance/authority-check",
                   new
                   {
                       actorKind = "human",
                       actorId = unassignedMemberId,
                       authorityCode = "purchase.approve",
                       targetKind = "organization",
                   },
                   csrf))
        {
            Assert.Equal(HttpStatusCode.OK, unassigned.StatusCode);
            using var json = JsonDocument.Parse(await unassigned.Content.ReadAsStringAsync());
            Assert.False(json.RootElement.GetProperty("allowed").GetBoolean());
            Assert.Equal("actor_not_assigned", json.RootElement.GetProperty("reasonCode").GetString());
        }

        // requires_human denies the explicitly assigned agent; a non-human authority allows it.
        using (var requiresHuman = await SendAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/organizations/{alpha}/governance/authority-check",
                   new
                   {
                       actorKind = "agent",
                       actorId = agentId,
                       authorityCode = "purchase.approve",
                       targetKind = "organization",
                   },
                   csrf))
        {
            Assert.Equal(HttpStatusCode.OK, requiresHuman.StatusCode);
            using var json = JsonDocument.Parse(await requiresHuman.Content.ReadAsStringAsync());
            Assert.False(json.RootElement.GetProperty("allowed").GetBoolean());
            Assert.Equal("requires_human", json.RootElement.GetProperty("reasonCode").GetString());
        }

        using (var agentAllowed = await SendAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/organizations/{alpha}/governance/authority-check",
                   new
                   {
                       actorKind = "agent",
                       actorId = agentId,
                       authorityCode = "leave.approve",
                       targetKind = "organization",
                   },
                   csrf))
        {
            Assert.Equal(HttpStatusCode.OK, agentAllowed.StatusCode);
            using var json = JsonDocument.Parse(await agentAllowed.Content.ReadAsStringAsync());
            Assert.True(json.RootElement.GetProperty("allowed").GetBoolean());
        }

        // Unit-scoped role does not grant organization authority.
        using (var unitRoleAssignment = await SendAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/organizations/{alpha}/organizational-roles",
                   new { code = "branch.lead", name = "Branch Lead", scopeKind = "unit" },
                   csrf))
        {
            Assert.Equal(HttpStatusCode.Created, unitRoleAssignment.StatusCode);
        }

        using (var endHuman = await SendAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/organizations/{alpha}/organizational-roles/assignments/{humanAssignmentId}/end",
                   new { effectiveTo = "2027-01-01", expectedRowVersion = 1 },
                   csrf))
        {
            Assert.Equal(HttpStatusCode.OK, endHuman.StatusCode);
            using var json = JsonDocument.Parse(await endHuman.Content.ReadAsStringAsync());
            Assert.Equal("ended", json.RootElement.GetProperty("status").GetString());
        }

        using (var afterEnd = await SendAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/organizations/{alpha}/governance/authority-check",
                   new
                   {
                       actorKind = "human",
                       actorId = memberId,
                       authorityCode = "purchase.approve",
                       targetKind = "organization",
                       asOfDate = "2027-01-01",
                   },
                   csrf))
        {
            Assert.Equal(HttpStatusCode.OK, afterEnd.StatusCode);
            using var json = JsonDocument.Parse(await afterEnd.Content.ReadAsStringAsync());
            Assert.False(json.RootElement.GetProperty("allowed").GetBoolean());
        }

        using (var audit = JsonDocument.Parse(
                   await owner.GetStringAsync(
                       "/api/audit/events?eventType=organization.role_assignment.created&limit=200")))
        {
            Assert.NotEmpty(audit.RootElement.GetProperty("items").EnumerateArray());
        }

        using (var audit = JsonDocument.Parse(
                   await owner.GetStringAsync(
                       "/api/audit/events?eventType=organization.governance.authority_checked&limit=200")))
        {
            var items = audit.RootElement.GetProperty("items").EnumerateArray().ToArray();
            Assert.NotEmpty(items);
            Assert.Contains(
                items,
                item => item.GetProperty("outcome").GetString() == "denied");
        }
    }

    [Fact]
    public async Task Audit_failure_rolls_back_workforce_and_governance_writes()
    {
        using var temp = new ApiTempDirectory();
        await SetupOwnerAsync(temp.Path);
        await using var server = await StartNetworkAsync(temp.Path);
        using var owner = Client(server);
        var csrf = await LoginAsync(owner, "owner", "correct horse battery");
        var alpha = await CreateOrganizationAsync(owner, csrf, "Rollback Alpha");
        await WaitForOrganizationProjectionAsync(temp.Path, alpha);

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
                CREATE TRIGGER fail_workforce_governance_audit BEFORE INSERT ON audit_events
                WHEN NEW.event_type LIKE 'workforce.%'
                   OR NEW.event_type LIKE 'organization.responsibility.%'
                BEGIN
                    SELECT RAISE(ABORT, 'workforce governance audit insert blocked');
                END;
                """;
            trigger.ExecuteNonQuery();
        }

        // Force the audit outbox fallback to fail too, so the mandatory write fails.
        Directory.CreateDirectory(Path.Combine(temp.Path, "audit-outbox.ndjson"));

        using (var failedMember = await SendAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/organizations/{alpha}/workforce/members",
                   new { givenName = "Rollback", familyName = "Member" },
                   csrf))
        {
            Assert.Equal(HttpStatusCode.ServiceUnavailable, failedMember.StatusCode);
        }

        using (var members = JsonDocument.Parse(
                   await owner.GetStringAsync(
                       $"/api/organizations/{alpha}/workforce/members")))
        {
            Assert.Empty(members.RootElement.GetProperty("members").EnumerateArray());
        }

        using (var failedResponsibility = await SendAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/organizations/{alpha}/responsibilities",
                   new { code = "rollback", title = "Rollback Role", category = "technical" },
                   csrf))
        {
            Assert.Equal(HttpStatusCode.ServiceUnavailable, failedResponsibility.StatusCode);
        }

        using (var responsibilities = JsonDocument.Parse(
                   await owner.GetStringAsync(
                       $"/api/organizations/{alpha}/responsibilities")))
        {
            Assert.Empty(
                responsibilities.RootElement.GetProperty("responsibilities").EnumerateArray());
        }
    }

    [Fact]
    public void New_routes_map_to_fail_closed_permissions_and_safe_openapi_schemas()
    {
        var routes = new (string Method, string Pattern, string Permission, bool HumanOnly)[]
        {
            ("GET", "/api/organizations/{organizationId}/workforce/positions",
                RbacPermissions.WorkforceRead, false),
            ("POST", "/api/organizations/{organizationId}/workforce/positions",
                RbacPermissions.WorkforceManage, true),
            ("POST", "/api/organizations/{organizationId}/workforce/positions/{positionId}/assignments",
                RbacPermissions.WorkforceManage, true),
            ("POST", "/api/organizations/{organizationId}/workforce/assignments/{assignmentId}/activate",
                RbacPermissions.WorkforceManage, true),
            ("POST", "/api/organizations/{organizationId}/workforce/assignments/{assignmentId}/cancel",
                RbacPermissions.WorkforceManage, true),
            ("GET", "/api/organizations/{organizationId}/workforce/reporting-lines/resolve",
                RbacPermissions.WorkforceRead, false),
            ("POST", "/api/organizations/{organizationId}/workforce/reporting-lines",
                RbacPermissions.WorkforceManage, true),
            ("GET", "/api/organizations/{organizationId}/organizational-roles",
                RbacPermissions.OrganizationStructureRead, false),
            ("POST", "/api/organizations/{organizationId}/organizational-roles",
                RbacPermissions.GovernanceManage, true),
            ("POST", "/api/organizations/{organizationId}/organizational-roles/assignments",
                RbacPermissions.GovernanceManage, true),
            ("GET", "/api/organizations/{organizationId}/responsibilities",
                RbacPermissions.OrganizationStructureRead, false),
            ("POST", "/api/organizations/{organizationId}/responsibilities",
                RbacPermissions.GovernanceManage, true),
            ("POST", "/api/organizations/{organizationId}/governance/authorities",
                RbacPermissions.GovernanceManage, true),
            ("POST", "/api/organizations/{organizationId}/governance/authority-check",
                RbacPermissions.GovernanceManage, true),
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

        using var document = JsonDocument.Parse(
            File.ReadAllText(Path.Combine(RepositoryRoot(), "openapi.app.json")));
        var paths = document.RootElement.GetProperty("paths");
        var expectedPaths = new[]
        {
            "/api/organizations/{organizationId}/workforce/members",
            "/api/organizations/{organizationId}/workforce/agents",
            "/api/organizations/{organizationId}/workforce/positions",
            "/api/organizations/{organizationId}/workforce/positions/{positionId}/assignments",
            "/api/organizations/{organizationId}/workforce/assignments/{assignmentId}/activate",
            "/api/organizations/{organizationId}/workforce/assignments/{assignmentId}/cancel",
            "/api/organizations/{organizationId}/workforce/reporting-lines/resolve",
            "/api/organizations/{organizationId}/organizational-roles",
            "/api/organizations/{organizationId}/organizational-roles/assignments",
            "/api/organizations/{organizationId}/responsibilities",
            "/api/organizations/{organizationId}/responsibility-assignments",
            "/api/organizations/{organizationId}/governance/authorities",
            "/api/organizations/{organizationId}/governance/authority-check",
        };
        foreach (var expected in expectedPaths)
        {
            Assert.True(paths.TryGetProperty(expected, out _), expected);
        }

        var schemas = document.RootElement.GetProperty("components").GetProperty("schemas");
        foreach (var name in new[]
                 {
                     "WorkforceMember", "WorkforceAgent", "WorkforcePosition",
                     "WorkforcePositionAssignment", "WorkforceReportingResolution",
                     "OrganizationalRole", "OrganizationalRoleAssignment",
                     "ResponsibilityDefinition", "ResponsibilityAssignment",
                     "ApprovalAuthority", "GovernanceAuthorityDecision",
                 })
        {
            var properties = schemas.GetProperty(name).GetProperty("properties");
            foreach (var property in properties.EnumerateObject())
            {
                Assert.DoesNotContain("password", property.Name, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("secret", property.Name, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("token", property.Name, StringComparison.OrdinalIgnoreCase);
            }
        }
    }

    [Fact]
    public async Task New_manage_routes_deny_agent_and_service_principals()
    {
        using var database = new SqliteTestDatabase("storyforge-workforce-governance-rbac-api");
        var store = new SecurityStore(Path.Combine(database.DataDirectory, "app.db"));
        var projects = new ProjectStore(Path.Combine(database.DataDirectory, "runs.db"));
        var rbac = new RbacService(store, projects);

        var serviceToken = "sf_svc_" + Guid.NewGuid().ToString("N");
        var service = store.CreateServiceIdentity(
            OrganizationIds.LocalOrganization,
            "governance-service",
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
            "governance-agent",
            null,
            "Agent instructions",
            [RbacRoles.Administrator],
            UserIds.LocalOwner,
            "tok_" + Guid.NewGuid().ToString("N"),
            "governance-agent token",
            agentToken[..11],
            PasswordHash.Hash(agentToken),
            AgentTokenRules.FixedScopes,
            DateTimeOffset.UtcNow.AddDays(1));
        var serviceIdentity = new AuthIdentity(
            "governance-service",
            ["read", "admin"],
            "service-token",
            null,
            null,
            UserIds.LocalOwner,
            "governance-service",
            RbacPrincipal.ServiceType,
            service.ServiceIdentityId,
            UserIds.LocalOwner);
        var agentIdentity = new AuthIdentity(
            "governance-agent",
            ["read", "agent", "admin"],
            "service-token",
            null,
            null,
            UserIds.LocalOwner,
            "governance-agent",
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
            "/api/organizations/{organizationId}/organizational-roles",
            () => Results.Ok(new { ok = true }));
        app.MapPost(
            "/api/organizations/{organizationId}/workforce/positions",
            () => Results.Ok(new { ok = true }));
        app.MapPost(
            "/api/organizations/{organizationId}/templates",
            () => Results.Ok(new { ok = true }));
        await app.StartAsync();

        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        foreach (var path in new[]
                 {
                     $"/api/organizations/{OrganizationIds.LocalOrganization}/organizational-roles",
                     $"/api/organizations/{OrganizationIds.LocalOrganization}/workforce/positions",
                     $"/api/organizations/{OrganizationIds.LocalOrganization}/templates",
                 })
        {
            foreach (var (principal, expected) in new[]
                     {
                         ("service", HttpStatusCode.Forbidden),
                         ("agent", HttpStatusCode.Forbidden),
                         ("owner", HttpStatusCode.OK),
                     })
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, path);
                request.Headers.Add("X-Test-Principal", principal);
                using var response = await client.SendAsync(request);
                Assert.Equal(expected, response.StatusCode);
            }
        }
    }

    private static async Task<string> CreateUnitAsync(
        HttpClient owner,
        string csrf,
        string organizationId,
        string? parentUnitId,
        string name,
        string code)
    {
        using var response = await SendAsync(
            owner,
            HttpMethod.Post,
            $"/api/organizations/{organizationId}/units",
            new
            {
                parentUnitId,
                unitType = parentUnitId is null ? "division" : "department",
                name,
                code,
                effectiveFrom = "2026-01-01",
            },
            csrf);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return json.RootElement.GetProperty("unitId").GetString()!;
    }

    private static async Task<string> CreateJsonAsync(
        HttpClient client,
        string csrf,
        HttpMethod method,
        string path,
        object body,
        HttpStatusCode expected,
        string propertyName)
    {
        using var response = await SendAsync(client, method, path, body, csrf);
        var payload = await response.Content.ReadAsStringAsync();
        Assert.True(
            response.StatusCode == expected,
            $"{method} {path}: expected {(int)expected}, got {(int)response.StatusCode}: {payload}");
        using var json = JsonDocument.Parse(payload);
        return json.RootElement.GetProperty(propertyName).GetString()!;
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

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null
               && !File.Exists(Path.Combine(directory.FullName, "openapi.app.json")))
        {
            directory = directory.Parent;
        }

        Assert.NotNull(directory);
        return directory!.FullName;
    }

    private sealed class ApiTempDirectory : IDisposable
    {
        public ApiTempDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "storyforge-workforce-governance-api-" + Guid.NewGuid().ToString("N"));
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
