using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using CronusFlow.Data;

namespace CronusFlow.Operations.Data;

/// <summary>Host-owned Operations module database path, descriptor and schema validation.</summary>
public static class OperationsModuleDatabase
{
    public const string ModuleName = "operations";
    public const string DatabaseFileName = "operations.db";
    public const int SchemaVersion = 1;
    public const string TrustedScopeSourceName = "storyforge-host";

    public static TrustedDataScopeSource CreateHostTrustedScopeSource() =>
        CronusFlowTrustedScopes.CreateHostSource(
            TrustedScopeSourceName,
            ["restore", "organization-purge", "recovery", "background-worker"]);

    public static OperationsDbContext CreateDbContext(string databasePath)
    {
        if (string.IsNullOrWhiteSpace(databasePath))
        {
            throw new ArgumentException("A host-owned database path is required.", nameof(databasePath));
        }

        var builder = new DbContextOptionsBuilder<OperationsDbContext>();
        CronusFlowDbContextOptions.Apply(builder, databasePath);
        return new OperationsDbContext(builder.Options);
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
            OperationsDbContext.SqliteSchemaExtensions,
            cancellationToken);

    private static Task<CronusFlowSchemaValidation> ValidateDescriptorSchemaAsync(
        CronusFlowModuleDbContext context,
        CancellationToken cancellationToken) =>
        CronusFlowSqliteSchema.ValidateAsync(
            context,
            OperationsSchemaObjects.ValidateAsync,
            cancellationToken);

    public static Task<CronusFlowSchemaValidation> ValidateCurrentSchemaAsync(
        SqliteConnection connection,
        CancellationToken cancellationToken) =>
        OperationsSchemaObjects.ValidateAsync(connection, cancellationToken);
}
