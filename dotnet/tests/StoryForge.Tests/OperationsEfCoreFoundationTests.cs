using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using StoryForge.App.Web.Settings;
using StoryForge.Data;
using StoryForge.Operations;
using StoryForge.Operations.Data;

namespace StoryForge.Tests;

[Collection("EfCorePersistenceSequential")]
public sealed class OperationsEfCoreFoundationTests
{
    private static readonly DateTimeOffset Now =
        new(2026, 12, 28, 12, 0, 0, TimeSpan.Zero);

    private static string OperationsPath(SqliteTestDatabase database) =>
        Path.Combine(database.DataDirectory, OperationsModuleDatabase.DatabaseFileName);

    private static long Scalar(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    [Fact]
    public void Module_assembly_is_ef_free_and_data_assembly_has_only_the_module_context()
    {
        var moduleAssembly = typeof(IOperationsStore).Assembly;
        var references = moduleAssembly.GetReferencedAssemblies().Select(item => item.Name).ToArray();
        Assert.DoesNotContain("Microsoft.EntityFrameworkCore", references);
        Assert.DoesNotContain("Microsoft.EntityFrameworkCore.Sqlite", references);
        Assert.DoesNotContain("StoryForge.Data", references);
        Assert.DoesNotContain("StoryForge.Operations.Data", references);
        Assert.DoesNotContain(
            moduleAssembly.GetTypes(),
            type => typeof(DbContext).IsAssignableFrom(type));

        var dataAssembly = typeof(OperationsDbContext).Assembly;
        Assert.DoesNotContain(
            dataAssembly.GetTypes(),
            type => typeof(DbContext).IsAssignableFrom(type) && type != typeof(OperationsDbContext));
        Assert.Equal("StoryForge.Operations.Data", typeof(OperationsDbContext).Namespace);
        var descriptor = OperationsModuleDatabase.CreateDescriptor();
        Assert.Equal("operations", descriptor.ModuleName);
        Assert.Equal("operations.db", descriptor.FileName);
        Assert.Equal(15, descriptor.LegacySchemaVersion);
        Assert.Equal(OperationsModuleDatabase.LatestMigrationId,
            descriptor.ResolveLegacyBaselineMigrationId(15));
    }

    [Fact]
    public async Task Fresh_migration_creates_all_tables_indexes_triggers_and_ledger()
    {
        using var database = new SqliteTestDatabase("storyforge-operations-ef");
        var descriptor = OperationsModuleDatabase.CreateDescriptor();
        var results = await database.MigrateAsync(descriptor);
        Assert.Equal(StoryForgeMigrationResultKind.Fresh, results[0].Kind);
        Assert.Null(results[0].BackupPath);

        var path = OperationsPath(database);
        using var connection = new StoryForgeSqliteConnectionFactory().Open(path);
        Assert.Equal(50L, Scalar(connection,
            "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' "
            + "AND name NOT LIKE 'sqlite_%' AND name <> '__EFMigrationsHistory';"));
        Assert.Equal(49L, Scalar(connection,
            "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' "
            + "AND name NOT LIKE 'sqlite_%' AND name <> '__EFMigrationsHistory' "
            + "AND name <> 'schema_migrations';"));
        Assert.Equal(81L, Scalar(connection,
            "SELECT COUNT(*) FROM sqlite_master WHERE type = 'index' "
            + "AND name NOT LIKE 'sqlite_%';"));
        Assert.Equal(7L, Scalar(connection,
            "SELECT COUNT(*) FROM sqlite_master WHERE type = 'trigger';"));
        Assert.Equal(15L, Scalar(connection, "SELECT COUNT(*) FROM schema_migrations;"));
        Assert.Equal(15L, Scalar(connection, "SELECT COUNT(*) FROM \"__EFMigrationsHistory\";"));
        Assert.Equal(1L, Scalar(connection,
            "SELECT COUNT(*) FROM \"__EFMigrationsHistory\" WHERE \"MigrationId\" = '"
            + OperationsModuleDatabase.LatestMigrationId + "';"));
        Assert.Equal(15L, Scalar(connection,
            "SELECT COUNT(*) FROM schema_migrations WHERE version BETWEEN 1 AND 15 "
            + "AND applied_at IS NOT NULL AND length(applied_at) > 0;"));

        var reopened = new OperationsStore(path);
        Assert.Equal(15, reopened.SchemaVersion);
        var migrations = reopened.AppliedMigrations();
        Assert.Equal(OperationsModuleDatabase.SupportedLegacyVersionNames.ToArray(),
            migrations.Select(item => item.Name).ToArray());

        using var context = OperationsModuleDatabase.CreateDbContext(path);
        Assert.Equal(50, context.Model.GetEntityTypes().Count());
        Assert.Equal(15, await context.Migrations.CountAsync());
        Assert.Equal(OperationsModuleDatabase.SupportedLegacyVersionNames.ToArray(),
            await context.Migrations.OrderBy(item => item.Version)
                .Select(item => item.Name)
                .ToArrayAsync());

        var rerun = await database.MigrateAsync(descriptor);
        Assert.Equal(StoryForgeMigrationResultKind.Current, rerun[0].Kind);
    }

    [Fact]
    public async Task Fresh_ef_schema_passes_reviewed_v15_schema_validation()
    {
        using var database = new SqliteTestDatabase("storyforge-operations-parity");
        var descriptor = OperationsModuleDatabase.CreateDescriptor();
        await database.MigrateAsync(descriptor);
        var efPath = OperationsPath(database);

        using var efConnection = new StoryForgeSqliteConnectionFactory().Open(efPath);
        var validation = await OperationsModuleDatabase.ValidateCurrentSchemaAsync(
            efConnection, CancellationToken.None);
        Assert.True(validation.Valid, validation.Reason);
        var efObjects = ReadObjects(efConnection);
        Assert.Equal(50, efObjects.Count(item => item.Type == "table"));
        Assert.Equal(81, efObjects.Count(item => item.Type == "index"));
        Assert.Equal(7, efObjects.Count(item => item.Type == "trigger"));
        Assert.Equal(138, efObjects.Count);
    }

    [Fact]
    public async Task Tampered_check_primary_key_and_trigger_schemas_fail_closed()
    {
        var descriptor = OperationsModuleDatabase.CreateDescriptor();
        var tampers = new (string Name, string Sql)[]
        {
            ("check", """
                PRAGMA writable_schema = ON;
                UPDATE sqlite_master
                SET sql = replace(sql, 'CHECK (attempts >= 0)', 'CHECK (attempts >= -1)')
                WHERE type = 'table' AND name = 'operations_outbox';
                PRAGMA schema_version = 2;
                PRAGMA writable_schema = OFF;
                """),
            ("pk", """
                PRAGMA writable_schema = ON;
                UPDATE sqlite_master
                SET sql = replace(sql,
                    'PRIMARY KEY (organization_id, outbox_id)',
                    'PRIMARY KEY (organization_id, outbox_id, status)')
                WHERE type = 'table' AND name = 'operations_outbox';
                PRAGMA schema_version = 2;
                PRAGMA writable_schema = OFF;
                """),
            ("trigger", """
                DROP TRIGGER business_events_immutable;
                CREATE TRIGGER business_events_immutable
                BEFORE UPDATE ON business_events
                BEGIN
                    SELECT 1;
                END;
                """),
        };

        foreach (var (name, sql) in tampers)
        {
            using var database = new SqliteTestDatabase($"storyforge-operations-tamper-{name}");
            await database.MigrateAsync(descriptor);
            var path = OperationsPath(database);
            using (var connection = new StoryForgeSqliteConnectionFactory().Open(path))
            using (var command = connection.CreateCommand())
            {
                command.CommandText = sql;
                command.ExecuteNonQuery();
            }

            SqliteConnection.ClearAllPools();
            using (var connection = new StoryForgeSqliteConnectionFactory().Open(path))
            {
                var validation = await OperationsModuleDatabase.ValidateCurrentSchemaAsync(
                    connection, CancellationToken.None);
                Assert.False(validation.Valid, $"Tampered {name} schema validated.");
                Assert.Contains("reviewed", validation.Reason, StringComparison.OrdinalIgnoreCase);
            }

            var error = await Assert.ThrowsAsync<StoryForgeMigrationException>(() =>
                database.MigrateAsync(descriptor));
            Assert.Equal("migration_schema_invalid", error.Code);
        }
    }

    [Fact]
    public async Task Legacy_v15_baseline_adopts_without_data_loss_and_newer_history_fails_closed()
    {
        using var database = new SqliteTestDatabase("storyforge-operations-baseline");
        var descriptor = OperationsModuleDatabase.CreateDescriptor();
        var path = OperationsPath(database);
        await database.MigrateAsync(descriptor);
        var legacy = new OperationsStore(path);
        legacy.SaveIdempotency(new OperationsIdempotencyRecord(
            "org_alpha",
            "idem_1",
            "fingerprint_1",
            201,
            "application/json",
            null,
            "{\"ok\":true}",
            "resource_1",
            Now));
        DropEfHistory(path);

        var baseline = await database.MigrateAsync(descriptor);
        Assert.Equal(StoryForgeMigrationResultKind.Baseline, baseline[0].Kind);
        Assert.Null(baseline[0].BackupPath);

        var reopened = new OperationsStore(path);
        Assert.True(reopened.TryGetIdempotency("org_alpha", "idem_1", out var record));
        Assert.Equal("fingerprint_1", record.RequestFingerprint);
        Assert.Equal(201, record.ResponseStatus);
        Assert.Equal("resource_1", record.ResourceId);
        Assert.Equal(15, reopened.AppliedMigrations().Count);

        using (var connection = new StoryForgeSqliteConnectionFactory().Open(path))
        using (var command = connection.CreateCommand())
        {
            command.CommandText =
                "INSERT INTO \"__EFMigrationsHistory\" (\"MigrationId\", \"ProductVersion\") "
                + "VALUES ('20990101000000_Future', '99.0.0');";
            command.ExecuteNonQuery();
        }

        var error = await Assert.ThrowsAsync<StoryForgeMigrationException>(() =>
            database.MigrateAsync(descriptor));
        Assert.Equal("migration_history_unknown", error.Code);
    }

    [Fact]
    public async Task Unknown_legacy_ledger_and_missing_schema_objects_fail_closed()
    {
        using var database = new SqliteTestDatabase("storyforge-operations-ledger");
        var descriptor = OperationsModuleDatabase.CreateDescriptor();
        var path = OperationsPath(database);
        await database.MigrateAsync(descriptor);
        DropEfHistory(path);
        using (var connection = new StoryForgeSqliteConnectionFactory().Open(path))
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "UPDATE schema_migrations SET name = 'tampered' WHERE version = 15;";
            command.ExecuteNonQuery();
        }

        var error = await Assert.ThrowsAsync<StoryForgeMigrationException>(() =>
            database.MigrateAsync(descriptor));
        Assert.Equal("migration_legacy_invalid", error.Code);

        using var fresh = new SqliteTestDatabase("storyforge-operations-missing-trigger");
        await fresh.MigrateAsync(descriptor);
        var freshPath = OperationsPath(fresh);
        using (var connection = new StoryForgeSqliteConnectionFactory().Open(freshPath))
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "DROP TRIGGER work_item_decisions_recorded_immutable;";
            command.ExecuteNonQuery();
        }

        var invalid = await Assert.ThrowsAsync<StoryForgeMigrationException>(() =>
            fresh.MigrateAsync(descriptor));
        Assert.Equal("migration_schema_invalid", invalid.Code);

        using var restoredDir = new TempDirectory("storyforge-operations-restore");
        var restore = await StoryForgeDatabaseMaintenance.ValidateRestoreAsync(
            descriptor, restoredDir.Path,
            CancellationToken.None);
        Assert.True(restore.CreatedEmpty);
        using var restoredConnection = new StoryForgeSqliteConnectionFactory().Open(
            Path.Combine(restoredDir.Path, "operations.db"));
        Assert.Equal(50L, Scalar(restoredConnection,
            "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' "
            + "AND name NOT LIKE 'sqlite_%' AND name <> '__EFMigrationsHistory';"));

        using var corruptDir = new TempDirectory("storyforge-operations-corrupt");
        await File.WriteAllBytesAsync(
            Path.Combine(corruptDir.Path, "operations.db"),
            "not a sqlite database"u8.ToArray());
        var corrupt = await Assert.ThrowsAsync<StoryForgeMigrationException>(() =>
            StoryForgeDatabaseMaintenance.ValidateRestoreAsync(
                descriptor, corruptDir.Path, CancellationToken.None));
        Assert.Equal("restore_integrity_failed", corrupt.Code);
    }

    [Fact]
    public async Task Failing_backup_service_does_not_change_legacy_v15_baseline_adoption()
    {
        using var database = new SqliteTestDatabase("storyforge-operations-backup");
        var descriptor = OperationsModuleDatabase.CreateDescriptor();
        var path = OperationsPath(database);
        await database.MigrateAsync(descriptor);
        var legacy = new OperationsStore(path);
        legacy.SaveIdempotency(new OperationsIdempotencyRecord(
            "org_alpha",
            "idem_backup",
            "fingerprint_backup",
            200,
            null,
            null,
            null,
            null,
            Now));
        DropEfHistory(path);

        var coordinator = database.CreateCoordinator(options: new StoryForgeMigrationCoordinatorOptions
        {
            Backup = new FailingMigrationBackup(),
        });
        var results = await coordinator.MigrateAsync([descriptor], CancellationToken.None);
        Assert.Equal(StoryForgeMigrationResultKind.Baseline, results[0].Kind);
        Assert.Null(results[0].BackupPath);
        Assert.True(new OperationsStore(path).TryGetIdempotency(
            "org_alpha", "idem_backup", out _));

        using var context = OperationsModuleDatabase.CreateDbContext(path);
        context.UseScope(DataScope.ForOrganization("org_alpha"));
        Assert.Equal("idem_backup",
            (await context.OperationsIdempotencyKeys.SingleAsync()).IdempotencyKey);
    }

    [Fact]
    public async Task Full_backup_restore_validates_operations_and_old_archive_gets_empty_current_schema()
    {
        using var temp = new TempDirectory("storyforge-operations-backup-restore");
        var passphraseFile = await WritePassphraseFileAsync(
            temp.Path, "operations-backup-test-passphrase-2026");
        var policy = new BackupPolicy { PassphraseFile = passphraseFile };

        var data = Path.Combine(temp.Path, "data");
        Directory.CreateDirectory(data);
        CreateMinimalAppDb(data);
        var operationsPath = Path.Combine(data, "operations.db");
        IOperationsStore operations = new OperationsStore(operationsPath);
        operations.SaveIdempotency(new OperationsIdempotencyRecord(
            "org_local", "idem_restore", "fingerprint", 201, "application/json",
            null, "{}", "resource_1", Now));

        var service = new FullInstanceBackupService(data, policy);
        var backup = await service.CreateAsync();
        var archive = Path.Combine(
            service.DestinationDirectory,
            backup.BackupId + FullInstanceBackupService.ArchiveExtension);
        var restored = Path.Combine(temp.Path, "restored");
        FullInstanceBackupService.Restore(archive, restored, passphraseFile, policy);
        IOperationsStore restoredStore = new OperationsStore(
            Path.Combine(restored, OperationsModuleDatabase.DatabaseFileName));
        Assert.True(restoredStore.TryGetIdempotency(
            "org_local", "idem_restore", out var restoredRecord));
        Assert.Equal("fingerprint", restoredRecord.RequestFingerprint);

        var oldData = Path.Combine(temp.Path, "old-data");
        Directory.CreateDirectory(oldData);
        CreateMinimalAppDb(oldData);
        var oldService = new FullInstanceBackupService(oldData, policy);
        var oldBackup = await oldService.CreateAsync();
        var oldArchive = Path.Combine(
            oldService.DestinationDirectory,
            oldBackup.BackupId + FullInstanceBackupService.ArchiveExtension);
        var oldRestored = Path.Combine(temp.Path, "old-restored");
        FullInstanceBackupService.Restore(oldArchive, oldRestored, passphraseFile, policy);
        var emptyPath = Path.Combine(oldRestored, OperationsModuleDatabase.DatabaseFileName);
        Assert.True(File.Exists(emptyPath));
        using (var connection = new StoryForgeSqliteConnectionFactory().Open(emptyPath))
        {
            Assert.Equal(50L, Scalar(connection,
                "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' "
                + "AND name NOT LIKE 'sqlite_%' AND name <> '__EFMigrationsHistory';"));
            Assert.Equal(15L, Scalar(connection,
                "SELECT COUNT(*) FROM \"__EFMigrationsHistory\";"));
        }

        IOperationsStore emptyStore = new OperationsStore(emptyPath);
        Assert.Empty(emptyStore.ListOperations("org_local"));
        Assert.Equal(15, emptyStore.AppliedMigrations().Count);
    }

    [Fact]
    public async Task Full_backup_restore_rejects_operations_rows_for_missing_organizations()
    {
        using var temp = new TempDirectory("storyforge-operations-backup-orphan");
        var passphraseFile = await WritePassphraseFileAsync(
            temp.Path, "operations-orphan-test-passphrase-2026");
        var policy = new BackupPolicy { PassphraseFile = passphraseFile };

        var data = Path.Combine(temp.Path, "data");
        Directory.CreateDirectory(data);
        CreateMinimalAppDb(data);
        IOperationsStore operations = new OperationsStore(Path.Combine(data, "operations.db"));
        operations.SaveIdempotency(new OperationsIdempotencyRecord(
            "org_missing", "idem_orphan", "fingerprint", 201, "application/json",
            null, "{}", "resource_orphan", Now));

        var service = new FullInstanceBackupService(data, policy);
        var backup = await service.CreateAsync();
        var archive = Path.Combine(
            service.DestinationDirectory,
            backup.BackupId + FullInstanceBackupService.ArchiveExtension);
        var restored = Path.Combine(temp.Path, "restored");
        var error = Assert.Throws<InvalidDataException>(() =>
            FullInstanceBackupService.Restore(archive, restored, passphraseFile, policy));
        Assert.Contains("organization is missing", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.False(Directory.Exists(restored));
    }

    private static async Task<string> WritePassphraseFileAsync(string root, string passphrase)
    {
        var path = Path.Combine(root, "passphrase.txt");
        await File.WriteAllTextAsync(path, passphrase);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }

        return path;
    }

    private static void CreateMinimalAppDb(string data)
    {
        using var connection = new SqliteConnection(
            $"Data Source={Path.Combine(data, "app.db")}");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE organizations (
                organization_id TEXT PRIMARY KEY,
                name TEXT NOT NULL,
                description TEXT NULL,
                owner_user_id TEXT NOT NULL,
                status TEXT NOT NULL,
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL
            );
            INSERT INTO organizations
                (organization_id, name, description, owner_user_id, status, created_at, updated_at)
            VALUES
                ('org_local', 'Local', NULL, 'user_local', 'active', '2026-12-27T00:00:00Z', '2026-12-27T00:00:00Z');
            """;
        command.ExecuteNonQuery();
    }

    private static void DropEfHistory(string path)
    {
        using var connection = new StoryForgeSqliteConnectionFactory().Open(path);
        using var command = connection.CreateCommand();
        command.CommandText = "DROP TABLE \"__EFMigrationsHistory\";";
        command.ExecuteNonQuery();
    }

    private static List<(string Type, string Name, string Sql)> ReadObjects(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT type, name, sql FROM sqlite_master "
            + "WHERE type IN ('table', 'index', 'trigger') "
            + "AND name NOT LIKE 'sqlite_%' AND name <> '__EFMigrationsHistory' "
            + "ORDER BY type, name;";
        using var reader = command.ExecuteReader();
        var result = new List<(string, string, string)>();
        while (reader.Read())
        {
            result.Add((reader.GetString(0), reader.GetString(1), Normalize(reader.GetString(2))));
        }

        return result;
    }

    private static string Normalize(string sql) =>
        Regex.Replace(sql, @"\s+", " ").Trim();
}
