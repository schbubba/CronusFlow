using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using StoryForge.Data;
using StoryForge.Calendar.Data.Migrations;

namespace StoryForge.Calendar.Data;

/// <summary>Host-owned Calendar module database path, descriptor and baseline validation.</summary>
public static class CalendarModuleDatabase
{
    public const string ModuleName = "calendar";
    public const string DatabaseFileName = "calendar.db";
    public const string TrustedScopeSourceName = "storyforge-host";
    public const int LegacySchemaVersion = 3;
    public const string InitialMigrationId = CalendarCore.MigrationId;
    public const string LatestMigrationId = CalendarSyncState.MigrationId;

    private static readonly string[] MigrationIds =
    [
        CalendarCore.MigrationId,
        CalendarFeedsAndConnections.MigrationId,
        CalendarSyncState.MigrationId,
    ];

    private static readonly (int Version, string Name)[] LegacyMigrations =
    [
        (1, "calendar_core"),
        (2, "calendar_feeds_and_connections"),
        (3, "calendar_sync_state"),
    ];

    public static IReadOnlyDictionary<int, string> LegacyBaselineMigrationIds { get; } =
        LegacyMigrations
            .Select((item, index) => (item.Version, Id: MigrationIds[index]))
            .ToDictionary(item => item.Version, item => item.Id);

    public static TrustedDataScopeSource CreateHostTrustedScopeSource() =>
        StoryForgeTrustedScopes.CreateHostSource(
            TrustedScopeSourceName,
            ["restore", "organization-purge", "recovery", "background-worker"]);

    public static CalendarDbContext CreateDbContext(string databasePath)
    {
        if (string.IsNullOrWhiteSpace(databasePath))
        {
            throw new ArgumentException("A host-owned database path is required.", nameof(databasePath));
        }

        var builder = new DbContextOptionsBuilder<CalendarDbContext>();
        StoryForgeDbContextOptions.Apply(builder, databasePath);
        return new CalendarDbContext(builder.Options);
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
        CalendarSchemaObjects.ValidateAsync(connection, LegacySchemaVersion, cancellationToken);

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
                command.CommandText = "SELECT version, name FROM schema_migrations ORDER BY version;";
                using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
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
            var schema = await CalendarSchemaObjects.ValidateAsync(
                    connection, actualVersion, cancellationToken)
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
            return StoryForgeLegacyBaselineCheck.Fail("The legacy database schema could not be read.");
        }
    }
}
