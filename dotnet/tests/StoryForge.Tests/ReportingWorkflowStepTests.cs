using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using StoryForge.App.Security;
using StoryForge.App.Web.Reporting;
using StoryForge.Conductor.Projects;
using StoryForge.Conductor.Workflows;
using StoryForge.Conductor.Workflows.Runs;
using StoryForge.Core.Workflows;
using StoryForge.Reporting;

namespace StoryForge.Tests;

/// <summary>
/// #1148 host-mediated report generation workflow step and shared host-step
/// seam. Tests use synthetic local stores and a fixed clock.
/// </summary>
public sealed class ReportingWorkflowStepTests
{
    private static readonly DateTimeOffset Now =
        new(2026, 12, 28, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Step_type_is_discoverable_and_package_validation_checks_literal_config()
    {
        var type = Assert.Single(
            WorkflowStepTypeCatalog.Platform.Definitions,
            item => item.Id == "report.generate" && item.Version == "1.0.0");
        Assert.Contains(type.Inputs, port => port.Name == "parameters" && !port.Required);
        Assert.Contains(type.Outputs, port => port.Name == "generation" && port.Required);
        Assert.Equal("python", type.Execution.Runtime);
        Assert.Contains("report-generation", type.Execution.Capabilities);
        Assert.True(
            WorkflowCapabilityCatalog.Platform.Supports("report-generation", "1.0.0"));

        using var temp = new TempDirectory();
        var loader = new WorkflowPackageLoader(WorkflowStepTypeCatalog.Platform);
        var valid = loader.Load(CreatePackage(temp.Path, ValidConfig()));
        Assert.True(
            valid.IsValid,
            string.Join(Environment.NewLine, valid.Diagnostics.Select(item => item.Message)));

        AssertInvalid(loader, temp.Path, ValidConfig("scope: team"), WorkflowDiagnosticCodes.StepConfigType);
        AssertInvalid(loader, temp.Path, ValidConfig("format: csv"), WorkflowDiagnosticCodes.StepConfigType);
        AssertInvalid(loader, temp.Path, ValidConfig("timeZone: Mars/Olympus"), WorkflowDiagnosticCodes.StepConfigType);
        AssertInvalid(loader, temp.Path, ValidConfig("locale: not a locale"), WorkflowDiagnosticCodes.StepConfigType);
        AssertInvalid(loader, temp.Path, ValidConfig("reportKey: bad key"), WorkflowDiagnosticCodes.StepConfigType);
        AssertInvalid(loader, temp.Path, ValidConfig("definitionVersion: \"0\""), WorkflowDiagnosticCodes.StepConfigType);
        AssertInvalid(loader, temp.Path, ValidConfig("extra: value"), WorkflowDiagnosticCodes.StepConfigUnknown);
        AssertInvalid(loader, temp.Path, ValidConfig(includeReportKey: false), WorkflowDiagnosticCodes.StepConfigMissing);
        AssertInvalid(
            loader,
            temp.Path,
            ValidConfig(),
            WorkflowDiagnosticCodes.CapabilityMissing,
            includeCapability: false);
    }

    [Fact]
    public async Task Workflow_run_queues_one_report_job_and_exposes_only_safe_outputs()
    {
        using var harness = new Harness();
        var package = LoadPackage(harness.RootPath, ValidConfig());
        var runtime = new CountingRuntime();
        var service = harness.CreateService(runtime);

        var runId = service.Start(
            package,
            Inputs("2026-12"),
            projectId: harness.ProjectId,
            initiatedByUserId: harness.OwnerId,
            organizationId: harness.OrganizationId);
        await service.ExecuteAsync(runId);

        Assert.Equal(WorkflowRunStatuses.Succeeded, harness.Runs.GetRun(runId)!.Status);
        Assert.Equal(0, runtime.Calls);
        var step = harness.Runs.GetStep(runId, "request-report")!;
        Assert.Equal(WorkflowRunStatuses.Succeeded, step.Status);
        var outputs = JsonNode.Parse(step.OutputsJson!)!.AsObject();
        var generation = outputs["generation"]!.AsObject();
        Assert.Equal(
            [
                "definitionVersion",
                "format",
                "generationId",
                "reportKey",
                "state",
                "templateKey",
                "templateVersion",
                "triggerKey",
            ],
            generation.Select(pair => pair.Key).OrderBy(key => key, StringComparer.Ordinal).ToArray());
        Assert.Equal("queued", generation["state"]!.GetValue<string>());
        Assert.DoesNotContain("2026-12", step.OutputsJson!, StringComparison.Ordinal);
        Assert.DoesNotContain("artifact", step.OutputsJson!, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("bytes", step.OutputsJson!, StringComparison.OrdinalIgnoreCase);

        var jobs = harness.Reporting.ListGenerationJobs(harness.OrganizationId);
        var job = Assert.Single(jobs);
        Assert.Equal(ReportingGenerationJobStates.Queued, job.State);
        Assert.Null(job.OutputArtifactId);
        Assert.Equal($"workflow:{runId}:request-report:1", job.IdempotencyKey);
        Assert.Equal(generation["generationId"]!.GetValue<string>(), job.GenerationId);

        var trigger = Assert.Single(harness.Reporting.ListTriggers(harness.OrganizationId));
        Assert.Equal(ReportTriggerKinds.WorkflowStep, trigger.TriggerKind);
        Assert.Equal(ReportTriggerSourceTypes.WorkflowRun, trigger.SourceType);
        Assert.Equal(runId, trigger.SourceId);
        Assert.Equal("1.0.0", trigger.SourceVersion);
        Assert.Null(trigger.SourceActionIndex);
        Assert.Equal(harness.OwnerId, trigger.AuthorityUserId);
        Assert.Equal(harness.OrganizationId, trigger.AuthorityOrganizationId);
        Assert.Equal(ReportScopeKinds.Project, trigger.ScopeKind);
        Assert.Equal(harness.ProjectId, trigger.ProjectId);
        Assert.Equal(trigger.TriggerKey, job.IdempotencyKey);

        var audit = Assert.Single(harness.Reporting.ListPendingGenerationAudits());
        Assert.Contains("\"triggerKind\":\"workflow_step\"", audit.MetadataJson, StringComparison.Ordinal);
        Assert.Contains("\"sourceVersion\":\"1.0.0\"", audit.MetadataJson, StringComparison.Ordinal);
        Assert.DoesNotContain("2026-12", audit.MetadataJson, StringComparison.Ordinal);

        var config = package.Steps.Single().Configuration;
        var context = Context(harness, runId, attempt: 1, packageVersion: package.Version);
        var parameterInputs = Inputs("2026-12");

        var replay = await harness.Handler.ExecuteAsync(context, config, parameterInputs);
        Assert.True(replay.Succeeded);
        Assert.Equal(
            job.GenerationId,
            replay.Outputs["generation"]!["generationId"]!.GetValue<string>());
        Assert.Single(harness.Reporting.ListGenerationJobs(harness.OrganizationId));
        Assert.Single(harness.Reporting.ListTriggers(harness.OrganizationId));

        var nextAttempt = await harness.Handler.ExecuteAsync(
            context with { Attempt = 2 },
            config,
            parameterInputs);
        Assert.True(nextAttempt.Succeeded);
        Assert.NotEqual(
            job.GenerationId,
            nextAttempt.Outputs["generation"]!["generationId"]!.GetValue<string>());
        Assert.Equal(2, harness.Reporting.ListGenerationJobs(harness.OrganizationId).Count);
        Assert.Equal(2, harness.Reporting.ListTriggers(harness.OrganizationId).Count);

        var conflict = await harness.Handler.ExecuteAsync(context, config, Inputs("2027-01"));
        Assert.False(conflict.Succeeded);
        Assert.Equal("report.idempotency.conflict", conflict.ErrorCode);
        Assert.DoesNotContain("2027-01", conflict.Diagnostics[0], StringComparison.Ordinal);
        Assert.Equal(2, harness.Reporting.ListGenerationJobs(harness.OrganizationId).Count);
    }

    [Fact]
    public async Task Organization_scoped_step_queues_an_organization_report()
    {
        using var harness = new Harness();
        var package = LoadPackage(
            harness.RootPath,
            ValidConfig(reportKey: "org-status", scope: "organization"));
        var service = harness.CreateService(new CountingRuntime());

        var runId = service.Start(
            package,
            Inputs(),
            projectId: harness.ProjectId,
            initiatedByUserId: harness.OwnerId,
            organizationId: harness.OrganizationId);
        await service.ExecuteAsync(runId);

        Assert.Equal(WorkflowRunStatuses.Succeeded, harness.Runs.GetRun(runId)!.Status);
        var job = Assert.Single(harness.Reporting.ListGenerationJobs(harness.OrganizationId));
        Assert.Null(job.ProjectId);
        var trigger = Assert.Single(harness.Reporting.ListTriggers(harness.OrganizationId));
        Assert.Equal(ReportScopeKinds.Organization, trigger.ScopeKind);
        Assert.Null(trigger.ProjectId);
    }

    [Theory]
    [InlineData("service")]
    [InlineData("agent")]
    [InlineData("missing_user")]
    [InlineData("viewer")]
    public async Task Service_agent_missing_and_unpermitted_initiators_are_refused(string mode)
    {
        using var harness = new Harness();
        var package = LoadPackage(harness.RootPath, ValidConfig());
        var runtime = new CountingRuntime();
        var service = harness.CreateService(runtime);
        var runId = service.Start(
            package,
            Inputs(),
            projectId: harness.ProjectId,
            initiatedByUserId: mode switch
            {
                "missing_user" => "user_missing",
                "viewer" => harness.ViewerId,
                _ => harness.OwnerId,
            },
            executingServiceIdentityId: mode == "service" ? "svc_automation" : null,
            executingAgentId: mode == "agent" ? "agent_worker" : null,
            organizationId: harness.OrganizationId);

        await service.ExecuteAsync(runId);

        Assert.Equal(WorkflowRunStatuses.Failed, harness.Runs.GetRun(runId)!.Status);
        Assert.Equal(0, runtime.Calls);
        Assert.Empty(harness.Reporting.ListGenerationJobs(harness.OrganizationId));
        Assert.Empty(harness.Reporting.ListTriggers(harness.OrganizationId));
        Assert.Equal(
            "report.generation.forbidden",
            Assert.Single(DiagnosticCodes(harness.Runs.DatabasePath, runId)));
    }

    [Fact]
    public async Task Cross_organization_project_is_refused_and_creates_no_job()
    {
        using var harness = new Harness();
        var package = LoadPackage(harness.RootPath, ValidConfig());
        var result = await harness.Handler.ExecuteAsync(
            Context(harness, "run_1", attempt: 1, packageVersion: "1.0.0") with
            {
                ProjectId = harness.OtherProjectId,
            },
            package.Steps.Single().Configuration,
            Inputs());

        Assert.False(result.Succeeded);
        Assert.Equal("report.generation.forbidden", result.ErrorCode);
        Assert.Empty(harness.Reporting.ListGenerationJobs(harness.OrganizationId));
        Assert.Empty(harness.Reporting.ListTriggers(harness.OrganizationId));
    }

    [Fact]
    public async Task Handler_refuses_invalid_scope_and_non_scalar_parameters()
    {
        using var harness = new Harness();
        var package = LoadPackage(harness.RootPath, ValidConfig());
        var config = package.Steps.Single().Configuration;
        var context = Context(harness, "run_1", attempt: 1, packageVersion: "1.0.0");

        var noProject = await harness.Handler.ExecuteAsync(
            context with { ProjectId = null },
            config,
            Inputs());
        Assert.Equal("report.scope.invalid", noProject.ErrorCode);

        var noOrganization = await harness.Handler.ExecuteAsync(
            context with { OrganizationId = null, ProjectId = null },
            config,
            Inputs());
        Assert.Equal("report.scope.invalid", noOrganization.ErrorCode);

        var scalar = await harness.Handler.ExecuteAsync(
            context,
            config,
            new Dictionary<string, JsonNode?>(StringComparer.Ordinal)
            {
                ["parameters"] = JsonValue.Create("not-an-object"),
            });
        Assert.Equal("report.request.invalid", scalar.ErrorCode);

        var nested = await harness.Handler.ExecuteAsync(
            context,
            config,
            new Dictionary<string, JsonNode?>(StringComparer.Ordinal)
            {
                ["parameters"] = new JsonObject
                {
                    ["period"] = new JsonObject { ["year"] = 2026 },
                },
            });
        Assert.Equal("report.request.invalid", nested.ErrorCode);

        var nullValue = await harness.Handler.ExecuteAsync(
            context,
            config,
            new Dictionary<string, JsonNode?>(StringComparer.Ordinal)
            {
                ["parameters"] = new JsonObject { ["period"] = null },
            });
        Assert.Equal("report.request.invalid", nullValue.ErrorCode);

        var unknown = await harness.Handler.ExecuteAsync(
            context,
            config,
            new Dictionary<string, JsonNode?>(StringComparer.Ordinal)
            {
                ["parameters"] = new JsonObject { ["unknown"] = "x" },
            });
        Assert.False(unknown.Succeeded);
        Assert.Equal("report.parameter.invalid", unknown.ErrorCode);
        Assert.Empty(harness.Reporting.ListGenerationJobs(harness.OrganizationId));

        var missingVersion = await harness.Handler.ExecuteAsync(
            context,
            WithConfig(config, "definitionVersion", "2"),
            Inputs());
        Assert.Equal("report.version.not_found", missingVersion.ErrorCode);
        Assert.Empty(harness.Reporting.ListGenerationJobs(harness.OrganizationId));

        var wrongScope = await harness.Handler.ExecuteAsync(
            context,
            WithConfig(config, "scope", "organization"),
            Inputs());
        Assert.Equal("report.scope.invalid", wrongScope.ErrorCode);
        Assert.Empty(harness.Reporting.ListGenerationJobs(harness.OrganizationId));
    }

    [Fact]
    public async Task Handler_accepts_scalar_numbers_and_booleans_in_parameters()
    {
        using var harness = new Harness();
        var package = LoadPackage(harness.RootPath, ValidConfig());
        var context = Context(harness, "run_scalar", attempt: 1, packageVersion: "1.0.0");
        var result = await harness.Handler.ExecuteAsync(
            context,
            package.Steps.Single().Configuration,
            new Dictionary<string, JsonNode?>(StringComparer.Ordinal)
            {
                ["parameters"] = new JsonObject
                {
                    ["period"] = "2026-12",
                    ["count"] = 3,
                    ["includeDraft"] = true,
                },
            });

        Assert.True(result.Succeeded);
        var generationId = result.Outputs["generation"]!["generationId"]!.GetValue<string>();
        var request = harness.Reporting.GetGenerationRequest(
            harness.OrganizationId,
            generationId);
        Assert.NotNull(request);
        Assert.Equal("2026-12", request.Parameters["period"]);
        Assert.Equal("3", request.Parameters["count"]);
        Assert.Equal("true", request.Parameters["includeDraft"]);
        Assert.DoesNotContain(
            "includeDraft",
            result.Outputs["generation"]!.ToJsonString(),
            StringComparison.Ordinal);
    }

    [Fact]
    public void Host_step_registry_rejects_duplicate_handlers_and_unregistered_steps()
    {
        var handler = new StubHandler("report.generate", "1.0.0");
        var registry = new HostWorkflowStepRegistry([handler]);
        Assert.True(registry.TryGet("report.generate", "1.0.0", out var resolved));
        Assert.Same(handler, resolved);
        Assert.False(registry.TryGet("report.generate", "2.0.0", out _));
        Assert.False(registry.TryGet("text.generate", "1.0.0", out _));
        Assert.Throws<ArgumentException>(() =>
            new HostWorkflowStepRegistry([handler, new StubHandler("report.generate", "1.0.0")]));
    }

    private static HostWorkflowStepContext Context(
        Harness harness,
        string runId,
        int attempt,
        string packageVersion) =>
        new(
            runId,
            "report-step-test",
            packageVersion,
            "request-report",
            attempt,
            harness.OrganizationId,
            harness.ProjectId,
            harness.OwnerId,
            null,
            null,
            Now,
            "trace-test");

    private static Dictionary<string, JsonNode?> Inputs(string? period = null)
    {
        var inputs = new Dictionary<string, JsonNode?>(StringComparer.Ordinal);
        if (period is not null)
        {
            inputs["parameters"] = new JsonObject { ["period"] = period };
        }

        return inputs;
    }

    private static IReadOnlyDictionary<string, string> WithConfig(
        IReadOnlyDictionary<string, string> configuration,
        string key,
        string value)
    {
        var copy = new Dictionary<string, string>(configuration, StringComparer.Ordinal)
        {
            [key] = value,
        };
        return copy;
    }

    private static IReadOnlyList<string> DiagnosticCodes(string databasePath, string runId)
    {
        using var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = databasePath,
                Pooling = false,
            }.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT code FROM diagnostic_occurrences WHERE run_id = $run ORDER BY created_at;";
        command.Parameters.AddWithValue("$run", runId);
        using var reader = command.ExecuteReader();
        var codes = new List<string>();
        while (reader.Read())
        {
            codes.Add(reader.GetString(0));
        }

        return codes;
    }

    private static void AssertInvalid(
        WorkflowPackageLoader loader,
        string root,
        string config,
        string code,
        bool includeCapability = true)
    {
        var result = loader.Load(CreatePackage(root, config, includeCapability));
        Assert.False(result.IsValid);
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Code == code);
    }

    private static WorkflowPackage LoadPackage(string root, string config)
    {
        var loaded = new WorkflowPackageLoader(WorkflowStepTypeCatalog.Platform)
            .Load(CreatePackage(root, config));
        Assert.True(
            loaded.IsValid,
            string.Join(Environment.NewLine, loaded.Diagnostics.Select(item => item.Message)));
        return loaded.Package!;
    }

    private static string ValidConfig(
        string replacement = "",
        string? reportKey = null,
        string? scope = null,
        bool includeReportKey = true)
    {
        var lines = new List<string>();
        if (includeReportKey)
        {
            lines.Add($"      reportKey: {reportKey ?? "client-status-report"}");
        }

        lines.Add("      definitionVersion: \"1\"");
        lines.Add("      templateKey: default-project");
        lines.Add("      templateVersion: \"1\"");
        lines.Add("      format: xlsx");
        lines.Add($"      scope: {scope ?? "project"}");
        lines.Add("      timeZone: UTC");
        lines.Add("      locale: en-US");
        if (!string.IsNullOrWhiteSpace(replacement))
        {
            var key = replacement.Split(':', 2)[0].Trim();
            lines.RemoveAll(line => line.TrimStart().StartsWith(key + ":", StringComparison.Ordinal));
            lines.Add("      " + replacement);
        }

        return string.Join("\n", lines);
    }

    private static string CreatePackage(string root, string config, bool includeCapability = true)
    {
        var directory = Path.Combine(root, "pkg-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(directory, "models"));
        File.WriteAllText(
            Path.Combine(directory, "models", "parameters.yaml"),
            """
            schema: storyforge.data-model/v1
            id: report-parameters
            name: Report parameters
            version: 1.0.0
            kind: object
            description: Synthetic report parameters.
            fields:
              - name: period
                type: string
                required: false
                description: Reporting period.
            """);
        File.WriteAllText(
            Path.Combine(directory, "models", "generation.yaml"),
            """
            schema: storyforge.data-model/v1
            id: report-generation
            name: Report generation
            version: 1.0.0
            kind: object
            description: Safe queued report generation identifiers.
            fields:
              - name: generationId
                type: string
                required: true
                description: Generation id.
              - name: triggerKey
                type: string
                required: true
                description: Trigger key.
              - name: state
                type: string
                required: true
                description: Job state.
              - name: reportKey
                type: string
                required: true
                description: Report key.
              - name: definitionVersion
                type: integer
                required: true
                description: Definition version.
              - name: templateKey
                type: string
                required: true
                description: Template key.
              - name: templateVersion
                type: integer
                required: true
                description: Template version.
              - name: format
                type: string
                required: true
                description: Output format.
            """);
        var capability = includeCapability
            ? "    - report-generation@1.0.0\n"
            : string.Empty;
        File.WriteAllText(
            Path.Combine(directory, "workflow.yaml"),
            $$"""
            schema: storyforge.workflow/v2
            id: report-step-test
            name: Report step test
            version: 1.0.0
            description: Queues a report from a workflow step.
            runtime:
              contract: storyforge.workflow-runtime/v1
            requirements:
              capabilities:
            {{capability}}inputs:
              - name: parameters
                model: models/parameters.yaml
                required: false
                description: Optional report parameters.
            outputs:
              - name: generation
                model: models/generation.yaml
                from: request-report.generation
            models:
              - path: models/parameters.yaml
              - path: models/generation.yaml
            steps:
              - id: request-report
                uses: report.generate@1.0.0
                description: Queue the report.
                config:
            {{config}}
                inputs:
                  - name: parameters
                    model: models/parameters.yaml
                    from: inputs.parameters
                outputs:
                  - name: generation
                    model: models/generation.yaml
            """);
        return directory;
    }

    private sealed class CountingRuntime : IWorkflowStepRuntime
    {
        public int Calls { get; private set; }

        public Task<WorkflowStepResponse> ExecuteAsync(
            WorkflowStepRequest request,
            CancellationToken cancellationToken = default)
        {
            Calls++;
            return Task.FromResult(new WorkflowStepResponse(
                WorkflowRunStatuses.Failed,
                new Dictionary<string, JsonNode?>(StringComparer.Ordinal),
                ["The runtime must not execute host-only steps."]));
        }
    }

    private sealed class StubHandler(string typeId, string typeVersion) : IHostWorkflowStepHandler
    {
        public string TypeId => typeId;

        public string TypeVersion => typeVersion;

        public Task<HostWorkflowStepResult> ExecuteAsync(
            HostWorkflowStepContext context,
            IReadOnlyDictionary<string, string> configuration,
            IReadOnlyDictionary<string, JsonNode?> inputs,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(HostWorkflowStepResult.Success(
                new Dictionary<string, JsonNode?>(StringComparer.Ordinal)));
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class Harness : IDisposable
    {
        public Harness()
        {
            var root = new TempDirectory();
            RootPath = root.Path;
            _root = root;
            Security = new SecurityStore(Path.Combine(RootPath, "app.db"));
            Runs = new WorkflowRunStore(Path.Combine(RootPath, "runs.db"));
            Projects = new ProjectStore(Runs.DatabasePath);
            Reporting = new ReportingStore(Path.Combine(RootPath, "reporting.db"));

            var owner = Security.CreateUserAccount(
                "Owner reporter",
                "ownerreporter",
                "salt",
                "hash");
            var viewer = Security.CreateUserAccount(
                "Read-only viewer",
                "readonlyviewer",
                "salt",
                "hash");
            OwnerId = owner.UserId;
            ViewerId = viewer.UserId;
            OrganizationId = Security.CreateOrganization(
                "Reporting organization",
                null,
                OwnerId).OrganizationId;
            Security.SetOrganizationMemberRoles(
                OrganizationId,
                ViewerId,
                [RbacRoles.Viewer],
                OwnerId);
            ProjectId = Projects.CreateInOrganization(
                "Reporting project",
                null,
                null,
                OwnerId,
                OrganizationId).ProjectId;

            var otherOrganization = Security.CreateOrganization(
                "Other organization",
                null,
                OwnerId);
            OtherProjectId = Projects.CreateInOrganization(
                "Other project",
                null,
                null,
                OwnerId,
                otherOrganization.OrganizationId).ProjectId;

            PublishReporting(Reporting, OrganizationId);

            Rbac = new RbacService(Security, Projects, Runs);
            var publications = new ReportPublicationService(Reporting);
            Triggers = new ReportTriggerService(Reporting, publications, Rbac);
            Handler = new ReportingWorkflowStepHandler(
                Triggers,
                Rbac,
                Projects,
                new FixedTimeProvider(Now));
        }

        private readonly TempDirectory _root;

        public string RootPath { get; }

        public SecurityStore Security { get; }

        public WorkflowRunStore Runs { get; }

        public ProjectStore Projects { get; }

        public ReportingStore Reporting { get; }

        public RbacService Rbac { get; }

        public ReportTriggerService Triggers { get; }

        public ReportingWorkflowStepHandler Handler { get; }

        public string OwnerId { get; }

        public string ViewerId { get; }

        public string OrganizationId { get; }

        public string ProjectId { get; }

        public string OtherProjectId { get; }

        public WorkflowRunService CreateService(IWorkflowStepRuntime runtime) =>
            new(
                Runs,
                new WorkflowPackageLoader(WorkflowStepTypeCatalog.Platform),
                runtime,
                hostSteps: new HostWorkflowStepRegistry([Handler]));

        public void Dispose() => _root.Dispose();

        private static void PublishReporting(ReportingStore store, string organizationId)
        {
            store.CreateTemplateDraft(
                new ReportTemplate(
                    ReportingSchemaVersions.Template,
                    organizationId,
                    "default-project",
                    1,
                    ReportDefinitionStatuses.Draft,
                    "Default project template",
                    new ReportPageSettings(),
                    new ReportTypography(["Segoe UI", "Arial", "sans-serif"]),
                    HeaderText: null,
                    FooterText: "Confidential report",
                    LogoAssetId: null,
                    AllowedBlocks: [ReportBlockKinds.Heading, ReportBlockKinds.Paragraph]),
                Now);
            store.PublishTemplateVersion(organizationId, "default-project", 1, Now);
            var parameters = new[]
            {
                new ReportParameterDefinition("period", ReportValueTypes.Text),
                new ReportParameterDefinition("count", ReportValueTypes.Integer),
                new ReportParameterDefinition("includeDraft", ReportValueTypes.Boolean),
            };
            store.CreateDefinitionDraft(
                new ReportDefinition(
                    ReportingSchemaVersions.Definition,
                    organizationId,
                    "client-status-report",
                    1,
                    ReportDefinitionStatuses.Draft,
                    "Client status report",
                    new ReportScope(ReportScopeKinds.Project),
                    [ReportFormats.Xlsx],
                    parameters,
                    [],
                    [new ReportSectionDefinition(ReportBlockKinds.Heading, Text: "Summary")],
                    new ReportTemplateReference("default-project", 1)),
                Now);
            store.PublishDefinitionVersion(
                organizationId,
                "client-status-report",
                1,
                Now);
            store.CreateDefinitionDraft(
                new ReportDefinition(
                    ReportingSchemaVersions.Definition,
                    organizationId,
                    "org-status",
                    1,
                    ReportDefinitionStatuses.Draft,
                    "Organization status report",
                    new ReportScope(ReportScopeKinds.Organization),
                    [ReportFormats.Xlsx],
                    parameters,
                    [],
                    [new ReportSectionDefinition(ReportBlockKinds.Heading, Text: "Summary")],
                    new ReportTemplateReference("default-project", 1)),
                Now);
            store.PublishDefinitionVersion(organizationId, "org-status", 1, Now);
        }
    }

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "storyforge-report-step-" + Guid.NewGuid().ToString("N"));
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
        }
    }
}
