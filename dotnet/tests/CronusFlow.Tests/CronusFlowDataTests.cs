using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using CronusFlow.Data;
using CronusFlow.Databases;

namespace CronusFlow.Tests;

internal sealed class TestScopedDbContext : CronusFlowModuleDbContext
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
        CronusFlowQueryFilters.ApplyOrganizationScope<TestScopedEntity>(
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
    internal static TestScopedDbContext CreateContext(string databasePath)
    {
        var builder = new DbContextOptionsBuilder<TestScopedDbContext>();
        CronusFlowDbContextOptions.Apply(builder, databasePath);
        return new TestScopedDbContext(builder.Options);
    }

    internal static CronusFlowModuleSchemaDescriptor CreateDescriptor(
        int version = 1,
        Func<CronusFlowModuleDbContext, CancellationToken, Task<CronusFlowSchemaValidation>>? validate = null) =>
        new(
            "testscoped",
            "test-scoped.db",
            version,
            CronusFlowDataProvider.Sqlite,
            CreateContext,
            static (_, _) => Task.CompletedTask,
            validate ?? ValidateAsync);

    internal static async Task<CronusFlowSchemaValidation> ValidateAsync(
        CronusFlowModuleDbContext context,
        CancellationToken cancellationToken)
    {
        var model = context.GetService<IDesignTimeModel>().Model;
        return await CronusFlowSqliteSchemaValidator.ValidateAsync(
            model,
            (SqliteConnection)context.Database.GetDbConnection(),
            null,
            cancellationToken);
    }
}

[Collection("EfCorePersistenceSequential")]
public sealed class CronusFlowDataFoundationTests
{
    [Fact]
    public void Provider_options_and_sqlite_connection_factory_enforce_host_owned_paths_and_pragmas()
    {
        using var temp = new TempDirectory();
        var db = Path.Combine(temp.Path, "foundation.db");
        var options = new CronusFlowDataOptions(CronusFlowDataProvider.Sqlite, temp.Path);
        Assert.Equal(temp.Path, options.DataDirectory);
        Assert.Equal(CronusFlowDataProvider.Sqlite, options.Provider);
        Assert.Throws<ArgumentException>(() =>
            new CronusFlowDataOptions(CronusFlowDataProvider.Sqlite, " "));
        Assert.Throws<NotSupportedException>(() =>
            new CronusFlowDataOptions((CronusFlowDataProvider)99, temp.Path));

        var factory = new CronusFlowSqliteConnectionFactory();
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

        var source = CronusFlowTrustedScopes.CreateHostSource("test-host", ["recovery"]);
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

        using var connection = new CronusFlowSqliteConnectionFactory().Open(db);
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
            var source = CronusFlowTrustedScopes.CreateHostSource("test-host", ["recovery"]);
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

        var collector = new CronusFlowDiagnosticsCollector();
        var builder = new DbContextOptionsBuilder<TestScopedDbContext>();
        CronusFlowDbContextOptions.Apply(
            builder,
            db,
            CronusFlowDataProvider.Sqlite,
            collector);
        using var context = new TestScopedDbContext(builder.Options);
        context.UseScope(DataScope.ForOrganization("org_alpha"));
        var rows = await CronusFlowQueryTags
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
            CronusFlowQueryTags.Tag(context.Entities.AsNoTracking(), "Bad Operation; DROP"));
    }

    private static object? Scalar(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }
}

[Collection("EfCorePersistenceSequential")]
public sealed class CronusFlowDataScopeTests
{
    private static SqliteTestDatabase CreateDatabase(out TestScopedDbContext context)
    {
        var database = new SqliteTestDatabase();
        var path = Path.Combine(database.DataDirectory, "scope.db");
        var builder = new DbContextOptionsBuilder<TestScopedDbContext>();
        CronusFlowDbContextOptions.Apply(builder, path);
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

        var diagnostics = new CronusFlowDiagnosticsCollector();
        var source = CronusFlowTrustedScopes.CreateHostSource(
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
            CronusFlowTrustedScopes.CreateHostSource("host", ["not-allowlisted"]));
        Assert.Throws<ArgumentException>(() =>
            CronusFlowTrustedScopes.CreateHostSource(" ", ["restore"]));
    }

    [Fact]
    public async Task Missing_mismatched_soft_removed_and_cross_project_scopes_fail_closed_for_reads_and_writes()
    {
        using var database = CreateDatabase(out var seed);
        var source = CronusFlowTrustedScopes.CreateHostSource("test-host", ["recovery"]);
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
        var source = CronusFlowTrustedScopes.CreateHostSource("test-host", ["recovery"]);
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
public sealed class CronusFlowSchemaCoordinatorTests
{
    [Fact]
    public async Task Fresh_install_initializes_current_model_schema_and_rerun_is_idempotent()
    {
        using var database = new SqliteTestDatabase();
        var descriptor = TestDatabaseSchema.CreateDescriptor();
        var results = await database.InitializeAsync(descriptor);
        Assert.Single(results);
        Assert.Equal(CronusFlowSchemaInitializationKind.Created, results[0].Kind);
        var path = Path.Combine(database.DataDirectory, "test-scoped.db");
        Assert.True(File.Exists(path));

        using (var connection = new CronusFlowSqliteConnectionFactory().Open(path))
        {
            using var schema = connection.CreateCommand();
            schema.CommandText = "SELECT module_name, schema_version, provider FROM storyforge_schema;";
            using var reader = schema.ExecuteReader();
            Assert.True(reader.Read());
            Assert.Equal("testscoped", reader.GetString(0));
            Assert.Equal(1, reader.GetInt32(1));
            Assert.Equal("sqlite", reader.GetString(2));
            Assert.False(reader.Read());

            Assert.Equal(0L, Convert.ToInt64(Scalar(connection,
                "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'schema_migrations';")));
            Assert.Equal(0L, Convert.ToInt64(Scalar(connection,
                "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = '__EFMigrationsHistory';")));
            Assert.Equal(1L, Convert.ToInt64(Scalar(connection,
                "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'test_scoped_entities';")));
        }

        using (var context = TestDatabaseSchema.CreateContext(path))
        {
            context.UseScope(DataScope.ForOrganization("org_alpha"));
            context.Entities.Add(new TestScopedEntity
            {
                OrganizationId = "org_alpha",
                Id = 1,
                Name = "kept-row",
                CreatedAt = DateTimeOffset.UtcNow,
            });
            await context.SaveChangesAsync();
        }

        var rerun = await database.InitializeAsync(descriptor);
        Assert.Equal(CronusFlowSchemaInitializationKind.Current, rerun[0].Kind);
        using (var context = TestDatabaseSchema.CreateContext(path))
        {
            context.UseScope(DataScope.ForOrganization("org_alpha"));
            var row = await context.Entities.AsNoTracking().SingleAsync();
            Assert.Equal("kept-row", row.Name);
        }
    }

    [Fact]
    public async Task Unrecognized_or_partial_existing_database_fails_closed_without_writes()
    {
        using var database = new SqliteTestDatabase();
        var path = Path.Combine(database.DataDirectory, "test-scoped.db");
        using (var connection = new CronusFlowSqliteConnectionFactory().Open(path))
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "CREATE TABLE unrelated (id INTEGER PRIMARY KEY);";
            command.ExecuteNonQuery();
        }

        var error = await Assert.ThrowsAsync<CronusFlowSchemaException>(() =>
            database.InitializeAsync(TestDatabaseSchema.CreateDescriptor()));
        Assert.Equal("schema_unrecognized", error.Code);
        using (var connection = new CronusFlowSqliteConnectionFactory().Open(path))
        {
            Assert.Equal(1L, Convert.ToInt64(Scalar(connection,
                "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'unrelated';")));
            Assert.Equal(0L, Convert.ToInt64(Scalar(connection,
                "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'storyforge_schema';")));
        }
    }

    [Fact]
    public async Task Newer_and_older_schema_versions_fail_closed_without_changes()
    {
        using var database = new SqliteTestDatabase();
        var descriptor = TestDatabaseSchema.CreateDescriptor();
        await database.InitializeAsync(descriptor);
        var path = Path.Combine(database.DataDirectory, "test-scoped.db");

        using (var context = TestDatabaseSchema.CreateContext(path))
        {
            context.UseScope(DataScope.ForOrganization("org_alpha"));
            context.Entities.Add(new TestScopedEntity
            {
                OrganizationId = "org_alpha",
                Id = 1,
                Name = "preserved",
                CreatedAt = DateTimeOffset.UtcNow,
            });
            await context.SaveChangesAsync();
        }

        using (var connection = new CronusFlowSqliteConnectionFactory().Open(path))
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "UPDATE storyforge_schema SET schema_version = 2 WHERE module_name = 'testscoped';";
            command.ExecuteNonQuery();
        }

        var newer = await Assert.ThrowsAsync<CronusFlowSchemaException>(() =>
            database.InitializeAsync(descriptor));
        Assert.Equal("schema_version_newer", newer.Code);

        using (var connection = new CronusFlowSqliteConnectionFactory().Open(path))
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "UPDATE storyforge_schema SET schema_version = 0 WHERE module_name = 'testscoped';";
            command.ExecuteNonQuery();
        }

        var older = await Assert.ThrowsAsync<CronusFlowSchemaException>(() =>
            database.InitializeAsync(descriptor));
        Assert.Equal("schema_version_unsupported", older.Code);

        using var verify = TestDatabaseSchema.CreateContext(path);
        verify.UseScope(DataScope.ForOrganization("org_alpha"));
        Assert.Equal("preserved", (await verify.Entities.AsNoTracking().SingleAsync()).Name);
    }

    [Fact]
    public async Task Failed_creation_validation_rolls_back_all_schema_changes()
    {
        using var database = new SqliteTestDatabase();
        var path = Path.Combine(database.DataDirectory, "test-scoped.db");
        var descriptor = TestDatabaseSchema.CreateDescriptor(
            validate: static (_, _) => Task.FromResult(CronusFlowSchemaValidation.Fail("boom")));
        var error = await Assert.ThrowsAsync<CronusFlowSchemaException>(() =>
            database.InitializeAsync(descriptor));
        Assert.Equal("schema_invalid", error.Code);

        using var connection = new CronusFlowSqliteConnectionFactory().Open(path);
        Assert.Equal(0L, Convert.ToInt64(Scalar(connection,
            "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'test_scoped_entities';")));
        Assert.Equal(0L, Convert.ToInt64(Scalar(connection,
            "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'storyforge_schema';")));
    }

    [Fact]
    public async Task Startup_lock_is_exclusive_and_request_style_concurrent_run_is_refused()
    {
        using var database = new SqliteTestDatabase();
        Directory.CreateDirectory(database.DataDirectory);
        var lockPath = Path.Combine(database.DataDirectory, ".storyforge-schema.lock");
        using (new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
        {
            var error = await Assert.ThrowsAsync<CronusFlowSchemaException>(() =>
                database.InitializeAsync(TestDatabaseSchema.CreateDescriptor()));
            Assert.Equal("schema_lock_busy", error.Code);
        }
    }

    [Fact]
    public async Task Backup_snapshot_and_restore_validation_cover_missing_and_incompatible_states()
    {
        var descriptor = TestDatabaseSchema.CreateDescriptor();
        using var directory = new TempDirectory("cronusflow-restore");

        var empty = await CronusFlowDatabaseMaintenance.ValidateRestoreAsync(
            descriptor,
            directory.Path,
            CancellationToken.None);
        Assert.True(empty.CreatedEmpty);
        Assert.Equal(CronusFlowSchemaInitializationKind.Created, empty.Initialization.Kind);
        var restoredPath = Path.Combine(directory.Path, "test-scoped.db");
        Assert.True(File.Exists(restoredPath));

        var snapshotPath = Path.Combine(directory.Path, "snapshot.db");
        await CronusFlowDatabaseMaintenance.SnapshotAsync(
            restoredPath,
            snapshotPath,
            CancellationToken.None);
        Assert.True(File.Exists(snapshotPath));
        using (var connection = new CronusFlowSqliteConnectionFactory().Open(snapshotPath))
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "PRAGMA integrity_check;";
            Assert.Equal("ok", command.ExecuteScalar()!.ToString());
        }

        var current = await CronusFlowDatabaseMaintenance.ValidateRestoreAsync(
            descriptor,
            directory.Path,
            CancellationToken.None);
        Assert.False(current.CreatedEmpty);
        Assert.Equal(CronusFlowSchemaInitializationKind.Current, current.Initialization.Kind);

        using (var connection = new CronusFlowSqliteConnectionFactory().Open(restoredPath))
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "UPDATE storyforge_schema SET schema_version = 9 WHERE module_name = 'testscoped';";
            command.ExecuteNonQuery();
        }

        var error = await Assert.ThrowsAsync<CronusFlowSchemaException>(() =>
            CronusFlowDatabaseMaintenance.ValidateRestoreAsync(
                descriptor,
                directory.Path,
                CancellationToken.None));
        Assert.Equal("schema_version_newer", error.Code);
    }

    [PostgresFact]
    public void Optional_postgres_fixture_is_selected_only_by_environment()
    {
        Assert.False(string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(PostgresFactAttribute.HostVariable)));
        Assert.False(string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(PostgresFactAttribute.DatabaseVariable)));
        Assert.False(string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(PostgresFactAttribute.UsernameVariable)));
        Assert.False(string.IsNullOrEmpty(Environment.GetEnvironmentVariable(PostgresFactAttribute.PasswordVariable)));
    }

    private static object? Scalar(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }
}
