using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using StoryForge.Data;

namespace StoryForge.Operations.Data;

/// <summary>Host-owned Operations module database path, descriptor and schema validation.</summary>
public static class OperationsModuleDatabase
{
    public const string ModuleName = "operations";
    public const string DatabaseFileName = "operations.db";
    public const int SchemaVersion = 1;
    public const string TrustedScopeSourceName = "storyforge-host";

    public static TrustedDataScopeSource CreateHostTrustedScopeSource() =>
        StoryForgeTrustedScopes.CreateHostSource(
            TrustedScopeSourceName,
            ["restore", "organization-purge", "recovery", "background-worker"]);

    public static OperationsDbContext CreateDbContext(string databasePath)
    {
        if (string.IsNullOrWhiteSpace(databasePath))
        {
            throw new ArgumentException("A host-owned database path is required.", nameof(databasePath));
        }

        var builder = new DbContextOptionsBuilder<OperationsDbContext>();
        StoryForgeDbContextOptions.Apply(builder, databasePath);
        return new OperationsDbContext(builder.Options);
    }

    public static StoryForgeModuleSchemaDescriptor CreateDescriptor() =>
        new(
            ModuleName,
            DatabaseFileName,
            SchemaVersion,
            StoryForgeDataProvider.Sqlite,
            path => CreateDbContext(path),
            ApplySchemaExtensionsAsync,
            ValidateDescriptorSchemaAsync);

    private static Task ApplySchemaExtensionsAsync(
        StoryForgeModuleDbContext context,
        CancellationToken cancellationToken) =>
        StoryForgeSqliteSchema.ApplyExtensionsAsync(
            context,
            OperationsDbContext.SqliteSchemaExtensions,
            cancellationToken);

    private static Task<StoryForgeSchemaValidation> ValidateDescriptorSchemaAsync(
        StoryForgeModuleDbContext context,
        CancellationToken cancellationToken) =>
        StoryForgeSqliteSchema.ValidateAsync(
            context,
            OperationsSchemaObjects.ValidateAsync,
            cancellationToken);

    public static Task<StoryForgeSchemaValidation> ValidateCurrentSchemaAsync(
        SqliteConnection connection,
        CancellationToken cancellationToken) =>
        OperationsSchemaObjects.ValidateAsync(connection, cancellationToken);
}
