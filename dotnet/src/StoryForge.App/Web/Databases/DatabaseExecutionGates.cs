using StoryForge.Databases;

namespace StoryForge.App.Web.Databases;

/// <summary>
/// Bounds concurrent SQLite executions per connection/config version and tracks
/// in-flight cancellation tokens so disable/delete can cancel active queries.
/// </summary>
internal sealed class DatabaseExecutionGates
{
    private readonly object _gate = new();
    private readonly Dictionary<string, ExecutionGate> _gates = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _hostWide = new(16, 16);

    public async Task<DatabaseExecutionLease> AcquireAsync(
        string organizationId,
        string connectionId,
        int configVersion,
        int maxConcurrent,
        TimeSpan waitTimeout,
        CancellationToken cancellationToken)
    {
        if (maxConcurrent < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(maxConcurrent));
        }

        ExecutionGate gate;
        string key;
        lock (_gate)
        {
            key = Key(organizationId, connectionId, configVersion);
            if (!_gates.TryGetValue(key, out gate!))
            {
                gate = new ExecutionGate(organizationId, connectionId, maxConcurrent);
                _gates[key] = gate;
            }
        }

        var acquired = await gate.Semaphore.WaitAsync(waitTimeout, cancellationToken)
            .ConfigureAwait(false);
        if (!acquired)
        {
            throw Busy();
        }

        try
        {
            var hostAcquired = await _hostWide.WaitAsync(waitTimeout, cancellationToken)
                .ConfigureAwait(false);
            if (!hostAcquired)
            {
                throw Busy();
            }

            return DatabaseExecutionLease.Create(gate, _hostWide, cancellationToken);
        }
        catch
        {
            gate.Semaphore.Release();
            throw;
        }
    }

    public void CancelConnection(string organizationId, string connectionId)
    {
        List<ExecutionGate> matching = [];
        lock (_gate)
        {
            foreach (var pair in _gates.ToArray())
            {
                if (pair.Value.Matches(organizationId, connectionId))
                {
                    matching.Add(pair.Value);
                    _gates.Remove(pair.Key);
                }
            }
        }

        foreach (var gate in matching)
        {
            gate.Cancel();
        }
    }

    private static DatabaseException Busy() =>
        new(
            503,
            DatabaseErrorCodes.Busy,
            "The database connection is busy; try again later.");

    private static string Key(string organizationId, string connectionId, int configVersion) =>
        $"{organizationId}\u001f{connectionId}\u001f{configVersion.ToString(System.Globalization.CultureInfo.InvariantCulture)}";

    internal sealed class ExecutionGate
    {
        private readonly object _lock = new();
        private readonly HashSet<CancellationTokenSource> _active = [];

        public ExecutionGate(string organizationId, string connectionId, int maxConcurrent)
        {
            OrganizationId = organizationId;
            ConnectionId = connectionId;
            Semaphore = new SemaphoreSlim(maxConcurrent, maxConcurrent);
            Cancellation = new CancellationTokenSource();
        }

        public string OrganizationId { get; }

        public string ConnectionId { get; }

        public SemaphoreSlim Semaphore { get; }

        public CancellationTokenSource Cancellation { get; }

        public bool Matches(string organizationId, string connectionId) =>
            string.Equals(OrganizationId, organizationId, StringComparison.Ordinal)
            && string.Equals(ConnectionId, connectionId, StringComparison.Ordinal);

        public void Add(CancellationTokenSource source)
        {
            lock (_lock)
            {
                _active.Add(source);
            }
        }

        public void Remove(CancellationTokenSource source)
        {
            lock (_lock)
            {
                _active.Remove(source);
            }
        }

        public void Cancel()
        {
            try
            {
                Cancellation.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }

            lock (_lock)
            {
                foreach (var source in _active)
                {
                    try
                    {
                        source.Cancel();
                    }
                    catch (ObjectDisposedException)
                    {
                    }
                }
            }
        }
    }
}

internal sealed class DatabaseExecutionLease : IDisposable
{
    private readonly DatabaseExecutionGates.ExecutionGate _gate;
    private readonly SemaphoreSlim _hostWide;
    private readonly CancellationTokenSource _source;
    private int _disposed;

    private DatabaseExecutionLease(
        DatabaseExecutionGates.ExecutionGate gate,
        SemaphoreSlim hostWide,
        CancellationTokenSource source)
    {
        _gate = gate;
        _hostWide = hostWide;
        _source = source;
    }

    public CancellationToken CancellationToken => _source.Token;

    internal static DatabaseExecutionLease Create(
        DatabaseExecutionGates.ExecutionGate gate,
        SemaphoreSlim hostWide,
        CancellationToken cancellationToken)
    {
        var source = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken,
            gate.Cancellation.Token);
        gate.Add(source);
        return new DatabaseExecutionLease(gate, hostWide, source);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _gate.Remove(_source);
        _source.Dispose();
        _hostWide.Release();
        _gate.Semaphore.Release();
    }
}
