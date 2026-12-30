using Microsoft.EntityFrameworkCore;

namespace StoryForge.Data;

/// <summary>
/// Host-owned optional provider registration seam. Implementations live in
/// separate optional assemblies so the default SQLite install never carries
/// another provider package or connection configuration.
/// </summary>
public interface IStoryForgeDbContextProvider
{
    StoryForgeDataProvider Provider { get; }

    void Configure(
        DbContextOptionsBuilder builder,
        StoryForgeDiagnosticsCollector? diagnostics);
}
