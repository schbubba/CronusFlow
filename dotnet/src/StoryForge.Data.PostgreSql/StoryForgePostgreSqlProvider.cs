using Microsoft.EntityFrameworkCore;
using Npgsql.EntityFrameworkCore.PostgreSQL.Infrastructure;

namespace StoryForge.Data.PostgreSql;

/// <summary>
/// Optional PostgreSQL EF Core provider. Referenced only by host configuration
/// or opt-in tests, never by the default SQLite host composition.
/// </summary>
public sealed class StoryForgePostgreSqlProvider : IStoryForgeDbContextProvider
{
    private readonly string _connectionString;
    private readonly string? _migrationsAssembly;

    public StoryForgePostgreSqlProvider(
        StoryForgePostgreSqlOptions options,
        string? migrationsAssembly = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (migrationsAssembly is not null && string.IsNullOrWhiteSpace(migrationsAssembly))
        {
            throw new ArgumentException("A non-empty migration assembly name is required.", nameof(migrationsAssembly));
        }

        Options = options;
        _connectionString = options.CreateConnectionString();
        _migrationsAssembly = migrationsAssembly;
    }

    public StoryForgePostgreSqlOptions Options { get; }

    public StoryForgeDataProvider Provider => StoryForgeDataProvider.PostgreSql;

    internal string CreateConnectionString() => _connectionString;

    public void Configure(
        DbContextOptionsBuilder builder,
        StoryForgeDiagnosticsCollector? diagnostics)
    {
        ArgumentNullException.ThrowIfNull(builder);
        _ = diagnostics;
        builder.UseNpgsql(
            _connectionString,
            ConfigureNpgsql);
    }

    private void ConfigureNpgsql(NpgsqlDbContextOptionsBuilder npgsql)
    {
        if (!string.IsNullOrWhiteSpace(_migrationsAssembly))
        {
            npgsql.MigrationsAssembly(_migrationsAssembly);
        }
    }
}
