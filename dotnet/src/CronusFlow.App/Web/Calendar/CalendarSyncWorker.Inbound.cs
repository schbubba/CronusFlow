using CronusFlow.App.Security;
using CronusFlow.Calendar;

namespace CronusFlow.App.Web.Calendar;

internal sealed partial class CalendarSyncWorker
{
    // ---------------------------------------------------------------------
    // Inbound two-way sync (feature-gated by CalendarGoogleOptions.TwoWayEnabled)
    // ---------------------------------------------------------------------

    public async Task<CalendarSyncInboundResult> RunInboundAsync(
        string organizationId,
        DateTimeOffset? now = null,
        string? connectionId = null,
        CancellationToken cancellationToken = default)
    {
        if (!_runtime.TwoWayEnabled)
        {
            return new CalendarSyncInboundResult(false, 0, 0, 0, 0, 0);
        }

        var nowUtc = (now ?? DateTimeOffset.UtcNow).ToUniversalTime();
        var bindingsRun = 0;
        var applied = 0;
        var conflicts = 0;
        var skipped = 0;
        var failed = 0;
        foreach (var connection in _store.ListConnections(organizationId))
        {
            if (!string.IsNullOrWhiteSpace(connectionId)
                && !string.Equals(connection.ConnectionId, connectionId, StringComparison.Ordinal))
            {
                continue;
            }

            if (connection.Status != CalendarConnectionStatus.Connected)
            {
                continue;
            }

            foreach (var binding in _store.ListBindingsForConnection(
                         organizationId,
                         connection.ConnectionId))
            {
                if (binding.Direction != CalendarSyncBindingDirection.TwoWay
                    || binding.Status != CalendarSyncBindingStatus.Active)
                {
                    continue;
                }

                bindingsRun++;
                var result = await SyncBindingInboundAsync(
                        connection,
                        binding,
                        nowUtc,
                        cancellationToken)
                    .ConfigureAwait(false);
                applied += result.Applied;
                conflicts += result.Conflicts;
                skipped += result.Skipped;
                failed += result.Failed;
            }
        }

        return new CalendarSyncInboundResult(
            true,
            bindingsRun,
            applied,
            conflicts,
            skipped,
            failed);
    }

    private sealed record InboundApplyResult(int Applied, int Conflicts, int Skipped, int Failed);

    private async Task<InboundApplyResult> SyncBindingInboundAsync(
        CalendarConnectionRecord connection,
        CalendarSyncBindingRecord binding,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var calendar = _store.GetCalendar(binding.OrganizationId, binding.CalendarId);
        if (calendar is null || calendar.Status != CalendarStatus.Active)
        {
            await DisableBindingAsync(
                    connection,
                    binding,
                    calendar is null ? "calendar_missing" : "calendar_archived",
                    now,
                    null)
                .ConfigureAwait(false);
            return new InboundApplyResult(0, 0, 0, 1);
        }

        var principal = new RbacPrincipal(
            RbacPrincipal.UserType,
            connection.OwnerUserId,
            OrganizationId: binding.OrganizationId);
        if (!_runtime.Policy.AuthorizeCalendar(
                principal,
                binding.CalendarId,
                CalendarAccessLevel.Manage).IsAllowed)
        {
            await DisableBindingAsync(connection, binding, "permission_lost", now, null)
                .ConfigureAwait(false);
            return new InboundApplyResult(0, 0, 0, 1);
        }

        CalendarOAuthSecret secret;
        try
        {
            secret = await _runtime
                .ResolveAccessTokenAsync(connection, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (ProviderAuthException)
        {
            await HandleAuthFailureAsync(
                    connection,
                    binding,
                    "scope_revoked",
                    item: null,
                    now)
                .ConfigureAwait(false);
            return new InboundApplyResult(0, 0, 0, 1);
        }
        catch (ProviderTransientException)
        {
            await RecordBindingFailureAsync(connection, binding, "provider_unavailable", now)
                .ConfigureAwait(false);
            return new InboundApplyResult(0, 0, 0, 1);
        }
        catch (CalendarVaultException)
        {
            await HandleAuthFailureAsync(
                    connection,
                    binding,
                    "owner_removed",
                    item: null,
                    now)
                .ConfigureAwait(false);
            return new InboundApplyResult(0, 0, 0, 1);
        }

        var fullSync = string.IsNullOrWhiteSpace(binding.SyncToken);
        ProviderEventPage? finalPage = null;
        var collected = new List<ProviderEvent>();
        try
        {
            finalPage = await FetchPagesAsync(
                    secret.AccessToken,
                    binding.ExternalCalendarId,
                    binding.SyncToken,
                    collected,
                    cancellationToken)
                .ConfigureAwait(false);
        }
        catch (ProviderFullSyncRequiredException)
        {
            fullSync = true;
            collected.Clear();
            try
            {
                finalPage = await FetchPagesAsync(
                        secret.AccessToken,
                        binding.ExternalCalendarId,
                        syncToken: null,
                        collected,
                        cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is ProviderAuthException
                or ProviderTransientException
                or ProviderRateLimitException
                or ProviderValidationException
                or ProviderUnknownOutcomeException)
            {
                await RecordBindingFailureAsync(connection, binding, "full_sync_failed", now)
                    .ConfigureAwait(false);
                return new InboundApplyResult(0, 0, 0, 1);
            }
        }
        catch (ProviderAuthException)
        {
            await HandleAuthFailureAsync(
                    connection,
                    binding,
                    "scope_revoked",
                    item: null,
                    now)
                .ConfigureAwait(false);
            return new InboundApplyResult(0, 0, 0, 1);
        }
        catch (ProviderRateLimitException)
        {
            await RecordBindingFailureAsync(connection, binding, "rate_limit_exceeded", now)
                .ConfigureAwait(false);
            return new InboundApplyResult(0, 0, 0, 1);
        }
        catch (ProviderTransientException)
        {
            await RecordBindingFailureAsync(connection, binding, "provider_unavailable", now)
                .ConfigureAwait(false);
            return new InboundApplyResult(0, 0, 0, 1);
        }
        catch (ProviderUnknownOutcomeException)
        {
            await RecordBindingFailureAsync(connection, binding, "provider_unavailable", now)
                .ConfigureAwait(false);
            return new InboundApplyResult(0, 0, 0, 1);
        }
        catch (ProviderValidationException)
        {
            await RecordBindingFailureAsync(connection, binding, "provider_invalid_data", now)
                .ConfigureAwait(false);
            return new InboundApplyResult(0, 0, 0, 1);
        }

        if (finalPage is null || string.IsNullOrWhiteSpace(finalPage.NextSyncToken))
        {
            await RecordBindingFailureAsync(connection, binding, "missing_sync_token", now)
                .ConfigureAwait(false);
            return new InboundApplyResult(0, 0, 0, 1);
        }

        var applied = 0;
        var conflicts = 0;
        var skipped = 0;
        var failed = 0;
        var seenExternalIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var external in collected)
        {
            seenExternalIds.Add(external.ExternalEventId);
            var outcome = await ApplyExternalEventAsync(
                    connection,
                    binding,
                    calendar,
                    external,
                    now,
                    allowDeletion: true,
                    cancellationToken)
                .ConfigureAwait(false);
            applied += outcome.Applied;
            conflicts += outcome.Conflicts;
            skipped += outcome.Skipped;
            failed += outcome.Failed;
        }

        if (fullSync)
        {
            const int mappingPageSize = 500;
            var mappingOffset = 0;
            while (true)
            {
                var mappings = _store.ListMappings(
                    binding.OrganizationId,
                    binding.BindingId,
                    mappingPageSize,
                    mappingOffset);
                if (mappings.Count == 0)
                {
                    break;
                }

                foreach (var mapping in mappings)
                {
                    if (string.IsNullOrWhiteSpace(mapping.ExternalEventId)
                        || seenExternalIds.Contains(mapping.ExternalEventId)
                        || mapping.ExternalTombstoneAt is not null)
                    {
                        continue;
                    }

                    var outcome = await ApplyExternalDeletionAsync(
                            connection,
                            binding,
                            calendar,
                            mapping,
                            now)
                        .ConfigureAwait(false);
                    applied += outcome.Applied;
                    conflicts += outcome.Conflicts;
                    skipped += outcome.Skipped;
                    failed += outcome.Failed;
                }

                mappingOffset += mappings.Count;
                if (mappings.Count < mappingPageSize)
                {
                    break;
                }
            }
        }

        var latest = _store.GetBinding(binding.OrganizationId, binding.BindingId);
        if (latest is not null && latest.Status == CalendarSyncBindingStatus.Active)
        {
            try
            {
                _store.UpdateBinding(
                    latest with
                    {
                        SyncToken = finalPage.NextSyncToken,
                        LastSuccessAt = now,
                        LastErrorCode = null,
                    },
                    latest.Version,
                    now);
            }
            catch (CalendarConflictException)
            {
                failed++;
            }
        }

        _bindingFailures.Remove(binding.BindingId);
        return new InboundApplyResult(applied, conflicts, skipped, failed);
    }

    private async Task<ProviderEventPage> FetchPagesAsync(
        string accessToken,
        string externalCalendarId,
        string? syncToken,
        List<ProviderEvent> collected,
        CancellationToken cancellationToken)
    {
        string? pageToken = null;
        ProviderEventPage? final = null;
        for (var page = 0; page < MaxPages; page++)
        {
            final = await _runtime.Provider
                .ListEventsAsync(
                    accessToken,
                    externalCalendarId,
                    pageToken,
                    syncToken,
                    cancellationToken)
                .ConfigureAwait(false);
            collected.AddRange(final.Events);
            if (collected.Count > MaxItems)
            {
                throw new ProviderValidationException("inbound_item_cap_exceeded");
            }

            pageToken = final.NextPageToken;
            if (string.IsNullOrWhiteSpace(pageToken))
            {
                break;
            }
        }

        if (final is null || !string.IsNullOrWhiteSpace(final.NextPageToken))
        {
            throw new ProviderValidationException("inbound_page_cap_exceeded");
        }

        return final;
    }
}
