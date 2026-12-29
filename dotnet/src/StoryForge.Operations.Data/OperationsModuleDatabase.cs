using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using StoryForge.Data;
using StoryForge.Operations.Data.Migrations;

namespace StoryForge.Operations.Data;

/// <summary>Host-owned Operations module database path, descriptor and baseline validation.</summary>
public static class OperationsModuleDatabase
{
    public const string ModuleName = "operations";
    public const string DatabaseFileName = "operations.db";
    public const string TrustedScopeSourceName = "storyforge-host";
    public const string InitialMigrationId = OperationsFoundation.MigrationId;
    public const string LatestMigrationId = OperationsReportOutbox.MigrationId;
    public const int LegacySchemaVersion = 15;

    private static readonly string[] MigrationIds =
    [
        OperationsFoundation.MigrationId,
        OperationsDefinitionsAndCore.MigrationId,
        OperationsTeamsQueuesWorkItems.MigrationId,
        OperationsViewsAndTimelineIndexes.MigrationId,
        OperationsResourceLinksAndVersions.MigrationId,
        OperationsRunOutboxAndObservations.MigrationId,
        OperationsBusinessEvents.MigrationId,
        OperationsRulesAndTriggers.MigrationId,
        OperationsAutomationIdentityAndRuleRuns.MigrationId,
        OperationsTimeTriggers.MigrationId,
        OperationsCalendarsAndRisk.MigrationId,
        OperationsResourcesAndReservations.MigrationId,
        OperationsIntegrations.MigrationId,
        OperationsSavedViews.MigrationId,
        OperationsReportOutbox.MigrationId,
    ];

    private static readonly (int Version, string Name)[] LegacyMigrations =
    [
        (1, "operations_foundation"),
        (2, "operations_definitions_and_core"),
        (3, "operations_teams_queues_work_items"),
        (4, "operations_views_and_timeline_indexes"),
        (5, "operations_resource_links_and_versions"),
        (6, "operations_run_outbox_and_observations"),
        (7, "operations_business_events"),
        (8, "operations_rules_and_triggers"),
        (9, "operations_automation_identity_and_rule_runs"),
        (10, "operations_time_triggers"),
        (11, "operations_calendars_and_risk"),
        (12, "operations_resources_and_reservations"),
        (13, "operations_integrations"),
        (14, "operations_saved_views"),
        (15, "operations_report_outbox"),
    ];

    public static IReadOnlyList<int> SupportedLegacyVersions { get; } =
        LegacyMigrations.Select(item => item.Version).ToArray();

    public static IReadOnlyList<string> SupportedLegacyVersionNames { get; } =
        LegacyMigrations.Select(item => item.Name).ToArray();

    public static IReadOnlyDictionary<int, string> LegacyBaselineMigrationIds { get; } =
        LegacyMigrations
            .Select((item, index) => (item.Version, Id: MigrationIds[index]))
            .ToDictionary(item => item.Version, item => item.Id);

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

    public static StoryForgeModuleDatabaseDescriptor CreateDescriptor() =>
        new(
            ModuleName,
            DatabaseFileName,
            LatestMigrationId,
            LegacySchemaVersion,
            path => CreateDbContext(path),
            ValidateLegacyBaselineAsync,
            ValidateCurrentSchemaAsync,
            LegacyBaselineMigrationIds);

    public static Task<StoryForgeLegacyBaselineCheck> ValidateCurrentSchemaAsync(
        SqliteConnection connection,
        CancellationToken cancellationToken) =>
        OperationsSchemaObjects.ValidateAsync(connection, cancellationToken);

    public static async Task<StoryForgeLegacyBaselineCheck> ValidateLegacyBaselineAsync(
        SqliteConnection connection,
        int expectedLegacyVersion,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        cancellationToken.ThrowIfCancellationRequested();
        if (expectedLegacyVersion != LegacySchemaVersion)
        {
            return StoryForgeLegacyBaselineCheck.Fail(
                "The expected legacy schema version is not supported.");
        }

        try
        {
            var migrations = new List<(int Version, string Name)>();
            using (var command = connection.CreateCommand())
            {
                command.CommandText =
                    "SELECT version, name FROM schema_migrations ORDER BY version;";
                using var reader = await command.ExecuteReaderAsync(cancellationToken)
                    .ConfigureAwait(false);
                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    migrations.Add((reader.GetInt32(0), reader.GetString(1)));
                }
            }

            if (migrations.Count == 0
                || migrations.Count > LegacyMigrations.Length
                || !migrations.SequenceEqual(LegacyMigrations.Take(migrations.Count)))
            {
                return StoryForgeLegacyBaselineCheck.Fail(
                    "The legacy migration ledger is unknown or newer than this build.");
            }

            var actualVersion = migrations[^1].Version;
            var schema = actualVersion == LegacySchemaVersion
                ? await OperationsSchemaObjects.ValidateAsync(connection, cancellationToken)
                    .ConfigureAwait(false)
                : await OperationsLegacySchema.ValidateAsync(connection, actualVersion, cancellationToken)
                    .ConfigureAwait(false);
            if (!schema.Valid)
            {
                return StoryForgeLegacyBaselineCheck.Fail(
                    $"The legacy schema is not compatible with the approved baseline: {schema.Reason}");
            }

            return StoryForgeLegacyBaselineCheck.Pass(actualVersion);
        }
        catch (SqliteException)
        {
            return StoryForgeLegacyBaselineCheck.Fail(
                "The legacy database schema or ledger could not be read.");
        }
    }
}
