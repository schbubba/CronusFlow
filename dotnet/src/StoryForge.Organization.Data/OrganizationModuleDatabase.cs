using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using StoryForge.Data;
using StoryForge.Organization.Data.Migrations;

namespace StoryForge.Organization.Data;

/// <summary>Host-owned Organization module database path, descriptor and schema validation.</summary>
public static class OrganizationModuleDatabase
{
    public const string ModuleName = "organization";
    public const string DatabaseFileName = "organization.db";
    public const string TrustedScopeSourceName = "storyforge-host";
    public const string InitialMigrationId = OrganizationFoundation.MigrationId;
    public const string SyncOutboxMigrationId = OrganizationSyncOutbox.MigrationId;
    public const string StructureMigrationId = OrganizationStructure.MigrationId;
    public const string GovernanceMigrationId = OrganizationGovernance.MigrationId;
    public const string TemplateMigrationId = OrganizationTemplates.MigrationId;
    public const string GovernanceTemplateProvenanceMigrationId =
        OrganizationGovernanceTemplateProvenance.MigrationId;
    public const string LatestMigrationId = OrganizationGovernanceTemplateProvenance.MigrationId;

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

    public static StoryForgeModuleDatabaseDescriptor CreateDescriptor() =>
        new(
            ModuleName,
            DatabaseFileName,
            null,
            null,
            path => CreateDbContext(path),
            validateLegacyBaselineAsync: null,
            ValidateCurrentSchemaAsync);

    public static Task<StoryForgeLegacyBaselineCheck> ValidateCurrentSchemaAsync(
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
        await using var command = connection.CreateCommand();
        command.CommandText = enabled
            ? OrganizationTemplatesSql.DropTriggersSql + Environment.NewLine
                + OrganizationTemplatesSql.CreateTriggersSql
            : OrganizationTemplatesSql.DropTriggersSql;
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
