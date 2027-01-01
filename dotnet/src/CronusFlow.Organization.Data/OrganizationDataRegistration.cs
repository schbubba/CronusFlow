using Microsoft.Extensions.DependencyInjection;
using CronusFlow.Data;

namespace CronusFlow.Organization.Data;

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
        services.AddScoped<OrganizationTemplateRepository>();
        services.AddScoped<IOrganizationTemplateRepository>(
            provider => provider.GetRequiredService<OrganizationTemplateRepository>());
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
        services.AddScoped<IOrganizationTemplateService>(provider =>
            new OrganizationTemplateService(
                provider.GetRequiredService<IOrganizationTemplateRepository>(),
                provider.GetService<IOrganizationTemplateReferenceDirectory>()));
        services.AddScoped<IOrganizationTemplateInstantiationService>(provider =>
            new OrganizationTemplateInstantiationService(
                provider.GetRequiredService<IOrganizationTemplateRepository>(),
                provider.GetRequiredService<IOrganizationUnitService>(),
                provider.GetRequiredService<IOrganizationGovernanceService>(),
                provider.GetService<IOrganizationTemplateWorkforceTarget>(),
                provider.GetService<IOrganizationTemplateReferenceDirectory>()));
        services.AddScoped<IOrganizationTemplateAdoptionService>(provider =>
            new OrganizationTemplateAdoptionService(
                provider.GetRequiredService<IOrganizationTemplateRepository>(),
                provider.GetRequiredService<IOrganizationUnitService>(),
                provider.GetRequiredService<IOrganizationGovernanceService>(),
                provider.GetService<IOrganizationTemplateWorkforceTarget>(),
                provider.GetService<IOrganizationTemplateReferenceDirectory>()));
        return services;
    }
}
