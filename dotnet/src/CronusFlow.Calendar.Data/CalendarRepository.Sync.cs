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
}
