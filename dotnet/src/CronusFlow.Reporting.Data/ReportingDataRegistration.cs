using Microsoft.Extensions.DependencyInjection;
using CronusFlow.Data;

namespace CronusFlow.Reporting.Data;

/// <summary>Host composition registration for the Reporting module data layer.</summary>
public static class ReportingDataRegistration
{
    public static IServiceCollection AddReportingData(
        this IServiceCollection services,
        string databasePath)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (string.IsNullOrWhiteSpace(databasePath))
        {
            throw new ArgumentException("A host-owned database path is required.", nameof(databasePath));
        }

        var fullPath = Path.GetFullPath(databasePath);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        var trustedScopes = ReportingModuleDatabase.CreateHostTrustedScopeSource();
        services.AddSingleton(trustedScopes);
        services.AddScoped<ReportingDbContext>(_ => ReportingModuleDatabase.CreateDbContext(fullPath));
        services.AddScoped<ReportingRepository>();
        services.AddScoped<IReportingDefinitionsRepository>(
            provider => provider.GetRequiredService<ReportingRepository>());
        services.AddScoped<IReportingGenerationRepository>(
            provider => provider.GetRequiredService<ReportingRepository>());
        services.AddScoped<IReportingReadQueries>(
            provider => provider.GetRequiredService<ReportingRepository>());
        services.AddScoped<IReportingTransactionRunner>(
            _ => new ReportingTransactionRunner(fullPath));
        services.AddSingleton<IReportingStore>(_ => new ReportingStore(fullPath));
        return services;
    }
}
