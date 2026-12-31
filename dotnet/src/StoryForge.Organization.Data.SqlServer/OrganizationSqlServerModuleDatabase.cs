using System.Data;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using StoryForge.Data;

namespace StoryForge.Organization.Data.SqlServer;

/// <summary>Host-owned SQL Server Organization module schema path.</summary>
public static class OrganizationSqlServerModuleDatabase
{
    public const string ModuleName = OrganizationModuleDatabase.ModuleName;
    public const int SchemaVersion = OrganizationModuleDatabase.SchemaVersion;

    public static OrganizationDbContext CreateDbContext(OrganizationSqlServerProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        var builder = new DbContextOptionsBuilder<OrganizationDbContext>();
        StoryForgeDbContextOptions.Apply(builder, provider);
        return new OrganizationDbContext(builder.Options);
    }

    public static OrganizationDbContext CreateDbContext(OrganizationSqlServerOptions options) =>
        CreateDbContext(new OrganizationSqlServerProvider(options));

    public static StoryForgeModuleSchemaDescriptor CreateDescriptor(
        OrganizationSqlServerProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        return new StoryForgeModuleSchemaDescriptor(
            ModuleName,
            fileName: null,
            SchemaVersion,
            StoryForgeDataProvider.SqlServer,
            _ => CreateDbContext(provider),
            ApplySchemaExtensionsAsync,
            (context, cancellationToken) =>
                OrganizationSqlServerSchemaValidator.ValidateAsync(context, cancellationToken));
    }

    public static Task<StoryForgeSchemaInitializationResult> InitializeAsync(
        OrganizationSqlServerOptions options,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        var provider = new OrganizationSqlServerProvider(options);
        return OrganizationSqlServerSchemaRunner.InitializeAsync(
            provider,
            CreateDescriptor(provider),
            cancellationToken);
    }

    public static async Task<StoryForgeSchemaValidation> ValidateCurrentSchemaAsync(
        OrganizationSqlServerOptions options,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        using var context = CreateDbContext(new OrganizationSqlServerProvider(options));
        await context.Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await OrganizationSqlServerSchemaValidator
                .ValidateAsync(context, cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            await context.Database.CloseConnectionAsync().ConfigureAwait(false);
        }
    }

    internal static async Task ApplySchemaExtensionsAsync(
        StoryForgeModuleDbContext context,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        foreach (var trigger in OrganizationSqlServerSchemaObjects.Triggers)
        {
            try
            {
                await context.Database.ExecuteSqlRawAsync(trigger.Sql, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (SqlException exception)
            {
                throw new StoryForgeSchemaException(
                    $"Failed to create trigger '{trigger.Name}': {exception.Message}",
                    "schema_initialization_failed");
            }
        }

        try
        {
            var directTenantTables = context.Model.GetEntityTypes()
                .Where(entityType => entityType.GetTableName() is not null)
                .Where(entityType => entityType.GetProperties().Any(property =>
                    !property.IsNullable
                    && string.Equals(
                        property.GetColumnName(),
                        "organization_id",
                        StringComparison.OrdinalIgnoreCase)))
                .Select(entityType => entityType.GetTableName()!)
                .OrderBy(table => table, StringComparer.Ordinal)
                .ToArray();
            await context.Database
                .ExecuteSqlRawAsync(OrganizationSqlServerSchemaObjects.PredicateFunctionSql, cancellationToken)
                .ConfigureAwait(false);
            await context.Database
                .ExecuteSqlRawAsync(OrganizationSqlServerSchemaObjects.DropTenantPolicySql, cancellationToken)
                .ConfigureAwait(false);
            await context.Database
                .ExecuteSqlRawAsync(
                    OrganizationSqlServerSchemaObjects.BuildTenantPolicySql(directTenantTables),
                    cancellationToken)
                .ConfigureAwait(false);
        }
        catch (SqlException exception)
        {
            throw new StoryForgeSchemaException(
                $"Failed to create the tenant isolation policy: {exception.Message}",
                "schema_initialization_failed");
        }
    }
}
