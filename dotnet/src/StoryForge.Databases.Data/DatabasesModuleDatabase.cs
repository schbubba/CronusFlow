using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using StoryForge.Data;

namespace StoryForge.Databases.Data;

/// <summary>Host-owned module database path, descriptor and legacy baseline validation.</summary>
public static class DatabasesModuleDatabase
{
    public const string ModuleName = "databases";
    public const string DatabaseFileName = "databases.db";
    public const string TrustedScopeSourceName = "storyforge-host";
    public const string InitialMigrationId = Migrations.InitialCreate.MigrationId;

    public static TrustedDataScopeSource CreateHostTrustedScopeSource() =>
        StoryForgeTrustedScopes.CreateHostSource(
            TrustedScopeSourceName,
            ["restore", "organization-purge", "recovery", "background-worker"]);

    public static DatabasesDbContext CreateDbContext(string databasePath)
    {
        if (string.IsNullOrWhiteSpace(databasePath))
        {
            throw new ArgumentException("A host-owned database path is required.", nameof(databasePath));
        }

        var builder = new DbContextOptionsBuilder<DatabasesDbContext>();
        StoryForgeDbContextOptions.Apply(builder, databasePath);
        return new DatabasesDbContext(builder.Options);
    }

    public static StoryForgeModuleDatabaseDescriptor CreateDescriptor() =>
        new(
            ModuleName,
            DatabaseFileName,
            InitialMigrationId,
            DatabaseLimits.SchemaVersion,
            path => CreateDbContext(path),
            ValidateLegacyBaselineAsync,
            ValidateCurrentSchemaAsync);

    public static Task<StoryForgeLegacyBaselineCheck> ValidateCurrentSchemaAsync(
        SqliteConnection connection,
        CancellationToken cancellationToken) =>
        DatabasesSchemaObjects.ValidateAsync(connection, cancellationToken);

    public static async Task<StoryForgeLegacyBaselineCheck> ValidateLegacyBaselineAsync(
        SqliteConnection connection,
        int expectedLegacyVersion,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        cancellationToken.ThrowIfCancellationRequested();
        if (expectedLegacyVersion != DatabaseLimits.SchemaVersion)
        {
            return StoryForgeLegacyBaselineCheck.Fail("The expected legacy schema version is not supported.");
        }

        var schema = await DatabasesSchemaObjects.ValidateAsync(connection, cancellationToken)
            .ConfigureAwait(false);
        if (!schema.Valid)
        {
            return StoryForgeLegacyBaselineCheck.Fail(
                $"The legacy schema is not compatible with the approved baseline: {schema.Reason}");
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

            if (migrations.Count != 1
                || migrations[0].Version != DatabaseLimits.SchemaVersion
                || !string.Equals(migrations[0].Name, "databases_foundation", StringComparison.Ordinal))
            {
                return StoryForgeLegacyBaselineCheck.Fail(
                    "The legacy migration ledger is unknown or newer than this build.");
            }

            return StoryForgeLegacyBaselineCheck.Pass(DatabaseLimits.SchemaVersion);
        }
        catch (SqliteException)
        {
            return StoryForgeLegacyBaselineCheck.Fail("The legacy database schema could not be read.");
        }
    }
}
