using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using CronusFlow.App.Web.Settings;
using CronusFlow.Data;
using CronusFlow.Operations;
using CronusFlow.Operations.Data;

namespace CronusFlow.Tests;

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
        Assert.DoesNotContain("CronusFlow.Data", references);
        Assert.DoesNotContain("CronusFlow.Operations.Data", references);
        Assert.DoesNotContain(
            moduleAssembly.GetTypes(),
            type => typeof(DbContext).IsAssignableFrom(type));

        var dataAssembly = typeof(OperationsDbContext).Assembly;
        Assert.DoesNotContain(
            dataAssembly.GetTypes(),
            type => typeof(DbContext).IsAssignableFrom(type) && type != typeof(OperationsDbContext));
        Assert.Equal("CronusFlow.Operations.Data", typeof(OperationsDbContext).Namespace);
        var descriptor = OperationsModuleDatabase.CreateDescriptor();
        Assert.Equal("operations", descriptor.ModuleName);
        Assert.Equal("operations.db", descriptor.FileName);
        Assert.Equal(1, descriptor.SchemaVersion);
    }

    [Fact]
    public async Task Fresh_initialization_creates_all_tables_indexes_triggers_and_version()
    {
        using var database = new SqliteTestDatabase("cronusflow-operations-ef");
        var descriptor = OperationsModuleDatabase.CreateDescriptor();
        var results = await database.InitializeAsync(descriptor);
        Assert.Equal(CronusFlowSchemaInitializationKind.Created, results[0].Kind);

        var path = OperationsPath(database);
        using var connection = new CronusFlowSqliteConnectionFactory().Open(path);
        Assert.Equal(50L, Scalar(connection,
            "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' "
            + "AND name NOT LIKE 'sqlite_%' AND name <> '__EFMigrationsHistory';"));
        Assert.Equal(50L, Scalar(connection,
            "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' "
            + "AND name NOT LIKE 'sqlite_%';"));
        Assert.Equal(82L, Scalar(connection,
            "SELECT COUNT(*) FROM sqlite_master WHERE type = 'index' "
            + "AND name NOT LIKE 'sqlite_%';"));
        Assert.Equal(7L, Scalar(connection,
            "SELECT COUNT(*) FROM sqlite_master WHERE type = 'trigger';"));
        Assert.Equal(1L, Scalar(connection,
            "SELECT COUNT(*) FROM storyforge_schema WHERE module_name = 'operations' "
            + "AND schema_version = 1 AND provider = 'sqlite';"));
        Assert.Equal(0L, Scalar(connection,
            "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' "
            + "AND name IN ('schema_migrations', '__EFMigrationsHistory');"));

        var reopened = new OperationsStore(path);
        Assert.Equal(1, reopened.SchemaVersion);
        using var context = OperationsModuleDatabase.CreateDbContext(path);
        Assert.Equal(50, context.Model.GetEntityTypes().Count());

        var rerun = await database.InitializeAsync(descriptor);
        Assert.Equal(CronusFlowSchemaInitializationKind.Current, rerun[0].Kind);
    }

    [Fact]
    public async Task Fresh_ef_schema_passes_reviewed_v15_schema_validation()
    {
        using var database = new SqliteTestDatabase("cronusflow-operations-parity");
        var descriptor = OperationsModuleDatabase.CreateDescriptor();
        await database.InitializeAsync(descriptor);
        var efPath = OperationsPath(database);

        using var efConnection = new CronusFlowSqliteConnectionFactory().Open(efPath);
        var validation = await OperationsModuleDatabase.ValidateCurrentSchemaAsync(
            efConnection, CancellationToken.None);
        Assert.True(validation.Valid, validation.Reason);
        var efObjects = ReadObjects(efConnection);
        Assert.Equal(50, efObjects.Count(item => item.Type == "table"));
        Assert.Equal(82, efObjects.Count(item => item.Type == "index"));
        Assert.Equal(7, efObjects.Count(item => item.Type == "trigger"));
        Assert.Equal(139, efObjects.Count);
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
                SET sql = replace(
                    replace(sql,
                        'PRIMARY KEY (organization_id, outbox_id)',
                        'PRIMARY KEY (organization_id, outbox_id, status)'),
                    'PRIMARY KEY ("organization_id", "outbox_id")',
                    'PRIMARY KEY ("organization_id", "outbox_id", "status")')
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
            using var database = new SqliteTestDatabase($"cronusflow-operations-tamper-{name}");
            await database.InitializeAsync(descriptor);
            var path = OperationsPath(database);
            using (var connection = new CronusFlowSqliteConnectionFactory().Open(path))
            using (var command = connection.CreateCommand())
            {
                command.CommandText = sql;
                command.ExecuteNonQuery();
            }

            SqliteConnection.ClearAllPools();
            using (var connection = new CronusFlowSqliteConnectionFactory().Open(path))
            {
                var validation = await OperationsModuleDatabase.ValidateCurrentSchemaAsync(
                    connection, CancellationToken.None);
                Assert.False(validation.Valid, $"Tampered {name} schema validated.");
                Assert.False(string.IsNullOrWhiteSpace(validation.Reason));
            }

            var error = await Assert.ThrowsAsync<CronusFlowSchemaException>(() =>
                database.InitializeAsync(descriptor));
            Assert.Equal("schema_invalid", error.Code);
        }
    }

    [Fact]
    public async Task Existing_database_reopens_idempotently_and_newer_version_fails_closed()
    {
        using var database = new SqliteTestDatabase("cronusflow-operations-baseline");
        var descriptor = OperationsModuleDatabase.CreateDescriptor();
        var path = OperationsPath(database);
        await database.InitializeAsync(descriptor);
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

        var rerun = await database.InitializeAsync(descriptor);
        Assert.Equal(CronusFlowSchemaInitializationKind.Current, rerun[0].Kind);

        var reopened = new OperationsStore(path);
        Assert.True(reopened.TryGetIdempotency("org_alpha", "idem_1", out var record));
        Assert.Equal("fingerprint_1", record.RequestFingerprint);
        Assert.Equal(201, record.ResponseStatus);
        Assert.Equal("resource_1", record.ResourceId);
        Assert.Equal(1, reopened.SchemaVersion);

        using (var connection = new CronusFlowSqliteConnectionFactory().Open(path))
        using (var command = connection.CreateCommand())
        {
            command.CommandText =
                "UPDATE storyforge_schema SET schema_version = 99 WHERE module_name = 'operations';";
            command.ExecuteNonQuery();
        }

        var error = await Assert.ThrowsAsync<CronusFlowSchemaException>(() =>
            database.InitializeAsync(descriptor));
        Assert.Equal("schema_version_newer", error.Code);
    }

    [Fact]
    public async Task Unknown_schema_record_and_missing_schema_objects_fail_closed()
    {
        using var database = new SqliteTestDatabase("cronusflow-operations-ledger");
        var descriptor = OperationsModuleDatabase.CreateDescriptor();
        var path = OperationsPath(database);
        await database.InitializeAsync(descriptor);
        using (var connection = new CronusFlowSqliteConnectionFactory().Open(path))
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "DELETE FROM storyforge_schema WHERE module_name = 'operations';";
            command.ExecuteNonQuery();
        }

        var error = await Assert.ThrowsAsync<CronusFlowSchemaException>(() =>
            database.InitializeAsync(descriptor));
        Assert.Equal("schema_unrecognized", error.Code);

        using var fresh = new SqliteTestDatabase("cronusflow-operations-missing-trigger");
        await fresh.InitializeAsync(descriptor);
        var freshPath = OperationsPath(fresh);
        using (var connection = new CronusFlowSqliteConnectionFactory().Open(freshPath))
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "DROP TRIGGER work_item_decisions_recorded_immutable;";
            command.ExecuteNonQuery();
        }

        var invalid = await Assert.ThrowsAsync<CronusFlowSchemaException>(() =>
            fresh.InitializeAsync(descriptor));
        Assert.Equal("schema_invalid", invalid.Code);

        using var restoredDir = new TempDirectory("cronusflow-operations-restore");
        var restore = await CronusFlowDatabaseMaintenance.ValidateRestoreAsync(
            descriptor, restoredDir.Path,
            CancellationToken.None);
        Assert.True(restore.CreatedEmpty);
        using var restoredConnection = new CronusFlowSqliteConnectionFactory().Open(
            Path.Combine(restoredDir.Path, "operations.db"));
        Assert.Equal(50L, Scalar(restoredConnection,
            "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' "
            + "AND name NOT LIKE 'sqlite_%';"));

        using var corruptDir = new TempDirectory("cronusflow-operations-corrupt");
        await File.WriteAllBytesAsync(
            Path.Combine(corruptDir.Path, "operations.db"),
            "not a sqlite database"u8.ToArray());
        var corrupt = await Assert.ThrowsAsync<CronusFlowSchemaException>(() =>
            CronusFlowDatabaseMaintenance.ValidateRestoreAsync(
                descriptor, corruptDir.Path, CancellationToken.None));
        Assert.Equal("restore_integrity_failed", corrupt.Code);
    }

    [Fact]
    public async Task Existing_current_database_initializes_idempotently_and_keeps_idempotency_rows()
    {
        using var database = new SqliteTestDatabase("cronusflow-operations-backup");
        var descriptor = OperationsModuleDatabase.CreateDescriptor();
        var path = OperationsPath(database);
        await database.InitializeAsync(descriptor);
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

        var coordinator = database.CreateCoordinator();
        var results = await coordinator.InitializeAsync([descriptor], CancellationToken.None);
        Assert.Equal(CronusFlowSchemaInitializationKind.Current, results[0].Kind);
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
        using var temp = new TempDirectory("cronusflow-operations-backup-restore");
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
        using (var connection = new CronusFlowSqliteConnectionFactory().Open(emptyPath))
        {
            Assert.Equal(50L, Scalar(connection,
                "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' "
                + "AND name NOT LIKE 'sqlite_%' AND name <> '__EFMigrationsHistory';"));
            Assert.Equal(1L, Scalar(connection,
                "SELECT COUNT(*) FROM storyforge_schema WHERE module_name = 'operations' AND schema_version = 1;"));
        }

        IOperationsStore emptyStore = new OperationsStore(emptyPath);
        Assert.Empty(emptyStore.ListOperations("org_local"));
        Assert.Equal(1, emptyStore.SchemaVersion);
    }

    [Fact]
    public async Task Full_backup_restore_rejects_operations_rows_for_missing_organizations()
    {
        using var temp = new TempDirectory("cronusflow-operations-backup-orphan");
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
        using var connection = new CronusFlowSqliteConnectionFactory().Open(path);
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
