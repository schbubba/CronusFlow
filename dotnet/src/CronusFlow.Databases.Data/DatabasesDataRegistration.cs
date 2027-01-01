using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using CronusFlow.Data;

namespace CronusFlow.Databases.Data;

/// <summary>Host composition registration for the Databases module data layer.</summary>
public static class DatabasesDataRegistration
{
    public static IServiceCollection AddDatabasesData(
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
        var trustedScopes = DatabasesModuleDatabase.CreateHostTrustedScopeSource();

        services.AddSingleton(trustedScopes);
        services.AddScoped<DatabasesDbContext>(_ => DatabasesModuleDatabase.CreateDbContext(fullPath));
        services.AddScoped<DatabasesRepository>();
        services.AddScoped<IDatabasesConnectionRepository>(
            provider => provider.GetRequiredService<DatabasesRepository>());
        services.AddScoped<IDatabasesSavedQueryRepository>(
            provider => provider.GetRequiredService<DatabasesRepository>());
        services.AddScoped<IDatabasesIdempotencyRepository>(
            provider => provider.GetRequiredService<DatabasesRepository>());
        services.AddScoped<IDatabasesAdministrationRepository>(
            provider => provider.GetRequiredService<DatabasesRepository>());
        services.AddScoped<IDatabasesReadQueries, DatabasesReadQueries>();
        services.AddScoped<IDatabasesTransactionRunner, DatabasesTransactionRunner>();
        services.AddSingleton<IDatabasesStore>(_ => new DatabasesStore(fullPath));
        return services;
    }
}
