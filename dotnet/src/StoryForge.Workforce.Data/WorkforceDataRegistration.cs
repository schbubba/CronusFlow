using Microsoft.Extensions.DependencyInjection;
using StoryForge.Data;

namespace StoryForge.Workforce.Data;

/// <summary>Host composition registration for the Workforce module data layer.</summary>
public static class WorkforceDataRegistration
{
    public static IServiceCollection AddWorkforceData(
        this IServiceCollection services,
        string databasePath,
        IWorkforceAuditSink? auditSink = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (string.IsNullOrWhiteSpace(databasePath))
        {
            throw new ArgumentException("A host-owned database path is required.", nameof(databasePath));
        }

        var fullPath = Path.GetFullPath(databasePath);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        services.AddScoped<WorkforceDbContext>(_ => WorkforceModuleDatabase.CreateDbContext(fullPath));
        services.AddScoped<WorkforceRepository>(provider =>
            new WorkforceRepository(
                provider.GetRequiredService<WorkforceDbContext>(),
                WorkforceModuleDatabase.CreateHostTrustedScopeSource()));
        services.AddScoped<IWorkforceMemberRepository>(
            provider => provider.GetRequiredService<WorkforceRepository>());
        services.AddScoped<IWorkforceAgentRepository>(
            provider => provider.GetRequiredService<WorkforceRepository>());
        services.AddScoped<IWorkforceJobRepository>(
            provider => provider.GetRequiredService<WorkforceRepository>());
        services.AddScoped<IWorkforceMemberService>(provider =>
            new WorkforceMemberService(
                provider.GetRequiredService<IWorkforceMemberRepository>(),
                auditSink: auditSink));
        services.AddScoped<IWorkforceAgentService>(provider =>
            new WorkforceAgentService(
                provider.GetRequiredService<IWorkforceAgentRepository>()));
        services.AddScoped<IWorkforceJobService>(provider =>
            new WorkforceJobService(
                provider.GetRequiredService<IWorkforceJobRepository>()));
        return services;
    }
}
