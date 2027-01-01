using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using CronusFlow.Data;

namespace CronusFlow.Email.Data;

/// <summary>Host-owned Email module database path, descriptor and schema validation.</summary>
public static class EmailModuleDatabase
{
    public const string ModuleName = "email";
    public const string DatabaseFileName = "email.db";
    public const int SchemaVersion = 1;
    public const string TrustedScopeSourceName = "storyforge-host";

    public static TrustedDataScopeSource CreateHostTrustedScopeSource() =>
        CronusFlowTrustedScopes.CreateHostSource(
            TrustedScopeSourceName,
            ["restore", "organization-purge", "recovery", "background-worker"]);

    public static EmailDbContext CreateDbContext(string databasePath)
    {
        if (string.IsNullOrWhiteSpace(databasePath))
        {
            throw new ArgumentException("A host-owned database path is required.", nameof(databasePath));
        }

        var builder = new DbContextOptionsBuilder<EmailDbContext>();
        CronusFlowDbContextOptions.Apply(builder, databasePath);
        return new EmailDbContext(builder.Options);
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
            EmailDbContext.SqliteSchemaExtensions,
            cancellationToken);

    private static Task<CronusFlowSchemaValidation> ValidateDescriptorSchemaAsync(
        CronusFlowModuleDbContext context,
        CancellationToken cancellationToken) =>
        CronusFlowSqliteSchema.ValidateAsync(
            context,
            EmailSchemaObjects.ValidateAsync,
            cancellationToken);

    public static Task<CronusFlowSchemaValidation> ValidateCurrentSchemaAsync(
        SqliteConnection connection,
        CancellationToken cancellationToken) =>
        EmailSchemaObjects.ValidateAsync(connection, cancellationToken);
}
