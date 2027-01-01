using CronusFlow.Databases;

namespace CronusFlow.App.Web.Databases;

/// <summary>
/// Bounds concurrent database executions per organization network, connection/config
/// version and host, and tracks in-flight cancellation tokens so disable/delete or
/// organization removal can cancel active queries.
/// </summary>
internal sealed class DatabaseExecutionGates
{
    internal const int OrganizationNetworkMaxConcurrent = 4;
    internal const int HostWideMaxConcurrent = 16;

    private readonly object _gate = new();
    private readonly Dictionary<string, ExecutionGate> _gates = new(StringComparer.Ordinal);
    private readonly Dictionary<string, SemaphoreSlim> _organizationNetwork =
        new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _hostWide = new(HostWideMaxConcurrent, HostWideMaxConcurrent);

    public async Task<DatabaseExecutionLease> AcquireAsync(
        string organizationId,
        string connectionId,
        int configVersion,
        int maxConcurrent,
        bool isNetwork,
        TimeSpan waitTimeout,
        CancellationToken cancellationToken)
    {
        if (maxConcurrent < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(maxConcurrent));
        }

        if (waitTimeout < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(waitTimeout));
        }

        ExecutionGate gate;
        SemaphoreSlim? organization = null;
        lock (_gate)
        {
            var key = Key(organizationId, connectionId, configVersion);
            if (!_gates.TryGetValue(key, out gate!))
            {
                gate = new ExecutionGate(organizationId, connectionId, maxConcurrent);
                _gates[key] = gate;
            }

            if (isNetwork && !_organizationNetwork.TryGetValue(organizationId, out organization))
            {
                organization = new SemaphoreSlim(
                    OrganizationNetworkMaxConcurrent,
                    OrganizationNetworkMaxConcurrent);
                _organizationNetwork[organizationId] = organization;
            }
        }

        var deadline = Environment.TickCount64
            + (long)Math.Ceiling(Math.Max(0, waitTimeout.TotalMilliseconds));
        var gateAcquired = false;
        var organizationAcquired = false;
        try
        {
            await WaitAsync(gate.Semaphore, deadline, cancellationToken).ConfigureAwait(false);
            gateAcquired = true;
            if (organization is not null)
            {
                await WaitAsync(organization, deadline, cancellationToken).ConfigureAwait(false);
                organizationAcquired = true;
            }

            await WaitAsync(_hostWide, deadline, cancellationToken).ConfigureAwait(false);
            try
            {
                return DatabaseExecutionLease.Create(
                    gate,
                    organization,
                    _hostWide,
                    cancellationToken);
            }
            catch
            {
                _hostWide.Release();
                throw;
            }
        }
        catch
        {
            if (organizationAcquired)
            {
                organization!.Release();
            }

            if (gateAcquired)
            {
                gate.Semaphore.Release();
            }

            throw;
        }
    }

    public void CancelConnection(string organizationId, string connectionId) =>
        Cancel(gate => gate.Matches(organizationId, connectionId));

    public void CancelOrganization(string organizationId) =>
        Cancel(gate => gate.MatchesOrganization(organizationId));

    private void Cancel(Func<ExecutionGate, bool> predicate)
    {
        List<ExecutionGate> matching = [];
        lock (_gate)
        {
            foreach (var pair in _gates.ToArray())
            {
                if (predicate(pair.Value))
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

    private static async Task WaitAsync(
        SemaphoreSlim semaphore,
        long deadline,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var remaining = deadline - Environment.TickCount64;
        if (remaining <= 0)
        {
            throw Busy();
        }

        if (!await semaphore.WaitAsync(TimeSpan.FromMilliseconds(remaining), cancellationToken)
                .ConfigureAwait(false))
        {
            throw Busy();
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

        public bool MatchesOrganization(string organizationId) =>
            string.Equals(OrganizationId, organizationId, StringComparison.Ordinal);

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
    private readonly SemaphoreSlim? _organizationNetwork;
    private readonly SemaphoreSlim _hostWide;
    private readonly CancellationTokenSource _source;
    private int _disposed;

    private DatabaseExecutionLease(
        DatabaseExecutionGates.ExecutionGate gate,
        SemaphoreSlim? organizationNetwork,
        SemaphoreSlim hostWide,
        CancellationTokenSource source)
    {
        _gate = gate;
        _organizationNetwork = organizationNetwork;
        _hostWide = hostWide;
        _source = source;
    }

    public CancellationToken CancellationToken => _source.Token;

    internal static DatabaseExecutionLease Create(
        DatabaseExecutionGates.ExecutionGate gate,
        SemaphoreSlim? organizationNetwork,
        SemaphoreSlim hostWide,
        CancellationToken cancellationToken)
    {
        var source = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken,
            gate.Cancellation.Token);
        gate.Add(source);
        return new DatabaseExecutionLease(gate, organizationNetwork, hostWide, source);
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
        _organizationNetwork?.Release();
        _gate.Semaphore.Release();
    }
}
