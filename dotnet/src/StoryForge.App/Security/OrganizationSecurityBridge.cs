using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using StoryForge.Organization;

namespace StoryForge.App.Security;

internal sealed record OrganizationDriftEntry(
    string OrganizationId,
    string Kind,
    IReadOnlyList<string> Fields);

internal sealed record OrganizationVerificationReport(
    bool Valid,
    int SecurityCount,
    int RegistryCount,
    int MatchedCount,
    IReadOnlyList<OrganizationDriftEntry> Drifts,
    int PendingSyncCount,
    IReadOnlyList<string> PendingOutboxIds,
    string? Failure);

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
        var processed = 0;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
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

    public void NotifySecurityOrganizationChanged(
        string organizationId,
        OrganizationRecord? record,
        string eventType)
    {
        try
        {
            var occurredAt = record?.UpdatedAt ?? DateTimeOffset.UtcNow;
            HandleSecurityChangeAsync(organizationId, eventType, occurredAt)
                .ConfigureAwait(false)
                .GetAwaiter()
                .GetResult();
        }
        catch (Exception exception)
        {
            _logger?.LogWarning(
                exception,
                "Organization projection synchronization could not record {OrganizationId}; the security store change was kept.",
                organizationId);
        }
    }

    public async Task<OrganizationVerificationReport> VerifyAsync(
        IReadOnlyList<OrganizationSecurityProjection> securityOrganizations,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(securityOrganizations);
        IReadOnlyList<StoryForge.Organization.OrganizationRecord> registry;
        IReadOnlyList<OrganizationSyncOutboxMessage> pending;
        int pendingCount;
        using (var scope = _scopeFactory.CreateScope())
        {
            var administration = scope.ServiceProvider
                .GetRequiredService<IOrganizationAdministrationRepository>();
            registry = await administration
                .ListForReconciliationAsync(cancellationToken)
                .ConfigureAwait(false);
            pending = await administration
                .ListPendingSyncAsync(OrganizationLimits.MaxListLimit, cancellationToken)
                .ConfigureAwait(false);
            pendingCount = await administration
                .CountPendingSyncAsync(cancellationToken)
                .ConfigureAwait(false);
        }

        var registryById = registry.ToDictionary(
            item => item.OrganizationId,
            StringComparer.Ordinal);
        var securityById = new Dictionary<string, OrganizationSecurityProjection>(StringComparer.Ordinal);
        foreach (var projection in securityOrganizations)
        {
            securityById[projection.OrganizationId] = projection;
        }

        var drifts = new List<OrganizationDriftEntry>();
        var matched = 0;
        foreach (var projection in securityById.Values.OrderBy(item => item.OrganizationId, StringComparer.Ordinal))
        {
            if (!registryById.TryGetValue(projection.OrganizationId, out var record))
            {
                drifts.Add(new OrganizationDriftEntry(
                    projection.OrganizationId,
                    "missing_in_registry",
                    []));
                continue;
            }

            var fields = new List<string>();
            if (!string.Equals(record.DisplayName, projection.DisplayName, StringComparison.Ordinal))
            {
                fields.Add("displayName");
            }

            if (!string.Equals(record.Description, projection.Description, StringComparison.Ordinal))
            {
                fields.Add("description");
            }

            if (!string.Equals(record.Status, projection.Status, StringComparison.Ordinal))
            {
                fields.Add("status");
            }

            if (record.CreatedAt != projection.CreatedAt)
            {
                fields.Add("createdAt");
            }

            if (fields.Count > 0)
            {
                drifts.Add(new OrganizationDriftEntry(
                    projection.OrganizationId,
                    "field_mismatch",
                    fields));
            }
            else
            {
                matched++;
            }
        }

        foreach (var record in registryById.Values.OrderBy(item => item.OrganizationId, StringComparer.Ordinal))
        {
            if (securityById.ContainsKey(record.OrganizationId))
            {
                continue;
            }

            drifts.Add(new OrganizationDriftEntry(
                record.OrganizationId,
                "extra_in_registry",
                []));
        }

        var pendingIds = pending.Select(item => item.OutboxId).ToArray();
        var valid = drifts.Count == 0 && pendingCount == 0;
        return new OrganizationVerificationReport(
            valid,
            securityById.Count,
            registryById.Count,
            matched,
            drifts,
            pendingCount,
            pendingIds,
            valid ? null : "Organization registry drift or pending synchronization was found.");
    }

    private async Task HandleSecurityChangeAsync(
        string organizationId,
        string eventType,
        DateTimeOffset occurredAt)
    {
        using (var scope = _scopeFactory.CreateScope())
        {
            var administration = scope.ServiceProvider
                .GetRequiredService<IOrganizationAdministrationRepository>();
            await administration.EnqueueSyncEventAsync(
                    organizationId,
                    OrganizationSyncDirections.SecurityToOrganization,
                    eventType,
                    occurredAt,
                    CancellationToken.None)
                .ConfigureAwait(false);
        }

        await ProcessPendingAsync(CancellationToken.None).ConfigureAwait(false);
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

        StoryForge.Organization.OrganizationRecord? organization;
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
