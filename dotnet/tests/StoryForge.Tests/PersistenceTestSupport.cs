using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using StoryForge.Data;
using StoryForge.Databases;
using StoryForge.Databases.Data;
using StoryForge.Webhooks;

namespace StoryForge.Tests;

/// <summary>
/// EF Core and SQLite persistence tests are CPU-heavy. Run them sequentially
/// relative to other collections so timing-sensitive calendar tests stay stable.
/// </summary>
[CollectionDefinition("EfCorePersistenceSequential", DisableParallelization = true)]
public sealed class EfCorePersistenceSequentialCollection
{
}

/// <summary>
/// Shared real-file SQLite fixture for persistence tests. It never uses
/// <c>:memory:</c> and always clears provider pools before removing files.
/// </summary>
internal sealed class SqliteTestDatabase : IDisposable
{
    private bool _disposed;

    public SqliteTestDatabase(string prefix = "storyforge-persistence")
    {
        DataDirectory = Path.Combine(
            Path.GetTempPath(),
            $"{prefix}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(DataDirectory);
    }

    public string DataDirectory { get; }

    public string DatabasePath => Path.Combine(DataDirectory, "databases.db");

    public StoryForgeDataOptions DataOptions =>
        new(StoryForgeDataProvider.Sqlite, DataDirectory);

    public StoryForgeMigrationCoordinator CreateCoordinator(
        StoryForgeDiagnosticsCollector? diagnostics = null,
        StoryForgeMigrationCoordinatorOptions? options = null) =>
        new(DataOptions, diagnostics, options);

    public async Task<IReadOnlyList<StoryForgeMigrationResult>> MigrateAsync(
        StoryForgeModuleDatabaseDescriptor descriptor,
        StoryForgeDiagnosticsCollector? diagnostics = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        return await CreateCoordinator(diagnostics)
            .MigrateAsync([descriptor], cancellationToken)
            .ConfigureAwait(false);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        SqliteConnection.ClearAllPools();
        try
        {
            if (Directory.Exists(DataDirectory))
            {
                Directory.Delete(DataDirectory, recursive: true);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}

internal static class PersistenceTestSupport
{
    internal static DatabasesStore CreateDatabasesStore(string databasePath)
    {
        var store = new DatabasesStore(databasePath);
        store.Initialize();
        return store;
    }

    internal static DatabasesModuleHandle CreateDatabasesFixture(string prefix = "storyforge-databases") =>
        new(new SqliteTestDatabase(prefix));

    internal static WebhookStore CreateWebhookStore(string databasePath)
    {
        var store = new WebhookStore(databasePath);
        store.Initialize();
        return store;
    }

    internal static void AssertContractsDoNotLeakEfTypes(params Type[] contractTypes)
    {
        var forbidden = new[]
        {
            "Microsoft.EntityFrameworkCore",
            "Microsoft.Data.Sqlite",
            "StoryForge.Data.",
            "StoryForge.Databases.Data.",
        };
        foreach (var contract in contractTypes)
        {
            Assert.True(contract.IsInterface, $"{contract.Name} must be an interface.");
            foreach (var method in contract.GetMethods())
            {
                AssertNoForbidden(method.ReturnType, forbidden, contract.FullName!);
                foreach (var parameter in method.GetParameters())
                {
                    AssertNoForbidden(parameter.ParameterType, forbidden, contract.FullName!);
                }
            }

            foreach (var property in contract.GetProperties())
            {
                AssertNoForbidden(property.PropertyType, forbidden, contract.FullName!);
            }
        }
    }

    private static void AssertNoForbidden(Type type, string[] forbidden, string owner)
    {
        if (type.IsGenericType)
        {
            foreach (var argument in type.GetGenericArguments())
            {
                AssertNoForbidden(argument, forbidden, owner);
            }
        }

        if (type.IsArray)
        {
            AssertNoForbidden(type.GetElementType()!, forbidden, owner);
        }

        var name = type.FullName ?? type.Name;
        Assert.True(
            !forbidden.Any(prefix => name.StartsWith(prefix, StringComparison.Ordinal))
            && !string.Equals(type.Name, "IQueryable", StringComparison.Ordinal)
            && !string.Equals(type.Name, "DbContext", StringComparison.Ordinal),
            $"{owner} exposes forbidden persistence type {name}.");
    }
}

internal sealed class DatabasesModuleHandle : IDisposable
{
    private readonly SqliteTestDatabase _database;

    public DatabasesModuleHandle(SqliteTestDatabase database)
    {
        _database = database;
        Store = PersistenceTestSupport.CreateDatabasesStore(database.DatabasePath);
    }

    public DatabasesStore Store { get; }

    public string DataDirectory => _database.DataDirectory;

    public string DatabasePath => _database.DatabasePath;

    public DatabasesDbContext CreateContext() =>
        DatabasesModuleDatabase.CreateDbContext(_database.DatabasePath);

    public void Dispose() => _database.Dispose();
}

/// <summary>Opt-in PostgreSQL seam for #1193; default CI skips it.</summary>
public sealed class PostgresFactAttribute : FactAttribute
{
    public const string Prefix = "STORYFORGE_TEST_POSTGRES";
    public const string HostVariable = Prefix + "_HOST";
    public const string DatabaseVariable = Prefix + "_DATABASE";
    public const string UsernameVariable = Prefix + "_USERNAME";
    public const string PasswordVariable = Prefix + "_PASSWORD";

    public PostgresFactAttribute()
    {
        if (!PostgresTestEnvironment.IsConfigured)
        {
            Skip = $"Set {HostVariable}, {DatabaseVariable}, {UsernameVariable} and {PasswordVariable} to run optional PostgreSQL provider checks.";
        }
    }
}

internal static class PostgresTestEnvironment
{
    public static bool IsConfigured =>
        !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(PostgresFactAttribute.HostVariable))
        && !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(PostgresFactAttribute.DatabaseVariable))
        && !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(PostgresFactAttribute.UsernameVariable))
        && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(PostgresFactAttribute.PasswordVariable));

    public static StoryForge.Data.PostgreSql.StoryForgePostgreSqlOptions CreateOptions(
        string? searchPath = null)
    {
        var host = Environment.GetEnvironmentVariable(PostgresFactAttribute.HostVariable);
        var database = Environment.GetEnvironmentVariable(PostgresFactAttribute.DatabaseVariable);
        var username = Environment.GetEnvironmentVariable(PostgresFactAttribute.UsernameVariable);
        var password = Environment.GetEnvironmentVariable(PostgresFactAttribute.PasswordVariable);
        if (string.IsNullOrWhiteSpace(host)
            || string.IsNullOrWhiteSpace(database)
            || string.IsNullOrWhiteSpace(username)
            || string.IsNullOrEmpty(password))
        {
            throw new InvalidOperationException("Optional PostgreSQL environment variables are not configured.");
        }

        var port = int.TryParse(
            Environment.GetEnvironmentVariable(PostgresFactAttribute.Prefix + "_PORT"),
            out var parsedPort)
            ? parsedPort
            : 5432;
        var requireTls = string.Equals(
            Environment.GetEnvironmentVariable(PostgresFactAttribute.Prefix + "_TLS"),
            "require",
            StringComparison.OrdinalIgnoreCase);
        return new StoryForge.Data.PostgreSql.StoryForgePostgreSqlOptions(
            host.Trim(),
            port,
            database.Trim(),
            username.Trim(),
            password,
            requireTls,
            searchPath);
    }
}

internal sealed class TempDirectory : IDisposable
{
    public TempDirectory(string prefix = "storyforge-data")
    {
        Path = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(),
            $"{prefix}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try
        {
            if (Directory.Exists(Path))
            {
                Directory.Delete(Path, recursive: true);
            }
        }
        catch (IOException)
        {
        }
    }
}
