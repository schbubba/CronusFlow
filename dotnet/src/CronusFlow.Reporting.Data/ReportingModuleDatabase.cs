using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using CronusFlow.Data;

namespace CronusFlow.Reporting.Data;

/// <summary>Host-owned Reporting module database path, descriptor and schema validation.</summary>
public static class ReportingModuleDatabase
{
    public const string ModuleName = "reporting";
    public const string DatabaseFileName = "reporting.db";
    public const int SchemaVersion = 1;
    public const string TrustedScopeSourceName = "storyforge-host";

    public static TrustedDataScopeSource CreateHostTrustedScopeSource() =>
        CronusFlowTrustedScopes.CreateHostSource(
            TrustedScopeSourceName,
            ["restore", "organization-purge", "recovery", "background-worker"]);

    public static ReportingDbContext CreateDbContext(string databasePath)
    {
        if (string.IsNullOrWhiteSpace(databasePath))
        {
            throw new ArgumentException("A host-owned database path is required.", nameof(databasePath));
        }

        var builder = new DbContextOptionsBuilder<ReportingDbContext>();
        CronusFlowDbContextOptions.Apply(builder, databasePath);
        return new ReportingDbContext(builder.Options);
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
            ReportingDbContext.SqliteSchemaExtensions,
            cancellationToken);

    private static Task<CronusFlowSchemaValidation> ValidateDescriptorSchemaAsync(
        CronusFlowModuleDbContext context,
        CancellationToken cancellationToken) =>
        CronusFlowSqliteSchema.ValidateAsync(
            context,
            ReportingSchemaObjects.ValidateCurrentAsync,
            cancellationToken);

    public static Task<CronusFlowSchemaValidation> ValidateCurrentSchemaAsync(
        SqliteConnection connection,
        CancellationToken cancellationToken) =>
        ReportingSchemaObjects.ValidateCurrentAsync(connection, cancellationToken);
}
