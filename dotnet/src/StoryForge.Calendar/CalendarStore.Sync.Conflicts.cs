using Microsoft.Data.Sqlite;

namespace StoryForge.Calendar;

public sealed partial class CalendarStore
{
    private const string ConflictColumns =
        """
        conflict_id, organization_id, connection_id, binding_id, event_id, fields_json,
        local_version, local_hash, external_etag, external_hash, state, version,
        created_at, updated_at, resolved_at
        """;

    public CalendarSyncConflictRecord CreateConflict(CalendarSyncConflictRecord conflict)
    {
        ArgumentNullException.ThrowIfNull(conflict);
        var normalized = ValidateConflict(conflict);
        if (normalized.State != CalendarSyncConflictState.Open
            || normalized.ResolvedAt is not null)
        {
            throw Invalid("A new conflict must be open and unresolved.");
        }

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
                    binding.ConnectionId,
                    normalized.ConnectionId,
                    StringComparison.Ordinal))
            {
                throw Invalid("conflict.connectionId must match the binding.");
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
                    INSERT INTO platform_sync_conflicts (
                        conflict_id, organization_id, connection_id, binding_id, event_id,
                        fields_json, local_version, local_hash, external_etag,
                        external_hash, state, version, created_at, updated_at, resolved_at)
                    VALUES (
                        $id, $organization, $connection, $binding, $event,
                        $fields, $local_version, $local_hash, $etag,
                        $external_hash, $state, $version, $created, $updated, $resolved);
                    """;
                AddConflictParameters(insert, normalized);
                insert.ExecuteNonQuery();
            }
            catch (SqliteException exception) when (IsUniqueViolation(exception))
            {
                throw new CalendarConflictException(
                    "A conflict with this id already exists.",
                    "calendar.conflict.id-conflict");
            }

            transaction.Commit();
            return normalized;
        }
    }

    public CalendarSyncConflictRecord? GetConflict(string organizationId, string conflictId)
    {
        organizationId = RequireOrganization(organizationId);
        conflictId = CalendarValidation.RequireId(conflictId, "conflictId");
        lock (_gate)
        {
            using var connection = Open();
            return ReadConflict(connection, null, organizationId, conflictId);
        }
    }

    public IReadOnlyList<CalendarSyncConflictRecord> ListConflicts(
        string organizationId,
        CalendarSyncConflictState? state = null,
        int limit = 200)
    {
        organizationId = RequireOrganization(organizationId);
        var bounded = Math.Clamp(limit, 1, 500);
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"""
                SELECT {ConflictColumns}
                FROM platform_sync_conflicts
                WHERE organization_id = $organization
                  AND ($state IS NULL OR state = $state)
                ORDER BY created_at, conflict_id
                LIMIT $limit;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$state", state is null ? null : Token(state.Value));
            Add(command, "$limit", bounded);
            using var reader = command.ExecuteReader();
            var rows = new List<CalendarSyncConflictRecord>();
            while (reader.Read())
            {
                rows.Add(ReadConflict(reader));
            }

            return rows;
        }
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
            throw Invalid("Conflict resolution must be resolved_local or resolved_external.");
        }

        organizationId = RequireOrganization(organizationId);
        conflictId = CalendarValidation.RequireId(conflictId, "conflictId");
        var resolvedAt = at.ToUniversalTime();
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var current = ReadConflict(connection, transaction, organizationId, conflictId)
                ?? throw new CalendarNotFoundException("Conflict was not found.");
            if (current.Version != expectedVersion)
            {
                throw new CalendarConflictException(
                    "The conflict version does not match the current version.",
                    "calendar.conflict.version-conflict");
            }

            if (current.State != CalendarSyncConflictState.Open)
            {
                throw new CalendarConflictException(
                    "The conflict is already resolved.",
                    "calendar.conflict.already-resolved");
            }

            var updated = ValidateConflict(current with
            {
                State = resolution,
                ResolvedAt = resolvedAt,
                UpdatedAt = resolvedAt,
                Version = current.Version + 1,
            });
            using (var update = connection.CreateCommand())
            {
                update.Transaction = transaction;
                update.CommandText = """
                    UPDATE platform_sync_conflicts
                    SET state = $state,
                        resolved_at = $resolved,
                        updated_at = $updated,
                        version = $version
                    WHERE organization_id = $organization
                      AND conflict_id = $id
                      AND state = 'open'
                      AND version = $expected;
                    """;
                Add(update, "$state", Token(updated.State));
                Add(update, "$resolved", Timestamp(resolvedAt));
                Add(update, "$updated", Timestamp(resolvedAt));
                Add(update, "$version", updated.Version);
                Add(update, "$organization", organizationId);
                Add(update, "$id", conflictId);
                Add(update, "$expected", expectedVersion);
                if (update.ExecuteNonQuery() == 0)
                {
                    throw new CalendarConflictException(
                        "The conflict changed since it was read.",
                        "calendar.conflict.version-conflict");
                }
            }

            transaction.Commit();
            return updated;
        }
    }

    private static CalendarSyncConflictRecord ValidateConflict(CalendarSyncConflictRecord record)
    {
        var conflictId = CalendarValidation.RequireId(record.ConflictId, "conflictId");
        var organizationId = RequireOrganization(record.OrganizationId);
        var connectionId = CalendarValidation.RequireId(record.ConnectionId, "connectionId");
        var bindingId = CalendarValidation.RequireId(record.BindingId, "bindingId");
        var eventId = CalendarValidation.RequireId(record.EventId, "eventId");
        var fields = RequireJsonStringArray(record.FieldsJson, "fieldsJson", 32, 64);
        if (record.LocalVersion < 1)
        {
            throw Invalid("localVersion must be at least 1.");
        }

        var localHash = RequireOpaqueValue(record.LocalHash, "localHash", 256);
        var etag = OptionalOpaqueValue(record.ExternalEtag, "externalEtag", 1024);
        var externalHash = OptionalOpaqueValue(record.ExternalHash, "externalHash", 256);
        if (!Enum.IsDefined(record.State))
        {
            throw Invalid("conflict state is not supported.");
        }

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

        DateTimeOffset? resolvedAt = record.ResolvedAt?.ToUniversalTime();
        if (record.State == CalendarSyncConflictState.Open && resolvedAt is not null)
        {
            throw Invalid("An open conflict must not set resolvedAt.");
        }

        if (record.State != CalendarSyncConflictState.Open && resolvedAt is null)
        {
            throw Invalid("A resolved conflict requires resolvedAt.");
        }

        return new CalendarSyncConflictRecord(
            conflictId,
            organizationId,
            connectionId,
            bindingId,
            eventId,
            fields,
            record.LocalVersion,
            localHash,
            etag,
            externalHash,
            record.State,
            record.Version,
            createdAt,
            updatedAt,
            resolvedAt);
    }

    private static void AddConflictParameters(
        SqliteCommand command,
        CalendarSyncConflictRecord record)
    {
        Add(command, "$id", record.ConflictId);
        Add(command, "$organization", record.OrganizationId);
        Add(command, "$connection", record.ConnectionId);
        Add(command, "$binding", record.BindingId);
        Add(command, "$event", record.EventId);
        Add(command, "$fields", record.FieldsJson);
        Add(command, "$local_version", record.LocalVersion);
        Add(command, "$local_hash", record.LocalHash);
        Add(command, "$etag", record.ExternalEtag);
        Add(command, "$external_hash", record.ExternalHash);
        Add(command, "$state", Token(record.State));
        Add(command, "$version", record.Version);
        Add(command, "$created", Timestamp(record.CreatedAt));
        Add(command, "$updated", Timestamp(record.UpdatedAt));
        Add(command, "$resolved", record.ResolvedAt is null
            ? null
            : Timestamp(record.ResolvedAt.Value));
    }

    private static CalendarSyncConflictRecord? ReadConflict(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId,
        string conflictId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            SELECT {ConflictColumns}
            FROM platform_sync_conflicts
            WHERE organization_id = $organization AND conflict_id = $id;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$id", conflictId);
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadConflict(reader) : null;
    }

    private static CalendarSyncConflictRecord ReadConflict(SqliteDataReader reader) =>
        new(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetString(3),
            reader.GetString(4),
            reader.GetString(5),
            reader.GetInt32(6),
            reader.GetString(7),
            reader.IsDBNull(8) ? null : reader.GetString(8),
            reader.IsDBNull(9) ? null : reader.GetString(9),
            ParseToken<CalendarSyncConflictState>(reader.GetString(10), "state"),
            reader.GetInt32(11),
            ParseTimestamp(reader.GetString(12)),
            ParseTimestamp(reader.GetString(13)),
            reader.IsDBNull(14) ? null : ParseTimestamp(reader.GetString(14)));
}
