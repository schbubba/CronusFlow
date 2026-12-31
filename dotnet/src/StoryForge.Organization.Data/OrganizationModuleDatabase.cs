using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using StoryForge.Data;

namespace StoryForge.Organization.Data;

/// <summary>Host-owned Organization module database path, descriptor and schema validation.</summary>
public static class OrganizationModuleDatabase
{
    public const string ModuleName = "organization";
    public const string DatabaseFileName = "organization.db";
    public const int SchemaVersion = 1;
    public const string TrustedScopeSourceName = "storyforge-host";

    public static TrustedDataScopeSource CreateHostTrustedScopeSource() =>
        StoryForgeTrustedScopes.CreateHostSource(
            TrustedScopeSourceName,
            ["restore", "organization-purge", "recovery", "background-worker"]);

    public static OrganizationDbContext CreateDbContext(string databasePath)
    {
        if (string.IsNullOrWhiteSpace(databasePath))
        {
            throw new ArgumentException("A host-owned database path is required.", nameof(databasePath));
        }

        var builder = new DbContextOptionsBuilder<OrganizationDbContext>();
        StoryForgeDbContextOptions.Apply(builder, databasePath);
        return new OrganizationDbContext(builder.Options);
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
            OrganizationDbContext.SqliteSchemaExtensions,
            cancellationToken);

    private static Task<StoryForgeSchemaValidation> ValidateDescriptorSchemaAsync(
        StoryForgeModuleDbContext context,
        CancellationToken cancellationToken) =>
        StoryForgeSqliteSchema.ValidateAsync(
            context,
            OrganizationSchemaObjects.ValidateAsync,
            cancellationToken);

    public static Task<StoryForgeSchemaValidation> ValidateCurrentSchemaAsync(
        SqliteConnection connection,
        CancellationToken cancellationToken) =>
        OrganizationSchemaObjects.ValidateAsync(connection, cancellationToken);

    /// <summary>Removes every organization registry row during an owner reset.</summary>
    public static async Task<int> PurgeAllDataAsync(
        string databasePath,
        CancellationToken cancellationToken)
    {
        // The owner reset is the only operation that removes history rows.
        await SetUnitHistoryDeleteTriggerAsync(
                databasePath,
                enabled: false,
                cancellationToken)
            .ConfigureAwait(false);
        await SetTemplateImmutabilityTriggersAsync(
                databasePath,
                enabled: false,
                cancellationToken)
            .ConfigureAwait(false);
        try
        {
            using var context = CreateDbContext(databasePath);
            var repository = new OrganizationRepository(context, CreateHostTrustedScopeSource());
            return await repository.PurgeAllDataAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            await SetTemplateImmutabilityTriggersAsync(
                    databasePath,
                    enabled: true,
                    CancellationToken.None)
                .ConfigureAwait(false);
            await SetUnitHistoryDeleteTriggerAsync(
                    databasePath,
                    enabled: true,
                    CancellationToken.None)
                .ConfigureAwait(false);
        }
    }

    private static async Task SetTemplateImmutabilityTriggersAsync(
        string databasePath,
        bool enabled,
        CancellationToken cancellationToken)
    {
        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Pooling = false,
        }.ToString();
        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        var triggerStatements = OrganizationDbContext.SqliteSchemaExtensions
            .Where(statement =>
                statement.StartsWith("CREATE TRIGGER trg_template_", StringComparison.Ordinal)
                || statement.StartsWith("CREATE TRIGGER trg_organization_template_", StringComparison.Ordinal))
            .ToArray();
        await using var command = connection.CreateCommand();
        command.CommandText = enabled
            ? string.Join(";\n", triggerStatements.Select(statement => statement.TrimEnd(';'))) + ";"
            : string.Join("\n", triggerStatements.Select(statement =>
            {
                var name = statement.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)[2];
                return $"DROP TRIGGER IF EXISTS {name};";
            }));
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task SetUnitHistoryDeleteTriggerAsync(
        string databasePath,
        bool enabled,
        CancellationToken cancellationToken)
    {
        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Pooling = false,
        }.ToString();
        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = enabled
            ? OrganizationUnitHistoryTriggers.CreateNoDeleteTriggerSql
            : OrganizationUnitHistoryTriggers.DropNoDeleteTriggerSql;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}
