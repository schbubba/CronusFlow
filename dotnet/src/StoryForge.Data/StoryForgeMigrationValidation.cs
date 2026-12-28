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
}
