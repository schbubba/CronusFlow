using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using StoryForge.App.Audit;
using StoryForge.App.Security;
using StoryForge.App.Web.Artifacts;
using StoryForge.App.Web.Databases;
using StoryForge.App.Web.Reporting;
using StoryForge.App.Web.Workflows;
using StoryForge.Conductor.Projects;
using StoryForge.Conductor.Workflows;
using StoryForge.Conductor.Workflows.Runs;
using StoryForge.Core.Organizations;
using StoryForge.Core.Projects;
using StoryForge.Core.Users;
using StoryForge.Core.Workflows;
using StoryForge.Databases;
using StoryForge.Operations;
using StoryForge.Reporting;
using StoryForge.Reporting.Audit;

namespace StoryForge.Tests;

/// <summary>
/// #1165 saved queries as dynamic reporting providers: dynamic catalog,
/// descriptor pinning, permission matrix, type/parameter mapping, caps,
/// preview/generation and safe failures/audit.
/// </summary>
[Collection("EfCorePersistenceSequential")]
public sealed class ReportingDatabaseProviderTests
{
    private static readonly DateTimeOffset Now =
        new(2026, 12, 28, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset AsOf =
        new(2026, 12, 25, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Dynamic_catalog_exposes_only_authorized_active_reporting_queries()
    {
        using var fx = new Fixture();
        var projectA = fx.CreateProject("Project A");
        var projectB = fx.CreateProject("Project B");
        fx.CreateConnection();
        var items = fx.CreatePublishedQuery(
            "dbq_items",
            "SELECT id, name, status, created_at FROM items WHERE status = :status AND id >= :min_id ORDER BY id",
            columns:
            [
                Column("id", "integer"),
                Column("name", "text"),
                Column("status", "text", sensitivity: "confidential"),
                Column("created_at", "timestamp"),
            ],
            parameters:
            [
                new { name = "status", type = "text", required = true, maxLength = 20 },
                new { name = "min_id", type = "integer", required = false, defaultValue = "0" },
            ],
            allowedUses: ["reporting"],
            maxRowLimit: 2000,
            defaultRowLimit: 50,
            timeoutSeconds: 8);
        var projectQuery = fx.CreatePublishedQuery(
            "dbq_project",
            "SELECT id, name FROM items ORDER BY id",
            columns: [Column("id", "integer"), Column("name", "text")],
            allowedUses: ["reporting"],
            projectId: projectA.ProjectId);
        var otherProjectQuery = fx.CreatePublishedQuery(
            "dbq_other_project",
            "SELECT id, name FROM items ORDER BY id",
            columns: [Column("id", "integer"), Column("name", "text")],
            allowedUses: ["reporting"],
            projectId: projectB.ProjectId);
        _ = fx.CreatePublishedQuery(
            "dbq_workflow",
            "SELECT id, name FROM items ORDER BY id",
            columns: [Column("id", "integer"), Column("name", "text")],
            allowedUses: ["workflow"]);
        var draftQuery = fx.CreateQueryWithDraft(
            "dbq_draft",
            "SELECT id, name FROM items ORDER BY id",
            [Column("id", "integer"), Column("name", "text")]);
        var archived = fx.CreatePublishedQuery(
            "dbq_archived",
            "SELECT id, name FROM items ORDER BY id",
            columns: [Column("id", "integer"), Column("name", "text")],
            allowedUses: ["reporting"]);
        var archivedRow = fx.Store.GetQuery(Fixture.Org, archived.Query.QueryId)!;
        _ = fx.Store.ArchiveQuery(Fixture.Org, archived.Query.QueryId, archivedRow.RowVersion, Now.AddMinutes(1));

        fx.CreateConnection("dbc_disabled");
        _ = fx.CreatePublishedQuery(
            "dbq_disabled_connection",
            "SELECT id, name FROM items ORDER BY id",
            columns: [Column("id", "integer"), Column("name", "text")],
            allowedUses: ["reporting"],
            connectionId: "dbc_disabled");
        var disabledConnection = fx.Store.GetConnection(Fixture.Org, "dbc_disabled")!;
        _ = fx.Store.UpdateConnection(
            Fixture.Org,
            "dbc_disabled",
            new DatabaseConnectionUpdate(Status: DatabaseConnectionStatuses.Disabled),
            disabledConnection.Version,
            Now.AddMinutes(2));

        var ownerCatalog = fx.CreateCatalog(fx.Owner);
        var organizationCatalog = ownerCatalog.Resolve(Fixture.Org, projectId: null);
        var organizationIds = organizationCatalog.Datasets
            .Select(dataset => dataset.Id)
            .ToArray();
        Assert.Contains("database.dbq_items", organizationIds);
        Assert.DoesNotContain("database.dbq_project", organizationIds);
        Assert.DoesNotContain("database.dbq_other_project", organizationIds);
        Assert.DoesNotContain("database.dbq_workflow", organizationIds);
        Assert.DoesNotContain("database.dbq_draft", organizationIds);
        Assert.DoesNotContain("database.dbq_archived", organizationIds);
        Assert.DoesNotContain("database.dbq_disabled_connection", organizationIds);
        _ = draftQuery;
        Assert.Contains("operations.summary", organizationIds);

        var descriptor = organizationCatalog.FindDataset("database.dbq_items")!;
        Assert.Equal("Items by status", descriptor.Label);
        Assert.Equal(1, descriptor.QueryVersion);
        Assert.Equal(items.Version.DescriptorHash, descriptor.DescriptorHash);
        Assert.Equal("dbq_items", descriptor.SourceId);
        Assert.Null(descriptor.ProjectId);
        Assert.Equal(50, descriptor.DefaultRowLimit);
        Assert.Equal(2000, descriptor.MaxRowLimit);
        var created = descriptor.Fields.Single(field => field.Name == "created_at");
        Assert.Equal(ReportValueTypes.DateTime, created.ValueType);
        var status = descriptor.Fields.Single(field => field.Name == "status");
        Assert.Equal(ReportSensitivities.Confidential, status.Sensitivity);
        Assert.True(status.Reportable);
        var statusParameter = descriptor.Parameters.Single(parameter => parameter.Name == "status");
        Assert.Equal(ReportValueTypes.Text, statusParameter.Type);
        Assert.True(statusParameter.Required);
        Assert.Equal(20, statusParameter.MaxLength);
        var minId = descriptor.Parameters.Single(parameter => parameter.Name == "min_id");
        Assert.Equal(ReportValueTypes.Integer, minId.Type);
        Assert.False(minId.Required);
        Assert.Equal("0", minId.DefaultValue);

        // Restricted columns stay metadata-only and are never reportable.
        var restricted = ReportingDatabaseDescriptorSupport.BuildDescriptor(
            items.Query,
            items.Version,
            items.Connection,
            new DatabaseQueryDescriptor(
                [],
                [new DatabaseColumnDefinition("secure", "Secure", "text", "restricted", 100)],
                ["reporting"],
                50,
                100,
                5,
                new string('a', 64)));
        Assert.False(restricted.Fields.Single().Reportable);
        Assert.Equal(ReportSensitivities.Restricted, restricted.Fields.Single().Sensitivity);

        var serialized = JsonSerializer.Serialize(organizationCatalog);
        Assert.DoesNotContain("FROM items", serialized, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("SELECT id", serialized, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("sample.db", serialized, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(fx.SqliteRoot, serialized, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("target_local", serialized, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("dbc_items", serialized, StringComparison.OrdinalIgnoreCase);

        var projectCatalogA = ownerCatalog.Resolve(Fixture.Org, projectA.ProjectId);
        var projectIdsA = projectCatalogA.Datasets.Select(dataset => dataset.Id).ToArray();
        Assert.Contains("database.dbq_items", projectIdsA);
        Assert.Contains("database.dbq_project", projectIdsA);
        Assert.DoesNotContain("database.dbq_other_project", projectIdsA);
        Assert.Equal(
            projectA.ProjectId,
            projectCatalogA.FindDataset("database.dbq_project")!.ProjectId);

        var projectCatalogB = ownerCatalog.Resolve(Fixture.Org, projectB.ProjectId);
        var projectIdsB = projectCatalogB.Datasets.Select(dataset => dataset.Id).ToArray();
        Assert.Contains("database.dbq_items", projectIdsB);
        Assert.Contains("database.dbq_other_project", projectIdsB);
        Assert.DoesNotContain("database.dbq_project", projectIdsB);

        // Static providers keep their catalog entries and behavior.
        Assert.Equal(10, fx.CreateProviders(fx.Owner).Catalog.Datasets.Count);

        // A role without databases.execute never sees saved-query providers.
        var viewer = fx.CreateOrganizationUser("Viewer", RbacRoles.Viewer);
        var viewerCatalog = fx.CreateCatalog(viewer).Resolve(Fixture.Org, projectId: null);
        Assert.DoesNotContain(
            viewerCatalog.Datasets,
            dataset => dataset.Id.StartsWith("database.", StringComparison.Ordinal));
        var viewerProviders = fx.CreateProviders(viewer);
        var viewerError = Assert.Throws<ReportingValidationException>(() =>
            viewerProviders.Resolve(
                "database.dbq_items",
                ProviderRequest(
                    Fixture.Org,
                    projectId: null,
                    status: "open",
                    minId: "0",
                    queryVersion: 1,
                    descriptorHash: items.Version.DescriptorHash)));
        Assert.Equal(ReportingErrorCodes.GenerationForbidden, viewerError.Code);
        Assert.DoesNotContain("SELECT", viewerError.Message, StringComparison.OrdinalIgnoreCase);

        var manager = fx.CreateOrganizationUser("Manager", RbacRoles.Manager);
        var managerCatalog = fx.CreateCatalog(manager).Resolve(Fixture.Org, projectId: null);
        Assert.Contains(
            managerCatalog.Datasets,
            dataset => dataset.Id == "database.dbq_items");

        // Service and agent principals are rejected for saved-query access.
        foreach (var rejected in new[]
                 {
                     new RbacPrincipal(RbacPrincipal.ServiceType, "svc_missing"),
                     new RbacPrincipal(
                         RbacPrincipal.ServiceType,
                         "svc_missing",
                         AgentId: "agent_missing"),
                 })
        {
            var rejectedProviders = fx.CreateProviders(rejected);
            var rejectedError = Assert.Throws<ReportingValidationException>(() =>
                rejectedProviders.Resolve(
                    "database.dbq_items",
                    ProviderRequest(
                        Fixture.Org,
                        projectId: null,
                        status: "open",
                        minId: "0",
                        queryVersion: 1,
                        descriptorHash: items.Version.DescriptorHash)));
            Assert.Equal(ReportingErrorCodes.GenerationForbidden, rejectedError.Code);
        }

        // Cross-organization access fails closed.
        var crossOrg = Assert.Throws<ReportingValidationException>(() =>
            fx.CreateProviders(fx.Owner).Resolve(
                "database.dbq_items",
                ProviderRequest(
                    "org_other",
                    projectId: null,
                    status: "open",
                    minId: "0",
                    queryVersion: 1,
                    descriptorHash: items.Version.DescriptorHash)));
        Assert.Equal(ReportingErrorCodes.GenerationForbidden, crossOrg.Code);

        // Disabled connections, archived queries and project mismatches fail closed.
        var disabledError = Assert.Throws<ReportingValidationException>(() =>
            fx.CreateProviders(fx.Owner).Resolve(
                "database.dbq_disabled_connection",
                ProviderRequest(
                    Fixture.Org,
                    projectId: null,
                    queryVersion: 1,
                    descriptorHash: fx.Store.GetVersion(Fixture.Org, "dbq_disabled_connection", 1)!.DescriptorHash)));
        Assert.Equal(ReportingErrorCodes.ProviderChanged, disabledError.Code);
        var archivedError = Assert.Throws<ReportingValidationException>(() =>
            fx.CreateProviders(fx.Owner).Resolve(
                "database.dbq_archived",
                ProviderRequest(
                    Fixture.Org,
                    projectId: null,
                    queryVersion: 1,
                    descriptorHash: fx.Store.GetVersion(Fixture.Org, "dbq_archived", 1)!.DescriptorHash)));
        Assert.Equal(ReportingErrorCodes.ProviderChanged, archivedError.Code);
        var mismatch = Assert.Throws<ReportingValidationException>(() =>
            fx.CreateProviders(fx.Owner).Resolve(
                "database.dbq_project",
                ProviderRequest(
                    Fixture.Org,
                    projectId: projectB.ProjectId,
                    queryVersion: 1,
                    descriptorHash: fx.Store.GetVersion(Fixture.Org, "dbq_project", 1)!.DescriptorHash)));
        Assert.Equal(ReportingErrorCodes.ProviderChanged, mismatch.Code);
        _ = projectQuery;
        _ = otherProjectQuery;
    }

    [Fact]
    public void Publication_pins_version_and_hash_and_rejects_stale_or_mismatched_bindings()
    {
        using var fx = new Fixture();
        var project = fx.CreateProject("Report project");
        fx.CreateConnection();
        var query = fx.CreatePublishedQuery(
            "dbq_report",
            "SELECT id, name, status, created_at FROM items WHERE status = :status ORDER BY id",
            columns:
            [
                Column("id", "integer"),
                Column("name", "text"),
                Column("status", "text", sensitivity: "confidential"),
                Column("created_at", "timestamp"),
            ],
            parameters:
            [
                new { name = "status", type = "text", required = true, maxLength = 20 },
            ],
            allowedUses: ["reporting"]);
        fx.PublishTemplate();
        var publications = new ReportPublicationService(fx.Reporting);
        var resolver = fx.CreateCatalog(fx.Owner);

        var definition = ReportDefinition(
            project.ProjectId,
            "db-report",
            version: 0,
            providerId: "database.dbq_report",
            new ReportParameterDefinition("status", ReportValueTypes.Text, Required: true));

        var created = publications.CreateDefinitionDraft(definition, Now, resolver);
        var binding = Assert.Single(created.Definition.Bindings);
        Assert.Equal("database.dbq_report", binding.Provider);
        Assert.Equal(1, binding.QueryVersion);
        Assert.Equal(query.Version.DescriptorHash, binding.DescriptorHash);
        var storedDraft = fx.Reporting.GetDefinitionVersion(
            Fixture.Org,
            "db-report",
            created.Definition.Version)!;
        Assert.Equal(1, storedDraft.Definition.Bindings[0].QueryVersion);
        Assert.Equal(
            query.Version.DescriptorHash,
            storedDraft.Definition.Bindings[0].DescriptorHash);

        var published = publications.PublishDefinition(
            Fixture.Org,
            "db-report",
            created.Definition.Version,
            Now.AddMinutes(1),
            resolver)!;
        Assert.Equal(ReportDefinitionStatuses.Published, published.Definition.Status);
        Assert.Equal(1, published.Definition.Bindings[0].QueryVersion);

        // A definition draft pinned to version 1 becomes stale once version 2 is published.
        var staleDraft = publications.CreateDefinitionDraft(
            definition with { Version = 0 },
            Now.AddMinutes(2),
            resolver);
        Assert.Equal(1, staleDraft.Definition.Bindings[0].QueryVersion);
        fx.PublishNewQueryVersion(
            "dbq_report",
            "SELECT id, name, status, created_at, note FROM items WHERE status = :status ORDER BY id",
            columns:
            [
                Column("id", "integer"),
                Column("name", "text"),
                Column("status", "text", sensitivity: "confidential"),
                Column("created_at", "timestamp"),
                Column("note", "text"),
            ],
            parameters:
            [
                new { name = "status", type = "text", required = true, maxLength = 20 },
            ],
            allowedUses: ["reporting"]);
        var version2 = fx.Store.GetVersion(Fixture.Org, "dbq_report", 2)!;
        Assert.NotEqual(query.Version.DescriptorHash, version2.DescriptorHash);
        var staleError = Assert.Throws<ReportingValidationException>(() =>
            publications.PublishDefinition(
                Fixture.Org,
                "db-report",
                staleDraft.Definition.Version,
                Now.AddMinutes(3),
                resolver));
        Assert.Equal(ReportingErrorCodes.ProviderChanged, staleError.Code);

        // An explicitly mismatched pin is rejected before persistence.
        var mismatched = definition with
        {
            ReportKey = "db-report-mismatch",
            Version = 0,
            Bindings =
            [
                new ReportBinding(
                    "items",
                    "database.dbq_report",
                    new Dictionary<string, string?> { ["status"] = "param.status" },
                    QueryVersion: 1,
                    DescriptorHash: query.Version.DescriptorHash),
            ],
        };
        var mismatchError = Assert.Throws<ReportingValidationException>(() =>
            publications.CreateDefinitionDraft(mismatched, Now.AddMinutes(4), resolver));
        Assert.Equal(ReportingErrorCodes.ProviderChanged, mismatchError.Code);

        // Static providers cannot carry version pins.
        var staticPinError = Assert.Throws<ReportingValidationException>(() =>
            publications.CreateDefinitionDraft(
                definition with
                {
                    ReportKey = "static-pinned",
                    Version = 0,
                    Bindings =
                    [
                        new ReportBinding(
                            "summary",
                            "operations.summary",
                            new Dictionary<string, string?>(),
                            QueryVersion: 1,
                            DescriptorHash: query.Version.DescriptorHash),
                    ],
                    Sections =
                    [
                        new ReportSectionDefinition(ReportBlockKinds.Heading, Text: "Static"),
                        new ReportSectionDefinition(
                            ReportBlockKinds.Table,
                            Title: "Summary",
                            BindingId: "summary",
                            Columns: ["key", "label"]),
                    ],
                },
                Now.AddMinutes(5),
                resolver));
        Assert.NotEqual(ReportingErrorCodes.ProviderChanged, staticPinError.Code);

        // Type mismatch and missing required parameter bindings are rejected.
        var typeMismatch = definition with
        {
            ReportKey = "db-report-type-mismatch",
            Version = 0,
            Parameters = [new ReportParameterDefinition("status", ReportValueTypes.Integer, Required: true)],
        };
        var typeError = Assert.Throws<ReportingValidationException>(() =>
            publications.CreateDefinitionDraft(typeMismatch, Now.AddMinutes(6), resolver));
        Assert.Equal("report.parameter.invalid", typeError.Code);
        var missingBinding = definition with
        {
            ReportKey = "db-report-missing-binding",
            Version = 0,
            Bindings =
            [
                new ReportBinding(
                    "items",
                    "database.dbq_report",
                    new Dictionary<string, string?>()),
            ],
        };
        var missingError = Assert.Throws<ReportingValidationException>(() =>
            publications.CreateDefinitionDraft(missingBinding, Now.AddMinutes(7), resolver));
        Assert.Equal("report.parameter.invalid", missingError.Code);

        // The published old definition remains pinned to version 1 and fails closed at resolution.
        var oldResolve = Assert.Throws<ReportingValidationException>(() =>
            fx.CreateProviders(fx.Owner).Resolve(
                "database.dbq_report",
                ProviderRequest(
                    Fixture.Org,
                    project.ProjectId,
                    status: "OPEN_SECRET",
                    queryVersion: 1,
                    descriptorHash: query.Version.DescriptorHash)));
        Assert.Equal(ReportingErrorCodes.ProviderChanged, oldResolve.Code);
    }

    [Fact]
    public void Provider_executes_typed_parameters_projects_fields_caps_truncation_and_audits()
    {
        using var fx = new Fixture();
        fx.CreateConnection();
        var query = fx.CreatePublishedQuery(
            "dbq_items_by_status",
            "SELECT id, name, status, created_at FROM items WHERE status = :status AND id >= :min_id ORDER BY id",
            columns:
            [
                Column("id", "integer"),
                Column("name", "text"),
                Column("status", "text", sensitivity: "confidential"),
                Column("created_at", "timestamp"),
            ],
            parameters:
            [
                new { name = "status", type = "text", required = true, maxLength = 20 },
                new { name = "min_id", type = "integer", required = false, defaultValue = "0" },
            ],
            allowedUses: ["reporting"]);
        var providers = fx.CreateProviders(fx.Owner);
        var request = ProviderRequest(
            Fixture.Org,
            projectId: null,
            status: "OPEN_SECRET",
            minId: "2",
            queryVersion: 1,
            descriptorHash: query.Version.DescriptorHash);
        var dataset = providers.Resolve("database.dbq_items_by_status", request);
        Assert.Equal("database.dbq_items_by_status", dataset.ProviderId);
        Assert.Equal(["id", "name", "created_at"], dataset.Columns.Select(column => column.Name).ToArray());
        Assert.Equal(2, dataset.ReturnedRowCount);
        Assert.False(dataset.Truncated);
        var first = dataset.Rows[0];
        Assert.Equal(ReportValueTypes.Integer, first.Cells[0].Type);
        Assert.Equal(2m, first.Cells[0].Number);
        Assert.Equal("Beta", first.Cells[1].Text);
        Assert.Equal(ReportValueTypes.DateTime, first.Cells[2].Type);
        Assert.NotNull(first.Cells[2].Timestamp);
        var source = Assert.Single(dataset.SourceReferences);
        Assert.Equal("database", source.SourceType);
        Assert.Equal("dbq_items_by_status", source.SourceId);
        Assert.Equal("1", source.SourceVersion);
        Assert.Equal("database.dbq_items_by_status", source.ProviderId);
        Assert.Equal(Fixture.Org, source.OrganizationId);
        Assert.Null(source.ProjectId);
        Assert.Equal(query.Version.DescriptorHash, source.SnapshotHash);
        Assert.Equal(AsOf, source.AsOf);

        // Confidential values are removed unless explicitly granted.
        var datasetJson = JsonSerializer.Serialize(dataset);
        Assert.DoesNotContain("OPEN_SECRET", datasetJson, StringComparison.Ordinal);
        Assert.DoesNotContain("CLOSED_SECRET", datasetJson, StringComparison.Ordinal);
        Assert.DoesNotContain(dataset.Columns, column => column.Name == "status");

        var granted = providers.Resolve(
            "database.dbq_items_by_status",
            request with
            {
                GrantedConfidentialFields = new HashSet<string>(["status"]),
            });
        Assert.Contains(granted.Columns, column => column.Name == "status");
        Assert.Equal(
            "OPEN_SECRET",
            granted.Rows[0].Cells[granted.Columns.ToList().FindIndex(column => column.Name == "status")].Text);

        // Missing, unknown and ill-typed parameters fail safely.
        foreach (var badRequest in new[]
                 {
                     request with
                     {
                         Parameters = new Dictionary<string, string?>(),
                     },
                     request with
                     {
                         Parameters = new Dictionary<string, string?>
                         {
                             ["status"] = "OPEN_SECRET",
                             ["min_id"] = "not-an-integer",
                         },
                     },
                     request with
                     {
                         Parameters = new Dictionary<string, string?>
                         {
                             ["status"] = "OPEN_SECRET",
                             ["extra"] = "x",
                         },
                     },
                     request with
                     {
                         Parameters = new Dictionary<string, string?>
                         {
                             ["status"] = "x' OR 1=1 --",
                             ["min_id"] = "0",
                         },
                     },
                 })
        {
            try
            {
                var bad = providers.Resolve("database.dbq_items_by_status", badRequest);
                if (badRequest.Parameters?["status"] == "x' OR 1=1 --")
                {
                    Assert.Empty(bad.Rows);
                }
                else
                {
                    Assert.Fail(
                        "An invalid parameter request was accepted: "
                        + JsonSerializer.Serialize(badRequest.Parameters));
                }
            }
            catch (ReportingValidationException exception)
            {
                Assert.Equal("report.parameter.invalid", exception.Code);
                Assert.DoesNotContain("OPEN_SECRET", exception.Message, StringComparison.Ordinal);
                Assert.DoesNotContain("x' OR 1=1", exception.Message, StringComparison.Ordinal);
            }
        }

        // Row limit truncates and keeps truthful total/truncated metadata.
        var truncated = providers.Resolve(
            "database.dbq_items_by_status",
            request with { RowLimit = 1 });
        Assert.Equal(1, truncated.ReturnedRowCount);
        Assert.Equal(2, truncated.TotalRowCount);
        Assert.True(truncated.Truncated);
        Assert.Equal(1, truncated.SourceReferences[0].RowCount);

        // Timestamp parameter mapping and query execution.
        var byTime = fx.CreatePublishedQuery(
            "dbq_items_since",
            "SELECT id, name FROM items WHERE created_at >= :since ORDER BY id",
            columns: [Column("id", "integer"), Column("name", "text")],
            parameters:
            [
                new { name = "since", type = "timestamp", required = true },
            ],
            allowedUses: ["reporting"]);
        var sinceDescriptor = providers.CatalogFor(Fixture.Org, projectId: null)
            .FindDataset("database.dbq_items_since")!;
        Assert.Equal(ReportValueTypes.DateTime, sinceDescriptor.Parameters.Single().Type);
        var sinceResult = providers.Resolve(
            "database.dbq_items_since",
            ProviderRequest(
                Fixture.Org,
                projectId: null,
                since: "2026-12-02T00:00:00Z",
                queryVersion: 1,
                descriptorHash: byTime.Version.DescriptorHash));
        Assert.All(
            sinceResult.Rows,
            row => Assert.True(
                row.Cells[0].Number >= 2m,
                "Timestamp-bound rows should be filtered by the typed parameter."));

        // Pre-projection cell cap fails with a safe limit error.
        var longQuery = fx.CreatePublishedQuery(
            "dbq_long_text",
            "SELECT id, note FROM long_items ORDER BY id",
            columns:
            [
                Column("id", "integer"),
                Column("note", "text", maxTextLength: 5),
            ],
            allowedUses: ["reporting"]);
        var limitError = Assert.Throws<ReportingValidationException>(() =>
            providers.Resolve(
                "database.dbq_long_text",
                ProviderRequest(
                    Fixture.Org,
                    projectId: null,
                    queryVersion: 1,
                    descriptorHash: longQuery.Version.DescriptorHash)));
        Assert.Equal(ReportingErrorCodes.LimitExceeded, limitError.Code);
        Assert.DoesNotContain("LONGVALUE", limitError.Message, StringComparison.Ordinal);

        // Audit has safe metadata only: no SQL, parameter values or row values.
        var events = fx.AuditStore.Query(new AuditQuery(
            EventType: DatabasesAuditEvents.QueryExecuted,
            Limit: 100)).Items;
        Assert.NotEmpty(events);
        var auditText = JsonSerializer.Serialize(events);
        Assert.DoesNotContain("OPEN_SECRET", auditText, StringComparison.Ordinal);
        Assert.DoesNotContain("Beta", auditText, StringComparison.Ordinal);
        Assert.DoesNotContain("SELECT id", auditText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("sample.db", auditText, StringComparison.OrdinalIgnoreCase);
        var success = events.First(item =>
            item.Target?.Id == "dbq_items_by_status"
            && item.Outcome == "success");
        var metadata = success.Metadata;
        Assert.Equal("reporting", metadata.GetProperty("use").GetString());
        Assert.Equal("dbq_items_by_status", metadata.GetProperty("queryId").GetString());
        Assert.Equal(1, metadata.GetProperty("queryVersion").GetInt32());
        Assert.False(metadata.TryGetProperty("parameters", out _));
        Assert.False(metadata.TryGetProperty("sqlText", out _));
        Assert.False(metadata.TryGetProperty("rows", out _));
        _ = query;
    }

    [Fact]
    public void Preview_and_generation_use_pinned_database_provider_and_safe_lineage()
    {
        using var fx = new Fixture();
        var project = fx.CreateProject("Report project");
        var otherProject = fx.CreateProject("Other project");
        fx.CreateConnection();
        var query = fx.CreatePublishedQuery(
            "dbq_project_report",
            "SELECT id, name, status, created_at FROM items WHERE status = :status AND created_at >= :since ORDER BY id",
            columns:
            [
                Column("id", "integer"),
                Column("name", "text"),
                Column("status", "text", sensitivity: "confidential"),
                Column("created_at", "timestamp"),
            ],
            parameters:
            [
                new { name = "status", type = "text", required = true, maxLength = 20 },
                new { name = "since", type = "timestamp", required = true },
            ],
            allowedUses: ["reporting"],
            projectId: project.ProjectId);
        fx.PublishTemplate();
        var publications = new ReportPublicationService(fx.Reporting);
        var resolver = fx.CreateCatalog(fx.Owner);
        var created = publications.CreateDefinitionDraft(
            ReportDefinition(
                project.ProjectId,
                "db-report-project",
                version: 0,
                providerId: "database.dbq_project_report",
                new ReportParameterDefinition("status", ReportValueTypes.Text, Required: true),
                new ReportParameterDefinition("since", "timestamp", Required: true)),
            Now,
            resolver);
        Assert.Equal(1, created.Definition.Bindings[0].QueryVersion);
        Assert.Equal(query.Version.DescriptorHash, created.Definition.Bindings[0].DescriptorHash);
        _ = publications.PublishDefinition(
            Fixture.Org,
            "db-report-project",
            created.Definition.Version,
            Now.AddMinutes(1),
            resolver);

        var service = fx.CreateGenerationService();
        var parameters = new Dictionary<string, string?>
        {
            ["status"] = "OPEN_SECRET",
            ["since"] = "2026-12-02T00:00:00Z",
        };
        var preview = service.Preview(
            fx.Owner,
            Fixture.Org,
            project.ProjectId,
            new ReportPreviewRequestDto(
                "db-report-project",
                1,
                "default-project",
                1,
                parameters,
                AsOf,
                "UTC",
                "en-US"));
        var previewDataset = Assert.Single(preview.Datasets);
        Assert.Equal("database.dbq_project_report", previewDataset.ProviderId);
        Assert.Equal("DB report project", previewDataset.Label);
        Assert.Equal(
            ["id", "name", "created_at"],
            previewDataset.Columns.Select(column => column.Name).ToArray());
        Assert.Equal(2, previewDataset.ReturnedRowCount);
        var previewJson = JsonSerializer.Serialize(preview);
        Assert.DoesNotContain("OPEN_SECRET", previewJson, StringComparison.Ordinal);
        Assert.DoesNotContain("CLOSED_SECRET", previewJson, StringComparison.Ordinal);
        Assert.DoesNotContain("SELECT", previewJson, StringComparison.OrdinalIgnoreCase);

        // A project-scoped query pinned to another project fails closed.
        var mismatch = Assert.Throws<ReportingValidationException>(() =>
            service.Preview(
                fx.Owner,
                Fixture.Org,
                otherProject.ProjectId,
                new ReportPreviewRequestDto(
                    "db-report-project",
                    1,
                    "default-project",
                    1,
                    parameters,
                    AsOf,
                    "UTC",
                    "en-US")));
        Assert.Equal(ReportingErrorCodes.ProviderChanged, mismatch.Code);
        Assert.DoesNotContain("SELECT", mismatch.Message, StringComparison.OrdinalIgnoreCase);

        var outcome = service.RequestGeneration(
            fx.Owner,
            Fixture.Org,
            project.ProjectId,
            new ReportGenerationRequestDto(
                "db-report-project",
                1,
                "default-project",
                1,
                ReportFormats.Xlsx,
                parameters,
                AsOf,
                "UTC",
                "en-US"),
            "db-report-idempotency-1",
            "Local owner");
        Assert.True(outcome.Created);
        Assert.Equal(1, service.RunWorkerOnce("report-db-worker"));
        var job = fx.Reporting.GetGenerationJob(
            Fixture.Org,
            outcome.Job.GenerationId)!;
        Assert.Equal(ReportingGenerationJobStates.Completed, job.State);
        Assert.NotNull(job.OutputArtifactId);
        var sources = fx.Reporting.ListSourceReferences(
            Fixture.Org,
            outcome.Job.GenerationId);
        var source = Assert.Single(sources);
        Assert.Equal("database", source.SourceType);
        Assert.Equal("dbq_project_report", source.SourceId);
        Assert.Equal("1", source.SourceVersion);
        Assert.Equal(query.Version.DescriptorHash, source.SourceHash);
        Assert.Equal("items", source.BindingId);

        var snapshot = fx.Reporting.GetSnapshotContent(
            Fixture.Org,
            outcome.Job.GenerationId,
            DateTimeOffset.UtcNow.AddDays(1))!;
        var snapshotText = Encoding.UTF8.GetString(snapshot.Content);
        Assert.Contains("dbq_project_report", snapshotText, StringComparison.Ordinal);
        Assert.Contains("db-report-project", snapshotText, StringComparison.Ordinal);
        Assert.DoesNotContain("OPEN_SECRET", snapshotText, StringComparison.Ordinal);
        Assert.DoesNotContain("CLOSED_SECRET", snapshotText, StringComparison.Ordinal);
        Assert.DoesNotContain("SELECT", snapshotText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("sample.db", snapshotText, StringComparison.OrdinalIgnoreCase);

        var auditEvents = fx.AuditStore.Query(new AuditQuery(
            EventType: DatabasesAuditEvents.QueryExecuted,
            Limit: 100)).Items;
        Assert.Contains(
            auditEvents,
            item => item.Target?.Id == "dbq_project_report"
                && item.Outcome == "success");
    }

    [Fact]
    public void Provider_reechecks_exact_reporting_and_database_permission_matrix()
    {
        using var fx = new Fixture();
        var project = fx.CreateProject("Matrix project");
        fx.CreateConnection();
        _ = fx.CreatePublishedQuery(
            "dbq_matrix_org",
            "SELECT id, name FROM items ORDER BY id",
            columns: [Column("id", "integer"), Column("name", "text")],
            allowedUses: ["reporting"]);
        _ = fx.CreatePublishedQuery(
            "dbq_matrix_project",
            "SELECT id, name FROM items ORDER BY id",
            columns: [Column("id", "integer"), Column("name", "text")],
            allowedUses: ["reporting"],
            projectId: project.ProjectId);
        var orgHash = fx.Store.GetVersion(Fixture.Org, "dbq_matrix_org", 1)!.DescriptorHash;
        var projectHash = fx.Store.GetVersion(Fixture.Org, "dbq_matrix_project", 1)!.DescriptorHash;

        RbacPrincipal Scoped(params string[] permissions) =>
            new(
                RbacPrincipal.UserType,
                UserIds.LocalOwner,
                ScopePermissions: permissions.ToHashSet(StringComparer.Ordinal));

        var orgOk = Scoped(
            RbacPermissions.ReportingRead,
            RbacPermissions.OperationsRead,
            RbacPermissions.DatabasesExecute);
        Assert.NotEmpty(
            fx.CreateProviders(orgOk).Resolve(
                "database.dbq_matrix_org",
                ProviderRequest(
                    Fixture.Org,
                    projectId: null,
                    queryVersion: 1,
                    descriptorHash: orgHash)).Rows);

        foreach (var missing in new[]
                 {
                     RbacPermissions.ReportingRead,
                     RbacPermissions.OperationsRead,
                     RbacPermissions.DatabasesExecute,
                 })
        {
            var permissions = new[]
            {
                RbacPermissions.ReportingRead,
                RbacPermissions.OperationsRead,
                RbacPermissions.DatabasesExecute,
            }.Where(permission => permission != missing).ToArray();
            var error = Assert.Throws<ReportingValidationException>(() =>
                fx.CreateProviders(Scoped(permissions)).Resolve(
                    "database.dbq_matrix_org",
                    ProviderRequest(
                        Fixture.Org,
                        projectId: null,
                        queryVersion: 1,
                        descriptorHash: orgHash)));
            Assert.Equal(ReportingErrorCodes.GenerationForbidden, error.Code);
        }

        var projectPermissions = new[]
        {
            RbacPermissions.ReportingRead,
            RbacPermissions.ProjectRead,
            RbacPermissions.ReportingGenerate,
            RbacPermissions.DatabasesExecute,
        };
        Assert.NotEmpty(
            fx.CreateProviders(Scoped(projectPermissions)).Resolve(
                "database.dbq_matrix_project",
                ProviderRequest(
                    Fixture.Org,
                    project.ProjectId,
                    queryVersion: 1,
                    descriptorHash: projectHash)).Rows);
        foreach (var missing in projectPermissions)
        {
            var permissions = projectPermissions
                .Where(permission => permission != missing)
                .ToArray();
            var error = Assert.Throws<ReportingValidationException>(() =>
                fx.CreateProviders(Scoped(permissions)).Resolve(
                    "database.dbq_matrix_project",
                    ProviderRequest(
                        Fixture.Org,
                        project.ProjectId,
                        queryVersion: 1,
                        descriptorHash: projectHash)));
            Assert.Equal(ReportingErrorCodes.GenerationForbidden, error.Code);
        }
    }

    [Fact]
    public void Reporting_provider_honors_the_caller_cancellation_token()
    {
        using var fx = new Fixture();
        fx.CreateConnection();
        var query = fx.CreatePublishedQuery(
            "dbq_cancel",
            "SELECT id, name FROM items ORDER BY id",
            columns: [Column("id", "integer"), Column("name", "text")],
            allowedUses: ["reporting"]);
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var error = Assert.Throws<ReportingValidationException>(() =>
            fx.CreateProviders(fx.Owner).Resolve(
                "database.dbq_cancel",
                ProviderRequest(
                    Fixture.Org,
                    projectId: null,
                    queryVersion: 1,
                    descriptorHash: query.Version.DescriptorHash,
                    cancellationToken: cts.Token)));
        Assert.Equal(ReportingErrorCodes.RequestFailed, error.Code);
    }

    [Fact]
    public void Provider_maps_timeout_and_cancellation_to_safe_reporting_errors()
    {
        foreach (var failure in new Exception[]
                 {
                     new TimeoutException("database timeout secret details"),
                     new OperationCanceledException("database cancel secret details"),
                 })
        {
            using var fx = new Fixture(new FailingDatabaseAdapter(failure));
            fx.CreateConnection();
            var query = fx.CreatePublishedQuery(
                "dbq_failure",
                "SELECT id, name FROM items ORDER BY id",
                columns: [Column("id", "integer"), Column("name", "text")],
                allowedUses: ["reporting"]);
            var error = Assert.Throws<ReportingValidationException>(() =>
                fx.CreateProviders(fx.Owner).Resolve(
                    "database.dbq_failure",
                    ProviderRequest(
                        Fixture.Org,
                        projectId: null,
                        queryVersion: 1,
                        descriptorHash: query.Version.DescriptorHash)));
            Assert.Equal(ReportingErrorCodes.RequestFailed, error.Code);
            Assert.DoesNotContain("secret details", error.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("SELECT", error.Message, StringComparison.OrdinalIgnoreCase);
        }
    }

    private static object Column(
        string name,
        string type,
        string sensitivity = "internal",
        int? maxTextLength = null) =>
        maxTextLength is null
            ? new { name, label = name, type, sensitivity }
            : new { name, label = name, type, sensitivity, maxTextLength = maxTextLength.Value };

    private static ReportProviderRequest ProviderRequest(
        string organizationId,
        string? projectId,
        string? status = null,
        string? minId = null,
        string? since = null,
        int? queryVersion = null,
        string? descriptorHash = null,
        CancellationToken cancellationToken = default)
    {
        var parameters = new Dictionary<string, string?>(StringComparer.Ordinal);
        if (status is not null)
        {
            parameters["status"] = status;
        }

        if (minId is not null)
        {
            parameters["min_id"] = minId;
        }

        if (since is not null)
        {
            parameters["since"] = since;
        }

        return new ReportProviderRequest(
            organizationId,
            projectId,
            AsOf,
            "UTC",
            parameters,
            GrantedConfidentialFields: null,
            QueryVersion: queryVersion,
            DescriptorHash: descriptorHash,
            CancellationToken: cancellationToken);
    }

    private static ReportDefinition ReportDefinition(
        string projectId,
        string reportKey,
        int version,
        string providerId,
        params ReportParameterDefinition[] parameters)
    {
        _ = projectId;
        var bindingParameters = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["status"] = "param.status",
        };
        if (parameters.Any(parameter => parameter.Key == "since"))
        {
            bindingParameters["since"] = "param.since";
        }

        return new ReportDefinition(
            ReportingSchemaVersions.Definition,
            Fixture.Org,
            reportKey,
            version,
            ReportDefinitionStatuses.Draft,
            "DB report project",
            new ReportScope(ReportScopeKinds.Project),
            [ReportFormats.Xlsx],
            parameters,
            [
                new ReportBinding(
                    "items",
                    providerId,
                    bindingParameters),
            ],
            [
                new ReportSectionDefinition(ReportBlockKinds.Heading, Text: "DB report"),
                new ReportSectionDefinition(
                    ReportBlockKinds.Table,
                    Title: "Items",
                    BindingId: "items",
                    Columns: ["id", "name", "created_at"]),
                new ReportSectionDefinition(ReportBlockKinds.Lineage, Title: "Lineage"),
            ],
            new ReportTemplateReference("default-project", 1));
    }

    private sealed class FailingDatabaseAdapter(Exception failure) : IDatabaseAdapter
    {
        private readonly SqliteDatabaseAdapter _validation = new();

        public string Engine => DatabaseEngines.Sqlite;

        public void ValidateConfiguration(DatabaseConnectionConfig config) =>
            _validation.ValidateConfiguration(config);

        public Task<DatabaseQueryValidationResult> ValidateQueryAsync(
            DatabaseQueryVersionRecord queryVersion,
            DatabaseConnectionConfig connectionConfig,
            CancellationToken cancellationToken = default) =>
            _validation.ValidateQueryAsync(queryVersion, connectionConfig, cancellationToken);

        public Task<DatabaseAdapterVerification> VerifyAsync(
            DatabaseAdapterConnection connection,
            string? secret,
            CancellationToken cancellationToken = default) =>
            throw failure;

        public Task<DatabaseSchemaDiscovery> DiscoverSchemaAsync(
            DatabaseAdapterConnection connection,
            string? secret,
            CancellationToken cancellationToken = default) =>
            throw failure;

        public Task<DatabaseAdapterExecutionResult> ExecuteAsync(
            DatabaseAdapterExecutionRequest request,
            string? secret,
            CancellationToken cancellationToken = default) =>
            throw failure;
    }

    private sealed class Fixture : IDisposable
    {
        public const string Org = "org_local";

        public Fixture(IDatabaseAdapter? adapter = null)
        {
            Root = Path.Combine(
                Path.GetTempPath(),
                "storyforge-reporting-db-" + Guid.NewGuid().ToString("N"));
            SqliteRoot = Path.Combine(Root, "sources");
            Directory.CreateDirectory(SqliteRoot);
            SourcePath = Path.Combine(SqliteRoot, "sample.db");
            using (var source = new SqliteConnection($"Data Source={SourcePath};Pooling=False"))
            {
                source.Open();
                using var command = source.CreateCommand();
                command.CommandText =
                    """
                    CREATE TABLE items (
                        id INTEGER PRIMARY KEY,
                        name TEXT NOT NULL,
                        status TEXT NOT NULL,
                        created_at TEXT NOT NULL);
                    INSERT INTO items (id, name, status, created_at) VALUES
                        (1, 'Alpha', 'CLOSED_SECRET', '2026-12-01T10:00:00Z'),
                        (2, 'Beta', 'OPEN_SECRET', '2026-12-02T10:00:00Z'),
                        (3, 'Gamma', 'OPEN_SECRET', '2026-12-03T10:00:00Z');
                    CREATE TABLE long_items (id INTEGER PRIMARY KEY, note TEXT NOT NULL);
                    INSERT INTO long_items (id, note) VALUES (1, 'LONGVALUE');
                    """;
                command.ExecuteNonQuery();
            }

            Store = PersistenceTestSupport.CreateDatabasesStore(Path.Combine(Root, "databases.db"));
            Reporting = new ReportingStore(Path.Combine(Root, "reporting.db"));
            Runs = new WorkflowRunStore(Path.Combine(Root, "runs.db"));
            Projects = new ProjectStore(Runs.DatabasePath);
            Security = new SecurityStore(Path.Combine(Root, "app.db"));
            Rbac = new RbacService(Security, Projects);
            AuditStore = new AuditStore(Path.Combine(Root, "audit.db"));
            Audit = new AuditTrail(new AuditService(AuditStore), Root);
            Operations = new OperationsStore(Path.Combine(Root, "operations.db"));
            Artifacts = new ArtifactApi(Runs, Projects);
            WorkflowApi = new WorkflowApiService(
                TestWorkflowPackages.AllDirectory,
                Root,
                new WorkflowPackageLoader(WorkflowStepTypeCatalog.Platform));
            Policy = new DatabaseHostPolicy(
                [new DatabaseSqliteTarget("target_local", Org, SqliteRoot)],
                []);
            QueryService = new DatabaseQueryService(
                Store,
                Rbac,
                new DatabasePathPolicy(Policy),
                new DatabaseEgressPolicy(Policy),
                new UnavailableDatabaseSecretVault(),
                Audit,
                [adapter ?? new SqliteDatabaseAdapter()]);
        }

        public string Root { get; }

        public string SqliteRoot { get; }

        public string SourcePath { get; }

        public DatabasesStore Store { get; }

        public ReportingStore Reporting { get; }

        public WorkflowRunStore Runs { get; }

        public ProjectStore Projects { get; }

        public SecurityStore Security { get; }

        public RbacService Rbac { get; }

        public AuditStore AuditStore { get; }

        public AuditTrail Audit { get; }

        public OperationsStore Operations { get; }

        public ArtifactApi Artifacts { get; }

        public WorkflowApiService WorkflowApi { get; }

        public DatabaseHostPolicy Policy { get; }

        public DatabaseQueryService QueryService { get; }

        public RbacPrincipal Owner => new(RbacPrincipal.UserType, UserIds.LocalOwner);

        public ProjectRecord CreateProject(string name) =>
            Projects.CreateInOrganization(
                name,
                null,
                null,
                UserIds.LocalOwner,
                Org);

        public RbacPrincipal CreateOrganizationUser(string name, string role)
        {
            var user = Security.CreateUserAccount(
                name,
                name.ToLowerInvariant(),
                "salt",
                "hash");
            Security.SetOrganizationMemberRoles(
                Org,
                user.UserId,
                [role],
                UserIds.LocalOwner);
            return new RbacPrincipal(RbacPrincipal.UserType, user.UserId);
        }

        public void CreateConnection(
            string connectionId = "dbc_items",
            string[]? allowedTables = null)
        {
            var tableList = allowedTables ?? ["main.items", "main.long_items"];
            var config = new DatabaseConnectionConfig(
                DatabaseEngines.Sqlite,
                "target_local",
                "sample.db",
                tableList,
                null,
                null,
                null,
                null,
                null,
                [],
                []);
            Store.CreateConnection(new DatabaseConnectionRecord(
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

        public (
            DatabaseSavedQueryRecord Query,
            DatabaseQueryVersionRecord Version,
            DatabaseConnectionRecord Connection) CreatePublishedQuery(
            string queryId,
            string sql,
            object[] columns,
            object[]? parameters = null,
            string[]? allowedUses = null,
            int defaultRowLimit = 100,
            int maxRowLimit = 1000,
            int timeoutSeconds = 10,
            string? projectId = null,
            string connectionId = "dbc_items")
        {
            var draft = new DatabaseQueryVersionDraft(
                sql,
                JsonSerializer.Serialize(parameters ?? []),
                JsonSerializer.Serialize(columns),
                JsonSerializer.Serialize(allowedUses ?? ["reporting"]),
                defaultRowLimit,
                maxRowLimit,
                timeoutSeconds);
            var query = Store.CreateQueryWithDraft(
                new DatabaseSavedQueryRecord(
                    Org,
                    queryId,
                    queryId == "dbq_items"
                        ? "Items by status"
                        : queryId == "dbq_report"
                            ? "DB report"
                            : queryId == "dbq_project_report"
                                ? "DB report project"
                                : queryId,
                    connectionId,
                    DatabaseQueryStatuses.Draft,
                    null,
                    projectId,
                    1,
                    Now,
                    Now,
                    null),
                draft,
                Now);
            var published = Store.PublishVersion(
                Org,
                queryId,
                1,
                query.RowVersion,
                Now.AddSeconds(1))!;
            var current = Store.GetQuery(Org, queryId)!;
            var version = Store.GetVersion(Org, queryId, 1)!;
            Assert.Equal(DatabaseQueryVersionStatuses.Published, published.Status);
            Assert.NotNull(version);
            return (
                current with { Name = query.Name },
                version,
                Store.GetConnection(Org, connectionId)!);
        }

        public DatabaseSavedQueryRecord CreateQueryWithDraft(
            string queryId,
            string sql,
            object[] columns,
            object[]? parameters = null,
            string[]? allowedUses = null,
            string connectionId = "dbc_items") =>
            Store.CreateQueryWithDraft(
                new DatabaseSavedQueryRecord(
                    Org,
                    queryId,
                    queryId,
                    connectionId,
                    DatabaseQueryStatuses.Draft,
                    null,
                    null,
                    1,
                    Now,
                    Now,
                    null),
                new DatabaseQueryVersionDraft(
                    sql,
                    JsonSerializer.Serialize(parameters ?? []),
                    JsonSerializer.Serialize(columns),
                    JsonSerializer.Serialize(allowedUses ?? ["reporting"]),
                    100,
                    1000,
                    10),
                Now);

        public void PublishNewQueryVersion(
            string queryId,
            string sql,
            object[] columns,
            object[]? parameters = null,
            string[]? allowedUses = null)
        {
            var draft = Store.CreateVersionFromLatest(Org, queryId, Now.AddMinutes(1))!;
            var query = Store.GetQuery(Org, queryId)!;
            _ = Store.UpdateDraftVersion(
                Org,
                queryId,
                draft.Version,
                new DatabaseQueryVersionDraft(
                    sql,
                    JsonSerializer.Serialize(parameters ?? []),
                    JsonSerializer.Serialize(columns),
                    JsonSerializer.Serialize(allowedUses ?? ["reporting"]),
                    100,
                    1000,
                    10),
                query.RowVersion,
                Now.AddMinutes(2));
            query = Store.GetQuery(Org, queryId)!;
            _ = Store.PublishVersion(
                Org,
                queryId,
                draft.Version,
                query.RowVersion,
                Now.AddMinutes(3));
        }

        public void PublishTemplate()
        {
            var publications = new ReportPublicationService(Reporting);
            var template = new ReportTemplate(
                ReportingSchemaVersions.Template,
                Org,
                "default-project",
                1,
                ReportDefinitionStatuses.Draft,
                "Default project template",
                new ReportPageSettings(),
                new ReportTypography(["Segoe UI", "Arial", "sans-serif"]),
                HeaderText: null,
                FooterText: "Confidential report",
                LogoAssetId: null,
                AllowedBlocks: ReportBlockKinds.All.ToArray());
            _ = publications.CreateTemplateDraft(template, Now);
            _ = publications.PublishTemplate(Org, "default-project", 1, Now.AddMinutes(1));
        }

        public ReportingDynamicCatalog CreateCatalog(RbacPrincipal principal) =>
            new(Rbac, Store, principal);

        public ReportingDataProviders CreateProviders(RbacPrincipal principal) =>
            new(
                Operations,
                Projects,
                Runs,
                Artifacts,
                WorkflowApi,
                new ReportingRbacDataAuthorizer(Rbac, principal),
                limits: null,
                QueryService,
                Store,
                Rbac,
                principal);

        public ReportingGenerationService CreateGenerationService() =>
            new(
                Reporting,
                new ReportPublicationService(Reporting),
                Rbac,
                Runs,
                Artifacts,
                Audit,
                Root,
                CreateProviders);

        public void Dispose()
        {
            SqliteConnection.ClearAllPools();
            try
            {
                Directory.Delete(Root, recursive: true);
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
