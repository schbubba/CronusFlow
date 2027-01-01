using Microsoft.EntityFrameworkCore;
using StoryForge.App.Web;
using StoryForge.Platform;
using StoryForge.Platform.Data;

namespace StoryForge.Tests;

[Collection("EfCorePersistenceSequential")]
public sealed class PlatformBoundaryTests
{
    private static readonly string[] ControlPlaneTables =
    [
        "account_members",
        "account_organizations",
        "account_ownership_transfers",
        "account_role_assignments",
        "customer_accounts",
        "data_export_jobs",
        "data_regions",
        "deletion_jobs",
        "platform_audit_events",
        "platform_operators",
        "platform_role_assignments",
        "provisioning_jobs",
        "storyforge_schema",
        "support_access_grants",
        "tenant_lifecycle_events",
    ];

    [Fact]
    public void Platform_modules_do_not_reference_customer_domain_modules_and_model_is_control_plane_only()
    {
        var domainReferences = typeof(PlatformRules).Assembly
            .GetReferencedAssemblies()
            .Select(item => item.Name)
            .ToArray();
        foreach (var forbidden in new[]
                 {
                     "Microsoft.EntityFrameworkCore",
                     "Microsoft.EntityFrameworkCore.Sqlite",
                     "Microsoft.Data.Sqlite",
                     "StoryForge.Data",
                     "StoryForge.Platform.Data",
                     "StoryForge.Core",
                     "StoryForge.Conductor",
                     "StoryForge.Organization",
                     "StoryForge.Organization.Data",
                     "StoryForge.Workforce",
                     "StoryForge.Workforce.Data",
                     "StoryForge.Reporting",
                     "StoryForge.Reporting.Data",
                     "StoryForge.Calendar",
                     "StoryForge.Email",
                     "StoryForge.Webhooks",
                     "StoryForge.Operations",
                     "StoryForge.Databases",
                     "StoryForge.App",
                 })
        {
            Assert.DoesNotContain(forbidden, domainReferences);
        }

        var dataReferences = typeof(PlatformModuleDatabase).Assembly
            .GetReferencedAssemblies()
            .Select(item => item.Name)
            .ToArray();
        Assert.Contains("StoryForge.Data", dataReferences);
        Assert.Contains("StoryForge.Platform", dataReferences);
        foreach (var forbidden in new[]
                 {
                     "StoryForge.Core",
                     "StoryForge.Conductor",
                     "StoryForge.Organization",
                     "StoryForge.Organization.Data",
                     "StoryForge.Workforce",
                     "StoryForge.Workforce.Data",
                     "StoryForge.Reporting",
                     "StoryForge.Reporting.Data",
                     "StoryForge.Calendar",
                     "StoryForge.Calendar.Data",
                     "StoryForge.Email",
                     "StoryForge.Email.Data",
                     "StoryForge.Webhooks",
                     "StoryForge.Webhooks.Data",
                     "StoryForge.Operations",
                     "StoryForge.Operations.Data",
                     "StoryForge.Databases",
                     "StoryForge.Databases.Data",
                     "StoryForge.App",
                 })
        {
            Assert.DoesNotContain(forbidden, dataReferences);
        }

        var dataAssemblyTypes = typeof(PlatformModuleDatabase).Assembly.GetTypes();
        Assert.Contains(dataAssemblyTypes, type => type == typeof(PlatformDbContext));
        Assert.DoesNotContain(
            dataAssemblyTypes,
            type => typeof(DbContext).IsAssignableFrom(type) && type != typeof(PlatformDbContext));

        using var temp = new SqliteTestDatabase("storyforge-platform-boundary");
        var databasePath = PlatformModuleDatabase.ResolveDatabasePath(temp.DataDirectory);
        using var context = PlatformModuleDatabase.CreateDbContext(databasePath);
        var tables = context.Model.GetEntityTypes()
            .Select(entity => entity.GetTableName())
            .Where(name => name is not null)
            .Select(name => name!)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(ControlPlaneTables, tables);
        Assert.DoesNotContain("organizations", tables);
        Assert.DoesNotContain("org_local", tables);
        Assert.DoesNotContain("projects", tables);
        Assert.DoesNotContain("runs", tables);
        Assert.DoesNotContain("artifacts", tables);
    }

    [Fact]
    public void Platform_module_contracts_are_contract_only_with_explicit_tenant_scope_and_counts()
    {
        var provisioningPort = typeof(IOrganizationProvisioningPort)
            .GetMethods()
            .Single(method => method.Name == nameof(IOrganizationProvisioningPort.EnsureOrganizationAsync));
        var requestType = provisioningPort.GetParameters()
            .Single(parameter => parameter.ParameterType == typeof(OrganizationProvisioningRequest))
            .ParameterType;
        Assert.All(
            requestType.GetProperties(),
            property => Assert.Equal(typeof(string), property.PropertyType));
        Assert.All(
            requestType.GetProperties(),
            property => Assert.DoesNotContain("Entity", property.Name, StringComparison.OrdinalIgnoreCase));

        var hookMethods = typeof(IPlatformModuleHook)
            .GetMethods()
            .Where(method => method.Name is nameof(IPlatformModuleHook.ProvisionAsync) or nameof(IPlatformModuleHook.PurgeAsync))
            .ToArray();
        Assert.Equal(2, hookMethods.Length);
        foreach (var method in hookMethods)
        {
            Assert.Contains(method.GetParameters(), parameter => parameter.ParameterType == typeof(PlatformModuleScope));
            Assert.Contains(method.GetParameters(), parameter => parameter.ParameterType == typeof(string));
        }

        var evidenceProperties = typeof(PlatformModuleOperationEvidence).GetProperties();
        Assert.Contains(evidenceProperties, property => property.Name == nameof(PlatformModuleOperationEvidence.RecordsProcessed)
            && property.PropertyType == typeof(long));
        Assert.Contains(evidenceProperties, property => property.Name == nameof(PlatformModuleOperationEvidence.FailureCode)
            && property.PropertyType == typeof(string));
        Assert.Contains(evidenceProperties, property => property.Name == nameof(PlatformModuleOperationEvidence.Scope)
            && property.PropertyType == typeof(PlatformModuleScope));

        var scopeProperties = typeof(PlatformModuleScope).GetProperties();
        Assert.Equal(
            [nameof(PlatformModuleScope.AccountId), nameof(PlatformModuleScope.OrganizationId)],
            scopeProperties.Select(property => property.Name).OrderBy(name => name).ToArray());

        PersistenceTestSupport.AssertContractsDoNotLeakEfTypes(
            typeof(IOrganizationProvisioningPort),
            typeof(IPlatformModuleHook),
            typeof(IObjectStorage));

        var storageMethods = typeof(IObjectStorage).GetMethods();
        Assert.All(
            storageMethods.Where(method => method.Name is nameof(IObjectStorage.GetAsync)
                or nameof(IObjectStorage.GetMetadataAsync) or nameof(IObjectStorage.DeleteAsync)),
            method => Assert.Contains(method.GetParameters(), parameter => parameter.ParameterType == typeof(ObjectStorageScope)));
        var putRequest = storageMethods
            .Single(method => method.Name == nameof(IObjectStorage.PutAsync))
            .GetParameters()
            .Single(parameter => parameter.ParameterType == typeof(ObjectStoragePutRequest))
            .ParameterType;
        Assert.Contains(
            putRequest.GetProperties(),
            property => property.Name == nameof(ObjectStoragePutRequest.Scope) && property.PropertyType == typeof(ObjectStorageScope));

        var health = new PlatformHealthReport(
            "platform",
            "1",
            true,
            0,
            0,
            0,
            0,
            "us-east-1",
            SharedOrgLocalExposed: false,
            HostedTrafficEnabled: false,
            BillingEnabled: false);
        Assert.False(health.SharedOrgLocalExposed);
        Assert.False(health.HostedTrafficEnabled);
        Assert.False(health.BillingEnabled);
    }

    [Fact]
    public async Task Self_hosted_web_host_starts_without_creating_a_platform_database()
    {
        using var temp = new SqliteTestDatabase("storyforge-self-hosted-platform-regression");
        var data = temp.DataDirectory;
        var root = RepositoryRoot();
        await using (var host = await new WebCommand().StartAsync(new WebCommandOptions
        {
            Host = "127.0.0.1",
            Port = 0,
            DataDirectory = data,
            WorkflowsDirectory = Path.Combine(root, "workflows"),
            UiDirectory = Path.Combine(data, "no-ui"),
        }))
        {
            using var client = host.CreateClient();
            using var response = await client.GetAsync("/api/health");
            response.EnsureSuccessStatusCode();
        }

        Assert.True(File.Exists(Path.Combine(data, "app.db")) || File.Exists(Path.Combine(data, "runs.db")));
        Assert.False(File.Exists(Path.Combine(data, "platform.db")));
        Assert.False(Directory.Exists(Path.Combine(data, "org_local")));
    }

    [Fact]
    public void Self_hosted_web_host_source_does_not_use_control_plane_storage()
    {
        var source = File.ReadAllText(Path.Combine(RepositoryRoot(), "dotnet", "src", "StoryForge.App", "Web", "WebCommand.cs"));
        Assert.DoesNotContain("PlatformModuleDatabase", source, StringComparison.Ordinal);
        Assert.DoesNotContain("platform.db", source, StringComparison.Ordinal);
        Assert.DoesNotContain("org_local", source, StringComparison.Ordinal);
        Assert.DoesNotContain("PlatformControlPlane", source, StringComparison.Ordinal);
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null
            && !File.Exists(Path.Combine(directory.FullName, "AGENTS.md")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("Repository root was not found.");
    }
}
