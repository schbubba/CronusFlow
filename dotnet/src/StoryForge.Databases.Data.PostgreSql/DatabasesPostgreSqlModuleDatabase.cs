using Microsoft.EntityFrameworkCore;
using StoryForge.Data;
using StoryForge.Data.PostgreSql;
using StoryForge.Databases.Data;
using StoryForge.Databases.Data.PostgreSql.Migrations;

namespace StoryForge.Databases.Data.PostgreSql;

/// <summary>
/// Optional PostgreSQL composition for the reference Databases module. The
/// SQLite migration assembly is replaced by the PostgreSQL migration assembly;
/// the EF model and repository contracts stay shared.
/// </summary>
public static class DatabasesPostgreSqlModuleDatabase
{
    public const string ModuleName = DatabasesModuleDatabase.ModuleName;
    public const string MigrationAssembly = "StoryForge.Databases.Data.PostgreSql";
    public const string InitialMigrationId = DatabasesPostgreSqlInitialCreate.MigrationId;

    public static StoryForgePostgreSqlProvider CreateProvider(
        StoryForgePostgreSqlOptions options) =>
        new(options, MigrationAssembly);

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

    public static Task<StoryForgeMigrationResult> MigrateAsync(
        StoryForgePostgreSqlOptions options,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        var provider = CreateProvider(options);
        return StoryForgePostgreSqlMigrationRunner.MigrateAsync(
            provider,
            () => CreateDbContext(provider),
            ModuleName,
            token => DatabasesPostgreSqlSchemaValidator.ValidateAsync(options, token),
            cancellationToken);
    }
}
