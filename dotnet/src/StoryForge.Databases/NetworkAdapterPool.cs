namespace StoryForge.Databases;

internal sealed class NetworkAdapterPool : IDisposable
{
    private static readonly TimeSpan IdleLifetime = TimeSpan.FromMinutes(5);

    private readonly object _lock = new();
    private readonly Dictionary<string, PoolEntry> _byKey = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _currentByIdentity = new(StringComparer.Ordinal);
    private readonly INetworkSessionSourceFactory _factory;
    private readonly TimeProvider _time;
    private bool _disposed;

    public NetworkAdapterPool(INetworkSessionSourceFactory factory, TimeProvider? time = null)
    {
        _factory = factory ?? throw new ArgumentNullException(nameof(factory));
        _time = time ?? TimeProvider.System;
    }

    public async Task<PoolLease> AcquireAsync(
        DatabaseAdapterConnection connection,
        string secret,
        CancellationToken cancellationToken)
    {
        var key = NetworkAdapterSupport.PoolKey(connection, secret);
        var identity = NetworkAdapterSupport.IdentityKey(connection);
        PoolEntry entry;
        List<IDisposable> toDispose = [];
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_currentByIdentity.TryGetValue(identity, out var previousKey)
                && !string.Equals(previousKey, key, StringComparison.Ordinal))
            {
                if (_byKey.Remove(previousKey, out var previous))
                {
                    RetireLocked(previous, ref toDispose);
                }

                _currentByIdentity.Remove(identity);
            }

            if (_byKey.TryGetValue(key, out var existing)
                && _time.GetUtcNow() - existing.LastUsed > IdleLifetime)
            {
                _byKey.Remove(key);
                _currentByIdentity.Remove(identity);
                RetireLocked(existing, ref toDispose);
                existing = null;
            }

            if (existing is null)
            {
                var source = _factory.Create(connection, secret);
                existing = new PoolEntry(source, _time.GetUtcNow());
                _byKey[key] = existing;
                _currentByIdentity[identity] = key;
            }

            existing.ActiveLeases++;
            entry = existing;
        }

        DisposeSources(toDispose);

        var semaphoreAcquired = false;
        try
        {
            var acquired = await entry.Semaphore
                .WaitAsync(TimeSpan.FromSeconds(DatabaseLimits.ConnectionOpenTimeoutSeconds), cancellationToken)
                .ConfigureAwait(false);
            if (!acquired)
            {
                throw new DatabaseException(
                    503,
                    DatabaseErrorCodes.Busy,
                    "The database connection is busy; try again later.");
            }

            semaphoreAcquired = true;
            var session = await entry.Source
                .OpenSessionAsync(DatabaseLimits.ConnectionOpenTimeoutSeconds, cancellationToken)
                .ConfigureAwait(false);
            entry.Touch(_time.GetUtcNow());
            return new PoolLease(entry, session, this);
        }
        catch
        {
            if (semaphoreAcquired)
            {
                entry.Semaphore.Release();
            }

            ReleaseLease(entry);
            throw;
        }
    }

    public void DisposePools(string organizationId, string connectionId) =>
        DisposePoolsWithPrefix($"{organizationId}\u001f{connectionId}\u001f");

    public void DisposePoolsForOrganization(string organizationId) =>
        DisposePoolsWithPrefix($"{organizationId}\u001f");

    internal void ReleaseLease(PoolEntry entry)
    {
        IDisposable? toDispose = null;
        lock (_lock)
        {
            entry.ActiveLeases--;
            if (entry.ActiveLeases == 0 && entry.Retired)
            {
                toDispose = entry.Source;
            }
        }

        toDispose?.Dispose();
    }

    private void DisposePoolsWithPrefix(string prefix)
    {
        List<IDisposable> toDispose = [];
        lock (_lock)
        {
            foreach (var pair in _currentByIdentity.ToArray())
            {
                if (!pair.Key.StartsWith(prefix, StringComparison.Ordinal))
                {
                    continue;
                }

                _currentByIdentity.Remove(pair.Key);
                if (_byKey.Remove(pair.Value, out var entry))
                {
                    RetireLocked(entry, ref toDispose);
                }
            }
        }

        DisposeSources(toDispose);
    }

    public void Dispose()
    {
        List<IDisposable> toDispose = [];
        lock (_lock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            foreach (var entry in _byKey.Values)
            {
                RetireLocked(entry, ref toDispose);
            }

            _byKey.Clear();
            _currentByIdentity.Clear();
        }

        DisposeSources(toDispose);
    }

    private static void RetireLocked(PoolEntry entry, ref List<IDisposable> toDispose)
    {
        if (entry.Retired)
        {
            return;
        }

        entry.Retired = true;
        if (entry.ActiveLeases == 0)
        {
            toDispose.Add(entry.Source);
        }
    }

    private static void DisposeSources(List<IDisposable>? sources)
    {
        if (sources is null)
        {
            return;
        }

        foreach (var source in sources)
        {
            source.Dispose();
        }
    }

    internal sealed class PoolEntry
    {
        public PoolEntry(INetworkSessionSource source, DateTimeOffset now)
        {
            Source = source;
            LastUsed = now;
        }

        public INetworkSessionSource Source { get; }

        public SemaphoreSlim Semaphore { get; } = new(5, 5);

        public DateTimeOffset LastUsed { get; private set; }

        public int ActiveLeases { get; set; }

        public bool Retired { get; set; }

        public void Touch(DateTimeOffset now) => LastUsed = now;
    }

    internal sealed class PoolLease : IAsyncDisposable
    {
        private readonly PoolEntry _entry;
        private readonly INetworkQuerySession _session;
        private readonly NetworkAdapterPool _pool;
        private int _disposed;

        public PoolLease(PoolEntry entry, INetworkQuerySession session, NetworkAdapterPool pool)
        {
            _entry = entry;
            _session = session;
            _pool = pool;
        }

        public INetworkQuerySession Session => _session;

        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            try
            {
                await _session.DisposeAsync().ConfigureAwait(false);
            }
            finally
            {
                _entry.Touch(_pool._time.GetUtcNow());
                _entry.Semaphore.Release();
                _pool.ReleaseLease(_entry);
            }
        }
    }
}
