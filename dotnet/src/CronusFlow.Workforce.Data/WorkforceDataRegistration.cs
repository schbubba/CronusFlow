using Microsoft.Extensions.DependencyInjection;
using CronusFlow.Data;

namespace CronusFlow.Workforce.Data;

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
        services.AddScoped<WorkforcePositionRepository>(provider =>
            new WorkforcePositionRepository(
                provider.GetRequiredService<WorkforceDbContext>()));
        services.AddScoped<IWorkforcePositionRepository>(
            provider => provider.GetRequiredService<WorkforcePositionRepository>());
        services.AddScoped<IWorkforceAssignmentRepository>(
            provider => provider.GetRequiredService<WorkforcePositionRepository>());
        services.AddScoped<IWorkforceReportingRepository>(
            provider => provider.GetRequiredService<WorkforcePositionRepository>());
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
        services.AddScoped<IWorkforcePositionService>(provider =>
            new WorkforcePositionService(
                provider.GetRequiredService<IWorkforcePositionRepository>(),
                provider.GetService<IWorkforceUnitDirectory>(),
                provider.GetRequiredService<IWorkforceJobRepository>()));
        services.AddScoped<IWorkforcePositionAssignmentService>(provider =>
            new WorkforcePositionAssignmentService(
                provider.GetRequiredService<IWorkforceAssignmentRepository>(),
                provider.GetRequiredService<IWorkforcePositionRepository>(),
                provider.GetRequiredService<IWorkforceMemberRepository>(),
                provider.GetRequiredService<IWorkforceAgentRepository>()));
        services.AddScoped<IWorkforceMemberReportingService>(provider =>
            new WorkforceMemberReportingService(
                provider.GetRequiredService<IWorkforceReportingRepository>(),
                provider.GetRequiredService<IWorkforcePositionRepository>(),
                provider.GetRequiredService<IWorkforceMemberRepository>(),
                provider.GetRequiredService<IWorkforceAgentRepository>()));
        return services;
    }
}
