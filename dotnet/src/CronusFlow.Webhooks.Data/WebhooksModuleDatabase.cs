using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using CronusFlow.Data;

namespace CronusFlow.Webhooks.Data;

/// <summary>Host-owned Webhooks module database path, descriptor and schema validation.</summary>
public static class WebhooksModuleDatabase
{
    public const string ModuleName = "webhooks";
    public const string DatabaseFileName = "webhooks.db";
    public const int SchemaVersion = 1;
    public const string TrustedScopeSourceName = "storyforge-host";

    public static TrustedDataScopeSource CreateHostTrustedScopeSource() =>
        CronusFlowTrustedScopes.CreateHostSource(
            TrustedScopeSourceName,
            ["restore", "organization-purge", "recovery", "background-worker"]);

    public static WebhooksDbContext CreateDbContext(string databasePath)
    {
        if (string.IsNullOrWhiteSpace(databasePath))
        {
            throw new ArgumentException("A host-owned database path is required.", nameof(databasePath));
        }

        var builder = new DbContextOptionsBuilder<WebhooksDbContext>();
        CronusFlowDbContextOptions.Apply(builder, databasePath);
        return new WebhooksDbContext(builder.Options);
    }

    public static CronusFlowModuleSchemaDescriptor CreateDescriptor() =>
        new(
            ModuleName,
            DatabaseFileName,
            SchemaVersion,
            CronusFlowDataProvider.Sqlite,
            path => CreateDbContext(path),
            ApplySchemaExtensionsAsync,
            ValidateDescriptorSchemaAsync);

    private static Task ApplySchemaExtensionsAsync(
        CronusFlowModuleDbContext context,
        CancellationToken cancellationToken) =>
        CronusFlowSqliteSchema.ApplyExtensionsAsync(
            context,
            WebhooksDbContext.SqliteSchemaExtensions,
            cancellationToken);

    private static Task<CronusFlowSchemaValidation> ValidateDescriptorSchemaAsync(
        CronusFlowModuleDbContext context,
        CancellationToken cancellationToken) =>
        CronusFlowSqliteSchema.ValidateAsync(
            context,
            WebhooksSchemaObjects.ValidateAsync,
            cancellationToken);

    public static Task<CronusFlowSchemaValidation> ValidateCurrentSchemaAsync(
        SqliteConnection connection,
        CancellationToken cancellationToken) =>
        WebhooksSchemaObjects.ValidateAsync(connection, cancellationToken);
}
