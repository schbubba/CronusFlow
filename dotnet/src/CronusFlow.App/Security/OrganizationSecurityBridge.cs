using System.Threading.Channels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using CronusFlow.Organization;

namespace CronusFlow.App.Security;

/// <summary>
/// Host bridge between the security store projection and organization.db.
/// Security writes remain authoritative; failures to reach the module are
/// logged and reported by reconciliation, never by failing the security write.
/// </summary>
internal sealed class OrganizationSecurityBridge
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly Func<string, OrganizationSecurityProjection?> _readSecurityOrganization;
    private readonly Func<string, string, string?, DateTimeOffset, bool>? _writeSecurityProfile;
    private readonly ILogger? _logger;
    private readonly SemaphoreSlim _processingGate = new(1, 1);
    private readonly Channel<SecurityOrganizationChange> _pendingNotifications =
        Channel.CreateUnbounded<SecurityOrganizationChange>(
            new UnboundedChannelOptions { SingleReader = false });

    public OrganizationSecurityBridge(
        IServiceScopeFactory scopeFactory,
        Func<string, OrganizationSecurityProjection?> readSecurityOrganization,
        Func<string, string, string?, DateTimeOffset, bool>? writeSecurityProfile = null,
        ILogger? logger = null)
    {
        _scopeFactory = scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));
        _readSecurityOrganization = readSecurityOrganization
            ?? throw new ArgumentNullException(nameof(readSecurityOrganization));
        _writeSecurityProfile = writeSecurityProfile;
        _logger = logger;
    }

    public static OrganizationSecurityBridge ForStore(
        IServiceScopeFactory scopeFactory,
        SecurityStore store,
        ILogger? logger = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        return new OrganizationSecurityBridge(
            scopeFactory,
            organizationId => store.GetOrganization(organizationId) is { } record
                ? ToProjection(record)
                : null,
            store.ApplyOrganizationProfileProjection,
            logger);
    }

    public static OrganizationSecurityProjection ToProjection(OrganizationRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        return new OrganizationSecurityProjection(
            record.OrganizationId,
            record.Name,
            record.Description,
            record.Status,
            record.CreatedAt,
            record.UpdatedAt);
    }

    public async Task<OrganizationBackfillResult> InitializeAsync(
        Func<IReadOnlyList<OrganizationSecurityProjection>> readSecurityOrganizations,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(readSecurityOrganizations);
        await ProcessPendingAsync(cancellationToken).ConfigureAwait(false);
        return await BackfillAsync(
                readSecurityOrganizations(),
                cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<OrganizationBackfillResult> BackfillAsync(
        IReadOnlyList<OrganizationSecurityProjection> securityOrganizations,
        CancellationToken cancellationToken)
    {
        using var scope = _scopeFactory.CreateScope();
        var administration = scope.ServiceProvider
            .GetRequiredService<IOrganizationAdministrationRepository>();
        return await administration
            .BackfillFromSecurityAsync(securityOrganizations, cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<int> ProcessPendingAsync(CancellationToken cancellationToken)
    {
        await _processingGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await ProcessPendingCoreAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _processingGate.Release();
        }
    }

    private async Task<int> ProcessPendingCoreAsync(CancellationToken cancellationToken)
    {
        var processed = 0;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await RecordQueuedNotificationsAsync(cancellationToken).ConfigureAwait(false);
            IReadOnlyList<OrganizationSyncOutboxMessage> batch;
            using (var scope = _scopeFactory.CreateScope())
            {
                batch = await scope.ServiceProvider
                    .GetRequiredService<IOrganizationAdministrationRepository>()
                    .ListPendingSyncAsync(OrganizationLimits.MaxListLimit, cancellationToken)
                    .ConfigureAwait(false);
            }

            if (batch.Count == 0)
            {
                return processed;
            }

            var hadFailure = false;
            foreach (var message in batch)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    await ProcessMessageAsync(message, cancellationToken).ConfigureAwait(false);
                    await MarkProcessedAsync(
                            message.OrganizationId,
                            message.OutboxId,
                            cancellationToken)
                        .ConfigureAwait(false);
                    processed++;
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    hadFailure = true;
                    await TryRecordFailureAsync(message, exception, cancellationToken)
                        .ConfigureAwait(false);
                    _logger?.LogWarning(
                        exception,
                        "Organization synchronization failed for outbox item {OutboxId} ({OrganizationId}).",
                        message.OutboxId,
                        message.OrganizationId);
                }
            }

            if (hadFailure)
            {
                // Retry the failed items on a later pass so a poison or
                // unavailable item cannot block later outbox events.
                return processed;
            }
        }
    }

    public async Task ProcessPendingBestEffortAsync(CancellationToken cancellationToken)
    {
        try
        {
            await ProcessPendingAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            _logger?.LogWarning(
                exception,
                "Organization synchronization flush failed; pending items remain for retry.");
        }
    }

    public void NotifySecurityOrganizationChanged(
        string organizationId,
        OrganizationRecord? record,
        string eventType)
    {
        try
        {
            var occurredAt = record?.UpdatedAt ?? DateTimeOffset.UtcNow;
            if (!_pendingNotifications.Writer.TryWrite(
                    new SecurityOrganizationChange(organizationId, eventType, occurredAt)))
            {
                _logger?.LogWarning(
                    "Organization projection synchronization could not queue {OrganizationId}; the security store change was kept.",
                    organizationId);
            }
        }
        catch (Exception exception)
        {
            _logger?.LogWarning(
                exception,
                "Organization projection synchronization could not queue {OrganizationId}; the security store change was kept.",
                organizationId);
        }
    }

    public Task<OrganizationVerificationReport> VerifyAsync(
        IReadOnlyList<OrganizationSecurityProjection> securityOrganizations,
        CancellationToken cancellationToken) =>
        new OrganizationReconciliation(_scopeFactory).VerifyAsync(
            securityOrganizations,
            cancellationToken);

    public async Task<int> PruneProcessedAsync(
        DateTimeOffset processedBefore,
        int limit,
        CancellationToken cancellationToken)
    {
        using var scope = _scopeFactory.CreateScope();
        var administration = scope.ServiceProvider
            .GetRequiredService<IOrganizationAdministrationRepository>();
        return await administration
            .PruneProcessedSyncAsync(processedBefore, limit, cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task RecordQueuedNotificationsAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested
            && _pendingNotifications.Reader.TryRead(out var change))
        {
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var administration = scope.ServiceProvider
                    .GetRequiredService<IOrganizationAdministrationRepository>();
                await administration.EnqueueSyncEventAsync(
                        change.OrganizationId,
                        OrganizationSyncDirections.SecurityToOrganization,
                        change.EventType,
                        change.OccurredAt,
                        cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                RequeueNotification(change);
                throw;
            }
            catch (Exception exception)
            {
                // Keep the change queued so a later pass can record it durably.
                RequeueNotification(change);
                _logger?.LogWarning(
                    exception,
                    "Organization projection synchronization could not record {OrganizationId}; the security store change was kept.",
                    change.OrganizationId);
            }
        }
    }

    private void RequeueNotification(SecurityOrganizationChange change)
    {
        if (!_pendingNotifications.Writer.TryWrite(change))
        {
            _logger?.LogWarning(
                "Organization projection synchronization could not requeue {OrganizationId}.",
                change.OrganizationId);
        }
    }

    private async Task ProcessMessageAsync(
        OrganizationSyncOutboxMessage message,
        CancellationToken cancellationToken)
    {
        if (string.Equals(
                message.Direction,
                OrganizationSyncDirections.SecurityToOrganization,
                StringComparison.Ordinal))
        {
            using var scope = _scopeFactory.CreateScope();
            var administration = scope.ServiceProvider
                .GetRequiredService<IOrganizationAdministrationRepository>();
            var current = _readSecurityOrganization(message.OrganizationId);
            if (current is null)
            {
                await administration
                    .DeleteSecurityProjectionAsync(message.OrganizationId, cancellationToken)
                    .ConfigureAwait(false);
                return;
            }

            var eventType = string.Equals(
                message.EventType,
                OrganizationSyncEventTypes.Status,
                StringComparison.Ordinal)
                ? OrganizationSyncEventTypes.Status
                : OrganizationSyncEventTypes.Profile;
            await administration
                .ApplySecurityProjectionAsync(current, eventType, cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        if (!string.Equals(
                message.Direction,
                OrganizationSyncDirections.OrganizationToSecurity,
                StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                "The organization synchronization direction is not supported.");
        }

        CronusFlow.Organization.OrganizationRecord? organization;
        using (var scope = _scopeFactory.CreateScope())
        {
            var administration = scope.ServiceProvider
                .GetRequiredService<IOrganizationAdministrationRepository>();
            organization = await administration
                .GetForSyncAsync(message.OrganizationId, cancellationToken)
                .ConfigureAwait(false);
        }

        if (organization is null)
        {
            return;
        }

        if (_writeSecurityProfile is null)
        {
            throw new InvalidOperationException(
                "The security profile projection writer is not configured.");
        }

        var applied = _writeSecurityProfile(
            organization.OrganizationId,
            organization.DisplayName,
            organization.Description,
            organization.UpdatedAt);
        if (applied)
        {
            return;
        }

        // The security profile is newer than this registry edit. Converge the
        // registry to the authoritative security projection instead of
        // overwriting the newer security values.
        var securityProjection = _readSecurityOrganization(message.OrganizationId);
        using var fallbackScope = _scopeFactory.CreateScope();
        var fallbackAdministration = fallbackScope.ServiceProvider
            .GetRequiredService<IOrganizationAdministrationRepository>();
        if (securityProjection is null)
        {
            await fallbackAdministration
                .DeleteSecurityProjectionAsync(message.OrganizationId, cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        await fallbackAdministration
            .ApplySecurityProjectionAsync(
                securityProjection,
                OrganizationSyncEventTypes.Profile,
                cancellationToken)
            .ConfigureAwait(false);
    }

    private sealed record SecurityOrganizationChange(
        string OrganizationId,
        string EventType,
        DateTimeOffset OccurredAt);

    private async Task MarkProcessedAsync(
        string organizationId,
        string outboxId,
        CancellationToken cancellationToken)
    {
        using var scope = _scopeFactory.CreateScope();
        await scope.ServiceProvider
            .GetRequiredService<IOrganizationAdministrationRepository>()
            .MarkSyncProcessedAsync(
                organizationId,
                outboxId,
                DateTimeOffset.UtcNow,
                cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task TryRecordFailureAsync(
        OrganizationSyncOutboxMessage message,
        Exception exception,
        CancellationToken cancellationToken)
    {
        try
        {
            using var scope = _scopeFactory.CreateScope();
            await scope.ServiceProvider
                .GetRequiredService<IOrganizationAdministrationRepository>()
                .RecordSyncFailureAsync(
                    message.OrganizationId,
                    message.OutboxId,
                    exception.Message,
                    cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception recordFailure)
        {
            _logger?.LogWarning(
                recordFailure,
                "Organization synchronization failure could not be recorded for outbox item {OutboxId}.",
                message.OutboxId);
        }
    }
}
