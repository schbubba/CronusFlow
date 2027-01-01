using System.Collections.Concurrent;
using System.Data.Common;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;

namespace CronusFlow.Data;

public sealed class CronusFlowSchemaException : Exception
{
    public CronusFlowSchemaException(string message, string? code = null)
        : base(message)
    {
        Code = code;
    }

    public string? Code { get; }
}

public sealed record CronusFlowSchemaValidation(bool Valid, string? Reason)
{
    public static CronusFlowSchemaValidation Pass() => new(true, null);

    public static CronusFlowSchemaValidation Fail(string reason) => new(false, reason);
}

public enum CronusFlowSchemaInitializationKind
{
    Created = 1,
    Current = 2,
}

public sealed record CronusFlowSchemaInitializationResult(
    string ModuleName,
    CronusFlowSchemaInitializationKind Kind);

public sealed class CronusFlowModuleSchemaDescriptor
{
    private static readonly System.Text.RegularExpressions.Regex NamePattern = new(
        "^[A-Za-z0-9][A-Za-z0-9_.-]{0,63}$",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant
        | System.Text.RegularExpressions.RegexOptions.Compiled);

    public CronusFlowModuleSchemaDescriptor(
        string moduleName,
        string? fileName,
        int schemaVersion,
        CronusFlowDataProvider provider,
        Func<string, CronusFlowModuleDbContext> createContext,
        Func<CronusFlowModuleDbContext, CancellationToken, Task> applySchemaExtensionsAsync,
        Func<CronusFlowModuleDbContext, CancellationToken, Task<CronusFlowSchemaValidation>> validateSchemaAsync)
    {
        if (string.IsNullOrWhiteSpace(moduleName) || !NamePattern.IsMatch(moduleName))
        {
            throw new ArgumentException("A bounded module name is required.", nameof(moduleName));
        }

        if (schemaVersion < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(schemaVersion));
        }

        if (provider == CronusFlowDataProvider.Sqlite)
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

    public CronusFlowDataProvider Provider { get; }

    public Func<string, CronusFlowModuleDbContext> CreateContext { get; }

    public Func<CronusFlowModuleDbContext, CancellationToken, Task> ApplySchemaExtensionsAsync { get; }

    public Func<CronusFlowModuleDbContext, CancellationToken, Task<CronusFlowSchemaValidation>> ValidateSchemaAsync { get; }
}

public static class CronusFlowModuleSchemaInitializer
{
    public static async Task<CronusFlowSchemaInitializationResult> InitializeAsync(
        CronusFlowModuleSchemaDescriptor descriptor,
        CronusFlowModuleDbContext context,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        ArgumentNullException.ThrowIfNull(context);
        var provider = ResolveProvider(context);
        if (provider.Provider != descriptor.Provider)
        {
            throw new CronusFlowSchemaException(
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
            return new CronusFlowSchemaInitializationResult(
                descriptor.ModuleName,
                CronusFlowSchemaInitializationKind.Current);
        }
        finally
        {
            await context.Database.CloseConnectionAsync().ConfigureAwait(false);
        }
    }

    public static async Task<CronusFlowSchemaValidation> ValidateExistingAsync(
        CronusFlowModuleSchemaDescriptor descriptor,
        CronusFlowModuleDbContext context,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        ArgumentNullException.ThrowIfNull(context);
        var provider = ResolveProvider(context);
        if (provider.Provider != descriptor.Provider)
        {
            throw new CronusFlowSchemaException(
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
                throw new CronusFlowSchemaException(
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

    private static async Task<CronusFlowSchemaInitializationResult> CreateAsync(
        CronusFlowModuleSchemaDescriptor descriptor,
        CronusFlowModuleDbContext context,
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
                throw new CronusFlowSchemaException(
                    $"The schema for module '{descriptor.ModuleName}' failed compatibility validation: {validation.Reason ?? "required objects are missing."}",
                    "schema_invalid");
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return new CronusFlowSchemaInitializationResult(
                descriptor.ModuleName,
                CronusFlowSchemaInitializationKind.Created);
        }
        catch (OperationCanceledException)
        {
            await TryRollbackAsync(transaction).ConfigureAwait(false);
            throw;
        }
        catch (CronusFlowSchemaException)
        {
            await TryRollbackAsync(transaction).ConfigureAwait(false);
            throw;
        }
        catch (Exception exception)
        {
            await TryRollbackAsync(transaction).ConfigureAwait(false);
            throw new CronusFlowSchemaException(
                $"Schema initialization failed for module '{descriptor.ModuleName}': {exception.Message}",
                "schema_initialization_failed");
        }
    }

    private static async Task<CronusFlowSchemaState> ReadStateAsync(
        CronusFlowModuleSchemaDescriptor descriptor,
        CronusFlowModuleDbContext context,
        CancellationToken cancellationToken)
    {
        try
        {
            var state = await context.Set<CronusFlowSchemaState>()
                .AsNoTracking()
                .SingleOrDefaultAsync(item => item.ModuleName == descriptor.ModuleName, cancellationToken)
                .ConfigureAwait(false);
            if (state is null)
            {
                throw new CronusFlowSchemaException(
                    $"The database for module '{descriptor.ModuleName}' has no schema version record and is not recognized.",
                    "schema_unrecognized");
            }

            return state;
        }
        catch (CronusFlowSchemaException)
        {
            throw;
        }
        catch (DbException)
        {
            throw new CronusFlowSchemaException(
                $"The database for module '{descriptor.ModuleName}' has no schema version record and is not recognized; existing data was not changed.",
                "schema_unrecognized");
        }
        catch (InvalidOperationException)
        {
            throw new CronusFlowSchemaException(
                $"The database for module '{descriptor.ModuleName}' has no schema version record and is not recognized; existing data was not changed.",
                "schema_unrecognized");
        }
    }

    private static void EnsureCompatible(
        CronusFlowModuleSchemaDescriptor descriptor,
        CronusFlowSchemaState state,
        string providerName)
    {
        if (!string.Equals(state.Provider, providerName, StringComparison.Ordinal))
        {
            throw new CronusFlowSchemaException(
                $"Module '{descriptor.ModuleName}' was initialized with provider '{state.Provider}' but this build uses '{providerName}'.",
                "schema_provider_mismatch");
        }

        if (state.SchemaVersion > descriptor.SchemaVersion)
        {
            throw new CronusFlowSchemaException(
                $"The schema for module '{descriptor.ModuleName}' is version {state.SchemaVersion}, newer than this build supports ({descriptor.SchemaVersion}).",
                "schema_version_newer");
        }

        if (state.SchemaVersion < descriptor.SchemaVersion)
        {
            throw new CronusFlowSchemaException(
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

    private static ProviderInfo ResolveProvider(CronusFlowModuleDbContext context)
    {
        var providerName = context.Database.ProviderName;
        if (string.Equals(providerName, "Microsoft.EntityFrameworkCore.Sqlite", StringComparison.Ordinal))
        {
            return new ProviderInfo(CronusFlowDataProvider.Sqlite, "sqlite");
        }

        if (string.Equals(providerName, "Npgsql.EntityFrameworkCore.PostgreSQL", StringComparison.Ordinal))
        {
            return new ProviderInfo(CronusFlowDataProvider.PostgreSql, "postgresql");
        }

        if (string.Equals(providerName, "Microsoft.EntityFrameworkCore.SqlServer", StringComparison.Ordinal))
        {
            return new ProviderInfo(CronusFlowDataProvider.SqlServer, "sqlserver");
        }

        throw new CronusFlowSchemaException(
            $"The database provider '{providerName ?? "unknown"}' is not supported for module schema initialization.",
            "schema_provider_unsupported");
    }

    private sealed record ProviderInfo(CronusFlowDataProvider Provider, string ProviderName);
}

public sealed partial class CronusFlowSchemaCoordinator
{
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> Locks = new(
        StringComparer.OrdinalIgnoreCase);

    private readonly CronusFlowDataOptions _options;
    private readonly CronusFlowDiagnosticsCollector? _diagnostics;

    public CronusFlowSchemaCoordinator(
        CronusFlowDataOptions options,
        CronusFlowDiagnosticsCollector? diagnostics = null)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _diagnostics = diagnostics;
    }

    public async Task<IReadOnlyList<CronusFlowSchemaInitializationResult>> InitializeAsync(
        IEnumerable<CronusFlowModuleSchemaDescriptor> descriptors,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(descriptors);
        var list = descriptors.ToArray();
        if (list.Any(descriptor => descriptor is null))
        {
            throw new ArgumentException("Descriptors cannot contain null values.", nameof(descriptors));
        }

        if (list.Any(descriptor => descriptor.Provider != CronusFlowDataProvider.Sqlite))
        {
            throw new NotSupportedException(
                "The SQLite schema coordinator accepts only SQLite module descriptors. Use the PostgreSQL provider runner for PostgreSQL.");
        }

        Directory.CreateDirectory(_options.DataDirectory);
        using var startupLock = AcquireStartupLock();
        try
        {
            var results = new List<CronusFlowSchemaInitializationResult>(list.Length);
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
        CronusFlowModuleSchemaDescriptor descriptor,
        string databasePath,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        if (descriptor.Provider != CronusFlowDataProvider.Sqlite)
        {
            throw new NotSupportedException(
                "The SQLite schema coordinator accepts only SQLite module descriptors.");
        }

        using var context = descriptor.CreateContext(databasePath);
        var validation = await CronusFlowModuleSchemaInitializer
            .ValidateExistingAsync(descriptor, context, cancellationToken)
            .ConfigureAwait(false);
        if (!validation.Valid)
        {
            throw new CronusFlowSchemaException(
                $"The schema for module '{descriptor.ModuleName}' failed compatibility validation: {validation.Reason ?? "required objects are missing."}",
                "schema_invalid");
        }
    }

    private async Task<CronusFlowSchemaInitializationResult> InitializeOneAsync(
        CronusFlowModuleSchemaDescriptor descriptor,
        CancellationToken cancellationToken)
    {
        var databasePath = ResolveDatabasePath(descriptor);
        var started = DateTimeOffset.UtcNow;
        try
        {
            using var context = descriptor.CreateContext(databasePath);
            var result = await CronusFlowModuleSchemaInitializer
                .InitializeAsync(descriptor, context, cancellationToken)
                .ConfigureAwait(false);
            CronusFlowFilePermissions.RestrictOwnerOnly(databasePath);
            Record(descriptor, started, result.Kind.ToString().ToLowerInvariant());
            return result;
        }
        catch (OperationCanceledException)
        {
            Record(descriptor, started, "cancelled");
            throw;
        }
        catch (CronusFlowSchemaException)
        {
            Record(descriptor, started, "error");
            throw;
        }
        catch (Exception exception) when (exception is SqliteException or IOException or UnauthorizedAccessException)
        {
            Record(descriptor, started, "error");
            throw new CronusFlowSchemaException(
                $"Schema initialization failed for module '{descriptor.ModuleName}': {exception.Message}",
                "schema_initialization_failed");
        }
    }

    private string ResolveDatabasePath(CronusFlowModuleSchemaDescriptor descriptor)
    {
        var fileName = descriptor.FileName;
        if (string.IsNullOrWhiteSpace(fileName)
            || fileName != Path.GetFileName(fileName)
            || fileName is "." or "..")
        {
            throw new CronusFlowSchemaException("The module database path is not allowed.", "schema_path_invalid");
        }

        var path = Path.GetFullPath(Path.Combine(_options.DataDirectory, fileName));
        var root = _options.DataDirectory.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase))
        {
            throw new CronusFlowSchemaException("The module database path is not allowed.", "schema_path_invalid");
        }

        return path;
    }

    private IDisposable AcquireStartupLock()
    {
        var semaphore = Locks.GetOrAdd(_options.DataDirectory, _ => new SemaphoreSlim(1, 1));
        if (!semaphore.Wait(0))
        {
            throw new CronusFlowSchemaException(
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
            throw new CronusFlowSchemaException(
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
        CronusFlowModuleSchemaDescriptor descriptor,
        DateTimeOffset started,
        string outcome)
    {
        _diagnostics?.Record(new CronusFlowDiagnosticEvent(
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

public static class CronusFlowSqliteSchema
{
    public static async Task ApplyExtensionsAsync(
        CronusFlowModuleDbContext context,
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

    public static async Task<CronusFlowSchemaValidation> ValidateAsync(
        CronusFlowModuleDbContext context,
        Func<SqliteConnection, CancellationToken, Task<CronusFlowSchemaValidation>> validateAsync,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(validateAsync);
        if (context.Database.GetDbConnection() is not SqliteConnection connection)
        {
            return CronusFlowSchemaValidation.Fail("The module database is not a SQLite connection.");
        }

        if (connection.State != System.Data.ConnectionState.Open)
        {
            await context.Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        }

        return await validateAsync(connection, cancellationToken).ConfigureAwait(false);
    }
}

internal sealed class CronusFlowSchemaState
{
    public string ModuleName { get; set; } = string.Empty;
    public int SchemaVersion { get; set; }
    public string Provider { get; set; } = string.Empty;
    public string InitializedAt { get; set; } = string.Empty;
}
