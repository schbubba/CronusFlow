using Microsoft.EntityFrameworkCore;

namespace CronusFlow.Data.PostgreSql;

/// <summary>
/// Optional PostgreSQL EF Core provider. Referenced only by host configuration
/// or opt-in tests, never by the default SQLite host composition.
/// </summary>
public sealed class CronusFlowPostgreSqlProvider : ICronusFlowDbContextProvider
{
    private readonly string _connectionString;

    public CronusFlowPostgreSqlProvider(CronusFlowPostgreSqlOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        Options = options;
        _connectionString = options.CreateConnectionString();
    }

    public CronusFlowPostgreSqlOptions Options { get; }

    public CronusFlowDataProvider Provider => CronusFlowDataProvider.PostgreSql;

    internal string CreateConnectionString() => _connectionString;

    public void Configure(
        DbContextOptionsBuilder builder,
        CronusFlowDiagnosticsCollector? diagnostics)
    {
        ArgumentNullException.ThrowIfNull(builder);
        _ = diagnostics;
        builder.UseNpgsql(_connectionString);
    }
}
