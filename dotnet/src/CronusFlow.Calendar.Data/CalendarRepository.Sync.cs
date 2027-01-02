using Microsoft.EntityFrameworkCore;
using CronusFlow.Calendar.Data;

namespace CronusFlow.Calendar;

internal sealed partial class CalendarRepository
{
    private static PlatformSyncBindingEntity ToEntity(CalendarSyncBindingRecord record) =>
        new()
        {
            BindingId = record.BindingId,
            OrganizationId = record.OrganizationId,
            ConnectionId = record.ConnectionId,
            CalendarId = record.CalendarId,
            Direction = CalendarRules.Token(record.Direction),
            Status = CalendarRules.Token(record.Status),
            ExternalCalendarId = record.ExternalCalendarId,
            SyncToken = record.SyncToken,
            ChannelMetadataJson = record.ChannelMetadataJson,
            LastSuccessAt = record.LastSuccessAt is null
                ? null
                : CalendarRules.Timestamp(record.LastSuccessAt.Value),
            LastErrorCode = record.LastErrorCode,
            Version = record.Version,
            CreatedAt = CalendarRules.Timestamp(record.CreatedAt),
            UpdatedAt = CalendarRules.Timestamp(record.UpdatedAt),
        };

    private static void ApplyBinding(PlatformSyncBindingEntity entity, CalendarSyncBindingRecord record)
    {
        entity.Direction = CalendarRules.Token(record.Direction);
        entity.Status = CalendarRules.Token(record.Status);
        entity.ExternalCalendarId = record.ExternalCalendarId;
        entity.SyncToken = record.SyncToken;
        entity.ChannelMetadataJson = record.ChannelMetadataJson;
        entity.LastSuccessAt = record.LastSuccessAt is null
            ? null
            : CalendarRules.Timestamp(record.LastSuccessAt.Value);
        entity.LastErrorCode = record.LastErrorCode;
        entity.Version = record.Version;
        entity.UpdatedAt = CalendarRules.Timestamp(record.UpdatedAt);
    }

    private static PlatformSyncMappingEntity ToEntity(CalendarSyncMappingRecord record) =>
        new()
        {
            MappingId = record.MappingId,
            OrganizationId = record.OrganizationId,
            BindingId = record.BindingId,
            EventId = record.EventId,
            ExternalCalendarId = record.ExternalCalendarId,
            ExternalEventId = record.ExternalEventId,
            ICalUid = record.ICalUid,
            ExternalEtag = record.ExternalEtag,
            ExternalUpdatedAt = record.ExternalUpdatedAt is null
                ? null
                : CalendarRules.Timestamp(record.ExternalUpdatedAt.Value),
            LastSyncedLocalVersion = record.LastSyncedLocalVersion,
            LastSyncedHash = record.LastSyncedHash,
            LocalTombstoneAt = record.LocalTombstoneAt is null
                ? null
                : CalendarRules.Timestamp(record.LocalTombstoneAt.Value),
            ExternalTombstoneAt = record.ExternalTombstoneAt is null
                ? null
                : CalendarRules.Timestamp(record.ExternalTombstoneAt.Value),
            CreatedAt = CalendarRules.Timestamp(record.CreatedAt),
            UpdatedAt = CalendarRules.Timestamp(record.UpdatedAt),
        };

    private static void ApplyMapping(PlatformSyncMappingEntity entity, CalendarSyncMappingRecord record)
    {
        entity.ExternalEventId = record.ExternalEventId;
        entity.ICalUid = record.ICalUid;
        entity.ExternalEtag = record.ExternalEtag;
        entity.ExternalUpdatedAt = record.ExternalUpdatedAt is null
            ? null
            : CalendarRules.Timestamp(record.ExternalUpdatedAt.Value);
        entity.LastSyncedLocalVersion = record.LastSyncedLocalVersion;
        entity.LastSyncedHash = record.LastSyncedHash;
        entity.LocalTombstoneAt = record.LocalTombstoneAt is null
            ? null
            : CalendarRules.Timestamp(record.LocalTombstoneAt.Value);
        entity.ExternalTombstoneAt = record.ExternalTombstoneAt is null
            ? null
            : CalendarRules.Timestamp(record.ExternalTombstoneAt.Value);
        entity.UpdatedAt = CalendarRules.Timestamp(record.UpdatedAt);
    }

    private static PlatformSyncConflictEntity ToEntity(CalendarSyncConflictRecord record) =>
        new()
        {
            ConflictId = record.ConflictId,
            OrganizationId = record.OrganizationId,
            ConnectionId = record.ConnectionId,
            BindingId = record.BindingId,
            EventId = record.EventId,
            FieldsJson = record.FieldsJson,
            LocalVersion = record.LocalVersion,
            LocalHash = record.LocalHash,
            ExternalEtag = record.ExternalEtag,
            ExternalHash = record.ExternalHash,
            State = CalendarRules.Token(record.State),
            Version = record.Version,
            CreatedAt = CalendarRules.Timestamp(record.CreatedAt),
            UpdatedAt = CalendarRules.Timestamp(record.UpdatedAt),
            ResolvedAt = record.ResolvedAt is null
                ? null
                : CalendarRules.Timestamp(record.ResolvedAt.Value),
        };

    private static PlatformSyncOutboxEntity ToEntity(CalendarSyncOutboxRecord record) =>
        new()
        {
            OutboxId = record.OutboxId,
            OrganizationId = record.OrganizationId,
            ConnectionId = record.ConnectionId,
            BindingId = record.BindingId,
            EventId = record.EventId,
            EventVersion = record.EventVersion,
            Operation = CalendarRules.Token(record.Operation),
            IdempotencyKey = record.IdempotencyKey,
            Status = CalendarRules.Token(record.Status),
            Attempts = record.Attempts,
            LeaseOwner = record.LeaseOwner,
            LeaseExpiresAt = record.LeaseExpiresAt is null
                ? null
                : CalendarRules.Timestamp(record.LeaseExpiresAt.Value),
            NextAttemptAt = CalendarRules.Timestamp(record.NextAttemptAt),
            LastErrorCode = record.LastErrorCode,
            ExternalEventId = record.ExternalEventId,
            CreatedAt = CalendarRules.Timestamp(record.CreatedAt),
            UpdatedAt = CalendarRules.Timestamp(record.UpdatedAt),
            CompletedAt = record.CompletedAt is null
                ? null
                : CalendarRules.Timestamp(record.CompletedAt.Value),
        };

    private void RequireEventInBindingCalendar(
        string organizationId,
        CalendarSyncBindingRecord binding,
        string eventId)
    {
        var calendarId = _context.Events.AsNoTracking()
            .Where(item => item.OrganizationId == organizationId && item.EventId == eventId)
            .Select(item => item.CalendarId)
            .SingleOrDefault();
        if (calendarId is null)
        {
            throw new CalendarNotFoundException("Event was not found.");
        }

        if (!string.Equals(calendarId, binding.CalendarId, StringComparison.Ordinal))
        {
            throw CalendarRules.Invalid("eventId must belong to the bound calendar.");
        }
    }

    public CalendarSyncBindingRecord CreateBinding(CalendarSyncBindingRecord binding)
    {
        ArgumentNullException.ThrowIfNull(binding);
        var normalized = CalendarRules.ValidateBinding(binding);
        var organizationId = UseOrganization(normalized.OrganizationId);
        using var transaction = _context.Database.BeginTransaction();
        var connection = _context.Connections.AsNoTracking().SingleOrDefault(
            item => item.OrganizationId == organizationId
                && item.ConnectionId == normalized.ConnectionId)
            ?? throw new CalendarNotFoundException("Connection was not found.");
        if (ToRecord(connection).Status != CalendarConnectionStatus.Connected)
        {
            throw CalendarRules.Invalid("Only a connected calendar connection can be bound.");
        }

        var calendar = _context.Calendars.AsNoTracking().SingleOrDefault(
            item => item.OrganizationId == organizationId && item.CalendarId == normalized.CalendarId)
            ?? throw new CalendarNotFoundException("Calendar was not found.");
        if (ToRecord(calendar).Status != CalendarStatus.Active)
        {
            throw CalendarRules.Invalid("An archived calendar cannot be bound.");
        }

        _context.Bindings.Add(ToEntity(normalized));
        SaveConflict(
            "The connection is already bound to this calendar.",
            "calendar.binding.conflict");
        transaction.Commit();
        return normalized;
    }

    public CalendarSyncBindingRecord? GetBinding(string organizationId, string bindingId)
    {
        organizationId = UseOrganization(organizationId);
        bindingId = CalendarValidation.RequireId(bindingId, "bindingId");
        var entity = _context.Bindings.AsNoTracking()
            .SingleOrDefault(item => item.OrganizationId == organizationId
                && item.BindingId == bindingId);
        return entity is null ? null : ToRecord(entity);
    }

    public IReadOnlyList<CalendarSyncBindingRecord> ListBindings(
        string organizationId,
        string? calendarId = null,
        int limit = 200)
    {
        organizationId = UseOrganization(organizationId);
        if (calendarId is not null)
        {
            calendarId = CalendarValidation.RequireId(calendarId, "calendarId");
        }

        var bounded = Math.Clamp(limit, 1, 500);
        var query = _context.Bindings.AsNoTracking()
            .Where(item => item.OrganizationId == organizationId);
        if (calendarId is not null)
        {
            query = query.Where(item => item.CalendarId == calendarId);
        }

        return query.OrderBy(item => item.CreatedAt).ThenBy(item => item.BindingId)
            .Take(bounded).ToList().Select(ToRecord).ToArray();
    }

    public bool DeleteBinding(string organizationId, string bindingId)
    {
        organizationId = UseOrganization(organizationId);
        bindingId = CalendarValidation.RequireId(bindingId, "bindingId");
        using var transaction = _context.Database.BeginTransaction();
        var existing = _context.Bindings.SingleOrDefault(
            item => item.OrganizationId == organizationId && item.BindingId == bindingId);
        if (existing is null)
        {
            transaction.Commit();
            return false;
        }

        _context.Outbox.Where(item => item.OrganizationId == organizationId
            && item.BindingId == bindingId).ExecuteDelete();
        _context.Conflicts.Where(item => item.OrganizationId == organizationId
            && item.BindingId == bindingId && item.State == "open").ExecuteDelete();
        _context.Mappings.Where(item => item.OrganizationId == organizationId
            && item.BindingId == bindingId && item.LocalTombstoneAt == null
            && item.ExternalTombstoneAt == null).ExecuteDelete();
        _context.Bindings.Remove(existing);
        Save();
        transaction.Commit();
        return true;
    }

    public IReadOnlyList<CalendarSyncBindingRecord> ListBindingsForConnection(
        string organizationId,
        string connectionId,
        int limit = 200)
    {
        organizationId = UseOrganization(organizationId);
        connectionId = CalendarValidation.RequireId(connectionId, "connectionId");
        return ListBindings(organizationId, calendarId: null, limit: limit)
            .Where(binding => string.Equals(binding.ConnectionId, connectionId, StringComparison.Ordinal))
            .ToArray();
    }

    public CalendarSyncBindingRecord UpdateBinding(
        CalendarSyncBindingRecord binding,
        int expectedVersion,
        DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(binding);
        var updatedAt = at.ToUniversalTime();
        var normalized = CalendarRules.ValidateBinding(binding with
        {
            UpdatedAt = updatedAt,
            Version = expectedVersion + 1,
        });
        var organizationId = UseOrganization(normalized.OrganizationId);
        using var transaction = _context.Database.BeginTransaction();
        var current = _context.Bindings.SingleOrDefault(
            item => item.OrganizationId == organizationId
                && item.BindingId == normalized.BindingId)
            ?? throw new CalendarNotFoundException("Binding was not found.");
        var currentRecord = ToRecord(current);
        if (currentRecord.Version != expectedVersion)
        {
            throw new CalendarConflictException(
                "The binding version does not match the current version.",
                "calendar.binding.version-conflict");
        }

        if (!string.Equals(currentRecord.ConnectionId, normalized.ConnectionId, StringComparison.Ordinal)
            || !string.Equals(currentRecord.CalendarId, normalized.CalendarId, StringComparison.Ordinal)
            || currentRecord.CreatedAt != normalized.CreatedAt)
        {
            throw CalendarRules.Invalid("binding connection, calendar and createdAt cannot change.");
        }

        ApplyBinding(current, normalized);
        SaveConflict(
            "The binding changed since it was read.",
            "calendar.binding.version-conflict");
        transaction.Commit();
        return normalized;
    }

    public CalendarSyncBindingRecord RestoreBindingForRollback(CalendarSyncBindingRecord binding)
    {
        ArgumentNullException.ThrowIfNull(binding);
        var normalized = CalendarRules.ValidateBinding(binding);
        var organizationId = UseOrganization(normalized.OrganizationId);
        var current = _context.Bindings.SingleOrDefault(
            item => item.OrganizationId == organizationId
                && item.BindingId == normalized.BindingId);
        if (current is null)
        {
            return normalized;
        }

        ApplyBinding(current, normalized);
        Save();
        return normalized;
    }

    public CalendarSyncMappingRecord CreateMapping(CalendarSyncMappingRecord mapping)
    {
        ArgumentNullException.ThrowIfNull(mapping);
        var normalized = CalendarRules.ValidateMapping(mapping);
        var organizationId = UseOrganization(normalized.OrganizationId);
        using var transaction = _context.Database.BeginTransaction();
        var binding = _context.Bindings.AsNoTracking().SingleOrDefault(
            item => item.OrganizationId == organizationId
                && item.BindingId == normalized.BindingId)
            ?? throw new CalendarNotFoundException("Binding was not found.");
        var bindingRecord = ToRecord(binding);
        if (!string.Equals(
                bindingRecord.ExternalCalendarId,
                normalized.ExternalCalendarId,
                StringComparison.Ordinal))
        {
            throw CalendarRules.Invalid("mapping.externalCalendarId must match the binding.");
        }

        RequireEventInBindingCalendar(organizationId, bindingRecord, normalized.EventId);
        _context.Mappings.Add(ToEntity(normalized));
        SaveConflict(
            "A mapping already exists for this binding and event.",
            "calendar.mapping.conflict");
        transaction.Commit();
        return normalized;
    }

    public CalendarSyncMappingRecord? GetMapping(string organizationId, string mappingId)
    {
        organizationId = UseOrganization(organizationId);
        mappingId = CalendarValidation.RequireId(mappingId, "mappingId");
        var entity = _context.Mappings.AsNoTracking()
            .SingleOrDefault(item => item.OrganizationId == organizationId
                && item.MappingId == mappingId);
        return entity is null ? null : ToRecord(entity);
    }

    public IReadOnlyList<CalendarSyncMappingRecord> ListMappings(
        string organizationId,
        string? bindingId = null,
        int limit = 200,
        int offset = 0)
    {
        organizationId = UseOrganization(organizationId);
        if (bindingId is not null)
        {
            bindingId = CalendarValidation.RequireId(bindingId, "bindingId");
        }

        var bounded = Math.Clamp(limit, 1, 500);
        var skip = Math.Max(offset, 0);
        var query = _context.Mappings.AsNoTracking()
            .Where(item => item.OrganizationId == organizationId);
        if (bindingId is not null)
        {
            query = query.Where(item => item.BindingId == bindingId);
        }

        return query.OrderBy(item => item.CreatedAt).ThenBy(item => item.MappingId)
            .Skip(skip).Take(bounded).ToList().Select(ToRecord).ToArray();
    }

    public CalendarSyncMappingRecord? GetMappingForEvent(
        string organizationId,
        string bindingId,
        string eventId)
    {
        organizationId = UseOrganization(organizationId);
        bindingId = CalendarValidation.RequireId(bindingId, "bindingId");
        eventId = CalendarValidation.RequireId(eventId, "eventId");
        var entity = _context.Mappings.AsNoTracking().SingleOrDefault(item =>
            item.OrganizationId == organizationId
            && item.BindingId == bindingId
            && item.EventId == eventId);
        return entity is null ? null : ToRecord(entity);
    }

    public CalendarSyncMappingRecord? GetMappingByExternalEvent(
        string organizationId,
        string bindingId,
        string externalEventId)
    {
        organizationId = UseOrganization(organizationId);
        bindingId = CalendarValidation.RequireId(bindingId, "bindingId");
        var external = CalendarRules.RequireExternalId(externalEventId, "externalEventId");
        var entity = _context.Mappings.AsNoTracking()
            .Where(item => item.OrganizationId == organizationId
                && item.BindingId == bindingId
                && item.ExternalEventId == external)
            .OrderBy(item => item.CreatedAt)
            .ThenBy(item => item.MappingId)
            .FirstOrDefault();
        return entity is null ? null : ToRecord(entity);
    }

    public CalendarSyncMappingRecord SetMappingTombstone(
        string organizationId,
        string mappingId,
        bool local,
        DateTimeOffset at)
    {
        organizationId = UseOrganization(organizationId);
        mappingId = CalendarValidation.RequireId(mappingId, "mappingId");
        var tombstoneAt = at.ToUniversalTime();
        using var transaction = _context.Database.BeginTransaction();
        var current = _context.Mappings.SingleOrDefault(
            item => item.OrganizationId == organizationId && item.MappingId == mappingId)
            ?? throw new CalendarNotFoundException("Mapping was not found.");
        var currentRecord = ToRecord(current);
        var updated = CalendarRules.ValidateMapping(currentRecord with
        {
            LocalTombstoneAt = local ? tombstoneAt : currentRecord.LocalTombstoneAt,
            ExternalTombstoneAt = local ? currentRecord.ExternalTombstoneAt : tombstoneAt,
            UpdatedAt = tombstoneAt,
        });
        ApplyMapping(current, updated);
        SaveConflict(
            "The mapping changed since it was read.",
            "calendar.mapping.version-conflict");
        transaction.Commit();
        return updated;
    }

    public CalendarSyncMappingRecord UpdateMapping(
        CalendarSyncMappingRecord mapping,
        DateTimeOffset expectedUpdatedAt)
    {
        ArgumentNullException.ThrowIfNull(mapping);
        var normalized = CalendarRules.ValidateMapping(mapping);
        var expected = expectedUpdatedAt.ToUniversalTime();
        var organizationId = UseOrganization(normalized.OrganizationId);
        using var transaction = _context.Database.BeginTransaction();
        var current = _context.Mappings.SingleOrDefault(
            item => item.OrganizationId == organizationId
                && item.MappingId == normalized.MappingId)
            ?? throw new CalendarNotFoundException("Mapping was not found.");
        var currentRecord = ToRecord(current);
        if (currentRecord.UpdatedAt != expected)
        {
            throw new CalendarConflictException(
                "The mapping changed since it was read.",
                "calendar.mapping.version-conflict");
        }

        ApplyMapping(current, normalized);
        SaveConflict(
            "The mapping changed since it was read.",
            "calendar.mapping.version-conflict");
        transaction.Commit();
        return normalized;
    }

    public CalendarSyncConflictRecord CreateConflict(CalendarSyncConflictRecord conflict)
    {
        ArgumentNullException.ThrowIfNull(conflict);
        var normalized = CalendarRules.ValidateConflict(conflict);
        if (normalized.State != CalendarSyncConflictState.Open
            || normalized.ResolvedAt is not null)
        {
            throw CalendarRules.Invalid("A new conflict must be open and unresolved.");
        }

        var organizationId = UseOrganization(normalized.OrganizationId);
        using var transaction = _context.Database.BeginTransaction();
        var binding = _context.Bindings.AsNoTracking().SingleOrDefault(
            item => item.OrganizationId == organizationId
                && item.BindingId == normalized.BindingId)
            ?? throw new CalendarNotFoundException("Binding was not found.");
        var bindingRecord = ToRecord(binding);
        if (!string.Equals(
                bindingRecord.ConnectionId,
                normalized.ConnectionId,
                StringComparison.Ordinal))
        {
            throw CalendarRules.Invalid("conflict.connectionId must match the binding.");
        }

        RequireEventInBindingCalendar(organizationId, bindingRecord, normalized.EventId);
        _context.Conflicts.Add(ToEntity(normalized));
        SaveConflict(
            "A conflict with this id already exists.",
            "calendar.conflict.id-conflict");
        transaction.Commit();
        return normalized;
    }

    public CalendarSyncConflictRecord? GetConflict(string organizationId, string conflictId)
    {
        organizationId = UseOrganization(organizationId);
        conflictId = CalendarValidation.RequireId(conflictId, "conflictId");
        var entity = _context.Conflicts.AsNoTracking()
            .SingleOrDefault(item => item.OrganizationId == organizationId
                && item.ConflictId == conflictId);
        return entity is null ? null : ToRecord(entity);
    }

    public IReadOnlyList<CalendarSyncConflictRecord> ListConflicts(
        string organizationId,
        CalendarSyncConflictState? state = null,
        int limit = 200)
    {
        organizationId = UseOrganization(organizationId);
        var bounded = Math.Clamp(limit, 1, 500);
        var query = _context.Conflicts.AsNoTracking()
            .Where(item => item.OrganizationId == organizationId);
        if (state is not null)
        {
            var stateToken = CalendarRules.Token(state.Value);
            query = query.Where(item => item.State == stateToken);
        }

        return query.OrderBy(item => item.CreatedAt).ThenBy(item => item.ConflictId)
            .Take(bounded).ToList().Select(ToRecord).ToArray();
    }

    public CalendarSyncConflictRecord ResolveConflict(
        string organizationId,
        string conflictId,
        CalendarSyncConflictState resolution,
        int expectedVersion,
        DateTimeOffset at)
    {
        if (resolution is not (CalendarSyncConflictState.ResolvedLocal
            or CalendarSyncConflictState.ResolvedExternal))
        {
            throw CalendarRules.Invalid(
                "Conflict resolution must be resolved_local or resolved_external.");
        }

        organizationId = UseOrganization(organizationId);
        conflictId = CalendarValidation.RequireId(conflictId, "conflictId");
        var resolvedAt = at.ToUniversalTime();
        using var transaction = _context.Database.BeginTransaction();
        var current = _context.Conflicts.SingleOrDefault(
            item => item.OrganizationId == organizationId && item.ConflictId == conflictId)
            ?? throw new CalendarNotFoundException("Conflict was not found.");
        var currentRecord = ToRecord(current);
        if (currentRecord.Version != expectedVersion)
        {
            throw new CalendarConflictException(
                "The conflict version does not match the current version.",
                "calendar.conflict.version-conflict");
        }

        if (currentRecord.State != CalendarSyncConflictState.Open)
        {
            throw new CalendarConflictException(
                "The conflict is already resolved.",
                "calendar.conflict.already-resolved");
        }

        var updated = CalendarRules.ValidateConflict(currentRecord with
        {
            State = resolution,
            ResolvedAt = resolvedAt,
            UpdatedAt = resolvedAt,
            Version = currentRecord.Version + 1,
        });
        current.State = CalendarRules.Token(updated.State);
        current.ResolvedAt = CalendarRules.Timestamp(resolvedAt);
        current.UpdatedAt = CalendarRules.Timestamp(resolvedAt);
        current.Version = updated.Version;
        SaveConflict(
            "The conflict changed since it was read.",
            "calendar.conflict.version-conflict");
        transaction.Commit();
        return updated;
    }

    public CalendarSyncOutboxRecord EnqueueOutbox(CalendarSyncOutboxRecord outbox)
    {
        ArgumentNullException.ThrowIfNull(outbox);
        var normalized = CalendarRules.ValidateOutbox(outbox);
        if (normalized.Status != CalendarSyncOutboxStatus.Pending
            || normalized.Attempts != 0
            || normalized.LeaseOwner is not null
            || normalized.LeaseExpiresAt is not null
            || normalized.CompletedAt is not null)
        {
            throw CalendarRules.Invalid("A new outbox item must be pending with no lease or attempts.");
        }

        var organizationId = UseOrganization(normalized.OrganizationId);
        using var transaction = _context.Database.BeginTransaction();
        var binding = _context.Bindings.AsNoTracking().SingleOrDefault(
            item => item.OrganizationId == organizationId
                && item.BindingId == normalized.BindingId)
            ?? throw new CalendarNotFoundException("Binding was not found.");
        var bindingRecord = ToRecord(binding);
        if (!string.Equals(
                bindingRecord.ConnectionId,
                normalized.ConnectionId,
                StringComparison.Ordinal))
        {
            throw CalendarRules.Invalid("outbox.connectionId must match the binding.");
        }

        RequireEventInBindingCalendar(organizationId, bindingRecord, normalized.EventId);
        var existingEntity = _context.Outbox.AsNoTracking().SingleOrDefault(
            item => item.BindingId == normalized.BindingId
                && item.IdempotencyKey == normalized.IdempotencyKey);
        if (existingEntity is not null)
        {
            var existing = ToRecord(existingEntity);
            if (!string.Equals(existing.OrganizationId, normalized.OrganizationId, StringComparison.Ordinal)
                || !string.Equals(existing.EventId, normalized.EventId, StringComparison.Ordinal)
                || existing.EventVersion != normalized.EventVersion
                || existing.Operation != normalized.Operation)
            {
                throw new CalendarConflictException(
                    "The outbox idempotency key was used with a different request.",
                    "calendar.outbox.idempotency-conflict");
            }

            transaction.Commit();
            return existing;
        }

        _context.Outbox.Add(ToEntity(normalized));
        SaveConflict(
            "An outbox item with this id already exists.",
            "calendar.outbox.conflict");
        transaction.Commit();
        return normalized;
    }

    public CalendarSyncOutboxRecord? GetOutbox(string organizationId, string outboxId)
    {
        organizationId = UseOrganization(organizationId);
        outboxId = CalendarValidation.RequireId(outboxId, "outboxId");
        var entity = _context.Outbox.AsNoTracking().SingleOrDefault(
            item => item.OrganizationId == organizationId && item.OutboxId == outboxId);
        return entity is null ? null : ToRecord(entity);
    }

    public IReadOnlyList<CalendarSyncOutboxRecord> ListOutbox(
        string organizationId,
        CalendarSyncOutboxStatus? status = null,
        int limit = 200)
    {
        organizationId = UseOrganization(organizationId);
        var bounded = Math.Clamp(limit, 1, 500);
        var query = _context.Outbox.AsNoTracking()
            .Where(item => item.OrganizationId == organizationId);
        if (status is not null)
        {
            var statusToken = CalendarRules.Token(status.Value);
            query = query.Where(item => item.Status == statusToken);
        }

        return query.OrderBy(item => item.CreatedAt).ThenBy(item => item.OutboxId)
            .Take(bounded).ToList().Select(ToRecord).ToArray();
    }

    public IReadOnlyList<CalendarSyncOutboxRecord> ClaimDueOutbox(
        string leaseOwner,
        DateTimeOffset now,
        TimeSpan leaseDuration,
        int limit = 20,
        string? organizationId = null,
        string? connectionId = null)
    {
        leaseOwner = CalendarText.RequireId(leaseOwner, "leaseOwner");
        organizationId = string.IsNullOrWhiteSpace(organizationId)
            ? null
            : UseOrganization(organizationId);
        if (organizationId is null)
        {
            UseTrusted("background-worker");
        }

        connectionId = string.IsNullOrWhiteSpace(connectionId)
            ? null
            : CalendarValidation.RequireId(connectionId, "connectionId");
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(leaseDuration, TimeSpan.Zero);
        if (leaseDuration > TimeSpan.FromHours(1))
        {
            throw new ArgumentOutOfRangeException(
                nameof(leaseDuration),
                leaseDuration,
                "leaseDuration must be at most one hour.");
        }

        var nowUtc = now.ToUniversalTime();
        var expiresAt = nowUtc.Add(leaseDuration);
        var nowText = CalendarRules.Timestamp(nowUtc);
        var expiresText = CalendarRules.Timestamp(expiresAt);
        var bounded = Math.Clamp(limit, 1, 100);
        using var transaction = _context.Database.BeginTransaction();
        var query = _context.Outbox.AsNoTracking()
            .Where(item => item.Status == "pending" || item.Status == "dispatching");
        if (organizationId is not null)
        {
            query = query.Where(item => item.OrganizationId == organizationId);
        }

        if (connectionId is not null)
        {
            query = query.Where(item => item.ConnectionId == connectionId);
        }

        var candidates = query.ToList()
            .Where(item => (item.Status == "pending"
                    && string.Compare(item.NextAttemptAt, nowText, StringComparison.Ordinal) <= 0)
                || (item.Status == "dispatching"
                    && item.LeaseExpiresAt is not null
                    && string.Compare(item.LeaseExpiresAt, nowText, StringComparison.Ordinal) <= 0))
            .OrderBy(item => item.NextAttemptAt, StringComparer.Ordinal)
            .ThenBy(item => item.CreatedAt, StringComparer.Ordinal)
            .ThenBy(item => item.OutboxId, StringComparer.Ordinal)
            .Take(bounded)
            .ToList();
        var claimed = new List<CalendarSyncOutboxRecord>(candidates.Count);
        foreach (var candidate in candidates)
        {
            var expectedStatus = candidate.Status;
            var updated = _context.Outbox
                .Where(item => item.OrganizationId == candidate.OrganizationId
                    && item.OutboxId == candidate.OutboxId
                    && item.Status == expectedStatus)
                .ExecuteUpdate(setters => setters
                    .SetProperty(item => item.Status, CalendarSyncOutboxStatuses.Dispatching)
                    .SetProperty(item => item.LeaseOwner, leaseOwner)
                    .SetProperty(item => item.LeaseExpiresAt, expiresText)
                    .SetProperty(item => item.Attempts, item => item.Attempts + 1)
                    .SetProperty(item => item.UpdatedAt, nowText));
            if (updated != 1)
            {
                throw new CalendarConflictException(
                    "The outbox item changed while it was being claimed.",
                    "calendar.outbox.claim-conflict");
            }

            var record = ToRecord(candidate) with
            {
                Status = CalendarSyncOutboxStatus.Dispatching,
                Attempts = candidate.Attempts + 1,
                LeaseOwner = leaseOwner,
                LeaseExpiresAt = expiresAt,
                UpdatedAt = nowUtc,
            };
            claimed.Add(record);
        }

        transaction.Commit();
        return claimed;
    }

    public CalendarSyncOutboxRecord? CompleteOutbox(
        string organizationId,
        string outboxId,
        string leaseOwner,
        string? externalEventId,
        DateTimeOffset now)
    {
        organizationId = UseOrganization(organizationId);
        outboxId = CalendarValidation.RequireId(outboxId, "outboxId");
        leaseOwner = CalendarValidation.RequireId(leaseOwner, "leaseOwner");
        var externalId = CalendarRules.OptionalExternalId(externalEventId, "externalEventId");
        var nowUtc = now.ToUniversalTime();
        using var transaction = _context.Database.BeginTransaction();
        var current = _context.Outbox.AsNoTracking().SingleOrDefault(
            item => item.OrganizationId == organizationId && item.OutboxId == outboxId);
        if (current is null
            || current.Status != CalendarSyncOutboxStatuses.Dispatching
            || !string.Equals(current.LeaseOwner, leaseOwner, StringComparison.Ordinal))
        {
            return null;
        }

        var currentRecord = ToRecord(current);
        var updated = CalendarRules.ValidateOutbox(currentRecord with
        {
            Status = CalendarSyncOutboxStatus.Succeeded,
            LeaseOwner = null,
            LeaseExpiresAt = null,
            LastErrorCode = null,
            ExternalEventId = externalId ?? currentRecord.ExternalEventId,
            UpdatedAt = nowUtc,
            CompletedAt = nowUtc,
        });
        var nowText = CalendarRules.Timestamp(nowUtc);
        var count = _context.Outbox
            .Where(item => item.OrganizationId == organizationId
                && item.OutboxId == outboxId
                && item.Status == CalendarSyncOutboxStatuses.Dispatching
                && item.LeaseOwner == leaseOwner)
            .ExecuteUpdate(setters => setters
                .SetProperty(item => item.Status, CalendarSyncOutboxStatuses.Succeeded)
                .SetProperty(item => item.LeaseOwner, (string?)null)
                .SetProperty(item => item.LeaseExpiresAt, (string?)null)
                .SetProperty(item => item.LastErrorCode, (string?)null)
                .SetProperty(item => item.ExternalEventId, updated.ExternalEventId)
                .SetProperty(item => item.UpdatedAt, nowText)
                .SetProperty(item => item.CompletedAt, nowText));
        if (count != 1)
        {
            return null;
        }

        transaction.Commit();
        return updated;
    }

    public CalendarSyncOutboxRecord? FailOutbox(
        string organizationId,
        string outboxId,
        string leaseOwner,
        string? errorCode,
        DateTimeOffset? nextAttemptAt,
        DateTimeOffset now)
    {
        organizationId = UseOrganization(organizationId);
        outboxId = CalendarValidation.RequireId(outboxId, "outboxId");
        leaseOwner = CalendarValidation.RequireId(leaseOwner, "leaseOwner");
        var code = CalendarRules.OptionalErrorCode(errorCode);
        var nowUtc = now.ToUniversalTime();
        var nextUtc = nextAttemptAt?.ToUniversalTime();
        if (nextUtc is not null && nextUtc < nowUtc)
        {
            throw CalendarRules.Invalid("nextAttemptAt must not be earlier than now.");
        }

        using var transaction = _context.Database.BeginTransaction();
        var current = _context.Outbox.AsNoTracking().SingleOrDefault(
            item => item.OrganizationId == organizationId && item.OutboxId == outboxId);
        if (current is null
            || current.Status != CalendarSyncOutboxStatuses.Dispatching
            || !string.Equals(current.LeaseOwner, leaseOwner, StringComparison.Ordinal))
        {
            return null;
        }

        var currentRecord = ToRecord(current);
        var terminal = nextUtc is null;
        var updated = CalendarRules.ValidateOutbox(currentRecord with
        {
            Status = terminal ? CalendarSyncOutboxStatus.Failed : CalendarSyncOutboxStatus.Pending,
            LeaseOwner = null,
            LeaseExpiresAt = null,
            NextAttemptAt = nextUtc ?? currentRecord.NextAttemptAt,
            LastErrorCode = code,
            UpdatedAt = nowUtc,
            CompletedAt = terminal ? nowUtc : null,
        });
        var statusToken = CalendarRules.Token(updated.Status);
        var nextText = CalendarRules.Timestamp(updated.NextAttemptAt);
        var nowText = CalendarRules.Timestamp(nowUtc);
        var completedText = updated.CompletedAt is null
            ? null
            : CalendarRules.Timestamp(updated.CompletedAt.Value);
        var count = _context.Outbox
            .Where(item => item.OrganizationId == organizationId
                && item.OutboxId == outboxId
                && item.Status == CalendarSyncOutboxStatuses.Dispatching
                && item.LeaseOwner == leaseOwner)
            .ExecuteUpdate(setters => setters
                .SetProperty(item => item.Status, statusToken)
                .SetProperty(item => item.LeaseOwner, (string?)null)
                .SetProperty(item => item.LeaseExpiresAt, (string?)null)
                .SetProperty(item => item.NextAttemptAt, nextText)
                .SetProperty(item => item.LastErrorCode, updated.LastErrorCode)
                .SetProperty(item => item.UpdatedAt, nowText)
                .SetProperty(item => item.CompletedAt, completedText));
        if (count != 1)
        {
            return null;
        }

        transaction.Commit();
        return updated;
    }

    public CalendarSyncOutboxRecord? MarkOutboxUnknown(
        string organizationId,
        string outboxId,
        string leaseOwner,
        string? errorCode,
        DateTimeOffset now)
    {
        organizationId = UseOrganization(organizationId);
        outboxId = CalendarValidation.RequireId(outboxId, "outboxId");
        leaseOwner = CalendarValidation.RequireId(leaseOwner, "leaseOwner");
        var code = CalendarRules.OptionalErrorCode(errorCode);
        var nowUtc = now.ToUniversalTime();
        using var transaction = _context.Database.BeginTransaction();
        var current = _context.Outbox.AsNoTracking().SingleOrDefault(
            item => item.OrganizationId == organizationId && item.OutboxId == outboxId);
        if (current is null
            || current.Status != CalendarSyncOutboxStatuses.Dispatching
            || !string.Equals(current.LeaseOwner, leaseOwner, StringComparison.Ordinal))
        {
            return null;
        }

        var currentRecord = ToRecord(current);
        var updated = CalendarRules.ValidateOutbox(currentRecord with
        {
            Status = CalendarSyncOutboxStatus.Unknown,
            LeaseOwner = null,
            LeaseExpiresAt = null,
            LastErrorCode = code,
            UpdatedAt = nowUtc,
            CompletedAt = null,
        });
        var nowText = CalendarRules.Timestamp(nowUtc);
        var count = _context.Outbox
            .Where(item => item.OrganizationId == organizationId
                && item.OutboxId == outboxId
                && item.Status == CalendarSyncOutboxStatuses.Dispatching
                && item.LeaseOwner == leaseOwner)
            .ExecuteUpdate(setters => setters
                .SetProperty(item => item.Status, CalendarSyncOutboxStatuses.Unknown)
                .SetProperty(item => item.LeaseOwner, (string?)null)
                .SetProperty(item => item.LeaseExpiresAt, (string?)null)
                .SetProperty(item => item.LastErrorCode, updated.LastErrorCode)
                .SetProperty(item => item.UpdatedAt, nowText));
        if (count != 1)
        {
            return null;
        }

        transaction.Commit();
        return updated;
    }

    public int StopOutboxForConnection(
        string organizationId,
        string connectionId,
        string? errorCode,
        DateTimeOffset now)
    {
        organizationId = UseOrganization(organizationId);
        connectionId = CalendarValidation.RequireId(connectionId, "connectionId");
        var code = CalendarRules.OptionalErrorCode(errorCode);
        var nowText = CalendarRules.Timestamp(now.ToUniversalTime());
        return _context.Outbox
            .Where(item => item.OrganizationId == organizationId
                && item.ConnectionId == connectionId
                && item.Status == "pending")
            .ExecuteUpdate(setters => setters
                .SetProperty(item => item.Status, CalendarSyncOutboxStatuses.Failed)
                .SetProperty(item => item.LeaseOwner, (string?)null)
                .SetProperty(item => item.LeaseExpiresAt, (string?)null)
                .SetProperty(item => item.LastErrorCode, code)
                .SetProperty(item => item.UpdatedAt, nowText)
                .SetProperty(item => item.CompletedAt, nowText));
    }

    public CalendarSyncOutboxRecord? ResolveUnknownOutbox(
        string organizationId,
        string outboxId,
        bool succeeded,
        string? externalEventId,
        string? errorCode,
        DateTimeOffset? nextAttemptAt,
        DateTimeOffset now)
    {
        organizationId = UseOrganization(organizationId);
        outboxId = CalendarValidation.RequireId(outboxId, "outboxId");
        var external = CalendarRules.OptionalExternalId(externalEventId, "externalEventId");
        var code = CalendarRules.OptionalErrorCode(errorCode);
        var nowUtc = now.ToUniversalTime();
        var nextUtc = nextAttemptAt?.ToUniversalTime();
        if (nextUtc is not null && nextUtc < nowUtc)
        {
            throw CalendarRules.Invalid("nextAttemptAt must not be earlier than now.");
        }

        using var transaction = _context.Database.BeginTransaction();
        var current = _context.Outbox.AsNoTracking().SingleOrDefault(
            item => item.OrganizationId == organizationId && item.OutboxId == outboxId);
        if (current is null || current.Status != CalendarSyncOutboxStatuses.Unknown)
        {
            return null;
        }

        var currentRecord = ToRecord(current);
        var updated = CalendarRules.ValidateOutbox(currentRecord with
        {
            Status = succeeded
                ? CalendarSyncOutboxStatus.Succeeded
                : nextUtc is not null
                    ? CalendarSyncOutboxStatus.Pending
                    : CalendarSyncOutboxStatus.Failed,
            NextAttemptAt = nextUtc ?? currentRecord.NextAttemptAt,
            LastErrorCode = succeeded ? null : code,
            ExternalEventId = succeeded ? external ?? currentRecord.ExternalEventId : currentRecord.ExternalEventId,
            UpdatedAt = nowUtc,
            CompletedAt = succeeded || nextUtc is null ? nowUtc : null,
        });
        var statusToken = CalendarRules.Token(updated.Status);
        var nextText = CalendarRules.Timestamp(updated.NextAttemptAt);
        var nowText = CalendarRules.Timestamp(nowUtc);
        var completedText = updated.CompletedAt is null
            ? null
            : CalendarRules.Timestamp(updated.CompletedAt.Value);
        var count = _context.Outbox
            .Where(item => item.OrganizationId == organizationId
                && item.OutboxId == outboxId
                && item.Status == CalendarSyncOutboxStatuses.Unknown)
            .ExecuteUpdate(setters => setters
                .SetProperty(item => item.Status, statusToken)
                .SetProperty(item => item.NextAttemptAt, nextText)
                .SetProperty(item => item.LastErrorCode, updated.LastErrorCode)
                .SetProperty(item => item.ExternalEventId, updated.ExternalEventId)
                .SetProperty(item => item.UpdatedAt, nowText)
                .SetProperty(item => item.CompletedAt, completedText));
        if (count != 1)
        {
            return null;
        }

        transaction.Commit();
        return updated;
    }
}

internal static class CalendarSyncOutboxStatuses
{
    public const string Pending = "pending";
    public const string Dispatching = "dispatching";
    public const string Succeeded = "succeeded";
    public const string Failed = "failed";
    public const string Unknown = "unknown";
}
