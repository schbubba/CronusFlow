using Microsoft.Data.Sqlite;

namespace StoryForge.Calendar;

public sealed partial class CalendarStore
{
    private const string OutboxColumns =
        """
        outbox_id, organization_id, connection_id, binding_id, event_id, event_version,
        operation, idempotency_key, status, attempts, lease_owner, lease_expires_at,
        next_attempt_at, last_error_code, external_event_id, created_at, updated_at,
        completed_at
        """;

    public CalendarSyncOutboxRecord EnqueueOutbox(CalendarSyncOutboxRecord outbox)
    {
        ArgumentNullException.ThrowIfNull(outbox);
        var normalized = ValidateOutbox(outbox);
        if (normalized.Status != CalendarSyncOutboxStatus.Pending
            || normalized.Attempts != 0
            || normalized.LeaseOwner is not null
            || normalized.LeaseExpiresAt is not null
            || normalized.CompletedAt is not null)
        {
            throw Invalid("A new outbox item must be pending with no lease or attempts.");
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
                throw Invalid("outbox.connectionId must match the binding.");
            }

            RequireEventInBindingCalendar(
                connection,
                transaction,
                normalized.OrganizationId,
                binding,
                normalized.EventId);
            using (var existingCommand = connection.CreateCommand())
            {
                existingCommand.Transaction = transaction;
                existingCommand.CommandText = $"""
                    SELECT {OutboxColumns}
                    FROM platform_sync_outbox
                    WHERE binding_id = $binding AND idempotency_key = $key;
                    """;
                Add(existingCommand, "$binding", normalized.BindingId);
                Add(existingCommand, "$key", normalized.IdempotencyKey);
                using var reader = existingCommand.ExecuteReader();
                if (reader.Read())
                {
                    var existing = ReadOutbox(reader);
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
            }

            try
            {
                using var insert = connection.CreateCommand();
                insert.Transaction = transaction;
                insert.CommandText = """
                    INSERT INTO platform_sync_outbox (
                        outbox_id, organization_id, connection_id, binding_id, event_id,
                        event_version, operation, idempotency_key, status, attempts,
                        lease_owner, lease_expires_at, next_attempt_at, last_error_code,
                        external_event_id, created_at, updated_at, completed_at)
                    VALUES (
                        $id, $organization, $connection, $binding, $event,
                        $event_version, $operation, $key, $status, $attempts,
                        $lease_owner, $lease_expires, $next_attempt, $last_error,
                        $external_event, $created, $updated, $completed);
                    """;
                AddOutboxParameters(insert, normalized);
                insert.ExecuteNonQuery();
            }
            catch (SqliteException exception) when (IsUniqueViolation(exception))
            {
                throw new CalendarConflictException(
                    "An outbox item with this id already exists.",
                    "calendar.outbox.conflict");
            }

            transaction.Commit();
            return normalized;
        }
    }

    public CalendarSyncOutboxRecord? GetOutbox(string organizationId, string outboxId)
    {
        organizationId = RequireOrganization(organizationId);
        outboxId = CalendarValidation.RequireId(outboxId, "outboxId");
        lock (_gate)
        {
            using var connection = Open();
            return ReadOutbox(connection, null, organizationId, outboxId);
        }
    }

    public IReadOnlyList<CalendarSyncOutboxRecord> ListOutbox(
        string organizationId,
        CalendarSyncOutboxStatus? status = null,
        int limit = 200)
    {
        organizationId = RequireOrganization(organizationId);
        var bounded = Math.Clamp(limit, 1, 500);
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"""
                SELECT {OutboxColumns}
                FROM platform_sync_outbox
                WHERE organization_id = $organization
                  AND ($status IS NULL OR status = $status)
                ORDER BY created_at, outbox_id
                LIMIT $limit;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$status", status is null ? null : Token(status.Value));
            Add(command, "$limit", bounded);
            using var reader = command.ExecuteReader();
            var rows = new List<CalendarSyncOutboxRecord>();
            while (reader.Read())
            {
                rows.Add(ReadOutbox(reader));
            }

            return rows;
        }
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
            : RequireOrganization(organizationId);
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
        var bounded = Math.Clamp(limit, 1, 100);
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var candidates = new List<CalendarSyncOutboxRecord>();
            using (var select = connection.CreateCommand())
            {
                select.Transaction = transaction;
                select.CommandText = $"""
                    SELECT {OutboxColumns}
                    FROM platform_sync_outbox
                    WHERE ((status = 'pending' AND next_attempt_at <= $now)
                       OR (status = 'dispatching'
                           AND lease_expires_at IS NOT NULL
                           AND lease_expires_at <= $now))
                      AND ($organization IS NULL OR organization_id = $organization)
                      AND ($connection IS NULL OR connection_id = $connection)
                    ORDER BY next_attempt_at, created_at, outbox_id
                    LIMIT $limit;
                    """;
                Add(select, "$now", Timestamp(nowUtc));
                Add(select, "$limit", bounded);
                Add(select, "$organization", organizationId);
                Add(select, "$connection", connectionId);
                using var reader = select.ExecuteReader();
                while (reader.Read())
                {
                    candidates.Add(ReadOutbox(reader));
                }
            }

            var claimed = new List<CalendarSyncOutboxRecord>(candidates.Count);
            foreach (var candidate in candidates)
            {
                using (var update = connection.CreateCommand())
                {
                    update.Transaction = transaction;
                    update.CommandText = """
                        UPDATE platform_sync_outbox
                        SET status = 'dispatching',
                            lease_owner = $owner,
                            lease_expires_at = $expires,
                            attempts = attempts + 1,
                            updated_at = $now
                        WHERE organization_id = $organization
                          AND outbox_id = $outbox
                          AND status = $expected_status;
                        """;
                    Add(update, "$owner", leaseOwner);
                    Add(update, "$expires", Timestamp(expiresAt));
                    Add(update, "$now", Timestamp(nowUtc));
                    Add(update, "$organization", candidate.OrganizationId);
                    Add(update, "$outbox", candidate.OutboxId);
                    Add(update, "$expected_status", Token(candidate.Status));
                    if (update.ExecuteNonQuery() != 1)
                    {
                        throw new CalendarConflictException(
                            "The outbox item changed while it was being claimed.",
                            "calendar.outbox.claim-conflict");
                    }
                }

                claimed.Add(candidate with
                {
                    Status = CalendarSyncOutboxStatus.Dispatching,
                    Attempts = candidate.Attempts + 1,
                    LeaseOwner = leaseOwner,
                    LeaseExpiresAt = expiresAt,
                    UpdatedAt = nowUtc,
                });
            }

            transaction.Commit();
            return claimed;
        }
    }

    public CalendarSyncOutboxRecord? CompleteOutbox(
        string organizationId,
        string outboxId,
        string leaseOwner,
        string? externalEventId,
        DateTimeOffset now)
    {
        organizationId = RequireOrganization(organizationId);
        outboxId = CalendarValidation.RequireId(outboxId, "outboxId");
        leaseOwner = CalendarValidation.RequireId(leaseOwner, "leaseOwner");
        var externalId = OptionalExternalId(externalEventId, "externalEventId");
        var nowUtc = now.ToUniversalTime();
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var current = ReadOutbox(connection, transaction, organizationId, outboxId);
            if (current is null
                || current.Status != CalendarSyncOutboxStatus.Dispatching
                || !string.Equals(current.LeaseOwner, leaseOwner, StringComparison.Ordinal))
            {
                return null;
            }

            var updated = ValidateOutbox(current with
            {
                Status = CalendarSyncOutboxStatus.Succeeded,
                LeaseOwner = null,
                LeaseExpiresAt = null,
                LastErrorCode = null,
                ExternalEventId = externalId ?? current.ExternalEventId,
                UpdatedAt = nowUtc,
                CompletedAt = nowUtc,
            });
            using (var update = connection.CreateCommand())
            {
                update.Transaction = transaction;
                update.CommandText = """
                    UPDATE platform_sync_outbox
                    SET status = 'succeeded',
                        lease_owner = NULL,
                        lease_expires_at = NULL,
                        last_error_code = NULL,
                        external_event_id = $external,
                        updated_at = $updated,
                        completed_at = $completed
                    WHERE organization_id = $organization
                      AND outbox_id = $outbox
                      AND status = 'dispatching'
                      AND lease_owner = $owner;
                    """;
                Add(update, "$external", updated.ExternalEventId);
                Add(update, "$updated", Timestamp(nowUtc));
                Add(update, "$completed", Timestamp(nowUtc));
                Add(update, "$organization", organizationId);
                Add(update, "$outbox", outboxId);
                Add(update, "$owner", leaseOwner);
                if (update.ExecuteNonQuery() != 1)
                {
                    return null;
                }
            }

            transaction.Commit();
            return updated;
        }
    }

    public CalendarSyncOutboxRecord? FailOutbox(
        string organizationId,
        string outboxId,
        string leaseOwner,
        string? errorCode,
        DateTimeOffset? nextAttemptAt,
        DateTimeOffset now)
    {
        organizationId = RequireOrganization(organizationId);
        outboxId = CalendarValidation.RequireId(outboxId, "outboxId");
        leaseOwner = CalendarValidation.RequireId(leaseOwner, "leaseOwner");
        var code = OptionalErrorCode(errorCode);
        var nowUtc = now.ToUniversalTime();
        var nextUtc = nextAttemptAt?.ToUniversalTime();
        if (nextUtc is not null && nextUtc < nowUtc)
        {
            throw Invalid("nextAttemptAt must not be earlier than now.");
        }

        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var current = ReadOutbox(connection, transaction, organizationId, outboxId);
            if (current is null
                || current.Status != CalendarSyncOutboxStatus.Dispatching
                || !string.Equals(current.LeaseOwner, leaseOwner, StringComparison.Ordinal))
            {
                return null;
            }

            var terminal = nextUtc is null;
            var updated = ValidateOutbox(current with
            {
                Status = terminal
                    ? CalendarSyncOutboxStatus.Failed
                    : CalendarSyncOutboxStatus.Pending,
                LeaseOwner = null,
                LeaseExpiresAt = null,
                NextAttemptAt = nextUtc ?? current.NextAttemptAt,
                LastErrorCode = code,
                UpdatedAt = nowUtc,
                CompletedAt = terminal ? nowUtc : null,
            });
            using (var update = connection.CreateCommand())
            {
                update.Transaction = transaction;
                update.CommandText = """
                    UPDATE platform_sync_outbox
                    SET status = $status,
                        lease_owner = NULL,
                        lease_expires_at = NULL,
                        next_attempt_at = $next_attempt,
                        last_error_code = $last_error,
                        updated_at = $updated,
                        completed_at = $completed
                    WHERE organization_id = $organization
                      AND outbox_id = $outbox
                      AND status = 'dispatching'
                      AND lease_owner = $owner;
                    """;
                Add(update, "$status", Token(updated.Status));
                Add(update, "$next_attempt", Timestamp(updated.NextAttemptAt));
                Add(update, "$last_error", updated.LastErrorCode);
                Add(update, "$updated", Timestamp(nowUtc));
                Add(update, "$completed", updated.CompletedAt is null
                    ? null
                    : Timestamp(updated.CompletedAt.Value));
                Add(update, "$organization", organizationId);
                Add(update, "$outbox", outboxId);
                Add(update, "$owner", leaseOwner);
                if (update.ExecuteNonQuery() != 1)
                {
                    return null;
                }
            }

            transaction.Commit();
            return updated;
        }
    }

    public CalendarSyncOutboxRecord? MarkOutboxUnknown(
        string organizationId,
        string outboxId,
        string leaseOwner,
        string? errorCode,
        DateTimeOffset now)
    {
        organizationId = RequireOrganization(organizationId);
        outboxId = CalendarValidation.RequireId(outboxId, "outboxId");
        leaseOwner = CalendarValidation.RequireId(leaseOwner, "leaseOwner");
        var code = OptionalErrorCode(errorCode);
        var nowUtc = now.ToUniversalTime();
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var current = ReadOutbox(connection, transaction, organizationId, outboxId);
            if (current is null
                || current.Status != CalendarSyncOutboxStatus.Dispatching
                || !string.Equals(current.LeaseOwner, leaseOwner, StringComparison.Ordinal))
            {
                return null;
            }

            var updated = ValidateOutbox(current with
            {
                Status = CalendarSyncOutboxStatus.Unknown,
                LeaseOwner = null,
                LeaseExpiresAt = null,
                LastErrorCode = code,
                UpdatedAt = nowUtc,
                CompletedAt = null,
            });
            using (var update = connection.CreateCommand())
            {
                update.Transaction = transaction;
                update.CommandText = """
                    UPDATE platform_sync_outbox
                    SET status = 'unknown',
                        lease_owner = NULL,
                        lease_expires_at = NULL,
                        last_error_code = $last_error,
                        updated_at = $updated
                    WHERE organization_id = $organization
                      AND outbox_id = $outbox
                      AND status = 'dispatching'
                      AND lease_owner = $owner;
                    """;
                Add(update, "$last_error", updated.LastErrorCode);
                Add(update, "$updated", Timestamp(nowUtc));
                Add(update, "$organization", organizationId);
                Add(update, "$outbox", outboxId);
                Add(update, "$owner", leaseOwner);
                if (update.ExecuteNonQuery() != 1)
                {
                    return null;
                }
            }

            transaction.Commit();
            return updated;
        }
    }

    private static void RequireEventInBindingCalendar(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string organizationId,
        CalendarSyncBindingRecord binding,
        string eventId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT calendar_id FROM platform_events
            WHERE organization_id = $organization AND event_id = $event;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$event", eventId);
        var calendarId = command.ExecuteScalar() as string;
        if (calendarId is null)
        {
            throw new CalendarNotFoundException("Event was not found.");
        }

        if (!string.Equals(calendarId, binding.CalendarId, StringComparison.Ordinal))
        {
            throw Invalid("eventId must belong to the bound calendar.");
        }
    }

    private static CalendarSyncOutboxRecord ValidateOutbox(CalendarSyncOutboxRecord record)
    {
        var outboxId = CalendarValidation.RequireId(record.OutboxId, "outboxId");
        var organizationId = RequireOrganization(record.OrganizationId);
        var connectionId = CalendarValidation.RequireId(record.ConnectionId, "connectionId");
        var bindingId = CalendarValidation.RequireId(record.BindingId, "bindingId");
        var eventId = CalendarValidation.RequireId(record.EventId, "eventId");
        if (record.EventVersion < 1)
        {
            throw Invalid("eventVersion must be at least 1.");
        }

        if (!Enum.IsDefined(record.Operation))
        {
            throw Invalid("operation must be upsert or delete.");
        }

        var idempotencyKey = RequireIdempotencyKey(record.IdempotencyKey);
        if (!Enum.IsDefined(record.Status))
        {
            throw Invalid("outbox status is not supported.");
        }

        if (record.Attempts < 0)
        {
            throw Invalid("attempts must not be negative.");
        }

        string? leaseOwner = null;
        DateTimeOffset? leaseExpires = null;
        if (record.Status == CalendarSyncOutboxStatus.Dispatching)
        {
            if (string.IsNullOrWhiteSpace(record.LeaseOwner) || record.LeaseExpiresAt is null)
            {
                throw Invalid("A dispatching outbox item requires leaseOwner and leaseExpiresAt.");
            }

            leaseOwner = CalendarValidation.RequireId(record.LeaseOwner, "leaseOwner");
            leaseExpires = record.LeaseExpiresAt.Value.ToUniversalTime();
        }
        else if (record.LeaseOwner is not null || record.LeaseExpiresAt is not null)
        {
            throw Invalid("Only a dispatching outbox item may carry a lease.");
        }

        var nextAttempt = record.NextAttemptAt.ToUniversalTime();
        var lastError = OptionalErrorCode(record.LastErrorCode);
        var externalEventId = OptionalExternalId(record.ExternalEventId, "externalEventId");
        var createdAt = record.CreatedAt.ToUniversalTime();
        var updatedAt = record.UpdatedAt.ToUniversalTime();
        if (updatedAt < createdAt)
        {
            throw Invalid("updatedAt must not be earlier than createdAt.");
        }

        DateTimeOffset? completedAt = record.CompletedAt?.ToUniversalTime();
        if (record.Status is CalendarSyncOutboxStatus.Succeeded or CalendarSyncOutboxStatus.Failed)
        {
            if (completedAt is null)
            {
                throw Invalid("A terminal outbox item requires completedAt.");
            }
        }
        else if (completedAt is not null)
        {
            throw Invalid("completedAt is only allowed for succeeded or failed items.");
        }

        return new CalendarSyncOutboxRecord(
            outboxId,
            organizationId,
            connectionId,
            bindingId,
            eventId,
            record.EventVersion,
            record.Operation,
            idempotencyKey,
            record.Status,
            record.Attempts,
            leaseOwner,
            leaseExpires,
            nextAttempt,
            lastError,
            externalEventId,
            createdAt,
            updatedAt,
            completedAt);
    }

    private static void AddOutboxParameters(
        SqliteCommand command,
        CalendarSyncOutboxRecord record)
    {
        Add(command, "$id", record.OutboxId);
        Add(command, "$organization", record.OrganizationId);
        Add(command, "$connection", record.ConnectionId);
        Add(command, "$binding", record.BindingId);
        Add(command, "$event", record.EventId);
        Add(command, "$event_version", record.EventVersion);
        Add(command, "$operation", Token(record.Operation));
        Add(command, "$key", record.IdempotencyKey);
        Add(command, "$status", Token(record.Status));
        Add(command, "$attempts", record.Attempts);
        Add(command, "$lease_owner", record.LeaseOwner);
        Add(command, "$lease_expires", record.LeaseExpiresAt is null
            ? null
            : Timestamp(record.LeaseExpiresAt.Value));
        Add(command, "$next_attempt", Timestamp(record.NextAttemptAt));
        Add(command, "$last_error", record.LastErrorCode);
        Add(command, "$external_event", record.ExternalEventId);
        Add(command, "$created", Timestamp(record.CreatedAt));
        Add(command, "$updated", Timestamp(record.UpdatedAt));
        Add(command, "$completed", record.CompletedAt is null
            ? null
            : Timestamp(record.CompletedAt.Value));
    }

    private static CalendarSyncOutboxRecord? ReadOutbox(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId,
        string outboxId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            SELECT {OutboxColumns}
            FROM platform_sync_outbox
            WHERE organization_id = $organization AND outbox_id = $id;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$id", outboxId);
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadOutbox(reader) : null;
    }

    private static CalendarSyncOutboxRecord ReadOutbox(SqliteDataReader reader) =>
        new(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetString(3),
            reader.GetString(4),
            reader.GetInt32(5),
            ParseToken<CalendarSyncOutboxOperation>(reader.GetString(6), "operation"),
            reader.GetString(7),
            ParseToken<CalendarSyncOutboxStatus>(reader.GetString(8), "status"),
            reader.GetInt32(9),
            reader.IsDBNull(10) ? null : reader.GetString(10),
            reader.IsDBNull(11) ? null : ParseTimestamp(reader.GetString(11)),
            ParseTimestamp(reader.GetString(12)),
            reader.IsDBNull(13) ? null : reader.GetString(13),
            reader.IsDBNull(14) ? null : reader.GetString(14),
            ParseTimestamp(reader.GetString(15)),
            ParseTimestamp(reader.GetString(16)),
            reader.IsDBNull(17) ? null : ParseTimestamp(reader.GetString(17)));
}
