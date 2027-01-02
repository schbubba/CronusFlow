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
    private static async Task<JsonElement> GetJsonAsync(HttpClient client, string path)
    {
        using var response = await client.GetAsync(path);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, text);
        using var document = JsonDocument.Parse(text);
        return document.RootElement.Clone();
    }

    private static OutboxRunRequestInput Input(
        string projectId,
        string workflowId,
        string version,
        string requestKey) =>
        new(
            projectId,
            workflowId,
            version,
            "{}",
            null,
            null,
            null,
            requestKey,
            "human",
            "user_owner",
            "owner",
            "user_owner",
            null,
            null,
            ["read", "run"]);

    private static (OperationRecord Operation, WorkItemRecord WorkItem)
        CreateOperationAndWorkItem(
            OperationsStore store,
            string organizationId,
            DateTimeOffset now)
    {
        var draft = new OperationTypeDefinitionDraft(
            "engagement",
            "Engagement",
            "Operation type",
            new OperationTypeDefinitionSchema(
                "open",
                ["open", "closed", "cancelled"],
                new Dictionary<string, IReadOnlyList<string>>
                {
                    ["open"] = ["closed", "cancelled"],
                    ["closed"] = [],
                    ["cancelled"] = [],
                },
                [],
                [],
                null,
                null,
                null));
        store.CreateOperationTypeDraft(organizationId, draft, now);
        store.PublishOperationType(organizationId, "engagement", 1, now.AddSeconds(1));
        var operation = store.CreateOperation(
            organizationId,
            "engagement",
            1,
            "Outbox operation",
            null,
            null,
            null,
            null,
            null,
            Owner,
            now.AddSeconds(2));
        var workItem = store.CreateWorkItem(
            organizationId,
            new WorkItemCreateInput(
                "task",
                "Outbox work item",
                null,
                null,
                operation.OperationId,
                null,
                null,
                null,
                null),
            Owner,
            now.AddSeconds(3)).Current;
        return (operation, workItem);
    }

    private static async Task<string> CreateProjectAsync(
        HttpClient client,
        string csrf,
        string name)
    {
        using var project = await SendNetworkAsync(
            client,
            HttpMethod.Post,
            "/api/projects",
            new { name },
            csrf);
        Assert.Equal(HttpStatusCode.Created, project.StatusCode);
        using var body = JsonDocument.Parse(await project.Content.ReadAsStringAsync());
        return body.RootElement.GetProperty("projectId").GetString()!;
    }

    private static async Task<LinkedRunWaitResult> WaitForRunStateAsync(
        HttpClient client,
        string path,
        string requestKey,
        string status)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(20);
        string? lastBody = null;
        string? runDetail = null;
        while (DateTimeOffset.UtcNow < deadline)
        {
            using var response = await client.GetAsync(path);
            lastBody = await response.Content.ReadAsStringAsync();
            if (response.StatusCode == HttpStatusCode.OK)
            {
                using var document = JsonDocument.Parse(lastBody);
                var root = document.RootElement;
                var requests = root.GetProperty("requests").EnumerateArray().ToArray();
                var request = requests.FirstOrDefault(item =>
                    item.GetProperty("requestKey").GetString() == requestKey);
                if (request.ValueKind == JsonValueKind.Object
                    && request.TryGetProperty("runId", out var runIdValue)
                    && runIdValue.ValueKind == JsonValueKind.String)
                {
                    var runId = runIdValue.GetString()!;
                    var linked = root.GetProperty("items").EnumerateArray()
                        .FirstOrDefault(item => item.GetProperty("runId").GetString() == runId);
                    if (linked.ValueKind == JsonValueKind.Object
                        && linked.GetProperty("status").GetString() == status)
                    {
                        return new LinkedRunWaitResult(
                            request.GetProperty("outboxId").GetString()!,
                            request.GetProperty("status").GetString()!,
                            runId,
                            linked.TryGetProperty("waitingStepId", out var waiting)
                                && waiting.ValueKind == JsonValueKind.String
                                    ? waiting.GetString()
                                    : null,
                            requests.Length);
                    }

                    if (linked.ValueKind == JsonValueKind.Object
                        && linked.GetProperty("status").GetString() == WorkflowRunStatuses.Failed)
                    {
                        using var detail = await client.GetAsync($"/api/runs/{runId}");
                        runDetail = await detail.Content.ReadAsStringAsync();
                        throw new Xunit.Sdk.XunitException(
                            $"Run {runId} failed before reaching '{status}'. Detail: {runDetail}");
                    }
                }
            }

            await Task.Delay(100);
        }

        throw new Xunit.Sdk.XunitException(
            $"Run for request '{requestKey}' did not reach '{status}'. Last body: {lastBody}");
    }

    private static async Task<OutboxFailureWaitResult> WaitForOutboxFailureAsync(
        HttpClient client,
        string path,
        string requestKey)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(20);
        string? lastBody = null;
        while (DateTimeOffset.UtcNow < deadline)
        {
            using var response = await client.GetAsync(path);
            lastBody = await response.Content.ReadAsStringAsync();
            if (response.StatusCode == HttpStatusCode.OK)
            {
                using var document = JsonDocument.Parse(lastBody);
                var request = document.RootElement.GetProperty("requests")
                    .EnumerateArray()
                    .FirstOrDefault(item =>
                        item.GetProperty("requestKey").GetString() == requestKey);
                if (request.ValueKind == JsonValueKind.Object
                    && request.GetProperty("status").GetString()
                        == OperationsOutboxStatuses.Failed)
                {
                    return new OutboxFailureWaitResult(
                        request.GetProperty("outboxId").GetString()!,
                        request.GetProperty("lastError").GetString() ?? string.Empty);
                }
            }

            await Task.Delay(100);
        }

        throw new Xunit.Sdk.XunitException(
            $"Outbox request '{requestKey}' did not fail. Last body: {lastBody}");
    }

    private static async Task<JsonElement[]> WaitForAuditEventAsync(
        HttpClient client,
        string eventType)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(15);
        while (DateTimeOffset.UtcNow < deadline)
        {
            using var response = await client.GetAsync(
                $"/api/audit/events?eventType={Uri.EscapeDataString(eventType)}&limit=100");
            if (response.StatusCode == HttpStatusCode.OK)
            {
                using var document = JsonDocument.Parse(
                    await response.Content.ReadAsStringAsync());
                var items = document.RootElement.GetProperty("items")
                    .EnumerateArray()
                    .Select(item => item.Clone())
                    .ToArray();
                if (items.Length > 0)
                {
                    return items;
                }
            }

            await Task.Delay(100);
        }

        throw new Xunit.Sdk.XunitException(
            $"Audit event '{eventType}' was not recorded.");
    }

    private sealed class NoopRunLinkReconciler : IOperationsRunLinkReconciler
    {
        public RunReconciliationResult ReconcileLinkedRun(string organizationId, string runId) =>
            new(0, 0, 0);

        public RunReconciliationResult ReconcileLinkedRuns() => new(0, 0, 0);
    }

    private sealed class FlakyRunLinkReconciler : IOperationsRunLinkReconciler
    {
        private int _fullCalls;

        public int LinkedRunCalls { get; private set; }

        public int FullCalls => Volatile.Read(ref _fullCalls);

        public TaskCompletionSource Recovered { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public RunReconciliationResult ReconcileLinkedRun(string organizationId, string runId)
        {
            LinkedRunCalls++;
            throw new InvalidOperationException("transient reconciliation failure");
        }

        public RunReconciliationResult ReconcileLinkedRuns()
        {
            if (Interlocked.Increment(ref _fullCalls) == 1)
            {
                throw new InvalidOperationException("transient reconciliation failure");
            }

            Recovered.TrySetResult();
            return new RunReconciliationResult(0, 0, 0);
        }
    }

    private sealed class SequenceHostRunStarter(bool failFirst = true) : CronusFlow.App.Web.Workflows.IHostRunStarter
    {
        public int Calls { get; private set; }

        public CronusFlow.App.Web.Workflows.HostRunStartActor? LastActor { get; private set; }

        public CronusFlow.App.Web.Workflows.HostRunStartCommand? LastCommand { get; private set; }

        public Task<CronusFlow.App.Web.Workflows.HostRunStartOutcome> StartAsync(
            Microsoft.AspNetCore.Http.HttpContext context,
            CronusFlow.App.Web.Workflows.HostRunStartCommand command,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<CronusFlow.App.Web.Workflows.HostRunStartOutcome> StartForActorAsync(
            CronusFlow.App.Web.Workflows.HostRunStartActor actor,
            CronusFlow.App.Web.Workflows.HostRunStartCommand command,
            string requestId,
            CancellationToken cancellationToken = default)
        {
            Calls++;
            LastActor = actor;
            LastCommand = command;
            if (failFirst && Calls == 1)
            {
                return Task.FromResult(
                    CronusFlow.App.Web.Workflows.HostRunStartOutcome.Refused(
                        Results.StatusCode(StatusCodes.Status503ServiceUnavailable)));
            }

            return Task.FromResult(
                CronusFlow.App.Web.Workflows.HostRunStartOutcome.Started(
                    new CronusFlow.App.Web.Workflows.WorkflowRunStartResponseDto(
                        "run_retry",
                        WorkflowRunStatuses.Queued,
                        "retry-req",
                        false)));
        }
    }

    private sealed record LinkedRunWaitResult(
        string OutboxId,
        string OutboxStatus,
        string? RunId,
        string? WaitingStepId,
        int RequestCount);

    private sealed record OutboxFailureWaitResult(
        string OutboxId,
        string LastError);

    private sealed class FakeRuntimeHandler : HttpMessageHandler
    {
        public bool FailSteps { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            if (request.Method == HttpMethod.Get
                && request.RequestUri!.AbsolutePath == "/v1/health")
            {
                return JsonResponse(HttpStatusCode.OK, RuntimeStubServer.HealthyHealth);
            }

            if (request.Method == HttpMethod.Post
                && request.RequestUri!.AbsolutePath == "/v1/workflow/steps/execute")
            {
                var body = request.Content is null
                    ? "{}"
                    : await request.Content.ReadAsStringAsync(cancellationToken);
                if (FailSteps)
                {
                    return JsonResponse(
                        HttpStatusCode.OK,
                        """{"status":"failed","outputs":{},"diagnostics":["runtime step failed"]}""");
                }

                using var document = JsonDocument.Parse(body);
                var typeId = document.RootElement.TryGetProperty("type_id", out var value)
                    ? value.GetString()
                    : null;
                return typeId switch
                {
                    "plan.generate" => JsonResponse(
                        HttpStatusCode.OK,
                        """
                        {
                          "status": "succeeded",
                          "outputs": {
                            "plan": {
                              "title": "Episode",
                              "logline": "A short episode.",
                              "acts": [
                                {
                                  "id": "act-01",
                                  "summary": "The opening act.",
                                  "scenes": [
                                    {
                                      "id": "scene-01",
                                      "objective": "Establish the conflict.",
                                      "beats": ["The protagonist arrives."]
                                    }
                                  ]
                                }
                              ],
                              "continuity": ["The episode is one continuous night."]
                            }
                          },
                          "diagnostics": []
                        }
                        """),
                    "text.review" => JsonResponse(
                        HttpStatusCode.OK,
                        """
                        {
                          "status": "succeeded",
                          "outputs": { "result": { "score": 4, "notes": "ok" } },
                          "diagnostics": []
                        }
                        """),
                    _ => JsonResponse(
                        HttpStatusCode.OK,
                        """
                        {
                          "status": "succeeded",
                          "outputs": { "text": "draft text" },
                          "diagnostics": []
                        }
                        """),
                };
            }

            return JsonResponse(
                HttpStatusCode.NotFound,
                """{"error":{"code":"not_found","message":"No such route."}}""");
        }

        private static HttpResponseMessage JsonResponse(
            HttpStatusCode status,
            string body) =>
            new(status)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            };
    }

    private static async Task<HttpResponseMessage> SendNetworkAsync(
        HttpClient client,
        HttpMethod method,
        string path,
        object? body,
        string csrf,
        string? idempotencyKey = null)
    {
        using var request = new HttpRequestMessage(method, path);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        request.Headers.Add("X-CSRF-Token", csrf);
        if (idempotencyKey is not null)
        {
            request.Headers.Add("Idempotency-Key", idempotencyKey);
        }

        return await client.SendAsync(request);
    }

    private static async Task SetupOwnerAsync(string data)
    {
        await using var local = await new WebCommand().StartAsync(new WebCommandOptions
        {
            Host = "127.0.0.1",
            Port = 0,
            DataDirectory = data,
            WorkflowsDirectory = TestWorkflowPackages.AllDirectory,
            UiDirectory = Path.Combine(data, "no-ui"),
        });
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

    private static Task<WebServerHandle> StartNetworkAsync(
        string data,
        HttpMessageHandler runtime) =>
        new WebCommand().StartAsync(new WebCommandOptions
        {
            Host = "127.0.0.1",
            Port = 0,
            Mode = SecurityMode.Network,
            CreateCertificate = true,
            DataDirectory = data,
            WorkflowsDirectory = TestWorkflowPackages.AllDirectory,
            UiDirectory = Path.Combine(data, "no-ui"),
            RuntimeHttpClient = new HttpClient(runtime, disposeHandler: false),
            ProviderTimeout = TimeSpan.FromSeconds(2),
        });

    private static HttpClient Client(WebServerHandle server)
    {
        var handler = new HttpClientHandler
        {
            CookieContainer = new System.Net.CookieContainer(),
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

    private static string RepositoryPath(string relative)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null
            && !File.Exists(Path.Combine(directory.FullName, "AGENTS.md")))
        {
            directory = directory.Parent;
        }

        return Path.Combine(
            directory?.FullName
                ?? throw new InvalidOperationException("Repository root was not found."),
            relative);
    }

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "cronusflow-operations-outbox-" + Guid.NewGuid().ToString("N"));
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
