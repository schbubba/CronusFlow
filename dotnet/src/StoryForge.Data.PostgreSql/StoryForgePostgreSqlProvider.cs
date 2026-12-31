using Microsoft.EntityFrameworkCore;

namespace StoryForge.Data.PostgreSql;

/// <summary>
/// Optional PostgreSQL EF Core provider. Referenced only by host configuration
/// or opt-in tests, never by the default SQLite host composition.
/// </summary>
public sealed class StoryForgePostgreSqlProvider : IStoryForgeDbContextProvider
{
    private readonly string _connectionString;

    public StoryForgePostgreSqlProvider(StoryForgePostgreSqlOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        Options = options;
        _connectionString = options.CreateConnectionString();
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
        builder.UseNpgsql(_connectionString);
    }
}
