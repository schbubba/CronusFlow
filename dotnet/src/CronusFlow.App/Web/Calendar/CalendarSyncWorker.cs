using CronusFlow.Calendar;

namespace CronusFlow.App.Web.Calendar;

internal sealed record CalendarSyncRunResult(
    int Claimed,
    int Succeeded,
    int Retried,
    int Unknown,
    int Skipped,
    int Failed,
    int Disabled);

internal sealed record CalendarSyncInboundResult(
    bool Enabled,
    int Bindings,
    int Applied,
    int Conflicts,
    int Skipped,
    int Failed);

/// <summary>
/// Durable calendar sync worker for outbound outbox dispatch, unknown-outcome
/// reconciliation and two-way incremental inbound sync. The worker resolves
/// tokens only at dispatch time and never logs payloads, tokens or event text.
/// </summary>
internal sealed partial class CalendarSyncWorker
{
    private const int MaxPages = 20;
    private const int MaxItems = 2000;
    private readonly CalendarConnectionRuntime _runtime;
    private readonly ICalendarStore _store;
    private readonly Dictionary<string, int> _bindingFailures = new(StringComparer.Ordinal);
    private readonly string _leaseOwner = "worker-" + Guid.NewGuid().ToString("N");

    public CalendarSyncWorker(CalendarConnectionRuntime runtime)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        _runtime = runtime;
        _store = runtime.Store;
    }

    public async Task<CalendarSyncRunResult> RunOnceAsync(
        DateTimeOffset? now = null,
        string? connectionId = null,
        CancellationToken cancellationToken = default)
    {
        return await RunOnceCoreAsync(now, connectionId, null, cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<CalendarSyncRunResult> RunOnceAsync(
        string organizationId,
        DateTimeOffset? now = null,
        string? connectionId = null,
        CancellationToken cancellationToken = default)
    {
        return await RunOnceCoreAsync(now, connectionId, organizationId, cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task<CalendarSyncRunResult> RunOnceCoreAsync(
        DateTimeOffset? now,
        string? connectionId,
        string? organizationId,
        CancellationToken cancellationToken)
    {
        var nowUtc = (now ?? DateTimeOffset.UtcNow).ToUniversalTime();
        var claimed = _store.ClaimDueOutbox(
            _leaseOwner,
            nowUtc,
            _runtime.Options.OutboxLeaseDuration,
            limit: 50,
            organizationId: organizationId,
            connectionId: connectionId);
        var succeeded = 0;
        var retried = 0;
        var unknown = 0;
        var skipped = 0;
        var failed = 0;
        var disabled = 0;
        var reconciledConnections = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in claimed)
        {
            if (reconciledConnections.Add(item.ConnectionId))
            {
                var reconcileConnection = _store.GetConnection(
                    item.OrganizationId,
                    item.ConnectionId);
                if (reconcileConnection is not null)
                {
                    await ReconcileUnknownForConnectionAsync(
                            reconcileConnection,
                            nowUtc,
                            cancellationToken)
                        .ConfigureAwait(false);
                }
            }

            var outcome = await ProcessOutboxAsync(item, nowUtc, cancellationToken)
                .ConfigureAwait(false);
            succeeded += outcome == OutboxOutcome.Succeeded ? 1 : 0;
            retried += outcome == OutboxOutcome.Retried ? 1 : 0;
            unknown += outcome == OutboxOutcome.Unknown ? 1 : 0;
            skipped += outcome == OutboxOutcome.Skipped ? 1 : 0;
            failed += outcome == OutboxOutcome.Failed ? 1 : 0;
            disabled += outcome == OutboxOutcome.Disabled ? 1 : 0;
        }

        if (_runtime.TwoWayEnabled && !string.IsNullOrWhiteSpace(organizationId))
        {
            var inbound = await RunInboundAsync(
                    organizationId,
                    nowUtc,
                    connectionId,
                    cancellationToken)
                .ConfigureAwait(false);
            skipped += inbound.Skipped;
            failed += inbound.Failed;
        }

        return new CalendarSyncRunResult(
            claimed.Count,
            succeeded,
            retried,
            unknown,
            skipped,
            failed,
            disabled);
    }

    private enum OutboxOutcome
    {
        Succeeded,
        Retried,
        Unknown,
        Skipped,
        Failed,
        Disabled,
    }
}
