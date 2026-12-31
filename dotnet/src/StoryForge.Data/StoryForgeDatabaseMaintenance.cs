using Microsoft.Data.Sqlite;

namespace StoryForge.Data;

public sealed record StoryForgeRestoredDatabaseState(
    string ModuleName,
    bool CreatedEmpty,
    StoryForgeSchemaInitializationResult Initialization);

public static class StoryForgeDatabaseMaintenance
{
    public static Task<string> SnapshotAsync(
        string databasePath,
        string destinationPath,
        CancellationToken cancellationToken)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!File.Exists(databasePath))
            {
                throw new StoryForgeSchemaException("The database to snapshot does not exist.");
            }

            CopySqliteDatabase(databasePath, destinationPath, cancellationToken);
            return Task.FromResult(destinationPath);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (StoryForgeSchemaException)
        {
            throw;
        }
        catch
        {
            throw new StoryForgeSchemaException(
                "The database snapshot could not be created.",
                "backup_snapshot_failed");
        }
    }

    public static async Task<StoryForgeRestoredDatabaseState> ValidateRestoreAsync(
        StoryForgeModuleSchemaDescriptor descriptor,
        string dataDirectory,
        CancellationToken cancellationToken,
        StoryForgeDiagnosticsCollector? diagnostics = null)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        if (descriptor.Provider != StoryForgeDataProvider.Sqlite || string.IsNullOrWhiteSpace(descriptor.FileName))
        {
            throw new NotSupportedException("Restore validation supports SQLite module descriptors only.");
        }

        if (string.IsNullOrWhiteSpace(dataDirectory) || dataDirectory.Any(char.IsControl))
        {
            throw new ArgumentException("A host-owned data directory is required.", nameof(dataDirectory));
        }

        var directory = Path.GetFullPath(dataDirectory);
        var path = Path.Combine(directory, descriptor.FileName);
        var createdEmpty = !File.Exists(path) || new FileInfo(path).Length == 0;
        if (!createdEmpty)
        {
            try
            {
                using var connection = new StoryForgeSqliteConnectionFactory().Open(path);
                using var command = connection.CreateCommand();
                command.CommandText = "PRAGMA integrity_check;";
                var result = command.ExecuteScalar()?.ToString();
                if (!string.Equals(result, "ok", StringComparison.OrdinalIgnoreCase))
                {
                    throw new StoryForgeSchemaException(
                        $"The restored database for module '{descriptor.ModuleName}' failed integrity validation.",
                        "restore_integrity_failed");
                }
            }
            catch (SqliteException)
            {
                throw new StoryForgeSchemaException(
                    $"The restored database for module '{descriptor.ModuleName}' failed integrity validation.",
                    "restore_integrity_failed");
            }
        }

        var options = new StoryForgeDataOptions(StoryForgeDataProvider.Sqlite, directory);
        var coordinator = new StoryForgeSchemaCoordinator(options, diagnostics);
        IReadOnlyList<StoryForgeSchemaInitializationResult> results;
        try
        {
            results = await coordinator.InitializeAsync([descriptor], cancellationToken).ConfigureAwait(false);
        }
        catch (SqliteException)
        {
            throw new StoryForgeSchemaException(
                $"The restored database for module '{descriptor.ModuleName}' failed integrity validation.",
                "restore_integrity_failed");
        }
        finally
        {
            // Restore validation runs against the staged payload; do not leave
            // the coordinator lock file in the restored data directory.
            TryDelete(Path.Combine(directory, ".storyforge-schema.lock"));
        }

        return new StoryForgeRestoredDatabaseState(descriptor.ModuleName, createdEmpty, results[0]);
    }

    internal static void CopySqliteDatabase(
        string sourcePath,
        string destinationPath,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(destinationPath)
            || destinationPath.Any(char.IsControl)
            || destinationPath.Contains('\0')
            || destinationPath.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
        {
            throw new StoryForgeSchemaException("The backup destination is not allowed.");
        }

        var destination = Path.GetFullPath(destinationPath);
        if (string.Equals(Path.GetFullPath(sourcePath), destination, StringComparison.OrdinalIgnoreCase))
        {
            throw new StoryForgeSchemaException("The backup destination must differ from the source.");
        }

        if (File.Exists(destination))
        {
            throw new StoryForgeSchemaException("The backup destination already exists.");
        }

        var parent = Path.GetDirectoryName(destination);
        if (!string.IsNullOrEmpty(parent))
        {
            Directory.CreateDirectory(parent);
        }

        var factory = new StoryForgeSqliteConnectionFactory();
        try
        {
            using var source = factory.Open(sourcePath);
            using var target = factory.Create(destination);
            target.Open();
            source.BackupDatabase(target);
            target.Close();
            VerifyIntegrity(factory, destination);
            StoryForgeFilePermissions.RestrictOwnerOnly(destination);
        }
        catch (OperationCanceledException)
        {
            TryDelete(destination);
            throw;
        }
        catch (StoryForgeSchemaException)
        {
            TryDelete(destination);
            throw;
        }
        catch
        {
            TryDelete(destination);
            throw new StoryForgeSchemaException("The database snapshot failed.");
        }
    }

    private static void VerifyIntegrity(StoryForgeSqliteConnectionFactory factory, string path)
    {
        using var connection = factory.Open(path);
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA integrity_check;";
        var result = command.ExecuteScalar()?.ToString();
        if (!string.Equals(result, "ok", StringComparison.OrdinalIgnoreCase))
        {
            throw new StoryForgeSchemaException("The database snapshot failed integrity validation.");
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // Cleanup is best effort.
        }
    }
}
