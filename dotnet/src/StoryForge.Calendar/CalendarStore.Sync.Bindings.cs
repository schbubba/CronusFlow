using Microsoft.Data.Sqlite;

namespace StoryForge.Calendar;

public sealed partial class CalendarStore
{
    private const string BindingColumns =
        """
        binding_id, organization_id, connection_id, calendar_id, direction, status,
        external_calendar_id, sync_token, channel_metadata_json, last_success_at,
        last_error_code, version, created_at, updated_at
        """;

    public CalendarSyncBindingRecord CreateBinding(CalendarSyncBindingRecord binding)
    {
        ArgumentNullException.ThrowIfNull(binding);
        var normalized = ValidateBinding(binding);
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var connectionRecord = ReadConnection(
                connection,
                transaction,
                normalized.OrganizationId,
                normalized.ConnectionId)
                ?? throw new CalendarNotFoundException("Connection was not found.");
            if (connectionRecord.Status != CalendarConnectionStatus.Connected)
            {
                throw Invalid("Only a connected calendar connection can be bound.");
            }

            var calendar = ReadCalendar(
                connection,
                transaction,
                normalized.OrganizationId,
                normalized.CalendarId)
                ?? throw new CalendarNotFoundException("Calendar was not found.");
            if (calendar.Status != CalendarStatus.Active)
            {
                throw Invalid("An archived calendar cannot be bound.");
            }

            try
            {
                using var insert = connection.CreateCommand();
                insert.Transaction = transaction;
                insert.CommandText = """
                    INSERT INTO platform_sync_bindings (
                        binding_id, organization_id, connection_id, calendar_id, direction,
                        status, external_calendar_id, sync_token, channel_metadata_json,
                        last_success_at, last_error_code, version, created_at, updated_at)
                    VALUES (
                        $id, $organization, $connection, $calendar, $direction,
                        $status, $external_calendar, $sync_token, $channel_metadata,
                        $last_success, $last_error, $version, $created, $updated);
                    """;
                AddBindingParameters(insert, normalized);
                insert.ExecuteNonQuery();
            }
            catch (SqliteException exception) when (IsUniqueViolation(exception))
            {
                throw new CalendarConflictException(
                    "The connection is already bound to this calendar.",
                    "calendar.binding.conflict");
            }

            transaction.Commit();
            return normalized;
        }
    }

    public CalendarSyncBindingRecord? GetBinding(string organizationId, string bindingId)
    {
        organizationId = RequireOrganization(organizationId);
        bindingId = CalendarValidation.RequireId(bindingId, "bindingId");
        lock (_gate)
        {
            using var connection = Open();
            return ReadBinding(connection, null, organizationId, bindingId);
        }
    }

    public IReadOnlyList<CalendarSyncBindingRecord> ListBindings(
        string organizationId,
        string? calendarId = null,
        int limit = 200)
    {
        organizationId = RequireOrganization(organizationId);
        if (calendarId is not null)
        {
            calendarId = CalendarValidation.RequireId(calendarId, "calendarId");
        }

        var bounded = Math.Clamp(limit, 1, 500);
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"""
                SELECT {BindingColumns}
                FROM platform_sync_bindings
                WHERE organization_id = $organization
                  AND ($calendar IS NULL OR calendar_id = $calendar)
                ORDER BY created_at, binding_id
                LIMIT $limit;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$calendar", calendarId);
            Add(command, "$limit", bounded);
            using var reader = command.ExecuteReader();
            var rows = new List<CalendarSyncBindingRecord>();
            while (reader.Read())
            {
                rows.Add(ReadBinding(reader));
            }

            return rows;
        }
    }

    public bool DeleteBinding(string organizationId, string bindingId)
    {
        organizationId = RequireOrganization(organizationId);
        bindingId = CalendarValidation.RequireId(bindingId, "bindingId");
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var existing = ReadBinding(connection, transaction, organizationId, bindingId);
            if (existing is null)
            {
                transaction.Commit();
                return false;
            }

            using (var outbox = connection.CreateCommand())
            {
                outbox.Transaction = transaction;
                outbox.CommandText = """
                    DELETE FROM platform_sync_outbox
                    WHERE organization_id = $organization AND binding_id = $binding;
                    """;
                Add(outbox, "$organization", organizationId);
                Add(outbox, "$binding", bindingId);
                outbox.ExecuteNonQuery();
            }

            using (var conflicts = connection.CreateCommand())
            {
                conflicts.Transaction = transaction;
                conflicts.CommandText = """
                    DELETE FROM platform_sync_conflicts
                    WHERE organization_id = $organization
                      AND binding_id = $binding
                      AND state = 'open';
                    """;
                Add(conflicts, "$organization", organizationId);
                Add(conflicts, "$binding", bindingId);
                conflicts.ExecuteNonQuery();
            }

            using (var mappings = connection.CreateCommand())
            {
                mappings.Transaction = transaction;
                mappings.CommandText = """
                    DELETE FROM platform_sync_mappings
                    WHERE organization_id = $organization
                      AND binding_id = $binding
                      AND local_tombstone_at IS NULL
                      AND external_tombstone_at IS NULL;
                    """;
                Add(mappings, "$organization", organizationId);
                Add(mappings, "$binding", bindingId);
                mappings.ExecuteNonQuery();
            }

            using (var delete = connection.CreateCommand())
            {
                delete.Transaction = transaction;
                delete.CommandText = """
                    DELETE FROM platform_sync_bindings
                    WHERE organization_id = $organization AND binding_id = $id;
                    """;
                Add(delete, "$organization", organizationId);
                Add(delete, "$id", bindingId);
                delete.ExecuteNonQuery();
            }

            transaction.Commit();
            return true;
        }
    }

    private static CalendarSyncBindingRecord ValidateBinding(CalendarSyncBindingRecord record)
    {
        var bindingId = CalendarValidation.RequireId(record.BindingId, "bindingId");
        var organizationId = RequireOrganization(record.OrganizationId);
        var connectionId = CalendarValidation.RequireId(record.ConnectionId, "connectionId");
        var calendarId = CalendarValidation.RequireId(record.CalendarId, "calendarId");
        if (!Enum.IsDefined(record.Direction))
        {
            throw Invalid("direction must be outbound or two_way.");
        }

        if (!Enum.IsDefined(record.Status))
        {
            throw Invalid("binding status is not supported.");
        }

        var externalCalendarId = RequireExternalId(record.ExternalCalendarId, "externalCalendarId");
        var syncToken = OptionalOpaqueValue(record.SyncToken, "syncToken");
        var channelMetadata = OptionalJsonObject(record.ChannelMetadataJson, "channelMetadataJson");
        DateTimeOffset? lastSuccess = record.LastSuccessAt?.ToUniversalTime();
        var lastError = OptionalErrorCode(record.LastErrorCode);
        if (record.Version < 1)
        {
            throw Invalid("version must be at least 1.");
        }

        var createdAt = record.CreatedAt.ToUniversalTime();
        var updatedAt = record.UpdatedAt.ToUniversalTime();
        if (updatedAt < createdAt)
        {
            throw Invalid("updatedAt must not be earlier than createdAt.");
        }

        return new CalendarSyncBindingRecord(
            bindingId,
            organizationId,
            connectionId,
            calendarId,
            record.Direction,
            record.Status,
            externalCalendarId,
            syncToken,
            channelMetadata,
            lastSuccess,
            lastError,
            record.Version,
            createdAt,
            updatedAt);
    }

    private static void AddBindingParameters(SqliteCommand command, CalendarSyncBindingRecord record)
    {
        Add(command, "$id", record.BindingId);
        Add(command, "$organization", record.OrganizationId);
        Add(command, "$connection", record.ConnectionId);
        Add(command, "$calendar", record.CalendarId);
        Add(command, "$direction", Token(record.Direction));
        Add(command, "$status", Token(record.Status));
        Add(command, "$external_calendar", record.ExternalCalendarId);
        Add(command, "$sync_token", record.SyncToken);
        Add(command, "$channel_metadata", record.ChannelMetadataJson);
        Add(command, "$last_success",
            record.LastSuccessAt is null ? null : Timestamp(record.LastSuccessAt.Value));
        Add(command, "$last_error", record.LastErrorCode);
        Add(command, "$version", record.Version);
        Add(command, "$created", Timestamp(record.CreatedAt));
        Add(command, "$updated", Timestamp(record.UpdatedAt));
    }

    private static CalendarSyncBindingRecord? ReadBinding(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId,
        string bindingId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            SELECT {BindingColumns}
            FROM platform_sync_bindings
            WHERE organization_id = $organization AND binding_id = $id;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$id", bindingId);
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadBinding(reader) : null;
    }

    private static CalendarSyncBindingRecord ReadBinding(SqliteDataReader reader) =>
        new(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetString(3),
            ParseToken<CalendarSyncBindingDirection>(reader.GetString(4), "direction"),
            ParseToken<CalendarSyncBindingStatus>(reader.GetString(5), "status"),
            reader.GetString(6),
            reader.IsDBNull(7) ? null : reader.GetString(7),
            reader.IsDBNull(8) ? null : reader.GetString(8),
            reader.IsDBNull(9) ? null : ParseTimestamp(reader.GetString(9)),
            reader.IsDBNull(10) ? null : reader.GetString(10),
            reader.GetInt32(11),
            ParseTimestamp(reader.GetString(12)),
            ParseTimestamp(reader.GetString(13)));
}
