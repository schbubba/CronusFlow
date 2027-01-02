using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using CronusFlow.App.Security;
using CronusFlow.App.Web;
using CronusFlow.App.Web.Operations;
using CronusFlow.Conductor.Workflows;
using CronusFlow.Conductor.Workflows.Runs;
using CronusFlow.Core.Organizations;
using CronusFlow.Core.Users;
using CronusFlow.Core.Workflows;
using CronusFlow.Operations;

namespace CronusFlow.Tests;

public sealed partial class OperationsRunOutboxTests
{
    [Fact]
    public async Task Network_professional_services_pilot_completes_with_linked_run_and_artifact_evidence()
    {
        using var data = new TempDirectory();
        await SetupOwnerAsync(data.Path);
        var runtime = new FakeRuntimeHandler();
        await using var server = await StartNetworkAsync(data.Path, runtime);
        using var owner = Client(server);
        var (_, csrf) = await LoginAsync(owner, "owner", "correct horse battery");

        string ownerId;
        using (var me = await owner.GetAsync("/api/auth/me"))
        {
            Assert.Equal(HttpStatusCode.OK, me.StatusCode);
            using var body = JsonDocument.Parse(await me.Content.ReadAsStringAsync());
            ownerId = body.RootElement.GetProperty("userId").GetString()!;
        }

        var projectId = await CreateProjectAsync(owner, csrf, "Pilot project");
        using (var import = await SendNetworkAsync(
                   owner,
                   HttpMethod.Post,
                   "/api/operations/definition-samples/import",
                   new { sampleKey = "professional-services", version = "v1" },
                   csrf,
                   "pilot-import"))
        {
            Assert.Equal(HttpStatusCode.OK, import.StatusCode);
        }

        string partyId;
        using (var party = await SendNetworkAsync(
                   owner,
                   HttpMethod.Post,
                   "/api/operations/parties",
                   new
                   {
                       displayName = "Acme Client",
                       kind = "organization",
                       contactReference = "client@example.test",
                   },
                   csrf,
                   "pilot-party"))
        {
            Assert.Equal(HttpStatusCode.Created, party.StatusCode);
            using var body = JsonDocument.Parse(await party.Content.ReadAsStringAsync());
            partyId = body.RootElement.GetProperty("partyId").GetString()!;
        }

        string operationId;
        using (var operation = await SendNetworkAsync(
                   owner,
                   HttpMethod.Post,
                   "/api/operations",
                   new
                   {
                       operationTypeKey = "engagement",
                       title = "Acme engagement",
                       partyId,
                       fields = new
                       {
                           engagement_summary = "Advisory intake for Acme",
                           service_line = "advisory",
                       },
                   },
                   csrf,
                   "pilot-operation"))
        {
            Assert.Equal(HttpStatusCode.Created, operation.StatusCode);
            using var body = JsonDocument.Parse(await operation.Content.ReadAsStringAsync());
            operationId = body.RootElement.GetProperty("operationId").GetString()!;
        }

        async Task<string> CreateRecordAsync(
            string key,
            string recordTypeKey,
            object data,
            object[] relations)
        {
            using var response = await SendNetworkAsync(
                owner,
                HttpMethod.Post,
                $"/api/operations/{operationId}/records",
                new { recordTypeKey, data, relations },
                csrf,
                key);
            var text = await response.Content.ReadAsStringAsync();
            Assert.True(response.StatusCode == HttpStatusCode.Created, text);
            using var body = JsonDocument.Parse(text);
            return body.RootElement.GetProperty("recordId").GetString()!;
        }

        await CreateRecordAsync(
            "pilot-client-record",
            "client",
            new { legal_name = "Acme Client" },
            [new { relation = "primary_party", targetType = "party", targetId = partyId }]);
        var engagementRecordId = await CreateRecordAsync(
            "pilot-engagement-record",
            "engagement",
            new { engagement_name = "Acme engagement" },
            [new { relation = "client", targetType = "party", targetId = partyId }]);
        var intakeRecordId = await CreateRecordAsync(
            "pilot-intake-record",
            "engagement_intake",
            new
            {
                client_name = "Acme Client",
                urgency = "high",
                intake_summary = "Advisory scope confirmed during intake call.",
            },
            [
                new { relation = "client", targetType = "party", targetId = partyId },
                new
                {
                    relation = "engagement",
                    targetType = "record",
                    targetId = engagementRecordId,
                    targetTypeKey = "engagement",
                },
            ]);
        _ = intakeRecordId;
        await CreateRecordAsync(
            "pilot-sow-record",
            "statement_of_work",
            new
            {
                title = "Acme advisory statement of work",
                scope = "Advisory review and recommendations.",
                fee_amount = 25000,
                currency = "USD",
            },
            [
                new { relation = "client", targetType = "party", targetId = partyId },
                new
                {
                    relation = "engagement",
                    targetType = "record",
                    targetId = engagementRecordId,
                    targetTypeKey = "engagement",
                },
            ]);

        using (var team = await SendNetworkAsync(
                   owner,
                   HttpMethod.Post,
                   "/api/operations/teams",
                   new { name = "Consulting team", memberUserIds = new[] { ownerId } },
                   csrf,
                   "pilot-team"))
        {
            Assert.Equal(HttpStatusCode.Created, team.StatusCode);
        }

        string queueId;
        using (var queue = await SendNetworkAsync(
                   owner,
                   HttpMethod.Post,
                   "/api/operations/queues",
                   new { name = "Intake queue", memberUserIds = new[] { ownerId } },
                   csrf,
                   "pilot-queue"))
        {
            Assert.Equal(HttpStatusCode.Created, queue.StatusCode);
            using var body = JsonDocument.Parse(await queue.Content.ReadAsStringAsync());
            queueId = body.RootElement.GetProperty("queueId").GetString()!;
        }

        string workItemId;
        using (var workItem = await SendNetworkAsync(
                   owner,
                   HttpMethod.Post,
                   "/api/operations/work-items",
                   new
                   {
                       title = "Draft statement of work",
                       kind = "task",
                       operationId,
                       queueId,
                       completionCriteria = new[]
                       {
                           WorkItemCompletionCriteriaKinds.DecisionRecorded,
                           WorkItemCompletionCriteriaKinds.LinkedRunSucceeded,
                           WorkItemCompletionCriteriaKinds.ArtifactEvidence,
                       },
                   },
                   csrf,
                   "pilot-work-item"))
        {
            Assert.Equal(HttpStatusCode.Created, workItem.StatusCode);
            using var body = JsonDocument.Parse(await workItem.Content.ReadAsStringAsync());
            workItemId = body.RootElement.GetProperty("workItemId").GetString()!;
            Assert.False(body.RootElement.GetProperty("readyForCompletion").GetBoolean());
            Assert.Equal(3, body.RootElement.GetProperty("completionBlockers").GetArrayLength());
        }

        using (var assign = await SendNetworkAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/operations/work-items/{workItemId}/assign",
                   new { assigneeType = "person", assigneeId = ownerId },
                   csrf,
                   "pilot-assign"))
        {
            Assert.Equal(HttpStatusCode.OK, assign.StatusCode);
        }

        using (var progress = await SendNetworkAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/operations/work-items/{workItemId}/transition",
                   new { status = WorkItemStates.InProgress },
                   csrf,
                   "pilot-progress"))
        {
            Assert.Equal(HttpStatusCode.OK, progress.StatusCode);
        }

        string decisionId;
        using (var requestDecision = await SendNetworkAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/operations/work-items/{workItemId}/decision",
                   new { prompt = "Approve statement-of-work intake?" },
                   csrf,
                   "pilot-decision-open"))
        {
            var text = await requestDecision.Content.ReadAsStringAsync();
            Assert.True(requestDecision.StatusCode == HttpStatusCode.Created, text);
            using var body = JsonDocument.Parse(text);
            decisionId = body.RootElement.GetProperty("decision").GetProperty("decisionId").GetString()!;
        }

        using (var recordDecision = await SendNetworkAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/operations/work-items/{workItemId}/decision",
                   new
                   {
                       decisionId,
                       outcome = DecisionOutcomes.Approved,
                       note = "Intake scope approved.",
                   },
                   csrf,
                   "pilot-decision-record"))
        {
            var text = await recordDecision.Content.ReadAsStringAsync();
            Assert.True(recordDecision.StatusCode == HttpStatusCode.OK, text);
            using var body = JsonDocument.Parse(text);
            Assert.Equal(
                WorkItemStates.InProgress,
                body.RootElement.GetProperty("workItem").GetProperty("status").GetString());
        }

        var runInputs = new
        {
            intake = new
            {
                clientName = "Acme Client",
                engagementTitle = "Acme engagement",
                serviceLine = "advisory",
                requestedServices = new[] { "advisory" },
                urgency = "high",
                intakeSummary = "Advisory scope confirmed during intake call.",
                budgetAmount = 25000,
            },
        };
        using (var runRequest = await SendNetworkAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/operations/work-items/{workItemId}/runs",
                   new
                   {
                       workflowId = "statement-of-work",
                       version = "1.0.0",
                       projectId,
                       inputs = runInputs,
                       requestKey = "pilot-statement-of-work",
                   },
                   csrf,
                   "pilot-run"))
        {
            var text = await runRequest.Content.ReadAsStringAsync();
            Assert.True(runRequest.StatusCode == HttpStatusCode.Accepted, text);
        }

        using (var duplicateRun = await SendNetworkAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/operations/work-items/{workItemId}/runs",
                   new
                   {
                       workflowId = "statement-of-work",
                       version = "1.0.0",
                       projectId,
                       inputs = runInputs,
                       requestKey = "pilot-statement-of-work",
                   },
                   csrf,
                   "pilot-run-duplicate"))
        {
            Assert.Equal(HttpStatusCode.Accepted, duplicateRun.StatusCode);
            using var body = JsonDocument.Parse(await duplicateRun.Content.ReadAsStringAsync());
            Assert.True(body.RootElement.GetProperty("reused").GetBoolean());
        }

        var successful = await WaitForRunStateAsync(
            owner,
            $"/api/operations/work-items/{workItemId}/runs",
            "pilot-statement-of-work",
            WorkflowRunStatuses.Succeeded);
        Assert.Equal(1, successful.RequestCount);
        var runId = successful.RunId!;

        var beforeEvidence = await GetJsonAsync(owner, $"/api/operations/work-items/{workItemId}");
        Assert.False(beforeEvidence.GetProperty("readyForCompletion").GetBoolean());
        Assert.Contains(
            beforeEvidence.GetProperty("completionBlockers").EnumerateArray()
                .Select(item => item.GetString()!),
            blocker => blocker.Contains("artifact reference", StringComparison.Ordinal));
        using (var refused = await SendNetworkAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/operations/work-items/{workItemId}/complete",
                   new { },
                   csrf,
                   "pilot-complete-too-early"))
        {
            Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
            Assert.Contains(
                "artifact reference",
                await refused.Content.ReadAsStringAsync(),
                StringComparison.OrdinalIgnoreCase);
        }

        string artifactId;
        int artifactVersion;
        using (var artifacts = await owner.GetAsync($"/api/projects/{projectId}/artifacts"))
        {
            Assert.Equal(HttpStatusCode.OK, artifacts.StatusCode);
            using var body = JsonDocument.Parse(await artifacts.Content.ReadAsStringAsync());
            var family = body.RootElement.GetProperty("families").EnumerateArray()
                .First(item => item.GetProperty("artifactId").GetString()!
                    .StartsWith("statement-of-work", StringComparison.Ordinal));
            artifactId = family.GetProperty("artifactId").GetString()!;
            artifactVersion = family.GetProperty("versions")[0].GetProperty("version").GetInt32();
        }

        using (var linkArtifact = await SendNetworkAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/operations/work-items/{workItemId}/links",
                   new
                   {
                       relation = "evidence",
                       targetType = "artifact",
                       targetId = artifactId,
                       targetVersion = artifactVersion,
                   },
                   csrf,
                   "pilot-artifact-link"))
        {
            var text = await linkArtifact.Content.ReadAsStringAsync();
            Assert.True(linkArtifact.StatusCode == HttpStatusCode.Created, text);
        }

        using (var evidence = await owner.GetAsync(
                   $"/api/operations/work-items/{workItemId}/evidence"))
        {
            Assert.Equal(HttpStatusCode.OK, evidence.StatusCode);
            using var body = JsonDocument.Parse(await evidence.Content.ReadAsStringAsync());
            var item = Assert.Single(body.RootElement.GetProperty("items").EnumerateArray());
            Assert.Equal("available", item.GetProperty("status").GetString());
            Assert.Equal(artifactId, item.GetProperty("artifactId").GetString());
            Assert.Equal(artifactVersion, item.GetProperty("version").GetInt32());
            Assert.Equal(projectId, item.GetProperty("projectId").GetString());
            Assert.Equal(runId, item.GetProperty("runId").GetString());
            Assert.Equal("draft", item.GetProperty("stepId").GetString());
            Assert.NotNull(item.GetProperty("contentUrl").GetString());
        }

        using (var operationEvidence = await owner.GetAsync(
                   $"/api/operations/{operationId}/evidence"))
        {
            Assert.Equal(HttpStatusCode.OK, operationEvidence.StatusCode);
            using var body = JsonDocument.Parse(await operationEvidence.Content.ReadAsStringAsync());
            Assert.Equal(1, body.RootElement.GetProperty("items").GetArrayLength());
        }

        var ready = await GetJsonAsync(owner, $"/api/operations/work-items/{workItemId}");
        Assert.True(ready.GetProperty("readyForCompletion").GetBoolean());
        using (var complete = await SendNetworkAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/operations/work-items/{workItemId}/complete",
                   new { },
                   csrf,
                   "pilot-complete"))
        {
            var text = await complete.Content.ReadAsStringAsync();
            Assert.True(complete.StatusCode == HttpStatusCode.OK, text);
            using var body = JsonDocument.Parse(text);
            Assert.Equal(
                WorkItemStates.Done,
                body.RootElement.GetProperty("status").GetString());
        }

        var timelineBody = await GetJsonAsync(
            owner,
            $"/api/operations/work-items/{workItemId}/timeline");
        var timeline = timelineBody.GetProperty("items").EnumerateArray().ToArray();
        Assert.Contains(timeline, entry => entry.GetProperty("eventType").GetString() == "decision.recorded");
        Assert.Contains(timeline, entry => entry.GetProperty("eventType").GetString() == "run.succeeded");
        Assert.Contains(timeline, entry => entry.GetProperty("eventType").GetString() == "operation.link.created"
            && entry.GetProperty("metadata").GetProperty("targetType").GetString() == "artifact");
        Assert.Contains(timeline, entry => entry.GetProperty("eventType").GetString() == "work_item.completed"
            && entry.GetProperty("metadata").GetProperty("linkedRunIds").GetArrayLength() == 1);
        var runEntry = timeline.First(entry => entry.GetProperty("eventType").GetString() == "run.succeeded");
        Assert.Equal("pilot-statement-of-work", runEntry.GetProperty("correlationId").GetString());
        using (var operationTimeline = await owner.GetAsync(
                   $"/api/operations/{operationId}/timeline?limit=200"))
        {
            Assert.Equal(HttpStatusCode.OK, operationTimeline.StatusCode);
            using var body = JsonDocument.Parse(await operationTimeline.Content.ReadAsStringAsync());
            Assert.Contains(
                body.RootElement.GetProperty("items").EnumerateArray(),
                entry => entry.GetProperty("eventType").GetString() == "run.succeeded"
                    && entry.GetProperty("links").EnumerateArray().Any(link =>
                        link.GetProperty("type").GetString() == "run"
                        && link.GetProperty("id").GetString() == runId));
        }

        var audit = await WaitForAuditEventAsync(owner, "work_item.completed");
        Assert.Contains(
            audit,
            item => item.GetProperty("target").GetProperty("id").GetString() == workItemId
                && item.GetProperty("metadata").GetProperty("criteriaKinds")
                    .EnumerateArray().Any(value => value.GetString() == "artifact_evidence"));

        // Cross-organization artifact evidence never resolves or leaks project,
        // run or content metadata, and the API refuses the cross-org link.
        string orgA;
        using (var active = await owner.GetAsync("/api/organizations/active"))
        {
            using var body = JsonDocument.Parse(await active.Content.ReadAsStringAsync());
            orgA = body.RootElement.GetProperty("organizationId").GetString()!;
        }

        string orgB;
        using (var createdOrg = await SendNetworkAsync(
                   owner,
                   HttpMethod.Post,
                   "/api/organizations",
                   new { name = "Pilot other organization" },
                   csrf))
        {
            Assert.Equal(HttpStatusCode.Created, createdOrg.StatusCode);
            using var body = JsonDocument.Parse(await createdOrg.Content.ReadAsStringAsync());
            orgB = body.RootElement.GetProperty("organizationId").GetString()!;
        }

        using (var switchOrg = await SendNetworkAsync(
                   owner,
                   HttpMethod.Put,
                   "/api/organizations/active",
                   new { organizationId = orgB },
                   csrf))
        {
            Assert.Equal(HttpStatusCode.OK, switchOrg.StatusCode);
        }

        using (var importB = await SendNetworkAsync(
                   owner,
                   HttpMethod.Post,
                   "/api/operations/definition-samples/import",
                   new { sampleKey = "professional-services", version = "v1" },
                   csrf,
                   "pilot-import-b"))
        {
            Assert.Equal(HttpStatusCode.OK, importB.StatusCode);
        }

        string operationB;
        using (var createB = await SendNetworkAsync(
                   owner,
                   HttpMethod.Post,
                   "/api/operations",
                   new
                   {
                       operationTypeKey = "engagement",
                       title = "Other organization engagement",
                       fields = new
                       {
                           engagement_summary = "Only B",
                           service_line = "advisory",
                       },
                   },
                   csrf,
                   "pilot-op-b"))
        {
            Assert.Equal(HttpStatusCode.Created, createB.StatusCode);
            using var body = JsonDocument.Parse(await createB.Content.ReadAsStringAsync());
            operationB = body.RootElement.GetProperty("operationId").GetString()!;
        }

        string workItemB;
        using (var createWorkB = await SendNetworkAsync(
                   owner,
                   HttpMethod.Post,
                   "/api/operations/work-items",
                   new { title = "Other organization work", kind = "task", operationId = operationB },
                   csrf,
                   "pilot-work-b"))
        {
            Assert.Equal(HttpStatusCode.Created, createWorkB.StatusCode);
            using var body = JsonDocument.Parse(await createWorkB.Content.ReadAsStringAsync());
            workItemB = body.RootElement.GetProperty("workItemId").GetString()!;
        }

        using (var deniedLink = await SendNetworkAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/operations/work-items/{workItemB}/links",
                   new
                   {
                       relation = "evidence",
                       targetType = "artifact",
                       targetId = artifactId,
                       targetVersion = artifactVersion,
                   },
                   csrf,
                   "pilot-cross-org-link"))
        {
            Assert.Equal(HttpStatusCode.NotFound, deniedLink.StatusCode);
        }

        var directOperations = new OperationsStore(Path.Combine(data.Path, "operations.db"));
        directOperations.CreateWorkItemLink(
            orgB,
            workItemB,
            "evidence",
            "artifact",
            artifactId,
            ownerId,
            new OperationsActor("human", ownerId),
            DateTimeOffset.UtcNow,
            artifactVersion);
        using (var hiddenEvidence = await owner.GetAsync(
                   $"/api/operations/work-items/{workItemB}/evidence"))
        {
            Assert.Equal(HttpStatusCode.OK, hiddenEvidence.StatusCode);
            using var body = JsonDocument.Parse(await hiddenEvidence.Content.ReadAsStringAsync());
            var item = Assert.Single(body.RootElement.GetProperty("items").EnumerateArray());
            Assert.Equal("unavailable", item.GetProperty("status").GetString());
            Assert.Equal(JsonValueKind.Null, item.GetProperty("projectId").ValueKind);
            Assert.Equal(JsonValueKind.Null, item.GetProperty("runId").ValueKind);
            Assert.Equal(JsonValueKind.Null, item.GetProperty("contentUrl").ValueKind);
        }

        using (var hiddenInA = await owner.GetAsync("/api/operations/work-items"))
        {
            Assert.Equal(HttpStatusCode.OK, hiddenInA.StatusCode);
            using var body = JsonDocument.Parse(await hiddenInA.Content.ReadAsStringAsync());
            Assert.DoesNotContain(
                body.RootElement.GetProperty("items").EnumerateArray(),
                item => item.GetProperty("workItemId").GetString() == workItemId);
        }

        using (var switchBack = await SendNetworkAsync(
                   owner,
                   HttpMethod.Put,
                   "/api/organizations/active",
                   new { organizationId = orgA },
                   csrf))
        {
            Assert.Equal(HttpStatusCode.OK, switchBack.StatusCode);
        }

        using (var crossOrgRead = await owner.GetAsync(
                   $"/api/operations/work-items/{workItemB}/evidence"))
        {
            Assert.Equal(HttpStatusCode.NotFound, crossOrgRead.StatusCode);
        }
    }
}
