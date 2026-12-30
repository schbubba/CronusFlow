using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using StoryForge.App.Web;
using StoryForge.App.Web.Settings;
using StoryForge.Data;
using StoryForge.Organization;
using StoryForge.Organization.Data;

namespace StoryForge.Tests;

[Collection("EfCorePersistenceSequential")]
public sealed class OrganizationModuleTests
{
    private const string Passphrase = "organization-backup-test-passphrase-2026";

    private static readonly DateTimeOffset Now =
        new(2026, 12, 29, 10, 0, 0, TimeSpan.Zero);

    private static string DbPath(string dataDirectory) =>
        Path.Combine(dataDirectory, OrganizationModuleDatabase.DatabaseFileName);

    private static OrganizationRecord NewRecord(string organizationId = "org_alpha") =>
        new(
            organizationId,
            "Alpha Ltd",
            "Alpha Legal Ltd",
            "Primary organization",
            OrganizationKinds.Company,
            OrganizationStatuses.Active,
            "Europe/Paris",
            "en-US",
            Now,
            Now,
            1);

    private static async Task EnsureMigratedAsync(string dataDirectory)
    {
        var coordinator = new StoryForgeMigrationCoordinator(
            new StoryForgeDataOptions(StoryForgeDataProvider.Sqlite, dataDirectory));
        await coordinator.MigrateAsync(
                [OrganizationModuleDatabase.CreateDescriptor()],
                CancellationToken.None)
            .ConfigureAwait(false);
    }

    private static long CountOrganizations(string databasePath)
    {
        using var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = databasePath,
                Pooling = false,
            }.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM organizations;";
        return Convert.ToInt64(command.ExecuteScalar());
    }

    [Fact]
    public void Module_contracts_and_async_repositories_do_not_leak_ef_types()
    {
        PersistenceTestSupport.AssertContractsDoNotLeakEfTypes(
            typeof(IOrganizationRepository),
            typeof(IOrganizationAdministrationRepository));
        Assert.DoesNotContain(
            typeof(IOrganizationRepository).Assembly.GetReferencedAssemblies(),
            reference => reference.Name is "Microsoft.EntityFrameworkCore"
                or "Microsoft.EntityFrameworkCore.Sqlite"
                or "Microsoft.Data.Sqlite"
                or "StoryForge.Data"
                or "StoryForge.Organization.Data");
    }

    [Fact]
    public async Task Fresh_migration_creates_schema_and_revalidates_current()
    {
        using var database = new SqliteTestDatabase("storyforge-organization");
        var descriptor = OrganizationModuleDatabase.CreateDescriptor();
        var results = await database.MigrateAsync(descriptor);
        Assert.Equal(StoryForgeMigrationResultKind.Fresh, results[0].Kind);
        Assert.Null(results[0].BackupPath);

        var again = await database.MigrateAsync(descriptor);
        Assert.Equal(StoryForgeMigrationResultKind.Current, again[0].Kind);

        var path = DbPath(database.DataDirectory);
        using var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        connection.Open();
        using (var table = connection.CreateCommand())
        {
            table.CommandText =
                "SELECT sql FROM sqlite_master WHERE type = 'table' AND name = 'organizations';";
            var sql = table.ExecuteScalar()?.ToString() ?? string.Empty;
            Assert.Contains("status IN ('active', 'disabled', 'removed')", sql);
            Assert.Contains("'department_of_group'", sql);
            Assert.Contains("row_version INTEGER NOT NULL DEFAULT 1 CHECK (row_version > 0)", sql);
            Assert.Contains("updated_at >= created_at", sql);
        }

        using (var index = connection.CreateCommand())
        {
            index.CommandText =
                "SELECT COUNT(*) FROM sqlite_master WHERE type = 'index' AND name = 'organizations_status' AND tbl_name = 'organizations';";
            Assert.Equal(1L, Convert.ToInt64(index.ExecuteScalar()));
        }

        using (var columns = connection.CreateCommand())
        {
            columns.CommandText = "PRAGMA table_info('organizations');";
            var names = new List<string>();
            using var reader = columns.ExecuteReader();
            while (reader.Read())
            {
                names.Add(reader.GetString(1));
            }

            Assert.Equal(
                [
                    "organization_id",
                    "display_name",
                    "legal_name",
                    "description",
                    "organization_kind",
                    "status",
                    "timezone",
                    "default_locale",
                    "created_at",
                    "updated_at",
                    "row_version",
                ],
                names);
        }

        using (var history = connection.CreateCommand())
        {
            history.CommandText =
                "SELECT MigrationId FROM __EFMigrationsHistory ORDER BY MigrationId;";
            var migrations = new List<string>();
            using var reader = history.ExecuteReader();
            while (reader.Read())
            {
                migrations.Add(reader.GetString(0));
            }

            Assert.Equal(
                [
                    OrganizationModuleDatabase.InitialMigrationId,
                    OrganizationModuleDatabase.SyncOutboxMigrationId,
                    OrganizationModuleDatabase.StructureMigrationId,
                    OrganizationModuleDatabase.GovernanceMigrationId,
                    OrganizationModuleDatabase.TemplateMigrationId,
                    OrganizationModuleDatabase.GovernanceTemplateProvenanceMigrationId,
                ],
                migrations);
        }

        using (var outbox = connection.CreateCommand())
        {
            outbox.CommandText =
                "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'organization_sync_outbox';";
            Assert.Equal(1L, Convert.ToInt64(outbox.ExecuteScalar()));
        }
    }

    [Fact]
    public async Task Schema_rejects_invalid_status_kind_display_name_row_version_and_time_order()
    {
        using var database = new SqliteTestDatabase("storyforge-organization");
        await EnsureMigratedAsync(database.DataDirectory);
        var path = DbPath(database.DataDirectory);

        void Insert(
            string id,
            string displayName,
            string? kind,
            string status,
            int rowVersion,
            string createdAt,
            string updatedAt)
        {
            using var connection = new SqliteConnection(
                new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO organizations (
                    organization_id, display_name, organization_kind, status,
                    created_at, updated_at, row_version)
                VALUES ($id, $display, $kind, $status, $created, $updated, $version);
                """;
            command.Parameters.AddWithValue("$id", id);
            command.Parameters.AddWithValue("$display", displayName);
            command.Parameters.AddWithValue("$kind", (object?)kind ?? DBNull.Value);
            command.Parameters.AddWithValue("$status", status);
            command.Parameters.AddWithValue("$created", createdAt);
            command.Parameters.AddWithValue("$updated", updatedAt);
            command.Parameters.AddWithValue("$version", rowVersion);
            command.ExecuteNonQuery();
        }

        const string created = "2026-12-29T10:00:00.0000000+00:00";
        Assert.Throws<SqliteException>(() =>
            Insert("org_bad_status", "Bad", null, "deleted", 1, created, created));
        Assert.Throws<SqliteException>(() =>
            Insert("org_bad_kind", "Bad", "club", "active", 1, created, created));
        Assert.Throws<SqliteException>(() =>
            Insert("org_bad_name", "   ", null, "active", 1, created, created));
        Assert.Throws<SqliteException>(() =>
            Insert("org_bad_version", "Bad", null, "active", 0, created, created));
        Assert.Throws<SqliteException>(() =>
            Insert(
                "org_bad_order",
                "Bad",
                null,
                "active",
                1,
                "2026-12-29T10:05:00.0000000+00:00",
                created));
    }

    [Fact]
    public async Task Repository_creates_reads_and_updates_profile_with_row_version()
    {
        using var database = new SqliteTestDatabase("storyforge-organization");
        await EnsureMigratedAsync(database.DataDirectory);
        var path = DbPath(database.DataDirectory);

        using (var context = OrganizationModuleDatabase.CreateDbContext(path))
        {
            context.UseScope(DataScope.ForOrganization("org_alpha"));
            var repository = new OrganizationRepository(context);
            var created = await repository.CreateAsync(NewRecord(), CancellationToken.None);
            Assert.Equal("org_alpha", created.OrganizationId);
            Assert.Equal("Alpha Ltd", created.DisplayName);
            Assert.Equal(OrganizationKinds.Company, created.OrganizationKind);
            Assert.Equal(OrganizationStatuses.Active, created.Status);
            Assert.Equal("Europe/Paris", created.TimeZone);
            Assert.Equal("en-US", created.DefaultLocale);
            Assert.Equal(1, created.RowVersion);
        }

        using (var context = OrganizationModuleDatabase.CreateDbContext(path))
        {
            context.UseScope(DataScope.ForOrganization("org_alpha"));
            var repository = new OrganizationRepository(context);
            var duplicate = await Assert.ThrowsAsync<OrganizationConflictException>(
                () => repository.CreateAsync(NewRecord(), CancellationToken.None));
            Assert.Equal(OrganizationErrorCodes.AlreadyExists, duplicate.Code);

            var loaded = await repository.GetAsync("org_alpha", CancellationToken.None);
            Assert.NotNull(loaded);
            Assert.Equal(Now, loaded.CreatedAt);

            var updated = await repository.UpdateProfileAsync(
                "org_alpha",
                new OrganizationProfileUpdate(
                    " Alpha Renamed ",
                    null,
                    "Updated description",
                    OrganizationKinds.Nonprofit,
                    "UTC",
                    "fr-FR"),
                1,
                Now.AddMinutes(5),
                CancellationToken.None);
            Assert.NotNull(updated);
            Assert.Equal("Alpha Renamed", updated.DisplayName);
            Assert.Null(updated.LegalName);
            Assert.Equal("Updated description", updated.Description);
            Assert.Equal(OrganizationKinds.Nonprofit, updated.OrganizationKind);
            Assert.Equal("UTC", updated.TimeZone);
            Assert.Equal("fr-FR", updated.DefaultLocale);
            Assert.Equal(2, updated.RowVersion);
            Assert.Equal(Now.AddMinutes(5), updated.UpdatedAt);

            var stale = await Assert.ThrowsAsync<OrganizationConflictException>(
                () => repository.UpdateProfileAsync(
                    "org_alpha",
                    new OrganizationProfileUpdate("Stale", null, null, null, null, null),
                    1,
                    Now.AddMinutes(6),
                    CancellationToken.None));
            Assert.Equal(OrganizationErrorCodes.RowVersionConflict, stale.Code);

            using (var missingContext = OrganizationModuleDatabase.CreateDbContext(path))
            {
                missingContext.UseScope(DataScope.ForOrganization("org_missing"));
                var missingRepository = new OrganizationRepository(missingContext);
                var missing = await missingRepository.UpdateProfileAsync(
                    "org_missing",
                    new OrganizationProfileUpdate("Missing", null, null, null, null, null),
                    1,
                    Now.AddMinutes(6),
                    CancellationToken.None);
                Assert.Null(missing);
                Assert.Null(await missingRepository.GetAsync(
                    "org_missing",
                    CancellationToken.None));
            }

            await Assert.ThrowsAsync<OrganizationValidationException>(
                () => repository.CreateAsync(NewRecord() with { DisplayName = "   " }, CancellationToken.None));
            await Assert.ThrowsAsync<OrganizationValidationException>(
                () => repository.CreateAsync(NewRecord() with { OrganizationKind = "club" }, CancellationToken.None));
            await Assert.ThrowsAsync<OrganizationValidationException>(
                () => repository.CreateAsync(NewRecord() with { TimeZone = "Mars/Olympus" }, CancellationToken.None));
            await Assert.ThrowsAsync<OrganizationValidationException>(
                () => repository.CreateAsync(NewRecord() with { DefaultLocale = "not a locale!" }, CancellationToken.None));
            await Assert.ThrowsAsync<OrganizationValidationException>(
                () => repository.CreateAsync(NewRecord() with { OrganizationId = "../bad" }, CancellationToken.None));
            await Assert.ThrowsAsync<OrganizationValidationException>(
                () => repository.CreateAsync(NewRecord() with { Status = "deleted" }, CancellationToken.None));
            await Assert.ThrowsAsync<OrganizationValidationException>(
                () => repository.CreateAsync(NewRecord() with { UpdatedAt = Now.AddMinutes(-1) }, CancellationToken.None));
            await Assert.ThrowsAsync<OrganizationValidationException>(
                () => repository.UpdateProfileAsync(
                    "org_alpha",
                    new OrganizationProfileUpdate(new string('a', 201), null, null, null, null, null),
                    2,
                    Now.AddMinutes(7),
                    CancellationToken.None));
        }
    }

    [Fact]
    public async Task Repository_enforces_organization_scope_list_limit_and_purge()
    {
        using var database = new SqliteTestDatabase("storyforge-organization");
        await EnsureMigratedAsync(database.DataDirectory);
        var path = DbPath(database.DataDirectory);

        using (var context = OrganizationModuleDatabase.CreateDbContext(path))
        {
            var repository = new OrganizationRepository(context);
            context.UseScope(DataScope.ForOrganization("org_alpha"));
            await repository.CreateAsync(NewRecord("org_alpha"), CancellationToken.None);
            context.UseScope(DataScope.ForOrganization("org_beta"));
            await repository.CreateAsync(NewRecord("org_beta"), CancellationToken.None);

            var listed = await repository.ListAllAsync(10, CancellationToken.None);
            Assert.Equal(["org_alpha", "org_beta"], listed.Select(item => item.OrganizationId));
            var limited = await repository.ListAllAsync(1, CancellationToken.None);
            Assert.Single(limited);
            await Assert.ThrowsAsync<OrganizationValidationException>(
                () => repository.ListAllAsync(0, CancellationToken.None));
            await Assert.ThrowsAsync<OrganizationValidationException>(
                () => repository.ListAllAsync(OrganizationLimits.MaxListLimit + 1, CancellationToken.None));
        }

        using (var unscoped = OrganizationModuleDatabase.CreateDbContext(path))
        {
            Assert.Empty(await unscoped.Organizations.AsNoTracking().ToListAsync());
        }

        using (var alphaContext = OrganizationModuleDatabase.CreateDbContext(path))
        {
            alphaContext.UseScope(DataScope.ForOrganization("org_alpha"));
            var visible = await alphaContext.Organizations.AsNoTracking().ToListAsync();
            Assert.Single(visible);
            Assert.Equal("org_alpha", visible[0].OrganizationId);

            alphaContext.Organizations.Add(new OrganizationEntity
            {
                OrganizationId = "org_beta",
                DisplayName = "Beta Ltd",
                Status = OrganizationStatuses.Active,
                CreatedAt = Now,
                UpdatedAt = Now,
                RowVersion = 1,
            });
            await Assert.ThrowsAsync<DataScopeException>(() => alphaContext.SaveChangesAsync());
        }

        using (var context = OrganizationModuleDatabase.CreateDbContext(path))
        {
            var repository = new OrganizationRepository(context);
            Assert.Equal(2, await repository.PurgeAllDataAsync(CancellationToken.None));
            Assert.Empty(await repository.ListAllAsync(10, CancellationToken.None));
        }
    }

    [Fact]
    public async Task Repository_maps_database_concurrency_failure_to_conflict()
    {
        using var database = new SqliteTestDatabase("storyforge-organization");
        await EnsureMigratedAsync(database.DataDirectory);
        var path = DbPath(database.DataDirectory);
        using (var context = OrganizationModuleDatabase.CreateDbContext(path))
        {
            context.UseScope(DataScope.ForOrganization("org_alpha"));
            var repository = new OrganizationRepository(context);
            await repository.CreateAsync(NewRecord(), CancellationToken.None);
        }

        using var staleContext = OrganizationModuleDatabase.CreateDbContext(path);
        staleContext.UseScope(DataScope.ForOrganization("org_alpha"));
        var tracked = await staleContext.Organizations
            .SingleAsync(item => item.OrganizationId == "org_alpha");
        Assert.Equal(1, tracked.RowVersion);

        using (var freshContext = OrganizationModuleDatabase.CreateDbContext(path))
        {
            freshContext.UseScope(DataScope.ForOrganization("org_alpha"));
            var freshRepository = new OrganizationRepository(freshContext);
            var updated = await freshRepository.UpdateProfileAsync(
                "org_alpha",
                new OrganizationProfileUpdate("First", null, null, null, null, null),
                1,
                Now.AddMinutes(5),
                CancellationToken.None);
            Assert.Equal(2, updated!.RowVersion);
        }

        var staleRepository = new OrganizationRepository(staleContext);
        var conflict = await Assert.ThrowsAsync<OrganizationConflictException>(
            () => staleRepository.UpdateProfileAsync(
                "org_alpha",
                new OrganizationProfileUpdate("Second", null, null, null, null, null),
                1,
                Now.AddMinutes(6),
                CancellationToken.None));
        Assert.Equal(OrganizationErrorCodes.RowVersionConflict, conflict.Code);
    }

    [Fact]
    public async Task Host_registration_and_migration_helper_resolve_scoped_repository()
    {
        using var database = new SqliteTestDatabase("storyforge-organization-host");
        await WebCommand.EnsureOrganizationMigratedAsync(
            database.DataDirectory,
            CancellationToken.None);
        var services = new ServiceCollection();
        services.AddOrganizationData(DbPath(database.DataDirectory));
        await using var provider = services.BuildServiceProvider();
        using (var scope = provider.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<OrganizationDbContext>()
                .UseScope(DataScope.ForOrganization("org_alpha"));
            var repository = scope.ServiceProvider.GetRequiredService<IOrganizationRepository>();
            var administration = scope.ServiceProvider.GetRequiredService<IOrganizationAdministrationRepository>();
            Assert.Same(repository, administration);
            var created = await repository.CreateAsync(NewRecord(), CancellationToken.None);
            Assert.Equal("org_alpha", created.OrganizationId);
        }

        using (var scope = provider.CreateScope())
        {
            var administration = scope.ServiceProvider.GetRequiredService<IOrganizationAdministrationRepository>();
            var listed = await administration.ListAllAsync(10, CancellationToken.None);
            Assert.Single(listed);
        }
    }

    [Fact]
    public async Task Restore_validation_creates_empty_current_schema_and_rejects_unknown_or_tampered_history()
    {
        var descriptor = OrganizationModuleDatabase.CreateDescriptor();
        using var empty = new SqliteTestDatabase("storyforge-organization-restore");
        await StoryForgeDatabaseMaintenance.ValidateRestoreAsync(
            descriptor,
            empty.DataDirectory,
            CancellationToken.None);
        var emptyPath = DbPath(empty.DataDirectory);
        Assert.True(File.Exists(emptyPath));
        Assert.Equal(0L, CountOrganizations(emptyPath));
        await StoryForgeDatabaseMaintenance.ValidateRestoreAsync(
            descriptor,
            empty.DataDirectory,
            CancellationToken.None);

        using var tampered = new SqliteTestDatabase("storyforge-organization-tampered");
        await EnsureMigratedAsync(tampered.DataDirectory);
        using (var connection = new SqliteConnection(
                   new SqliteConnectionStringBuilder
                   {
                       DataSource = DbPath(tampered.DataDirectory),
                       Pooling = false,
                   }.ToString()))
        {
            connection.Open();
            using var drop = connection.CreateCommand();
            drop.CommandText = "DROP INDEX organizations_status;";
            drop.ExecuteNonQuery();
        }

        var tamperedFailure = await Assert.ThrowsAsync<StoryForgeMigrationException>(
            () => StoryForgeDatabaseMaintenance.ValidateRestoreAsync(
                descriptor,
                tampered.DataDirectory,
                CancellationToken.None));
        Assert.Equal("migration_schema_invalid", tamperedFailure.Code);

        using var tamperedTable = new SqliteTestDatabase("storyforge-organization-tampered-table");
        await EnsureMigratedAsync(tamperedTable.DataDirectory);
        using (var connection = new SqliteConnection(
                   new SqliteConnectionStringBuilder
                   {
                       DataSource = DbPath(tamperedTable.DataDirectory),
                       Pooling = false,
                   }.ToString()))
        {
            connection.Open();
            using var rebuild = connection.CreateCommand();
            rebuild.CommandText = """
                ALTER TABLE organizations RENAME TO organizations_old;
                CREATE TABLE organizations (
                    organization_id TEXT NOT NULL PRIMARY KEY,
                    display_name TEXT NOT NULL,
                    legal_name TEXT NULL,
                    description TEXT NULL,
                    organization_kind TEXT NULL,
                    status TEXT NOT NULL,
                    timezone TEXT NULL,
                    default_locale TEXT NULL,
                    created_at TEXT NOT NULL,
                    updated_at TEXT NOT NULL,
                    row_version INTEGER NOT NULL DEFAULT 1
                );
                DROP TABLE organizations_old;
                """;
            rebuild.ExecuteNonQuery();
        }

        var tamperedTableFailure = await Assert.ThrowsAsync<StoryForgeMigrationException>(
            () => StoryForgeDatabaseMaintenance.ValidateRestoreAsync(
                descriptor,
                tamperedTable.DataDirectory,
                CancellationToken.None));
        Assert.Equal("migration_schema_invalid", tamperedTableFailure.Code);

        using var unversioned = new SqliteTestDatabase("storyforge-organization-unversioned");
        using (var connection = new SqliteConnection(
                   new SqliteConnectionStringBuilder
                   {
                       DataSource = DbPath(unversioned.DataDirectory),
                       Pooling = false,
                   }.ToString()))
        {
            connection.Open();
            using var create = connection.CreateCommand();
            create.CommandText = "CREATE TABLE organizations (organization_id TEXT PRIMARY KEY);";
            create.ExecuteNonQuery();
        }

        var unversionedFailure = await Assert.ThrowsAsync<StoryForgeMigrationException>(
            () => StoryForgeDatabaseMaintenance.ValidateRestoreAsync(
                descriptor,
                unversioned.DataDirectory,
                CancellationToken.None));
        Assert.Equal("migration_unknown_schema", unversionedFailure.Code);

        using var future = new SqliteTestDatabase("storyforge-organization-future");
        await EnsureMigratedAsync(future.DataDirectory);
        using (var connection = new SqliteConnection(
                   new SqliteConnectionStringBuilder
                   {
                       DataSource = DbPath(future.DataDirectory),
                       Pooling = false,
                   }.ToString()))
        {
            connection.Open();
            using var insert = connection.CreateCommand();
            insert.CommandText = """
                INSERT INTO __EFMigrationsHistory (MigrationId, ProductVersion)
                VALUES ('20991231000000_Future', '8.0.0');
                """;
            insert.ExecuteNonQuery();
        }

        var futureFailure = await Assert.ThrowsAsync<StoryForgeMigrationException>(
            () => StoryForgeDatabaseMaintenance.ValidateRestoreAsync(
                descriptor,
                future.DataDirectory,
                CancellationToken.None));
        Assert.Equal("migration_history_unknown", futureFailure.Code);

        using var corrupt = new SqliteTestDatabase("storyforge-organization-corrupt");
        File.WriteAllText(DbPath(corrupt.DataDirectory), "not a sqlite database");
        var corruptFailure = await Assert.ThrowsAsync<StoryForgeMigrationException>(
            () => StoryForgeDatabaseMaintenance.ValidateRestoreAsync(
                descriptor,
                corrupt.DataDirectory,
                CancellationToken.None));
        Assert.Equal("restore_integrity_failed", corruptFailure.Code);
    }

    [Fact]
    public async Task Full_backup_restores_organization_registry_and_builds_empty_store_for_old_archives()
    {
        using var temp = new TempDirectory();
        var passphraseFile = WritePassphraseFile(temp.Root);

        var data = Path.Combine(temp.Root, "data");
        Directory.CreateDirectory(data);
        CreateAppDatabase(data, "org_alpha");
        CreateRunsDatabase(data, "org_alpha", "proj_alpha");
        await EnsureMigratedAsync(data);
        using (var context = OrganizationModuleDatabase.CreateDbContext(DbPath(data)))
        {
            context.UseScope(DataScope.ForOrganization("org_alpha"));
            var repository = new OrganizationRepository(context);
            await repository.CreateAsync(NewRecord("org_alpha"), CancellationToken.None);
        }

        var policy = new BackupPolicy { PassphraseFile = passphraseFile };
        var service = new FullInstanceBackupService(data, policy);
        var backup = await service.CreateAsync(Now.AddMinutes(2));
        var archivePath = Path.Combine(
            service.DestinationDirectory,
            backup.BackupId + FullInstanceBackupService.ArchiveExtension);
        var restoredDirectory = Path.Combine(temp.Root, "restored");
        var result = FullInstanceBackupService.Restore(
            archivePath,
            restoredDirectory,
            passphraseFile,
            policy);
        Assert.True(result.FilesRestored > 0);

        var restoredPath = DbPath(restoredDirectory);
        Assert.True(File.Exists(restoredPath));
        using (var context = OrganizationModuleDatabase.CreateDbContext(restoredPath))
        {
            context.UseScope(DataScope.ForOrganization("org_alpha"));
            var repository = new OrganizationRepository(context);
            var restored = await repository.GetAsync("org_alpha", CancellationToken.None);
            Assert.NotNull(restored);
            Assert.Equal("Alpha Ltd", restored.DisplayName);
            Assert.Equal("Alpha Legal Ltd", restored.LegalName);
            Assert.Equal(OrganizationKinds.Company, restored.OrganizationKind);
            Assert.Equal(OrganizationStatuses.Active, restored.Status);
            Assert.Equal("Europe/Paris", restored.TimeZone);
            Assert.Equal("en-US", restored.DefaultLocale);
            Assert.Equal(1, restored.RowVersion);
        }

        // An older archive without organization.db restores an empty current schema.
        var legacyData = Path.Combine(temp.Root, "legacy-data");
        Directory.CreateDirectory(legacyData);
        CreateAppDatabase(legacyData);
        var legacyService = new FullInstanceBackupService(legacyData, policy);
        var legacyBackup = await legacyService.CreateAsync(Now.AddMinutes(3));
        var legacyArchive = Path.Combine(
            legacyService.DestinationDirectory,
            legacyBackup.BackupId + FullInstanceBackupService.ArchiveExtension);
        var legacyRestored = Path.Combine(temp.Root, "legacy-restored");
        _ = FullInstanceBackupService.Restore(
            legacyArchive,
            legacyRestored,
            passphraseFile,
            policy);
        var legacyPath = DbPath(legacyRestored);
        Assert.True(File.Exists(legacyPath));
        Assert.Equal(0L, CountOrganizations(legacyPath));

        // An unknown or newer history is rejected and the restore target is untouched.
        var futureData = Path.Combine(temp.Root, "future-data");
        Directory.CreateDirectory(futureData);
        CreateAppDatabase(futureData, "org_alpha");
        CreateRunsDatabase(futureData, "org_alpha", "proj_alpha");
        await EnsureMigratedAsync(futureData);
        using (var connection = new SqliteConnection(
                   new SqliteConnectionStringBuilder
                   {
                       DataSource = DbPath(futureData),
                       Pooling = false,
                   }.ToString()))
        {
            connection.Open();
            using var insert = connection.CreateCommand();
            insert.CommandText = """
                INSERT INTO __EFMigrationsHistory (MigrationId, ProductVersion)
                VALUES ('20991231000000_Future', '8.0.0');
                """;
            insert.ExecuteNonQuery();
        }

        var futureService = new FullInstanceBackupService(futureData, policy);
        var rejected = await Assert.ThrowsAsync<StoryForgeMigrationException>(
            () => futureService.CreateAsync(Now.AddMinutes(4)));
        Assert.Equal("migration_history_unknown", rejected.Code);
        var futureTarget = Path.Combine(temp.Root, "future-restored");
        Assert.False(Directory.Exists(futureTarget));
    }

    [Fact]
    public async Task Reset_owner_purges_organization_registry_rows()
    {
        using var temp = new TempDirectory();
        var data = Path.Combine(temp.Root, "data");
        Directory.CreateDirectory(data);
        await EnsureMigratedAsync(data);
        using (var context = OrganizationModuleDatabase.CreateDbContext(DbPath(data)))
        {
            context.UseScope(DataScope.ForOrganization("org_alpha"));
            var repository = new OrganizationRepository(context);
            await repository.CreateAsync(NewRecord("org_alpha"), CancellationToken.None);
        }

        using var output = new StringWriter();
        var code = await WebCommand.ResetOwnerAsync(
            new WebCommandOptions
            {
                Host = "127.0.0.1",
                DataDirectory = data,
                ResetOwner = true,
            },
            output,
            outputRedirected: false);
        Assert.Equal(0, code);
        Assert.Equal(0L, CountOrganizations(DbPath(data)));
        using var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = DbPath(data),
                Pooling = false,
            }.ToString());
        connection.Open();
        using var outbox = connection.CreateCommand();
        outbox.CommandText = "SELECT COUNT(*) FROM organization_sync_outbox;";
        Assert.Equal(0L, Convert.ToInt64(outbox.ExecuteScalar()));
    }

    private static void CreateAppDatabase(string data, params string[] organizationIds)
    {
        Directory.CreateDirectory(data);
        using var app = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = Path.Combine(data, "app.db"),
                Pooling = false,
            }.ToString());
        app.Open();
        using (var create = app.CreateCommand())
        {
            create.CommandText = """
                CREATE TABLE organizations (
                    organization_id TEXT PRIMARY KEY,
                    name TEXT NOT NULL,
                    status TEXT NOT NULL
                );
                """;
            create.ExecuteNonQuery();
        }

        foreach (var organizationId in organizationIds)
        {
            using var insert = app.CreateCommand();
            insert.CommandText = """
                INSERT INTO organizations (organization_id, name, status)
                VALUES ($id, $name, 'active');
                """;
            insert.Parameters.AddWithValue("$id", organizationId);
            insert.Parameters.AddWithValue("$name", "Organization " + organizationId);
            insert.ExecuteNonQuery();
        }
    }

    private static void CreateRunsDatabase(string data, string organizationId, string projectId)
    {
        Directory.CreateDirectory(data);
        using var runs = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = Path.Combine(data, "runs.db"),
                Pooling = false,
            }.ToString());
        runs.Open();
        using var create = runs.CreateCommand();
        create.CommandText = """
            CREATE TABLE projects (
                project_id TEXT PRIMARY KEY,
                organization_id TEXT NULL
            );
            INSERT INTO projects (project_id, organization_id)
            VALUES ($project, $organization);
            """;
        create.Parameters.AddWithValue("$project", projectId);
        create.Parameters.AddWithValue("$organization", organizationId);
        create.ExecuteNonQuery();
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

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Root = Path.Combine(
                Path.GetTempPath(),
                $"storyforge-organization-{Guid.NewGuid():N}");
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
