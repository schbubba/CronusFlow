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
    public async Task Fresh_install_creates_reviewed_v5_schema_and_migrations()
    {
        using var database = new SqliteTestDatabase("storyforge-reporting-ef-fresh");
        var descriptor = ReportingModuleDatabase.CreateDescriptor();
        var results = await database.MigrateAsync(descriptor);
        Assert.Equal(StoryForgeMigrationResultKind.Fresh, results[0].Kind);
        Assert.Null(results[0].BackupPath);
        var path = ReportingPath(database);
        using (var connection = new SqliteConnection($"Data Source={path};Pooling=False"))
        {
            connection.Open();
            Assert.Equal(15L, Scalar(connection,
                "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' "
                + "AND name NOT LIKE 'sqlite_%' AND name <> '__EFMigrationsHistory';"));
            Assert.Equal(5L, Scalar(connection,
                "SELECT COUNT(*) FROM \"__EFMigrationsHistory\";"));
            var fingerprint = await ReportingSchemaObjects.ComputeSchemaSha256Async(
                connection, CancellationToken.None);
            Assert.Equal(ReportingSchemaObjects.ExpectedSchemaSha256, fingerprint);
            var validation = await ReportingModuleDatabase.ValidateCurrentSchemaAsync(
                connection, CancellationToken.None);
            Assert.True(validation.Valid);
        }

        var store = new ReportingStore(path, null, ensureMigrated: false);
        var applied = store.AppliedMigrations();
        Assert.Equal(
            ["reporting_foundation", "reporting_branding_and_project_overrides",
                "reporting_generation_requests", "reporting_generation_audit_outbox",
                "reporting_triggers_and_cleanup"],
            applied.Select(item => item.Name));
        Assert.Equal([1, 2, 3, 4, 5], applied.Select(item => item.Version));

        var rerun = await database.MigrateAsync(descriptor);
        Assert.Equal(StoryForgeMigrationResultKind.Current, rerun[0].Kind);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public async Task Legacy_v1_to_v5_baseline_or_upgrade_preserves_rows(int version)
    {
        using var database = new SqliteTestDatabase($"storyforge-reporting-ef-v{version}");
        var descriptor = ReportingModuleDatabase.CreateDescriptor();
        await database.MigrateAsync(descriptor);
        var path = ReportingPath(database);
        var seedStore = new ReportingStore(path, null, ensureMigrated: false);
        PublishSetup(seedStore);
        var job = seedStore.CreateGenerationJob(Request("legacy-key", "legacy-fp"), Now).Job;
        Assert.NotNull(seedStore.ClaimGenerationJob(
            "org_a", "legacy-worker", Now.AddSeconds(1), TimeSpan.FromSeconds(30)));

        DowngradeToLegacy(path, version);
        var results = await database.MigrateAsync(descriptor);
        if (version == 5)
        {
            Assert.Equal(StoryForgeMigrationResultKind.Baseline, results[0].Kind);
            Assert.Null(results[0].BackupPath);
        }
        else
        {
            Assert.Equal(StoryForgeMigrationResultKind.Upgraded, results[0].Kind);
            Assert.NotNull(results[0].BackupPath);
            Assert.True(File.Exists(results[0].BackupPath));
        }

        var reopened = new ReportingStore(path, null, ensureMigrated: false);
        Assert.Equal(5, reopened.AppliedMigrations().Count);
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
    public async Task Unknown_newer_history_and_tampered_schema_fail_closed()
    {
        using var database = new SqliteTestDatabase("storyforge-reporting-ef-invalid");
        var descriptor = ReportingModuleDatabase.CreateDescriptor();
        await database.MigrateAsync(descriptor);
        var path = ReportingPath(database);

        ExecuteRaw(path,
            "INSERT INTO schema_migrations (version, name, applied_at) "
            + "VALUES (6, 'reporting_future', '2026-12-28T00:00:00.0000000+00:00'); "
            + "DROP TABLE \"__EFMigrationsHistory\";");
        var newerLegacy = await Assert.ThrowsAsync<StoryForgeMigrationException>(() =>
            database.MigrateAsync(descriptor));
        Assert.Equal("migration_legacy_invalid", newerLegacy.Code);

        ExecuteRaw(path,
            "DELETE FROM schema_migrations WHERE version = 6; "
            + "CREATE TABLE \"__EFMigrationsHistory\" ("
            + "\"MigrationId\" TEXT NOT NULL CONSTRAINT \"PK___EFMigrationsHistory\" PRIMARY KEY, "
            + "\"ProductVersion\" TEXT NOT NULL); "
            + "INSERT INTO \"__EFMigrationsHistory\" (\"MigrationId\", \"ProductVersion\") "
            + "VALUES ('20990101000000_Future', '99.0.0');");
        var unknownHistory = await Assert.ThrowsAsync<StoryForgeMigrationException>(() =>
            database.MigrateAsync(descriptor));
        Assert.Equal("migration_history_unknown", unknownHistory.Code);

        using var second = new SqliteTestDatabase("storyforge-reporting-ef-tamper");
        await second.MigrateAsync(descriptor);
        var secondPath = ReportingPath(second);
        ExecuteRaw(secondPath, "DROP TRIGGER report_definition_versions_published_immutable;");
        using var connection = new SqliteConnection($"Data Source={secondPath};Pooling=False");
        connection.Open();
        var current = await ReportingModuleDatabase.ValidateCurrentSchemaAsync(
            connection, CancellationToken.None);
        Assert.False(current.Valid);
        var legacy = await ReportingModuleDatabase.ValidateLegacyBaselineAsync(
            connection, ReportingModuleDatabase.LegacySchemaVersion, CancellationToken.None);
        Assert.False(legacy.Valid);
    }

    [Fact]
    public async Task Tampered_legacy_schema_fails_closed()
    {
        using var database = new SqliteTestDatabase("storyforge-reporting-ef-legacy-tamper");
        var descriptor = ReportingModuleDatabase.CreateDescriptor();
        await database.MigrateAsync(descriptor);
        var path = ReportingPath(database);
        DowngradeToLegacy(path, 1);
        ExecuteRaw(path,
            "PRAGMA writable_schema = ON; "
            + "UPDATE sqlite_master SET sql = replace(sql, 'TEXT', 'text') "
            + "WHERE type = 'table' AND name = 'report_definitions'; "
            + "PRAGMA writable_schema = OFF; "
            + "PRAGMA schema_version = 2;");
        using (var connection = new SqliteConnection($"Data Source={path};Pooling=False"))
        {
            connection.Open();
            var check = await ReportingModuleDatabase.ValidateLegacyBaselineAsync(
                connection, 1, CancellationToken.None);
            Assert.False(check.Valid);
        }

        var error = await Assert.ThrowsAsync<StoryForgeMigrationException>(() =>
            database.MigrateAsync(descriptor));
        Assert.Equal("migration_legacy_invalid", error.Code);
    }

    [Fact]
    public async Task Schema_triggers_and_constraints_match_legacy_parity()
    {
        using var database = new SqliteTestDatabase("storyforge-reporting-ef-parity");
        await database.MigrateAsync(ReportingModuleDatabase.CreateDescriptor());
        var path = ReportingPath(database);
        var store = new ReportingStore(path, null, ensureMigrated: false);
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
        await database.MigrateAsync(ReportingModuleDatabase.CreateDescriptor());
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
        var store = new ReportingStore(path, null, ensureMigrated: false);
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
        Assert.Equal(5, store.AppliedMigrations().Count);
    }

    private static void DowngradeToLegacy(string path, int version)
    {
        using var connection = new SqliteConnection($"Data Source={path};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        var sql = new System.Text.StringBuilder();
        if (version < 5)
        {
            sql.Append("DROP TABLE report_generation_triggers; ");
            sql.Append("DROP TABLE report_trigger_rejected_audit_outbox; ");
            sql.Append("DROP TABLE reporting_cleanup_state; ");
        }

        if (version < 4)
        {
            sql.Append("DROP TABLE report_generation_audit_outbox; ");
        }

        if (version < 3)
        {
            sql.Append("DROP TABLE report_generation_requests; ");
            sql.Append("ALTER TABLE report_generation_jobs DROP COLUMN row_version; ");
        }

        if (version < 2)
        {
            sql.Append("DROP TABLE report_branding; ");
            sql.Append("DROP TABLE report_project_template_overrides; ");
        }

        sql.Append($"DELETE FROM schema_migrations WHERE version > {version}; ");
        sql.Append("DROP TABLE \"__EFMigrationsHistory\"; ");
        command.CommandText = sql.ToString();
        command.ExecuteNonQuery();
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
