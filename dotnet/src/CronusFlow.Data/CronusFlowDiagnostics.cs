using System.Collections.Concurrent;
using System.Data.Common;
using System.Diagnostics;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace CronusFlow.Data;

public sealed record CronusFlowDiagnosticEvent(
    string Operation,
    long ElapsedMs,
    string Outcome);

public sealed class CronusFlowDiagnosticsCollector
{
    private const int MaxEvents = 256;
    private readonly object _gate = new();
    private readonly Queue<CronusFlowDiagnosticEvent> _events = new();

    public void Record(CronusFlowDiagnosticEvent diagnosticEvent)
    {
        ArgumentNullException.ThrowIfNull(diagnosticEvent);
        lock (_gate)
        {
            while (_events.Count >= MaxEvents)
            {
                _events.Dequeue();
            }

            _events.Enqueue(diagnosticEvent);
        }
    }

    public IReadOnlyList<CronusFlowDiagnosticEvent> Snapshot()
    {
        lock (_gate)
        {
            return _events.ToArray();
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _events.Clear();
        }
    }
}

public static class CronusFlowQueryTags
{
    private static readonly Regex OperationPattern = new(
        "^[a-z0-9][a-z0-9_.-]{0,63}$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public static IQueryable<T> Tag<T>(IQueryable<T> query, string operation)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (string.IsNullOrWhiteSpace(operation) || !OperationPattern.IsMatch(operation))
        {
            throw new ArgumentException("A bounded lowercase operation name is required.", nameof(operation));
        }

        return query.TagWith($"cronusflow:{operation}");
    }
}

/// <summary>
/// Records only allowlisted CronusFlow query-tag operation names, durations and outcomes.
/// It never records SQL text, parameters, row values, paths or connection strings.
/// </summary>
public sealed class CronusFlowDiagnosticsInterceptor : DbCommandInterceptor
{
    private static readonly Regex TagPattern = new(
        "--\\s*cronusflow:([a-z0-9][a-z0-9_.-]{0,63})",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private readonly CronusFlowDiagnosticsCollector? _collector;
    private readonly ConcurrentDictionary<DbCommand, Stopwatch> _timings = new();

    public CronusFlowDiagnosticsInterceptor(CronusFlowDiagnosticsCollector? collector = null)
    {
        _collector = collector;
    }

    public override InterceptionResult<int> NonQueryExecuting(
        DbCommand command,
        CommandEventData eventData,
        InterceptionResult<int> result)
    {
        Start(command);
        return result;
    }

    public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
        DbCommand command,
        CommandEventData eventData,
        InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        Start(command);
        return ValueTask.FromResult(result);
    }

    public override int NonQueryExecuted(
        DbCommand command,
        CommandExecutedEventData eventData,
        int result)
    {
        Stop(command, "ok");
        return result;
    }

    public override ValueTask<int> NonQueryExecutedAsync(
        DbCommand command,
        CommandExecutedEventData eventData,
        int result,
        CancellationToken cancellationToken = default)
    {
        Stop(command, "ok");
        return ValueTask.FromResult(result);
    }

    public override InterceptionResult<DbDataReader> ReaderExecuting(
        DbCommand command,
        CommandEventData eventData,
        InterceptionResult<DbDataReader> result)
    {
        Start(command);
        return result;
    }

    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
        DbCommand command,
        CommandEventData eventData,
        InterceptionResult<DbDataReader> result,
        CancellationToken cancellationToken = default)
    {
        Start(command);
        return ValueTask.FromResult(result);
    }

    public override DbDataReader ReaderExecuted(
        DbCommand command,
        CommandExecutedEventData eventData,
        DbDataReader result)
    {
        Stop(command, "ok");
        return result;
    }

    public override ValueTask<DbDataReader> ReaderExecutedAsync(
        DbCommand command,
        CommandExecutedEventData eventData,
        DbDataReader result,
        CancellationToken cancellationToken = default)
    {
        Stop(command, "ok");
        return ValueTask.FromResult(result);
    }

    public override InterceptionResult<object> ScalarExecuting(
        DbCommand command,
        CommandEventData eventData,
        InterceptionResult<object> result)
    {
        Start(command);
        return result;
    }

    public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(
        DbCommand command,
        CommandEventData eventData,
        InterceptionResult<object> result,
        CancellationToken cancellationToken = default)
    {
        Start(command);
        return ValueTask.FromResult(result);
    }

    public override object? ScalarExecuted(
        DbCommand command,
        CommandExecutedEventData eventData,
        object? result)
    {
        Stop(command, "ok");
        return result;
    }

    public override ValueTask<object?> ScalarExecutedAsync(
        DbCommand command,
        CommandExecutedEventData eventData,
        object? result,
        CancellationToken cancellationToken = default)
    {
        Stop(command, "ok");
        return ValueTask.FromResult(result);
    }

    public override void CommandFailed(
        DbCommand command,
        CommandErrorEventData eventData)
    {
        Stop(command, "error");
    }

    public override Task CommandFailedAsync(
        DbCommand command,
        CommandErrorEventData eventData,
        CancellationToken cancellationToken = default)
    {
        Stop(command, "error");
        return Task.CompletedTask;
    }

    private void Start(DbCommand command)
    {
        if (_collector is null || command is null)
        {
            return;
        }

        _timings[command] = Stopwatch.StartNew();
    }

    private void Stop(DbCommand command, string outcome)
    {
        if (_collector is null || command is null || !_timings.TryRemove(command, out var stopwatch))
        {
            return;
        }

        stopwatch.Stop();
        _collector.Record(new CronusFlowDiagnosticEvent(
            OperationFromTag(command.CommandText),
            stopwatch.ElapsedMilliseconds,
            outcome));
    }

    private static string OperationFromTag(string? commandText)
    {
        if (string.IsNullOrEmpty(commandText))
        {
            return "unknown";
        }

        var match = TagPattern.Match(commandText);
        return match.Success ? match.Groups[1].Value : "unknown";
    }
}

public static class CronusFlowDbContextOptions
{
    public static DbContextOptionsBuilder Apply(
        DbContextOptionsBuilder builder,
        string databasePath,
        CronusFlowDataProvider provider = CronusFlowDataProvider.Sqlite,
        CronusFlowDiagnosticsCollector? diagnostics = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        if (provider != CronusFlowDataProvider.Sqlite)
        {
            throw new NotSupportedException(
                "This overload carries only the default SQLite file path. Use the optional PostgreSQL provider overload for PostgreSQL.");
        }

        var factory = new CronusFlowSqliteConnectionFactory();
        var connectionString = factory.CreateConnectionString(databasePath);
        builder.UseSqlite(connectionString);
        return AddCronusFlowInterceptors(
            builder,
            diagnostics,
            new CronusFlowSqlitePragmaInterceptor());
    }

    /// <summary>
    /// Applies an explicitly registered optional provider. The host owns the
    /// provider instance, connection configuration and migration assembly; module
    /// contracts never accept connection strings or provider types.
    /// </summary>
    public static DbContextOptionsBuilder Apply(
        DbContextOptionsBuilder builder,
        ICronusFlowDbContextProvider provider,
        CronusFlowDiagnosticsCollector? diagnostics = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(provider);
        if (provider.Provider == CronusFlowDataProvider.Sqlite)
        {
            throw new NotSupportedException(
                "The SQLite provider requires a host-owned database file path.");
        }

        provider.Configure(builder, diagnostics);
        return AddCronusFlowInterceptors(builder, diagnostics);
    }

    private static DbContextOptionsBuilder AddCronusFlowInterceptors(
        DbContextOptionsBuilder builder,
        CronusFlowDiagnosticsCollector? diagnostics,
        params Microsoft.EntityFrameworkCore.Diagnostics.IInterceptor[] providerInterceptors)
    {
        builder
            .EnableSensitiveDataLogging(false)
            .EnableDetailedErrors(false)
            .ReplaceService<
                Microsoft.EntityFrameworkCore.Infrastructure.IModelCacheKeyFactory,
                CronusFlowModelCacheKeyFactory>();
        foreach (var interceptor in providerInterceptors)
        {
            builder.AddInterceptors(interceptor);
        }

        builder.AddInterceptors(
            new CronusFlowDiagnosticsInterceptor(diagnostics),
            new CronusFlowScopeSaveInterceptor());
        return builder;
    }
}
