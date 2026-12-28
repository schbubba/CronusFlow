using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using StoryForge.Data;
using StoryForge.Databases;
using StoryForge.Databases.Data;

namespace StoryForge.Tests;

[Collection("EfCorePersistenceSequential")]
public sealed class DatabasesEfCoreTests
{
    private static readonly DateTimeOffset Now =
        new(2026, 12, 28, 12, 0, 0, TimeSpan.Zero);

    private static DatabaseConnectionRecord Connection(
        string organizationId,
        string connectionId,
        string name,
        DateTimeOffset? updatedAt = null) =>
        new(
            organizationId,
            connectionId,
            name,
            DatabaseEngines.Sqlite,
            DatabaseConnectionStatuses.Active,
            SqliteConfigJson(),
            null,
            1,
            null,
            Now,
            updatedAt ?? Now,
            null);

    private static DatabaseSavedQueryRecord Query(
        string organizationId,
        string connectionId,
        string queryId,
        string? projectId = null) =>
        new(
            organizationId,
            queryId,
            "Items",
            connectionId,
            DatabaseQueryStatuses.Draft,
            null,
            projectId,
            1,
            Now,
            Now,
            null);

    private static DatabaseQueryVersionDraft Draft() =>
        new(
            "SELECT id, name FROM items WHERE id = :id",
            "[{\"name\":\"id\",\"type\":\"integer\",\"required\":true}]",
            JsonSerializer.Serialize(new object[]
            {
                new { name = "id", label = "ID", type = "integer", sensitivity = "internal" },
                new { name = "name", label = "Name", type = "text", sensitivity = "internal" },
            }),
            "[\"reporting\",\"workflow\"]",
            100,
            1000,
            10);

    private static string SqliteConfigJson()
    {
        var json = JsonSerializer.Serialize(new
        {
            targetId = "target_local",
            file = "sample.db",
            allowedTables = new[] { "main.items", "main.other" },
        });
        using var document = JsonDocument.Parse(json);
        return DatabaseConnectionConfig.FromJson(document.RootElement, DatabaseEngines.Sqlite).CanonicalJson;
    }

    private static DatabasesDbContext Context(SqliteTestDatabase database)
    {
        var keep = Path.Combine(database.DataDirectory, "keep.db");
        _ = keep;
        var path = Path.Combine(database.DataDirectory, "databases.db");
        return DatabasesModuleDatabase.CreateDbContext(path);
    }

    [Fact]
    public void Module_contracts_and_async_repositories_do_not_leak_ef_types()
    {
        PersistenceTestSupport.AssertContractsDoNotLeakEfTypes(
            typeof(IDatabasesStore),
            typeof(IDatabasesConnectionRepository),
            typeof(IDatabasesSavedQueryRepository),
            typeof(IDatabasesIdempotencyRepository),
            typeof(IDatabasesAdministrationRepository),
            typeof(IDatabasesReadQueries),
            typeof(IDatabasesTransactionRunner));
        Assert.DoesNotContain(
            typeof(IDatabasesStore).Assembly.GetReferencedAssemblies(),
            reference => reference.Name is "Microsoft.EntityFrameworkCore"
                or "Microsoft.EntityFrameworkCore.Sqlite"
                or "StoryForge.Data"
                or "StoryForge.Databases.Data");
    }

    [Fact]
    public async Task Fresh_ef_migration_preserves_exact_schema_constraints_indexes_triggers_and_ledger()
    {
        using var database = new SqliteTestDatabase();
        var descriptor = DatabasesModuleDatabase.CreateDescriptor();
        var results = await database.MigrateAsync(descriptor);
        Assert.Equal(StoryForgeMigrationResultKind.Fresh, results[0].Kind);
        Assert.Null(results[0].BackupPath);

        var path = Path.Combine(database.DataDirectory, "databases.db");
        using var connection = new StoryForgeSqliteConnectionFactory().Open(path);
        Assert.Equal(4L, Count(connection, "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name IN ('database_connections','database_saved_queries','database_saved_query_versions','database_idempotency_keys');"));
        Assert.Equal(1L, Count(connection, "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'schema_migrations';"));
        Assert.Equal(1L, Count(connection, "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = '__EFMigrationsHistory';"));
        Assert.Equal(4L, Count(connection, "SELECT COUNT(*) FROM sqlite_master WHERE type = 'trigger' AND name IN ('database_saved_query_versions_published_immutable','database_saved_query_versions_archived_immutable','database_saved_query_versions_published_delete','database_saved_queries_published_retarget');"));
        Assert.Equal(8L, Count(connection, "SELECT COUNT(*) FROM sqlite_master WHERE type = 'index' AND name IN ('database_connections_org_name','database_connections_org_status','database_saved_queries_org_name','database_saved_queries_org_status','database_saved_queries_connection','database_saved_query_versions_query','database_saved_query_versions_connection','database_idempotency_keys_created');"));
        Assert.Contains("COLLATE NOCASE", Scalar(connection, "SELECT sql FROM sqlite_master WHERE type = 'index' AND name = 'database_connections_org_name';"));
        Assert.Contains("status <> 'deleted'", Scalar(connection, "SELECT sql FROM sqlite_master WHERE type = 'index' AND name = 'database_saved_queries_org_name';"));
        foreach (var table in new[]
                 {
                     "database_connections",
                     "database_saved_queries",
                     "database_saved_query_versions",
                     "database_idempotency_keys",
                 })
        {
            Assert.Contains("CHECK", Scalar(connection, $"SELECT sql FROM sqlite_master WHERE type = 'table' AND name = '{table}';"));
        }

        Assert.Equal("1", Scalar(connection, "SELECT version FROM schema_migrations WHERE version = 1;"));
        Assert.Equal("databases_foundation", Scalar(connection, "SELECT name FROM schema_migrations WHERE version = 1;"));
        Assert.Equal(1L, Count(connection, $"SELECT COUNT(*) FROM \"__EFMigrationsHistory\" WHERE \"MigrationId\" = '{DatabasesModuleDatabase.InitialMigrationId}';"));
    }

    [Fact]
    public async Task Legacy_v1_database_is_baselined_without_rewriting_existing_rows()
    {
        using var database = new SqliteTestDatabase();
        await database.MigrateAsync(DatabasesModuleDatabase.CreateDescriptor());
        var path = Path.Combine(database.DataDirectory, "databases.db");
        using (var connection = new StoryForgeSqliteConnectionFactory().Open(path))
        {
            var config = SqliteConfigJson().Replace("'", "''");
            var sql = $"""
                DROP TABLE "__EFMigrationsHistory";
                INSERT INTO database_connections (
                    organization_id, connection_id, name, engine, status, config_json,
                    secret_reference, version, verified_at, created_at, updated_at, deleted_at)
                VALUES ('org_alpha', 'dbc_legacy', 'Legacy connection', 'sqlite', 'active',
                    '{config}', NULL, 1, NULL,
                    '2026-12-28T12:00:00.0000000+00:00',
                    '2026-12-28T12:00:00.0000000+00:00', NULL);
                """;
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            command.ExecuteNonQuery();
        }

        var results = await database.MigrateAsync(DatabasesModuleDatabase.CreateDescriptor());
        Assert.Equal(StoryForgeMigrationResultKind.Baseline, results[0].Kind);
        using (var connection = new StoryForgeSqliteConnectionFactory().Open(path))
        {
            Assert.Equal(1L, Count(connection, $"SELECT COUNT(*) FROM \"__EFMigrationsHistory\" WHERE \"MigrationId\" = '{DatabasesModuleDatabase.InitialMigrationId}';"));
            Assert.Equal(1L, Count(connection, "SELECT COUNT(*) FROM schema_migrations WHERE version = 1;"));
            Assert.Equal("Legacy connection", Scalar(connection, "SELECT name FROM database_connections WHERE connection_id = 'dbc_legacy';"));
        }

        var rerun = await database.MigrateAsync(DatabasesModuleDatabase.CreateDescriptor());
        Assert.Equal(StoryForgeMigrationResultKind.Current, rerun[0].Kind);
    }

    [Fact]
    public async Task Databases_newer_migration_history_fails_startup_and_restore_validation()
    {
        using var database = new SqliteTestDatabase();
        await database.MigrateAsync(DatabasesModuleDatabase.CreateDescriptor());
        var path = Path.Combine(database.DataDirectory, "databases.db");
        using (var connection = new StoryForgeSqliteConnectionFactory().Open(path))
        {
            using var command = connection.CreateCommand();
            command.CommandText =
                "INSERT INTO \"__EFMigrationsHistory\" (\"MigrationId\", \"ProductVersion\") "
                + "VALUES ('20990101000000_Future', '99.0.0');";
            command.ExecuteNonQuery();
        }

        var error = await Assert.ThrowsAsync<StoryForgeMigrationException>(() =>
            database.MigrateAsync(DatabasesModuleDatabase.CreateDescriptor()));
        Assert.Equal("migration_history_unknown", error.Code);
        using var restoreDir = new TempDirectory("storyforge-databases-restore");
        File.Copy(path, Path.Combine(restoreDir.Path, "databases.db"));
        var restoreError = await Assert.ThrowsAsync<StoryForgeMigrationException>(() =>
            StoryForgeDatabaseMaintenance.ValidateRestoreAsync(
                DatabasesModuleDatabase.CreateDescriptor(),
                restoreDir.Path,
                CancellationToken.None));
        Assert.Equal("migration_history_unknown", restoreError.Code);
    }

    [Fact]
    public async Task Restore_validation_creates_empty_current_database_and_validates_existing_and_legacy()
    {
        var descriptor = DatabasesModuleDatabase.CreateDescriptor();
        using var emptyDirectory = new TempDirectory("storyforge-databases-restore-empty");
        var empty = await StoryForgeDatabaseMaintenance.ValidateRestoreAsync(
            descriptor,
            emptyDirectory.Path,
            CancellationToken.None);
        Assert.True(empty.CreatedEmpty);
        var restoredPath = Path.Combine(emptyDirectory.Path, "databases.db");
        Assert.True(File.Exists(restoredPath));
        var store = new DatabasesStore(restoredPath);
        Assert.Empty(store.ListAllConnections());
        store.CreateConnection(Connection("org_alpha", "dbc_restored", "Restored"));
        Assert.Single(store.ListAllConnections());

        var current = await StoryForgeDatabaseMaintenance.ValidateRestoreAsync(
            descriptor,
            emptyDirectory.Path,
            CancellationToken.None);
        Assert.False(current.CreatedEmpty);
        Assert.Equal(StoryForgeMigrationResultKind.Current, current.Migration.Kind);
        Assert.Single(store.ListAllConnections());

        using (var connection = new StoryForgeSqliteConnectionFactory().Open(restoredPath))
        using (var drop = connection.CreateCommand())
        {
            drop.CommandText = "DROP TABLE \"__EFMigrationsHistory\";";
            drop.ExecuteNonQuery();
        }

        var legacy = await StoryForgeDatabaseMaintenance.ValidateRestoreAsync(
            descriptor,
            emptyDirectory.Path,
            CancellationToken.None);
        Assert.Equal(StoryForgeMigrationResultKind.Baseline, legacy.Migration.Kind);
        Assert.Single(store.ListAllConnections());
    }

    [Fact]
    public async Task Async_repository_writes_publish_archive_read_models_scoping_and_no_tracking_work()
    {
        using var fixture = PersistenceTestSupport.CreateDatabasesFixture();
        var path = Path.Combine(fixture.DataDirectory, "databases.db");
        var source = DatabasesModuleDatabase.CreateHostTrustedScopeSource();

        using (var context = DatabasesModuleDatabase.CreateDbContext(path))
        {
            var repo = new DatabasesRepository(context, source);
            IDatabasesConnectionRepository connectionRepo = repo;
            IDatabasesSavedQueryRepository savedQueryRepo = repo;
            await repo.CreateAsync(Connection("org_alpha", "dbc_b", "Beta", Now.AddMinutes(2)), CancellationToken.None);
            await repo.CreateAsync(Connection("org_alpha", "dbc_a", "Alpha", Now.AddMinutes(1)), CancellationToken.None);
            await repo.CreateAsync(Connection("org_beta", "dbc_other", "Other org", Now), CancellationToken.None);

            var reads = new DatabasesReadQueries(context);
            var page = await reads.ListConnectionsAsync(
                "org_alpha",
                new DatabaseConnectionListFilter(),
                new DatabasePageRequest(1, 1),
                CancellationToken.None);
            Assert.Single(page.Items);
            Assert.Equal("dbc_a", page.Items[0].ConnectionId);
            Assert.Equal(1, page.Offset);
            Assert.Equal(1, page.Limit);
            Assert.False(page.HasMore);

            var firstPage = await reads.ListConnectionsAsync(
                "org_alpha",
                new DatabaseConnectionListFilter(),
                new DatabasePageRequest(1, 0),
                CancellationToken.None);
            Assert.Equal("dbc_b", firstPage.Items[0].ConnectionId);
            Assert.True(firstPage.HasMore);

            var query = await repo.CreateWithDraftAsync(
                Query("org_alpha", "dbc_b", "dbq_items"),
                Draft(),
                Now,
                CancellationToken.None);
            Assert.Equal(DatabaseQueryStatuses.Draft, query.Status);
            var version = await repo.GetVersionAsync("org_alpha", "dbq_items", 1, CancellationToken.None);
            Assert.NotNull(version);
            Assert.Equal(DatabaseQueryVersionStatuses.Draft, version!.Status);

            var published = await repo.PublishVersionAsync(
                "org_alpha",
                "dbq_items",
                1,
                query.RowVersion,
                Now.AddSeconds(1),
                CancellationToken.None);
            Assert.Equal(DatabaseQueryVersionStatuses.Published, published!.Status);
            var activeQuery = await savedQueryRepo.GetAsync("org_alpha", "dbq_items", CancellationToken.None);
            Assert.Equal(DatabaseQueryStatuses.Active, activeQuery!.Status);
            Assert.Equal(1, activeQuery.PublishedVersion);

            var archived = await repo.ArchiveVersionAsync(
                "org_alpha",
                "dbq_items",
                1,
                2,
                Now.AddSeconds(2),
                CancellationToken.None);
            Assert.Equal(DatabaseQueryVersionStatuses.Archived, archived!.Status);

            context.ChangeTracker.Clear();
            var queryPage = await new DatabasesReadQueries(context).ListQueriesAsync(
                "org_alpha",
                new DatabaseSavedQueryListFilter(),
                new DatabasePageRequest(10, 0),
                CancellationToken.None);
            Assert.Single(queryPage.Items);
            Assert.Equal("dbq_items", queryPage.Items[0].QueryId);

            // Read models use AsNoTracking.
            Assert.Empty(context.ChangeTracker.Entries());

            // Cross-organization reads return no rows and writes fail closed.
            var otherOrg = await connectionRepo.ListAsync("org_beta", false, CancellationToken.None);
            Assert.Single(otherOrg);
            Assert.Equal("dbc_other", otherOrg[0].ConnectionId);
            context.UseScope(DataScope.ForOrganization("org_alpha"));
            context.Connections.Add(new DatabaseConnectionEntity
            {
                OrganizationId = "org_beta",
                ConnectionId = "dbc_bad",
                Name = "Bad",
                Engine = DatabaseEngines.Sqlite,
                Status = DatabaseConnectionStatuses.Active,
                ConfigJson = SqliteConfigJson(),
                Version = 1,
                CreatedAt = Now,
                UpdatedAt = Now,
            });
            await Assert.ThrowsAsync<DataScopeException>(() => context.SaveChangesAsync());
            context.ChangeTracker.Clear();
            var scoped = await context.Connections.AsNoTracking().ToListAsync();
            Assert.Equal(2, scoped.Count);
            Assert.All(scoped, item => Assert.Equal("org_alpha", item.OrganizationId));

            // Explicit trusted administration is required to see across organizations.
            var admin = new DatabasesRepository(context, source);
            var all = await admin.ListAllConnectionsAsync(CancellationToken.None);
            Assert.Equal(3, all.Count);
            Assert.Equal(2, all.Select(item => item.OrganizationId).Distinct().Count());
        }
    }

    [Fact]
    public async Task Repository_maps_concurrency_conflicts_and_honors_cancellation()
    {
        using var fixture = PersistenceTestSupport.CreateDatabasesFixture();
        var path = Path.Combine(fixture.DataDirectory, "databases.db");
        var source = DatabasesModuleDatabase.CreateHostTrustedScopeSource();
        using var context1 = DatabasesModuleDatabase.CreateDbContext(path);
        using var context2 = DatabasesModuleDatabase.CreateDbContext(path);
        var repo1 = new DatabasesRepository(context1, source);
        var repo2 = new DatabasesRepository(context2, source);
        await repo1.CreateAsync(Connection("org_alpha", "dbc_conflict", "Conflict"), CancellationToken.None);

        var precondition = await Assert.ThrowsAsync<DatabasePreconditionFailedException>(() =>
            repo1.UpdateAsync(
                "org_alpha",
                "dbc_conflict",
                new DatabaseConnectionUpdate(Name: "Changed"),
                expectedVersion: 99,
                Now.AddMinutes(1),
                CancellationToken.None));
        Assert.Equal(DatabaseErrorCodes.PreconditionFailed, precondition.Code);

        context2.UseScope(DataScope.ForOrganization("org_alpha"));
        _ = await context2.Connections.SingleAsync(
            item => item.ConnectionId == "dbc_conflict");
        await repo1.UpdateAsync(
            "org_alpha",
            "dbc_conflict",
            new DatabaseConnectionUpdate(Name: "First"),
            expectedVersion: 1,
            Now.AddMinutes(1),
            CancellationToken.None);
        await Assert.ThrowsAsync<DatabasePreconditionFailedException>(() =>
            repo2.UpdateAsync(
                "org_alpha",
                "dbc_conflict",
                new DatabaseConnectionUpdate(Name: "Stale"),
                expectedVersion: 1,
                Now.AddMinutes(2),
                CancellationToken.None));
        context2.ChangeTracker.Clear();

        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            repo1.GetAsync("org_alpha", "dbc_conflict", canceled.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new DatabasesReadQueries(context1).ListConnectionsAsync(
                "org_alpha",
                new DatabaseConnectionListFilter(),
                new DatabasePageRequest(10, 0),
                canceled.Token));
    }

    [Fact]
    public async Task Transaction_runner_commits_and_rolls_back_multi_aggregate_operations()
    {
        using var fixture = PersistenceTestSupport.CreateDatabasesFixture();
        var path = Path.Combine(fixture.DataDirectory, "databases.db");
        var source = DatabasesModuleDatabase.CreateHostTrustedScopeSource();

        using (var context = DatabasesModuleDatabase.CreateDbContext(path))
        {
            var repo = new DatabasesRepository(context, source);
            var runner = new DatabasesTransactionRunner(context);
            var committed = await runner.ExecuteAsync(async ct =>
            {
                await repo.CreateAsync(Connection("org_alpha", "dbc_tx1", "Tx 1"), ct);
                await repo.CreateAsync(Connection("org_alpha", "dbc_tx2", "Tx 2"), ct);
                return true;
            }, CancellationToken.None);
            Assert.True(committed);
        }

        using (var check = DatabasesModuleDatabase.CreateDbContext(path))
        {
            check.UseScope(DataScope.ForOrganization("org_alpha"));
            Assert.Equal(2, await check.Connections.CountAsync());
        }

        using (var context = DatabasesModuleDatabase.CreateDbContext(path))
        {
            var repo = new DatabasesRepository(context, source);
            var runner = new DatabasesTransactionRunner(context);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                runner.ExecuteAsync<bool>(async ct =>
                {
                    await repo.CreateAsync(Connection("org_alpha", "dbc_tx3", "Tx 3"), ct);
                    throw new InvalidOperationException("rollback");
                }, CancellationToken.None));
        }

        using (var check = DatabasesModuleDatabase.CreateDbContext(path))
        {
            check.UseScope(DataScope.ForOrganization("org_alpha"));
            Assert.Equal(2, await check.Connections.CountAsync());
            Assert.DoesNotContain(
                await check.Connections.Select(item => item.ConnectionId).ToListAsync(),
                id => id == "dbc_tx3");
        }
    }

    [Fact]
    public async Task Idempotency_repository_persists_and_purges_with_org_scope()
    {
        using var fixture = PersistenceTestSupport.CreateDatabasesFixture();
        var path = Path.Combine(fixture.DataDirectory, "databases.db");
        var source = DatabasesModuleDatabase.CreateHostTrustedScopeSource();
        using var context = DatabasesModuleDatabase.CreateDbContext(path);
        var repo = new DatabasesRepository(context, source);
        var record = new DatabaseIdempotencyRecord(
            "org_alpha",
            "key-1",
            new string('a', 64),
            201,
            "application/json; charset=utf-8",
            null,
            "{\"ok\":true}",
            "dbc_alpha",
            Now);
        await repo.SaveAsync(record, CancellationToken.None);
        var found = await repo.FindAsync("org_alpha", "key-1", CancellationToken.None);
        Assert.Equal("{\"ok\":true}", found!.ResponseBody);
        Assert.Null(await repo.FindAsync("org_beta", "key-1", CancellationToken.None));
        Assert.Equal(1, await repo.PurgeBeforeAsync(Now.AddHours(1), CancellationToken.None));
        Assert.Null(await repo.FindAsync("org_alpha", "key-1", CancellationToken.None));
    }

    [Fact]
    public async Task Diagnostics_never_include_sql_parameters_connection_strings_or_row_values()
    {
        using var fixture = PersistenceTestSupport.CreateDatabasesFixture();
        var path = Path.Combine(fixture.DataDirectory, "databases.db");
        using (var setup = DatabasesModuleDatabase.CreateDbContext(path))
        {
            var repo = new DatabasesRepository(setup);
            await repo.CreateAsync(Connection("org_alpha", "dbc_diag", "secret-row-value"), CancellationToken.None);
        }

        var collector = new StoryForgeDiagnosticsCollector();
        var builder = new DbContextOptionsBuilder<DatabasesDbContext>();
        StoryForgeDbContextOptions.Apply(
            builder,
            path,
            StoryForgeDataProvider.Sqlite,
            collector);
        using var context = new DatabasesDbContext(builder.Options);
        context.UseScope(DataScope.ForOrganization("org_alpha"));
        var rows = await StoryForgeQueryTags
            .Tag(context.Connections.AsNoTracking(), "databases.connections")
            .Where(item => item.Name == "secret-row-value")
            .ToListAsync();
        Assert.Single(rows);
        var events = collector.Snapshot();
        Assert.Contains(events, item => item.Operation == "databases.connections" && item.Outcome == "ok");
        var serialized = string.Join("|", events.Select(item => $"{item.Operation}:{item.ElapsedMs}:{item.Outcome}"));
        foreach (var forbidden in new[]
                 {
                     "secret-row-value",
                     "org_alpha",
                     "database_connections",
                     "SELECT",
                     "DataSource",
                     "dbc_diag",
                 })
        {
            Assert.DoesNotContain(forbidden, serialized, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task Current_schema_compatibility_and_restore_integrity_fail_closed()
    {
        using var database = new SqliteTestDatabase();
        var descriptor = DatabasesModuleDatabase.CreateDescriptor();
        await database.MigrateAsync(descriptor);
        var path = Path.Combine(database.DataDirectory, "databases.db");
        using (var connection = new StoryForgeSqliteConnectionFactory().Open(path))
        {
            using var drop = connection.CreateCommand();
            drop.CommandText = "DROP TRIGGER database_saved_query_versions_archived_immutable;";
            drop.ExecuteNonQuery();
        }

        var invalidSchema = await Assert.ThrowsAsync<StoryForgeMigrationException>(() =>
            database.MigrateAsync(descriptor));
        Assert.Equal("migration_schema_invalid", invalidSchema.Code);

        using var restoreDir = new TempDirectory("storyforge-databases-schema-restore");
        var restorePath = Path.Combine(restoreDir.Path, "databases.db");
        File.Copy(path, restorePath);
        var restoreSchemaError = await Assert.ThrowsAsync<StoryForgeMigrationException>(() =>
            StoryForgeDatabaseMaintenance.ValidateRestoreAsync(
                descriptor,
                restoreDir.Path,
                CancellationToken.None));
        Assert.Equal("migration_schema_invalid", restoreSchemaError.Code);

        using var corruptDir = new TempDirectory("storyforge-databases-corrupt-restore");
        await File.WriteAllBytesAsync(
            Path.Combine(corruptDir.Path, "databases.db"),
            "not a sqlite database"u8.ToArray());
        var corruptError = await Assert.ThrowsAsync<StoryForgeMigrationException>(() =>
            StoryForgeDatabaseMaintenance.ValidateRestoreAsync(
                descriptor,
                corruptDir.Path,
                CancellationToken.None));
        Assert.Equal("restore_integrity_failed", corruptError.Code);
    }

    [Fact]
    public async Task Legacy_validation_rejects_modified_trigger_or_constraint()
    {
        using var database = new SqliteTestDatabase();
        var descriptor = DatabasesModuleDatabase.CreateDescriptor();
        await database.MigrateAsync(descriptor);
        var path = Path.Combine(database.DataDirectory, "databases.db");
        using (var connection = new StoryForgeSqliteConnectionFactory().Open(path))
        {
            using var command = connection.CreateCommand();
            command.CommandText = """
                DROP TABLE "__EFMigrationsHistory";
                DROP TRIGGER database_saved_query_versions_archived_immutable;
                CREATE TRIGGER database_saved_query_versions_archived_immutable
                BEFORE UPDATE ON database_saved_query_versions
                WHEN OLD.status = 'archived'
                BEGIN
                    SELECT RAISE(ABORT, 'weakened');
                END;
                """;
            command.ExecuteNonQuery();
        }

        var error = await Assert.ThrowsAsync<StoryForgeMigrationException>(() =>
            database.MigrateAsync(descriptor));
        Assert.Equal("migration_legacy_invalid", error.Code);
        using var checkConnection = new StoryForgeSqliteConnectionFactory().Open(path);
        using var history = checkConnection.CreateCommand();
        history.CommandText =
            "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = '__EFMigrationsHistory';";
        Assert.Equal(0L, Convert.ToInt64(history.ExecuteScalar()));
    }

    private static string Scalar(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToString(command.ExecuteScalar()) ?? string.Empty;
    }

    private static long Count(SqliteConnection connection, string sql) =>
        Convert.ToInt64(Scalar(connection, sql));
}
