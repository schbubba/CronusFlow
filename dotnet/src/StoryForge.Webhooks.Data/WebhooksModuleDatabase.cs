using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using StoryForge.Data;

namespace StoryForge.Webhooks.Data;

/// <summary>Host-owned Webhooks module database path, descriptor and schema validation.</summary>
public static class WebhooksModuleDatabase
{
    public const string ModuleName = "webhooks";
    public const string DatabaseFileName = "webhooks.db";
    public const int SchemaVersion = 1;
    public const string TrustedScopeSourceName = "storyforge-host";

    public static TrustedDataScopeSource CreateHostTrustedScopeSource() =>
        StoryForgeTrustedScopes.CreateHostSource(
            TrustedScopeSourceName,
            ["restore", "organization-purge", "recovery", "background-worker"]);

    public static WebhooksDbContext CreateDbContext(string databasePath)
    {
        if (string.IsNullOrWhiteSpace(databasePath))
        {
            throw new ArgumentException("A host-owned database path is required.", nameof(databasePath));
        }

        var builder = new DbContextOptionsBuilder<WebhooksDbContext>();
        StoryForgeDbContextOptions.Apply(builder, databasePath);
        return new WebhooksDbContext(builder.Options);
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
            WebhooksDbContext.SqliteSchemaExtensions,
            cancellationToken);

    private static Task<StoryForgeSchemaValidation> ValidateDescriptorSchemaAsync(
        StoryForgeModuleDbContext context,
        CancellationToken cancellationToken) =>
        StoryForgeSqliteSchema.ValidateAsync(
            context,
            WebhooksSchemaObjects.ValidateAsync,
            cancellationToken);

    public static Task<StoryForgeSchemaValidation> ValidateCurrentSchemaAsync(
        SqliteConnection connection,
        CancellationToken cancellationToken) =>
        WebhooksSchemaObjects.ValidateAsync(connection, cancellationToken);
}
