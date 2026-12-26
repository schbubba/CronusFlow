using Microsoft.Data.Sqlite;

namespace StoryForge.Calendar;

public sealed partial class CalendarStore
{
    private const string MappingColumns =
        """
        mapping_id, organization_id, binding_id, event_id, external_calendar_id,
        external_event_id, ical_uid, external_etag, external_updated_at,
        last_synced_local_version, last_synced_hash, local_tombstone_at,
        external_tombstone_at, created_at, updated_at
        """;

    public CalendarSyncMappingRecord CreateMapping(CalendarSyncMappingRecord mapping)
    {
        ArgumentNullException.ThrowIfNull(mapping);
        var normalized = ValidateMapping(mapping);
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var binding = ReadBinding(
                connection,
                transaction,
                normalized.OrganizationId,
                normalized.BindingId)
                ?? throw new CalendarNotFoundException("Binding was not found.");
            if (!string.Equals(
                    binding.ExternalCalendarId,
                    normalized.ExternalCalendarId,
                    StringComparison.Ordinal))
            {
                throw Invalid("mapping.externalCalendarId must match the binding.");
            }

            RequireEventInBindingCalendar(
                connection,
                transaction,
                normalized.OrganizationId,
                binding,
                normalized.EventId);

            try
            {
                using var insert = connection.CreateCommand();
                insert.Transaction = transaction;
                insert.CommandText = """
                    INSERT INTO platform_sync_mappings (
                        mapping_id, organization_id, binding_id, event_id,
                        external_calendar_id, external_event_id, ical_uid,
                        external_etag, external_updated_at, last_synced_local_version,
                        last_synced_hash, local_tombstone_at, external_tombstone_at,
                        created_at, updated_at)
                    VALUES (
                        $id, $organization, $binding, $event,
                        $external_calendar, $external_event, $ical_uid,
                        $etag, $external_updated, $local_version,
                        $synced_hash, $local_tombstone, $external_tombstone,
                        $created, $updated);
                    """;
                AddMappingParameters(insert, normalized);
                insert.ExecuteNonQuery();
            }
            catch (SqliteException exception) when (IsUniqueViolation(exception))
            {
                throw new CalendarConflictException(
                    "A mapping already exists for this binding and event.",
                    "calendar.mapping.conflict");
            }

            transaction.Commit();
            return normalized;
        }
    }

    public CalendarSyncMappingRecord? GetMapping(string organizationId, string mappingId)
    {
        organizationId = RequireOrganization(organizationId);
        mappingId = CalendarValidation.RequireId(mappingId, "mappingId");
        lock (_gate)
        {
            using var connection = Open();
            return ReadMapping(connection, null, organizationId, mappingId);
        }
    }

    public IReadOnlyList<CalendarSyncMappingRecord> ListMappings(
        string organizationId,
        string? bindingId = null,
        int limit = 200)
    {
        organizationId = RequireOrganization(organizationId);
        if (bindingId is not null)
        {
            bindingId = CalendarValidation.RequireId(bindingId, "bindingId");
        }

        var bounded = Math.Clamp(limit, 1, 500);
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"""
                SELECT {MappingColumns}
                FROM platform_sync_mappings
                WHERE organization_id = $organization
                  AND ($binding IS NULL OR binding_id = $binding)
                ORDER BY created_at, mapping_id
                LIMIT $limit;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$binding", bindingId);
            Add(command, "$limit", bounded);
            using var reader = command.ExecuteReader();
            var rows = new List<CalendarSyncMappingRecord>();
            while (reader.Read())
            {
                rows.Add(ReadMapping(reader));
            }

            return rows;
        }
    }

    public CalendarSyncMappingRecord SetMappingTombstone(
        string organizationId,
        string mappingId,
        bool local,
        DateTimeOffset at)
    {
        organizationId = RequireOrganization(organizationId);
        mappingId = CalendarValidation.RequireId(mappingId, "mappingId");
        var tombstoneAt = at.ToUniversalTime();
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var current = ReadMapping(connection, transaction, organizationId, mappingId)
                ?? throw new CalendarNotFoundException("Mapping was not found.");
            var updated = ValidateMapping(current with
            {
                LocalTombstoneAt = local ? tombstoneAt : current.LocalTombstoneAt,
                ExternalTombstoneAt = local ? current.ExternalTombstoneAt : tombstoneAt,
                UpdatedAt = tombstoneAt,
            });
            using (var update = connection.CreateCommand())
            {
                update.Transaction = transaction;
                update.CommandText = """
                    UPDATE platform_sync_mappings
                    SET local_tombstone_at = $local_tombstone,
                        external_tombstone_at = $external_tombstone,
                        updated_at = $updated
                    WHERE organization_id = $organization
                      AND mapping_id = $id
                      AND updated_at = $expected;
                    """;
                Add(update, "$local_tombstone", updated.LocalTombstoneAt is null
                    ? null
                    : Timestamp(updated.LocalTombstoneAt.Value));
                Add(update, "$external_tombstone", updated.ExternalTombstoneAt is null
                    ? null
                    : Timestamp(updated.ExternalTombstoneAt.Value));
                Add(update, "$updated", Timestamp(updated.UpdatedAt));
                Add(update, "$organization", organizationId);
                Add(update, "$id", mappingId);
                Add(update, "$expected", Timestamp(current.UpdatedAt));
                if (update.ExecuteNonQuery() == 0)
                {
                    throw new CalendarConflictException(
                        "The mapping changed since it was read.",
                        "calendar.mapping.version-conflict");
                }
            }

            transaction.Commit();
            return updated;
        }
    }

    private static CalendarSyncMappingRecord ValidateMapping(CalendarSyncMappingRecord record)
    {
        var mappingId = CalendarValidation.RequireId(record.MappingId, "mappingId");
        var organizationId = RequireOrganization(record.OrganizationId);
        var bindingId = CalendarValidation.RequireId(record.BindingId, "bindingId");
        var eventId = CalendarValidation.RequireId(record.EventId, "eventId");
        var externalCalendarId = RequireExternalId(
            record.ExternalCalendarId,
            "externalCalendarId");
        var externalEventId = OptionalExternalId(record.ExternalEventId, "externalEventId");
        var icalUid = RequireOpaqueValue(record.ICalUid, "icalUid", 512);
        var etag = OptionalOpaqueValue(record.ExternalEtag, "externalEtag", 1024);
        DateTimeOffset? externalUpdated = record.ExternalUpdatedAt?.ToUniversalTime();
        if (record.LastSyncedLocalVersion < 0)
        {
            throw Invalid("lastSyncedLocalVersion must not be negative.");
        }

        var syncedHash = OptionalOpaqueValue(record.LastSyncedHash, "lastSyncedHash", 256);
        DateTimeOffset? localTombstone = record.LocalTombstoneAt?.ToUniversalTime();
        DateTimeOffset? externalTombstone = record.ExternalTombstoneAt?.ToUniversalTime();
        var createdAt = record.CreatedAt.ToUniversalTime();
        var updatedAt = record.UpdatedAt.ToUniversalTime();
        if (updatedAt < createdAt)
        {
            throw Invalid("updatedAt must not be earlier than createdAt.");
        }

        return new CalendarSyncMappingRecord(
            mappingId,
            organizationId,
            bindingId,
            eventId,
            externalCalendarId,
            externalEventId,
            icalUid,
            etag,
            externalUpdated,
            record.LastSyncedLocalVersion,
            syncedHash,
            localTombstone,
            externalTombstone,
            createdAt,
            updatedAt);
    }

    private static void AddMappingParameters(
        SqliteCommand command,
        CalendarSyncMappingRecord record)
    {
        Add(command, "$id", record.MappingId);
        Add(command, "$organization", record.OrganizationId);
        Add(command, "$binding", record.BindingId);
        Add(command, "$event", record.EventId);
        Add(command, "$external_calendar", record.ExternalCalendarId);
        Add(command, "$external_event", record.ExternalEventId);
        Add(command, "$ical_uid", record.ICalUid);
        Add(command, "$etag", record.ExternalEtag);
        Add(command, "$external_updated", record.ExternalUpdatedAt is null
            ? null
            : Timestamp(record.ExternalUpdatedAt.Value));
        Add(command, "$local_version", record.LastSyncedLocalVersion);
        Add(command, "$synced_hash", record.LastSyncedHash);
        Add(command, "$local_tombstone", record.LocalTombstoneAt is null
            ? null
            : Timestamp(record.LocalTombstoneAt.Value));
        Add(command, "$external_tombstone", record.ExternalTombstoneAt is null
            ? null
            : Timestamp(record.ExternalTombstoneAt.Value));
        Add(command, "$created", Timestamp(record.CreatedAt));
        Add(command, "$updated", Timestamp(record.UpdatedAt));
    }

    private static CalendarSyncMappingRecord? ReadMapping(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId,
        string mappingId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            SELECT {MappingColumns}
            FROM platform_sync_mappings
            WHERE organization_id = $organization AND mapping_id = $id;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$id", mappingId);
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadMapping(reader) : null;
    }

    private static CalendarSyncMappingRecord ReadMapping(SqliteDataReader reader) =>
        new(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetString(3),
            reader.GetString(4),
            reader.IsDBNull(5) ? null : reader.GetString(5),
            reader.GetString(6),
            reader.IsDBNull(7) ? null : reader.GetString(7),
            reader.IsDBNull(8) ? null : ParseTimestamp(reader.GetString(8)),
            reader.GetInt32(9),
            reader.IsDBNull(10) ? null : reader.GetString(10),
            reader.IsDBNull(11) ? null : ParseTimestamp(reader.GetString(11)),
            reader.IsDBNull(12) ? null : ParseTimestamp(reader.GetString(12)),
            ParseTimestamp(reader.GetString(13)),
            ParseTimestamp(reader.GetString(14)));
}
