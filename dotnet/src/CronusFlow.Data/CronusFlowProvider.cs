using Microsoft.EntityFrameworkCore;

namespace CronusFlow.Data;

/// <summary>
/// Host-owned optional provider registration seam. Implementations live in
/// separate optional assemblies so the default SQLite install never carries
/// another provider package or connection configuration.
/// </summary>
public interface ICronusFlowDbContextProvider
{
    CronusFlowDataProvider Provider { get; }

    void Configure(
        DbContextOptionsBuilder builder,
        CronusFlowDiagnosticsCollector? diagnostics);
}
