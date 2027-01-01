using System.Data;
using System.Globalization;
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

    public static async Task ProvisionRolesAsync(
        OrganizationSqlServerOptions options,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        using var context = CreateDbContext(new OrganizationSqlServerProvider(options));
        await context.Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var connection = (SqlConnection)context.Database.GetDbConnection();
            if (!await OrganizationSqlServerRoleProvisioning
                    .IsOwnerOrMigrationAsync(connection, null, cancellationToken)
                    .ConfigureAwait(false))
            {
                throw new StoryForgeSchemaException(
                    "Only the owner/migration role can provision Organization SQL Server roles and permissions.",
                    "schema_permission_denied");
            }

            await using var tableCheck = connection.CreateCommand();
            tableCheck.CommandText =
                "SELECT CASE WHEN OBJECT_ID(N'dbo.organizations', N'U') IS NOT NULL THEN 1 ELSE 0 END;";
            var tablesExist = Convert.ToInt32(
                await tableCheck.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false),
                CultureInfo.InvariantCulture) == 1;
            try
            {
                await OrganizationSqlServerRoleProvisioning
                    .ApplyAsync(context, tablesExist, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (SqlException exception)
            {
                throw new StoryForgeSchemaException(
                    $"Failed to provision Organization SQL Server roles or permissions: {exception.Message}",
                    "schema_initialization_failed");
            }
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
        try
        {
            await OrganizationSqlServerRoleProvisioning
                .ApplyAsync(context, includeTablePermissions: false, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (SqlException exception)
        {
            throw new StoryForgeSchemaException(
                $"Failed to create the Organization SQL Server roles: {exception.Message}",
                "schema_initialization_failed");
        }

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
            var directTenantTables = OrganizationSqlServerRoleProvisioning
                .GetTenantTables(context.Model);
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
            await context.Database
                .ExecuteSqlRawAsync(
                    OrganizationSqlServerRoleProvisioning.BuildDataPermissionsSql(
                        directTenantTables,
                        OrganizationSqlServerSchemaObjects.PlatformTemplateTables),
                    cancellationToken)
                .ConfigureAwait(false);
        }
        catch (SqlException exception)
        {
            throw new StoryForgeSchemaException(
                $"Failed to create the tenant isolation policy or role permissions: {exception.Message}",
                "schema_initialization_failed");
        }
    }
}
