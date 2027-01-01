using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using StoryForge.Data;

namespace StoryForge.Platform.Data;

public static class PlatformModuleDatabase
{
    public const string ModuleName = "platform";
    public const string DatabaseFileName = "platform.db";
    public const int SchemaVersion = 1;
    public const string TrustedScopeSourceName = "storyforge-platform-host";
    public const string TrustedScopeName = "platform-control-plane";

    public static TrustedDataScopeSource CreatePlatformTrustedScopeSource() =>
        StoryForgeTrustedScopes.CreateHostSource(
            TrustedScopeSourceName,
            [TrustedScopeName]);

    public static PlatformDbContext CreateDbContext(string databasePath)
    {
        if (string.IsNullOrWhiteSpace(databasePath))
        {
            throw new ArgumentException("A host-owned database path is required.", nameof(databasePath));
        }

        var builder = new DbContextOptionsBuilder<PlatformDbContext>();
        StoryForgeDbContextOptions.Apply(builder, databasePath);
        return new PlatformDbContext(builder.Options);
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
            PlatformDbContext.SqliteSchemaExtensions,
            cancellationToken);

    private static Task<StoryForgeSchemaValidation> ValidateDescriptorSchemaAsync(
        StoryForgeModuleDbContext context,
        CancellationToken cancellationToken) =>
        StoryForgeSqliteSchema.ValidateAsync(
            context,
            PlatformSchemaObjects.ValidateAsync,
            cancellationToken);

    public static Task<StoryForgeSchemaValidation> ValidateCurrentSchemaAsync(
        SqliteConnection connection,
        CancellationToken cancellationToken) =>
        PlatformSchemaObjects.ValidateAsync(connection, cancellationToken);

    public static string ResolveDatabasePath(string hostedDataDirectory)
    {
        if (string.IsNullOrWhiteSpace(hostedDataDirectory))
        {
            throw new PlatformValidationException("A hosted data directory is required.");
        }

        var directory = Path.GetFullPath(hostedDataDirectory);
        return Path.Combine(directory, DatabaseFileName);
    }
}
