using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using StoryForge.Data;
using StoryForge.Databases;

namespace StoryForge.Tests;

internal sealed class TestScopedDbContext : StoryForgeModuleDbContext
{
    public TestScopedDbContext(DbContextOptions<TestScopedDbContext> options)
        : base(options)
    {
    }

    internal DbSet<TestScopedEntity> Entities => Set<TestScopedEntity>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<TestScopedEntity>(entity =>
        {
            entity.ToTable("test_scoped_entities");
            entity.HasKey(item => new { item.OrganizationId, item.Id });
            entity.Property(item => item.OrganizationId)
                .HasColumnName("organization_id")
                .IsRequired();
            entity.Property(item => item.Id)
                .HasColumnName("id")
                .ValueGeneratedNever();
            entity.Property(item => item.ProjectId).HasColumnName("project_id");
            entity.Property(item => item.Name).HasColumnName("name").IsRequired();
            entity.Property(item => item.Note).HasColumnName("note");
            entity.Property(item => item.Version)
                .HasColumnName("version")
                .IsConcurrencyToken()
                .ValueGeneratedNever();
            entity.Property(item => item.RowVersion)
                .HasColumnName("row_version")
                .IsConcurrencyToken()
                .ValueGeneratedNever();
            entity.Property(item => item.CreatedAt)
                .HasColumnName("created_at")
                .HasUtcTimestampConversion()
                .IsRequired();
            entity.Property(item => item.Payload)
                .HasColumnName("payload_json")
                .HasJsonConversion()
                .IsRequired();
        });
        StoryForgeQueryFilters.ApplyOrganizationScope<TestScopedEntity>(
            modelBuilder,
            this,
            entity => entity.OrganizationId,
            entity => entity.ProjectId);
        base.OnModelCreating(modelBuilder);
    }
}

internal sealed class TestScopedEntity : IOrganizationScopedEntity, IProjectScopedEntity
{
    public string OrganizationId { get; set; } = string.Empty;
    public int Id { get; set; }
    public string? ProjectId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Note { get; set; }
    public int Version { get; set; } = 1;
    public int RowVersion { get; set; } = 1;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public JsonDocument Payload { get; set; } = JsonDocument.Parse("{}");
}

internal static class TestDatabaseSchema
{
    internal const string InitialMigrationId = "20261228001000_TestInitial";
    internal const string NoteMigrationId = "20261228002000_TestAddNote";

    internal const string InitialSql = """
        CREATE TABLE IF NOT EXISTS schema_migrations (
            version INTEGER PRIMARY KEY,
            name TEXT NOT NULL,
            applied_at TEXT NOT NULL
        );
        CREATE TABLE IF NOT EXISTS test_scoped_entities (
            organization_id TEXT NOT NULL,
            id INTEGER NOT NULL,
            project_id TEXT NULL,
            name TEXT NOT NULL,
            version INTEGER NOT NULL,
            row_version INTEGER NOT NULL,
            created_at TEXT NOT NULL,
            payload_json TEXT NOT NULL,
            PRIMARY KEY (organization_id, id)
        );
        INSERT OR IGNORE INTO schema_migrations (version, name, applied_at)
        VALUES (1, 'test_initial', strftime('%Y-%m-%dT%H:%M:%fZ', 'now'));
        """;

    internal const string NoteSql = """
        ALTER TABLE test_scoped_entities ADD COLUMN note TEXT NULL;
        INSERT OR IGNORE INTO schema_migrations (version, name, applied_at)
        VALUES (2, 'test_add_note', strftime('%Y-%m-%dT%H:%M:%fZ', 'now'));
        """;

    internal static TestScopedDbContext CreateContext(string databasePath)
    {
        var builder = new DbContextOptionsBuilder<TestScopedDbContext>();
        StoryForgeDbContextOptions.Apply(builder, databasePath);
        return new TestScopedDbContext(builder.Options);
    }

    internal static StoryForgeModuleDatabaseDescriptor CreateDescriptor() =>
        new(
            "testscoped",
            "test-scoped.db",
            InitialMigrationId,
            1,
            CreateContext,
            ValidateLegacyAsync);

    internal static async Task<StoryForgeLegacyBaselineCheck> ValidateLegacyAsync(
        SqliteConnection connection,
        int expectedVersion,
        CancellationToken cancellationToken)
    {
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
        using var check = connection.CreateCommand();
        check.CommandText =
            "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'test_scoped_entities';";
        if (Convert.ToInt64(check.ExecuteScalar()) == 0)
        {
            return StoryForgeLegacyBaselineCheck.Fail("table missing");
        }

        using var versions = connection.CreateCommand();
        versions.CommandText = "SELECT version FROM schema_migrations ORDER BY version;";
        using var reader = versions.ExecuteReader();
        var found = new List<int>();
        while (reader.Read())
        {
            found.Add(reader.GetInt32(0));
        }

        return found.Count == 1 && found[0] == expectedVersion
            ? StoryForgeLegacyBaselineCheck.Pass(expectedVersion)
            : StoryForgeLegacyBaselineCheck.Fail("ledger mismatch");
    }
}

[DbContext(typeof(TestScopedDbContext))]
[Migration(TestDatabaseSchema.InitialMigrationId)]
internal sealed class TestInitialMigration : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql(TestDatabaseSchema.InitialSql);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException();

    protected override void BuildTargetModel(ModelBuilder modelBuilder)
    {
    }
}

[DbContext(typeof(TestScopedDbContext))]
[Migration(TestDatabaseSchema.NoteMigrationId)]
internal sealed class TestNoteMigration : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql(TestDatabaseSchema.NoteSql);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException();

    protected override void BuildTargetModel(ModelBuilder modelBuilder)
    {
    }
}

internal sealed class FailingMigrationBackup : IStoryForgeMigrationBackup
{
    public Task<string> BackupAsync(
        string databasePath,
        string dataDirectory,
        CancellationToken cancellationToken) =>
        throw new StoryForgeMigrationException("test backup failure", "backup_test_failed");
}

[Collection("EfCorePersistenceSequential")]
public sealed class StoryForgeDataFoundationTests
{
    [Fact]
    public void Provider_options_and_sqlite_connection_factory_enforce_host_owned_paths_and_pragmas()
    {
        using var temp = new TempDirectory();
        var db = Path.Combine(temp.Path, "foundation.db");
        var options = new StoryForgeDataOptions(StoryForgeDataProvider.Sqlite, temp.Path);
        Assert.Equal(temp.Path, options.DataDirectory);
        Assert.Equal(StoryForgeDataProvider.Sqlite, options.Provider);
        Assert.Throws<ArgumentException>(() =>
            new StoryForgeDataOptions(StoryForgeDataProvider.Sqlite, " "));
        Assert.Throws<NotSupportedException>(() =>
            new StoryForgeDataOptions((StoryForgeDataProvider)99, temp.Path));

        var factory = new StoryForgeSqliteConnectionFactory();
        var connectionString = factory.CreateConnectionString(db);
        Assert.Contains("Data Source=", connectionString, StringComparison.Ordinal);
        Assert.Contains("Pooling=False", connectionString, StringComparison.Ordinal);
        Assert.Throws<ArgumentException>(() => factory.CreateConnectionString(":memory:"));
        Assert.Throws<ArgumentException>(() => factory.CreateConnectionString("file:secret.db"));
        Assert.Throws<ArgumentException>(() => factory.CreateConnectionString(db + ";Password=x"));

        using (var connection = factory.Open(db))
        {
            Assert.Equal(1L, Convert.ToInt64(Scalar(connection, "PRAGMA foreign_keys;")));
            Assert.Equal(5000L, Convert.ToInt64(Scalar(connection, "PRAGMA busy_timeout;")));
            Assert.Equal("wal", Scalar(connection, "PRAGMA journal_mode;")!.ToString()!.ToLowerInvariant());
        }
    }

    [Fact]
    public async Task Conventions_map_timestamps_json_and_concurrency_tokens_without_sensitive_logging()
    {
        using var temp = new TempDirectory();
        var db = Path.Combine(temp.Path, "conventions.db");
        using var context = TestDatabaseSchema.CreateContext(db);
        await context.Database.EnsureCreatedAsync();

        var entityType = context.Model.FindEntityType(typeof(TestScopedEntity))!;
        Assert.True(entityType.FindProperty(nameof(TestScopedEntity.Version))!.IsConcurrencyToken);
        Assert.True(entityType.FindProperty(nameof(TestScopedEntity.RowVersion))!.IsConcurrencyToken);
        Assert.NotNull(entityType.FindProperty(nameof(TestScopedEntity.CreatedAt))!.GetValueConverter());
        Assert.NotNull(entityType.FindProperty(nameof(TestScopedEntity.Payload))!.GetValueConverter());

        var source = StoryForgeTrustedScopes.CreateHostSource("test-host", ["recovery"]);
        context.UseScope(source.CreateScope("recovery"));
        var instant = new DateTimeOffset(2026, 12, 28, 12, 30, 0, TimeSpan.FromHours(2));
        context.Entities.Add(new TestScopedEntity
        {
            OrganizationId = "org_alpha",
            Id = 1,
            Name = "row",
            CreatedAt = instant,
            Payload = JsonDocument.Parse("{\"secret\":\"value-not-in-logs\"}"),
        });
        await context.SaveChangesAsync();

        using var read = TestDatabaseSchema.CreateContext(db);
        read.UseScope(DataScope.ForOrganization("org_alpha"));
        var stored = await read.Entities.AsNoTracking().SingleAsync();
        Assert.Equal(instant.ToUniversalTime(), stored.CreatedAt);
        Assert.Equal("value-not-in-logs", stored.Payload.RootElement.GetProperty("secret").GetString());

        using var connection = new StoryForgeSqliteConnectionFactory().Open(db);
        using var raw = connection.CreateCommand();
        raw.CommandText = "SELECT created_at FROM test_scoped_entities WHERE id = 1;";
        var timestamp = Convert.ToString(raw.ExecuteScalar());
        Assert.Equal("2026-12-28T10:30:00.0000000+00:00", timestamp);
    }

    [Fact]
    public async Task Diagnostics_keep_only_allowlisted_operation_metadata_and_redact_sensitive_values()
    {
        using var temp = new TempDirectory();
        var db = Path.Combine(temp.Path, "diagnostics.db");
        using (var setup = TestDatabaseSchema.CreateContext(db))
        {
            await setup.Database.EnsureCreatedAsync();
            var source = StoryForgeTrustedScopes.CreateHostSource("test-host", ["recovery"]);
            setup.UseScope(source.CreateScope("recovery"));
            setup.Entities.Add(new TestScopedEntity
            {
                OrganizationId = "org_alpha",
                Id = 1,
                Name = "sensitive-row-value",
                CreatedAt = DateTimeOffset.UtcNow,
            });
            await setup.SaveChangesAsync();
        }

        var collector = new StoryForgeDiagnosticsCollector();
        var builder = new DbContextOptionsBuilder<TestScopedDbContext>();
        StoryForgeDbContextOptions.Apply(
            builder,
            db,
            StoryForgeDataProvider.Sqlite,
            collector);
        using var context = new TestScopedDbContext(builder.Options);
        context.UseScope(DataScope.ForOrganization("org_alpha"));
        var rows = await StoryForgeQueryTags
            .Tag(context.Entities.AsNoTracking(), "test.read")
            .Where(item => item.Name == "sensitive-row-value")
            .ToListAsync();
        Assert.Single(rows);

        var events = collector.Snapshot();
        Assert.NotEmpty(events);
        Assert.Contains(events, item => item.Operation == "test.read" && item.Outcome == "ok");
        var serialized = string.Join("|", events.Select(item => $"{item.Operation}:{item.ElapsedMs}:{item.Outcome}"));
        foreach (var forbidden in new[]
                 {
                     "sensitive-row-value",
                     "org_alpha",
                     db,
                     "test_scoped_entities",
                     "SELECT",
                     "Parameter",
                     "DataSource",
                 })
        {
            Assert.DoesNotContain(forbidden, serialized, StringComparison.OrdinalIgnoreCase);
        }

        Assert.Throws<ArgumentException>(() =>
            StoryForgeQueryTags.Tag(context.Entities.AsNoTracking(), "Bad Operation; DROP"));
    }

    private static object? Scalar(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }
}

[Collection("EfCorePersistenceSequential")]
public sealed class StoryForgeDataScopeTests
{
    private static SqliteTestDatabase CreateDatabase(out TestScopedDbContext context)
    {
        var database = new SqliteTestDatabase();
        var path = Path.Combine(database.DataDirectory, "scope.db");
        var builder = new DbContextOptionsBuilder<TestScopedDbContext>();
        StoryForgeDbContextOptions.Apply(builder, path);
        context = new TestScopedDbContext(builder.Options);
        context.Database.EnsureCreated();
        return database;
    }

    private static TestScopedEntity Entity(
        string organizationId,
        int id,
        string? projectId = null,
        string? name = null) =>
        new()
        {
            OrganizationId = organizationId,
            Id = id,
            ProjectId = projectId,
            Name = name ?? $"row-{id}",
            CreatedAt = DateTimeOffset.UtcNow,
        };

    [Fact]
    public void Explicit_scopes_validate_and_trusted_scope_is_not_publicly_constructible()
    {
        Assert.Throws<DataScopeException>(() => DataScope.ForOrganization(" "));
        Assert.Throws<DataScopeException>(() => DataScope.ForOrganizationProject("org_alpha", " "));
        Assert.Throws<DataScopeException>(() => DataScope.ForOrganization("org alpha"));
        Assert.DoesNotContain(
            typeof(DataScope).GetConstructors(
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance),
            constructor => constructor.GetParameters().Any(parameter => parameter.ParameterType == typeof(string)));

        var diagnostics = new StoryForgeDiagnosticsCollector();
        var source = StoryForgeTrustedScopes.CreateHostSource(
            "restore-host",
            ["restore"],
            diagnostics);
        var scope = source.CreateScope("restore", "org_alpha");
        Assert.True(scope.IsTrusted);
        Assert.Equal("restore", scope.TrustedScopeName);
        Assert.Equal("restore-host", scope.TrustedSourceName);
        Assert.Contains(diagnostics.Snapshot(), item => item.Operation == "trusted-scope" && item.Outcome == "restore");
        Assert.Throws<DataScopeException>(() => source.CreateScope("recovery"));
        Assert.Throws<ArgumentException>(() =>
            StoryForgeTrustedScopes.CreateHostSource("host", ["not-allowlisted"]));
        Assert.Throws<ArgumentException>(() =>
            StoryForgeTrustedScopes.CreateHostSource(" ", ["restore"]));
    }

    [Fact]
    public async Task Missing_mismatched_soft_removed_and_cross_project_scopes_fail_closed_for_reads_and_writes()
    {
        using var database = CreateDatabase(out var seed);
        var source = StoryForgeTrustedScopes.CreateHostSource("test-host", ["recovery"]);
        seed.UseScope(source.CreateScope("recovery"));
        seed.Entities.AddRange(
            Entity("org_alpha", 1, "project_a"),
            Entity("org_alpha", 2, "project_b"),
            Entity("org_beta", 3, "project_a"));
        await seed.SaveChangesAsync();
        seed.Dispose();

        using var context = TestDatabaseSchema.CreateContext(Path.Combine(database.DataDirectory, "scope.db"));
        Assert.Empty(await context.Entities.AsNoTracking().ToListAsync());
        context.Entities.Add(Entity("org_alpha", 10, "project_a"));
        await Assert.ThrowsAsync<DataScopeException>(() => context.SaveChangesAsync());
        context.ChangeTracker.Clear();

        context.UseScope(DataScope.ForOrganization("org_alpha"));
        Assert.Equal(new[] { 1, 2 }, (await context.Entities.AsNoTracking().OrderBy(item => item.Id).ToListAsync()).Select(item => item.Id));
        context.Entities.Add(Entity("org_beta", 11, null));
        await Assert.ThrowsAsync<DataScopeException>(() => context.SaveChangesAsync());
        context.ChangeTracker.Clear();
        context.Entities.Add(Entity("org_alpha", 12, "project_a"));
        await Assert.ThrowsAsync<DataScopeException>(() => context.SaveChangesAsync());
        context.ChangeTracker.Clear();

        context.UseScope(DataScope.ForOrganizationProject("org_alpha", "project_a"));
        Assert.Equal(new[] { 1 }, (await context.Entities.AsNoTracking().ToListAsync()).Select(item => item.Id));
        context.Entities.Add(Entity("org_alpha", 13, "project_b"));
        await Assert.ThrowsAsync<DataScopeException>(() => context.SaveChangesAsync());
        context.ChangeTracker.Clear();
        context.Entities.Add(Entity("org_alpha", 15, null));
        await Assert.ThrowsAsync<DataScopeException>(() => context.SaveChangesAsync());
        context.ChangeTracker.Clear();

        var foreign = Entity("org_beta", 3, "project_a");
        context.Entities.Update(foreign);
        await Assert.ThrowsAsync<DataScopeException>(() => context.SaveChangesAsync());
        context.ChangeTracker.Clear();

        context.Entities.Remove(foreign);
        await Assert.ThrowsAsync<DataScopeException>(() => context.SaveChangesAsync());
        context.ChangeTracker.Clear();

        context.UseScope(DataScope.ForOrganization("org_alpha", OrganizationAvailability.SoftRemoved));
        Assert.Empty(await context.Entities.AsNoTracking().ToListAsync());
        context.Entities.Add(Entity("org_alpha", 14, "project_a"));
        await Assert.ThrowsAsync<DataScopeException>(() => context.SaveChangesAsync());
        context.ChangeTracker.Clear();

        context.UseScope(source.CreateScope("recovery"));
        Assert.Equal(3, await context.Entities.AsNoTracking().CountAsync());
    }

    [Fact]
    public async Task Project_scoped_entity_requires_matching_project_scope_and_trusted_source_can_write_cross_org()
    {
        using var database = CreateDatabase(out var seed);
        var source = StoryForgeTrustedScopes.CreateHostSource("test-host", ["recovery"]);
        seed.UseScope(source.CreateScope("recovery"));
        seed.Entities.Add(Entity("org_beta", 1, "project_x"));
        await seed.SaveChangesAsync();
        seed.Dispose();

        using var context = TestDatabaseSchema.CreateContext(Path.Combine(database.DataDirectory, "scope.db"));
        context.UseScope(DataScope.ForOrganizationProject("org_alpha", "project_a"));
        context.Entities.Update(Entity("org_beta", 1, "project_x"));
        await Assert.ThrowsAsync<DataScopeException>(() => context.SaveChangesAsync());
        context.ChangeTracker.Clear();

        context.UseScope(DataScope.ForOrganization("org_alpha"));
        context.Entities.Add(Entity("org_alpha", 2, "project_a"));
        await Assert.ThrowsAsync<DataScopeException>(() => context.SaveChangesAsync());
        context.ChangeTracker.Clear();

        context.UseScope(source.CreateScope("recovery", "org_alpha"));
        context.Entities.Add(Entity("org_alpha", 3, "project_a", "trusted-write"));
        await context.SaveChangesAsync();
        Assert.Equal(1, await context.Entities.AsNoTracking().CountAsync());
        context.Entities.Add(Entity("org_beta", 4, "project_x", "narrowed-trusted"));
        await Assert.ThrowsAsync<DataScopeException>(() => context.SaveChangesAsync());
        context.ChangeTracker.Clear();

        context.UseScope(source.CreateScope("recovery", "org_alpha", "project_a"));
        Assert.Equal(1, await context.Entities.AsNoTracking().CountAsync());
        context.Entities.Add(Entity("org_alpha", 5, null, "missing-project"));
        await Assert.ThrowsAsync<DataScopeException>(() => context.SaveChangesAsync());
        context.ChangeTracker.Clear();
        context.Entities.Add(Entity("org_alpha", 6, "project_b", "other-project"));
        await Assert.ThrowsAsync<DataScopeException>(() => context.SaveChangesAsync());
        context.ChangeTracker.Clear();
        context.Entities.Add(Entity("org_alpha", 7, "project_a", "project-a-write"));
        await context.SaveChangesAsync();
        Assert.Equal(2, await context.Entities.AsNoTracking().CountAsync());

        context.UseScope(source.CreateScope("recovery"));
        Assert.Equal(3, await context.Entities.AsNoTracking().CountAsync());
    }
}

[Collection("EfCorePersistenceSequential")]
public sealed class StoryForgeMigrationCoordinatorTests
{
    [Fact]
    public async Task Fresh_install_and_idempotent_rerun_use_ef_migrations_only()
    {
        using var database = new SqliteTestDatabase();
        var descriptor = TestDatabaseSchema.CreateDescriptor();
        var results = await database.MigrateAsync(descriptor);
        Assert.Single(results);
        Assert.Equal(StoryForgeMigrationResultKind.Fresh, results[0].Kind);
        Assert.Null(results[0].BackupPath);
        var path = Path.Combine(database.DataDirectory, "test-scoped.db");
        Assert.True(File.Exists(path));

        using (var context = TestDatabaseSchema.CreateContext(path))
        {
            var migrations = context.Database.GetMigrations().ToArray();
            Assert.Contains(TestDatabaseSchema.InitialMigrationId, migrations);
            Assert.Contains(TestDatabaseSchema.NoteMigrationId, migrations);
            var applied = (await context.Database.GetAppliedMigrationsAsync()).ToArray();
            Assert.Equal(migrations, applied);
        }

        using (var connection = new StoryForgeSqliteConnectionFactory().Open(path))
        using (var command = connection.CreateCommand())
        {
            command.CommandText =
                "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = '__EFMigrationsHistory';";
            Assert.Equal(1L, Convert.ToInt64(command.ExecuteScalar()));
        }

        var rerun = await database.MigrateAsync(descriptor);
        Assert.Equal(StoryForgeMigrationResultKind.Current, rerun[0].Kind);
        Assert.Null(rerun[0].BackupPath);
        Assert.False(File.Exists(Path.Combine(database.DataDirectory, ".storyforge-migrations.lock"))
            && new FileInfo(Path.Combine(database.DataDirectory, ".storyforge-migrations.lock")).Length > 0);
    }

    [Fact]
    public async Task Legacy_v1_baseline_adoption_preserves_rows_and_applies_pending_upgrade_with_backup()
    {
        using var database = new SqliteTestDatabase();
        var path = Path.Combine(database.DataDirectory, "test-scoped.db");
        using (var connection = new StoryForgeSqliteConnectionFactory().Open(path))
        {
            using var command = connection.CreateCommand();
            command.CommandText = TestDatabaseSchema.InitialSql
                + "\nINSERT INTO test_scoped_entities (organization_id, id, project_id, name, version, row_version, created_at, payload_json) "
                + "VALUES ('org_alpha', 7, 'project_a', 'kept-row', 1, 1, '2026-12-28T00:00:00.0000000+00:00', '{}');";
            command.ExecuteNonQuery();
        }

        var diagnostics = new StoryForgeDiagnosticsCollector();
        var results = await database.MigrateAsync(TestDatabaseSchema.CreateDescriptor(), diagnostics);
        Assert.Equal(StoryForgeMigrationResultKind.Upgraded, results[0].Kind);
        Assert.NotNull(results[0].BackupPath);
        Assert.True(File.Exists(results[0].BackupPath));

        using (var context = TestDatabaseSchema.CreateContext(path))
        {
            context.UseScope(DataScope.ForOrganizationProject("org_alpha", "project_a"));
            var row = await context.Entities.AsNoTracking().SingleAsync();
            Assert.Equal("kept-row", row.Name);
            Assert.Null(row.Note);
        }

        using (var connection = new StoryForgeSqliteConnectionFactory().Open(path))
        {
            using var check = connection.CreateCommand();
            check.CommandText = "SELECT name FROM pragma_table_info('test_scoped_entities') WHERE name = 'note';";
            Assert.Equal("note", check.ExecuteScalar());
            using var history = connection.CreateCommand();
            history.CommandText = "SELECT COUNT(*) FROM __EFMigrationsHistory;";
            Assert.Equal(2L, Convert.ToInt64(history.ExecuteScalar()));
        }

        Assert.Contains(diagnostics.Snapshot(), item => item.Operation == "migration.testscoped" && item.Outcome == "upgraded");
    }

    [Fact]
    public async Task Legacy_baseline_backup_failure_happens_before_history_mutation()
    {
        using var database = new SqliteTestDatabase();
        var path = Path.Combine(database.DataDirectory, "test-scoped.db");
        using (var connection = new StoryForgeSqliteConnectionFactory().Open(path))
        {
            using var command = connection.CreateCommand();
            command.CommandText = TestDatabaseSchema.InitialSql
                + "\nINSERT INTO test_scoped_entities (organization_id, id, project_id, name, version, row_version, created_at, payload_json) "
                + "VALUES ('org_alpha', 8, NULL, 'legacy-row', 1, 1, '2026-12-28T00:00:00.0000000+00:00', '{}');";
            command.ExecuteNonQuery();
        }

        var failing = new StoryForgeMigrationCoordinator(
            database.DataOptions,
            coordinatorOptions: new StoryForgeMigrationCoordinatorOptions
            {
                Backup = new FailingMigrationBackup(),
            });
        var failure = await Assert.ThrowsAsync<StoryForgeMigrationException>(() =>
            failing.MigrateAsync([TestDatabaseSchema.CreateDescriptor()], CancellationToken.None));
        Assert.Equal("backup_test_failed", failure.Code);
        using var checkConnection = new StoryForgeSqliteConnectionFactory().Open(path);
        using (var history = checkConnection.CreateCommand())
        {
            history.CommandText =
                "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = '__EFMigrationsHistory';";
            Assert.Equal(0L, Convert.ToInt64(history.ExecuteScalar()));
        }

        using (var columns = checkConnection.CreateCommand())
        {
            columns.CommandText =
                "SELECT COUNT(*) FROM pragma_table_info('test_scoped_entities') WHERE name = 'note';";
            Assert.Equal(0L, Convert.ToInt64(columns.ExecuteScalar()));
        }

        using (var rows = checkConnection.CreateCommand())
        {
            rows.CommandText = "SELECT name FROM test_scoped_entities WHERE id = 8;";
            Assert.Equal("legacy-row", rows.ExecuteScalar());
        }
    }

    [Fact]
    public async Task Invalid_legacy_schema_and_newer_or_unknown_history_fail_closed_without_writes()
    {
        using var database = new SqliteTestDatabase();
        var path = Path.Combine(database.DataDirectory, "test-scoped.db");
        using (var connection = new StoryForgeSqliteConnectionFactory().Open(path))
        {
            using var command = connection.CreateCommand();
            command.CommandText = """
                CREATE TABLE schema_migrations (version INTEGER PRIMARY KEY, name TEXT NOT NULL, applied_at TEXT NOT NULL);
                CREATE TABLE unrelated (id INTEGER PRIMARY KEY);
                INSERT INTO schema_migrations VALUES (9, 'future', '2026-12-28T00:00:00.0000000+00:00');
                """;
            command.ExecuteNonQuery();
        }

        var invalid = await Assert.ThrowsAsync<StoryForgeMigrationException>(() =>
            database.MigrateAsync(TestDatabaseSchema.CreateDescriptor()));
        Assert.Equal("migration_legacy_invalid", invalid.Code);
        using (var connection = new StoryForgeSqliteConnectionFactory().Open(path))
        {
            using var check = connection.CreateCommand();
            check.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = '__EFMigrationsHistory';";
            Assert.Equal(0L, Convert.ToInt64(check.ExecuteScalar()));
        }

        using var fresh = new SqliteTestDatabase();
        await fresh.MigrateAsync(TestDatabaseSchema.CreateDescriptor());
        var freshPath = Path.Combine(fresh.DataDirectory, "test-scoped.db");
        using (var connection = new StoryForgeSqliteConnectionFactory().Open(freshPath))
        {
            using var command = connection.CreateCommand();
            command.CommandText =
                "INSERT INTO \"__EFMigrationsHistory\" (\"MigrationId\", \"ProductVersion\") "
                + "VALUES ('20990101000000_Newer', '99.0.0');";
            command.ExecuteNonQuery();
        }

        var newer = await Assert.ThrowsAsync<StoryForgeMigrationException>(() =>
            fresh.MigrateAsync(TestDatabaseSchema.CreateDescriptor()));
        Assert.Equal("migration_history_unknown", newer.Code);
        using (var connection = new StoryForgeSqliteConnectionFactory().Open(freshPath))
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT COUNT(*) FROM __EFMigrationsHistory;";
            Assert.Equal(3L, Convert.ToInt64(command.ExecuteScalar()));
        }
    }

    [Fact]
    public async Task Pending_migration_requires_backup_and_failed_backup_leaves_schema_unchanged()
    {
        using var database = new SqliteTestDatabase();
        var path = Path.Combine(database.DataDirectory, "test-scoped.db");
        using (var connection = new StoryForgeSqliteConnectionFactory().Open(path))
        {
            using var command = connection.CreateCommand();
            command.CommandText =
                """
                CREATE TABLE "__EFMigrationsHistory" (
                    "MigrationId" TEXT NOT NULL CONSTRAINT "PK___EFMigrationsHistory" PRIMARY KEY,
                    "ProductVersion" TEXT NOT NULL);
                INSERT INTO "__EFMigrationsHistory" VALUES ($id, '8.0.34');
                """
                .Replace("$id", $"'{TestDatabaseSchema.InitialMigrationId}'")
                + "\n" + TestDatabaseSchema.InitialSql
                + "\nINSERT INTO test_scoped_entities (organization_id, id, project_id, name, version, row_version, created_at, payload_json) "
                + "VALUES ('org_alpha', 1, NULL, 'before-upgrade', 1, 1, '2026-12-28T00:00:00.0000000+00:00', '{}');";
            command.ExecuteNonQuery();
        }

        var failing = new StoryForgeMigrationCoordinator(
            database.DataOptions,
            coordinatorOptions: new StoryForgeMigrationCoordinatorOptions
            {
                Backup = new FailingMigrationBackup(),
            });
        var failure = await Assert.ThrowsAsync<StoryForgeMigrationException>(() =>
            failing.MigrateAsync([TestDatabaseSchema.CreateDescriptor()], CancellationToken.None));
        Assert.Equal("backup_test_failed", failure.Code);
        using (var connection = new StoryForgeSqliteConnectionFactory().Open(path))
        {
            using var check = connection.CreateCommand();
            check.CommandText =
                """
                SELECT COUNT(*) FROM pragma_table_info('test_scoped_entities') WHERE name = 'note';
                """;
            Assert.Equal(0L, Convert.ToInt64(check.ExecuteScalar()));
            using var row = connection.CreateCommand();
            row.CommandText = "SELECT name FROM test_scoped_entities WHERE id = 1;";
            Assert.Equal("before-upgrade", row.ExecuteScalar());
            using var history = connection.CreateCommand();
            history.CommandText = "SELECT COUNT(*) FROM __EFMigrationsHistory;";
            Assert.Equal(1L, Convert.ToInt64(history.ExecuteScalar()));
        }

        var results = await database.MigrateAsync(TestDatabaseSchema.CreateDescriptor());
        Assert.Equal(StoryForgeMigrationResultKind.Upgraded, results[0].Kind);
        Assert.NotNull(results[0].BackupPath);
        Assert.True(File.Exists(results[0].BackupPath));
        using (var context = TestDatabaseSchema.CreateContext(path))
        {
            context.UseScope(DataScope.ForOrganization("org_alpha"));
            var row = await context.Entities.AsNoTracking().SingleAsync();
            Assert.Equal("before-upgrade", row.Name);
        }
    }

    [Fact]
    public async Task Startup_lock_is_exclusive_and_request_style_concurrent_run_is_refused()
    {
        using var database = new SqliteTestDatabase();
        Directory.CreateDirectory(database.DataDirectory);
        var lockPath = Path.Combine(database.DataDirectory, ".storyforge-migrations.lock");
        using (new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
        {
            var error = await Assert.ThrowsAsync<StoryForgeMigrationException>(() =>
                database.MigrateAsync(TestDatabaseSchema.CreateDescriptor()));
            Assert.Equal("migration_lock_busy", error.Code);
        }
    }

    [Fact]
    public async Task Backup_descriptor_snapshot_and_restore_validation_cover_missing_legacy_and_newer_states()
    {
        var descriptor = TestDatabaseSchema.CreateDescriptor();
        using var directory = new TempDirectory("storyforge-restore");

        // Old archives without the module database restore an empty current schema.
        var empty = await StoryForgeDatabaseMaintenance.ValidateRestoreAsync(
            descriptor,
            directory.Path,
            CancellationToken.None);
        Assert.True(empty.CreatedEmpty);
        var restoredPath = Path.Combine(directory.Path, "test-scoped.db");
        Assert.True(File.Exists(restoredPath));
        using (var context = TestDatabaseSchema.CreateContext(restoredPath))
        {
            Assert.Equal(2, (await context.Database.GetAppliedMigrationsAsync()).Count());
        }

        // A current database validates, and its snapshot is a real SQLite copy.
        var snapshotPath = Path.Combine(directory.Path, "snapshot.db");
        await StoryForgeDatabaseMaintenance.SnapshotAsync(
            restoredPath,
            snapshotPath,
            CancellationToken.None);
        Assert.True(File.Exists(snapshotPath));
        using (var connection = new StoryForgeSqliteConnectionFactory().Open(snapshotPath))
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "PRAGMA integrity_check;";
            Assert.Equal("ok", command.ExecuteScalar()!.ToString());
        }

        var current = await StoryForgeDatabaseMaintenance.ValidateRestoreAsync(
            descriptor,
            directory.Path,
            CancellationToken.None);
        Assert.False(current.CreatedEmpty);
        Assert.Equal(StoryForgeMigrationResultKind.Current, current.Migration.Kind);

        // Newer history in a restored file fails closed.
        using (var connection = new StoryForgeSqliteConnectionFactory().Open(restoredPath))
        {
            using var command = connection.CreateCommand();
            command.CommandText =
                "INSERT INTO \"__EFMigrationsHistory\" (\"MigrationId\", \"ProductVersion\") "
                + "VALUES ('20990101000000_Newer', '99.0.0');";
            command.ExecuteNonQuery();
        }

        var error = await Assert.ThrowsAsync<StoryForgeMigrationException>(() =>
            StoryForgeDatabaseMaintenance.ValidateRestoreAsync(
                descriptor,
                directory.Path,
                CancellationToken.None));
        Assert.Equal("migration_history_unknown", error.Code);
    }

    [PostgresFact]
    public void Optional_postgres_fixture_is_selected_only_by_environment()
    {
        Assert.False(string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(PostgresFactAttribute.HostVariable)));
        Assert.False(string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(PostgresFactAttribute.DatabaseVariable)));
        Assert.False(string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(PostgresFactAttribute.UsernameVariable)));
        Assert.False(string.IsNullOrEmpty(Environment.GetEnvironmentVariable(PostgresFactAttribute.PasswordVariable)));
    }
}
