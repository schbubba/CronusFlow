using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Data.SqlClient;
using CronusFlow.Platform;
using CronusFlow.Platform.Data;
using CronusFlow.RawStore.SqlServer;

namespace CronusFlow.Tests;

[Collection("EfCorePersistenceSequential")]
public sealed class RawStoreHostedLifecycleTests
{
    private const string OrgA = "org_raw_alpha";
    private const string OrgB = "org_raw_beta";
    private const string Account = "acc_raw_lifecycle";

    [Fact]
    public void Hosted_areas_are_disabled_by_default_and_unknown_areas_fail_closed()
    {
        var disabled = new RawStoreHostedAreaGate();
        foreach (var area in RawStoreHostedAreaGate.AllAreas)
        {
            Assert.False(disabled.IsEnabled(area));
            var error = Assert.Throws<RawStoreAreaDisabledException>(() => disabled.RequireEnabled(area));
            Assert.Equal("hosted_area_disabled", error.Code);
        }

        var partial = new RawStoreHostedAreaGate([RawStoreHostedAreaGate.QaBatches]);
        Assert.True(partial.IsEnabled(RawStoreHostedAreaGate.QaBatches));
        Assert.False(partial.IsEnabled(RawStoreHostedAreaGate.Exports));
        Assert.Throws<ArgumentException>(() => new RawStoreHostedAreaGate(["unknown-area"]));
    }

    [Fact]
    public void Tenant_scope_requires_verified_server_side_scope_and_rejects_client_scope()
    {
        var missing = Assert.Throws<RawStoreScopeException>(() =>
            RawStoreTenantScope.RequireVerified(null, null));
        Assert.Equal("tenant_scope_missing", missing.Code);
        var scope = RawStoreTenantScope.Create(OrgA, "actor_1");
        var client = Assert.Throws<RawStoreScopeException>(() =>
            RawStoreTenantScope.RequireVerified(scope, OrgB));
        Assert.Equal("client_scope_rejected", client.Code);
        Assert.Equal(scope, RawStoreTenantScope.RequireVerified(scope, null));
        foreach (var bad in new[] { string.Empty, "   ", new string('x', 129), "org\nbad" })
        {
            var error = Assert.Throws<RawStoreScopeException>(() => RawStoreTenantScope.Create(bad));
            Assert.Equal("tenant_scope_invalid", error.Code);
        }

        Assert.Equal("tenant_scope_invalid", Assert.Throws<RawStoreScopeException>(() =>
            RawStoreTenantScope.Create(OrgA, new string('a', 129))).Code);
    }

    [Fact]
    public void Export_catalog_and_project_archive_membership_match_the_approved_scope()
    {
        var tenantTables = RawStoreSqlServerSchema.TenantTables;
        Assert.Equal(38, tenantTables.Length);
        Assert.Equal(38, RawStoreLifecycleCatalog.TenantTables.Count);
        Assert.Equal(
            tenantTables.OrderBy(name => name, StringComparer.Ordinal),
            RawStoreLifecycleCatalog.TenantTables.OrderBy(name => name, StringComparer.Ordinal));

        var excluded = tenantTables
            .Where(table => !RawStoreLifecycleCatalog.IsExportIncluded(table))
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(
            [
                "diagnostic_occurrences",
                "mcp_delegations",
                "oauth_authorization_codes",
                "oauth_mcp_tokens",
                "project_subresource_idempotency",
                "run_leases",
                "service_connections",
                "service_identity_tokens",
            ],
            excluded);
        foreach (var table in excluded)
        {
            Assert.False(string.IsNullOrWhiteSpace(RawStoreLifecycleCatalog.ExportExclusionReason(table)));
        }

        Assert.Equal(30, tenantTables.Count(RawStoreLifecycleCatalog.IsExportIncluded));
        Assert.Equal(12, RawStoreLifecycleCatalog.ModuleOrder.Length);
        Assert.Equal(
            PlatformModuleNames.All.OrderBy(name => name, StringComparer.Ordinal),
            RawStoreLifecycleCatalog.ModuleOrder.OrderBy(name => name, StringComparer.Ordinal));

        Assert.Equal(23, RawStoreProjectBackupService.IncludedTables.Length);
        Assert.Equal(13, RawStoreProjectBackupService.LegacyTables.Length);
        Assert.Equal(10, RawStoreProjectBackupService.AddedTables.Length);
        Assert.Equal(23, RawStoreProjectBackupService.IncludedTables.Distinct().Count());
        Assert.All(RawStoreProjectBackupService.LegacyTables,
            table => Assert.Contains(table, RawStoreProjectBackupService.IncludedTables));
        Assert.Equal(
            ["diagnostic_occurrences", "run_leases", "project_subresource_idempotency"],
            RawStoreProjectBackupService.ExcludedTables);
        Assert.All(RawStoreProjectBackupService.IncludedTables, table =>
        {
            Assert.Contains(table, tenantTables);
            Assert.DoesNotContain(table, RawStoreProjectBackupService.ExcludedTables);
        });
    }

    [Fact]
    public void New_hosted_raw_store_writers_require_the_scoped_writer_marker()
    {
        var assembly = typeof(RawStoreExportService).Assembly;
        var writerTypes = assembly.GetTypes()
            .Where(type => type.IsPublic
                && type != typeof(IRawStoreScopedWriter)
                && (type.Name.EndsWith("Writer", StringComparison.Ordinal)
                    || type.Name.EndsWith("Repository", StringComparison.Ordinal)
                    || type.Name.EndsWith("Hook", StringComparison.Ordinal)
                    || type.Name.EndsWith("Service", StringComparison.Ordinal)
                    || type.Name.EndsWith("Worker", StringComparison.Ordinal)))
            .ToArray();
        Assert.Contains(writerTypes, type => type == typeof(RawStoreModulePurgeHook));
        foreach (var type in writerTypes)
        {
            if (type == typeof(RawStoreIdempotencyRepository))
            {
                var requestParameter = type.GetMethod(nameof(RawStoreIdempotencyRepository.WriteAsync))!
                    .GetParameters()
                    .Single(parameter => parameter.ParameterType == typeof(RawStoreIdempotencyRequest));
                Assert.NotNull(requestParameter);
                continue;
            }

            Assert.True(
                typeof(IRawStoreScopedWriter).IsAssignableFrom(type),
                $"Hosted raw-store writer '{type.Name}' must implement {nameof(IRawStoreScopedWriter)} and require explicit scope.");
        }

        var sourceRoot = Path.Combine(RepositoryRoot(), "dotnet", "src", "CronusFlow.RawStore.SqlServer");
        foreach (var path in Directory.GetFiles(sourceRoot, "*.cs", SearchOption.AllDirectories))
        {
            var text = File.ReadAllText(path);
            Assert.DoesNotContain("HttpContext", text, StringComparison.Ordinal);
            Assert.DoesNotContain("Request.Headers", text, StringComparison.Ordinal);
            Assert.DoesNotContain("Request.Query", text, StringComparison.Ordinal);
        }
    }

    [RawStoreSqlServerFact]
    public async Task Qa_and_batch_slices_enforce_org_keys_and_composite_fks()
    {
        await using var scope = await RawStoreSqlServerTestScope.CreateAsync();
        await RawStoreSqlServerDatabase.InitializeAsync(scope.Options, CancellationToken.None);
        var tenantEndpoint = await scope.CreateRoleLoginForDatabaseAsync("storyforge_raw_tenant_app", platformDatabase: false);
        var options = new RawStoreSqlServerOptions(scope.Options.Platform, tenantEndpoint);
        var now = Timestamp(new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero));
        await InsertTenantRowsAsync(options, OrgA,
            ("projects", ProjectRow(OrgA, "proj_qa_a", "QA Project", now)),
            ("runs", RunRow(OrgA, "proj_qa_a", "run_qa_a", now)),
            ("qa_reports", Row(("organization_id", OrgA), ("report_id", "report_a"), ("project_id", "proj_qa_a"), ("summary_json", "{\"score\":1}"), ("created_at", now))),
            ("qa_judgments", Row(("organization_id", OrgA), ("judgment_id", "judgment_a"), ("project_id", "proj_qa_a"), ("model", "model_a"), ("result", "pass"), ("created_at", now))),
            ("qa_calibrations", Row(("organization_id", OrgA), ("calibration_id", "cal_a"), ("project_id", "proj_qa_a"), ("value", 0.75), ("actor", "user_a"), ("created_at", now))),
            ("qa_reviews", Row(("organization_id", OrgA), ("review_id", "review_a"), ("project_id", "proj_qa_a"), ("decision", "approved"), ("note", null), ("actor", "user_a"), ("created_at", now))),
            ("batches", Row(("organization_id", OrgA), ("batch_id", "batch_a"), ("project_id", "proj_qa_a"), ("workflow_id", "wf_qa"), ("workflow_version", "1.0.0"), ("created_at", now))),
            ("batch_runs", Row(("organization_id", OrgA), ("batch_id", "batch_a"), ("run_id", "run_qa_a"), ("position", 0))));
        await InsertTenantRowsAsync(options, OrgB,
            ("projects", ProjectRow(OrgB, "proj_qa_b", "Other Project", now)));

        await using (var session = await RawStoreScopedSession.OpenAsync(options, RawStoreTenantScope.Create(OrgA), CancellationToken.None))
        {
            foreach (var table in new[] { "qa_reports", "qa_judgments", "qa_calibrations", "qa_reviews", "batches", "batch_runs" })
            {
                var count = await RawStoreSqlData.ScalarLongAsync(
                    session.Connection,
                    session.Transaction,
                    $"SELECT COUNT(*) FROM dbo.[{table}];",
                    null,
                    CancellationToken.None);
                Assert.Equal(1, count);
            }

            await Assert.ThrowsAsync<SqlException>(() => RawStoreSqlData.InsertRowsAsync(
                session.Connection,
                session.Transaction,
                "qa_reports",
                [Row(("organization_id", OrgA), ("report_id", "report_dup"), ("project_id", "proj_qa_b"), ("summary_json", "{}"), ("created_at", now))],
                CancellationToken.None));
            await Assert.ThrowsAsync<SqlException>(() => RawStoreSqlData.InsertRowsAsync(
                session.Connection,
                session.Transaction,
                "batch_runs",
                [Row(("organization_id", OrgA), ("batch_id", "batch_a"), ("run_id", "run_missing"), ("position", 1))],
                CancellationToken.None));
        }

        await using (var other = await RawStoreScopedSession.OpenAsync(options, RawStoreTenantScope.Create(OrgB), CancellationToken.None))
        {
            Assert.Equal(0, await RawStoreSqlData.ScalarLongAsync(
                other.Connection, other.Transaction, "SELECT COUNT(*) FROM dbo.qa_reports;", null, CancellationToken.None));
            await Assert.ThrowsAsync<SqlException>(() => RawStoreSqlData.InsertRowsAsync(
                other.Connection,
                other.Transaction,
                "qa_reports",
                [Row(("organization_id", OrgB), ("report_id", "report_cross"), ("project_id", "proj_qa_a"), ("summary_json", "{}"), ("created_at", now))],
                CancellationToken.None));
        }
    }

    [RawStoreSqlServerFact]
    public async Task Scoped_sessions_deny_ungated_or_client_scope_and_clear_context_on_every_exit()
    {
        await using var scope = await RawStoreSqlServerTestScope.CreateAsync();
        await RawStoreSqlServerDatabase.InitializeAsync(scope.Options, CancellationToken.None);
        var pooledEndpoint = await scope.CreateRoleLoginForDatabaseAsync(
            "storyforge_raw_tenant_app", platformDatabase: false, pooling: true);
        var options = new RawStoreSqlServerOptions(scope.Options.Platform, pooledEndpoint);
        var gate = new RawStoreHostedAreaGate([RawStoreHostedAreaGate.QaBatches]);
        var now = Timestamp(new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero));

        var disabled = await Assert.ThrowsAsync<RawStoreAreaDisabledException>(() =>
            RawStoreHostedRoute.OpenAsync(
                options, new RawStoreHostedAreaGate(), RawStoreHostedAreaGate.QaBatches,
                RawStoreTenantScope.Create(OrgA), null, CancellationToken.None));
        Assert.Equal("hosted_area_disabled", disabled.Code);
        var missing = await Assert.ThrowsAsync<RawStoreScopeException>(() =>
            RawStoreHostedRoute.OpenAsync(
                options, gate, RawStoreHostedAreaGate.QaBatches, null, null, CancellationToken.None));
        Assert.Equal("tenant_scope_missing", missing.Code);
        var client = await Assert.ThrowsAsync<RawStoreScopeException>(() =>
            RawStoreHostedRoute.OpenAsync(
                options, gate, RawStoreHostedAreaGate.QaBatches, RawStoreTenantScope.Create(OrgA), OrgB, CancellationToken.None));
        Assert.Equal("client_scope_rejected", client.Code);

        await using (var session = await RawStoreHostedRoute.OpenAsync(
            options, gate, RawStoreHostedAreaGate.QaBatches,
            RawStoreTenantScope.Create(OrgA, "actor_a"), null, CancellationToken.None))
        {
            Assert.Equal(OrgA, await ReadContextAsync(session.Connection, session.Transaction, CancellationToken.None));
            await RawStoreSqlData.InsertRowsAsync(
                session.Connection, session.Transaction, "projects",
                [ProjectRow(OrgA, "proj_scope_a", "Scoped A", now)], CancellationToken.None);
            await session.CommitAsync(CancellationToken.None);
            Assert.Null(await ReadContextAsync(session.Connection, null, CancellationToken.None));
        }

        await using (var rollback = await RawStoreScopedSession.OpenAsync(options, RawStoreTenantScope.Create(OrgA), CancellationToken.None))
        {
            await RawStoreSqlData.InsertRowsAsync(
                rollback.Connection, rollback.Transaction, "projects",
                [ProjectRow(OrgA, "proj_rollback", "Rolled Back", now)], CancellationToken.None);
            await rollback.RollbackAsync(CancellationToken.None);
            Assert.Null(await ReadContextAsync(rollback.Connection, null, CancellationToken.None));
        }

        await using (var exceptionSession = await RawStoreScopedSession.OpenAsync(options, RawStoreTenantScope.Create(OrgA), CancellationToken.None))
        {
            await RawStoreSqlData.InsertRowsAsync(
                exceptionSession.Connection, exceptionSession.Transaction, "projects",
                [ProjectRow(OrgA, "proj_exception", "Exception", now)], CancellationToken.None);
            await Assert.ThrowsAsync<SqlException>(() => RawStoreSqlData.ExecuteAsync(
                exceptionSession.Connection,
                exceptionSession.Transaction,
                "UPDATE dbo.projects SET name = N'x' WHERE project_id = N'missing'; DELETE FROM dbo.table_that_does_not_exist;",
                CancellationToken.None));
        }

        await using (var check = new SqlConnection(pooledEndpoint.CreateConnectionString()))
        {
            await check.OpenAsync();
            Assert.Null(await ReadContextAsync(check, null, CancellationToken.None));
        }

        await using (var cancelSession = await RawStoreScopedSession.OpenAsync(options, RawStoreTenantScope.Create(OrgA), CancellationToken.None))
        {
            await RawStoreSqlData.InsertRowsAsync(
                cancelSession.Connection, cancelSession.Transaction, "projects",
                [ProjectRow(OrgA, "proj_cancel", "Cancel", now)], CancellationToken.None);
            using var cancel = new CancellationTokenSource();
            cancel.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelSession.CommitAsync(cancel.Token));
        }

        await using (var check = new SqlConnection(pooledEndpoint.CreateConnectionString()))
        {
            await check.OpenAsync();
            Assert.Null(await ReadContextAsync(check, null, CancellationToken.None));
        }

        await using (var verify = await RawStoreScopedSession.OpenAsync(options, RawStoreTenantScope.Create(OrgA), CancellationToken.None))
        {
            Assert.Equal(1, await RawStoreSqlData.ScalarLongAsync(
                verify.Connection, verify.Transaction, "SELECT COUNT(*) FROM dbo.projects;", null, CancellationToken.None));
            Assert.Equal("proj_scope_a", await RawStoreSqlData.ScalarLongAsync(
                verify.Connection, verify.Transaction, "SELECT COUNT(*) FROM dbo.projects WHERE project_id = N'proj_scope_a';", null, CancellationToken.None) == 1 ? "proj_scope_a" : "missing");
            await verify.CommitAsync(CancellationToken.None);
        }

        await using (var isolatedB = await RawStoreScopedSession.OpenAsync(options, RawStoreTenantScope.Create(OrgB), CancellationToken.None))
        {
            Assert.Equal(0, await RawStoreSqlData.ScalarLongAsync(
                isolatedB.Connection, isolatedB.Transaction, "SELECT COUNT(*) FROM dbo.projects;", null, CancellationToken.None));
            await RawStoreSqlData.InsertRowsAsync(
                isolatedB.Connection, isolatedB.Transaction, "projects",
                [ProjectRow(OrgB, "proj_scope_b", "Scoped B", now)], CancellationToken.None);
            await isolatedB.CommitAsync(CancellationToken.None);
        }

        await using (var verifyA = await RawStoreScopedSession.OpenAsync(options, RawStoreTenantScope.Create(OrgA), CancellationToken.None))
        {
            Assert.Equal(1, await RawStoreSqlData.ScalarLongAsync(
                verifyA.Connection, verifyA.Transaction, "SELECT COUNT(*) FROM dbo.projects;", null, CancellationToken.None));
            var crossUpdate = await RawStoreSqlData.ExecuteAsync(
                verifyA.Connection, verifyA.Transaction,
                "UPDATE dbo.projects SET name = N'cross' WHERE project_id = N'proj_scope_b';",
                CancellationToken.None);
            Assert.Equal(0, crossUpdate);
            await verifyA.CommitAsync(CancellationToken.None);
        }
    }

    [RawStoreSqlServerFact]
    public async Task Organization_export_builds_verified_sfexport_and_is_isolated()
    {
        await using var scope = await RawStoreSqlServerTestScope.CreateAsync();
        await RawStoreSqlServerDatabase.InitializeAsync(scope.Options, CancellationToken.None);
        using var fixture = new PlatformTestFixture();
        var (_, _, owner) = await fixture.CreateAccountAsync(Account, "raw-export-account");
        await fixture.Admin.LinkOrganizationAsync(
            new LinkOrganizationRequest(owner, Account, OrgA, AccountOrganizationRelationships.Primary),
            CancellationToken.None);
        await fixture.Admin.LinkOrganizationAsync(
            new LinkOrganizationRequest(owner, Account, OrgB, AccountOrganizationRelationships.Subordinate),
            CancellationToken.None);
        var storage = new MemoryObjectStorage();
        var gate = new RawStoreHostedAreaGate(
        [
            RawStoreHostedAreaGate.Exports,
            RawStoreHostedAreaGate.OrganizationSecurity,
            RawStoreHostedAreaGate.Connections,
            RawStoreHostedAreaGate.Projects,
            RawStoreHostedAreaGate.Runs,
            RawStoreHostedAreaGate.Artifacts,
            RawStoreHostedAreaGate.QaBatches,
        ]);
        var now = fixture.Clock.UtcNow;
        var timestamp = Timestamp(now);
        const string pathA = "projects/proj_export_a/artifacts/report.txt";
        await SeedFullProjectGraphAsync(scope.Options, OrgA, "proj_export_a", "run_export_a", pathA, now);
        await SeedFullProjectGraphAsync(scope.Options, OrgB, "proj_export_b", "run_export_b",
            "projects/proj_export_b/artifacts/report.txt", now);
        var scopeA = new ObjectStorageScope(Account, OrgA);
        var scopeB = new ObjectStorageScope(Account, OrgB);
        var fileBytes = Encoding.UTF8.GetBytes("artifact report A");
        var uploadBytes = Encoding.UTF8.GetBytes("upload A");
        await storage.PutAsync(
            new ObjectStoragePutRequest(scopeA, pathA, fileBytes, "text/plain", ObjectStorageRetentionClass.Temporary),
            "seed-export-file-a", CancellationToken.None);
        await storage.PutAsync(
            new ObjectStoragePutRequest(scopeA, "projects/proj_export_a/uploads/upload.txt", uploadBytes, "text/plain", ObjectStorageRetentionClass.Temporary),
            "seed-export-upload-a", CancellationToken.None);
        await storage.PutAsync(
            new ObjectStoragePutRequest(scopeA, "projects/proj_export_a/uploads/dup.txt", uploadBytes, "text/plain", ObjectStorageRetentionClass.Temporary),
            "seed-export-upload-dup-a", CancellationToken.None);
        await storage.PutAsync(
            new ObjectStoragePutRequest(scopeB, "projects/proj_export_b/artifacts/report.txt", Encoding.UTF8.GetBytes("artifact report B"), "text/plain", ObjectStorageRetentionClass.Temporary),
            "seed-export-file-b", CancellationToken.None);
        await storage.PutAsync(
            new ObjectStoragePutRequest(scopeB, "projects/proj_export_b/uploads/upload.txt", Encoding.UTF8.GetBytes("upload B"), "text/plain", ObjectStorageRetentionClass.Temporary),
            "seed-export-upload-b", CancellationToken.None);

        await InsertTenantRowsAsync(scope.Options, OrgA,
            ("project_uploads", Row(
                ("organization_id", OrgA), ("project_id", "proj_export_a"), ("artifact_id", "upload_dup_a"),
                ("file_name", "dup.txt"), ("media_type", "text/plain"), ("byte_length", 8),
                ("relative_path", "projects/proj_export_a/uploads/dup.txt"), ("created_at", timestamp))));
        var job = await fixture.Plane.Exports.CreateAsync(
            new CreateDataExportJobRequest(owner, "exp_raw_a", Account, OrgA),
            CancellationToken.None);
        Assert.Equal(DataExportJobStatuses.Queued, job.Status);
        var service = new RawStoreExportService(scope.Options, gate, storage, fixture.Clock);
        var ready = await service.RunJobAsync(
            fixture.Plane.Exports,
            job.ExportId,
            now.AddDays(1),
            CancellationToken.None);
        Assert.Equal(DataExportJobStatuses.Ready, ready.Status);
        Assert.StartsWith($"tenants/{Account}/{OrgA}/exports/exp_raw_a/", ready.ObjectKey, StringComparison.Ordinal);
        Assert.NotNull(ready.SizeBytes);
        Assert.Equal(64, ready.Sha256!.Length);
        Assert.NotNull(ready.ExpiresAt);
        var stored = await storage.GetMetadataAsync(scopeA, RawStoreExportService.BuildRelativeKey("exp_raw_a"), CancellationToken.None);
        Assert.NotNull(stored);
        Assert.Equal(ObjectStorageRetentionClass.Export, stored!.RetentionClass);
        Assert.Equal(ready.ObjectKey, stored.Key);
        Assert.Equal(ready.Sha256, stored.Sha256);

        var verification = await service.VerifyStoredAsync(
            scopeA,
            RawStoreExportService.BuildRelativeKey("exp_raw_a"),
            CancellationToken.None);
        Assert.True(verification.VerifiedInIsolatedStaging);
        Assert.Equal(Account, verification.AccountId);
        Assert.Equal(OrgA, verification.OrganizationId);
        Assert.Equal(38, verification.RowCounts.Count);
        Assert.Equal(30, verification.IncludedTables.Count);
        Assert.Equal(8, verification.ExcludedTables.Count);
        Assert.Equal(1, verification.RowCounts["projects"]);
        Assert.True(verification.RowCounts["qa_reports"] >= 1);
        Assert.True(verification.RowCounts["batches"] >= 1);
        foreach (var excluded in verification.ExcludedTables)
        {
            Assert.Equal(0, verification.RowCounts[excluded]);
        }

        Assert.Equal(2, verification.Files.Count);
        var exportedFile = verification.Files.Single(file => file.SourcePath == pathA);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(fileBytes)).ToLowerInvariant(), exportedFile.Sha256);
        Assert.Equal(fileBytes.LongLength, exportedFile.SizeBytes);
        var exportedUpload = verification.Files.Single(file => file.SourcePaths.Contains("projects/proj_export_a/uploads/upload.txt", StringComparer.Ordinal));
        Assert.Equal(Convert.ToHexString(SHA256.HashData(uploadBytes)).ToLowerInvariant(), exportedUpload.Sha256);
        Assert.Equal(2, exportedUpload.SourcePaths.Count);
        Assert.Contains("projects/proj_export_a/uploads/dup.txt", exportedUpload.SourcePaths);
        Assert.False(string.IsNullOrWhiteSpace(verification.AuditCheckpoint));

        var archiveBytes = (await storage.GetAsync(
            scopeA,
            RawStoreExportService.BuildRelativeKey("exp_raw_a"),
            CancellationToken.None))!.Content;
        var manifest = ReadManifest(archiveBytes);
        Assert.Equal(RawStoreExportService.FormatName, manifest["format"]!.GetValue<string>());
        Assert.Equal(1, manifest["version"]!.GetValue<int>());
        Assert.Equal(1, manifest["schemaVersions"]!["raw-store-platform"]!.GetValue<int>());
        Assert.Equal(1, manifest["schemaVersions"]!["raw-store-tenant"]!.GetValue<int>());
        Assert.Equal(38, manifest["tables"]!.AsArray().Count);
        Assert.Contains("credentials_secrets", archiveBytes.Length > 0 ? manifest.ToJsonString() : string.Empty);

        var tampered = RewriteArchiveManifest(archiveBytes, node =>
        {
            node["version"] = 99;
        });
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.VerifyArchiveAsync(tampered, scopeA, CancellationToken.None));
        var tamperedMissingSource = RewriteArchiveManifest(archiveBytes, node =>
        {
            var file = node["files"]!.AsArray().First(item =>
                item!["sourcePaths"]!.AsArray().Any(path => path!.GetValue<string>().EndsWith("upload.txt", StringComparison.Ordinal)));
            var paths = file!["sourcePaths"]!.AsArray();
            paths.RemoveAt(paths.Count - 1);
        });
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.VerifyArchiveAsync(tamperedMissingSource, scopeA, CancellationToken.None));

        var jobB = await fixture.Plane.Exports.CreateAsync(
            new CreateDataExportJobRequest(owner, "exp_raw_b", Account, OrgB),
            CancellationToken.None);
        var readyB = await service.RunJobAsync(
            fixture.Plane.Exports,
            jobB.ExportId,
            now.AddDays(1),
            CancellationToken.None);
        Assert.Equal(DataExportJobStatuses.Ready, readyB.Status);
        var verificationB = await service.VerifyStoredAsync(
            scopeB,
            RawStoreExportService.BuildRelativeKey("exp_raw_b"),
            CancellationToken.None);
        Assert.Equal(1, verificationB.RowCounts["projects"]);
        Assert.NotEqual(ready.ObjectKey, readyB.ObjectKey);
        Assert.True(verificationB.RowCounts["qa_reports"] >= 1);
        Assert.StartsWith($"tenants/{Account}/{OrgB}/", readyB.ObjectKey!, StringComparison.Ordinal);
    }

    [RawStoreSqlServerFact]
    public async Task Deletion_job_purges_all_rows_and_objects_with_certificate_retry_and_reapply()
    {
        await using var scope = await RawStoreSqlServerTestScope.CreateAsync();
        await RawStoreSqlServerDatabase.InitializeAsync(scope.Options, CancellationToken.None);
        using var fixture = new PlatformTestFixture();
        var (_, _, owner) = await fixture.CreateAccountAsync(Account, "raw-delete-account");
        await fixture.Admin.LinkOrganizationAsync(
            new LinkOrganizationRequest(owner, Account, OrgA, AccountOrganizationRelationships.Primary),
            CancellationToken.None);
        await fixture.Admin.LinkOrganizationAsync(
            new LinkOrganizationRequest(owner, Account, OrgB, AccountOrganizationRelationships.Subordinate),
            CancellationToken.None);
        var storage = new MemoryObjectStorage();
        var gate = new RawStoreHostedAreaGate(
        [
            RawStoreHostedAreaGate.Deletion,
            RawStoreHostedAreaGate.OrganizationSecurity,
            RawStoreHostedAreaGate.Connections,
            RawStoreHostedAreaGate.Projects,
            RawStoreHostedAreaGate.Runs,
            RawStoreHostedAreaGate.Artifacts,
            RawStoreHostedAreaGate.QaBatches,
        ]);
        var now = fixture.Clock.UtcNow;
        const string pathA = "projects/proj_del_a/artifacts/report.txt";
        const string pathB = "projects/proj_del_b/artifacts/report.txt";
        await SeedFullProjectGraphAsync(scope.Options, OrgA, "proj_del_a", "run_del_a", pathA, now);
        await SeedFullProjectGraphAsync(scope.Options, OrgB, "proj_del_b", "run_del_b", pathB, now);
        var scopeA = new ObjectStorageScope(Account, OrgA);
        var scopeB = new ObjectStorageScope(Account, OrgB);
        await storage.PutAsync(
            new ObjectStoragePutRequest(scopeA, pathA, Encoding.UTF8.GetBytes("A file"), "text/plain", ObjectStorageRetentionClass.Temporary),
            "seed-del-file-a", CancellationToken.None);
        await storage.PutAsync(
            new ObjectStoragePutRequest(scopeA, "projects/proj_del_a/backups/old.cfproject", [1, 2, 3], "application/octet-stream", ObjectStorageRetentionClass.Temporary),
            "seed-del-backup-a", CancellationToken.None);
        await storage.PutAsync(
            new ObjectStoragePutRequest(scopeB, pathB, Encoding.UTF8.GetBytes("B file"), "text/plain", ObjectStorageRetentionClass.Temporary),
            "seed-del-file-b", CancellationToken.None);
        var job = await fixture.Plane.Deletions.CreateAsync(
            new CreateDeletionJobRequest(owner, "del_raw_a", Account, OrgA, DeletionJobKinds.OrganizationHardDelete),
            CancellationToken.None);
        var service = new RawStoreDeletionService(scope.Options, gate, storage, storage, fixture.Clock);
        storage.FailNextList = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.RunJobAsync(fixture.Plane.Deletions, job.DeletionId, owner, CancellationToken.None));
        var failedJob = await fixture.Plane.Deletions.GetAsync(job.DeletionId, CancellationToken.None);
        Assert.Equal(DeletionJobStatuses.Failed, failedJob.Status);
        var succeeded = await service.RunJobAsync(fixture.Plane.Deletions, job.DeletionId, owner, CancellationToken.None);
        Assert.Equal(DeletionJobStatuses.Succeeded, succeeded.Status);
        Assert.NotNull(succeeded.CompletedAt);
        Assert.Equal(0, await service.CountRemainingRowsAsync(OrgA, CancellationToken.None));
        var remainingB = await service.CountRemainingRowsAsync(OrgB, CancellationToken.None);
        Assert.True(remainingB > 0);
        Assert.NotNull(await storage.GetAsync(scopeB, pathB, CancellationToken.None));
        Assert.Equal(
            ["certificates/del_raw_a.json"],
            await storage.ListRelativeKeysAsync(scopeA, CancellationToken.None));
        Assert.StartsWith($"tenants/{Account}/{OrgA}/certificates/del_raw_a.json", succeeded.CertificateObjectKey, StringComparison.Ordinal);
        Assert.Equal(64, succeeded.CertificateSha256!.Length);
        var certificateRead = await storage.GetAsync(scopeA, "certificates/del_raw_a.json", CancellationToken.None);
        Assert.NotNull(certificateRead);
        var certificate = JsonNode.Parse(Encoding.UTF8.GetString(certificateRead!.Content))!.AsObject();
        Assert.Equal(RawStoreDeletionService.CertificateFormat, certificate["format"]!.GetValue<string>());
        Assert.Equal(DeletionJobKinds.OrganizationHardDelete, certificate["kind"]!.GetValue<string>());
        Assert.True(certificate["verifiedZeroRows"]!.GetValue<bool>());
        Assert.True(certificate["verifiedZeroObjects"]!.GetValue<bool>());
        Assert.Equal(38, certificate["tableCounts"]!.AsObject().Count);
        Assert.Equal(12, certificate["moduleEvidence"]!.AsArray().Count);
        Assert.All(certificate["moduleEvidence"]!.AsArray(), item => Assert.True(item!["succeeded"]!.GetValue<bool>()));
        Assert.Contains(pathA, certificate["objectKeysDeleted"]!.ToJsonString());
        Assert.True(certificate["restoreReapplyRequired"]!.GetValue<bool>());

        var again = await service.RunJobAsync(fixture.Plane.Deletions, job.DeletionId, owner, CancellationToken.None);
        Assert.Equal(succeeded.RowVersion, again.RowVersion);
        var registry = service.CreateRegistry();
        var repeatPurge = await registry.PurgeAllAsync(
            new PlatformModuleScope(Account, OrgA),
            "delete-repeat-a",
            CancellationToken.None);
        Assert.True(repeatPurge.Succeeded);
        Assert.True(repeatPurge.Complete);
        Assert.All(repeatPurge.Evidence, item => Assert.Equal(0, item.RecordsProcessed));

        await using (var restore = await RawStoreScopedSession.OpenAsync(scope.Options, RawStoreTenantScope.Create(OrgA), CancellationToken.None))
        {
            await RawStoreSqlData.InsertRowsAsync(
                restore.Connection, restore.Transaction, "projects",
                [ProjectRow(OrgA, "proj_restored", "Restored", Timestamp(now))], CancellationToken.None);
            await restore.CommitAsync(CancellationToken.None);
        }

        await storage.PutAsync(
            new ObjectStoragePutRequest(scopeA, pathA, Encoding.UTF8.GetBytes("restored file"), "text/plain", ObjectStorageRetentionClass.Temporary),
            "seed-restored-file-a", CancellationToken.None);
        var reapplied = await service.ReapplyAfterRestoreAsync(fixture.Plane.Deletions, job.DeletionId, CancellationToken.None);
        Assert.True(reapplied.Succeeded);
        Assert.True(reapplied.Complete);
        Assert.Equal(0, await service.CountRemainingRowsAsync(OrgA, CancellationToken.None));
        Assert.Empty(await storage.ListRelativeKeysAsync(scopeA, CancellationToken.None));
        Assert.True(await service.CountRemainingRowsAsync(OrgB, CancellationToken.None) > 0);
        Assert.NotNull(await storage.GetAsync(scopeB, pathB, CancellationToken.None));

        var resumeJob = await fixture.Plane.Deletions.CreateAsync(
            new CreateDeletionJobRequest(owner, "del_resume_a", Account, OrgA, DeletionJobKinds.OrganizationHardDelete),
            CancellationToken.None);
        var systemWorker = PlatformActor.System("test-deletion-worker");
        await fixture.Plane.Deletions.StartAsync(
            new DeletionJobActionRequest(systemWorker, resumeJob.DeletionId), CancellationToken.None);
        await fixture.Plane.Deletions.BeginVerificationAsync(
            new DeletionJobActionRequest(systemWorker, resumeJob.DeletionId), CancellationToken.None);
        await storage.PutAsync(
            new ObjectStoragePutRequest(scopeA, $"certificates/{resumeJob.DeletionId}.json", Encoding.UTF8.GetBytes("{not-a-certificate"), "application/json", ObjectStorageRetentionClass.Certificate),
            "seed-corrupt-certificate", CancellationToken.None);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.RunJobAsync(fixture.Plane.Deletions, resumeJob.DeletionId, owner, CancellationToken.None));
        var corruptRejected = await fixture.Plane.Deletions.GetAsync(resumeJob.DeletionId, CancellationToken.None);
        Assert.Equal(DeletionJobStatuses.Failed, corruptRejected.Status);
        await storage.DeleteAsync(scopeA, $"certificates/{resumeJob.DeletionId}.json", CancellationToken.None);
        var resumed = await service.RunJobAsync(
            fixture.Plane.Deletions, resumeJob.DeletionId, owner, CancellationToken.None);
        Assert.Equal(DeletionJobStatuses.Succeeded, resumed.Status);

        var reuseJob = await fixture.Plane.Deletions.CreateAsync(
            new CreateDeletionJobRequest(owner, "del_reuse_cert_a", Account, OrgA, DeletionJobKinds.OrganizationHardDelete),
            CancellationToken.None);
        await fixture.Plane.Deletions.StartAsync(
            new DeletionJobActionRequest(systemWorker, reuseJob.DeletionId), CancellationToken.None);
        await fixture.Plane.Deletions.BeginVerificationAsync(
            new DeletionJobActionRequest(systemWorker, reuseJob.DeletionId), CancellationToken.None);
        var seededCertificateBytes = Encoding.UTF8.GetBytes(new JsonObject
        {
            ["format"] = RawStoreDeletionService.CertificateFormat,
            ["version"] = RawStoreDeletionService.CertificateVersion,
            ["deletionId"] = reuseJob.DeletionId,
            ["accountId"] = Account,
            ["organizationId"] = OrgA,
            ["kind"] = DeletionJobKinds.OrganizationHardDelete,
            ["verifiedZeroRows"] = true,
            ["verifiedZeroObjects"] = true,
        }.ToJsonString());
        var seededCertificate = await storage.PutAsync(
            new ObjectStoragePutRequest(scopeA, $"certificates/{reuseJob.DeletionId}.json", seededCertificateBytes, "application/json", ObjectStorageRetentionClass.Certificate),
            "seed-valid-certificate", CancellationToken.None);
        var reused = await service.RunJobAsync(
            fixture.Plane.Deletions, reuseJob.DeletionId, owner, CancellationToken.None);
        Assert.Equal(DeletionJobStatuses.Succeeded, reused.Status);
        Assert.Equal(seededCertificate.Key, reused.CertificateObjectKey);
        Assert.Equal(seededCertificate.Sha256, reused.CertificateSha256);
        var storedCertificate = await storage.GetAsync(scopeA, $"certificates/{reuseJob.DeletionId}.json", CancellationToken.None);
        Assert.NotNull(storedCertificate);
        Assert.Equal(seededCertificateBytes, storedCertificate!.Content);

        var unsupported = await fixture.Plane.Deletions.CreateAsync(
            new CreateDeletionJobRequest(owner, "del_bad_kind", Account, OrgA, DeletionJobKinds.RetentionPurge),
            CancellationToken.None);
        await Assert.ThrowsAsync<PlatformValidationException>(() =>
            service.RunJobAsync(fixture.Plane.Deletions, unsupported.DeletionId, owner, CancellationToken.None));
        var rejected = await fixture.Plane.Deletions.GetAsync(unsupported.DeletionId, CancellationToken.None);
        Assert.Equal(DeletionJobStatuses.Failed, rejected.Status);
        Assert.Equal("deletion_kind_unsupported", rejected.ErrorCode);
    }

    [RawStoreSqlServerFact]
    public async Task Retention_windows_enforce_boundaries_cap_lease_evidence_and_tenant_isolation()
    {
        await using var scope = await RawStoreSqlServerTestScope.CreateAsync();
        await RawStoreSqlServerDatabase.InitializeAsync(scope.Options, CancellationToken.None);
        using var fixture = new PlatformTestFixture();
        var (_, _, owner) = await fixture.CreateAccountAsync(Account, "raw-retention-account");
        await fixture.Admin.LinkOrganizationAsync(
            new LinkOrganizationRequest(owner, Account, OrgA, AccountOrganizationRelationships.Primary),
            CancellationToken.None);
        await fixture.Admin.LinkOrganizationAsync(
            new LinkOrganizationRequest(owner, Account, OrgB, AccountOrganizationRelationships.Subordinate),
            CancellationToken.None);
        var storage = new MemoryObjectStorage();
        var tenantEndpoint = await scope.CreateRoleLoginForDatabaseAsync("storyforge_raw_tenant_app", platformDatabase: false);
        var options = new RawStoreSqlServerOptions(scope.Options.Platform, tenantEndpoint);
        var gate = new RawStoreHostedAreaGate([RawStoreHostedAreaGate.Retention, RawStoreHostedAreaGate.Runs, RawStoreHostedAreaGate.Projects, RawStoreHostedAreaGate.OrganizationSecurity, RawStoreHostedAreaGate.Artifacts]);
        var now = new DateTimeOffset(2027, 2, 1, 0, 0, 0, TimeSpan.Zero);
        var ts = Timestamp(now);
        var old30 = Timestamp(now.AddDays(-30).AddHours(-1));
        var old30Recent = Timestamp(now.AddDays(-30).AddHours(1));
        var old24 = Timestamp(now.AddHours(-24).AddHours(-1));
        var old24Recent = Timestamp(now.AddHours(-24).AddHours(1));
        var old7 = Timestamp(now.AddDays(-7).AddHours(-1));
        var old7Recent = Timestamp(now.AddDays(-7).AddHours(1));
        var old1h = Timestamp(now.AddHours(-1).AddMinutes(-1));
        var old1hRecent = Timestamp(now.AddHours(-1).AddMinutes(1));
        var old1d = Timestamp(now.AddDays(-1).AddHours(-1));
        var old1dRecent = Timestamp(now.AddDays(-1).AddHours(1));
        var future = Timestamp(now.AddDays(30));

        await InsertTenantRowsAsync(scope.Options, OrgA,
            ("projects", ProjectRow(OrgA, "proj_ret_a", "Retention A", ts)),
            ("runs", RunRow(OrgA, "proj_ret_a", "run_ret_a", ts)),
            ("runs", RunRow(OrgA, "proj_ret_a", "run_ret_a2", ts)));
        await InsertTenantRowsAsync(scope.Options, OrgB,
            ("projects", ProjectRow(OrgB, "proj_ret_b", "Retention B", ts)),
            ("runs", RunRow(OrgB, "proj_ret_b", "run_ret_b", ts)));

        await InsertTenantRowsAsync(scope.Options, OrgA,
            ("diagnostic_occurrences", DiagnosticRow(OrgA, "diag_old_a", old30, "proj_ret_a", "run_ret_a")),
            ("diagnostic_occurrences", DiagnosticRow(OrgA, "diag_boundary_a", Timestamp(now.AddDays(-30).AddMinutes(1)), "proj_ret_a", null)),
            ("diagnostic_occurrences", DiagnosticRow(OrgA, "diag_keep_a", Timestamp(now.AddHours(-1).AddMinutes(30)), "proj_ret_a", null)),
            ("run_leases", Row(("organization_id", OrgA), ("run_id", "run_ret_a"), ("owner_id", "w"), ("acquired_at", old24), ("expires_at", old24))),
            ("run_leases", Row(("organization_id", OrgA), ("run_id", "run_ret_a2"), ("owner_id", "w"), ("acquired_at", old24Recent), ("expires_at", old24Recent))),
            ("project_subresource_idempotency", IdempotencyRow(OrgA, "proj_ret_a", "idem_old_a", old24, old24)),
            ("project_subresource_idempotency", IdempotencyRow(OrgA, "proj_ret_a", "idem_keep_a", old24Recent, old24Recent)),
            ("service_identities", Row(("organization_id", OrgA), ("service_identity_id", "svc_ret_a"), ("name", "Service"), ("description", null), ("status", "active"), ("created_by_user_id", null), ("created_at", ts), ("updated_at", ts), ("revoked_at", null))),
            ("service_identity_tokens", Row(("organization_id", OrgA), ("token_id", "tok_old_a"), ("service_identity_id", "svc_ret_a"), ("name", "Token"), ("prefix", "p"), ("hash", "h1"), ("scopes", "read"), ("created_by_user_id", null), ("created_at", old30), ("expires_at", old30), ("last_used_at", null), ("revoked_at", null))),
            ("service_identity_tokens", Row(("organization_id", OrgA), ("token_id", "tok_revoked_a"), ("service_identity_id", "svc_ret_a"), ("name", "Token"), ("prefix", "p"), ("hash", "h2"), ("scopes", "read"), ("created_by_user_id", null), ("created_at", old30), ("expires_at", future), ("last_used_at", null), ("revoked_at", old30))),
            ("service_identity_tokens", Row(("organization_id", OrgA), ("token_id", "tok_keep_a"), ("service_identity_id", "svc_ret_a"), ("name", "Token"), ("prefix", "p"), ("hash", "h3"), ("scopes", "read"), ("created_by_user_id", null), ("created_at", old30), ("expires_at", old30Recent), ("last_used_at", null), ("revoked_at", null))),
            ("oauth_authorization_codes", Row(("organization_id", OrgA), ("code_hash", "code_old_a"), ("client_id", "client"), ("redirect_uri", "https://example.test/cb"), ("user_id", "user_a"), ("scopes", "read"), ("code_challenge", "challenge"), ("resource", "res"), ("created_at", old1h), ("expires_at", old1h), ("used_at", null))),
            ("oauth_authorization_codes", Row(("organization_id", OrgA), ("code_hash", "code_keep_a"), ("client_id", "client"), ("redirect_uri", "https://example.test/cb"), ("user_id", "user_a"), ("scopes", "read"), ("code_challenge", "challenge"), ("resource", "res"), ("created_at", old1hRecent), ("expires_at", old1hRecent), ("used_at", null))),
            ("mcp_delegations", Row(("organization_id", OrgA), ("delegation_id", "del_old_a"), ("delegation_hash", "dh1"), ("mcp_token_id", "mt1"), ("actor", "user_a"), ("user_id", "user_a"), ("scopes", "read"), ("audience", "aud"), ("created_at", old1h), ("expires_at", future), ("revoked_at", old1h))),
            ("mcp_delegations", Row(("organization_id", OrgA), ("delegation_id", "del_keep_a"), ("delegation_hash", "dh2"), ("mcp_token_id", "mt1"), ("actor", "user_a"), ("user_id", "user_a"), ("scopes", "read"), ("audience", "aud"), ("created_at", old1hRecent), ("expires_at", future), ("revoked_at", old1hRecent))),
            ("oauth_mcp_tokens", Row(("organization_id", OrgA), ("token_id", "mcp_old_a"), ("token_hash", "mh1"), ("name", "MCP"), ("prefix", "mp"), ("client_id", "client"), ("user_id", "user_a"), ("scopes", "read"), ("audience", "aud"), ("created_at", old1d), ("expires_at", old1d), ("last_used_at", null), ("revoked_at", null))),
            ("oauth_mcp_tokens", Row(("organization_id", OrgA), ("token_id", "mcp_keep_a"), ("token_hash", "mh2"), ("name", "MCP"), ("prefix", "mp"), ("client_id", "client"), ("user_id", "user_a"), ("scopes", "read"), ("audience", "aud"), ("created_at", old1dRecent), ("expires_at", old1dRecent), ("last_used_at", null), ("revoked_at", null))));
        await InsertTenantRowsAsync(scope.Options, OrgB,
            ("diagnostic_occurrences", DiagnosticRow(OrgB, "diag_old_b", old30, "proj_ret_b", "run_ret_b")),
            ("run_leases", Row(("organization_id", OrgB), ("run_id", "run_ret_b"), ("owner_id", "w"), ("acquired_at", old24), ("expires_at", old24))),
            ("project_subresource_idempotency", IdempotencyRow(OrgB, "proj_ret_b", "idem_old_b", old24, old24)),
            ("service_identities", Row(("organization_id", OrgB), ("service_identity_id", "svc_ret_b"), ("name", "Service"), ("description", null), ("status", "active"), ("created_by_user_id", null), ("created_at", ts), ("updated_at", ts), ("revoked_at", null))),
            ("service_identity_tokens", Row(("organization_id", OrgB), ("token_id", "tok_old_b"), ("service_identity_id", "svc_ret_b"), ("name", "Token"), ("prefix", "p"), ("hash", "hb1"), ("scopes", "read"), ("created_by_user_id", null), ("created_at", old30), ("expires_at", old30), ("last_used_at", null), ("revoked_at", null))));

        await InsertBulkDiagnosticsAsync(options, OrgA, now);
        await InsertPlatformRowsAsync(scope.Options, OrgA, now);
        await InsertPlatformRowsAsync(scope.Options, OrgB, now);

        var service = new RawStoreRetentionService(scope.Options, gate);
        var reportA = await service.RunOrganizationAsync(RawStoreTenantScope.Create(OrgA), "worker-a", now, CancellationToken.None);
        Assert.True(reportA.Succeeded);
        Assert.Null(reportA.FailureCode);
        Assert.Equal(1, reportA.Counts["diagnostics_expired"]);
        Assert.Equal(2, reportA.Counts["diagnostics_over_cap"]);
        Assert.Equal(1, reportA.Counts["run_leases"]);
        Assert.Equal(1, reportA.Counts["project_subresource_idempotency"]);
        Assert.Equal(2, reportA.Counts["service_identity_tokens"]);
        Assert.Equal(1, reportA.Counts["oauth_authorization_codes"]);
        Assert.Equal(1, reportA.Counts["mcp_delegations"]);
        Assert.Equal(1, reportA.Counts["oauth_mcp_tokens"]);
        Assert.Equal(2, reportA.Counts["sessions"]);
        Assert.Equal(2, reportA.Counts["api_tokens"]);
        Assert.Equal(2, reportA.Counts["pairing_codes"]);
        Assert.Equal(50_000, await CountTenantAsync(scope.Options, OrgA, "diagnostic_occurrences"));
        Assert.Equal(1, await CountTenantAsync(scope.Options, OrgA, "run_leases"));
        Assert.Equal(1, await CountTenantAsync(scope.Options, OrgA, "project_subresource_idempotency"));
        Assert.Equal(1, await CountTenantAsync(scope.Options, OrgA, "service_identity_tokens"));
        Assert.Equal(1, await CountTenantAsync(scope.Options, OrgA, "oauth_authorization_codes"));
        Assert.Equal(1, await CountTenantAsync(scope.Options, OrgA, "mcp_delegations"));
        Assert.Equal(1, await CountTenantAsync(scope.Options, OrgA, "oauth_mcp_tokens"));
        Assert.Equal(0, await CountTenantAsync(scope.Options, OrgA, "diagnostic_occurrences", "WHERE occurrence_id = N'diag_boundary_a'"));
        Assert.Equal(1, await CountTenantAsync(scope.Options, OrgA, "diagnostic_occurrences", "WHERE occurrence_id = N'diag_keep_a'"));
        Assert.Equal(0, await CountTenantAsync(scope.Options, OrgA, "diagnostic_occurrences", "WHERE occurrence_id = N'diag_old_a'"));
        Assert.Equal(1, await CountTenantAsync(scope.Options, OrgB, "diagnostic_occurrences"));
        Assert.Equal(1, await CountTenantAsync(scope.Options, OrgB, "run_leases"));
        Assert.Equal(1, await CountTenantAsync(scope.Options, OrgB, "project_subresource_idempotency"));
        Assert.Equal(1, await CountTenantAsync(scope.Options, OrgB, "service_identity_tokens"));
        Assert.Equal(3, await CountPlatformAsync(scope.Options, OrgB, "sessions"));
        Assert.Equal(3, await CountPlatformAsync(scope.Options, OrgB, "api_tokens"));
        Assert.Equal(3, await CountPlatformAsync(scope.Options, OrgB, "pairing_codes"));

        await using (var held = await RawStoreScopedSession.OpenAsync(scope.Options, RawStoreTenantScope.Create(OrgA), CancellationToken.None))
        {
            var lockResult = await RawStoreSqlData.ScalarLongAsync(
                held.Connection,
                held.Transaction,
                """
                DECLARE @result int;
                EXEC @result = sp_getapplock
                    @Resource = N'rawstore_retention:org_raw_alpha',
                    @LockMode = N'Exclusive', @LockOwner = N'Transaction', @LockTimeout = 0;
                SELECT @result;
                """,
                null,
                CancellationToken.None);
            Assert.True(lockResult >= 0);
            var busy = await service.RunOrganizationAsync(
                RawStoreTenantScope.Create(OrgA), "worker-b", now, CancellationToken.None);
            Assert.False(busy.Succeeded);
            Assert.Equal("worker_lease_busy", busy.FailureCode);
            await held.CommitAsync(CancellationToken.None);
        }

        var workerJobA = await fixture.Plane.Deletions.CreateAsync(
            new CreateDeletionJobRequest(owner, "ret_worker_a", Account, OrgA, DeletionJobKinds.RetentionPurge),
            CancellationToken.None);
        var workerJobB = await fixture.Plane.Deletions.CreateAsync(
            new CreateDeletionJobRequest(owner, "ret_worker_b", Account, OrgB, DeletionJobKinds.RetentionPurge),
            CancellationToken.None);
        var worker = new RawStoreRetentionWorker(scope.Options, gate);
        var workerReport = await worker.RunJobsAsync(
            fixture.Plane.Deletions,
            storage,
            "worker-main",
            [workerJobA.DeletionId, workerJobB.DeletionId],
            now,
            CancellationToken.None);
        Assert.True(workerReport.Succeeded);
        Assert.Equal(2, workerReport.Organizations.Count);
        Assert.Equal(0, await CountTenantAsync(scope.Options, OrgB, "diagnostic_occurrences"));
        Assert.Equal(0, await CountTenantAsync(scope.Options, OrgB, "run_leases"));
        Assert.Equal(0, await CountTenantAsync(scope.Options, OrgB, "project_subresource_idempotency"));
        Assert.Equal(0, await CountTenantAsync(scope.Options, OrgB, "service_identity_tokens"));
        Assert.Equal(1, await CountPlatformAsync(scope.Options, OrgB, "sessions"));
        Assert.Equal(1, await CountPlatformAsync(scope.Options, OrgB, "api_tokens"));
        Assert.Equal(1, await CountPlatformAsync(scope.Options, OrgB, "pairing_codes"));
        Assert.Equal(1, await CountTenantAsync(scope.Options, OrgB, "projects"));

        await InsertTenantRowsAsync(scope.Options, OrgB,
            ("diagnostic_occurrences", DiagnosticRow(OrgB, "diag_job_b", Timestamp(now.AddDays(-31)), "proj_ret_b", null)));
        var scheduledFor = now.AddMinutes(5);
        var retentionJob = await fixture.Plane.Deletions.CreateAsync(
            new CreateDeletionJobRequest(
                owner,
                "ret_raw_b",
                Account,
                OrgB,
                DeletionJobKinds.RetentionPurge,
                ScheduledFor: scheduledFor),
            CancellationToken.None);
        await Assert.ThrowsAsync<PlatformValidationException>(() =>
            service.RunJobAsync(
                fixture.Plane.Deletions,
                storage,
                retentionJob.DeletionId,
                "worker-job",
                now,
                CancellationToken.None));
        var ran = await service.RunJobAsync(
            fixture.Plane.Deletions,
            storage,
            retentionJob.DeletionId,
            "worker-job",
            scheduledFor,
            CancellationToken.None);
        Assert.Equal(DeletionJobStatuses.Succeeded, ran.Status);
        Assert.Equal(0, await CountTenantAsync(scope.Options, OrgB, "diagnostic_occurrences"));
        Assert.StartsWith($"tenants/{Account}/{OrgB}/retention/", ran.CertificateObjectKey, StringComparison.Ordinal);
        var evidenceRead = await storage.GetAsync(
            new ObjectStorageScope(Account, OrgB), "retention/ret_raw_b.json", CancellationToken.None);
        Assert.NotNull(evidenceRead);
        var evidence = JsonNode.Parse(Encoding.UTF8.GetString(evidenceRead!.Content))!.AsObject();
        Assert.Equal("cronusflow-retention-evidence", evidence["format"]!.GetValue<string>());
        Assert.Equal(1, evidence["counts"]!["diagnostics_expired"]!.GetValue<long>());
    }

    [RawStoreSqlServerFact]
    public async Task Hosted_project_backup_includes_23_excludes_3_cleans_overwrite_and_restores_legacy()
    {
        await using var scope = await RawStoreSqlServerTestScope.CreateAsync();
        await RawStoreSqlServerDatabase.InitializeAsync(scope.Options, CancellationToken.None);
        var storage = new MemoryObjectStorage();
        var gate = new RawStoreHostedAreaGate([RawStoreHostedAreaGate.ProjectBackup, RawStoreHostedAreaGate.Projects, RawStoreHostedAreaGate.Runs, RawStoreHostedAreaGate.Artifacts, RawStoreHostedAreaGate.QaBatches, RawStoreHostedAreaGate.OrganizationSecurity, RawStoreHostedAreaGate.Connections]);
        var now = new DateTimeOffset(2027, 1, 5, 12, 0, 0, TimeSpan.Zero);
        const string projectId = "proj_bkp_a";
        const string path = "projects/proj_bkp_a/artifacts/report.txt";
        await SeedFullProjectGraphAsync(scope.Options, OrgA, projectId, "run_bkp_a", path, now);
        var storageScope = new ObjectStorageScope(Account, OrgA);
        var service = new RawStoreProjectBackupService(scope.Options, gate, storage);
        var backup = await service.CreateAsync(
            storageScope,
            projectId,
            expiresAt: now.AddDays(30),
            cancellationToken: CancellationToken.None);
        Assert.Equal(2, backup.FormatVersion);
        Assert.StartsWith($"projects/{projectId}/backups/", backup.RelativeKey, StringComparison.Ordinal);
        Assert.StartsWith($"tenants/{Account}/{OrgA}/projects/{projectId}/", backup.Object.Key, StringComparison.Ordinal);
        var archive = await storage.GetAsync(storageScope, backup.RelativeKey, CancellationToken.None);
        Assert.NotNull(archive);
        var manifest = ReadManifest(archive!.Content);
        Assert.Equal(RawStoreProjectBackupService.FormatName, manifest["format"]!.GetValue<string>());
        Assert.Equal(2, manifest["version"]!.GetValue<int>());
        Assert.Equal(23, manifest["tables"]!.AsArray().Count);
        var included = manifest["includedTables"]!.AsArray().Select(node => node!.GetValue<string>()).ToHashSet(StringComparer.Ordinal);
        Assert.Equal(RawStoreProjectBackupService.IncludedTables.ToHashSet(StringComparer.Ordinal), included);
        var excluded = manifest["excludedTables"]!.AsArray().Select(node => node!["table"]!.GetValue<string>()).ToArray();
        Assert.Equal(RawStoreProjectBackupService.ExcludedTables, excluded);
        Assert.DoesNotContain("diagnostic_occurrences", included);
        Assert.DoesNotContain("run_leases", included);
        Assert.DoesNotContain("project_subresource_idempotency", included);

        var snapshotCounts = await CountProjectTablesAsync(scope.Options, OrgA, projectId);
        Assert.All(RawStoreProjectBackupService.IncludedTables, table => Assert.True(snapshotCounts[table] > 0, table));
        Assert.Equal(1, snapshotCounts["diagnostic_occurrences"]);
        Assert.Equal(1, snapshotCounts["run_leases"]);
        Assert.Equal(1, snapshotCounts["project_subresource_idempotency"]);

        await InsertTenantRowsAsync(scope.Options, OrgA,
            ("qa_reviews", Row(("organization_id", OrgA), ("review_id", "review_extra_live"), ("project_id", projectId), ("decision", "rejected"), ("note", "added after backup"), ("actor", "user_a"), ("created_at", Timestamp(now.AddHours(1))))),
            ("runs", RunRow(OrgA, projectId, "run_bkp_post", Timestamp(now.AddHours(1)))),
            ("diagnostic_occurrences", DiagnosticRow(OrgA, "diag_after_bkp", Timestamp(now.AddHours(1)), projectId, "run_bkp_a")),
            ("diagnostic_occurrences", DiagnosticRow(OrgA, "diag_post_run", Timestamp(now.AddHours(1)), projectId, "run_bkp_post")));
        var restored = await service.RestoreAsync(
            storageScope,
            backup.RelativeKey,
            projectId,
            overwrite: true,
            CancellationToken.None);
        Assert.Equal(2, restored.FormatVersion);
        Assert.Equal(23, restored.IncludedTableCount);
        Assert.Equal(3, restored.PreservedDiagnostics);
        var restoredCounts = await CountProjectTablesAsync(scope.Options, OrgA, projectId);
        foreach (var table in RawStoreProjectBackupService.IncludedTables)
        {
            Assert.True(snapshotCounts[table] == restoredCounts[table], $"Count mismatch for {table}.");
        }

        Assert.Equal(3, restoredCounts["diagnostic_occurrences"]);
        Assert.Equal(0, restoredCounts["run_leases"]);
        Assert.Equal(0, restoredCounts["project_subresource_idempotency"]);
        await using (var diagCheck = await RawStoreScopedSession.OpenAsync(scope.Options, RawStoreTenantScope.Create(OrgA), CancellationToken.None))
        {
            var diagnostics = await RawStoreSqlData.ReadRowsAsync(
                diagCheck.Connection,
                diagCheck.Transaction,
                "diagnostic_occurrences",
                "occurrence_id = N'diag_post_run'",
                null,
                CancellationToken.None);
            var orphan = Assert.Single(diagnostics);
            Assert.Null(orphan["run_id"]);
            await diagCheck.CommitAsync(CancellationToken.None);
        }

        var tamperedMembership = RewriteArchiveTable(archive.Content, "batch_runs", row =>
        {
            row["run_id"] = "run_outside_project";
            return row;
        });
        const string tamperedKey = "projects/proj_bkp_a/backups/tampered.cfproject";
        await storage.PutAsync(
            new ObjectStoragePutRequest(storageScope, tamperedKey, tamperedMembership, RawStoreProjectBackupService.ContentType, ObjectStorageRetentionClass.Temporary),
            "seed-tampered-project",
            CancellationToken.None);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.RestoreAsync(storageScope, tamperedKey, projectId, overwrite: true, CancellationToken.None));

        var legacyArchive = ConvertToLegacyArchive(archive.Content);
        const string legacyKey = "projects/proj_bkp_a/backups/legacy-v1.cfproject";
        await storage.PutAsync(
            new ObjectStoragePutRequest(storageScope, legacyKey, legacyArchive, RawStoreProjectBackupService.ContentType, ObjectStorageRetentionClass.Temporary),
            "seed-legacy-project",
            CancellationToken.None);
        await using (var mutate = await RawStoreScopedSession.OpenAsync(scope.Options, RawStoreTenantScope.Create(OrgA), CancellationToken.None))
        {
            await RawStoreSqlData.ExecuteAsync(
                mutate.Connection,
                mutate.Transaction,
                "UPDATE dbo.projects SET name = N'Live Changed' WHERE project_id = N'proj_bkp_a';",
                CancellationToken.None);
            await mutate.CommitAsync(CancellationToken.None);
        }

        var legacyRestore = await service.RestoreAsync(
            storageScope,
            legacyKey,
            projectId,
            overwrite: true,
            CancellationToken.None);
        Assert.Equal(1, legacyRestore.FormatVersion);
        Assert.Equal(13, legacyRestore.IncludedTableCount);
        var legacyCounts = await CountProjectTablesAsync(scope.Options, OrgA, projectId);
        foreach (var table in RawStoreProjectBackupService.AddedTables)
        {
            Assert.True(legacyCounts[table] == 0, $"Legacy restore left rows in {table}.");
        }

        Assert.Equal(3, legacyCounts["diagnostic_occurrences"]);
        Assert.Equal(0, legacyCounts["run_leases"]);
        Assert.Equal(0, legacyCounts["project_subresource_idempotency"]);
        await using (var check = await RawStoreScopedSession.OpenAsync(scope.Options, RawStoreTenantScope.Create(OrgA), CancellationToken.None))
        {
            var name = await RawStoreSqlData.ScalarLongAsync(
                check.Connection,
                check.Transaction,
                "SELECT COUNT(*) FROM dbo.projects WHERE project_id = @p AND name = N'Backup Project';",
                new Dictionary<string, object?> { ["@p"] = projectId },
                CancellationToken.None);
            Assert.Equal(1, name);
            await check.CommitAsync(CancellationToken.None);
        }

        await storage.PutAsync(
            new ObjectStoragePutRequest(storageScope, "projects/other_project/backups/keep.cfproject", [9], "application/octet-stream", ObjectStorageRetentionClass.Temporary),
            "seed-other-project-backup",
            CancellationToken.None);
        var outside = await Assert.ThrowsAsync<RawStoreScopeException>(() =>
            service.DeleteBackupObjectsAsync(
                storageScope,
                projectId,
                [backup.RelativeKey, "projects/other_project/backups/keep.cfproject"],
                CancellationToken.None));
        Assert.Equal("project_prefix_invalid", outside.Code);
        Assert.NotNull(await storage.GetMetadataAsync(storageScope, backup.RelativeKey, CancellationToken.None));
        var deleted = await service.DeleteBackupObjectsAsync(
            storageScope,
            projectId,
            [backup.RelativeKey, legacyKey],
            CancellationToken.None);
        Assert.Equal(2, deleted.Count);
        Assert.All(deleted, item => Assert.True(item.Deleted));
        Assert.Null(await storage.GetMetadataAsync(storageScope, backup.RelativeKey, CancellationToken.None));
        Assert.NotNull(await storage.GetMetadataAsync(storageScope, "projects/other_project/backups/keep.cfproject", CancellationToken.None));
        Assert.Null(await storage.GetMetadataAsync(new ObjectStorageScope(Account, OrgB), "projects/other_project/backups/keep.cfproject", CancellationToken.None));
    }

    private static string Timestamp(DateTimeOffset value) =>
        value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    private static JsonObject Row(params (string Name, object? Value)[] values)
    {
        var row = new JsonObject();
        foreach (var (name, value) in values)
        {
            row[name] = value switch
            {
                null => null,
                string text => JsonValue.Create(text),
                int number => JsonValue.Create(number),
                long big => JsonValue.Create(big),
                double real => JsonValue.Create(real),
                float single => JsonValue.Create((double)single),
                byte[] bytes => JsonValue.Create(Convert.ToBase64String(bytes)),
                bool flag => JsonValue.Create(flag),
                _ => JsonValue.Create(Convert.ToString(value, CultureInfo.InvariantCulture)),
            };
        }

        return row;
    }

    private static JsonObject ProjectRow(string org, string projectId, string name, string timestamp) =>
        Row(
            ("organization_id", org),
            ("project_id", projectId),
            ("name", name),
            ("description", null),
            ("status", "active"),
            ("settings_json", "{}"),
            ("root_directory", "/hosted/" + projectId),
            ("created_at", timestamp),
            ("updated_at", timestamp),
            ("owner_user_id", null));

    private static JsonObject RunRow(string org, string projectId, string runId, string timestamp) =>
        Row(
            ("organization_id", org),
            ("run_id", runId),
            ("workflow_id", "wf_1"),
            ("workflow_version", "1.0.0"),
            ("package_path", "packages/wf_1"),
            ("status", "completed"),
            ("provider", null),
            ("model", null),
            ("inputs_json", "{}"),
            ("error", null),
            ("created_at", timestamp),
            ("updated_at", timestamp),
            ("out_path", null),
            ("project_id", projectId));

    private static JsonObject DiagnosticRow(string org, string id, string createdAt, string? projectId, string? runId) =>
        Row(
            ("organization_id", org),
            ("occurrence_id", id),
            ("created_at", createdAt),
            ("severity", "error"),
            ("category", "workflow"),
            ("source_boundary", "runtime"),
            ("operation", "run"),
            ("code", "code"),
            ("message", "message"),
            ("fingerprint", "fp"),
            ("fingerprint_version", "1"),
            ("project_id", projectId),
            ("run_id", runId));

    private static JsonObject IdempotencyRow(string org, string projectId, string key, string createdAt, string expiresAt) =>
        Row(
            ("organization_id", org),
            ("project_id", projectId),
            ("actor_user_id", "user_a"),
            ("route_key", "POST /runs"),
            ("idempotency_key", key),
            ("request_fingerprint", "fp"),
            ("response_status", 201),
            ("resource_id", "res"),
            ("resource_version", 1),
            ("response_json", "{}"),
            ("created_at", createdAt),
            ("expires_at", expiresAt),
            ("key_version", 1),
            ("key_hash", SHA256.HashData(Encoding.UTF8.GetBytes($"{org}|{projectId}|{key}"))));

    private static async Task InsertTenantRowsAsync(
        RawStoreSqlServerOptions options,
        string organizationId,
        params (string Table, JsonObject Row)[] rows)
    {
        await using var session = await RawStoreScopedSession.OpenAsync(
            options,
            RawStoreTenantScope.Create(organizationId),
            CancellationToken.None);
        foreach (var (table, row) in rows)
        {
            await RawStoreSqlData.InsertRowsAsync(
                session.Connection,
                session.Transaction,
                table,
                [row],
                CancellationToken.None);
        }

        await session.CommitAsync(CancellationToken.None);
    }

    private static async Task SeedFullProjectGraphAsync(
        RawStoreSqlServerOptions options,
        string org,
        string projectId,
        string runId,
        string indexPath,
        DateTimeOffset now)
    {
        var ts = Timestamp(now);
        var future = Timestamp(now.AddDays(1));
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{org}|{projectId}"));
        var artifactId = "artifact_" + projectId;
        await using var session = await RawStoreScopedSession.OpenAsync(
            options,
            RawStoreTenantScope.Create(org),
            CancellationToken.None);
        async Task Add(string table, JsonObject row) =>
            await RawStoreSqlData.InsertRowsAsync(
                session.Connection,
                session.Transaction,
                table,
                [row],
                CancellationToken.None);

        await Add("projects", ProjectRow(org, projectId, "Backup Project", ts));
        await Add("project_milestones", Row(
            ("organization_id", org), ("milestone_id", "ms_" + projectId), ("project_id", projectId),
            ("title", "Milestone"), ("description", null), ("due_date", "2027-02-01"),
            ("time_zone", "UTC"), ("status", "open"), ("completed_at", null),
            ("created_at", ts), ("updated_at", ts)));
        await Add("project_deliverable_targets", Row(
            ("organization_id", org), ("deliverable_target_id", "dt_" + projectId), ("project_id", projectId),
            ("workflow_id", "wf_1"), ("workflow_version", "1.0.0"), ("output_name", "out"),
            ("target_date", "2027-02-01"), ("time_zone", "UTC"), ("created_at", ts), ("updated_at", ts)));
        await Add("runs", RunRow(org, projectId, runId, ts));
        await Add("run_steps", Row(
            ("organization_id", org), ("run_id", runId), ("step_id", "step_1"), ("attempt", 1),
            ("status", "completed"), ("outputs_json", null), ("diagnostics_json", null),
            ("evaluation_json", null), ("provider", null), ("model", null), ("request_id", null),
            ("started_at", ts), ("finished_at", ts), ("service_kind", null), ("connection_id", null), ("operation", null)));
        await Add("run_events", Row(
            ("organization_id", org), ("run_id", runId), ("sequence", 1), ("type", "started"),
            ("payload_json", "{}"), ("created_at", ts)));
        await Add("run_feedback", Row(
            ("organization_id", org), ("run_id", runId), ("step_id", "step_1"),
            ("evaluation_step_id", "eval_1"), ("evaluation_attempt", 1),
            ("feedback_json", "{}"), ("created_at", ts)));
        await Add("approvals", Row(
            ("organization_id", org), ("run_id", runId), ("step_id", "step_1"), ("round", 1),
            ("decision", "approved"), ("actor", "user_a"), ("note", null), ("decided_at", ts)));
        await Add("approval_rounds", Row(
            ("organization_id", org), ("approval_round_id", "ar_" + projectId), ("run_id", runId),
            ("step_id", "step_1"), ("round", 1), ("opened_at", ts), ("due_at", null),
            ("time_zone", null), ("closed_at", null)));
        await Add("run_artifacts", Row(
            ("organization_id", org), ("run_id", runId), ("step_id", "step_1"), ("attempt", 1),
            ("artifact_id", artifactId), ("media_type", "text/plain"), ("relative_path", indexPath),
            ("byte_length", 10), ("source", "step"), ("created_at", ts), ("project_id", projectId)));
        await Add("run_leases", Row(
            ("organization_id", org), ("run_id", runId), ("owner_id", "worker"),
            ("acquired_at", ts), ("expires_at", future)));
        await Add("project_artifacts", Row(
            ("organization_id", org), ("project_id", projectId), ("artifact_id", artifactId),
            ("version", 1), ("artifact_type", "report"), ("status", "ready"),
            ("content_hash", "hash"), ("run_id", null), ("step_id", null), ("attempt", null),
            ("created_at", ts), ("producer_kind", "report_generation"),
            ("report_generation_id", "rg_" + projectId), ("media_type", "text/plain"),
            ("byte_length", 10), ("relative_path", indexPath), ("file_name", "report.txt")));
        await Add("project_artifact_edges", Row(
            ("organization_id", org), ("project_id", projectId), ("child_artifact_id", artifactId),
            ("child_version", 1), ("parent_artifact_id", "parent"), ("parent_version", 1), ("role", "derived")));
        await Add("project_uploads", Row(
            ("organization_id", org), ("project_id", projectId), ("artifact_id", "upload_" + projectId),
            ("file_name", "upload.txt"), ("media_type", "text/plain"), ("byte_length", 5),
            ("relative_path", "projects/" + projectId + "/uploads/upload.txt"), ("created_at", ts)));
        await Add("artifact_decisions", Row(
            ("organization_id", org), ("project_id", projectId), ("artifact_id", artifactId),
            ("version", 1), ("decision", "approved"), ("comment", null), ("actor", "user_a"), ("decided_at", ts)));
        await Add("artifact_ratings", Row(
            ("organization_id", org), ("project_id", projectId), ("artifact_id", artifactId),
            ("version", 1), ("score", 5), ("note", null), ("actor", "user_a"), ("created_at", ts)));
        await Add("artifact_revisions", Row(
            ("organization_id", org), ("revision_id", "rev_" + projectId), ("project_id", projectId),
            ("artifact_id", artifactId), ("source_version", 1), ("result_version", 2),
            ("instruction", "Improve"), ("actor", "user_a"), ("status", "completed"), ("created_at", ts)));
        await Add("artifact_active_versions", Row(
            ("organization_id", org), ("project_id", projectId), ("artifact_id", artifactId),
            ("version", 1), ("updated_at", ts)));
        await Add("qa_reports", Row(
            ("organization_id", org), ("report_id", "qa_report_" + projectId), ("project_id", projectId),
            ("summary_json", "{}"), ("created_at", ts)));
        await Add("qa_judgments", Row(
            ("organization_id", org), ("judgment_id", "qa_judgment_" + projectId), ("project_id", projectId),
            ("model", "model"), ("result", "pass"), ("created_at", ts)));
        await Add("qa_calibrations", Row(
            ("organization_id", org), ("calibration_id", "qa_calibration_" + projectId), ("project_id", projectId),
            ("value", 0.5), ("actor", "user_a"), ("created_at", ts)));
        await Add("qa_reviews", Row(
            ("organization_id", org), ("review_id", "qa_review_" + projectId), ("project_id", projectId),
            ("decision", "approved"), ("note", null), ("actor", "user_a"), ("created_at", ts)));
        await Add("batches", Row(
            ("organization_id", org), ("batch_id", "batch_" + projectId), ("project_id", projectId),
            ("workflow_id", "wf_1"), ("workflow_version", "1.0.0"), ("created_at", ts)));
        await Add("batch_runs", Row(
            ("organization_id", org), ("batch_id", "batch_" + projectId), ("run_id", runId), ("position", 0)));
        await Add("diagnostic_occurrences", DiagnosticRow(org, "diag_" + projectId, ts, projectId, runId));
        await Add("project_subresource_idempotency", IdempotencyRow(org, projectId, "idem_" + projectId, ts, future));
        await Add("role_assignments", Row(
            ("organization_id", org), ("assignment_id", "ra_" + projectId), ("scope_type", "organization"),
            ("scope_id", org), ("principal_type", "user"), ("principal_id", "user_a"),
            ("role_id", "owner"), ("assigned_by_user_id", null), ("created_at", ts), ("revoked_at", null)));
        await Add("service_identities", Row(
            ("organization_id", org), ("service_identity_id", "svc_" + projectId), ("name", "Service"),
            ("description", null), ("status", "active"), ("created_by_user_id", null),
            ("created_at", ts), ("updated_at", ts), ("revoked_at", null)));
        await Add("service_identity_tokens", Row(
            ("organization_id", org), ("token_id", "tok_" + projectId), ("service_identity_id", "svc_" + projectId),
            ("name", "Token"), ("prefix", "tok"), ("hash", "hash_" + projectId), ("scopes", "read"),
            ("created_by_user_id", null), ("created_at", ts), ("expires_at", future),
            ("last_used_at", null), ("revoked_at", null)));
        await Add("organization_invitations", Row(
            ("organization_id", org), ("invitation_id", "inv_" + projectId), ("invited_user_id", "invitee"),
            ("invited_by_user_id", null), ("roles_json", "[]"), ("status", "pending"),
            ("created_at", ts), ("updated_at", ts), ("responded_at", null)));
        await Add("organization_agents", Row(
            ("organization_id", org), ("agent_id", "agent_" + projectId),
            ("service_identity_id", "svc_" + projectId), ("current_instruction_revision", 1)));
        await Add("organization_agent_revisions", Row(
            ("organization_id", org), ("agent_id", "agent_" + projectId), ("revision", 1),
            ("instructions", "Be helpful"), ("instructions_sha256", "sha"),
            ("created_by_user_id", null), ("created_at", ts)));
        await Add("service_connections", Row(
            ("organization_id", org), ("connection_id", "conn_" + projectId), ("owner_user_id", null),
            ("service_kind", "llm"), ("label", "Connection"), ("account_label", null),
            ("auth_scheme", "api_key"), ("public_config_json", "{}"), ("secret_ref", "secret_" + projectId),
            ("status", "active"), ("created_at", ts), ("updated_at", ts),
            ("verified_at", null), ("verification_json", null)));
        await Add("project_connection_grants", Row(
            ("organization_id", org), ("grant_id", "grant_" + projectId), ("project_id", projectId),
            ("connection_id", "conn_" + projectId), ("service_kind", "llm"),
            ("operations_json", "{}"), ("granted_by_user_id", "user_a"), ("created_at", ts), ("revoked_at", null)));
        await Add("project_connection_defaults", Row(
            ("organization_id", org), ("project_id", projectId), ("service_kind", "llm"),
            ("connection_id", "conn_" + projectId)));
        await Add("oauth_authorization_codes", Row(
            ("organization_id", org), ("code_hash", "oauth_code_" + projectId), ("client_id", "client"),
            ("redirect_uri", "https://example.test/cb"), ("user_id", "user_a"), ("scopes", "read"),
            ("code_challenge", "challenge"), ("resource", "res"), ("created_at", ts), ("expires_at", future)));
        await Add("mcp_delegations", Row(
            ("organization_id", org), ("delegation_id", "mcp_del_" + projectId),
            ("delegation_hash", "delegation_hash_" + projectId), ("mcp_token_id", "mcp_tok_" + projectId),
            ("actor", "user_a"), ("user_id", "user_a"), ("scopes", "read"), ("audience", "aud"),
            ("created_at", ts), ("expires_at", future), ("revoked_at", null)));
        await Add("oauth_mcp_tokens", Row(
            ("organization_id", org), ("token_id", "mcp_tok_" + projectId),
            ("token_hash", "mcp_hash_" + projectId), ("name", "MCP"), ("prefix", "mcp"),
            ("client_id", "client"), ("user_id", "user_a"), ("scopes", "read"), ("audience", "aud"),
            ("created_at", ts), ("expires_at", future), ("last_used_at", null), ("revoked_at", null)));
        await session.CommitAsync(CancellationToken.None);
    }

    private static async Task InsertBulkDiagnosticsAsync(
        RawStoreSqlServerOptions options,
        string organizationId,
        DateTimeOffset now)
    {
        await using var session = await RawStoreScopedSession.OpenAsync(
            options,
            RawStoreTenantScope.Create(organizationId),
            CancellationToken.None);
        await using var command = session.Connection.CreateCommand();
        command.Transaction = session.Transaction;
        command.CommandText = """
            WITH numbers AS (
                SELECT TOP (50000) ROW_NUMBER() OVER (ORDER BY (SELECT NULL)) - 1 AS n
                FROM sys.all_objects AS a CROSS JOIN sys.all_objects AS b
            )
            INSERT INTO dbo.diagnostic_occurrences
                (organization_id, occurrence_id, created_at, severity, category, source_boundary,
                 operation, code, message, fingerprint, fingerprint_version)
            SELECT @org, N'diag_bulk_' + CAST(n AS nvarchar(10)), @ts, N'info', N'workflow',
                   N'runtime', N'run', N'code', N'message', N'fp', N'1'
            FROM numbers;
            """;
        command.Parameters.AddWithValue("@org", organizationId);
        command.Parameters.AddWithValue("@ts", Timestamp(now.AddHours(-1)));
        await command.ExecuteNonQueryAsync();
        await session.CommitAsync(CancellationToken.None);
    }

    private static async Task InsertPlatformRowsAsync(
        RawStoreSqlServerOptions options,
        string organizationId,
        DateTimeOffset now)
    {
        var old30 = Timestamp(now.AddDays(-30).AddHours(-1));
        var old30Recent = Timestamp(now.AddDays(-30).AddHours(1));
        var old7 = Timestamp(now.AddDays(-7).AddHours(-1));
        var old7Recent = Timestamp(now.AddDays(-7).AddHours(1));
        var future = Timestamp(now.AddDays(30));
        var ts = Timestamp(now);
        await using var connection = new SqlConnection(options.Platform.CreateConnectionString());
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO dbo.sessions (id_hash, actor, scopes, csrf_hash, kind, created_at, expires_at, revoked_at, user_id, organization_id)
            VALUES
                (@org + N'_s_old', N'user', N'read', NULL, N'web', @ts, @old30, NULL, N'user', @org),
                (@org + N'_s_recent', N'user', N'read', NULL, N'web', @ts, @old30Recent, NULL, N'user', @org),
                (@org + N'_s_revoked', N'user', N'read', NULL, N'web', @ts, @future, @old30, N'user', @org);
            INSERT INTO dbo.api_tokens (token_id, name, prefix, hash, scopes, created_at, expires_at, last_used_at, revoked_at, user_id, organization_id)
            VALUES
                (@org + N'_t_old', N'Token', N'p', @org + N'_h1', N'read', @ts, @old30, NULL, NULL, N'user', @org),
                (@org + N'_t_recent', N'Token', N'p', @org + N'_h2', N'read', @ts, @old30Recent, NULL, NULL, N'user', @org),
                (@org + N'_t_revoked', N'Token', N'p', @org + N'_h3', N'read', @ts, @future, NULL, @old30, N'user', @org);
            INSERT INTO dbo.pairing_codes (code_hash, scopes, device_name, created_at, expires_at, used_at, user_id, organization_id)
            VALUES
                (@org + N'_p_used', N'read', N'Device', @ts, @future, @old7, N'user', @org),
                (@org + N'_p_expired', N'read', N'Device', @ts, @old7, NULL, N'user', @org),
                (@org + N'_p_recent', N'read', N'Device', @ts, @old7Recent, NULL, N'user', @org);
            """;
        command.Parameters.AddWithValue("@org", organizationId);
        command.Parameters.AddWithValue("@ts", ts);
        command.Parameters.AddWithValue("@old30", old30);
        command.Parameters.AddWithValue("@old30Recent", old30Recent);
        command.Parameters.AddWithValue("@future", future);
        command.Parameters.AddWithValue("@old7", old7);
        command.Parameters.AddWithValue("@old7Recent", old7Recent);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<long> CountTenantAsync(
        RawStoreSqlServerOptions options,
        string organizationId,
        string table,
        string whereClause = "")
    {
        await using var session = await RawStoreScopedSession.OpenAsync(
            options,
            RawStoreTenantScope.Create(organizationId),
            CancellationToken.None);
        var count = await RawStoreSqlData.ScalarLongAsync(
            session.Connection,
            session.Transaction,
            $"SELECT COUNT(*) FROM dbo.[{table}] {whereClause};",
            null,
            CancellationToken.None);
        await session.CommitAsync(CancellationToken.None);
        return count;
    }

    private static async Task<long> CountPlatformAsync(
        RawStoreSqlServerOptions options,
        string organizationId,
        string table)
    {
        await using var connection = new SqlConnection(options.Platform.CreateConnectionString());
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT COUNT(*) FROM dbo.[{table}] WHERE organization_id = @org;";
        command.Parameters.AddWithValue("@org", organizationId);
        var value = await command.ExecuteScalarAsync();
        return value is null or DBNull ? 0L : Convert.ToInt64(value, CultureInfo.InvariantCulture);
    }

    private static async Task<Dictionary<string, long>> CountProjectTablesAsync(
        RawStoreSqlServerOptions options,
        string organizationId,
        string projectId)
    {
        var tables = RawStoreSqlServerSchema.TenantTables
            .Where(table => table is "projects" or "project_milestones" or "project_deliverable_targets"
                or "runs" or "run_steps" or "run_feedback" or "run_events" or "approvals"
                or "approval_rounds" or "run_artifacts" or "project_artifacts"
                or "project_artifact_edges" or "project_uploads" or "artifact_decisions"
                or "artifact_ratings" or "artifact_revisions" or "artifact_active_versions"
                or "qa_reports" or "qa_judgments" or "qa_calibrations" or "qa_reviews"
                or "batches" or "batch_runs" or "diagnostic_occurrences" or "run_leases"
                or "project_subresource_idempotency")
            .ToArray();
        await using var session = await RawStoreScopedSession.OpenAsync(
            options,
            RawStoreTenantScope.Create(organizationId),
            CancellationToken.None);
        var counts = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var table in tables)
        {
            var filter = table switch
            {
                "run_steps" or "run_feedback" or "run_events" or "approvals" or "approval_rounds"
                    or "run_artifacts" or "run_leases" =>
                    "run_id IN (SELECT run_id FROM dbo.runs WHERE project_id = @project)",
                "batch_runs" =>
                    "batch_id IN (SELECT batch_id FROM dbo.batches WHERE project_id = @project)",
                _ => "project_id = @project",
            };
            await using var command = session.Connection.CreateCommand();
            command.Transaction = session.Transaction;
            command.CommandText = $"SELECT COUNT(*) FROM dbo.[{table}] WHERE {filter};";
            command.Parameters.AddWithValue("@project", projectId);
            var value = await command.ExecuteScalarAsync();
            counts[table] = value is null or DBNull ? 0L : Convert.ToInt64(value, CultureInfo.InvariantCulture);
        }

        await session.CommitAsync(CancellationToken.None);
        return counts;
    }

    private static async Task<string?> ReadContextAsync(
        SqlConnection connection,
        SqlTransaction? transaction,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT CAST(SESSION_CONTEXT(N'organization_id') AS nvarchar(128));";
        var value = await command.ExecuteScalarAsync(cancellationToken);
        return value is null or DBNull ? null : Convert.ToString(value, CultureInfo.InvariantCulture);
    }

    private static JsonObject ReadManifest(byte[] archive)
    {
        using var zip = new ZipArchive(new MemoryStream(archive), ZipArchiveMode.Read);
        var entry = zip.GetEntry("manifest.json")
            ?? throw new InvalidOperationException("manifest.json is missing.");
        using var reader = new StreamReader(entry.Open());
        return JsonNode.Parse(reader.ReadToEnd())!.AsObject();
    }

    private static byte[] RewriteArchiveManifest(byte[] archive, Action<JsonObject> mutate)
    {
        using var source = new ZipArchive(new MemoryStream(archive), ZipArchiveMode.Read);
        var entries = source.Entries.ToDictionary(
            entry => entry.FullName,
            entry =>
            {
                using var input = entry.Open();
                using var buffer = new MemoryStream();
                input.CopyTo(buffer);
                return buffer.ToArray();
            },
            StringComparer.Ordinal);
        var manifest = JsonNode.Parse(Encoding.UTF8.GetString(entries["manifest.json"]))!.AsObject();
        mutate(manifest);
        entries["manifest.json"] = Encoding.UTF8.GetBytes(manifest.ToJsonString());
        using var outputStream = new MemoryStream();
        using (var output = new ZipArchive(outputStream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, bytes) in entries)
            {
                var entry = output.CreateEntry(name);
                using var stream = entry.Open();
                stream.Write(bytes);
            }
        }

        return outputStream.ToArray();
    }

    private static byte[] RewriteArchiveTable(byte[] archive, string table, Func<JsonObject, JsonObject> mutate)
    {
        using var source = new ZipArchive(new MemoryStream(archive), ZipArchiveMode.Read);
        var entries = source.Entries.ToDictionary(
            entry => entry.FullName,
            entry =>
            {
                using var input = entry.Open();
                using var buffer = new MemoryStream();
                input.CopyTo(buffer);
                return buffer.ToArray();
            },
            StringComparer.Ordinal);
        var manifest = JsonNode.Parse(Encoding.UTF8.GetString(entries["manifest.json"]))!.AsObject();
        var name = $"tables/{table}.jsonl";
        var rows = Encoding.UTF8.GetString(entries[name])
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => mutate(JsonNode.Parse(line)!.AsObject()))
            .ToArray();
        var bytes = Encoding.UTF8.GetBytes(string.Join("\n", rows.Select(row => row.ToJsonString())) + "\n");
        entries[name] = bytes;
        var tableNode = manifest["tables"]!.AsArray()
            .First(node => node!["table"]!.GetValue<string>() == table)!;
        tableNode["rows"] = rows.Length;
        tableNode["sizeBytes"] = bytes.LongLength;
        tableNode["sha256"] = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        entries["manifest.json"] = Encoding.UTF8.GetBytes(manifest.ToJsonString());
        using var outputStream = new MemoryStream();
        using (var output = new ZipArchive(outputStream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (entryName, entryBytes) in entries)
            {
                var entry = output.CreateEntry(entryName);
                using var stream = entry.Open();
                stream.Write(entryBytes);
            }
        }

        return outputStream.ToArray();
    }

    private static byte[] ConvertToLegacyArchive(byte[] archive)
    {
        using var source = new ZipArchive(new MemoryStream(archive), ZipArchiveMode.Read);
        var entries = source.Entries.ToDictionary(
            entry => entry.FullName,
            entry =>
            {
                using var input = entry.Open();
                using var buffer = new MemoryStream();
                input.CopyTo(buffer);
                return buffer.ToArray();
            },
            StringComparer.Ordinal);
        var manifest = JsonNode.Parse(Encoding.UTF8.GetString(entries["manifest.json"]))!.AsObject();
        manifest["version"] = 1;
        var legacySet = RawStoreProjectBackupService.LegacyTables.ToHashSet(StringComparer.Ordinal);
        manifest["includedTables"] = new JsonArray(RawStoreProjectBackupService.LegacyTables
            .Select(table => (JsonNode)JsonValue.Create(table)!)
            .ToArray());
        manifest["tables"] = new JsonArray(manifest["tables"]!.AsArray()
            .Where(node => legacySet.Contains(node!["table"]!.GetValue<string>()))
            .Select(node => node!.DeepClone())
            .ToArray());
        using var outputStream = new MemoryStream();
        using (var output = new ZipArchive(outputStream, ZipArchiveMode.Create, leaveOpen: true))
        {
            var manifestEntry = output.CreateEntry("manifest.json");
            using (var stream = manifestEntry.Open())
            {
                stream.Write(Encoding.UTF8.GetBytes(manifest.ToJsonString()));
            }

            foreach (var table in RawStoreProjectBackupService.LegacyTables)
            {
                var name = $"tables/{table}.jsonl";
                var entry = output.CreateEntry(name);
                using var stream = entry.Open();
                stream.Write(entries[name]);
            }
        }

        return outputStream.ToArray();
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "AGENTS.md")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName
            ?? throw new InvalidOperationException("Repository root was not found.");
    }

    private sealed class MemoryObjectStorage : IObjectStorage, IRawStoreTenantObjectCatalog
    {
        private readonly Dictionary<string, (ObjectStorageObject Info, byte[] Content)> _objects = new(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _idempotency = new(StringComparer.Ordinal);

        public bool FailNextList { get; set; }

        public Task<ObjectStorageObject> PutAsync(
            ObjectStoragePutRequest request,
            string idempotencyKey,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var key = ObjectStorageContract.ValidatePutRequest(request, idempotencyKey);
            var fullKey = ObjectStorageContract.BuildKey(request.Scope, request.RelativeKey);
            var sha = Convert.ToHexString(SHA256.HashData(request.Content)).ToLowerInvariant();
            var idempotencyEntry = $"{fullKey}|{key}";
            if (_idempotency.TryGetValue(idempotencyEntry, out var existingSha))
            {
                if (existingSha != sha)
                {
                    throw new PlatformConflictException(
                        "The idempotency key was used with different object content.",
                        "object_conflict");
                }

                return Task.FromResult(_objects[fullKey].Info);
            }

            if (_objects.TryGetValue(fullKey, out var existing))
            {
                if (existing.Info.Sha256 != sha)
                {
                    throw new PlatformConflictException(
                        "An object with this key already exists with different content.",
                        "object_conflict");
                }

                _idempotency[idempotencyEntry] = sha;
                return Task.FromResult(existing.Info);
            }

            var metadata = request.Metadata is null
                ? new Dictionary<string, string>(StringComparer.Ordinal)
                : new Dictionary<string, string>(request.Metadata, StringComparer.Ordinal);
            var info = new ObjectStorageObject(
                request.Scope.AccountId,
                request.Scope.OrganizationId,
                request.RelativeKey,
                fullKey,
                request.Content.LongLength,
                sha,
                request.ContentType,
                request.RetentionClass,
                DateTimeOffset.UtcNow,
                request.ExpiresAt,
                metadata);
            _objects[fullKey] = (info, request.Content.ToArray());
            _idempotency[idempotencyEntry] = sha;
            return Task.FromResult(info);
        }

        public Task<ObjectStorageObject?> GetMetadataAsync(
            ObjectStorageScope scope,
            string relativeKey,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ObjectStorageContract.ValidateScopeAndKey(scope, relativeKey);
            var fullKey = ObjectStorageContract.BuildKey(scope, relativeKey);
            return Task.FromResult(_objects.TryGetValue(fullKey, out var entry) ? entry.Info : null);
        }

        public Task<ObjectStorageRead?> GetAsync(
            ObjectStorageScope scope,
            string relativeKey,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ObjectStorageContract.ValidateScopeAndKey(scope, relativeKey);
            var fullKey = ObjectStorageContract.BuildKey(scope, relativeKey);
            return Task.FromResult(_objects.TryGetValue(fullKey, out var entry)
                ? new ObjectStorageRead(entry.Info, entry.Content.ToArray())
                : null);
        }

        public Task<bool> DeleteAsync(
            ObjectStorageScope scope,
            string relativeKey,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ObjectStorageContract.ValidateScopeAndKey(scope, relativeKey);
            var fullKey = ObjectStorageContract.BuildKey(scope, relativeKey);
            var removed = _objects.Remove(fullKey);
            if (removed)
            {
                foreach (var key in _idempotency
                    .Where(pair => pair.Key.StartsWith(fullKey + "|", StringComparison.Ordinal))
                    .Select(pair => pair.Key)
                    .ToArray())
                {
                    _idempotency.Remove(key);
                }
            }

            return Task.FromResult(removed);
        }

        public Task<IReadOnlyList<string>> ListRelativeKeysAsync(
            ObjectStorageScope scope,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (FailNextList)
            {
                FailNextList = false;
                throw new InvalidOperationException("Injected object catalog failure.");
            }
            ObjectStorageContract.ValidateScopeAndKey(scope, "dummy");
            var prefix = $"tenants/{scope.AccountId}/{scope.OrganizationId}/";
            var keys = _objects.Keys
                .Where(key => key.StartsWith(prefix, StringComparison.Ordinal))
                .Select(key => key[prefix.Length..])
                .OrderBy(key => key, StringComparer.Ordinal)
                .ToArray();
            return Task.FromResult<IReadOnlyList<string>>(keys);
        }
    }
}
