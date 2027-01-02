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
    public async Task Network_restart_recovers_outbox_requests_and_missed_run_events_with_complete_timelines()
    {
        using var data = new TempDirectory();
        await SetupOwnerAsync(data.Path);
        var runtime = new FakeRuntimeHandler();
        string projectId;
        await using (var first = await StartNetworkAsync(data.Path, runtime))
        {
            using var owner = Client(first);
            var (_, csrf) = await LoginAsync(owner, "owner", "correct horse battery");
            projectId = await CreateProjectAsync(owner, csrf, "Restart project");
        }

        const string organizationId = OrganizationIds.LocalOrganization;
        const string actorId = UserIds.LocalOwner;
        var now = DateTimeOffset.UtcNow;
        var operations = new OperationsStore(Path.Combine(data.Path, "operations.db"));
        var (operation, workItem) = CreateOperationAndWorkItem(
            operations,
            organizationId,
            now);
        var loader = new WorkflowPackageLoader(WorkflowStepTypeCatalog.Platform);
        var package = loader.Load(RepositoryPath("workflows/example-story")).Package!;
        var runs = new WorkflowRunStore(Path.Combine(data.Path, "runs.db"));

        // An in-flight dispatch: the crashed host claimed the request and created
        // the run, but stopped before it recorded the dispatch link.
        var inFlightInput = new OutboxRunRequestInput(
            projectId,
            "example-story",
            "1.0.0",
            "{\"request\":{\"title\":\"In flight\",\"premise\":\"Recovered existing run.\"}}",
            null,
            null,
            null,
            "restart-inflight-1",
            "human",
            actorId,
            "owner",
            actorId,
            null,
            null,
            ["read", "run"]);
        var inFlight = operations.CreateWorkItemRunRequest(
            organizationId,
            workItem.WorkItemId,
            inFlightInput,
            Owner,
            now);
        Assert.NotNull(inFlight);
        var claimed = Assert.Single(operations.ClaimDueOutboxRequests(
            "crashed-host",
            now.AddSeconds(1),
            now));
        Assert.Equal(inFlight!.Request.OutboxId, claimed.OutboxId);
        runs.CreateRuns(
        [
            new WorkflowRunSeed(
                "run_restart_inflight",
                package,
                "{}",
                null,
                null,
                projectId,
                null,
                null,
                null,
                OrganizationId: organizationId,
                RequestKey: "restart-inflight-1"),
        ]);
        runs.Transition(
            "run_restart_inflight",
            WorkflowRunStatuses.Running,
            null,
            "run.started",
            new { status = WorkflowRunStatuses.Running });
        runs.Transition(
            "run_restart_inflight",
            WorkflowRunStatuses.WaitingForApproval,
            null,
            "run.waiting_for_approval",
            new { stepId = "approve" });
        runs.Transition(
            "run_restart_inflight",
            WorkflowRunStatuses.Failed,
            "runtime failed",
            "run.failed",
            new { diagnostics = new[] { "runtime failed" }, invalidInput = false });

        // A pending request that was never dispatched before the restart.
        var pendingInput = new OutboxRunRequestInput(
            projectId,
            "example-story",
            "1.0.0",
            "{\"request\":{\"title\":\"Pending\",\"premise\":\"Recovered after restart.\"}}",
            null,
            null,
            null,
            "restart-pending-1",
            "human",
            actorId,
            "owner",
            actorId,
            null,
            null,
            ["read", "run"]);
        var pending = operations.CreateWorkItemRunRequest(
            organizationId,
            workItem.WorkItemId,
            pendingInput,
            Owner,
            now);
        Assert.NotNull(pending);

        // A linked run whose transitions committed while the host was down.
        runs.CreateRuns(
        [
            new WorkflowRunSeed(
                "run_restart_missed",
                package,
                "{}",
                null,
                null,
                projectId,
                null,
                null,
                null,
                OrganizationId: organizationId,
                RequestKey: "missed-run-key"),
        ]);
        Assert.NotNull(operations.CreateOperationLink(
            organizationId,
            operation.OperationId,
            "assigned_run",
            "run",
            "run_restart_missed",
            actorId,
            Owner,
            now));
        Assert.NotNull(operations.CreateWorkItemLink(
            organizationId,
            workItem.WorkItemId,
            "assigned_run",
            "run",
            "run_restart_missed",
            actorId,
            Owner,
            now));
        runs.Transition(
            "run_restart_missed",
            WorkflowRunStatuses.Running,
            null,
            "run.started",
            new { status = WorkflowRunStatuses.Running });
        runs.Transition(
            "run_restart_missed",
            WorkflowRunStatuses.WaitingForApproval,
            null,
            "run.waiting_for_approval",
            new { stepId = "approve" });
        runs.Transition(
            "run_restart_missed",
            WorkflowRunStatuses.Failed,
            "runtime failed",
            "run.failed",
            new { diagnostics = new[] { "runtime failed" }, invalidInput = false });

        // A fresh host instance must recover both outbox requests, keep one run
        // per request key, and catch up every missed run transition.
        await using var restarted = await StartNetworkAsync(data.Path, runtime);
        using var restartedOwner = Client(restarted);
        await LoginAsync(restartedOwner, "owner", "correct horse battery");
        var workItemRunsPath = $"/api/operations/work-items/{workItem.WorkItemId}/runs";
        var pendingResult = await WaitForRunStateAsync(
            restartedOwner,
            workItemRunsPath,
            "restart-pending-1",
            WorkflowRunStatuses.Succeeded);
        var inFlightResult = await WaitForRunStateAsync(
            restartedOwner,
            workItemRunsPath,
            "restart-inflight-1",
            WorkflowRunStatuses.Failed);
        Assert.Equal("run_restart_inflight", inFlightResult.RunId);
        Assert.Equal("dispatched", pendingResult.OutboxStatus);
        Assert.Equal("dispatched", inFlightResult.OutboxStatus);

        using (var linked = await restartedOwner.GetAsync(workItemRunsPath))
        {
            Assert.Equal(HttpStatusCode.OK, linked.StatusCode);
            using var body = JsonDocument.Parse(await linked.Content.ReadAsStringAsync());
            var items = body.RootElement.GetProperty("items").EnumerateArray().ToArray();
            Assert.Equal(3, items.Length);
            foreach (var item in items)
            {
                Assert.True(item.GetProperty("observed").GetBoolean());
            }

            var missed = Assert.Single(
                items,
                item => item.GetProperty("runId").GetString() == "run_restart_missed");
            Assert.Equal(
                WorkflowRunStatuses.Failed,
                missed.GetProperty("status").GetString());
        }

        using (var runsResponse = await restartedOwner.GetAsync(
                   $"/api/runs?projectId={projectId}"))
        {
            Assert.Equal(HttpStatusCode.OK, runsResponse.StatusCode);
            using var body = JsonDocument.Parse(await runsResponse.Content.ReadAsStringAsync());
            var all = body.RootElement.EnumerateArray().ToArray();
            Assert.Equal(3, all.Length);
            Assert.Single(
                all,
                run => run.GetProperty("requestKey").GetString() == "restart-pending-1");
            var reused = Assert.Single(
                all,
                run => run.GetProperty("requestKey").GetString() == "restart-inflight-1");
            Assert.Equal("run_restart_inflight", reused.GetProperty("runId").GetString());
            Assert.Single(
                all,
                run => run.GetProperty("requestKey").GetString() == "missed-run-key");
        }

        using (var timeline = await restartedOwner.GetAsync(
                   $"/api/operations/{operation.OperationId}/timeline?limit=200"))
        {
            Assert.Equal(HttpStatusCode.OK, timeline.StatusCode);
            using var body = JsonDocument.Parse(await timeline.Content.ReadAsStringAsync());
            var entries = body.RootElement.GetProperty("items")
                .EnumerateArray()
                .Select(item => item.Clone())
                .ToArray();
            void AssertComplete(string runId, params string[] eventTypes)
            {
                var entities = new[]
                {
                    ("work_item", workItem.WorkItemId),
                    ("operation", operation.OperationId),
                };
                foreach (var eventType in eventTypes)
                {
                    foreach (var (entityType, entityId) in entities)
                    {
                        Assert.Single(
                            entries,
                            entry => entry.GetProperty("eventType").GetString() == eventType
                                && entry.GetProperty("entityType").GetString() == entityType
                                && entry.GetProperty("entityId").GetString() == entityId
                                && entry.GetProperty("metadata").GetProperty("targetId").GetString() == runId);
                    }
                }
            }

            AssertComplete(
                pendingResult.RunId!,
                "run.queued",
                "run.started",
                "run.succeeded");
            AssertComplete(
                "run_restart_inflight",
                "run.queued",
                "run.started",
                "run.waiting_for_approval",
                "run.failed");
            AssertComplete(
                "run_restart_missed",
                "run.queued",
                "run.started",
                "run.waiting_for_approval",
                "run.failed");
        }
    }

    [Fact]
    public async Task Network_work_item_run_outbox_dispatches_once_and_exposes_run_state()
    {
        using var data = new TempDirectory();
        await SetupOwnerAsync(data.Path);
        var runtime = new FakeRuntimeHandler();
        await using var server = await StartNetworkAsync(data.Path, runtime);
        using var owner = Client(server);
        var (_, csrf) = await LoginAsync(owner, "owner", "correct horse battery");

        string orgA;
        using (var active = await owner.GetAsync("/api/organizations/active"))
        {
            Assert.Equal(HttpStatusCode.OK, active.StatusCode);
            using var body = JsonDocument.Parse(await active.Content.ReadAsStringAsync());
            orgA = body.RootElement.GetProperty("organizationId").GetString()!;
        }

        var projectId = await CreateProjectAsync(owner, csrf, "Outbox project");
        string operationId;
        using (var import = await SendNetworkAsync(
                   owner,
                   HttpMethod.Post,
                   "/api/operations/definition-samples/import",
                   new { sampleKey = "professional-services", version = "v1" },
                   csrf,
                   "import"))
        {
            Assert.Equal(HttpStatusCode.OK, import.StatusCode);
        }

        using (var operation = await SendNetworkAsync(
                   owner,
                   HttpMethod.Post,
                   "/api/operations",
                   new
                   {
                       operationTypeKey = "engagement",
                       title = "Outbox engagement",
                       fields = new { engagement_summary = "Intake", service_line = "advisory" },
                   },
                   csrf,
                   "op"))
        {
            Assert.Equal(HttpStatusCode.Created, operation.StatusCode);
            using var body = JsonDocument.Parse(await operation.Content.ReadAsStringAsync());
            operationId = body.RootElement.GetProperty("operationId").GetString()!;
        }

        string workItemId;
        using (var workItem = await SendNetworkAsync(
                   owner,
                   HttpMethod.Post,
                   "/api/operations/work-items",
                   new { title = "Run the workflow", kind = "task", operationId },
                   csrf,
                   "work"))
        {
            Assert.Equal(HttpStatusCode.Created, workItem.StatusCode);
            using var body = JsonDocument.Parse(await workItem.Content.ReadAsStringAsync());
            workItemId = body.RootElement.GetProperty("workItemId").GetString()!;
        }

        using (var projectLink = await SendNetworkAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/operations/{operationId}/links",
                   new
                   {
                       relation = "project_context",
                       targetType = "project",
                       targetId = projectId,
                   },
                   csrf,
                   "op-project"))
        {
            Assert.Equal(HttpStatusCode.Created, projectLink.StatusCode);
        }

        using (var badConnections = await SendNetworkAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/operations/work-items/{workItemId}/runs",
                   new
                   {
                       workflowId = "example-story",
                       version = "1.0.0",
                       projectId,
                       inputs = new
                       {
                           request = new { title = "Run title", premise = "A short premise." },
                       },
                       connections = new { provider = 1 },
                       requestKey = "wi-run-bad",
                   },
                   csrf,
                   "bad-connections"))
        {
            Assert.Equal(HttpStatusCode.BadRequest, badConnections.StatusCode);
        }

        string outboxId;
        using (var request = await SendNetworkAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/operations/work-items/{workItemId}/runs",
                   new
                   {
                       workflowId = "example-story",
                       version = "1.0.0",
                       projectId,
                       inputs = new
                       {
                           request = new { title = "Run title", premise = "A short premise." },
                       },
                       requestKey = "wi-run-1",
                   },
                   csrf,
                   "submit-1"))
        {
            var text = await request.Content.ReadAsStringAsync();
            Assert.True(request.StatusCode == HttpStatusCode.Accepted, text);
            using var body = JsonDocument.Parse(text);
            outboxId = body.RootElement.GetProperty("outboxId").GetString()!;
            Assert.Equal("pending", body.RootElement.GetProperty("status").GetString());
            Assert.Equal("wi-run-1", body.RootElement.GetProperty("requestKey").GetString());
            Assert.False(body.RootElement.GetProperty("reused").GetBoolean());
            Assert.Equal(workItemId, body.RootElement.GetProperty("workItemId").GetString());
            Assert.Equal(operationId, body.RootElement.GetProperty("operationId").GetString());
        }

        using (var replay = await SendNetworkAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/operations/work-items/{workItemId}/runs",
                   new
                   {
                       workflowId = "example-story",
                       version = "1.0.0",
                       projectId,
                       inputs = new
                       {
                           request = new { title = "Run title", premise = "A short premise." },
                       },
                       requestKey = "wi-run-1",
                   },
                   csrf,
                   "submit-1"))
        {
            Assert.Equal(HttpStatusCode.Accepted, replay.StatusCode);
            Assert.True(replay.Headers.TryGetValues("Idempotency-Replayed", out var values));
            Assert.Contains("true", values);
            using var body = JsonDocument.Parse(await replay.Content.ReadAsStringAsync());
            Assert.Equal(outboxId, body.RootElement.GetProperty("outboxId").GetString());
        }

        using (var duplicate = await SendNetworkAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/operations/work-items/{workItemId}/runs",
                   new
                   {
                       workflowId = "example-story",
                       version = "1.0.0",
                       projectId,
                       inputs = new
                       {
                           request = new { title = "Run title", premise = "A short premise." },
                       },
                       requestKey = "wi-run-1",
                   },
                   csrf,
                   "submit-2"))
        {
            Assert.Equal(HttpStatusCode.Accepted, duplicate.StatusCode);
            using var body = JsonDocument.Parse(await duplicate.Content.ReadAsStringAsync());
            Assert.Equal(outboxId, body.RootElement.GetProperty("outboxId").GetString());
            Assert.True(body.RootElement.GetProperty("reused").GetBoolean());
        }

        var successful = await WaitForRunStateAsync(
            owner,
            $"/api/operations/work-items/{workItemId}/runs",
            "wi-run-1",
            WorkflowRunStatuses.Succeeded);
        Assert.Equal(outboxId, successful.OutboxId);
        Assert.Equal("dispatched", successful.OutboxStatus);
        Assert.Equal(1, successful.RequestCount);
        var runId = successful.RunId!;

        using (var runs = await owner.GetAsync($"/api/runs?projectId={projectId}"))
        {
            Assert.Equal(HttpStatusCode.OK, runs.StatusCode);
            using var body = JsonDocument.Parse(await runs.Content.ReadAsStringAsync());
            var matching = body.RootElement.EnumerateArray()
                .Where(item => item.GetProperty("requestKey").GetString() == "wi-run-1")
                .ToArray();
            var run = Assert.Single(matching);
            Assert.Equal(runId, run.GetProperty("runId").GetString());
        }

        using (var operationRuns = await owner.GetAsync(
                   $"/api/operations/{operationId}/runs"))
        {
            Assert.Equal(HttpStatusCode.OK, operationRuns.StatusCode);
            using var body = JsonDocument.Parse(await operationRuns.Content.ReadAsStringAsync());
            var linked = body.RootElement.GetProperty("items").EnumerateArray()
                .Single(item => item.GetProperty("runId").GetString() == runId);
            Assert.Equal(
                WorkflowRunStatuses.Succeeded,
                linked.GetProperty("status").GetString());
            Assert.True(linked.GetProperty("observed").GetBoolean());
            Assert.Equal(
                1,
                body.RootElement.GetProperty("requests").GetArrayLength());
        }

        // Early lifecycle events observed before the dispatch link existed are
        // backfilled into the operation timeline when the link is recorded.
        using (var timeline = await owner.GetAsync(
                   $"/api/operations/{operationId}/timeline?limit=200"))
        {
            Assert.Equal(HttpStatusCode.OK, timeline.StatusCode);
            using var body = JsonDocument.Parse(await timeline.Content.ReadAsStringAsync());
            var eventTypes = body.RootElement.GetProperty("items").EnumerateArray()
                .Select(item => item.GetProperty("eventType").GetString())
                .ToArray();
            Assert.Contains("run.queued", eventTypes);
            Assert.Contains("run.succeeded", eventTypes);
        }

        var audit = await WaitForAuditEventAsync(owner, "operation.run.requested");
        Assert.Contains(
            audit,
            item => item.GetProperty("target").GetProperty("id").GetString() == outboxId);
        var dispatchedAudit = await WaitForAuditEventAsync(owner, "operation.run.dispatched");
        Assert.Contains(
            dispatchedAudit,
            item => item.GetProperty("target").GetProperty("id").GetString() == outboxId
                && item.GetProperty("metadata").GetProperty("runId").GetString() == runId);

        // A fake runtime failure ends the run as failed and stays visible on
        // the linked work item and operation.
        runtime.FailSteps = true;
        using (var failingRun = await SendNetworkAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/operations/work-items/{workItemId}/runs",
                   new
                   {
                       workflowId = "example-story",
                       version = "1.0.0",
                       projectId,
                       inputs = new
                       {
                           request = new { title = "Run title", premise = "A short premise." },
                       },
                       requestKey = "wi-run-fail",
                   },
                   csrf,
                   "submit-fail"))
        {
            Assert.Equal(HttpStatusCode.Accepted, failingRun.StatusCode);
        }

        var failedRun = await WaitForRunStateAsync(
            owner,
            $"/api/operations/work-items/{workItemId}/runs",
            "wi-run-fail",
            WorkflowRunStatuses.Failed);
        Assert.NotEqual(runId, failedRun.RunId);
        using (var operationRuns = await owner.GetAsync(
                   $"/api/operations/{operationId}/runs"))
        {
            using var body = JsonDocument.Parse(await operationRuns.Content.ReadAsStringAsync());
            Assert.Contains(
                body.RootElement.GetProperty("items").EnumerateArray(),
                item => item.GetProperty("runId").GetString() == failedRun.RunId
                    && item.GetProperty("status").GetString() == WorkflowRunStatuses.Failed);
        }

        // A missing workflow is refused visibly in the outbox.
        using (var missingWorkflow = await SendNetworkAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/operations/work-items/{workItemId}/runs",
                   new
                   {
                       workflowId = "missing-workflow",
                       version = "9.9.9",
                       projectId,
                       inputs = new
                       {
                           request = new { title = "Run title", premise = "A short premise." },
                       },
                       requestKey = "wi-run-missing",
                   },
                   csrf,
                   "submit-missing"))
        {
            Assert.Equal(HttpStatusCode.Accepted, missingWorkflow.StatusCode);
        }

        var failedDispatch = await WaitForOutboxFailureAsync(
            owner,
            $"/api/operations/work-items/{workItemId}/runs",
            "wi-run-missing");
        Assert.Contains("not found", failedDispatch.LastError, StringComparison.Ordinal);
        var failedAudit = await WaitForAuditEventAsync(owner, "outbox.dispatch.failed");
        Assert.Contains(
            failedAudit,
            item => item.GetProperty("target").GetProperty("id").GetString()
                == failedDispatch.OutboxId);

        // A viewer cannot request a run, but can read linked run state.
        using (var createViewer = await SendNetworkAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/organizations/{orgA}/users",
                   new
                   {
                       displayName = "runviewer",
                       loginName = "runviewer",
                       password = "runviewer-pass-12345",
                       roles = new[] { "viewer" },
                   },
                   csrf))
        {
            Assert.Equal(HttpStatusCode.Created, createViewer.StatusCode);
        }

        using var viewer = Client(server);
        var (_, viewerCsrf) = await LoginAsync(viewer, "runviewer", "runviewer-pass-12345");
        using (var viewerRuns = await viewer.GetAsync(
                   $"/api/operations/work-items/{workItemId}/runs"))
        {
            Assert.Equal(HttpStatusCode.OK, viewerRuns.StatusCode);
        }

        using (var viewerStart = await SendNetworkAsync(
                   viewer,
                   HttpMethod.Post,
                   $"/api/operations/work-items/{workItemId}/runs",
                   new
                   {
                       workflowId = "example-story",
                       version = "1.0.0",
                       projectId,
                       inputs = new
                       {
                           request = new { title = "Run title", premise = "A short premise." },
                       },
                   },
                   viewerCsrf,
                   "viewer-start"))
        {
            Assert.Equal(HttpStatusCode.Forbidden, viewerStart.StatusCode);
        }

        // A request recorded for a revoked or missing actor cannot escalate at
        // dispatch: the host re-checks the recorded actor and fails visibly.
        var operations = new OperationsStore(Path.Combine(data.Path, "operations.db"));
        var directNow = DateTimeOffset.UtcNow;
        var revokedActor = new OperationsActor("human", "user_revoked");
        var directWorkItem = operations.CreateWorkItem(
            orgA,
            new WorkItemCreateInput(
                "task",
                "Revoked actor task",
                null,
                null,
                null,
                null,
                null,
                null,
                null),
            revokedActor,
            directNow).Current;
        var directOutbox = operations.CreateWorkItemRunRequest(
            orgA,
            directWorkItem.WorkItemId,
            new OutboxRunRequestInput(
                projectId,
                "example-story",
                "1.0.0",
                "{\"request\":{\"title\":\"Denied\",\"premise\":\"No privilege escalation.\"}}",
                null,
                null,
                null,
                "revoked-actor-run",
                "human",
                "user_revoked",
                "revoked",
                "user_revoked",
                null,
                null,
                []),
            revokedActor,
            directNow.AddSeconds(1));
        Assert.NotNull(directOutbox);
        var revokedFailure = await WaitForOutboxFailureAsync(
            owner,
            $"/api/operations/work-items/{directWorkItem.WorkItemId}/runs",
            "revoked-actor-run");
        Assert.NotNull(revokedFailure.LastError);
        using (var runs = await owner.GetAsync($"/api/runs?projectId={projectId}"))
        {
            using var body = JsonDocument.Parse(await runs.Content.ReadAsStringAsync());
            Assert.DoesNotContain(
                body.RootElement.EnumerateArray(),
                item => item.GetProperty("requestKey").GetString() == "revoked-actor-run");
        }

        // Another organization cannot see or request runs for org A items.
        string orgB;
        using (var createdOrg = await SendNetworkAsync(
                   owner,
                   HttpMethod.Post,
                   "/api/organizations",
                   new { name = "Other run org" },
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

        using (var crossRead = await owner.GetAsync(
                   $"/api/operations/work-items/{workItemId}/runs"))
        {
            Assert.Equal(HttpStatusCode.NotFound, crossRead.StatusCode);
        }

        using (var crossRequest = await SendNetworkAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/operations/work-items/{workItemId}/runs",
                   new
                   {
                       workflowId = "example-story",
                       version = "1.0.0",
                       projectId,
                       inputs = new
                       {
                           request = new { title = "Run title", premise = "A short premise." },
                       },
                       requestKey = "cross-org-run",
                   },
                   csrf,
                   "cross-org"))
        {
            Assert.Equal(HttpStatusCode.NotFound, crossRequest.StatusCode);
        }
    }
}
