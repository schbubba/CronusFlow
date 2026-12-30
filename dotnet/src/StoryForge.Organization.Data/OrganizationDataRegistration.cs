using Microsoft.Extensions.DependencyInjection;
using StoryForge.Data;

namespace StoryForge.Organization.Data;

/// <summary>Host composition registration for the Organization module data layer.</summary>
public static class OrganizationDataRegistration
{
    public static IServiceCollection AddOrganizationData(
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
        var trustedScopes = OrganizationModuleDatabase.CreateHostTrustedScopeSource();

        services.AddSingleton(trustedScopes);
        services.AddScoped<OrganizationDbContext>(_ => OrganizationModuleDatabase.CreateDbContext(fullPath));
        services.AddScoped<OrganizationRepository>();
        services.AddScoped<IOrganizationRepository>(
            provider => provider.GetRequiredService<OrganizationRepository>());
        services.AddScoped<IOrganizationAdministrationRepository>(
            provider => provider.GetRequiredService<OrganizationRepository>());
        services.AddScoped<OrganizationStructureRepository>();
        services.AddScoped<IOrganizationUnitRepository>(
            provider => provider.GetRequiredService<OrganizationStructureRepository>());
        services.AddScoped<IOrganizationRelationshipRepository>(
            provider => provider.GetRequiredService<OrganizationStructureRepository>());
        services.AddScoped<OrganizationGovernanceRepository>();
        services.AddScoped<IOrganizationGovernanceRepository>(
            provider => provider.GetRequiredService<OrganizationGovernanceRepository>());
        services.AddScoped<IOrganizationStructureTransactionRunner,
            OrganizationStructureTransactionRunner>();
        services.AddSingleton<IOrganizationUnitArchivePreCheck,
            AllowAllOrganizationUnitArchivePreCheck>();
        services.AddScoped<IOrganizationUnitService>(provider =>
            new OrganizationUnitService(
                provider.GetRequiredService<IOrganizationUnitRepository>(),
                provider.GetService<IOrganizationUnitArchivePreCheck>()));
        services.AddScoped<IOrganizationRelationshipService>(provider =>
            new OrganizationRelationshipService(
                provider.GetRequiredService<IOrganizationRelationshipRepository>()));
        services.AddScoped<IOrganizationGovernanceService>(provider =>
            new OrganizationGovernanceService(
                provider.GetRequiredService<IOrganizationGovernanceRepository>(),
                provider.GetService<IOrganizationWorkforceDirectory>()));
        return services;
    }
}
