using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using StoryForge.Data;
using StoryForge.Reporting;
using StoryForge.Reporting.Data;

namespace StoryForge.Tests;

[Collection("EfCorePersistenceSequential")]
public sealed class ReportingEfCoreTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 28, 12, 0, 0, TimeSpan.Zero);

    private static string ReportingPath(SqliteTestDatabase database) =>
        Path.Combine(database.DataDirectory, ReportingModuleDatabase.DatabaseFileName);

    [Fact]
    public async Task Fresh_install_creates_current_schema_validation_and_version()
    {
        using var database = new SqliteTestDatabase("storyforge-reporting-ef-fresh");
        var descriptor = ReportingModuleDatabase.CreateDescriptor();
        var results = await database.InitializeAsync(descriptor);
        Assert.Equal(StoryForgeSchemaInitializationKind.Created, results[0].Kind);
        var path = ReportingPath(database);
        using (var connection = new SqliteConnection($"Data Source={path};Pooling=False"))
        {
            connection.Open();
            Assert.Equal(15L, Scalar(connection,
                "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' "
                + "AND name NOT LIKE 'sqlite_%';"));
            Assert.Equal(1L, Scalar(connection,
                "SELECT COUNT(*) FROM storyforge_schema WHERE module_name = 'reporting' "
                + "AND schema_version = 1 AND provider = 'sqlite';"));
            Assert.Equal(0L, Scalar(connection,
                "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' "
                + "AND name IN ('schema_migrations', '__EFMigrationsHistory');"));
            var validation = await ReportingModuleDatabase.ValidateCurrentSchemaAsync(
                connection, CancellationToken.None);
            Assert.True(validation.Valid);
        }

        var store = new ReportingStore(path, null, ensureInitialized: false);
        Assert.Equal(1, store.SchemaVersion);

        var rerun = await database.InitializeAsync(descriptor);
        Assert.Equal(StoryForgeSchemaInitializationKind.Current, rerun[0].Kind);
    }

    [Fact]
    public async Task Existing_current_schema_reopens_idempotently_and_preserves_rows()
    {
        using var database = new SqliteTestDatabase("storyforge-reporting-ef-reopen");
        var descriptor = ReportingModuleDatabase.CreateDescriptor();
        await database.InitializeAsync(descriptor);
        var path = ReportingPath(database);
        var seedStore = new ReportingStore(path, null, ensureInitialized: false);
        PublishSetup(seedStore);
        var job = seedStore.CreateGenerationJob(Request("legacy-key", "legacy-fp"), Now).Job;
        Assert.NotNull(seedStore.ClaimGenerationJob(
            "org_a", "legacy-worker", Now.AddSeconds(1), TimeSpan.FromSeconds(30)));

        var results = await database.InitializeAsync(descriptor);
        Assert.Equal(StoryForgeSchemaInitializationKind.Current, results[0].Kind);

        var reopened = new ReportingStore(path, null, ensureInitialized: false);
        Assert.Equal(1, reopened.SchemaVersion);
        Assert.Equal(
            ReportDefinitionStatuses.Published,
            reopened.GetDefinitionVersion("org_a", "client-status-report", 1)!.Definition.Status);
        Assert.Equal(
            ReportDefinitionStatuses.Published,
            reopened.GetTemplateVersion("org_a", "default-project", 1)!.Template.Status);
        var restoredJob = reopened.GetGenerationJob("org_a", job.GenerationId)!;
        Assert.Equal(ReportingGenerationJobStates.Running, restoredJob.State);
        Assert.Equal("legacy-worker", restoredJob.LeaseOwner);
        Assert.NotNull(reopened.ClaimGenerationJob(
            "org_a", "next-worker", Now.AddSeconds(31), TimeSpan.FromSeconds(30)));
    }

    [Fact]
    public async Task Newer_schema_version_and_tampered_schema_fail_closed()
    {
        using var database = new SqliteTestDatabase("storyforge-reporting-ef-invalid");
        var descriptor = ReportingModuleDatabase.CreateDescriptor();
        await database.InitializeAsync(descriptor);
        var path = ReportingPath(database);

        ExecuteRaw(path,
            "UPDATE storyforge_schema SET schema_version = 99 WHERE module_name = 'reporting';");
        var newer = await Assert.ThrowsAsync<StoryForgeSchemaException>(() =>
            database.InitializeAsync(descriptor));
        Assert.Equal("schema_version_newer", newer.Code);

        using var second = new SqliteTestDatabase("storyforge-reporting-ef-tamper");
        await second.InitializeAsync(descriptor);
        var secondPath = ReportingPath(second);
        ExecuteRaw(secondPath, "DROP TRIGGER report_definition_versions_published_immutable;");
        using var connection = new SqliteConnection($"Data Source={secondPath};Pooling=False");
        connection.Open();
        var current = await ReportingModuleDatabase.ValidateCurrentSchemaAsync(
            connection, CancellationToken.None);
        Assert.False(current.Valid);
    }

    [Fact]
    public async Task Schema_triggers_and_constraints_match_legacy_parity()
    {
        using var database = new SqliteTestDatabase("storyforge-reporting-ef-parity");
        await database.InitializeAsync(ReportingModuleDatabase.CreateDescriptor());
        var path = ReportingPath(database);
        var store = new ReportingStore(path, null, ensureInitialized: false);
        PublishSetup(store);
        var job = store.CreateGenerationJob(Request("parity-key", "parity-fp"), Now).Job;
        Assert.NotNull(store.ClaimGenerationJob(
            "org_a", "parity-worker", Now.AddSeconds(1), TimeSpan.FromSeconds(30)));
        _ = store.SaveSnapshot(
            "org_a",
            job.GenerationId,
            System.Text.Encoding.UTF8.GetBytes("{\"rows\":[]}"),
            ReportSensitivities.Internal,
            Now.AddSeconds(2));

        ExecuteRawAssertingFailure(
            path,
            "INSERT INTO report_definition_versions (organization_id, report_key, version, status, "
            + "definition_json, created_at, updated_at, published_at, archived_at) VALUES "
            + "('org_a', 'bad-draft', 1, 'published', '{}', "
            + "'2026-12-28T00:00:00.0000000+00:00', '2026-12-28T00:00:00.0000000+00:00', "
            + "'2026-12-28T00:00:00.0000000+00:00', NULL);");
        ExecuteRawAssertingFailure(
            path,
            "INSERT INTO report_template_versions (organization_id, template_key, version, status, "
            + "template_json, created_at, updated_at, published_at, archived_at) VALUES "
            + "('org_a', 'bad-draft', 1, 'published', '{}', "
            + "'2026-12-28T00:00:00.0000000+00:00', '2026-12-28T00:00:00.0000000+00:00', "
            + "'2026-12-28T00:00:00.0000000+00:00', NULL);");
        ExecuteRawAssertingFailure(
            path,
            "UPDATE report_definition_versions SET definition_json = '{}' "
            + "WHERE organization_id = 'org_a' AND report_key = 'client-status-report' AND version = 1;");
        ExecuteRawAssertingFailure(
            path,
            "UPDATE report_definition_versions SET status = 'draft' "
            + "WHERE organization_id = 'org_a' AND report_key = 'client-status-report' AND version = 1;");
        ExecuteRawAssertingFailure(
            path,
            "DELETE FROM report_definition_versions "
            + "WHERE organization_id = 'org_a' AND report_key = 'client-status-report' AND version = 1;");
        ExecuteRawAssertingFailure(
            path,
            "UPDATE report_template_versions SET template_json = '{}' "
            + "WHERE organization_id = 'org_a' AND template_key = 'default-project' AND version = 1;");
        ExecuteRawAssertingFailure(
            path,
            "UPDATE report_template_versions SET status = 'draft' "
            + "WHERE organization_id = 'org_a' AND template_key = 'default-project' AND version = 1;");
        ExecuteRawAssertingFailure(
            path,
            "DELETE FROM report_template_versions "
            + "WHERE organization_id = 'org_a' AND template_key = 'default-project' AND version = 1;");
        ExecuteRawAssertingFailure(
            path,
            $"UPDATE report_generation_jobs SET format = 'bad' WHERE generation_id = '{job.GenerationId}';");
        ExecuteRawAssertingFailure(
            path,
            $"UPDATE report_snapshots SET highest_sensitivity = 'restricted' "
            + $"WHERE generation_id = '{job.GenerationId}';");

        using var connection = new SqliteConnection($"Data Source={path};Pooling=False");
        connection.Open();
        Assert.Equal(12L, Scalar(connection,
            "SELECT COUNT(*) FROM sqlite_master WHERE type = 'index' AND name NOT LIKE 'sqlite_%';"));
        Assert.Equal(8L, Scalar(connection,
            "SELECT COUNT(*) FROM sqlite_master WHERE type = 'trigger';"));
    }

    [Fact]
    public async Task Repository_contracts_cover_scope_transactions_cancellation_and_purge()
    {
        using var database = new SqliteTestDatabase("storyforge-reporting-ef-contracts");
        await database.InitializeAsync(ReportingModuleDatabase.CreateDescriptor());
        var path = ReportingPath(database);
        var runner = new ReportingTransactionRunner(path);

        var committed = await runner.ExecuteAsync("org_a", async (transaction, cancellationToken) =>
        {
            var template = await transaction.Definitions.CreateTemplateDraftAsync(
                Template("org_a", "tx-template"), Now, cancellationToken);
            var definition = await transaction.Definitions.CreateDefinitionDraftAsync(
                Definition("org_a", "tx-report"), Now, cancellationToken);
            return (template, definition);
        });
        Assert.Equal("tx-template", committed.template.Template.TemplateKey);
        Assert.Equal("tx-report", committed.definition.Definition.ReportKey);

        await Assert.ThrowsAsync<InvalidOperationException>(() => runner.ExecuteAsync<bool>(
            "org_a",
            async (transaction, cancellationToken) =>
            {
                _ = await transaction.Definitions.CreateTemplateDraftAsync(
                    Template("org_a", "rolled-back"), Now, cancellationToken);
                throw new InvalidOperationException("rollback");
            }));
        var store = new ReportingStore(path, null, ensureInitialized: false);
        Assert.Null(store.GetTemplateVersion("org_a", "rolled-back", 1));
        Assert.Empty(store.ListTemplateVersions("org_b"));
        Assert.Null(store.GetDefinitionVersion("org_b", "tx-report", 1));

        using (var context = ReportingModuleDatabase.CreateDbContext(path))
        {
            context.UseScope(DataScope.ForOrganization("org_a"));
            var repository = new ReportingRepository(context, ReportLimits.Default);
            var visible = await repository.GetDefinitionVersionAsync("org_a", "tx-report", 1);
            Assert.NotNull(visible);
            await Assert.ThrowsAsync<DataScopeException>(() =>
                repository.CreateDefinitionDraftAsync(Definition("org_b", "wrong-scope"), Now));
            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                repository.GetDefinitionVersionAsync("org_a", "tx-report", 1, cancelled.Token));
        }

        PublishSetup(store, "org_a");
        var job = store.CreateGenerationJob(Request("purge-key", "purge-fp"), Now).Job;
        Assert.NotNull(store.ClaimGenerationJob(
            "org_a", "purge-worker", Now.AddSeconds(1), TimeSpan.FromSeconds(30)));
        _ = store.SaveSnapshot(
            "org_a",
            job.GenerationId,
            System.Text.Encoding.UTF8.GetBytes("{\"snapshot\":true}"),
            ReportSensitivities.Internal,
            Now.AddSeconds(2));
        Assert.True(store.PurgeAllData() > 0);
        Assert.Empty(store.ListDefinitionVersions("org_a"));
        Assert.Empty(store.ListTemplateVersions("org_a"));
        Assert.Empty(store.ListGenerationJobs("org_a"));
        Assert.Null(store.GetSnapshotMetadata("org_a", job.GenerationId));
        Assert.Equal(1, store.SchemaVersion);
    }

    private static void PublishSetup(ReportingStore store, string organizationId = "org_a")
    {
        store.CreateTemplateDraft(Template(organizationId, "default-project"), Now);
        store.PublishTemplateVersion(organizationId, "default-project", 1, Now);
        store.CreateDefinitionDraft(Definition(organizationId, "client-status-report"), Now);
        store.PublishDefinitionVersion(organizationId, "client-status-report", 1, Now);
    }

    private static ReportGenerationJobRequest Request(string key, string fingerprint) =>
        new(
            "org_a",
            "proj_1",
            "client-status-report",
            1,
            "default-project",
            1,
            ReportFormats.Pdf,
            key,
            fingerprint);

    private static ReportTemplate Template(string organizationId, string templateKey) =>
        new(
            ReportingSchemaVersions.Template,
            organizationId,
            templateKey,
            1,
            ReportDefinitionStatuses.Draft,
            "Default project template",
            new ReportPageSettings(),
            new ReportTypography(["Segoe UI", "Arial", "sans-serif"]),
            HeaderText: null,
            FooterText: "Confidential report",
            LogoAssetId: null,
            AllowedBlocks: [ReportBlockKinds.Heading, ReportBlockKinds.Paragraph]);

    private static ReportDefinition Definition(string organizationId, string reportKey) =>
        new(
            ReportingSchemaVersions.Definition,
            organizationId,
            reportKey,
            1,
            ReportDefinitionStatuses.Draft,
            "Client status report",
            new ReportScope(ReportScopeKinds.Project),
            [ReportFormats.Pdf],
            [],
            [],
            [new ReportSectionDefinition(ReportBlockKinds.Heading, Text: "Summary")],
            new ReportTemplateReference("default-project", 1));

    private static long Scalar(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToInt64(command.ExecuteScalar());
    }

    private static void ExecuteRaw(string path, string sql)
    {
        using var connection = new SqliteConnection($"Data Source={path};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static void ExecuteRawAssertingFailure(string path, string sql)
    {
        using var connection = new SqliteConnection($"Data Source={path};Pooling=False;Foreign Keys=True");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        Assert.Throws<SqliteException>(() => command.ExecuteNonQuery());
    }
}
