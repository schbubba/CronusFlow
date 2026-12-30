using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using StoryForge.Data;
using StoryForge.Data.PostgreSql;
using StoryForge.Databases;
using StoryForge.Databases.Data;
using StoryForge.Databases.Data.PostgreSql;

namespace StoryForge.Tests;

[Collection("EfCorePersistenceSequential")]
public sealed class PostgreSqlProviderTests
{
    private static readonly DateTimeOffset Now =
        new(2026, 12, 30, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Optional_provider_is_isolated_from_the_default_sqlite_install()
    {
        var dataReferences = typeof(StoryForgeDataOptions).Assembly
            .GetReferencedAssemblies()
            .Select(item => item.Name)
            .ToArray();
        Assert.DoesNotContain("StoryForge.Data.PostgreSql", dataReferences);
        Assert.DoesNotContain("Npgsql", dataReferences);
        Assert.DoesNotContain("Npgsql.EntityFrameworkCore.PostgreSQL", dataReferences);

        var appReferences = typeof(StoryForge.App.Web.WebCommand).Assembly
            .GetReferencedAssemblies()
            .Select(item => item.Name)
            .ToArray();
        Assert.DoesNotContain("StoryForge.Data.PostgreSql", appReferences);
        Assert.DoesNotContain("StoryForge.Databases.Data.PostgreSql", appReferences);
        Assert.DoesNotContain("Npgsql.EntityFrameworkCore.PostgreSQL", dataReferences);

        using var temp = new TempDirectory("storyforge-postgres-isolation");
        var sqlite = new StoryForgeDataOptions(StoryForgeDataProvider.Sqlite, temp.Path);
        Assert.Equal(StoryForgeDataProvider.Sqlite, sqlite.Provider);
        Assert.Throws<NotSupportedException>(() =>
            new StoryForgeDataOptions(StoryForgeDataProvider.PostgreSql, temp.Path));
    }

    [Fact]
    public void PostgreSql_options_validate_host_owned_configuration_and_redact_secrets()
    {
        var options = new StoryForgePostgreSqlOptions(
            "db.internal.example",
            5433,
            "storyforge",
            "runtime_role",
            "super-secret-password",
            requireTls: true,
            searchPath: "storyforge_test");
        Assert.Equal("postgresql://db.internal.example:5433/storyforge", options.ToString());
        Assert.DoesNotContain("super-secret-password", options.ToString());
        Assert.DoesNotContain("runtime_role", options.ToString());
        Assert.False(options.IsLocal);
        Assert.Throws<ArgumentException>(() =>
            new StoryForgePostgreSqlOptions(" ", 5432, "storyforge", "runtime", "secret"));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new StoryForgePostgreSqlOptions("localhost", 0, "storyforge", "runtime", "secret"));
        Assert.Throws<ArgumentException>(() =>
            new StoryForgePostgreSqlOptions("localhost", 5432, " ", "runtime", "secret"));
        Assert.Throws<ArgumentException>(() =>
            new StoryForgePostgreSqlOptions("localhost", 5432, "storyforge", "", "secret"));
        Assert.Throws<ArgumentException>(() =>
            new StoryForgePostgreSqlOptions("localhost", 5432, "storyforge", "runtime", ""));
        Assert.Throws<ArgumentException>(() =>
            new StoryForgePostgreSqlOptions("localhost", 5432, "storyforge", "runtime", "secret", searchPath: "bad;schema"));
    }

    [PostgresFact]
    public async Task Fresh_install_creates_schema_constraints_indexes_triggers_and_ledger()
    {
        await using var scope = await PostgresTestScope.CreateAsync();
        var result = await DatabasesPostgreSqlModuleDatabase.MigrateAsync(
            scope.Options,
            CancellationToken.None);
        Assert.Equal(StoryForgeMigrationResultKind.Fresh, result.Kind);
        Assert.Null(result.BackupPath);

        var validation = await DatabasesPostgreSqlSchemaValidator.ValidateAsync(
            scope.Options,
            CancellationToken.None);
        Assert.True(validation.Valid, validation.Reason);

        await using var connection = new NpgsqlConnection(scope.Options.CreateConnectionString());
        await connection.OpenAsync();
        Assert.Equal(1L, await CountAsync(
            connection,
            "SELECT COUNT(*) FROM information_schema.tables WHERE table_schema = current_schema() AND table_name IN ('database_connections','database_saved_queries','database_saved_query_versions','database_idempotency_keys','schema_migrations');"));
        Assert.Equal(4L, await CountAsync(
            connection,
            "SELECT COUNT(*) FROM pg_trigger t JOIN pg_class c ON c.oid = t.tgrelid JOIN pg_namespace n ON n.oid = c.relnamespace WHERE n.nspname = current_schema() AND NOT t.tgisinternal AND t.tgname LIKE 'database_%';"));
        Assert.Equal(1L, await CountAsync(
            connection,
            "SELECT COUNT(*) FROM schema_migrations WHERE version = 1 AND name = 'databases_foundation';"));

        await Assert.ThrowsAnyAsync<PostgresException>(() => ExecuteAsync(
            connection,
            """
            INSERT INTO database_connections (
                organization_id, connection_id, name, engine, status,
                config_json, secret_reference, version, created_at, updated_at)
            VALUES ('org_alpha', 'dbc_bad', 'Bad', 'sqlite', 'active',
                '{}', 'vault://databases/org_alpha/dbc_bad', 1, 'now', 'now');
            """));
    }

    [PostgresFact]
    public async Task Repository_contracts_scoping_triggers_cancellation_and_rollback()
    {
        await using var scope = await PostgresTestScope.CreateAsync();
        await DatabasesPostgreSqlModuleDatabase.MigrateAsync(scope.Options, CancellationToken.None);
        var source = DatabasesModuleDatabase.CreateHostTrustedScopeSource();

        using (var context = DatabasesPostgreSqlModuleDatabase.CreateDbContext(scope.Options))
        {
            var repository = new DatabasesRepository(context, source);
            var connection = Connection("org_alpha", "dbc_a", "Alpha");
            await repository.CreateAsync(connection, CancellationToken.None);
            await repository.CreateAsync(Connection("org_beta", "dbc_other", "Other"), CancellationToken.None);

            context.UseScope(DataScope.ForOrganization("org_alpha"));
            var scoped = await context.Connections.AsNoTracking().ToListAsync();
            Assert.Single(scoped);
            Assert.Equal("org_alpha", scoped[0].OrganizationId);

            var query = await repository.CreateWithDraftAsync(
                Query("org_alpha", "dbq_items"),
                Draft(),
                Now,
                CancellationToken.None);
            await repository.PublishVersionAsync(
                "org_alpha",
                "dbq_items",
                1,
                query.RowVersion,
                Now.AddSeconds(1),
                CancellationToken.None);
            var published = await repository.GetVersionAsync(
                "org_alpha",
                "dbq_items",
                1,
                CancellationToken.None);
            Assert.NotNull(published);
            Assert.Equal(DatabaseQueryVersionStatuses.Published, published!.Status);

            await Assert.ThrowsAnyAsync<PostgresException>(() => context.Database.ExecuteSqlRawAsync(
                "UPDATE database_saved_query_versions SET sql_text = 'tampered' WHERE organization_id = 'org_alpha' AND query_id = 'dbq_items' AND version = 1;"));
            await Assert.ThrowsAsync<OperationCanceledException>(() =>
                repository.GetAsync(
                    "org_alpha",
                    "dbc_a",
                    new CancellationToken(canceled: true)));

            await Assert.ThrowsAsync<DatabasePreconditionFailedException>(() =>
                repository.UpdateAsync(
                    "org_alpha",
                    "dbc_a",
                    new DatabaseConnectionUpdate(Name: "Stale"),
                    99,
                    Now.AddMinutes(1),
                    CancellationToken.None));

            await using var transaction = await context.Database.BeginTransactionAsync();
            await repository.CreateAsync(
                Connection("org_alpha", "dbc_rollback", "Rollback"),
                CancellationToken.None);
            await transaction.RollbackAsync();
            context.ChangeTracker.Clear();
            context.UseScope(DataScope.ForOrganization("org_alpha"));
            Assert.Null(await repository.GetAsync(
                "org_alpha",
                "dbc_rollback",
                CancellationToken.None));

            await repository.RestoreVersionStateAsync(
                "org_alpha",
                "dbq_items",
                1,
                DatabaseQueryVersionStatuses.Draft,
                null,
                null,
                CancellationToken.None);
            var restored = await repository.GetVersionAsync(
                "org_alpha",
                "dbq_items",
                1,
                CancellationToken.None);
            Assert.Equal(DatabaseQueryVersionStatuses.Draft, restored!.Status);
        }
    }

    [PostgresFact]
    public async Task Rerun_is_current_and_unknown_history_fails_closed()
    {
        await using var scope = await PostgresTestScope.CreateAsync();
        await DatabasesPostgreSqlModuleDatabase.MigrateAsync(scope.Options, CancellationToken.None);
        var rerun = await DatabasesPostgreSqlModuleDatabase.MigrateAsync(
            scope.Options,
            CancellationToken.None);
        Assert.Equal(StoryForgeMigrationResultKind.Current, rerun.Kind);

        await using var connection = new NpgsqlConnection(scope.Options.CreateConnectionString());
        await connection.OpenAsync();
        await ExecuteAsync(
            connection,
            """
            INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
            VALUES ('20990101000000_Newer', '99.0.0');
            """);
        var error = await Assert.ThrowsAsync<StoryForgeMigrationException>(() =>
            DatabasesPostgreSqlModuleDatabase.MigrateAsync(scope.Options, CancellationToken.None));
        Assert.Equal("migration_history_unknown", error.Code);
    }

    private static DatabaseConnectionRecord Connection(
        string organizationId,
        string connectionId,
        string name) =>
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
            Now,
            null);

    private static DatabaseSavedQueryRecord Query(string organizationId, string queryId) =>
        new(
            organizationId,
            queryId,
            "Items",
            "dbc_a",
            DatabaseQueryStatuses.Draft,
            null,
            null,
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
            allowedTables = new[] { "main.items" },
        });
        using var document = JsonDocument.Parse(json);
        return DatabaseConnectionConfig.FromJson(document.RootElement, DatabaseEngines.Sqlite).CanonicalJson;
    }

    private static async Task<long> CountAsync(NpgsqlConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToInt64(await command.ExecuteScalarAsync());
    }

    private static async Task ExecuteAsync(NpgsqlConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    private sealed class PostgresTestScope : IAsyncDisposable
    {
        private readonly string _adminConnectionString;
        private readonly string _schema;

        private PostgresTestScope(
            StoryForgePostgreSqlOptions options,
            string adminConnectionString,
            string schema)
        {
            Options = options;
            _adminConnectionString = adminConnectionString;
            _schema = schema;
        }

        public StoryForgePostgreSqlOptions Options { get; }

        public static async Task<PostgresTestScope> CreateAsync()
        {
            var admin = PostgresTestEnvironment.CreateOptions();
            var schema = $"storyforge_test_{Guid.NewGuid():N}"[..63];
            await using (var connection = new NpgsqlConnection(admin.CreateConnectionString()))
            {
                await connection.OpenAsync();
                await using var command = connection.CreateCommand();
                command.CommandText = $"CREATE SCHEMA \"{schema}\";";
                await command.ExecuteNonQueryAsync();
            }

            return new PostgresTestScope(
                PostgresTestEnvironment.CreateOptions(schema),
                admin.CreateConnectionString(),
                schema);
        }

        public async ValueTask DisposeAsync()
        {
            await using var connection = new NpgsqlConnection(_adminConnectionString);
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = $"DROP SCHEMA IF EXISTS \"{_schema}\" CASCADE;";
            await command.ExecuteNonQueryAsync();
        }
    }
}
