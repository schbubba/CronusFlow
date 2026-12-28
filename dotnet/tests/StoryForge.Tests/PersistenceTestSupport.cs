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
    public const string ConnectionVariable = "STORYFORGE_TEST_POSTGRES";
    public const string DatabaseVariable = "STORYFORGE_TEST_POSTGRES_DATABASE";

    public PostgresFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(ConnectionVariable))
            || string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(DatabaseVariable)))
        {
            Skip = $"Set {ConnectionVariable} and {DatabaseVariable} to run optional PostgreSQL checks.";
        }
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
