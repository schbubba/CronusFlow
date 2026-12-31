using System.Collections.Concurrent;
using System.Data.Common;
using System.Diagnostics;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace StoryForge.Data;

public sealed record StoryForgeDiagnosticEvent(
    string Operation,
    long ElapsedMs,
    string Outcome);

public sealed class StoryForgeDiagnosticsCollector
{
    private const int MaxEvents = 256;
    private readonly object _gate = new();
    private readonly Queue<StoryForgeDiagnosticEvent> _events = new();

    public void Record(StoryForgeDiagnosticEvent diagnosticEvent)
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

    public IReadOnlyList<StoryForgeDiagnosticEvent> Snapshot()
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

public static class StoryForgeQueryTags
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

        return query.TagWith($"storyforge:{operation}");
    }
}

/// <summary>
/// Records only allowlisted StoryForge query-tag operation names, durations and outcomes.
/// It never records SQL text, parameters, row values, paths or connection strings.
/// </summary>
public sealed class StoryForgeDiagnosticsInterceptor : DbCommandInterceptor
{
    private static readonly Regex TagPattern = new(
        "--\\s*storyforge:([a-z0-9][a-z0-9_.-]{0,63})",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private readonly StoryForgeDiagnosticsCollector? _collector;
    private readonly ConcurrentDictionary<DbCommand, Stopwatch> _timings = new();

    public StoryForgeDiagnosticsInterceptor(StoryForgeDiagnosticsCollector? collector = null)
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
        _collector.Record(new StoryForgeDiagnosticEvent(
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

public static class StoryForgeDbContextOptions
{
    public static DbContextOptionsBuilder Apply(
        DbContextOptionsBuilder builder,
        string databasePath,
        StoryForgeDataProvider provider = StoryForgeDataProvider.Sqlite,
        StoryForgeDiagnosticsCollector? diagnostics = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        if (provider != StoryForgeDataProvider.Sqlite)
        {
            throw new NotSupportedException(
                "This overload carries only the default SQLite file path. Use the optional PostgreSQL provider overload for PostgreSQL.");
        }

        var factory = new StoryForgeSqliteConnectionFactory();
        var connectionString = factory.CreateConnectionString(databasePath);
        builder.UseSqlite(connectionString);
        return AddStoryForgeInterceptors(
            builder,
            diagnostics,
            new StoryForgeSqlitePragmaInterceptor());
    }

    /// <summary>
    /// Applies an explicitly registered optional provider. The host owns the
    /// provider instance, connection configuration and migration assembly; module
    /// contracts never accept connection strings or provider types.
    /// </summary>
    public static DbContextOptionsBuilder Apply(
        DbContextOptionsBuilder builder,
        IStoryForgeDbContextProvider provider,
        StoryForgeDiagnosticsCollector? diagnostics = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(provider);
        if (provider.Provider == StoryForgeDataProvider.Sqlite)
        {
            throw new NotSupportedException(
                "The SQLite provider requires a host-owned database file path.");
        }

        provider.Configure(builder, diagnostics);
        return AddStoryForgeInterceptors(builder, diagnostics);
    }

    private static DbContextOptionsBuilder AddStoryForgeInterceptors(
        DbContextOptionsBuilder builder,
        StoryForgeDiagnosticsCollector? diagnostics,
        params Microsoft.EntityFrameworkCore.Diagnostics.IInterceptor[] providerInterceptors)
    {
        builder
            .EnableSensitiveDataLogging(false)
            .EnableDetailedErrors(false)
            .ReplaceService<
                Microsoft.EntityFrameworkCore.Infrastructure.IModelCacheKeyFactory,
                StoryForgeModelCacheKeyFactory>();
        foreach (var interceptor in providerInterceptors)
        {
            builder.AddInterceptors(interceptor);
        }

        builder.AddInterceptors(
            new StoryForgeDiagnosticsInterceptor(diagnostics),
            new StoryForgeScopeSaveInterceptor());
        return builder;
    }
}
