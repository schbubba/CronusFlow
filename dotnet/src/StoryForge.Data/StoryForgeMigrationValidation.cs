using Microsoft.Data.Sqlite;

namespace StoryForge.Data;

public sealed partial class StoryForgeMigrationCoordinator
{
    internal async Task ValidateHistoryIfPresentAsync(
        StoryForgeModuleDatabaseDescriptor descriptor,
        string databasePath,
        CancellationToken cancellationToken)
    {
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
        using var connection = new StoryForgeSqliteConnectionFactory().Open(databasePath);
        long history = 0;
        using (var command = connection.CreateCommand())
        {
            command.CommandText =
                "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = '__EFMigrationsHistory';";
            history = Convert.ToInt64(command.ExecuteScalar());
        }

        if (history == 0)
        {
            return;
        }

        await ValidateMigrationHistoryAsync(descriptor, databasePath, cancellationToken).ConfigureAwait(false);
    }

    public async Task ValidateBackupSourceAsync(
        StoryForgeModuleDatabaseDescriptor descriptor,
        string databasePath,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
        using var connection = new StoryForgeSqliteConnectionFactory().Open(databasePath);
        long tables;
        long history;
        long legacyLedger;
        using (var command = connection.CreateCommand())
        {
            command.CommandText =
                "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite_%';";
            tables = Convert.ToInt64(command.ExecuteScalar());
            command.CommandText =
                "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = '__EFMigrationsHistory';";
            history = Convert.ToInt64(command.ExecuteScalar());
            command.CommandText =
                "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'schema_migrations';";
            legacyLedger = Convert.ToInt64(command.ExecuteScalar());
        }

        if (tables == 0)
        {
            return;
        }

        if (history > 0)
        {
            await ValidateMigrationHistoryAsync(descriptor, databasePath, cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        if (legacyLedger > 0 && descriptor.ValidateLegacyBaselineAsync is not null)
        {
            var check = await descriptor.ValidateLegacyBaselineAsync(
                    connection,
                    descriptor.LegacySchemaVersion ?? 0,
                    cancellationToken)
                .ConfigureAwait(false);
            if (!check.Valid)
            {
                throw new StoryForgeMigrationException(
                    $"The legacy schema for module '{descriptor.ModuleName}' is not compatible with the approved baseline: {check.Reason}",
                    "migration_legacy_invalid");
            }

            return;
        }

        throw new StoryForgeMigrationException(
            $"The module database schema for '{descriptor.ModuleName}' is not recognized.",
            "migration_unknown_schema");
    }
}
