using System.Text.Json;
using Microsoft.AspNetCore.Http;
using StoryForge.Calendar;
using StoryForge.Calendar.Audit;

namespace StoryForge.App.Web.Calendar;

internal sealed partial class CalendarSyncWorker
{
    private async Task<InboundApplyResult> ApplyExternalEventAsync(
        CalendarConnectionRecord connection,
        CalendarSyncBindingRecord binding,
        CalendarRecord calendar,
        ProviderEvent external,
        DateTimeOffset now,
        bool allowDeletion,
        CancellationToken cancellationToken)
    {
        if (external.Draft.Unsupported)
        {
            return new InboundApplyResult(0, 0, 1, 0);
        }

        if (CalendarSyncSnapshot.ValidateProviderDraft(external.Draft) is not null)
        {
            await RecordBindingFailureAsync(connection, binding, "provider_invalid_data", now)
                .ConfigureAwait(false);
            return new InboundApplyResult(0, 0, 1, 0);
        }

        if (external.Deleted
            || string.Equals(external.Draft.Status, "cancelled", StringComparison.OrdinalIgnoreCase))
        {
            if (!allowDeletion)
            {
                return new InboundApplyResult(0, 0, 1, 0);
            }

            var mapping = _store.GetMappingByExternalEvent(
                binding.OrganizationId,
                binding.BindingId,
                external.ExternalEventId);
            if (mapping is null)
            {
                var uidEventId = CalendarSyncSnapshot.EventIdFromUid(external.ICalUid);
                if (!string.IsNullOrEmpty(uidEventId))
                {
                    mapping = _store.GetMappingForEvent(
                        binding.OrganizationId,
                        binding.BindingId,
                        uidEventId);
                }
            }

            return mapping is null
                ? new InboundApplyResult(0, 0, 1, 0)
                : await ApplyExternalDeletionAsync(
                        connection,
                        binding,
                        calendar,
                        mapping with
                        {
                            ExternalEtag = external.ETag ?? mapping.ExternalEtag,
                            ExternalUpdatedAt = external.UpdatedAt ?? mapping.ExternalUpdatedAt,
                        },
                        now)
                    .ConfigureAwait(false);
        }

        var existingMapping = _store.GetMappingByExternalEvent(
            binding.OrganizationId,
            binding.BindingId,
            external.ExternalEventId);
        CalendarEventRecord? localEvent = null;
        if (existingMapping is not null)
        {
            localEvent = _store.GetEvent(
                binding.OrganizationId,
                existingMapping.EventId,
                includeCancelled: true);
        }
        else
        {
            var uidEventId = CalendarSyncSnapshot.EventIdFromUid(external.ICalUid);
            if (!string.IsNullOrEmpty(uidEventId))
            {
                localEvent = _store.GetEvent(
                    binding.OrganizationId,
                    uidEventId,
                    includeCancelled: true);
                if (localEvent is not null)
                {
                    existingMapping = _store.GetMappingForEvent(
                        binding.OrganizationId,
                        binding.BindingId,
                        localEvent.EventId);
                }
            }
        }

        if (localEvent is null)
        {
            if (existingMapping is not null)
            {
                return new InboundApplyResult(0, 0, 1, 0);
            }

            return await CreateLocalFromExternalAsync(
                    connection,
                    binding,
                    calendar,
                    external,
                    now)
                .ConfigureAwait(false);
        }

        var localHash = CalendarSyncSnapshot.Hash(localEvent);
        var externalHash = CalendarSyncSnapshot.Hash(external.Draft);
        if (existingMapping is null)
        {
            if (string.Equals(localHash, externalHash, StringComparison.Ordinal))
            {
                SaveMapping(
                    binding,
                    existing: null,
                    localEvent.EventId,
                    external.ExternalEventId,
                    external.ETag,
                    external.UpdatedAt,
                    localEvent.Version,
                    externalHash,
                    CalendarSyncSnapshot.ICalUid(localEvent),
                    localTombstone: null,
                    externalTombstone: null,
                    now);
                return new InboundApplyResult(1, 0, 0, 0);
            }

            return await OpenConflictAsync(
                    connection,
                    binding,
                    localEvent,
                    external,
                    localHash,
                    externalHash,
                    CalendarSyncSnapshot.DifferingFields(localEvent, external.Draft),
                    now)
                .ConfigureAwait(false);
        }

        var localChanged = localEvent.Version != existingMapping.LastSyncedLocalVersion
            || !string.Equals(localHash, existingMapping.LastSyncedHash, StringComparison.Ordinal);
        var externalChanged = !string.Equals(externalHash, existingMapping.LastSyncedHash, StringComparison.Ordinal)
            || (existingMapping.ExternalEtag is not null
                && external.ETag is not null
                && !string.Equals(existingMapping.ExternalEtag, external.ETag, StringComparison.Ordinal));
        if (!externalChanged)
        {
            return new InboundApplyResult(0, 0, 1, 0);
        }

        if (localChanged)
        {
            var differing = CalendarSyncSnapshot.DifferingFields(localEvent, external.Draft);
            if (differing.Count == 0)
            {
                SaveMapping(
                    binding,
                    existingMapping,
                    localEvent.EventId,
                    external.ExternalEventId,
                    external.ETag,
                    external.UpdatedAt,
                    localEvent.Version,
                    externalHash,
                    existingMapping.ICalUid,
                    localTombstone: null,
                    externalTombstone: null,
                    now);
                return new InboundApplyResult(1, 0, 0, 0);
            }

            return await OpenConflictAsync(
                    connection,
                    binding,
                    localEvent,
                    external,
                    localHash,
                    externalHash,
                    differing,
                    now)
                .ConfigureAwait(false);
        }

        if (localEvent.Status == CalendarEventStatus.Cancelled)
        {
            if (existingMapping.ExternalTombstoneAt is null)
            {
                SaveMapping(
                    binding,
                    existingMapping,
                    localEvent.EventId,
                    external.ExternalEventId,
                    external.ETag,
                    external.UpdatedAt,
                    localEvent.Version,
                    externalHash,
                    existingMapping.ICalUid,
                    localTombstone: localEvent.CancelledAt ?? now,
                    externalTombstone: null,
                    now);
            }

            return new InboundApplyResult(0, 0, 1, 0);
        }

        var updated = ApplyExternalToLocal(localEvent, external.Draft, now);
        SaveMapping(
            binding,
            existingMapping,
            localEvent.EventId,
            external.ExternalEventId,
            external.ETag,
            external.UpdatedAt,
            updated.Version,
            externalHash,
            existingMapping.ICalUid,
            localTombstone: null,
            externalTombstone: null,
            now);
        return new InboundApplyResult(1, 0, 0, 0);
    }

    private Task<InboundApplyResult> CreateLocalFromExternalAsync(
        CalendarConnectionRecord connection,
        CalendarSyncBindingRecord binding,
        CalendarRecord calendar,
        ProviderEvent external,
        DateTimeOffset now)
    {
        var draft = external.Draft;
        CalendarEventTime time = draft.AllDay
            ? new CalendarEventTime.AllDay(
                draft.StartDate!.Value,
                draft.EndDateExclusive!.Value)
            : new CalendarEventTime.Timed(draft.StartAt!.Value, draft.EndAt!.Value);
        var created = _store.CreateEvent(
            new CalendarEventRecord(
                CalendarIds.NewEvent(),
                calendar.CalendarId,
                binding.OrganizationId,
                connection.OwnerUserId,
                draft.Title,
                draft.Description,
                draft.Location,
                MeetingUrl: null,
                CalendarEventVisibility.Default,
                CalendarEventStatus.Confirmed,
                time,
                draft.TimeZone,
                Recurrence: null,
                Exceptions: [],
                Participants: [],
                Reminders: draft.Reminders,
                Sequence: 0,
                Version: 1,
                CreatedAt: now,
                UpdatedAt: now,
                CancelledAt: null),
            now);
        SaveMapping(
            binding,
            existing: null,
            created.EventId,
            external.ExternalEventId,
            external.ETag,
            external.UpdatedAt,
            created.Version,
            CalendarSyncSnapshot.Hash(draft),
            CalendarSyncSnapshot.ICalUid(created),
            localTombstone: null,
            externalTombstone: null,
            now);
        return Task.FromResult(new InboundApplyResult(1, 0, 0, 0));
    }

    private CalendarEventRecord ApplyExternalToLocal(
        CalendarEventRecord localEvent,
        ProviderEventDraft draft,
        DateTimeOffset now)
    {
        CalendarEventTime time = draft.AllDay
            ? new CalendarEventTime.AllDay(
                draft.StartDate!.Value,
                draft.EndDateExclusive!.Value)
            : new CalendarEventTime.Timed(draft.StartAt!.Value, draft.EndAt!.Value);
        return _store.UpdateEvent(
            localEvent with
            {
                Title = draft.Title,
                Description = draft.Description,
                Location = draft.Location,
                Time = time,
                TimeZone = draft.TimeZone,
                Status = CalendarEventStatus.Confirmed,
                Reminders = draft.Reminders,
                Sequence = localEvent.Sequence + 1,
                Version = localEvent.Version + 1,
                UpdatedAt = now,
            },
            now);
    }

    private async Task<InboundApplyResult> ApplyExternalDeletionAsync(
        CalendarConnectionRecord connection,
        CalendarSyncBindingRecord binding,
        CalendarRecord calendar,
        CalendarSyncMappingRecord mapping,
        DateTimeOffset now)
    {
        var localEvent = _store.GetEvent(
            binding.OrganizationId,
            mapping.EventId,
            includeCancelled: true);
        if (localEvent is null)
        {
            return new InboundApplyResult(0, 0, 1, 0);
        }

        var localHash = CalendarSyncSnapshot.Hash(localEvent);
        var localChanged = localEvent.Version != mapping.LastSyncedLocalVersion
            || !string.Equals(localHash, mapping.LastSyncedHash, StringComparison.Ordinal);
        if (localEvent.Status == CalendarEventStatus.Cancelled)
        {
            SaveMapping(
                binding,
                mapping,
                localEvent.EventId,
                mapping.ExternalEventId,
                mapping.ExternalEtag,
                mapping.ExternalUpdatedAt,
                localEvent.Version,
                localHash,
                mapping.ICalUid,
                localTombstone: localEvent.CancelledAt ?? now,
                externalTombstone: now,
                now);
            return new InboundApplyResult(1, 0, 0, 0);
        }

        if (localChanged)
        {
            var external = new ProviderEvent(
                mapping.ExternalEventId ?? "unknown",
                mapping.ICalUid,
                mapping.ExternalEtag,
                mapping.ExternalUpdatedAt,
                CalendarSyncSnapshot.ToProviderDraft(localEvent) with
                {
                    Status = "cancelled",
                },
                Deleted: true);
            return await OpenConflictAsync(
                    connection,
                    binding,
                    localEvent,
                    external,
                    localHash,
                    "provider-deleted",
                    ["status"],
                    now)
                .ConfigureAwait(false);
        }

        var cancelled = _store.CancelEvent(
            binding.OrganizationId,
            localEvent.EventId,
            localEvent.Version,
            now);
        SaveMapping(
            binding,
            mapping,
            localEvent.EventId,
            mapping.ExternalEventId,
            mapping.ExternalEtag,
            mapping.ExternalUpdatedAt,
            cancelled.Version,
            CalendarSyncSnapshot.Hash(cancelled),
            mapping.ICalUid,
            localTombstone: now,
            externalTombstone: now,
            now);
        return new InboundApplyResult(1, 0, 0, 0);
    }

    private async Task<InboundApplyResult> OpenConflictAsync(
        CalendarConnectionRecord connection,
        CalendarSyncBindingRecord binding,
        CalendarEventRecord localEvent,
        ProviderEvent external,
        string localHash,
        string externalHash,
        IReadOnlyList<string> fields,
        DateTimeOffset now)
    {
        var safeFields = fields.Count == 0 ? ["status"] : fields.ToArray();
        var existingOpen = _store
            .ListConflicts(binding.OrganizationId, CalendarSyncConflictState.Open, 200)
            .FirstOrDefault(item =>
                string.Equals(item.BindingId, binding.BindingId, StringComparison.Ordinal)
                && string.Equals(item.EventId, localEvent.EventId, StringComparison.Ordinal));
        CalendarSyncConflictRecord conflict;
        if (existingOpen is not null)
        {
            // A conflict already exists for this binding and event; keep the
            // existing open record so the user resolves it once.
            conflict = existingOpen;
        }
        else
        {
            conflict = _store.CreateConflict(new CalendarSyncConflictRecord(
                CalendarIds.NewSyncConflict(),
                binding.OrganizationId,
                connection.ConnectionId,
                binding.BindingId,
                localEvent.EventId,
                JsonSerializer.Serialize(safeFields),
                localEvent.Version,
                localHash,
                external.ETag,
                externalHash,
                CalendarSyncConflictState.Open,
                1,
                now,
                now,
                ResolvedAt: null));
        }

        _runtime.Audit.RecordMandatoryBackground(
            new CalendarAuditEvent(
                CalendarAuditEvents.SyncConflictDetected,
                binding.OrganizationId,
                "conflict",
                "calendar_sync_conflict",
                conflict.ConflictId,
                new Dictionary<string, object?>
                {
                    ["conflictId"] = conflict.ConflictId,
                    ["connectionId"] = connection.ConnectionId,
                    ["bindingId"] = binding.BindingId,
                    ["eventId"] = localEvent.EventId,
                    ["fieldCount"] = safeFields.Length,
                    ["localVersion"] = localEvent.Version,
                }),
            actorServiceIdentityId: null,
            requestId: "calendar-sync-worker");
        await Task.CompletedTask.ConfigureAwait(false);
        return new InboundApplyResult(0, 1, 0, 0);
    }

    private async Task RecordBindingFailureAsync(
        CalendarConnectionRecord connection,
        CalendarSyncBindingRecord binding,
        string errorCode,
        DateTimeOffset now)
    {
        var failures = _bindingFailures.GetValueOrDefault(binding.BindingId) + 1;
        _bindingFailures[binding.BindingId] = failures;
        var latest = _store.GetBinding(binding.OrganizationId, binding.BindingId);
        if (latest is null)
        {
            return;
        }

        try
        {
            _store.UpdateBinding(
                latest with
                {
                    LastErrorCode = errorCode,
                },
                latest.Version,
                now);
        }
        catch (CalendarConflictException)
        {
        }

        if (failures >= _runtime.Options.CircuitBreakerFailureThreshold
            && latest.Status != CalendarSyncBindingStatus.Disabled)
        {
            await DisableBindingAsync(connection, latest, "sync_error", now, null)
                .ConfigureAwait(false);
            _bindingFailures.Remove(binding.BindingId);
        }
    }

    /// <summary>
    /// Applies the external side of a conflict resolution. The endpoint then
    /// resolves the conflict row and records the audit event.
    /// </summary>
    public async Task<CalendarEventRecord?> ApplyExternalResolutionAsync(
        CalendarSyncConflictRecord conflict,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var binding = _store.GetBinding(conflict.OrganizationId, conflict.BindingId);
        var connection = _store.GetConnection(conflict.OrganizationId, conflict.ConnectionId);
        if (binding is null || connection is null
            || connection.Status != CalendarConnectionStatus.Connected
            || binding.Status != CalendarSyncBindingStatus.Active)
        {
            throw new CalendarRequestException(
                StatusCodes.Status409Conflict,
                "calendar.sync.unavailable",
                "Sync unavailable",
                "The connection or binding is not active.");
        }

        var mapping = _store.GetMappingForEvent(
            conflict.OrganizationId,
            conflict.BindingId,
            conflict.EventId);
        if (mapping?.ExternalEventId is not { Length: > 0 } externalId)
        {
            throw new CalendarRequestException(
                StatusCodes.Status409Conflict,
                "calendar.sync.missing-mapping",
                "Mapping missing",
                "The event has no mapped external event.");
        }

        var access = await _runtime
            .ResolveAccessTokenAsync(connection, cancellationToken)
            .ConfigureAwait(false);
        var external = await _runtime.Provider
            .GetEventAsync(
                access.AccessToken,
                binding.ExternalCalendarId,
                externalId,
                cancellationToken)
            .ConfigureAwait(false);
        if (external is null)
        {
            throw new CalendarRequestException(
                StatusCodes.Status409Conflict,
                "calendar.sync.external-missing",
                "External event missing",
                "The external event no longer exists.");
        }

        if (external.Deleted)
        {
            var local = _store.GetEvent(
                conflict.OrganizationId,
                conflict.EventId,
                includeCancelled: true);
            if (local is null)
            {
                return null;
            }

            var cancelled = _store.CancelEvent(
                conflict.OrganizationId,
                local.EventId,
                local.Version,
                now);
            SaveMapping(
                binding,
                mapping,
                cancelled.EventId,
                mapping.ExternalEventId,
                external.ETag,
                external.UpdatedAt,
                cancelled.Version,
                CalendarSyncSnapshot.Hash(cancelled),
                mapping.ICalUid,
                localTombstone: now,
                externalTombstone: now,
                now);
            return cancelled;
        }

        if (CalendarSyncSnapshot.ValidateProviderDraft(external.Draft) is not null)
        {
            throw new CalendarRequestException(
                StatusCodes.Status409Conflict,
                "calendar.sync.invalid-external",
                "Invalid external event",
                "The external event does not pass content validation.");
        }

        var localEvent = _store.GetEvent(
                conflict.OrganizationId,
                conflict.EventId,
                includeCancelled: true)
            ?? throw new CalendarRequestException(
                StatusCodes.Status409Conflict,
                "calendar.sync.local-missing",
                "Local event missing",
                "The local event no longer exists.");
        if (localEvent.Status == CalendarEventStatus.Cancelled)
        {
            throw new CalendarRequestException(
                StatusCodes.Status409Conflict,
                "calendar.sync.local-cancelled",
                "Local event cancelled",
                "A cancelled local event cannot accept external updates.");
        }

        var updated = ApplyExternalToLocal(localEvent, external.Draft, now);
        SaveMapping(
            binding,
            mapping,
            updated.EventId,
            mapping.ExternalEventId,
            external.ETag,
            external.UpdatedAt,
            updated.Version,
            CalendarSyncSnapshot.Hash(external.Draft),
            mapping.ICalUid,
            localTombstone: null,
            externalTombstone: null,
            now);
        return updated;
    }
}
