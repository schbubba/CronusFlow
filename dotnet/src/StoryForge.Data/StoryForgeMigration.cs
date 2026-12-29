using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace StoryForge.Data;

public sealed class StoryForgeMigrationException : Exception
{
    public StoryForgeMigrationException(string message, string? code = null)
        : base(message)
    {
        Code = code;
    }

    public string? Code { get; }
}

public sealed record StoryForgeLegacyBaselineCheck(
    bool Valid,
    int? LegacyVersion,
    string? Reason)
{
    public static StoryForgeLegacyBaselineCheck Pass(int? legacyVersion = null) =>
        new(true, legacyVersion, null);

    public static StoryForgeLegacyBaselineCheck Fail(string reason) =>
        new(false, null, reason);
}

public enum StoryForgeMigrationResultKind
{
    Fresh = 1,
    Baseline = 2,
    Upgraded = 3,
    Current = 4,
}

public sealed record StoryForgeMigrationResult(
    string ModuleName,
    StoryForgeMigrationResultKind Kind,
    string? BackupPath);

public sealed class StoryForgeModuleDatabaseDescriptor
{
    private static readonly Regex NamePattern = new(
        "^[A-Za-z0-9][A-Za-z0-9_.-]{0,63}$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public StoryForgeModuleDatabaseDescriptor(
        string moduleName,
        string fileName,
        string? legacyBaselineMigrationId,
        int? legacySchemaVersion,
        Func<string, StoryForgeModuleDbContext> createContext,
        Func<SqliteConnection, int, CancellationToken, Task<StoryForgeLegacyBaselineCheck>>? validateLegacyBaselineAsync = null,
        Func<SqliteConnection, CancellationToken, Task<StoryForgeLegacyBaselineCheck>>? validateSchemaAsync = null,
        IReadOnlyDictionary<int, string>? legacyBaselineMigrationIds = null)
    {
        if (string.IsNullOrWhiteSpace(moduleName) || !NamePattern.IsMatch(moduleName))
        {
            throw new ArgumentException("A bounded module name is required.", nameof(moduleName));
        }

        if (string.IsNullOrWhiteSpace(fileName)
            || fileName.Length > 128
            || fileName != Path.GetFileName(fileName)
            || fileName is "." or ".."
            || fileName.Any(char.IsControl)
            || fileName.Contains(';'))
        {
            throw new ArgumentException("A simple database file name is required.", nameof(fileName));
        }

        ArgumentNullException.ThrowIfNull(createContext);
        ModuleName = moduleName;
        FileName = fileName;
        LegacyBaselineMigrationId = string.IsNullOrWhiteSpace(legacyBaselineMigrationId)
            ? null
            : legacyBaselineMigrationId;
        LegacySchemaVersion = legacySchemaVersion;
        CreateContext = createContext;
        ValidateLegacyBaselineAsync = validateLegacyBaselineAsync;
        ValidateSchemaAsync = validateSchemaAsync;
        LegacyBaselineMigrationIds = legacyBaselineMigrationIds;
    }

    public string ModuleName { get; }

    public string FileName { get; }

    public string? LegacyBaselineMigrationId { get; }

    public IReadOnlyDictionary<int, string>? LegacyBaselineMigrationIds { get; }

    public int? LegacySchemaVersion { get; }

    public Func<string, StoryForgeModuleDbContext> CreateContext { get; }

    public Func<SqliteConnection, int, CancellationToken, Task<StoryForgeLegacyBaselineCheck>>? ValidateLegacyBaselineAsync { get; }

    public Func<SqliteConnection, CancellationToken, Task<StoryForgeLegacyBaselineCheck>>? ValidateSchemaAsync { get; }

    public string? ResolveLegacyBaselineMigrationId(int legacyVersion)
    {
        if (LegacyBaselineMigrationIds is not null)
        {
            return LegacyBaselineMigrationIds.TryGetValue(legacyVersion, out var migrationId)
                ? migrationId
                : null;
        }

        return LegacyBaselineMigrationId;
    }
}

public interface IStoryForgeMigrationBackup
{
    Task<string> BackupAsync(string databasePath, string dataDirectory, CancellationToken cancellationToken);
}

public sealed class StoryForgeMigrationCoordinatorOptions
{
    public IStoryForgeMigrationBackup? Backup { get; init; }
}

/// <summary>SQLite online backup with integrity verification and owner-only permissions.</summary>
public sealed class StoryForgeSqliteMigrationBackup : IStoryForgeMigrationBackup
{
    public Task<string> BackupAsync(
        string databasePath,
        string dataDirectory,
        CancellationToken cancellationToken)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!File.Exists(databasePath))
            {
                throw new StoryForgeMigrationException("The database to back up does not exist.");
            }

            var directory = Path.GetFullPath(dataDirectory);
            Directory.CreateDirectory(directory);
            var fileName = Path.GetFileName(databasePath);
            var destination = Path.Combine(
                directory,
                $"{fileName}.pre-migrate-{DateTime.UtcNow:yyyyMMddHHmmssfff}-{Guid.NewGuid():N}.bak");
            StoryForgeDatabaseMaintenance.CopySqliteDatabase(databasePath, destination, cancellationToken);
            return Task.FromResult(destination);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (StoryForgeMigrationException)
        {
            throw;
        }
        catch
        {
            throw new StoryForgeMigrationException(
                "The pre-migration backup could not be created.",
                "migration_backup_failed");
        }
    }
}

public sealed partial class StoryForgeMigrationCoordinator
{
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> Locks = new(
        StringComparer.OrdinalIgnoreCase);

    private readonly StoryForgeDataOptions _options;
    private readonly StoryForgeDiagnosticsCollector? _diagnostics;
    private readonly IStoryForgeMigrationBackup _backup;

    public StoryForgeMigrationCoordinator(
        StoryForgeDataOptions options,
        StoryForgeDiagnosticsCollector? diagnostics = null,
        StoryForgeMigrationCoordinatorOptions? coordinatorOptions = null)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _diagnostics = diagnostics;
        _backup = coordinatorOptions?.Backup ?? new StoryForgeSqliteMigrationBackup();
    }

    public async Task<IReadOnlyList<StoryForgeMigrationResult>> MigrateAsync(
        IEnumerable<StoryForgeModuleDatabaseDescriptor> descriptors,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(descriptors);
        var list = descriptors.ToArray();
        if (list.Any(descriptor => descriptor is null))
        {
            throw new ArgumentException("Descriptors cannot contain null values.", nameof(descriptors));
        }

        Directory.CreateDirectory(_options.DataDirectory);
        using var startupLock = AcquireStartupLock();
        try
        {
            var results = new List<StoryForgeMigrationResult>(list.Length);
            foreach (var descriptor in list)
            {
                cancellationToken.ThrowIfCancellationRequested();
                results.Add(await MigrateOneAsync(descriptor, cancellationToken).ConfigureAwait(false));
            }

            return results;
        }
        finally
        {
            startupLock.Dispose();
        }
    }

    public async Task ValidateMigrationHistoryAsync(
        StoryForgeModuleDatabaseDescriptor descriptor,
        string databasePath,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
        using var context = descriptor.CreateContext(databasePath);
        var known = context.Database.GetMigrations().ToArray();
        var applied = (await context.Database.GetAppliedMigrationsAsync(cancellationToken).ConfigureAwait(false)).ToArray();
        ValidateHistory(descriptor, known, applied);
    }

    private async Task<StoryForgeMigrationResult> MigrateOneAsync(
        StoryForgeModuleDatabaseDescriptor descriptor,
        CancellationToken cancellationToken)
    {
        var databasePath = ResolveDatabasePath(descriptor.FileName);
        var databaseExisted = File.Exists(databasePath) && new FileInfo(databasePath).Length > 0;
        var state = InspectState(databasePath);
        var started = DateTimeOffset.UtcNow;
        StoryForgeMigrationResult result;
        try
        {
            result = state.Kind switch
            {
                DatabaseStateKind.Fresh => await RunFreshAsync(descriptor, databasePath, cancellationToken).ConfigureAwait(false),
                DatabaseStateKind.Legacy => await RunLegacyAsync(descriptor, databasePath, cancellationToken).ConfigureAwait(false),
                DatabaseStateKind.EfHistory => await RunExistingAsync(
                    descriptor,
                    databasePath,
                    databaseExisted,
                    cancellationToken).ConfigureAwait(false),
                _ => throw new StoryForgeMigrationException(
                    "The module database schema is not recognized.",
                    "migration_unknown_schema"),
            };
        }
        catch (OperationCanceledException)
        {
            Record(descriptor, started, "cancelled");
            throw;
        }
        catch (StoryForgeMigrationException)
        {
            Record(descriptor, started, "error");
            throw;
        }
        catch
        {
            Record(descriptor, started, "error");
            throw new StoryForgeMigrationException(
                $"Migration failed for module '{descriptor.ModuleName}'.",
                "migration_failed");
        }

        Record(descriptor, started, result.Kind.ToString().ToLowerInvariant());
        return result;
    }

    private async Task<StoryForgeMigrationResult> RunFreshAsync(
        StoryForgeModuleDatabaseDescriptor descriptor,
        string databasePath,
        CancellationToken cancellationToken)
    {
        using (var context = descriptor.CreateContext(databasePath))
        {
            await context.Database.MigrateAsync(cancellationToken).ConfigureAwait(false);
        }

        await ValidateSchemaAsync(descriptor, databasePath, cancellationToken).ConfigureAwait(false);
        StoryForgeFilePermissions.RestrictOwnerOnly(databasePath);
        return new StoryForgeMigrationResult(descriptor.ModuleName, StoryForgeMigrationResultKind.Fresh, null);
    }

    private async Task<StoryForgeMigrationResult> RunLegacyAsync(
        StoryForgeModuleDatabaseDescriptor descriptor,
        string databasePath,
        CancellationToken cancellationToken)
    {
        if ((descriptor.LegacyBaselineMigrationId is null
                && (descriptor.LegacyBaselineMigrationIds is null || descriptor.LegacyBaselineMigrationIds.Count == 0))
            || descriptor.ValidateLegacyBaselineAsync is null)
        {
            throw new StoryForgeMigrationException(
                $"Module '{descriptor.ModuleName}' has a legacy schema without an approved baseline.",
                "migration_baseline_missing");
        }

        await Task.Yield();
        int legacyVersion;
        using (var connection = new StoryForgeSqliteConnectionFactory().Open(databasePath))
        {
            var check = await descriptor.ValidateLegacyBaselineAsync(
                connection,
                descriptor.LegacySchemaVersion ?? 0,
                cancellationToken).ConfigureAwait(false);
            if (!check.Valid)
            {
                throw new StoryForgeMigrationException(
                    $"The legacy schema for module '{descriptor.ModuleName}' is not compatible with the approved baseline.",
                    "migration_legacy_invalid");
            }

            legacyVersion = check.LegacyVersion ?? descriptor.LegacySchemaVersion ?? 0;
        }

        var baselineMigrationId = descriptor.ResolveLegacyBaselineMigrationId(legacyVersion);
        if (baselineMigrationId is null)
        {
            throw new StoryForgeMigrationException(
                $"The legacy schema for module '{descriptor.ModuleName}' has no approved baseline migration.",
                "migration_baseline_missing");
        }

        string[] known;
        using (var context = descriptor.CreateContext(databasePath))
        {
            known = context.Database.GetMigrations().ToArray();
        }

        var baselineIndex = Array.IndexOf(known, baselineMigrationId);
        if (baselineIndex < 0)
        {
            throw new StoryForgeMigrationException(
                $"The baseline migration for module '{descriptor.ModuleName}' is not present in this build.",
                "migration_baseline_unknown");
        }

        var baselinePrefix = known.Take(baselineIndex + 1).ToArray();
        var pending = known.Skip(baselineIndex + 1).ToArray();
        string? backupPath = null;
        if (pending.Length > 0)
        {
            backupPath = await CreateBackupAsync(databasePath, descriptor.ModuleName, cancellationToken)
                .ConfigureAwait(false);
        }

        using (var connection = new StoryForgeSqliteConnectionFactory().Open(databasePath))
        {
            using (var create = connection.CreateCommand())
            {
                create.CommandText =
                    "CREATE TABLE IF NOT EXISTS \"__EFMigrationsHistory\" ("
                    + "\"MigrationId\" TEXT NOT NULL CONSTRAINT \"PK___EFMigrationsHistory\" PRIMARY KEY, "
                    + "\"ProductVersion\" TEXT NOT NULL);";
                create.ExecuteNonQuery();
            }

            foreach (var migrationId in baselinePrefix)
            {
                using var insert = connection.CreateCommand();
                insert.CommandText =
                    "INSERT OR IGNORE INTO \"__EFMigrationsHistory\" (\"MigrationId\", \"ProductVersion\") "
                    + "VALUES ($id, $version);";
                insert.Parameters.AddWithValue("$id", migrationId);
                insert.Parameters.AddWithValue("$version", "8.0.34");
                insert.ExecuteNonQuery();
            }
        }

        if (pending.Length > 0)
        {
            try
            {
                using var migrateContext = descriptor.CreateContext(databasePath);
                await migrateContext.Database.MigrateAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException and not StoryForgeMigrationException)
            {
                throw new StoryForgeMigrationException(
                    $"Migration failed for module '{descriptor.ModuleName}'.",
                    "migration_failed");
            }
        }

        await ValidateSchemaAsync(descriptor, databasePath, cancellationToken).ConfigureAwait(false);
        StoryForgeFilePermissions.RestrictOwnerOnly(databasePath);
        var kind = pending.Length > 0
            ? StoryForgeMigrationResultKind.Upgraded
            : StoryForgeMigrationResultKind.Baseline;
        return new StoryForgeMigrationResult(descriptor.ModuleName, kind, backupPath);
    }

    private async Task<StoryForgeMigrationResult> RunExistingAsync(
        StoryForgeModuleDatabaseDescriptor descriptor,
        string databasePath,
        bool databaseExisted,
        CancellationToken cancellationToken)
    {
        if (!databaseExisted)
        {
            throw new StoryForgeMigrationException(
                $"Module '{descriptor.ModuleName}' has no database content to migrate.",
                "migration_unknown_schema");
        }

        using var context = descriptor.CreateContext(databasePath);
        var known = context.Database.GetMigrations().ToArray();
        var applied = (await context.Database.GetAppliedMigrationsAsync(cancellationToken).ConfigureAwait(false)).ToArray();
        if (applied.Length == 0)
        {
            throw new StoryForgeMigrationException(
                $"Module '{descriptor.ModuleName}' has an empty EF migration history.",
                "migration_history_empty");
        }

        ValidateHistory(descriptor, known, applied);
        var pending = (await context.Database.GetPendingMigrationsAsync(cancellationToken).ConfigureAwait(false)).ToArray();
        if (pending.Length == 0)
        {
            await ValidateSchemaAsync(descriptor, databasePath, cancellationToken).ConfigureAwait(false);
            StoryForgeFilePermissions.RestrictOwnerOnly(databasePath);
            return new StoryForgeMigrationResult(descriptor.ModuleName, StoryForgeMigrationResultKind.Current, null);
        }

        var backupPath = await CreateBackupAsync(databasePath, descriptor.ModuleName, cancellationToken).ConfigureAwait(false);
        try
        {
            await context.Database.MigrateAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException and not StoryForgeMigrationException)
        {
            throw new StoryForgeMigrationException(
                $"Migration failed for module '{descriptor.ModuleName}'.",
                "migration_failed");
        }

        await ValidateSchemaAsync(descriptor, databasePath, cancellationToken).ConfigureAwait(false);
        StoryForgeFilePermissions.RestrictOwnerOnly(databasePath);
        return new StoryForgeMigrationResult(descriptor.ModuleName, StoryForgeMigrationResultKind.Upgraded, backupPath);
    }

    private static async Task ValidateSchemaAsync(
        StoryForgeModuleDatabaseDescriptor descriptor,
        string databasePath,
        CancellationToken cancellationToken)
    {
        if (descriptor.ValidateSchemaAsync is null)
        {
            return;
        }

        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
        using var connection = new StoryForgeSqliteConnectionFactory().Open(databasePath);
        var check = await descriptor.ValidateSchemaAsync(connection, cancellationToken).ConfigureAwait(false);
        if (!check.Valid)
        {
            throw new StoryForgeMigrationException(
                $"The schema for module '{descriptor.ModuleName}' failed compatibility validation: {check.Reason}",
                "migration_schema_invalid");
        }
    }

    private async Task<string> CreateBackupAsync(
        string databasePath,
        string moduleName,
        CancellationToken cancellationToken)
    {
        try
        {
            return await _backup.BackupAsync(databasePath, _options.DataDirectory, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception) when (exception is not StoryForgeMigrationException)
        {
            throw new StoryForgeMigrationException(
                $"The pre-migration backup failed for module '{moduleName}'.",
                "migration_backup_failed");
        }
        catch (StoryForgeMigrationException)
        {
            throw;
        }
    }

    private static void ValidateHistory(
        StoryForgeModuleDatabaseDescriptor descriptor,
        IReadOnlyCollection<string> known,
        IReadOnlyCollection<string> applied)
    {
        var knownSet = new HashSet<string>(known, StringComparer.Ordinal);
        if (applied.Any(migration => !knownSet.Contains(migration)))
        {
            throw new StoryForgeMigrationException(
                $"The migration history for module '{descriptor.ModuleName}' is newer or unknown to this build.",
                "migration_history_unknown");
        }

        var orderedKnown = known.ToArray();
        var appliedSet = new HashSet<string>(applied, StringComparer.Ordinal);
        var expectedPrefix = orderedKnown.TakeWhile(appliedSet.Contains).Count();
        if (expectedPrefix != appliedSet.Count)
        {
            throw new StoryForgeMigrationException(
                $"The migration history for module '{descriptor.ModuleName}' is not a known prefix of this build.",
                "migration_history_unknown");
        }
    }

    private string ResolveDatabasePath(string fileName)
    {
        if (fileName != Path.GetFileName(fileName) || fileName is "." or "..")
        {
            throw new StoryForgeMigrationException("The module database path is not allowed.", "migration_path_invalid");
        }

        var path = Path.GetFullPath(Path.Combine(_options.DataDirectory, fileName));
        var root = _options.DataDirectory.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase))
        {
            throw new StoryForgeMigrationException("The module database path is not allowed.", "migration_path_invalid");
        }

        return path;
    }

    private DatabaseState InspectState(string databasePath)
    {
        if (!File.Exists(databasePath) || new FileInfo(databasePath).Length == 0)
        {
            return new DatabaseState(DatabaseStateKind.Fresh);
        }

        try
        {
            using var connection = new StoryForgeSqliteConnectionFactory().Open(databasePath);
            long tables = 0;
            long history = 0;
            long legacyLedger = 0;
            using (var command = connection.CreateCommand())
            {
                command.CommandText =
                    "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite_%';";
                tables = Convert.ToInt64(command.ExecuteScalar());
            }

            using (var command = connection.CreateCommand())
            {
                command.CommandText =
                    "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = '__EFMigrationsHistory';";
                history = Convert.ToInt64(command.ExecuteScalar());
            }

            using (var command = connection.CreateCommand())
            {
                command.CommandText =
                    "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'schema_migrations';";
                legacyLedger = Convert.ToInt64(command.ExecuteScalar());
            }

            if (tables == 0)
            {
                return new DatabaseState(DatabaseStateKind.Fresh);
            }

            if (history > 0)
            {
                return new DatabaseState(DatabaseStateKind.EfHistory);
            }

            if (legacyLedger > 0)
            {
                return new DatabaseState(DatabaseStateKind.Legacy);
            }

            return new DatabaseState(DatabaseStateKind.Unknown);
        }
        catch (SqliteException)
        {
            throw new StoryForgeMigrationException(
                "The module database is damaged or not a readable SQLite file.",
                "migration_database_unreadable");
        }
    }

    private IDisposable AcquireStartupLock()
    {
        var semaphore = Locks.GetOrAdd(_options.DataDirectory, _ => new SemaphoreSlim(1, 1));
        if (!semaphore.Wait(0))
        {
            throw new StoryForgeMigrationException(
                "A startup migration is already running for this data directory.",
                "migration_lock_busy");
        }

        FileStream? stream = null;
        try
        {
            var lockPath = Path.Combine(_options.DataDirectory, ".storyforge-migrations.lock");
            stream = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            return new StartupLock(stream, semaphore);
        }
        catch (IOException)
        {
            stream?.Dispose();
            semaphore.Release();
            throw new StoryForgeMigrationException(
                "Another host is running startup migrations for this data directory.",
                "migration_lock_busy");
        }
        catch
        {
            stream?.Dispose();
            semaphore.Release();
            throw;
        }
    }

    private void Record(
        StoryForgeModuleDatabaseDescriptor descriptor,
        DateTimeOffset started,
        string outcome)
    {
        _diagnostics?.Record(new StoryForgeDiagnosticEvent(
            $"migration.{descriptor.ModuleName}",
            (long)(DateTimeOffset.UtcNow - started).TotalMilliseconds,
            outcome));
    }

    private enum DatabaseStateKind
    {
        Fresh,
        Legacy,
        EfHistory,
        Unknown,
    }

    private sealed record DatabaseState(DatabaseStateKind Kind);

    private sealed class StartupLock : IDisposable
    {
        private readonly FileStream _stream;
        private readonly SemaphoreSlim _semaphore;
        private int _disposed;

        public StartupLock(FileStream stream, SemaphoreSlim semaphore)
        {
            _stream = stream;
            _semaphore = semaphore;
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            _stream.Dispose();
            _semaphore.Release();
        }
    }
}

public sealed record StoryForgeRestoredDatabaseState(
    string ModuleName,
    bool CreatedEmpty,
    StoryForgeMigrationResult Migration);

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
                throw new StoryForgeMigrationException("The database to snapshot does not exist.");
            }

            CopySqliteDatabase(databasePath, destinationPath, cancellationToken);
            return Task.FromResult(destinationPath);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (StoryForgeMigrationException)
        {
            throw;
        }
        catch
        {
            throw new StoryForgeMigrationException(
                "The database snapshot could not be created.",
                "backup_snapshot_failed");
        }
    }

    public static async Task<StoryForgeRestoredDatabaseState> ValidateRestoreAsync(
        StoryForgeModuleDatabaseDescriptor descriptor,
        string dataDirectory,
        CancellationToken cancellationToken,
        StoryForgeDiagnosticsCollector? diagnostics = null)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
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
                    throw new StoryForgeMigrationException(
                        $"The restored database for module '{descriptor.ModuleName}' failed integrity validation.",
                        "restore_integrity_failed");
                }
            }
            catch (SqliteException)
            {
                throw new StoryForgeMigrationException(
                    $"The restored database for module '{descriptor.ModuleName}' failed integrity validation.",
                    "restore_integrity_failed");
            }
        }

        var options = new StoryForgeDataOptions(StoryForgeDataProvider.Sqlite, directory);
        var coordinator = new StoryForgeMigrationCoordinator(options, diagnostics);
        if (!createdEmpty)
        {
            try
            {
                await coordinator.ValidateHistoryIfPresentAsync(descriptor, path, cancellationToken).ConfigureAwait(false);
            }
            catch (SqliteException)
            {
                throw new StoryForgeMigrationException(
                    $"The restored database for module '{descriptor.ModuleName}' failed integrity validation.",
                    "restore_integrity_failed");
            }
        }

        var results = await coordinator.MigrateAsync([descriptor], cancellationToken).ConfigureAwait(false);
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
            throw new StoryForgeMigrationException("The backup destination is not allowed.");
        }

        var destination = Path.GetFullPath(destinationPath);
        if (string.Equals(Path.GetFullPath(sourcePath), destination, StringComparison.OrdinalIgnoreCase))
        {
            throw new StoryForgeMigrationException("The backup destination must differ from the source.");
        }

        if (File.Exists(destination))
        {
            throw new StoryForgeMigrationException("The backup destination already exists.");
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
        catch (StoryForgeMigrationException)
        {
            TryDelete(destination);
            throw;
        }
        catch
        {
            TryDelete(destination);
            throw new StoryForgeMigrationException("The database snapshot failed.");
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
            throw new StoryForgeMigrationException("The database snapshot failed integrity validation.");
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
