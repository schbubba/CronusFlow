using StoryForge.App.Security;
using StoryForge.Calendar;

namespace StoryForge.App.Web.Calendar;

internal sealed partial class CalendarSyncWorker
{
    private async Task<OutboxOutcome> ProcessOutboxAsync(
        CalendarSyncOutboxRecord item,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var connection = _store.GetConnection(item.OrganizationId, item.ConnectionId);
        var binding = _store.GetBinding(item.OrganizationId, item.BindingId);
        if (connection is null || binding is null)
        {
            _store.FailOutbox(
                item.OrganizationId,
                item.OutboxId,
                _leaseOwner,
                "binding_missing",
                null,
                now);
            return OutboxOutcome.Failed;
        }

        if (connection.Status != CalendarConnectionStatus.Connected)
        {
            _store.FailOutbox(
                item.OrganizationId,
                item.OutboxId,
                _leaseOwner,
                "connection_not_connected",
                null,
                now);
            await DisableBindingAsync(connection, binding, "connection_disabled", now, item.EventId)
                .ConfigureAwait(false);
            return OutboxOutcome.Disabled;
        }

        if (binding.Status != CalendarSyncBindingStatus.Active)
        {
            _store.FailOutbox(
                item.OrganizationId,
                item.OutboxId,
                _leaseOwner,
                "binding_not_active",
                null,
                now);
            return OutboxOutcome.Disabled;
        }

        var calendar = _store.GetCalendar(item.OrganizationId, binding.CalendarId);
        if (calendar is null || calendar.Status != CalendarStatus.Active)
        {
            await DisableBindingAsync(
                    connection,
                    binding,
                    calendar is null ? "calendar_missing" : "calendar_archived",
                    now,
                    item.EventId)
                .ConfigureAwait(false);
            _store.FailOutbox(
                item.OrganizationId,
                item.OutboxId,
                _leaseOwner,
                "calendar_unavailable",
                null,
                now);
            return OutboxOutcome.Disabled;
        }

        var principal = new RbacPrincipal(
            RbacPrincipal.UserType,
            connection.OwnerUserId,
            OrganizationId: item.OrganizationId);
        var access = _runtime.Policy.AuthorizeCalendar(
            principal,
            binding.CalendarId,
            CalendarAccessLevel.Manage);
        if (!access.IsAllowed)
        {
            await DisableBindingAsync(
                    connection,
                    binding,
                    "permission_lost",
                    now,
                    item.EventId)
                .ConfigureAwait(false);
            _store.FailOutbox(
                item.OrganizationId,
                item.OutboxId,
                _leaseOwner,
                "permission_lost",
                null,
                now);
            return OutboxOutcome.Disabled;
        }

        var calendarEvent = _store.GetEvent(item.OrganizationId, item.EventId, includeCancelled: true);
        if (calendarEvent is null)
        {
            _store.FailOutbox(
                item.OrganizationId,
                item.OutboxId,
                _leaseOwner,
                "event_missing",
                null,
                now);
            return OutboxOutcome.Failed;
        }

        if (!CalendarSyncSnapshot.IsSyncable(calendarEvent))
        {
            _store.FailOutbox(
                item.OrganizationId,
                item.OutboxId,
                _leaseOwner,
                CalendarSyncSnapshot.SkipReason(calendarEvent),
                null,
                now);
            return OutboxOutcome.Skipped;
        }

        CalendarOAuthSecret accessSecret;
        try
        {
            accessSecret = await _runtime
                .ResolveAccessTokenAsync(connection, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (ProviderAuthException)
        {
            await HandleAuthFailureAsync(
                    connection,
                    binding,
                    "scope_revoked",
                    item,
                    now)
                .ConfigureAwait(false);
            return OutboxOutcome.Disabled;
        }
        catch (CalendarVaultException)
        {
            await HandleAuthFailureAsync(
                    connection,
                    binding,
                    "owner_removed",
                    item,
                    now)
                .ConfigureAwait(false);
            return OutboxOutcome.Disabled;
        }
        catch (ProviderTransientException)
        {
            return RetryOrFail(item, "provider_unavailable", now, null);
        }

        var token = accessSecret.AccessToken;
        try
        {
            if (item.Operation == CalendarSyncOutboxOperation.Delete
                || calendarEvent.Status == CalendarEventStatus.Cancelled)
            {
                return await ProcessDeleteAsync(
                        item,
                        connection,
                        binding,
                        calendarEvent,
                        token,
                        now,
                        cancellationToken)
                    .ConfigureAwait(false);
            }

            return await ProcessUpsertAsync(
                    item,
                    connection,
                    binding,
                    calendarEvent,
                    token,
                    now,
                    cancellationToken)
                .ConfigureAwait(false);
        }
        catch (ProviderScopeException)
        {
            await HandleAuthFailureAsync(
                    connection,
                    binding,
                    "scope_revoked",
                    item,
                    now)
                .ConfigureAwait(false);
            return OutboxOutcome.Disabled;
        }
        catch (ProviderAuthException)
        {
            await HandleAuthFailureAsync(
                    connection,
                    binding,
                    "provider_revoked",
                    item,
                    now)
                .ConfigureAwait(false);
            return OutboxOutcome.Disabled;
        }
        catch (ProviderRateLimitException exception)
        {
            return RetryOrFail(item, "rate_limit_exceeded", now, exception.RetryAfter);
        }
        catch (ProviderTransientException exception)
        {
            return RetryOrFail(item, exception.Code, now, null);
        }
        catch (ProviderValidationException exception)
        {
            return RetryOrFail(item, exception.Code, now, null);
        }
        catch (ProviderUnknownOutcomeException)
        {
            _store.MarkOutboxUnknown(
                item.OrganizationId,
                item.OutboxId,
                _leaseOwner,
                "unknown_commit",
                now);
            var reconciled = await ReconcileSingleUnknownAsync(
                    item with
                    {
                        Status = CalendarSyncOutboxStatus.Unknown,
                        LeaseOwner = null,
                        LeaseExpiresAt = null,
                    },
                    connection,
                    binding,
                    calendarEvent,
                    token,
                    now,
                    cancellationToken)
                .ConfigureAwait(false);
            return reconciled switch
            {
                UnknownReconcileResult.Succeeded => OutboxOutcome.Succeeded,
                UnknownReconcileResult.Retried => OutboxOutcome.Retried,
                UnknownReconcileResult.Failed => OutboxOutcome.Failed,
                _ => OutboxOutcome.Unknown,
            };
        }
    }

    private async Task<OutboxOutcome> ProcessUpsertAsync(
        CalendarSyncOutboxRecord item,
        CalendarConnectionRecord connection,
        CalendarSyncBindingRecord binding,
        CalendarEventRecord calendarEvent,
        string accessToken,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var mapping = _store.GetMappingForEvent(
            item.OrganizationId,
            binding.BindingId,
            calendarEvent.EventId);
        var draft = CalendarSyncSnapshot.ToProviderDraft(calendarEvent);
        if (mapping is not null && !string.IsNullOrWhiteSpace(mapping.ICalUid))
        {
            draft = draft with { ICalUid = mapping.ICalUid };
        }

        ProviderMutationResult result;
        if (mapping?.ExternalEventId is { Length: > 0 } externalId)
        {
            var localHash = CalendarSyncSnapshot.Hash(calendarEvent);
            var external = await _runtime.Provider
                .GetEventAsync(
                    accessToken,
                    binding.ExternalCalendarId,
                    externalId,
                    cancellationToken)
                .ConfigureAwait(false);
            var externalHash = external is null || external.Deleted
                ? "provider-deleted"
                : CalendarSyncSnapshot.Hash(external.Draft);
            var externalChanged = external is null
                || external.Deleted
                || !string.Equals(externalHash, mapping.LastSyncedHash, StringComparison.Ordinal)
                || (mapping.ExternalEtag is not null
                    && external.ETag is not null
                    && !string.Equals(mapping.ExternalEtag, external.ETag, StringComparison.Ordinal));
            var localChanged = mapping.LastSyncedLocalVersion != calendarEvent.Version
                || !string.Equals(localHash, mapping.LastSyncedHash, StringComparison.Ordinal);
            if (externalChanged && localChanged)
            {
                if (external is { Deleted: false }
                    && string.Equals(externalHash, localHash, StringComparison.Ordinal))
                {
                    SaveMapping(
                        binding,
                        mapping,
                        calendarEvent.EventId,
                        external.ExternalEventId,
                        external.ETag,
                        external.UpdatedAt,
                        calendarEvent.Version,
                        localHash,
                        mapping.ICalUid,
                        localTombstone: null,
                        externalTombstone: null,
                        now);
                    _store.CompleteOutbox(
                        item.OrganizationId,
                        item.OutboxId,
                        _leaseOwner,
                        external.ExternalEventId,
                        now);
                    MarkBindingSuccess(binding, now);
                    return OutboxOutcome.Succeeded;
                }

                var draftForConflict = external?.Draft
                    ?? CalendarSyncSnapshot.ToProviderDraft(calendarEvent) with
                    {
                        Status = "cancelled",
                    };
                var conflictExternal = external
                    ?? new ProviderEvent(
                        externalId,
                        mapping.ICalUid,
                        mapping.ExternalEtag,
                        mapping.ExternalUpdatedAt,
                        draftForConflict,
                        Deleted: true);
                var differing = CalendarSyncSnapshot.DifferingFields(
                    calendarEvent,
                    draftForConflict);
                await OpenConflictAsync(
                        connection,
                        binding,
                        calendarEvent,
                        conflictExternal,
                        localHash,
                        externalHash,
                        differing,
                        now)
                    .ConfigureAwait(false);
                _store.FailOutbox(
                    item.OrganizationId,
                    item.OutboxId,
                    _leaseOwner,
                    "conflict_open",
                    null,
                    now);
                return OutboxOutcome.Skipped;
            }

            try
            {
                result = await _runtime.Provider
                    .UpdateEventAsync(
                        accessToken,
                        binding.ExternalCalendarId,
                        externalId,
                        draft,
                        mapping.ExternalEtag,
                        cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (ProviderTransientException exception)
                when (exception.Code == "provider_not_found")
            {
                result = await _runtime.Provider
                    .InsertEventAsync(
                        accessToken,
                        binding.ExternalCalendarId,
                        draft,
                        item.IdempotencyKey,
                        cancellationToken)
                    .ConfigureAwait(false);
            }
        }
        else
        {
            result = await _runtime.Provider
                .InsertEventAsync(
                    accessToken,
                    binding.ExternalCalendarId,
                    draft,
                    item.IdempotencyKey,
                    cancellationToken)
                .ConfigureAwait(false);
        }

        SaveMapping(
            binding,
            mapping,
            calendarEvent.EventId,
            result.ExternalEventId,
            result.ETag,
            result.UpdatedAt,
            calendarEvent.Version,
            CalendarSyncSnapshot.Hash(calendarEvent),
            mapping?.ICalUid ?? CalendarSyncSnapshot.ICalUid(calendarEvent),
            localTombstone: null,
            externalTombstone: null,
            now);
        _store.CompleteOutbox(
            item.OrganizationId,
            item.OutboxId,
            _leaseOwner,
            result.ExternalEventId,
            now);
        MarkBindingSuccess(binding, now);
        _bindingFailures.Remove(binding.BindingId);
        return OutboxOutcome.Succeeded;
    }

    private async Task<OutboxOutcome> ProcessDeleteAsync(
        CalendarSyncOutboxRecord item,
        CalendarConnectionRecord connection,
        CalendarSyncBindingRecord binding,
        CalendarEventRecord calendarEvent,
        string accessToken,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var mapping = _store.GetMappingForEvent(
            item.OrganizationId,
            binding.BindingId,
            calendarEvent.EventId);
        if (mapping?.ExternalEventId is { Length: > 0 } externalId)
        {
            try
            {
                await _runtime.Provider
                    .DeleteEventAsync(
                        accessToken,
                        binding.ExternalCalendarId,
                        externalId,
                        mapping.ExternalEtag,
                        cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (ProviderTransientException exception)
                when (exception.Code == "provider_not_found")
            {
                // Already missing is success.
            }
        }

        if (mapping is not null)
        {
            SaveMapping(
                binding,
                mapping,
                calendarEvent.EventId,
                mapping.ExternalEventId,
                mapping.ExternalEtag,
                mapping.ExternalUpdatedAt,
                calendarEvent.Version,
                CalendarSyncSnapshot.Hash(calendarEvent),
                mapping.ICalUid,
                localTombstone: calendarEvent.CancelledAt ?? now,
                externalTombstone: now,
                now);
        }

        _store.CompleteOutbox(
            item.OrganizationId,
            item.OutboxId,
            _leaseOwner,
            mapping?.ExternalEventId,
            now);
        MarkBindingSuccess(binding, now);
        _bindingFailures.Remove(binding.BindingId);
        return OutboxOutcome.Succeeded;
    }
}
