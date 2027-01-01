using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using CronusFlow.App.Audit;
using CronusFlow.App.Security;
using CronusFlow.App.Web.Databases;
using CronusFlow.Conductor.Projects;
using CronusFlow.Conductor.Workflows;
using CronusFlow.Conductor.Workflows.Runs;
using CronusFlow.Core.Workflows;
using CronusFlow.Databases;

namespace CronusFlow.Tests;

/// <summary>
/// #1164 database.query@1.0.0 host workflow step. Tests use a synthetic local
/// SQLite source and the shared host-step seam; no external provider is used.
/// </summary>
[Collection("EfCorePersistenceSequential")]
public sealed class DatabaseWorkflowStepTests
{
    private static readonly DateTimeOffset Now =
        new(2026, 12, 28, 12, 0, 0, TimeSpan.Zero);

    private const string DefaultSql =
        "SELECT id, name FROM items WHERE category = :category ORDER BY id";

    [Fact]
    public void Step_type_and_package_validation_accept_only_saved_query_config()
    {
        var type = Assert.Single(
            WorkflowStepTypeCatalog.Platform.Definitions,
            item => item.Id == "database.query" && item.Version == "1.0.0");
        Assert.Equal("python", type.Execution.Runtime);
        Assert.Equal(["database-query"], type.Execution.Capabilities);
        Assert.True(
            WorkflowCapabilityCatalog.Platform.Supports("database-query", "1.0.0"));
        Assert.Contains(type.Inputs, port =>
            port.Name == "parameters" && port.Kind == WorkflowDataKind.Object && !port.Required);
        Assert.Contains(type.Outputs, port =>
            port.Name == "result" && port.Kind == WorkflowDataKind.Object && port.Required);
        Assert.Equal(
            ["connectionId", "queryId", "queryVersion", "rowLimit"],
            type.Configuration.Select(item => item.Name).ToArray());

        using var temp = new TempDirectory();
        var loader = new WorkflowPackageLoader(WorkflowStepTypeCatalog.Platform);
        var valid = loader.Load(CreatePackage(temp.Path, ValidConfig()));
        Assert.True(
            valid.IsValid,
            string.Join(Environment.NewLine, valid.Diagnostics.Select(item => item.Message)));
        Assert.DoesNotContain(
            "sql",
            valid.Package!.Steps.Single().Configuration.Keys,
            StringComparer.OrdinalIgnoreCase);

        AssertInvalid(
            loader,
            temp.Path,
            ValidConfig(extra: "sql: SELECT name FROM items"),
            WorkflowDiagnosticCodes.StepConfigUnknown);
        AssertInvalid(
            loader,
            temp.Path,
            ValidConfig(extra: "host: example.invalid"),
            WorkflowDiagnosticCodes.StepConfigUnknown);
        AssertInvalid(
            loader,
            temp.Path,
            ValidConfig(connectionId: "bad id"),
            WorkflowDiagnosticCodes.StepConfigType);
        AssertInvalid(
            loader,
            temp.Path,
            ValidConfig(queryId: "bad/id"),
            WorkflowDiagnosticCodes.StepConfigType);
        AssertInvalid(
            loader,
            temp.Path,
            ValidConfig(queryVersion: "0"),
            WorkflowDiagnosticCodes.StepConfigType);
        AssertInvalid(
            loader,
            temp.Path,
            ValidConfig(rowLimit: "1001"),
            WorkflowDiagnosticCodes.StepConfigType);
        AssertInvalid(
            loader,
            temp.Path,
            ValidConfig(includeQueryId: false),
            WorkflowDiagnosticCodes.StepConfigMissing);
        AssertInvalid(
            loader,
            temp.Path,
            ValidConfig(),
            WorkflowDiagnosticCodes.CapabilityMissing,
            includeCapability: false);
    }

    [Fact]
    public async Task Workflow_run_executes_saved_query_via_host_step_and_audits_safe_metadata()
    {
        using var fx = new Fixture();
        var queryId = fx.CreatePublishedQuery(
            projectId: fx.ProjectId);
        var package = LoadPackage(fx.RootPath, ValidConfig(queryId));
        var runtime = new CountingRuntime();
        var service = fx.CreateService(runtime);
        var runId = service.Start(
            package,
            Inputs("needle-param-value"),
            projectId: fx.ProjectId,
            initiatedByUserId: fx.OwnerId,
            organizationId: fx.Org);

        await service.ExecuteAsync(runId);

        Assert.True(
            fx.Runs.GetRun(runId)!.Status == WorkflowRunStatuses.Succeeded,
            fx.Runs.GetRun(runId)!.Error);
        Assert.Equal(0, runtime.Calls);
        var step = fx.Runs.GetStep(runId, "query")!;
        Assert.Equal(WorkflowRunStatuses.Succeeded, step.Status);
        var result = JsonNode.Parse(step.OutputsJson!)!["result"]!.AsObject();
        Assert.Equal(queryId, result["queryId"]!.GetValue<string>());
        Assert.Equal(1, result["queryVersion"]!.GetValue<int>());
        Assert.Equal("dbc_items", result["connectionId"]!.GetValue<string>());
        Assert.False(result["truncated"]!.GetValue<bool>());
        Assert.Equal(2, result["rowCount"]!.GetValue<int>());
        Assert.Equal(2, result["rows"]!.AsArray().Count);
        Assert.Equal(2, result["columns"]!.AsArray().Count);
        var firstRow = result["rows"]![0]!.AsObject();
        Assert.Equal(1L, firstRow["id"]!.GetValue<long>());
        Assert.Equal("row-secret-one", firstRow["name"]!.GetValue<string>());
        var column = result["columns"]![0]!.AsObject();
        Assert.Equal("id", column["name"]!.GetValue<string>());
        Assert.Equal("internal", column["sensitivity"]!.GetValue<string>());

        var serialized = step.OutputsJson!;
        Assert.DoesNotContain(DefaultSql, serialized, StringComparison.Ordinal);
        Assert.DoesNotContain("needle-param-value", serialized, StringComparison.Ordinal);
        Assert.DoesNotContain(fx.SourcePath, serialized, StringComparison.Ordinal);
        Assert.DoesNotContain("SELECT", serialized, StringComparison.OrdinalIgnoreCase);

        var events = fx.Audit.Service.Query(new AuditQuery(
            Category: DatabasesAuditEvents.DatabaseCategory,
            EventType: DatabasesAuditEvents.QueryExecuted,
            Limit: 50));
        var success = events.Items.Last(item =>
            item.Outcome == "success"
            && item.Metadata.ToString().Contains(queryId, StringComparison.Ordinal));
        var metadata = success.Metadata.GetRawText();
        Assert.Contains("\"use\":\"workflow\"", metadata, StringComparison.Ordinal);
        Assert.Contains("\"queryVersion\":1", metadata, StringComparison.Ordinal);
        Assert.Contains("\"rowCount\":2", metadata, StringComparison.Ordinal);
        Assert.Contains("\"actorClass\":\"human\"", metadata, StringComparison.Ordinal);
        Assert.DoesNotContain(DefaultSql, metadata, StringComparison.Ordinal);
        Assert.DoesNotContain("needle-param-value", metadata, StringComparison.Ordinal);
        Assert.DoesNotContain("row-secret-one", metadata, StringComparison.Ordinal);
        Assert.DoesNotContain(fx.SourcePath, metadata, StringComparison.Ordinal);

        Assert.DoesNotContain(
            "row-secret-one",
            File.ReadAllText(fx.Databases.DatabasePath, System.Text.Encoding.UTF8),
            StringComparison.Ordinal);
        using (var metadataDb = new SqliteConnection(
                   $"Data Source={fx.Databases.DatabasePath};Pooling=False"))
        {
            metadataDb.Open();
            using var command = metadataDb.CreateCommand();
            command.CommandText =
                "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND lower(name) LIKE '%result%';";
            Assert.Equal(0L, Convert.ToInt64(command.ExecuteScalar()));
        }
    }

    [Fact]
    public async Task Row_limit_truncation_and_workflow_sensitivity_rules_fail_closed()
    {
        using var fx = new Fixture();
        var queryId = fx.CreatePublishedQuery(
            projectId: fx.ProjectId);
        var package = LoadPackage(fx.RootPath, ValidConfig(queryId, rowLimit: "1"));
        var service = fx.CreateService(new CountingRuntime());
        var runId = service.Start(
            package,
            Inputs("needle-param-value"),
            projectId: fx.ProjectId,
            initiatedByUserId: fx.OwnerId,
            organizationId: fx.Org);

        await service.ExecuteAsync(runId);

        Assert.Equal(WorkflowRunStatuses.Succeeded, fx.Runs.GetRun(runId)!.Status);
        var result = JsonNode.Parse(fx.Runs.GetStep(runId, "query")!.OutputsJson!)!["result"]!;
        Assert.True(result["truncated"]!.GetValue<bool>());
        Assert.Equal(1, result["rowCount"]!.GetValue<int>());
        Assert.Single(result["rows"]!.AsArray());

        Assert.Throws<DatabaseValidationException>(() =>
            fx.CreatePublishedQuery(
                queryId: "dbq_confidential",
                allowedUses: ["workflow"],
                columns:
                [
                    new { name = "id", label = "id", type = "integer", sensitivity = "internal" },
                    new { name = "name", label = "name", type = "text", sensitivity = "confidential" },
                ],
                projectId: fx.ProjectId));

        var reportingQuery = fx.CreatePublishedQuery(
            queryId: "dbq_reporting_only",
            allowedUses: ["reporting"],
            columns:
            [
                new { name = "id", label = "id", type = "integer", sensitivity = "internal" },
                new { name = "name", label = "name", type = "text", sensitivity = "confidential" },
            ],
            projectId: fx.ProjectId);
        var denied = await fx.Handler.ExecuteAsync(
            Context(
                fx,
                initiatedByUserId: fx.OwnerId,
                executingServiceIdentityId: null,
                executingAgentId: null),
            WithConfig(package.Steps.Single().Configuration, "queryId", reportingQuery),
            Inputs("needle-param-value"));
        Assert.False(denied.Succeeded);
        Assert.Equal(DatabaseErrorCodes.QueryBlocked, denied.ErrorCode);
        Assert.Empty(denied.Outputs);
        Assert.DoesNotContain("row-secret-one", string.Join(" ", denied.Diagnostics));
    }

    [Fact]
    public async Task Human_service_and_agent_principal_precedence_is_enforced()
    {
        using var fx = new Fixture();
        var queryId = fx.CreatePublishedQuery(projectId: fx.ProjectId);
        var package = LoadPackage(fx.RootPath, ValidConfig(queryId));
        var config = package.Steps.Single().Configuration;
        var serviceId = fx.CreateServiceIdentity([RbacRoles.Manager]);
        var viewerServiceId = fx.CreateServiceIdentity([RbacRoles.Viewer]);

        var humanOwner = await fx.Handler.ExecuteAsync(
            Context(fx, initiatedByUserId: fx.OwnerId),
            config,
            Inputs("needle-param-value"));
        Assert.True(humanOwner.Succeeded, string.Join(" ", humanOwner.Diagnostics));

        var humanViewer = await fx.Handler.ExecuteAsync(
            Context(fx, initiatedByUserId: fx.ViewerId),
            config,
            Inputs("needle-param-value"));
        Assert.Equal(DatabaseErrorCodes.PrincipalDenied, humanViewer.ErrorCode);

        // The executing service identity is authoritative. A delegated viewer
        // human is provenance only and does not deny or widen the service.
        var serviceAllowed = await fx.Handler.ExecuteAsync(
            Context(
                fx,
                initiatedByUserId: fx.ViewerId,
                executingServiceIdentityId: serviceId),
            config,
            Inputs("needle-param-value"));
        Assert.True(serviceAllowed.Succeeded, string.Join(" ", serviceAllowed.Diagnostics));

        var serviceDenied = await fx.Handler.ExecuteAsync(
            Context(
                fx,
                initiatedByUserId: fx.OwnerId,
                executingServiceIdentityId: viewerServiceId),
            config,
            Inputs("needle-param-value"));
        Assert.Equal(DatabaseErrorCodes.PrincipalDenied, serviceDenied.ErrorCode);

        var agentDenied = await fx.Handler.ExecuteAsync(
            Context(fx, initiatedByUserId: fx.OwnerId, executingAgentId: "agent_worker"),
            config,
            Inputs("needle-param-value"));
        Assert.Equal(DatabaseErrorCodes.PrincipalDenied, agentDenied.ErrorCode);

        var agentWithServiceDenied = await fx.Handler.ExecuteAsync(
            Context(
                fx,
                initiatedByUserId: fx.OwnerId,
                executingServiceIdentityId: serviceId,
                executingAgentId: "agent_worker"),
            config,
            Inputs("needle-param-value"));
        Assert.Equal(DatabaseErrorCodes.PrincipalDenied, agentWithServiceDenied.ErrorCode);

        var missingPrincipal = await fx.Handler.ExecuteAsync(
            Context(fx, initiatedByUserId: null),
            config,
            Inputs("needle-param-value"));
        Assert.Equal(DatabaseErrorCodes.PrincipalDenied, missingPrincipal.ErrorCode);

        var serviceEvents = fx.Audit.Service.Query(new AuditQuery(
            Category: DatabasesAuditEvents.DatabaseCategory,
            EventType: DatabasesAuditEvents.QueryExecuted,
            Limit: 100));
        Assert.Contains(serviceEvents.Items, item =>
            item.Outcome == "success"
            && item.Metadata.GetRawText().Contains("\"actorClass\":\"service\"", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Retry_rechecks_connection_state_and_permissions()
    {
        using var fx = new Fixture();
        var queryId = fx.CreatePublishedQuery(projectId: fx.ProjectId);
        var package = LoadPackage(fx.RootPath, ValidConfig(queryId));
        var runtime = new CountingRuntime();
        var service = fx.CreateService(runtime);
        var connection = fx.Databases.GetConnection(fx.Org, "dbc_items")!;
        _ = fx.Databases.UpdateConnection(
            fx.Org,
            "dbc_items",
            new DatabaseConnectionUpdate(Status: DatabaseConnectionStatuses.Disabled),
            connection.Version,
            Now.AddSeconds(1));
        var runId = service.Start(
            package,
            Inputs("needle-param-value"),
            projectId: fx.ProjectId,
            initiatedByUserId: fx.OwnerId,
            organizationId: fx.Org);

        await service.ExecuteAsync(runId);

        Assert.Equal(WorkflowRunStatuses.Failed, fx.Runs.GetRun(runId)!.Status);
        Assert.Contains("database.disabled", DiagnosticCodes(fx.Runs.DatabasePath, runId));
        Assert.Equal(0, runtime.Calls);

        connection = fx.Databases.GetConnection(fx.Org, "dbc_items")!;
        _ = fx.Databases.UpdateConnection(
            fx.Org,
            "dbc_items",
            new DatabaseConnectionUpdate(Status: DatabaseConnectionStatuses.Active),
            connection.Version,
            Now.AddSeconds(2));
        _ = service.RetryStep(runId, "query");
        await service.ExecuteAsync(runId);

        Assert.Equal(WorkflowRunStatuses.Succeeded, fx.Runs.GetRun(runId)!.Status);
        Assert.Equal(2, fx.Runs.GetStepAttempts(runId).Count);
        Assert.Equal(0, runtime.Calls);
        var events = fx.Audit.Service.Query(new AuditQuery(
            Category: DatabasesAuditEvents.DatabaseCategory,
            EventType: DatabasesAuditEvents.QueryExecuted,
            Limit: 100));
        Assert.Equal(
            2,
            events.Items.Count(item =>
                item.Metadata.GetRawText().Contains(queryId, StringComparison.Ordinal)));

        using var revoked = new Fixture();
        var revokedQueryId = revoked.CreatePublishedQuery(projectId: revoked.ProjectId);
        var revokedPackage = LoadPackage(revoked.RootPath, ValidConfig(revokedQueryId));
        var revokedService = revoked.CreateService(new CountingRuntime());
        var revokedConnection = revoked.Databases.GetConnection(revoked.Org, "dbc_items")!;
        _ = revoked.Databases.UpdateConnection(
            revoked.Org,
            "dbc_items",
            new DatabaseConnectionUpdate(Status: DatabaseConnectionStatuses.Disabled),
            revokedConnection.Version,
            Now.AddSeconds(1));
        var revokedRunId = revokedService.Start(
            revokedPackage,
            Inputs("needle-param-value"),
            projectId: revoked.ProjectId,
            initiatedByUserId: revoked.ManagerId,
            organizationId: revoked.Org);
        await revokedService.ExecuteAsync(revokedRunId);
        Assert.Equal(WorkflowRunStatuses.Failed, revoked.Runs.GetRun(revokedRunId)!.Status);

        revoked.Security.SetOrganizationMemberRoles(
            revoked.Org,
            revoked.ManagerId,
            [RbacRoles.Viewer],
            revoked.OwnerId);
        revokedConnection = revoked.Databases.GetConnection(revoked.Org, "dbc_items")!;
        _ = revoked.Databases.UpdateConnection(
            revoked.Org,
            "dbc_items",
            new DatabaseConnectionUpdate(Status: DatabaseConnectionStatuses.Active),
            revokedConnection.Version,
            Now.AddSeconds(2));
        _ = revokedService.RetryStep(revokedRunId, "query");
        await revokedService.ExecuteAsync(revokedRunId);
        Assert.Equal(WorkflowRunStatuses.Failed, revoked.Runs.GetRun(revokedRunId)!.Status);
        Assert.Contains(
            "database.principal_denied",
            DiagnosticCodes(revoked.Runs.DatabasePath, revokedRunId));
    }

    [Fact]
    public async Task Project_scope_cross_organization_and_saved_query_errors_are_safe()
    {
        using var fx = new Fixture();
        var queryId = fx.CreatePublishedQuery(
            projectId: fx.OtherProjectId);
        var package = LoadPackage(fx.RootPath, ValidConfig(queryId));
        var service = fx.CreateService(new CountingRuntime());
        var runId = service.Start(
            package,
            Inputs("needle-param-value"),
            projectId: fx.ProjectId,
            initiatedByUserId: fx.OwnerId,
            organizationId: fx.Org);
        await service.ExecuteAsync(runId);
        Assert.Equal(WorkflowRunStatuses.Failed, fx.Runs.GetRun(runId)!.Status);
        Assert.Contains("database.precondition_failed", DiagnosticCodes(fx.Runs.DatabasePath, runId));

        var otherOrg = await fx.Handler.ExecuteAsync(
            Context(fx, organizationId: "org_other", initiatedByUserId: fx.OwnerId),
            package.Steps.Single().Configuration,
            Inputs("needle-param-value"));
        Assert.Equal(DatabaseErrorCodes.PrincipalDenied, otherOrg.ErrorCode);

        var missing = await fx.Handler.ExecuteAsync(
            Context(fx, initiatedByUserId: fx.OwnerId),
            WithConfig(package.Steps.Single().Configuration, "queryId", "dbq_missing"),
            Inputs("needle-param-value"));
        Assert.Equal(DatabaseErrorCodes.NotFound, missing.ErrorCode);

        var reportingOnly = fx.CreatePublishedQuery(
            queryId: "dbq_reporting_only",
            allowedUses: ["reporting"],
            projectId: fx.ProjectId);
        var blocked = await fx.Handler.ExecuteAsync(
            Context(fx, initiatedByUserId: fx.OwnerId),
            WithConfig(package.Steps.Single().Configuration, "queryId", reportingOnly),
            Inputs("needle-param-value"));
        Assert.Equal(DatabaseErrorCodes.QueryBlocked, blocked.ErrorCode);

        var orgWide = fx.CreatePublishedQuery(
            queryId: "dbq_org_wide");
        var orgWideResult = await fx.Handler.ExecuteAsync(
            Context(fx, initiatedByUserId: fx.OwnerId),
            WithConfig(package.Steps.Single().Configuration, "queryId", orgWide),
            Inputs("needle-param-value"));
        Assert.True(orgWideResult.Succeeded, string.Join(" ", orgWideResult.Diagnostics));
    }

    [Fact]
    public async Task Parameters_cancellation_timeout_and_config_fail_closed_without_leaks()
    {
        using var fx = new Fixture();
        var queryId = fx.CreatePublishedQuery(projectId: fx.ProjectId);
        var package = LoadPackage(fx.RootPath, ValidConfig(queryId));
        var config = package.Steps.Single().Configuration;
        var context = Context(fx, initiatedByUserId: fx.OwnerId);

        foreach (var invalidInputs in new Dictionary<string, JsonNode?>[]
                 {
                     new(StringComparer.Ordinal)
                     {
                         ["parameters"] = new JsonObject
                         {
                             ["category"] = new JsonObject { ["nested"] = "value" },
                         },
                     },
                     new(StringComparer.Ordinal)
                     {
                         ["parameters"] = new JsonObject { ["category"] = null },
                     },
                     new(StringComparer.Ordinal)
                     {
                         ["parameters"] = JsonValue.Create("not-an-object"),
                     },
                     new(StringComparer.Ordinal)
                     {
                         ["sql"] = JsonValue.Create("SELECT name FROM items"),
                     },
                 })
        {
            var invalid = await fx.Handler.ExecuteAsync(context, config, invalidInputs);
            Assert.False(invalid.Succeeded);
            Assert.Contains(
                invalid.ErrorCode,
                new[]
                {
                    DatabaseErrorCodes.ParameterInvalid,
                    DatabaseErrorCodes.ValidationFailed,
                });
        }

        var unknownParameter = await fx.Handler.ExecuteAsync(
            context,
            config,
            Inputs("needle-param-value", extra: "unknown"));
        Assert.Equal(DatabaseErrorCodes.ParameterInvalid, unknownParameter.ErrorCode);

        var injected = await fx.Handler.ExecuteAsync(
            context,
            config,
            Inputs("' OR 1=1 --"));
        Assert.True(injected.Succeeded, string.Join(" ", injected.Diagnostics));
        Assert.Equal(0, injected.Outputs["result"]!["rowCount"]!.GetValue<int>());

        var withSql = await fx.Handler.ExecuteAsync(
            context,
            WithConfig(config, "sql", "SELECT name FROM items"),
            Inputs("needle-param-value"));
        Assert.Equal(DatabaseErrorCodes.ValidationFailed, withSql.ErrorCode);

        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            fx.Handler.ExecuteAsync(
                context,
                config,
                Inputs("needle-param-value"),
                cancelled.Token));

        var heavy = fx.CreatePublishedQuery(
            queryId: "dbq_heavy",
            sql: "WITH RECURSIVE cnt(x) AS (SELECT id FROM items UNION ALL SELECT x + 1 FROM cnt WHERE x < 100000000) SELECT count(*) AS total FROM cnt",
            columns: [new { name = "total", label = "total", type = "integer", sensitivity = "internal" }],
            parameters: [],
            projectId: fx.ProjectId,
            timeoutSeconds: 1);
        var stopwatch = Stopwatch.StartNew();
        var timeout = await fx.Handler.ExecuteAsync(
            Context(fx, initiatedByUserId: fx.OwnerId),
            WithConfig(config, "queryId", heavy),
            new Dictionary<string, JsonNode?>(StringComparer.Ordinal));
        Assert.False(timeout.Succeeded);
        Assert.Equal(DatabaseErrorCodes.Deadline, timeout.ErrorCode);
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(10));
        Assert.DoesNotContain("SELECT", string.Join(" ", timeout.Diagnostics));
        Assert.DoesNotContain(fx.SourcePath, string.Join(" ", timeout.Diagnostics));
    }

    [Fact]
    public async Task Lease_loss_cancels_the_host_step_attempt_without_committing_output()
    {
        using var fx = new Fixture();
        var queryId = fx.CreatePublishedQuery(projectId: fx.ProjectId);
        var package = LoadPackage(fx.RootPath, ValidConfig(queryId));
        var blocking = new BlockingDatabaseHandler(fx.Handler);
        var service = fx.CreateService(
            new CountingRuntime(),
            new HostWorkflowStepRegistry([blocking]));
        var runId = service.Start(
            package,
            Inputs("needle-param-value"),
            projectId: fx.ProjectId,
            initiatedByUserId: fx.OwnerId,
            organizationId: fx.Org);
        var running = service.ExecuteAsync(runId);
        await blocking.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var takeover = DateTimeOffset.UtcNow.AddMinutes(20);
        Assert.True(fx.Runs.TryAcquireLease(
            runId,
            "takeover",
            takeover.AddMinutes(5),
            takeover));
        blocking.Release.TrySetResult();
        await running;

        var attempt = Assert.Single(fx.Runs.GetStepAttempts(runId));
        Assert.Equal(WorkflowRunStatuses.Cancelled, attempt.Status);
        Assert.Null(attempt.OutputsJson);
        Assert.Equal(WorkflowRunStatuses.Running, fx.Runs.GetRun(runId)!.Status);
        Assert.True(fx.Runs.ReleaseLease(runId, "takeover"));
    }

    private static Dictionary<string, JsonNode?> Inputs(
        string category,
        string? extra = null)
    {
        var parameters = new JsonObject { ["category"] = category };
        if (extra is not null)
        {
            parameters[extra] = "unexpected";
        }

        return new Dictionary<string, JsonNode?>(StringComparer.Ordinal)
        {
            ["parameters"] = parameters,
        };
    }

    private static HostWorkflowStepContext Context(
        Fixture fx,
        string? initiatedByUserId = null,
        string? executingServiceIdentityId = null,
        string? executingAgentId = null,
        string? organizationId = null) =>
        new(
            "run_test",
            "database-step-test",
            "1.0.0",
            "query",
            1,
            organizationId ?? fx.Org,
            fx.ProjectId,
            initiatedByUserId,
            executingServiceIdentityId,
            executingAgentId,
            Now,
            "trace-test");

    private static string ValidConfig(
        string? queryId = null,
        string? connectionId = "dbc_items",
        string? queryVersion = "1",
        string? rowLimit = "10",
        string? extra = null,
        bool includeQueryId = true)
    {
        var lines = new List<string>
        {
            $"      connectionId: {connectionId}",
        };
        if (includeQueryId)
        {
            lines.Add($"      queryId: {queryId ?? "dbq_items"}");
        }

        if (queryVersion is not null)
        {
            lines.Add($"      queryVersion: \"{queryVersion}\"");
        }

        if (rowLimit is not null)
        {
            lines.Add($"      rowLimit: \"{rowLimit}\"");
        }

        if (extra is not null)
        {
            lines.Add($"      {extra}");
        }

        return string.Join('\n', lines);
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

    private static WorkflowPackage LoadPackage(string root, string config)
    {
        var directory = CreatePackage(root, config);
        var loader = new WorkflowPackageLoader(WorkflowStepTypeCatalog.Platform);
        var loaded = loader.Load(directory);
        Assert.True(
            loaded.IsValid,
            string.Join(Environment.NewLine, loaded.Diagnostics.Select(item => item.Message)));
        return loaded.Package!;
    }

    private static string CreatePackage(
        string root,
        string config,
        bool includeCapability = true)
    {
        var directory = Path.Combine(root, "package-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(directory, "models"));
        File.WriteAllText(
            Path.Combine(directory, "models", "parameters.yaml"),
            """
            schema: storyforge.data-model/v1
            id: query-parameters
            name: Query parameters
            version: 1.0.0
            kind: object
            description: Synthetic saved-query parameters.
            fields:
              - name: category
                type: string
                required: false
                description: Category parameter.
            """);
        File.WriteAllText(
            Path.Combine(directory, "models", "result.yaml"),
            """
            schema: storyforge.data-model/v1
            id: query-result
            name: Query result
            version: 1.0.0
            kind: object
            description: Bounded saved-query result.
            fields:
              - name: queryId
                type: string
                required: true
                description: Saved-query identifier.
              - name: queryVersion
                type: integer
                required: true
                description: Saved-query version.
              - name: connectionId
                type: string
                required: true
                description: Connection identifier.
              - name: descriptorHash
                type: string
                required: true
                description: Descriptor hash.
              - name: columns
                type: array
                required: true
                description: Declared columns.
              - name: rows
                type: array
                required: true
                description: Bounded rows.
              - name: rowCount
                type: integer
                required: true
                description: Row count.
              - name: truncated
                type: boolean
                required: true
                description: Truncation flag.
              - name: byteCount
                type: integer
                required: true
                description: Result byte count.
              - name: durationMs
                type: integer
                required: true
                description: Safe duration.
            """);
        var capability = includeCapability
            ? "    - database-query@1.0.0\n"
            : string.Empty;
        File.WriteAllText(
            Path.Combine(directory, "workflow.yaml"),
            $$"""
            schema: storyforge.workflow/v2
            id: database-step-test
            name: Database step test
            version: 1.0.0
            description: Runs an approved saved query through the host step.
            runtime:
              contract: storyforge.workflow-runtime/v1
            requirements:
              capabilities:
            {{capability}}inputs:
              - name: parameters
                model: models/parameters.yaml
                required: false
                description: Optional typed query parameters.
            outputs:
              - name: result
                model: models/result.yaml
                from: query.result
            models:
              - path: models/parameters.yaml
              - path: models/result.yaml
            steps:
              - id: query
                uses: database.query@1.0.0
                description: Run the saved query.
                config:
            {{config}}
                inputs:
                  - name: parameters
                    model: models/parameters.yaml
                    from: inputs.parameters
                outputs:
                  - name: result
                    model: models/result.yaml
            """);
        return directory;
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
        Assert.Contains(
            result.Diagnostics,
            item => item.Code == code);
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

    private sealed class BlockingDatabaseHandler(DatabaseWorkflowStepHandler inner)
        : IHostWorkflowStepHandler
    {
        public TaskCompletionSource Started { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Release { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public string TypeId => inner.TypeId;

        public string TypeVersion => inner.TypeVersion;

        public async Task<HostWorkflowStepResult> ExecuteAsync(
            HostWorkflowStepContext context,
            IReadOnlyDictionary<string, string> configuration,
            IReadOnlyDictionary<string, JsonNode?> inputs,
            CancellationToken cancellationToken = default)
        {
            Started.TrySetResult();
            await Release.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            return await inner.ExecuteAsync(context, configuration, inputs, cancellationToken)
                .ConfigureAwait(false);
        }
    }

    private sealed class Fixture : IDisposable
    {
        public Fixture()
        {
            RootPath = Path.Combine(
                Path.GetTempPath(),
                "cronusflow-database-step-" + Guid.NewGuid().ToString("N"));
            SqliteRoot = Path.Combine(RootPath, "sources");
            Directory.CreateDirectory(SqliteRoot);
            SourcePath = Path.Combine(SqliteRoot, "sample.db");
            using (var source = new SqliteConnection(
                       $"Data Source={SourcePath};Pooling=False"))
            {
                source.Open();
                using var command = source.CreateCommand();
                command.CommandText = """
                    CREATE TABLE items (
                        id INTEGER PRIMARY KEY,
                        name TEXT NOT NULL,
                        category TEXT NOT NULL
                    );
                    INSERT INTO items (id, name, category) VALUES
                        (1, 'row-secret-one', 'needle-param-value'),
                        (2, 'row-secret-two', 'beta'),
                        (3, 'row-secret-three', 'needle-param-value');
                    """;
                command.ExecuteNonQuery();
            }

            Security = new SecurityStore(Path.Combine(RootPath, "app.db"));
            Runs = new WorkflowRunStore(Path.Combine(RootPath, "runs.db"));
            Projects = new ProjectStore(Runs.DatabasePath);
            Databases = PersistenceTestSupport.CreateDatabasesStore(Path.Combine(RootPath, "databases.db"));
            Audit = new AuditTrail(new AuditService(
                new AuditStore(Path.Combine(RootPath, "audit.db"))));

            var owner = Security.CreateUserAccount("Owner", "dbowner", "salt", "hash");
            var viewer = Security.CreateUserAccount("Viewer", "dbviewer", "salt", "hash");
            var manager = Security.CreateUserAccount("Manager", "dbmanager", "salt", "hash");
            OwnerId = owner.UserId;
            ViewerId = viewer.UserId;
            ManagerId = manager.UserId;
            Org = Security.CreateOrganization("Database step org", null, OwnerId).OrganizationId;
            Security.SetOrganizationMemberRoles(Org, ViewerId, [RbacRoles.Viewer], OwnerId);
            Security.SetOrganizationMemberRoles(Org, ManagerId, [RbacRoles.Manager], OwnerId);
            ProjectId = Projects.CreateInOrganization(
                "Database step project", null, null, OwnerId, Org).ProjectId;
            OtherProjectId = Projects.CreateInOrganization(
                "Other database project", null, null, OwnerId, Org).ProjectId;
            Rbac = new RbacService(Security, Projects);
            Policy = new DatabaseHostPolicy(
                [new DatabaseSqliteTarget("target_db", Org, SqliteRoot)],
                []);
            QueryService = DatabasesEndpoints.CreateQueryService(
                Databases,
                Rbac,
                Audit,
                new UnavailableDatabaseSecretVault(),
                Policy);
            Handler = new DatabaseWorkflowStepHandler(QueryService, Rbac);
            CreateConnection();
        }

        public string RootPath { get; }

        public string SqliteRoot { get; }

        public string SourcePath { get; }

        public string Org { get; }

        public string OwnerId { get; }

        public string ViewerId { get; }

        public string ManagerId { get; }

        public string ProjectId { get; }

        public string OtherProjectId { get; }

        public SecurityStore Security { get; }

        public WorkflowRunStore Runs { get; }

        public ProjectStore Projects { get; }

        public DatabasesStore Databases { get; }

        public AuditTrail Audit { get; }

        public RbacService Rbac { get; }

        public DatabaseHostPolicy Policy { get; }

        public DatabaseQueryService QueryService { get; }

        public DatabaseWorkflowStepHandler Handler { get; }

        public WorkflowRunService CreateService(
            IWorkflowStepRuntime runtime,
            IHostWorkflowStepRegistry? hostSteps = null) =>
            new(
                Runs,
                new WorkflowPackageLoader(WorkflowStepTypeCatalog.Platform),
                runtime,
                hostSteps: hostSteps ?? new HostWorkflowStepRegistry([Handler]));

        public string CreateServiceIdentity(IReadOnlyList<string> roles)
        {
            var identity = Security.CreateServiceIdentity(
                Org,
                "db-service-" + Guid.NewGuid().ToString("N")[..8],
                null,
                roles,
                OwnerId,
                "tok_" + Guid.NewGuid().ToString("N"),
                "sf_test",
                "hash_" + Guid.NewGuid().ToString("N"),
                ["read"],
                null);
            return identity.ServiceIdentityId;
        }

        public void CreateConnection(
            string connectionId = "dbc_items",
            IReadOnlyList<string>? allowedTables = null)
        {
            var config = DatabaseConnectionConfig.FromJson(
                JsonSerializer.SerializeToElement(new
                {
                    targetId = "target_db",
                    file = "sample.db",
                    allowedTables = allowedTables ?? ["main.items"],
                }),
                DatabaseEngines.Sqlite);
            Databases.CreateConnection(new DatabaseConnectionRecord(
                Org,
                connectionId,
                connectionId,
                DatabaseEngines.Sqlite,
                DatabaseConnectionStatuses.Active,
                config.CanonicalJson,
                null,
                1,
                null,
                Now,
                Now,
                null));
        }

        public string CreatePublishedQuery(
            string queryId = "dbq_items",
            string sql = DefaultSql,
            object[]? columns = null,
            object[]? parameters = null,
            string[]? allowedUses = null,
            string? projectId = null,
            int defaultRowLimit = 100,
            int maxRowLimit = 1000,
            int timeoutSeconds = 10,
            bool publish = true)
        {
            columns ??=
            [
                new { name = "id", label = "id", type = "integer", sensitivity = "internal" },
                new { name = "name", label = "name", type = "text", sensitivity = "internal" },
            ];
            parameters ??=
            [
                new { name = "category", type = "text", required = true, maxLength = 100 },
            ];
            var draft = new DatabaseQueryVersionDraft(
                sql,
                JsonSerializer.Serialize(parameters),
                JsonSerializer.Serialize(columns),
                JsonSerializer.Serialize(allowedUses ?? ["workflow"]),
                defaultRowLimit,
                maxRowLimit,
                timeoutSeconds);
            var query = Databases.CreateQueryWithDraft(
                new DatabaseSavedQueryRecord(
                    Org,
                    queryId,
                    queryId,
                    "dbc_items",
                    DatabaseQueryStatuses.Draft,
                    null,
                    projectId,
                    1,
                    Now,
                    Now,
                    null),
                draft,
                Now);
            if (publish)
            {
                var published = Databases.PublishVersion(
                    Org,
                    queryId,
                    1,
                    query.RowVersion,
                    Now.AddSeconds(1));
                Assert.NotNull(published);
            }

            return queryId;
        }

        public void Dispose()
        {
            try
            {
                Directory.Delete(RootPath, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "cronusflow-database-step-model-" + Guid.NewGuid().ToString("N"));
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
