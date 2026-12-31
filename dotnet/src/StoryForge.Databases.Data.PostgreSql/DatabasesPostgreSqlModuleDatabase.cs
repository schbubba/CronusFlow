using Microsoft.EntityFrameworkCore;
using Npgsql;
using StoryForge.Data;
using StoryForge.Data.PostgreSql;
using StoryForge.Databases.Data;

namespace StoryForge.Databases.Data.PostgreSql;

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

    public static StoryForgePostgreSqlProvider CreateProvider(
        StoryForgePostgreSqlOptions options) =>
        new(options);

    public static DatabasesDbContext CreateDbContext(
        StoryForgePostgreSqlProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        var builder = new DbContextOptionsBuilder<DatabasesDbContext>();
        StoryForgeDbContextOptions.Apply(builder, provider);
        return new DatabasesDbContext(builder.Options);
    }

    public static DatabasesDbContext CreateDbContext(
        StoryForgePostgreSqlOptions options) =>
        CreateDbContext(CreateProvider(options));

    public static StoryForgeModuleSchemaDescriptor CreateDescriptor(
        StoryForgePostgreSqlProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        return new StoryForgeModuleSchemaDescriptor(
            ModuleName,
            fileName: null,
            SchemaVersion,
            StoryForgeDataProvider.PostgreSql,
            _ => CreateDbContext(provider),
            ApplySchemaExtensionsAsync,
            ValidateDescriptorSchemaAsync);
    }

    public static Task<StoryForgeSchemaInitializationResult> InitializeAsync(
        StoryForgePostgreSqlOptions options,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        var provider = CreateProvider(options);
        return StoryForgePostgreSqlSchemaRunner.InitializeAsync(
            provider,
            CreateDescriptor(provider),
            cancellationToken);
    }

    public static Task<StoryForgeSchemaInitializationResult> InitializeAsync(
        StoryForgePostgreSqlProvider provider,
        CancellationToken cancellationToken) =>
        StoryForgePostgreSqlSchemaRunner.InitializeAsync(
            provider,
            CreateDescriptor(provider),
            cancellationToken);

    public static Task ValidateAsync(
        StoryForgePostgreSqlOptions options,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        var provider = CreateProvider(options);
        return StoryForgePostgreSqlSchemaRunner.ValidateAsync(
            provider,
            CreateDescriptor(provider),
            cancellationToken);
    }

    private static async Task ApplySchemaExtensionsAsync(
        StoryForgeModuleDbContext context,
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

    private static async Task<StoryForgeSchemaValidation> ValidateDescriptorSchemaAsync(
        StoryForgeModuleDbContext context,
        CancellationToken cancellationToken)
    {
        if (context.Database.GetDbConnection() is not NpgsqlConnection connection)
        {
            return StoryForgeSchemaValidation.Fail("The module database is not a PostgreSQL connection.");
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
