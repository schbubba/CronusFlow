using Microsoft.EntityFrameworkCore;
using Npgsql;
using CronusFlow.Data;
using CronusFlow.Data.PostgreSql;
using CronusFlow.Databases.Data;

namespace CronusFlow.Databases.Data.PostgreSql;

/// <summary>
/// Optional PostgreSQL composition for the reference Databases module. The
/// EF model and repository contracts stay shared, while PostgreSQL-specific
/// check constraints, indexes and trigger functions are applied by the
/// provider-specific schema extension hook.
/// </summary>
public static class DatabasesPostgreSqlModuleDatabase
{
    public const string ModuleName = DatabasesModuleDatabase.ModuleName;
    public const int SchemaVersion = DatabasesModuleDatabase.SchemaVersion;

    public static CronusFlowPostgreSqlProvider CreateProvider(
        CronusFlowPostgreSqlOptions options) =>
        new(options);

    public static DatabasesDbContext CreateDbContext(
        CronusFlowPostgreSqlProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        var builder = new DbContextOptionsBuilder<DatabasesDbContext>();
        CronusFlowDbContextOptions.Apply(builder, provider);
        return new DatabasesDbContext(builder.Options);
    }

    public static DatabasesDbContext CreateDbContext(
        CronusFlowPostgreSqlOptions options) =>
        CreateDbContext(CreateProvider(options));

    public static CronusFlowModuleSchemaDescriptor CreateDescriptor(
        CronusFlowPostgreSqlProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        return new CronusFlowModuleSchemaDescriptor(
            ModuleName,
            fileName: null,
            SchemaVersion,
            CronusFlowDataProvider.PostgreSql,
            _ => CreateDbContext(provider),
            ApplySchemaExtensionsAsync,
            ValidateDescriptorSchemaAsync);
    }

    public static Task<CronusFlowSchemaInitializationResult> InitializeAsync(
        CronusFlowPostgreSqlOptions options,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        var provider = CreateProvider(options);
        return CronusFlowPostgreSqlSchemaRunner.InitializeAsync(
            provider,
            CreateDescriptor(provider),
            cancellationToken);
    }

    public static Task<CronusFlowSchemaInitializationResult> InitializeAsync(
        CronusFlowPostgreSqlProvider provider,
        CancellationToken cancellationToken) =>
        CronusFlowPostgreSqlSchemaRunner.InitializeAsync(
            provider,
            CreateDescriptor(provider),
            cancellationToken);

    public static Task ValidateAsync(
        CronusFlowPostgreSqlOptions options,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        var provider = CreateProvider(options);
        return CronusFlowPostgreSqlSchemaRunner.ValidateAsync(
            provider,
            CreateDescriptor(provider),
            cancellationToken);
    }

    private static async Task ApplySchemaExtensionsAsync(
        CronusFlowModuleDbContext context,
        CancellationToken cancellationToken)
    {
        await context.Database.ExecuteSqlRawAsync(
                DatabasesPostgreSqlSchemaObjects.PostgreSqlIndexesSql,
                cancellationToken)
            .ConfigureAwait(false);
        await context.Database.ExecuteSqlRawAsync(
                DatabasesPostgreSqlSchemaObjects.AllFunctionsSql,
                cancellationToken)
            .ConfigureAwait(false);
        await context.Database.ExecuteSqlRawAsync(
                DatabasesPostgreSqlSchemaObjects.AllTriggersSql,
                cancellationToken)
            .ConfigureAwait(false);
    }

    private static async Task<CronusFlowSchemaValidation> ValidateDescriptorSchemaAsync(
        CronusFlowModuleDbContext context,
        CancellationToken cancellationToken)
    {
        if (context.Database.GetDbConnection() is not NpgsqlConnection connection)
        {
            return CronusFlowSchemaValidation.Fail("The module database is not a PostgreSQL connection.");
        }

        if (connection.State != System.Data.ConnectionState.Open)
        {
            await context.Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        }

        return await DatabasesPostgreSqlSchemaValidator
            .ValidateAsync(connection, cancellationToken)
            .ConfigureAwait(false);
    }
}
