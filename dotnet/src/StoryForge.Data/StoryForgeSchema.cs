using System.Collections.Concurrent;
using System.Data.Common;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;

namespace StoryForge.Data;

public sealed class StoryForgeSchemaException : Exception
{
    public StoryForgeSchemaException(string message, string? code = null)
        : base(message)
    {
        Code = code;
    }

    public string? Code { get; }
}

public sealed record StoryForgeSchemaValidation(bool Valid, string? Reason)
{
    public static StoryForgeSchemaValidation Pass() => new(true, null);

    public static StoryForgeSchemaValidation Fail(string reason) => new(false, reason);
}

public enum StoryForgeSchemaInitializationKind
{
    Created = 1,
    Current = 2,
}

public sealed record StoryForgeSchemaInitializationResult(
    string ModuleName,
    StoryForgeSchemaInitializationKind Kind);

public sealed class StoryForgeModuleSchemaDescriptor
{
    private static readonly System.Text.RegularExpressions.Regex NamePattern = new(
        "^[A-Za-z0-9][A-Za-z0-9_.-]{0,63}$",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant
        | System.Text.RegularExpressions.RegexOptions.Compiled);

    public StoryForgeModuleSchemaDescriptor(
        string moduleName,
        string? fileName,
        int schemaVersion,
        StoryForgeDataProvider provider,
        Func<string, StoryForgeModuleDbContext> createContext,
        Func<StoryForgeModuleDbContext, CancellationToken, Task> applySchemaExtensionsAsync,
        Func<StoryForgeModuleDbContext, CancellationToken, Task<StoryForgeSchemaValidation>> validateSchemaAsync)
    {
        if (string.IsNullOrWhiteSpace(moduleName) || !NamePattern.IsMatch(moduleName))
        {
            throw new ArgumentException("A bounded module name is required.", nameof(moduleName));
        }

        if (schemaVersion < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(schemaVersion));
        }

        if (provider == StoryForgeDataProvider.Sqlite)
        {
            if (string.IsNullOrWhiteSpace(fileName)
                || fileName.Length > 128
                || fileName != Path.GetFileName(fileName)
                || fileName is "." or ".."
                || fileName.Any(char.IsControl)
                || fileName.Contains(';'))
            {
                throw new ArgumentException("A simple database file name is required.", nameof(fileName));
            }
        }
        else if (fileName is not null)
        {
            throw new ArgumentException("Only SQLite module descriptors carry a data file name.", nameof(fileName));
        }

        ArgumentNullException.ThrowIfNull(createContext);
        ArgumentNullException.ThrowIfNull(applySchemaExtensionsAsync);
        ArgumentNullException.ThrowIfNull(validateSchemaAsync);
        ModuleName = moduleName;
        FileName = fileName;
        SchemaVersion = schemaVersion;
        Provider = provider;
        CreateContext = createContext;
        ApplySchemaExtensionsAsync = applySchemaExtensionsAsync;
        ValidateSchemaAsync = validateSchemaAsync;
    }

    public string ModuleName { get; }

    public string? FileName { get; }

    public int SchemaVersion { get; }

    public StoryForgeDataProvider Provider { get; }

    public Func<string, StoryForgeModuleDbContext> CreateContext { get; }

    public Func<StoryForgeModuleDbContext, CancellationToken, Task> ApplySchemaExtensionsAsync { get; }

    public Func<StoryForgeModuleDbContext, CancellationToken, Task<StoryForgeSchemaValidation>> ValidateSchemaAsync { get; }
}

public static class StoryForgeModuleSchemaInitializer
{
    public static async Task<StoryForgeSchemaInitializationResult> InitializeAsync(
        StoryForgeModuleSchemaDescriptor descriptor,
        StoryForgeModuleDbContext context,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        ArgumentNullException.ThrowIfNull(context);
        var provider = ResolveProvider(context);
        if (provider.Provider != descriptor.Provider)
        {
            throw new StoryForgeSchemaException(
                $"Module '{descriptor.ModuleName}' was configured for provider '{descriptor.Provider}' but its context uses '{provider.Provider}'.",
                "schema_provider_mismatch");
        }

        await context.Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var creator = context.GetService<IRelationalDatabaseCreator>();
            var hasTables = await creator.HasTablesAsync(cancellationToken).ConfigureAwait(false);
            if (!hasTables)
            {
                return await CreateAsync(descriptor, context, creator, provider, cancellationToken)
                    .ConfigureAwait(false);
            }

            await ValidateExistingAsync(descriptor, context, cancellationToken).ConfigureAwait(false);
            return new StoryForgeSchemaInitializationResult(
                descriptor.ModuleName,
                StoryForgeSchemaInitializationKind.Current);
        }
        finally
        {
            await context.Database.CloseConnectionAsync().ConfigureAwait(false);
        }
    }

    public static async Task<StoryForgeSchemaValidation> ValidateExistingAsync(
        StoryForgeModuleSchemaDescriptor descriptor,
        StoryForgeModuleDbContext context,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        ArgumentNullException.ThrowIfNull(context);
        var provider = ResolveProvider(context);
        if (provider.Provider != descriptor.Provider)
        {
            throw new StoryForgeSchemaException(
                $"Module '{descriptor.ModuleName}' was configured for provider '{descriptor.Provider}' but its context uses '{provider.Provider}'.",
                "schema_provider_mismatch");
        }

        await context.Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var state = await ReadStateAsync(descriptor, context, cancellationToken).ConfigureAwait(false);
            EnsureCompatible(descriptor, state, provider.ProviderName);
            var validation = await descriptor.ValidateSchemaAsync(context, cancellationToken).ConfigureAwait(false);
            if (!validation.Valid)
            {
                throw new StoryForgeSchemaException(
                    $"The schema for module '{descriptor.ModuleName}' failed compatibility validation: {validation.Reason ?? "required objects are missing."}",
                    "schema_invalid");
            }

            return validation;
        }
        finally
        {
            await context.Database.CloseConnectionAsync().ConfigureAwait(false);
        }
    }

    private static async Task<StoryForgeSchemaInitializationResult> CreateAsync(
        StoryForgeModuleSchemaDescriptor descriptor,
        StoryForgeModuleDbContext context,
        IRelationalDatabaseCreator creator,
        ProviderInfo provider,
        CancellationToken cancellationToken)
    {
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken)
            .ConfigureAwait(false);
        try
        {
            await creator.CreateTablesAsync(cancellationToken).ConfigureAwait(false);
            await descriptor.ApplySchemaExtensionsAsync(context, cancellationToken).ConfigureAwait(false);
            var initializedAt = DateTimeOffset.UtcNow.ToString("O", System.Globalization.CultureInfo.InvariantCulture);
            await context.Database.ExecuteSqlInterpolatedAsync(
                    $"INSERT INTO storyforge_schema (module_name, schema_version, provider, initialized_at) VALUES ({descriptor.ModuleName}, {descriptor.SchemaVersion}, {provider.ProviderName}, {initializedAt})",
                    cancellationToken)
                .ConfigureAwait(false);
            var validation = await descriptor.ValidateSchemaAsync(context, cancellationToken).ConfigureAwait(false);
            if (!validation.Valid)
            {
                throw new StoryForgeSchemaException(
                    $"The schema for module '{descriptor.ModuleName}' failed compatibility validation: {validation.Reason ?? "required objects are missing."}",
                    "schema_invalid");
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return new StoryForgeSchemaInitializationResult(
                descriptor.ModuleName,
                StoryForgeSchemaInitializationKind.Created);
        }
        catch (OperationCanceledException)
        {
            await TryRollbackAsync(transaction).ConfigureAwait(false);
            throw;
        }
        catch (StoryForgeSchemaException)
        {
            await TryRollbackAsync(transaction).ConfigureAwait(false);
            throw;
        }
        catch (Exception exception)
        {
            await TryRollbackAsync(transaction).ConfigureAwait(false);
            throw new StoryForgeSchemaException(
                $"Schema initialization failed for module '{descriptor.ModuleName}': {exception.Message}",
                "schema_initialization_failed");
        }
    }

    private static async Task<StoryForgeSchemaState> ReadStateAsync(
        StoryForgeModuleSchemaDescriptor descriptor,
        StoryForgeModuleDbContext context,
        CancellationToken cancellationToken)
    {
        try
        {
            var state = await context.Set<StoryForgeSchemaState>()
                .AsNoTracking()
                .SingleOrDefaultAsync(item => item.ModuleName == descriptor.ModuleName, cancellationToken)
                .ConfigureAwait(false);
            if (state is null)
            {
                throw new StoryForgeSchemaException(
                    $"The database for module '{descriptor.ModuleName}' has no schema version record and is not recognized.",
                    "schema_unrecognized");
            }

            return state;
        }
        catch (StoryForgeSchemaException)
        {
            throw;
        }
        catch (DbException)
        {
            throw new StoryForgeSchemaException(
                $"The database for module '{descriptor.ModuleName}' has no schema version record and is not recognized; existing data was not changed.",
                "schema_unrecognized");
        }
        catch (InvalidOperationException)
        {
            throw new StoryForgeSchemaException(
                $"The database for module '{descriptor.ModuleName}' has no schema version record and is not recognized; existing data was not changed.",
                "schema_unrecognized");
        }
    }

    private static void EnsureCompatible(
        StoryForgeModuleSchemaDescriptor descriptor,
        StoryForgeSchemaState state,
        string providerName)
    {
        if (!string.Equals(state.Provider, providerName, StringComparison.Ordinal))
        {
            throw new StoryForgeSchemaException(
                $"Module '{descriptor.ModuleName}' was initialized with provider '{state.Provider}' but this build uses '{providerName}'.",
                "schema_provider_mismatch");
        }

        if (state.SchemaVersion > descriptor.SchemaVersion)
        {
            throw new StoryForgeSchemaException(
                $"The schema for module '{descriptor.ModuleName}' is version {state.SchemaVersion}, newer than this build supports ({descriptor.SchemaVersion}).",
                "schema_version_newer");
        }

        if (state.SchemaVersion < descriptor.SchemaVersion)
        {
            throw new StoryForgeSchemaException(
                $"The schema for module '{descriptor.ModuleName}' is version {state.SchemaVersion}, but this build requires version {descriptor.SchemaVersion}. Recreate the pre-production database; automatic schema upgrades are not supported.",
                "schema_version_unsupported");
        }
    }

    private static async Task TryRollbackAsync(
        Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction transaction)
    {
        try
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch
        {
            // The transaction may already be rolled back or the provider may not support it.
        }
    }

    private static ProviderInfo ResolveProvider(StoryForgeModuleDbContext context)
    {
        var providerName = context.Database.ProviderName;
        if (string.Equals(providerName, "Microsoft.EntityFrameworkCore.Sqlite", StringComparison.Ordinal))
        {
            return new ProviderInfo(StoryForgeDataProvider.Sqlite, "sqlite");
        }

        if (string.Equals(providerName, "Npgsql.EntityFrameworkCore.PostgreSQL", StringComparison.Ordinal))
        {
            return new ProviderInfo(StoryForgeDataProvider.PostgreSql, "postgresql");
        }

        if (string.Equals(providerName, "Microsoft.EntityFrameworkCore.SqlServer", StringComparison.Ordinal))
        {
            return new ProviderInfo(StoryForgeDataProvider.SqlServer, "sqlserver");
        }

        throw new StoryForgeSchemaException(
            $"The database provider '{providerName ?? "unknown"}' is not supported for module schema initialization.",
            "schema_provider_unsupported");
    }

    private sealed record ProviderInfo(StoryForgeDataProvider Provider, string ProviderName);
}

public sealed partial class StoryForgeSchemaCoordinator
{
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> Locks = new(
        StringComparer.OrdinalIgnoreCase);

    private readonly StoryForgeDataOptions _options;
    private readonly StoryForgeDiagnosticsCollector? _diagnostics;

    public StoryForgeSchemaCoordinator(
        StoryForgeDataOptions options,
        StoryForgeDiagnosticsCollector? diagnostics = null)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _diagnostics = diagnostics;
    }

    public async Task<IReadOnlyList<StoryForgeSchemaInitializationResult>> InitializeAsync(
        IEnumerable<StoryForgeModuleSchemaDescriptor> descriptors,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(descriptors);
        var list = descriptors.ToArray();
        if (list.Any(descriptor => descriptor is null))
        {
            throw new ArgumentException("Descriptors cannot contain null values.", nameof(descriptors));
        }

        if (list.Any(descriptor => descriptor.Provider != StoryForgeDataProvider.Sqlite))
        {
            throw new NotSupportedException(
                "The SQLite schema coordinator accepts only SQLite module descriptors. Use the PostgreSQL provider runner for PostgreSQL.");
        }

        Directory.CreateDirectory(_options.DataDirectory);
        using var startupLock = AcquireStartupLock();
        try
        {
            var results = new List<StoryForgeSchemaInitializationResult>(list.Length);
            foreach (var descriptor in list)
            {
                cancellationToken.ThrowIfCancellationRequested();
                results.Add(await InitializeOneAsync(descriptor, cancellationToken).ConfigureAwait(false));
            }

            return results;
        }
        finally
        {
            startupLock.Dispose();
        }
    }

    public async Task ValidateAsync(
        StoryForgeModuleSchemaDescriptor descriptor,
        string databasePath,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        if (descriptor.Provider != StoryForgeDataProvider.Sqlite)
        {
            throw new NotSupportedException(
                "The SQLite schema coordinator accepts only SQLite module descriptors.");
        }

        using var context = descriptor.CreateContext(databasePath);
        var validation = await StoryForgeModuleSchemaInitializer
            .ValidateExistingAsync(descriptor, context, cancellationToken)
            .ConfigureAwait(false);
        if (!validation.Valid)
        {
            throw new StoryForgeSchemaException(
                $"The schema for module '{descriptor.ModuleName}' failed compatibility validation: {validation.Reason ?? "required objects are missing."}",
                "schema_invalid");
        }
    }

    private async Task<StoryForgeSchemaInitializationResult> InitializeOneAsync(
        StoryForgeModuleSchemaDescriptor descriptor,
        CancellationToken cancellationToken)
    {
        var databasePath = ResolveDatabasePath(descriptor);
        var started = DateTimeOffset.UtcNow;
        try
        {
            using var context = descriptor.CreateContext(databasePath);
            var result = await StoryForgeModuleSchemaInitializer
                .InitializeAsync(descriptor, context, cancellationToken)
                .ConfigureAwait(false);
            StoryForgeFilePermissions.RestrictOwnerOnly(databasePath);
            Record(descriptor, started, result.Kind.ToString().ToLowerInvariant());
            return result;
        }
        catch (OperationCanceledException)
        {
            Record(descriptor, started, "cancelled");
            throw;
        }
        catch (StoryForgeSchemaException)
        {
            Record(descriptor, started, "error");
            throw;
        }
        catch (Exception exception) when (exception is SqliteException or IOException or UnauthorizedAccessException)
        {
            Record(descriptor, started, "error");
            throw new StoryForgeSchemaException(
                $"Schema initialization failed for module '{descriptor.ModuleName}': {exception.Message}",
                "schema_initialization_failed");
        }
    }

    private string ResolveDatabasePath(StoryForgeModuleSchemaDescriptor descriptor)
    {
        var fileName = descriptor.FileName;
        if (string.IsNullOrWhiteSpace(fileName)
            || fileName != Path.GetFileName(fileName)
            || fileName is "." or "..")
        {
            throw new StoryForgeSchemaException("The module database path is not allowed.", "schema_path_invalid");
        }

        var path = Path.GetFullPath(Path.Combine(_options.DataDirectory, fileName));
        var root = _options.DataDirectory.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase))
        {
            throw new StoryForgeSchemaException("The module database path is not allowed.", "schema_path_invalid");
        }

        return path;
    }

    private IDisposable AcquireStartupLock()
    {
        var semaphore = Locks.GetOrAdd(_options.DataDirectory, _ => new SemaphoreSlim(1, 1));
        if (!semaphore.Wait(0))
        {
            throw new StoryForgeSchemaException(
                "Schema initialization is already running for this data directory.",
                "schema_lock_busy");
        }

        FileStream? stream = null;
        try
        {
            var lockPath = Path.Combine(_options.DataDirectory, ".storyforge-schema.lock");
            stream = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            return new StartupLock(stream, semaphore);
        }
        catch (IOException)
        {
            stream?.Dispose();
            semaphore.Release();
            throw new StoryForgeSchemaException(
                "Another host is initializing schemas for this data directory.",
                "schema_lock_busy");
        }
        catch
        {
            stream?.Dispose();
            semaphore.Release();
            throw;
        }
    }

    private void Record(
        StoryForgeModuleSchemaDescriptor descriptor,
        DateTimeOffset started,
        string outcome)
    {
        _diagnostics?.Record(new StoryForgeDiagnosticEvent(
            $"schema.{descriptor.ModuleName}",
            (long)(DateTimeOffset.UtcNow - started).TotalMilliseconds,
            outcome));
    }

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

public static class StoryForgeSqliteSchema
{
    public static async Task ApplyExtensionsAsync(
        StoryForgeModuleDbContext context,
        IEnumerable<string> statements,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(statements);
        foreach (var statement in statements)
        {
            if (string.IsNullOrWhiteSpace(statement))
            {
                continue;
            }

            await context.Database.ExecuteSqlRawAsync(statement, cancellationToken).ConfigureAwait(false);
        }
    }

    public static async Task<StoryForgeSchemaValidation> ValidateAsync(
        StoryForgeModuleDbContext context,
        Func<SqliteConnection, CancellationToken, Task<StoryForgeSchemaValidation>> validateAsync,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(validateAsync);
        if (context.Database.GetDbConnection() is not SqliteConnection connection)
        {
            return StoryForgeSchemaValidation.Fail("The module database is not a SQLite connection.");
        }

        if (connection.State != System.Data.ConnectionState.Open)
        {
            await context.Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        }

        return await validateAsync(connection, cancellationToken).ConfigureAwait(false);
    }
}

internal sealed class StoryForgeSchemaState
{
    public string ModuleName { get; set; } = string.Empty;
    public int SchemaVersion { get; set; }
    public string Provider { get; set; } = string.Empty;
    public string InitializedAt { get; set; } = string.Empty;
}
