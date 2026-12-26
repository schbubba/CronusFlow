using StoryForge.Calendar;

namespace StoryForge.App.Web.Calendar;

internal sealed partial class CalendarSyncWorker
{
    public async Task ReconcileUnknownForConnectionAsync(
        CalendarConnectionRecord connection,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var unknowns = _store
            .ListOutbox(connection.OrganizationId, CalendarSyncOutboxStatus.Unknown, 200)
            .Where(item => string.Equals(item.ConnectionId, connection.ConnectionId, StringComparison.Ordinal))
            .ToArray();
        if (unknowns.Length == 0)
        {
            return;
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
            return;
        }
        catch (ProviderTransientException)
        {
            return;
        }
        catch (CalendarVaultException)
        {
            return;
        }

        foreach (var item in unknowns)
        {
            var binding = _store.GetBinding(item.OrganizationId, item.BindingId);
            var calendarEvent = _store.GetEvent(
                item.OrganizationId,
                item.EventId,
                includeCancelled: true);
            if (binding is null || calendarEvent is null)
            {
                continue;
            }

            await ReconcileSingleUnknownAsync(
                    item,
                    connection,
                    binding,
                    calendarEvent,
                    secret.AccessToken,
                    now,
                    cancellationToken)
                .ConfigureAwait(false);
        }
    }

    private async Task<UnknownReconcileResult> ReconcileSingleUnknownAsync(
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
        ProviderEvent? existing;
        try
        {
            existing = mapping?.ExternalEventId is { Length: > 0 } externalId
                ? await _runtime.Provider
                    .GetEventAsync(
                        accessToken,
                        binding.ExternalCalendarId,
                        externalId,
                        cancellationToken)
                    .ConfigureAwait(false)
                : await _runtime.Provider
                    .FindEventByICalUidAsync(
                        accessToken,
                        binding.ExternalCalendarId,
                        mapping?.ICalUid ?? CalendarSyncSnapshot.ICalUid(calendarEvent),
                        cancellationToken)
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
            return UnknownReconcileResult.Unknown;
        }
        catch (ProviderTransientException)
        {
            return UnknownReconcileResult.Unknown;
        }

        if (item.Operation == CalendarSyncOutboxOperation.Delete
            || calendarEvent.Status == CalendarEventStatus.Cancelled)
        {
            if (existing is null || existing.Deleted)
            {
                _store.ResolveUnknownOutbox(
                    item.OrganizationId,
                    item.OutboxId,
                    succeeded: true,
                    existing?.ExternalEventId ?? mapping?.ExternalEventId,
                    errorCode: null,
                    nextAttemptAt: null,
                    now);
                if (mapping is not null)
                {
                    SaveMapping(
                        binding,
                        mapping,
                        calendarEvent.EventId,
                        mapping.ExternalEventId,
                        existing?.ETag ?? mapping.ExternalEtag,
                        existing?.UpdatedAt ?? mapping.ExternalUpdatedAt,
                        calendarEvent.Version,
                        CalendarSyncSnapshot.Hash(calendarEvent),
                        mapping.ICalUid,
                        calendarEvent.CancelledAt ?? now,
                        now,
                        now);
                }

                MarkBindingSuccess(binding, now);
                return UnknownReconcileResult.Succeeded;
            }
        }
        else if (existing is { Deleted: false })
        {
            SaveMapping(
                binding,
                mapping,
                calendarEvent.EventId,
                existing.ExternalEventId,
                existing.ETag,
                existing.UpdatedAt,
                calendarEvent.Version,
                CalendarSyncSnapshot.Hash(calendarEvent),
                mapping?.ICalUid ?? CalendarSyncSnapshot.ICalUid(calendarEvent),
                localTombstone: null,
                externalTombstone: null,
                now);
            _store.ResolveUnknownOutbox(
                item.OrganizationId,
                item.OutboxId,
                succeeded: true,
                existing.ExternalEventId,
                errorCode: null,
                nextAttemptAt: null,
                now);
            MarkBindingSuccess(binding, now);
            return UnknownReconcileResult.Succeeded;
        }

        var nextDelay = Backoff(item.Attempts);
        var next = item.Attempts >= _runtime.Options.MaxOutboxAttempts
            ? (DateTimeOffset?)null
            : now.Add(nextDelay);
        _store.ResolveUnknownOutbox(
            item.OrganizationId,
            item.OutboxId,
            succeeded: false,
            externalEventId: null,
            errorCode: "unknown_not_found",
            nextAttemptAt: next,
            now);
        return next is null ? UnknownReconcileResult.Failed : UnknownReconcileResult.Retried;
    }

    private enum UnknownReconcileResult
    {
        Succeeded,
        Retried,
        Failed,
        Unknown,
    }

    private OutboxOutcome RetryOrFail(
        CalendarSyncOutboxRecord item,
        string errorCode,
        DateTimeOffset now,
        TimeSpan? retryAfter)
    {
        var maxAttempts = _runtime.Options.MaxOutboxAttempts;
        if (item.Attempts >= maxAttempts)
        {
            _store.FailOutbox(
                item.OrganizationId,
                item.OutboxId,
                _leaseOwner,
                errorCode,
                null,
                now);
            return OutboxOutcome.Failed;
        }

        var delay = retryAfter is { } rateDelay && rateDelay > TimeSpan.Zero
            ? rateDelay
            : Backoff(item.Attempts);
        if (delay > TimeSpan.FromMinutes(5))
        {
            delay = TimeSpan.FromMinutes(5);
        }

        _store.FailOutbox(
            item.OrganizationId,
            item.OutboxId,
            _leaseOwner,
            errorCode,
            now.Add(delay),
            now);
        return OutboxOutcome.Retried;
    }

    private TimeSpan Backoff(int attempts)
    {
        var exponent = Math.Clamp(attempts - 1, 0, 8);
        var seconds = _runtime.Options.RetryBaseDelay.TotalSeconds * Math.Pow(2, exponent);
        return TimeSpan.FromSeconds(Math.Clamp(seconds, 1, 300));
    }

    private Task HandleAuthFailureAsync(
        CalendarConnectionRecord connection,
        CalendarSyncBindingRecord binding,
        string reasonCode,
        CalendarSyncOutboxRecord? item,
        DateTimeOffset now)
    {
        _runtime.RecordConnectionChangedBackground(
            connection,
            ["status"],
            "needs_reauth",
            binding.BindingId,
            binding.CalendarId);
        var updatedConnection = _store.UpdateConnection(
            connection with
            {
                Status = CalendarConnectionStatus.NeedsReauth,
            },
            connection.Version,
            now);
        _ = updatedConnection;
        if (binding.Status != CalendarSyncBindingStatus.Disabled)
        {
            _runtime.RecordSyncDisabledBackground(
                connection,
                binding,
                reasonCode,
                item?.EventId);
            _store.UpdateBinding(
                binding with
                {
                    Status = CalendarSyncBindingStatus.Disabled,
                    LastErrorCode = reasonCode,
                },
                binding.Version,
                now);
        }

        _store.StopOutboxForConnection(
            connection.OrganizationId,
            connection.ConnectionId,
            reasonCode,
            now);
        if (item is not null)
        {
            try
            {
                _store.FailOutbox(
                    item.OrganizationId,
                    item.OutboxId,
                    _leaseOwner,
                    "needs_reauth",
                    null,
                    now);
            }
            catch (CalendarConflictException)
            {
            }
        }

        return Task.CompletedTask;
    }

    private async Task DisableBindingAsync(
        CalendarConnectionRecord connection,
        CalendarSyncBindingRecord binding,
        string reasonCode,
        DateTimeOffset now,
        string? eventId)
    {
        if (binding.Status == CalendarSyncBindingStatus.Disabled)
        {
            return;
        }

        _runtime.RecordSyncDisabledBackground(connection, binding, reasonCode, eventId);
        try
        {
            _store.UpdateBinding(
                binding with
                {
                    Status = CalendarSyncBindingStatus.Disabled,
                    LastErrorCode = reasonCode,
                },
                binding.Version,
                now);
        }
        catch (CalendarConflictException)
        {
        }

        await Task.CompletedTask.ConfigureAwait(false);
    }

    private void MarkBindingSuccess(CalendarSyncBindingRecord binding, DateTimeOffset now)
    {
        var current = _store.GetBinding(binding.OrganizationId, binding.BindingId);
        if (current is null || current.Status == CalendarSyncBindingStatus.Disabled)
        {
            return;
        }

        try
        {
            _store.UpdateBinding(
                current with
                {
                    LastSuccessAt = now,
                    LastErrorCode = null,
                },
                current.Version,
                now);
        }
        catch (CalendarConflictException)
        {
        }
    }

    private void SaveMapping(
        CalendarSyncBindingRecord binding,
        CalendarSyncMappingRecord? existing,
        string eventId,
        string? externalEventId,
        string? etag,
        DateTimeOffset? externalUpdatedAt,
        int localVersion,
        string hash,
        string iCalUid,
        DateTimeOffset? localTombstone,
        DateTimeOffset? externalTombstone,
        DateTimeOffset now)
    {
        if (existing is null)
        {
            var created = _store.CreateMapping(new CalendarSyncMappingRecord(
                CalendarIds.NewSyncMapping(),
                binding.OrganizationId,
                binding.BindingId,
                eventId,
                binding.ExternalCalendarId,
                externalEventId,
                string.IsNullOrWhiteSpace(iCalUid)
                    ? $"{eventId}@storyforge"
                    : iCalUid,
                etag,
                externalUpdatedAt,
                localVersion,
                hash,
                localTombstone,
                externalTombstone,
                now,
                now));
            _ = created;
            return;
        }

        _store.UpdateMapping(
            existing with
            {
                ExternalEventId = externalEventId ?? existing.ExternalEventId,
                ExternalEtag = etag ?? existing.ExternalEtag,
                ExternalUpdatedAt = externalUpdatedAt ?? existing.ExternalUpdatedAt,
                LastSyncedLocalVersion = localVersion,
                LastSyncedHash = hash,
                LocalTombstoneAt = localTombstone,
                ExternalTombstoneAt = externalTombstone,
                UpdatedAt = now,
            },
            existing.UpdatedAt);
    }
}
