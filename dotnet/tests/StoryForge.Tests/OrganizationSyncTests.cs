using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using StoryForge.App;
using StoryForge.App.Security;
using StoryForge.App.Web;
using StoryForge.App.Web.Settings;
using StoryForge.Core.Organizations;
using StoryForge.Core.Users;
using StoryForge.Data;
using StoryForge.Organization;
using StoryForge.Organization.Data;

namespace StoryForge.Tests;

[Collection("EfCorePersistenceSequential")]
public sealed class OrganizationSyncTests
{
    private const string Passphrase = "organization-sync-test-passphrase-2026";

    private static readonly DateTimeOffset Now =
        new(2026, 12, 29, 10, 0, 0, TimeSpan.Zero);

    private static string AppDbPath(string dataDirectory) =>
        Path.Combine(dataDirectory, "app.db");

    private static string OrgDbPath(string dataDirectory) =>
        Path.Combine(dataDirectory, OrganizationModuleDatabase.DatabaseFileName);

    private static async Task EnsureMigratedAsync(string dataDirectory)
    {
        var coordinator = new StoryForgeMigrationCoordinator(
            new StoryForgeDataOptions(StoryForgeDataProvider.Sqlite, dataDirectory));
        await coordinator.MigrateAsync(
                [OrganizationModuleDatabase.CreateDescriptor()],
                CancellationToken.None)
            .ConfigureAwait(false);
    }

    private static ServiceProvider BuildOrganizationProvider(string databasePath)
    {
        var services = new ServiceCollection();
        services.AddOrganizationData(databasePath);
        return services.BuildServiceProvider();
    }

    private static void ExecuteSql(string databasePath, string sql)
    {
        using var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = databasePath,
                Pooling = false,
            }.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static long CountRows(string databasePath, string table)
    {
        using var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = databasePath,
                Pooling = false,
            }.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT COUNT(*) FROM {table};";
        return Convert.ToInt64(command.ExecuteScalar());
    }

    [Fact]
    public async Task Newer_security_rename_wins_over_stale_pending_registry_profile()
    {
        using var database = new SqliteTestDatabase("storyforge-organization-race-security");
        await EnsureMigratedAsync(database.DataDirectory);
        var orgDb = OrgDbPath(database.DataDirectory);
        var appDb = AppDbPath(database.DataDirectory);
        var store = new SecurityStore(appDb);
        var created = store.CreateOrganization(
            "Concurrent Ltd",
            "Before description",
            UserIds.LocalOwner);
        await using var provider = BuildOrganizationProvider(orgDb);
        var bridge = OrganizationSecurityBridge.ForStore(
            provider.GetRequiredService<IServiceScopeFactory>(),
            store);
        _ = await bridge.BackfillAsync(
            store.ListOrganizations()
                .Select(OrganizationSecurityBridge.ToProjection)
                .ToArray(),
            CancellationToken.None);
        store.OrganizationProjectionSink =
            (organizationId, record, eventType) =>
                bridge.NotifySecurityOrganizationChanged(organizationId, record, eventType);
        SetOrganizationTimestamps(
            appDb,
            orgDb,
            created.OrganizationId,
            new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));

        var staleTime = DateTimeOffset.UtcNow.AddMinutes(-1);
        using (var scope = provider.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<OrganizationDbContext>()
                .UseScope(DataScope.ForOrganization(created.OrganizationId));
            var repository = scope.ServiceProvider.GetRequiredService<IOrganizationRepository>();
            var edited = await repository.UpdateProfileAsync(
                created.OrganizationId,
                new OrganizationProfileUpdate(
                    "Registry stale",
                    null,
                    "Registry stale description",
                    null,
                    null,
                    null),
                1,
                staleTime,
                CancellationToken.None);
            Assert.NotNull(edited);
        }

        Assert.Equal("Concurrent Ltd", store.GetOrganization(created.OrganizationId)!.Name);
        _ = store.UpdateOrganization(
            created.OrganizationId,
            "Security newer",
            "Security newer description");

        var security = store.GetOrganization(created.OrganizationId)!;
        var registry = ReadRegistry(orgDb, created.OrganizationId)!;
        Assert.Equal("Security newer", security.Name);
        Assert.Equal("Security newer description", security.Description);
        Assert.Equal("Security newer", registry.DisplayName);
        Assert.Equal("Security newer description", registry.Description);
        var report = await bridge.VerifyAsync(
            store.ListOrganizations()
                .Select(OrganizationSecurityBridge.ToProjection)
                .ToArray(),
            CancellationToken.None);
        Assert.True(report.Valid, report.Failure);
        Assert.Equal(0, report.PendingSyncCount);
    }

    [Fact]
    public async Task Registry_profile_applies_when_legacy_z_timestamp_is_equal_second()
    {
        using var database = new SqliteTestDatabase("storyforge-organization-legacy-timestamp");
        await EnsureMigratedAsync(database.DataDirectory);
        var orgDb = OrgDbPath(database.DataDirectory);
        var appDb = AppDbPath(database.DataDirectory);
        var store = new SecurityStore(appDb);
        var created = store.CreateOrganization(
            "Zulu Ltd",
            "Zulu description",
            UserIds.LocalOwner);
        await using var provider = BuildOrganizationProvider(orgDb);
        var bridge = OrganizationSecurityBridge.ForStore(
            provider.GetRequiredService<IServiceScopeFactory>(),
            store);
        _ = await bridge.BackfillAsync(
            store.ListOrganizations()
                .Select(OrganizationSecurityBridge.ToProjection)
                .ToArray(),
            CancellationToken.None);
        const string legacyTimestamp = "2026-12-27T00:00:00Z";
        ExecuteSql(
            appDb,
            $"UPDATE organizations SET created_at = '{legacyTimestamp}', "
            + $"updated_at = '{legacyTimestamp}' WHERE organization_id = '{created.OrganizationId}';");
        ExecuteSql(
            orgDb,
            $"UPDATE organizations SET created_at = '{legacyTimestamp}', "
            + $"updated_at = '{legacyTimestamp}' WHERE organization_id = '{created.OrganizationId}';");

        var equalInstant = new DateTimeOffset(2026, 12, 27, 0, 0, 0, TimeSpan.Zero);
        using (var scope = provider.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<OrganizationDbContext>()
                .UseScope(DataScope.ForOrganization(created.OrganizationId));
            var repository = scope.ServiceProvider.GetRequiredService<IOrganizationRepository>();
            var edited = await repository.UpdateProfileAsync(
                created.OrganizationId,
                new OrganizationProfileUpdate(
                    "Zulu updated",
                    null,
                    "Zulu updated description",
                    null,
                    null,
                    null),
                1,
                equalInstant,
                CancellationToken.None);
            Assert.NotNull(edited);
        }

        Assert.Equal(1, await bridge.ProcessPendingAsync(CancellationToken.None));
        Assert.Equal("Zulu updated", store.GetOrganization(created.OrganizationId)!.Name);
        Assert.Equal("Zulu updated", ReadRegistry(orgDb, created.OrganizationId)!.DisplayName);
        var report = await bridge.VerifyAsync(
            store.ListOrganizations()
                .Select(OrganizationSecurityBridge.ToProjection)
                .ToArray(),
            CancellationToken.None);
        Assert.True(report.Valid, report.Failure);
    }

    [Fact]
    public async Task Newer_registry_profile_wins_over_stale_pending_security_projection()
    {
        using var database = new SqliteTestDatabase("storyforge-organization-race-registry");
        await EnsureMigratedAsync(database.DataDirectory);
        var orgDb = OrgDbPath(database.DataDirectory);
        var appDb = AppDbPath(database.DataDirectory);
        var store = new SecurityStore(appDb);
        var created = store.CreateOrganization(
            "Ordering Ltd",
            "Ordering description",
            UserIds.LocalOwner);
        await using var provider = BuildOrganizationProvider(orgDb);
        var bridge = OrganizationSecurityBridge.ForStore(
            provider.GetRequiredService<IServiceScopeFactory>(),
            store);
        _ = await bridge.BackfillAsync(
            store.ListOrganizations()
                .Select(OrganizationSecurityBridge.ToProjection)
                .ToArray(),
            CancellationToken.None);
        SetOrganizationTimestamps(
            appDb,
            orgDb,
            created.OrganizationId,
            new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));

        var earlySecurity = store.UpdateOrganization(
            created.OrganizationId,
            "Security early",
            "Security early description")!;
        using (var scope = provider.CreateScope())
        {
            var administration = scope.ServiceProvider
                .GetRequiredService<IOrganizationAdministrationRepository>();
            await administration.EnqueueSyncEventAsync(
                created.OrganizationId,
                OrganizationSyncDirections.SecurityToOrganization,
                OrganizationSyncEventTypes.Profile,
                earlySecurity.UpdatedAt,
                CancellationToken.None);
        }

        var newerTime = DateTimeOffset.UtcNow.AddSeconds(5);
        using (var scope = provider.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<OrganizationDbContext>()
                .UseScope(DataScope.ForOrganization(created.OrganizationId));
            var repository = scope.ServiceProvider.GetRequiredService<IOrganizationRepository>();
            var edited = await repository.UpdateProfileAsync(
                created.OrganizationId,
                new OrganizationProfileUpdate(
                    "Registry newer",
                    null,
                    "Registry newer description",
                    null,
                    null,
                    null),
                1,
                newerTime,
                CancellationToken.None);
            Assert.NotNull(edited);
        }

        var processed = await bridge.ProcessPendingAsync(CancellationToken.None);
        Assert.Equal(2, processed);
        var security = store.GetOrganization(created.OrganizationId)!;
        var registry = ReadRegistry(orgDb, created.OrganizationId)!;
        Assert.Equal("Registry newer", security.Name);
        Assert.Equal("Registry newer description", security.Description);
        Assert.Equal("Registry newer", registry.DisplayName);
        Assert.Equal("Registry newer description", registry.Description);
        var report = await bridge.VerifyAsync(
            store.ListOrganizations()
                .Select(OrganizationSecurityBridge.ToProjection)
                .ToArray(),
            CancellationToken.None);
        Assert.True(report.Valid, report.Failure);
        Assert.Equal(0, report.PendingSyncCount);
    }

    [Fact]
    public async Task Transient_outbox_failure_does_not_block_later_items_and_recovers()
    {
        using var database = new SqliteTestDatabase("storyforge-organization-retry");
        await EnsureMigratedAsync(database.DataDirectory);
        var orgDb = OrgDbPath(database.DataDirectory);
        var appDb = AppDbPath(database.DataDirectory);
        var store = new SecurityStore(appDb);
        var first = store.CreateOrganization("First Ltd", null, UserIds.LocalOwner);
        var second = store.CreateOrganization("Second Ltd", null, UserIds.LocalOwner);
        await using var provider = BuildOrganizationProvider(orgDb);
        var initialBridge = OrganizationSecurityBridge.ForStore(
            provider.GetRequiredService<IServiceScopeFactory>(),
            store);
        _ = await initialBridge.BackfillAsync(
            store.ListOrganizations()
                .Select(OrganizationSecurityBridge.ToProjection)
                .ToArray(),
            CancellationToken.None);

        var editedAt = DateTimeOffset.UtcNow.AddMinutes(1);
        using (var scope = provider.CreateScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<OrganizationDbContext>();
            var repository = scope.ServiceProvider.GetRequiredService<IOrganizationRepository>();
            context.UseScope(DataScope.ForOrganization(first.OrganizationId));
            _ = await repository.UpdateProfileAsync(
                first.OrganizationId,
                new OrganizationProfileUpdate("First edited", null, null, null, null, null),
                1,
                editedAt,
                CancellationToken.None);
            context.UseScope(DataScope.ForOrganization(second.OrganizationId));
            _ = await repository.UpdateProfileAsync(
                second.OrganizationId,
                new OrganizationProfileUpdate("Second edited", null, null, null, null, null),
                1,
                editedAt,
                CancellationToken.None);
        }

        var failOnce = true;
        var bridge = new OrganizationSecurityBridge(
            provider.GetRequiredService<IServiceScopeFactory>(),
            _ => null,
            (organizationId, name, description, updatedAt) =>
            {
                if (failOnce)
                {
                    failOnce = false;
                    throw new InvalidOperationException("transient module failure");
                }

                return store.ApplyOrganizationProfileProjection(
                    organizationId,
                    name,
                    description,
                    updatedAt);
            });

        Assert.Equal(1, await bridge.ProcessPendingAsync(CancellationToken.None));
        using (var scope = provider.CreateScope())
        {
            var administration = scope.ServiceProvider
                .GetRequiredService<IOrganizationAdministrationRepository>();
            Assert.Equal(1, await administration.CountPendingSyncAsync(CancellationToken.None));
            var pending = Assert.Single(
                await administration.ListPendingSyncAsync(10, CancellationToken.None));
            Assert.Equal(first.OrganizationId, pending.OrganizationId);
            Assert.Equal(1, pending.Attempts);
            Assert.Contains("transient module failure", pending.LastError);
        }

        Assert.Equal("First Ltd", store.GetOrganization(first.OrganizationId)!.Name);
        Assert.Equal("Second edited", store.GetOrganization(second.OrganizationId)!.Name);
        Assert.Equal(1, await bridge.ProcessPendingAsync(CancellationToken.None));
        Assert.Equal("First edited", store.GetOrganization(first.OrganizationId)!.Name);
        var report = await bridge.VerifyAsync(
            store.ListOrganizations()
                .Select(OrganizationSecurityBridge.ToProjection)
                .ToArray(),
            CancellationToken.None);
        Assert.True(report.Valid, report.Failure);
        Assert.Equal(0, report.PendingSyncCount);
    }

    [Fact]
    public async Task Verify_rejects_invalid_schema_unknown_history_and_malformed_timestamps()
    {
        using (var schemaDatabase = new SqliteTestDatabase("storyforge-organization-verify-schema"))
        {
            await EnsureMigratedAsync(schemaDatabase.DataDirectory);
            var orgDb = OrgDbPath(schemaDatabase.DataDirectory);
            var store = new SecurityStore(AppDbPath(schemaDatabase.DataDirectory));
            await using var provider = BuildOrganizationProvider(orgDb);
            var bridge = OrganizationSecurityBridge.ForStore(
                provider.GetRequiredService<IServiceScopeFactory>(),
                store);
            _ = await bridge.BackfillAsync(
                store.ListOrganizations()
                    .Select(OrganizationSecurityBridge.ToProjection)
                    .ToArray(),
                CancellationToken.None);
            ExecuteSql(orgDb, "DROP INDEX organizations_status;");
            using var output = new StringWriter();
            using var error = new StringWriter();
            var code = await Application.RunAsync(
                ["verify", "organization", "--data", schemaDatabase.DataDirectory, "--json"],
                output,
                error);
            Assert.Equal(1, code);
            using var json = JsonDocument.Parse(output.ToString());
            Assert.False(json.RootElement.GetProperty("valid").GetBoolean());
            Assert.Contains(
                "schema",
                json.RootElement.GetProperty("failure").GetString(),
                StringComparison.OrdinalIgnoreCase);
        }

        using (var historyDatabase = new SqliteTestDatabase("storyforge-organization-verify-history"))
        {
            await EnsureMigratedAsync(historyDatabase.DataDirectory);
            var orgDb = OrgDbPath(historyDatabase.DataDirectory);
            var store = new SecurityStore(AppDbPath(historyDatabase.DataDirectory));
            await using var provider = BuildOrganizationProvider(orgDb);
            var bridge = OrganizationSecurityBridge.ForStore(
                provider.GetRequiredService<IServiceScopeFactory>(),
                store);
            _ = await bridge.BackfillAsync(
                store.ListOrganizations()
                    .Select(OrganizationSecurityBridge.ToProjection)
                    .ToArray(),
                CancellationToken.None);
            ExecuteSql(
                orgDb,
                """
                INSERT INTO __EFMigrationsHistory (MigrationId, ProductVersion)
                VALUES ('20991231000000_Future', '8.0.0');
                """);
            using var output = new StringWriter();
            using var error = new StringWriter();
            var code = await Application.RunAsync(
                ["verify", "organization", "--data", historyDatabase.DataDirectory, "--json"],
                output,
                error);
            Assert.Equal(1, code);
            using var json = JsonDocument.Parse(output.ToString());
            Assert.False(json.RootElement.GetProperty("valid").GetBoolean());
            Assert.Contains(
                "migration",
                json.RootElement.GetProperty("failure").GetString(),
                StringComparison.OrdinalIgnoreCase);
        }

        using (var v1HistoryDatabase = new SqliteTestDatabase("storyforge-organization-verify-v1-history"))
        {
            await EnsureMigratedAsync(v1HistoryDatabase.DataDirectory);
            var orgDb = OrgDbPath(v1HistoryDatabase.DataDirectory);
            var store = new SecurityStore(AppDbPath(v1HistoryDatabase.DataDirectory));
            await using var provider = BuildOrganizationProvider(orgDb);
            var bridge = OrganizationSecurityBridge.ForStore(
                provider.GetRequiredService<IServiceScopeFactory>(),
                store);
            _ = await bridge.BackfillAsync(
                store.ListOrganizations()
                    .Select(OrganizationSecurityBridge.ToProjection)
                    .ToArray(),
                CancellationToken.None);
            ExecuteSql(
                orgDb,
                "DELETE FROM __EFMigrationsHistory WHERE MigrationId = '20261229000002_OrganizationSyncOutbox';");
            using var output = new StringWriter();
            using var error = new StringWriter();
            var code = await Application.RunAsync(
                ["verify", "organization", "--data", v1HistoryDatabase.DataDirectory, "--json"],
                output,
                error);
            Assert.Equal(1, code);
            using var json = JsonDocument.Parse(output.ToString());
            Assert.False(json.RootElement.GetProperty("valid").GetBoolean());
            Assert.Contains(
                "migration history",
                json.RootElement.GetProperty("failure").GetString(),
                StringComparison.OrdinalIgnoreCase);

            ExecuteSql(orgDb, "DROP TABLE __EFMigrationsHistory;");
            using var outputMissing = new StringWriter();
            using var errorMissing = new StringWriter();
            var missingCode = await Application.RunAsync(
                ["verify", "organization", "--data", v1HistoryDatabase.DataDirectory, "--json"],
                outputMissing,
                errorMissing);
            Assert.Equal(1, missingCode);
            using var missingJson = JsonDocument.Parse(outputMissing.ToString());
            Assert.False(missingJson.RootElement.GetProperty("valid").GetBoolean());
            Assert.Contains(
                "migration history",
                missingJson.RootElement.GetProperty("failure").GetString(),
                StringComparison.OrdinalIgnoreCase);
        }

        using (var orgTimestampDatabase = new SqliteTestDatabase("storyforge-organization-verify-org-timestamp"))
        {
            await EnsureMigratedAsync(orgTimestampDatabase.DataDirectory);
            var orgDb = OrgDbPath(orgTimestampDatabase.DataDirectory);
            var store = new SecurityStore(AppDbPath(orgTimestampDatabase.DataDirectory));
            await using var provider = BuildOrganizationProvider(orgDb);
            var bridge = OrganizationSecurityBridge.ForStore(
                provider.GetRequiredService<IServiceScopeFactory>(),
                store);
            _ = await bridge.BackfillAsync(
                store.ListOrganizations()
                    .Select(OrganizationSecurityBridge.ToProjection)
                    .ToArray(),
                CancellationToken.None);
            ExecuteSql(
                orgDb,
                $"UPDATE organizations SET updated_at = 'not-a-time' WHERE organization_id = '{OrganizationIds.LocalOrganization}';");
            using var output = new StringWriter();
            using var error = new StringWriter();
            var code = await Application.RunAsync(
                ["verify", "organization", "--data", orgTimestampDatabase.DataDirectory, "--json"],
                output,
                error);
            Assert.Equal(1, code);
            using var json = JsonDocument.Parse(output.ToString());
            Assert.False(json.RootElement.GetProperty("valid").GetBoolean());
            Assert.Contains(
                "organization.db could not be read",
                json.RootElement.GetProperty("failure").GetString(),
                StringComparison.OrdinalIgnoreCase);
        }

        using (var timestampDatabase = new SqliteTestDatabase("storyforge-organization-verify-timestamp"))
        {
            await EnsureMigratedAsync(timestampDatabase.DataDirectory);
            var orgDb = OrgDbPath(timestampDatabase.DataDirectory);
            var store = new SecurityStore(AppDbPath(timestampDatabase.DataDirectory));
            await using var provider = BuildOrganizationProvider(orgDb);
            var bridge = OrganizationSecurityBridge.ForStore(
                provider.GetRequiredService<IServiceScopeFactory>(),
                store);
            _ = await bridge.BackfillAsync(
                store.ListOrganizations()
                    .Select(OrganizationSecurityBridge.ToProjection)
                    .ToArray(),
                CancellationToken.None);
            ExecuteSql(
                AppDbPath(timestampDatabase.DataDirectory),
                $"UPDATE organizations SET updated_at = 'not-a-time' WHERE organization_id = '{OrganizationIds.LocalOrganization}';");
            using var output = new StringWriter();
            using var error = new StringWriter();
            var code = await Application.RunAsync(
                ["verify", "organization", "--data", timestampDatabase.DataDirectory, "--json"],
                output,
                error);
            Assert.Equal(3, code);
            Assert.Contains("invalid timestamp", error.ToString(), StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task Restored_archive_with_migration_one_organization_db_upgrades_and_backfills()
    {
        using var temp = new TempDirectory();
        var passphraseFile = WritePassphraseFile(temp.Root);
        var data = Path.Combine(temp.Root, "data");
        Directory.CreateDirectory(data);
        await EnsureMigratedAsync(data);
        var orgDb = OrgDbPath(data);
        var store = new SecurityStore(AppDbPath(data));
        var created = store.CreateOrganization(
            "Legacy v1 Ltd",
            "Legacy v1 description",
            UserIds.LocalOwner);

        var createdText = Timestamp(created.CreatedAt);
        ExecuteSql(
            orgDb,
            $"""
            DROP TABLE template_instantiations;
            DROP TABLE template_update_proposals;
            DROP TABLE organization_template_adoptions;
            DROP TABLE template_unit_responsibilities;
            DROP TABLE template_position_responsibilities;
            DROP TABLE template_role_responsibilities;
            DROP TABLE template_role_authorities;
            DROP TABLE template_workforce_requirements;
            DROP TABLE template_policy_associations;
            DROP TABLE template_workflow_associations;
            DROP TABLE template_schedule_expectations;
            DROP TABLE template_job_definition_duties;
            DROP TABLE template_position_definitions;
            DROP TABLE template_role_definitions;
            DROP TABLE template_responsibility_definitions;
            DROP TABLE template_job_definitions;
            DROP TABLE template_unit_definitions;
            DROP TABLE organization_template_versions;
            DROP TABLE organization_templates;
            DROP TABLE responsibility_assignments;
            DROP TABLE organizational_role_assignments;
            DROP TABLE organizational_role_responsibilities;
            DROP TABLE organizational_role_authorities;
            DROP TABLE responsibility_definitions;
            DROP TABLE organizational_roles;
            DROP TABLE approval_authorities;
            DROP TABLE organization_relationships;
            DROP TABLE organization_unit_history;
            DROP TABLE organization_unit_closure;
            DROP TABLE organization_units;
            DROP INDEX organization_sync_outbox_pending;
            DROP INDEX organization_sync_outbox_org;
            DROP TABLE organization_sync_outbox;
            DELETE FROM __EFMigrationsHistory
            WHERE MigrationId IN (
                '20261229000002_OrganizationSyncOutbox',
                '20261229000003_OrganizationStructure',
                '20261230000002_OrganizationGovernance',
                '20261230000003_OrganizationTemplates');
            INSERT INTO organizations (
                organization_id, display_name, description, status, created_at, updated_at,
                row_version)
            VALUES (
                '{created.OrganizationId}', 'Legacy v1 Ltd', 'Legacy v1 description', 'active',
                '{createdText}', '{createdText}', 1);
            """);

        var policy = new BackupPolicy { PassphraseFile = passphraseFile };
        var service = new FullInstanceBackupService(data, policy);
        var backup = await service.CreateAsync(Now.AddMinutes(2));
        var archivePath = Path.Combine(
            service.DestinationDirectory,
            backup.BackupId + FullInstanceBackupService.ArchiveExtension);
        var restored = Path.Combine(temp.Root, "restored");
        _ = FullInstanceBackupService.Restore(
            archivePath,
            restored,
            passphraseFile,
            policy);

        var restoredOrgDb = OrgDbPath(restored);
        using (var connection = new SqliteConnection(
                   new SqliteConnectionStringBuilder
                   {
                       DataSource = restoredOrgDb,
                       Pooling = false,
                   }.ToString()))
        {
            connection.Open();
            using var history = connection.CreateCommand();
            history.CommandText =
                "SELECT COUNT(*) FROM __EFMigrationsHistory WHERE MigrationId = $id;";
            history.Parameters.AddWithValue(
                "$id",
                OrganizationModuleDatabase.LatestMigrationId);
            Assert.Equal(1L, Convert.ToInt64(history.ExecuteScalar()));
        }

        Assert.NotNull(ReadRegistry(restoredOrgDb, created.OrganizationId));
        var restoredStore = new SecurityStore(AppDbPath(restored));
        await using var provider = BuildOrganizationProvider(restoredOrgDb);
        var bridge = OrganizationSecurityBridge.ForStore(
            provider.GetRequiredService<IServiceScopeFactory>(),
            restoredStore);
        var projections = restoredStore.ListOrganizations()
            .Select(OrganizationSecurityBridge.ToProjection)
            .ToArray();
        var backfill = await bridge.BackfillAsync(projections, CancellationToken.None);
        Assert.Equal(1, backfill.Created);
        Assert.Equal(1, backfill.Unchanged);
        Assert.Equal(0, backfill.Updated);
        var report = await bridge.VerifyAsync(projections, CancellationToken.None);
        Assert.True(report.Valid, report.Failure);
    }

    private static string Timestamp(DateTimeOffset value) =>
        value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    private static void SetOrganizationTimestamps(
        string appDb,
        string orgDb,
        string organizationId,
        DateTimeOffset value)
    {
        var text = Timestamp(value);
        ExecuteSql(
            appDb,
            $"UPDATE organizations SET created_at = '{text}', updated_at = '{text}' "
            + $"WHERE organization_id = '{organizationId}';");
        ExecuteSql(
            orgDb,
            $"UPDATE organizations SET created_at = '{text}', updated_at = '{text}' "
            + $"WHERE organization_id = '{organizationId}';");
    }

    private static OrganizationSecurityBridge VerifyBridge(
        ServiceProvider provider) =>
        new(provider.GetRequiredService<IServiceScopeFactory>(), _ => null);

    [Fact]
    public async Task Backfill_copies_security_rows_is_idempotent_and_preserves_local_extras()
    {
        using var database = new SqliteTestDatabase("storyforge-organization-sync");
        await EnsureMigratedAsync(database.DataDirectory);
        var orgDb = OrgDbPath(database.DataDirectory);
        var store = new SecurityStore(AppDbPath(database.DataDirectory));
        var alpha = store.CreateOrganization(
            "Alpha Ltd",
            "Alpha description",
            UserIds.LocalOwner);
        var projections = store.ListOrganizations()
            .Select(OrganizationSecurityBridge.ToProjection)
            .ToArray();

        await using var provider = BuildOrganizationProvider(orgDb);
        var bridge = OrganizationSecurityBridge.ForStore(
            provider.GetRequiredService<IServiceScopeFactory>(),
            store);
        var first = await bridge.BackfillAsync(projections, CancellationToken.None);
        Assert.Equal(projections.Length, first.Created);
        Assert.Equal(0, first.Updated);
        Assert.Equal(0, first.Unchanged);
        Assert.Equal(0, first.Deleted);

        using (var scope = provider.CreateScope())
        {
            var administration = scope.ServiceProvider
                .GetRequiredService<IOrganizationAdministrationRepository>();
            var registry = await administration.ListForReconciliationAsync(CancellationToken.None);
            Assert.Equal(
                projections.Select(item => item.OrganizationId).Order(),
                registry.Select(item => item.OrganizationId).Order());
            foreach (var projection in projections)
            {
                var record = Assert.Single(
                    registry,
                    item => item.OrganizationId == projection.OrganizationId);
                Assert.Equal(projection.DisplayName, record.DisplayName);
                Assert.Equal(projection.Description, record.Description);
                Assert.Equal(projection.Status, record.Status);
                Assert.Equal(projection.CreatedAt, record.CreatedAt);
                Assert.Equal(projection.UpdatedAt, record.UpdatedAt);
                Assert.Equal(1, record.RowVersion);
            }
        }

        // Local profile fields are not security-owned and survive a resync.
        ExecuteSql(
            orgDb,
            $"""
            UPDATE organizations
            SET legal_name = 'Alpha Legal Ltd',
                organization_kind = 'company',
                timezone = 'Europe/Paris',
                default_locale = 'fr-FR'
            WHERE organization_id = '{alpha.OrganizationId}';
            """);

        // An orphan registry row and its pending outbox entries are removed.
        ExecuteSql(
            orgDb,
            """
            INSERT INTO organizations (
                organization_id, display_name, status, created_at, updated_at, row_version)
            VALUES (
                'org_orphan', 'Orphan', 'active',
                '2026-12-29T10:00:00.0000000+00:00',
                '2026-12-29T10:00:00.0000000+00:00', 1);
            INSERT INTO organization_sync_outbox (
                outbox_id, organization_id, direction, event_type, state,
                attempts, occurred_at, created_at)
            VALUES (
                'osync_orphan', 'org_orphan', 'organization_to_security', 'profile',
                'pending', 0, '2026-12-29T10:00:00.0000000+00:00',
                '2026-12-29T10:00:00.0000000+00:00');
            """);

        var second = await bridge.BackfillAsync(projections, CancellationToken.None);
        Assert.Equal(0, second.Created);
        Assert.Equal(0, second.Updated);
        Assert.Equal(projections.Length, second.Unchanged);
        Assert.Equal(1, second.Deleted);
        Assert.Equal(0L, CountRows(orgDb, "organization_sync_outbox"));

        using (var scope = provider.CreateScope())
        {
            var administration = scope.ServiceProvider
                .GetRequiredService<IOrganizationAdministrationRepository>();
            var updated = await administration.GetForSyncAsync(
                alpha.OrganizationId,
                CancellationToken.None);
            Assert.NotNull(updated);
            Assert.Equal("Alpha Legal Ltd", updated.LegalName);
            Assert.Equal(OrganizationKinds.Company, updated.OrganizationKind);
            Assert.Equal("Europe/Paris", updated.TimeZone);
            Assert.Equal("fr-FR", updated.DefaultLocale);
            Assert.Null(await administration.GetForSyncAsync(
                "org_orphan",
                CancellationToken.None));
        }

        var report = await bridge.VerifyAsync(projections, CancellationToken.None);
        Assert.True(report.Valid, report.Failure);
        Assert.Equal(projections.Length, report.MatchedCount);
        Assert.Equal(0, report.PendingSyncCount);

        using (var scope = provider.CreateScope())
        {
            var administration = scope.ServiceProvider
                .GetRequiredService<IOrganizationAdministrationRepository>();
            await administration.EnqueueSyncEventAsync(
                alpha.OrganizationId,
                OrganizationSyncDirections.OrganizationToSecurity,
                OrganizationSyncEventTypes.Profile,
                Now,
                CancellationToken.None);
            Assert.Equal(1L, CountRows(orgDb, "organization_sync_outbox"));
            Assert.Equal(projections.Length, await administration.PurgeAllDataAsync(CancellationToken.None));
            Assert.Equal(0L, CountRows(orgDb, "organization_sync_outbox"));
            Assert.Equal(0L, CountRows(orgDb, "organizations"));
        }
    }

    [Fact]
    public async Task Upgrade_from_migration_one_applies_outbox_and_backfills_old_records()
    {
        using var database = new SqliteTestDatabase("storyforge-organization-upgrade");
        var descriptor = OrganizationModuleDatabase.CreateDescriptor();
        var fresh = await database.MigrateAsync(descriptor);
        Assert.Equal(StoryForgeMigrationResultKind.Fresh, fresh[0].Kind);
        var orgDb = OrgDbPath(database.DataDirectory);

        // Recreate the migration-1 schema and history.
        ExecuteSql(
            orgDb,
            """
            DROP TABLE template_instantiations;
            DROP TABLE template_update_proposals;
            DROP TABLE organization_template_adoptions;
            DROP TABLE template_unit_responsibilities;
            DROP TABLE template_position_responsibilities;
            DROP TABLE template_role_responsibilities;
            DROP TABLE template_role_authorities;
            DROP TABLE template_workforce_requirements;
            DROP TABLE template_policy_associations;
            DROP TABLE template_workflow_associations;
            DROP TABLE template_schedule_expectations;
            DROP TABLE template_job_definition_duties;
            DROP TABLE template_position_definitions;
            DROP TABLE template_role_definitions;
            DROP TABLE template_responsibility_definitions;
            DROP TABLE template_job_definitions;
            DROP TABLE template_unit_definitions;
            DROP TABLE organization_template_versions;
            DROP TABLE organization_templates;
            DROP TABLE responsibility_assignments;
            DROP TABLE organizational_role_assignments;
            DROP TABLE organizational_role_responsibilities;
            DROP TABLE organizational_role_authorities;
            DROP TABLE responsibility_definitions;
            DROP TABLE organizational_roles;
            DROP TABLE approval_authorities;
            DROP TABLE organization_relationships;
            DROP TABLE organization_unit_history;
            DROP TABLE organization_unit_closure;
            DROP TABLE organization_units;
            DROP INDEX organization_sync_outbox_pending;
            DROP INDEX organization_sync_outbox_org;
            DROP TABLE organization_sync_outbox;
            DELETE FROM __EFMigrationsHistory
            WHERE MigrationId IN (
                '20261229000002_OrganizationSyncOutbox',
                '20261229000003_OrganizationStructure',
                '20261230000002_OrganizationGovernance',
                '20261230000003_OrganizationTemplates');
            INSERT INTO organizations (
                organization_id, display_name, description, status, created_at, updated_at,
                row_version)
            VALUES (
                'org_legacy', 'Legacy org', NULL, 'active',
                '2026-01-01T00:00:00.0000000+00:00',
                '2026-01-01T00:00:00.0000000+00:00', 1);
            """);

        var upgraded = await database.MigrateAsync(descriptor);
        Assert.Equal(StoryForgeMigrationResultKind.Upgraded, upgraded[0].Kind);
        Assert.NotNull(upgraded[0].BackupPath);
        Assert.Equal(0L, CountRows(orgDb, "organization_sync_outbox"));
        Assert.Equal(1L, CountRows(orgDb, "organizations"));

        var store = new SecurityStore(AppDbPath(database.DataDirectory));
        ExecuteSql(
            AppDbPath(database.DataDirectory),
            """
            INSERT INTO organizations (
                organization_id, name, description, owner_user_id, status,
                created_at, updated_at, parent_organization_id)
            VALUES (
                'org_legacy', 'Legacy org', NULL, 'user_legacy', 'active',
                '2026-01-01T00:00:00.0000000+00:00',
                '2026-01-01T00:00:00.0000000+00:00', NULL);
            """);
        var projections = store.ListOrganizations()
            .Select(OrganizationSecurityBridge.ToProjection)
            .ToArray();

        await using var provider = BuildOrganizationProvider(orgDb);
        var bridge = OrganizationSecurityBridge.ForStore(
            provider.GetRequiredService<IServiceScopeFactory>(),
            store);
        var backfill = await bridge.BackfillAsync(projections, CancellationToken.None);
        Assert.Equal(1, backfill.Created);
        Assert.Equal(0, backfill.Updated);
        Assert.Equal(projections.Length - 1, backfill.Unchanged);
        Assert.Equal(0, backfill.Deleted);
        var report = await bridge.VerifyAsync(projections, CancellationToken.None);
        Assert.True(report.Valid, report.Failure);
        Assert.Equal(projections.Length, report.MatchedCount);
    }

    [Fact]
    public async Task Restored_old_archive_backfills_registry_parity()
    {
        using var temp = new TempDirectory();
        var passphraseFile = WritePassphraseFile(temp.Root);
        var data = Path.Combine(temp.Root, "data");
        Directory.CreateDirectory(data);
        _ = new SecurityStore(AppDbPath(data));
        var policy = new BackupPolicy { PassphraseFile = passphraseFile };
        var service = new FullInstanceBackupService(data, policy);
        var backup = await service.CreateAsync(Now.AddMinutes(2));
        var archivePath = Path.Combine(
            service.DestinationDirectory,
            backup.BackupId + FullInstanceBackupService.ArchiveExtension);

        var restored = Path.Combine(temp.Root, "restored");
        _ = FullInstanceBackupService.Restore(
            archivePath,
            restored,
            passphraseFile,
            policy);
        Assert.True(File.Exists(OrgDbPath(restored)));
        Assert.Equal(0L, CountRows(OrgDbPath(restored), "organizations"));

        var store = new SecurityStore(AppDbPath(restored));
        var projections = store.ListOrganizations()
            .Select(OrganizationSecurityBridge.ToProjection)
            .ToArray();
        await using var provider = BuildOrganizationProvider(OrgDbPath(restored));
        var bridge = OrganizationSecurityBridge.ForStore(
            provider.GetRequiredService<IServiceScopeFactory>(),
            store);
        var backfill = await bridge.BackfillAsync(projections, CancellationToken.None);
        Assert.Equal(projections.Length, backfill.Created);
        var report = await bridge.VerifyAsync(projections, CancellationToken.None);
        Assert.True(report.Valid, report.Failure);
        Assert.Equal(projections.Length, report.MatchedCount);
    }

    [Fact]
    public async Task Security_changes_and_rollbacks_propagate_to_registry()
    {
        using var database = new SqliteTestDatabase("storyforge-organization-propagation");
        await EnsureMigratedAsync(database.DataDirectory);
        var orgDb = OrgDbPath(database.DataDirectory);
        var store = new SecurityStore(AppDbPath(database.DataDirectory));
        await using var provider = BuildOrganizationProvider(orgDb);
        var bridge = OrganizationSecurityBridge.ForStore(
            provider.GetRequiredService<IServiceScopeFactory>(),
            store);
        _ = await bridge.BackfillAsync(
            store.ListOrganizations()
                .Select(OrganizationSecurityBridge.ToProjection)
                .ToArray(),
            CancellationToken.None);
        store.OrganizationProjectionSink =
            (organizationId, record, eventType) =>
                bridge.NotifySecurityOrganizationChanged(organizationId, record, eventType);

        var created = store.CreateOrganization(
            "Propagation Ltd",
            "Original description",
            UserIds.LocalOwner);
        Assert.Equal(
            "Propagation Ltd",
            ReadRegistry(orgDb, created.OrganizationId)!.DisplayName);

        _ = store.UpdateOrganization(
            created.OrganizationId,
            "Propagation Renamed",
            "Updated description");
        var renamed = ReadRegistry(orgDb, created.OrganizationId)!;
        Assert.Equal("Propagation Renamed", renamed.DisplayName);
        Assert.Equal("Updated description", renamed.Description);
        Assert.Equal("active", renamed.Status);

        _ = store.SetOrganizationStatus(created.OrganizationId, "disabled");
        Assert.Equal("disabled", ReadRegistry(orgDb, created.OrganizationId)!.Status);
        _ = store.SetOrganizationStatus(created.OrganizationId, "active");
        Assert.Equal("active", ReadRegistry(orgDb, created.OrganizationId)!.Status);
        _ = store.SetOrganizationStatus(created.OrganizationId, "removed");
        Assert.Equal("removed", ReadRegistry(orgDb, created.OrganizationId)!.Status);

        // Rollback paths restore the previous lifecycle and delete registry rows.
        var rollbackTarget = store.CreateOrganization(
            "Rollback Ltd",
            "Rollback description",
            UserIds.LocalOwner);
        var snapshot = store.SnapshotOrganizationLifecycle(rollbackTarget.OrganizationId);
        _ = store.SetOrganizationStatus(rollbackTarget.OrganizationId, "disabled");
        Assert.Equal("disabled", ReadRegistry(orgDb, rollbackTarget.OrganizationId)!.Status);
        store.RestoreOrganizationLifecycle(snapshot);
        var restored = ReadRegistry(orgDb, rollbackTarget.OrganizationId)!;
        Assert.Equal("active", restored.Status);
        Assert.Equal("Rollback Ltd", restored.DisplayName);
        store.DeleteOrganizationForRollback(rollbackTarget.OrganizationId);
        Assert.Null(ReadRegistry(orgDb, rollbackTarget.OrganizationId));

        var report = await bridge.VerifyAsync(
            store.ListOrganizations()
                .Select(OrganizationSecurityBridge.ToProjection)
                .ToArray(),
            CancellationToken.None);
        Assert.True(report.Valid, report.Failure);
        Assert.Equal(0, report.PendingSyncCount);
    }

    [Fact]
    public async Task Unavailable_module_keeps_security_write_and_verify_reports_failure()
    {
        using var database = new SqliteTestDatabase("storyforge-organization-unavailable");
        var store = new SecurityStore(AppDbPath(database.DataDirectory));
        var orgDb = OrgDbPath(database.DataDirectory);
        await using var provider = BuildOrganizationProvider(orgDb);
        var bridge = OrganizationSecurityBridge.ForStore(
            provider.GetRequiredService<IServiceScopeFactory>(),
            store);
        store.OrganizationProjectionSink =
            (organizationId, record, eventType) =>
                bridge.NotifySecurityOrganizationChanged(organizationId, record, eventType);

        var created = store.CreateOrganization(
            "Kept despite module failure",
            null,
            UserIds.LocalOwner);
        Assert.NotNull(store.GetOrganization(created.OrganizationId));

        using var output = new StringWriter();
        using var error = new StringWriter();
        var code = await Application.RunAsync(
            ["verify", "organization", "--data", database.DataDirectory, "--json"],
            output,
            error);
        Assert.Equal(1, code);
        using var document = JsonDocument.Parse(output.ToString());
        Assert.False(document.RootElement.GetProperty("valid").GetBoolean());
        Assert.Contains(
            "organization.db",
            document.RootElement.GetProperty("failure").GetString(),
            StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Profile_edit_syncs_to_security_and_cli_verify_reports_drift()
    {
        using var database = new SqliteTestDatabase("storyforge-organization-two-way");
        await EnsureMigratedAsync(database.DataDirectory);
        var orgDb = OrgDbPath(database.DataDirectory);
        var store = new SecurityStore(AppDbPath(database.DataDirectory));
        var created = store.CreateOrganization(
            "Canonical Ltd",
            "Canonical description",
            UserIds.LocalOwner);
        await using var provider = BuildOrganizationProvider(orgDb);
        var bridge = OrganizationSecurityBridge.ForStore(
            provider.GetRequiredService<IServiceScopeFactory>(),
            store);
        _ = await bridge.BackfillAsync(
            store.ListOrganizations()
                .Select(OrganizationSecurityBridge.ToProjection)
                .ToArray(),
            CancellationToken.None);
        store.OrganizationProjectionSink =
            (organizationId, record, eventType) =>
                bridge.NotifySecurityOrganizationChanged(organizationId, record, eventType);

        var updatedAt = DateTimeOffset.UtcNow.AddMinutes(1);
        using (var scope = provider.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<OrganizationDbContext>()
                .UseScope(DataScope.ForOrganization(created.OrganizationId));
            var repository = scope.ServiceProvider.GetRequiredService<IOrganizationRepository>();
            var updated = await repository.UpdateProfileAsync(
                created.OrganizationId,
                new OrganizationProfileUpdate(
                    "Edited in registry",
                    null,
                    "Edited description",
                    null,
                    null,
                    null),
                1,
                updatedAt,
                CancellationToken.None);
            Assert.NotNull(updated);
            Assert.Equal(2, updated.RowVersion);
            var administration = scope.ServiceProvider
                .GetRequiredService<IOrganizationAdministrationRepository>();
            var pending = await administration.ListPendingSyncAsync(10, CancellationToken.None);
            var message = Assert.Single(pending);
            Assert.Equal(OrganizationSyncDirections.OrganizationToSecurity, message.Direction);
            Assert.Equal(OrganizationSyncEventTypes.Profile, message.EventType);
            Assert.Equal(created.OrganizationId, message.OrganizationId);
        }

        // Security is unchanged until the outbox worker processes the edit.
        Assert.Equal("Canonical Ltd", store.GetOrganization(created.OrganizationId)!.Name);
        var processed = await bridge.ProcessPendingAsync(CancellationToken.None);
        Assert.Equal(1, processed);
        var security = store.GetOrganization(created.OrganizationId)!;
        Assert.Equal("Edited in registry", security.Name);
        Assert.Equal("Edited description", security.Description);
        Assert.Equal("active", security.Status);
        Assert.Equal(UserIds.LocalOwner, security.OwnerUserId);

        string RunVerify(out int exitCode)
        {
            using var output = new StringWriter();
            using var error = new StringWriter();
            exitCode = Application.RunAsync(
                    ["verify", "organization", "--data", database.DataDirectory, "--json"],
                    output,
                    error)
                .GetAwaiter()
                .GetResult();
            return output.ToString();
        }

        var validOutput = RunVerify(out var validCode);
        Assert.Equal(0, validCode);
        using (var valid = JsonDocument.Parse(validOutput))
        {
            Assert.True(valid.RootElement.GetProperty("valid").GetBoolean());
            Assert.Equal(0, valid.RootElement.GetProperty("pendingSyncCount").GetInt32());
        }

        ExecuteSql(
            orgDb,
            $"""
            UPDATE organizations
            SET display_name = 'Drifted name'
            WHERE organization_id = '{created.OrganizationId}';
            """);
        var driftOutput = RunVerify(out var driftCode);
        Assert.Equal(1, driftCode);
        using (var drift = JsonDocument.Parse(driftOutput))
        {
            Assert.False(drift.RootElement.GetProperty("valid").GetBoolean());
            var entry = Assert.Single(drift.RootElement.GetProperty("drifts").EnumerateArray());
            Assert.Equal(created.OrganizationId, entry.GetProperty("organizationId").GetString());
            Assert.Equal("field_mismatch", entry.GetProperty("kind").GetString());
            Assert.Contains(
                "displayName",
                entry.GetProperty("fields").EnumerateArray().Select(item => item.GetString()));
        }

        using (var output = new StringWriter())
        using (var error = new StringWriter())
        {
            var usageCode = await Application.RunAsync(
                ["verify", "organization", "--unknown"],
                output,
                error);
            Assert.Equal(2, usageCode);
        }
    }

    [Fact]
    public async Task Fresh_host_start_backfills_local_organization_and_http_changes_propagate()
    {
        using var temp = new TempDirectory();
        await using (var setup = await StartLocalAsync(temp.Root))
        {
            using var client = setup.CreateClient();
            var response = await client.PostAsJsonAsync(
                "/api/auth/setup",
                new
                {
                    token = setup.SetupToken,
                    name = "owner",
                    password = "correct horse battery",
                });
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        await using var server = await StartLocalAsync(temp.Root);
        var orgDb = OrgDbPath(temp.Root);
        await using var provider = BuildOrganizationProvider(orgDb);
        var initialReport = await VerifyBridge(provider).VerifyAsync(
            SecurityStore.ReadOrganizationProjections(AppDbPath(temp.Root)),
            CancellationToken.None);
        Assert.True(initialReport.Valid, initialReport.Failure);
        Assert.True(initialReport.MatchedCount >= 1);
        Assert.Equal(0, initialReport.PendingSyncCount);
        Assert.NotNull(ReadRegistry(orgDb, OrganizationIds.LocalOrganization));

        using var owner = Client(server);
        var (_, csrf) = await LoginAsync(owner, "owner", "correct horse battery");
        using var createResponse = await SendAsync(
            owner,
            HttpMethod.Post,
            "/api/organizations",
            new { name = "HTTP Org", description = "HTTP description" },
            csrf);
        Assert.Equal(HttpStatusCode.Created, createResponse.StatusCode);
        using var createJson = JsonDocument.Parse(
            await createResponse.Content.ReadAsStringAsync());
        var organizationId = createJson.RootElement.GetProperty("organizationId").GetString()!;

        using var renameResponse = await SendAsync(
            owner,
            HttpMethod.Patch,
            $"/api/organizations/{organizationId}",
            new { name = "HTTP Renamed", description = "HTTP updated" },
            csrf);
        Assert.Equal(HttpStatusCode.OK, renameResponse.StatusCode);

        using var disableResponse = await SendAsync(
            owner,
            HttpMethod.Post,
            $"/api/organizations/{organizationId}/disable",
            body: null,
            csrf);
        Assert.Equal(HttpStatusCode.OK, disableResponse.StatusCode);

        var registry = ReadRegistry(orgDb, organizationId);
        Assert.NotNull(registry);
        Assert.Equal("HTTP Renamed", registry.DisplayName);
        Assert.Equal("HTTP updated", registry.Description);
        Assert.Equal("disabled", registry.Status);

        var report = await VerifyBridge(provider).VerifyAsync(
            SecurityStore.ReadOrganizationProjections(AppDbPath(temp.Root)),
            CancellationToken.None);
        Assert.True(report.Valid, report.Failure);
        Assert.Equal(0, report.PendingSyncCount);
    }

    private static StoryForge.Organization.OrganizationRecord? ReadRegistry(
        string orgDb,
        string organizationId)
    {
        using var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = orgDb,
                Pooling = false,
            }.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT organization_id, display_name, description, status,
                   created_at, updated_at, row_version
            FROM organizations WHERE organization_id = $id;
            """;
        command.Parameters.AddWithValue("$id", organizationId);
        using var reader = command.ExecuteReader();
        if (!reader.Read())
        {
            return null;
        }

        return new StoryForge.Organization.OrganizationRecord(
            reader.GetString(0),
            reader.GetString(1),
            null,
            reader.IsDBNull(2) ? null : reader.GetString(2),
            null,
            reader.GetString(3),
            null,
            null,
            DateTimeOffset.Parse(reader.GetString(4)),
            DateTimeOffset.Parse(reader.GetString(5)),
            reader.GetInt32(6));
    }

    private static string WritePassphraseFile(string root)
    {
        var path = Path.Combine(root, "passphrase.txt");
        File.WriteAllText(path, Passphrase + "\n");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(
                path,
                UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }

        return path;
    }

    private static Task<WebServerHandle> StartLocalAsync(string data) =>
        new WebCommand().StartAsync(new WebCommandOptions
        {
            Host = "127.0.0.1",
            Port = 0,
            DataDirectory = data,
            WorkflowsDirectory = TestWorkflowPackages.AllDirectory,
            UiDirectory = Path.Combine(data, "no-ui"),
        });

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

    private static HttpClient Client(WebServerHandle server)
    {
        var handler = new HttpClientHandler
        {
            CookieContainer = new CookieContainer(),
            AllowAutoRedirect = true,
        };
        return new HttpClient(handler) { BaseAddress = server.BaseAddress };
    }

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Root = Path.Combine(
                Path.GetTempPath(),
                $"storyforge-org-sync-{Guid.NewGuid():N}");
            Directory.CreateDirectory(Root);
        }

        public string Root { get; }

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
