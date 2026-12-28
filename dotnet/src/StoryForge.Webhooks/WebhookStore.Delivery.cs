using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace StoryForge.Webhooks;

public sealed partial class WebhookStore
{
    private const string EventColumns =
        "event_id, organization_id, project_id, event_type, schema_version, "
        + "event_key, subject_type, subject_id, payload_json, occurred_at, "
        + "captured_at, expires_at";

    private const string DeliveryColumns =
        "delivery_id, organization_id, subscription_id, event_id, idempotency_key, "
        + "status, attempts, timeout_seconds, lease_owner, lease_expires_at, "
        + "next_attempt_at, last_error_code, last_error, response_status, "
        + "created_at, updated_at, completed_at, expires_at";

    private const string ExceptionColumns =
        "exception_id, organization_id, delivery_id, subscription_id, status, "
        + "reason_code, detail, resolution_note, created_at, resolved_at, updated_at";

    /// <summary>
    /// Captures one event and fans it out to matching active subscriptions in
    /// one transaction. A repeated event key returns the existing event and
    /// its original deliveries without inserting duplicates.
    /// </summary>
    public WebhookEventCaptureResult CaptureEvent(
        WebhookEventRecord record,
        DateTimeOffset now,
        int retentionDays)
    {
        ArgumentNullException.ThrowIfNull(record);
        var organizationId = RequireOrganization(record.OrganizationId);
        var projectId = OptionalProjectId(record.ProjectId);
        var eventId = WebhookValidation.RequireSafeId(record.EventId, "eventId");
        if (!WebhookEventCatalogue.Contains(record.EventType))
        {
            throw new WebhookValidationException(
                $"eventType '{record.EventType}' is not in the approved catalogue.");
        }

        var schemaVersion = WebhookValidation.ValidateSchemaVersion(record.SchemaVersion);
        var eventKey = RequireEventKey(record.EventKey);
        var subjectType = WebhookValidation.RequireSafeId(record.SubjectType, "subjectType");
        var subjectId = WebhookValidation.RequireSafeId(record.SubjectId, "subjectId");
        var payloadJson = ValidateEventPayload(record.PayloadJson);
        var occurredAt = record.OccurredAt.ToUniversalTime();
        var capturedAt = now.ToUniversalTime();
        var expiresAt = WebhookRetention.ExpiryFrom(capturedAt, retentionDays);

        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var existing = ReadEventByKey(connection, transaction, eventKey);
            if (existing is not null)
            {
                var existingDeliveries = ReadDeliveriesForEvent(
                    connection, transaction, existing.OrganizationId, existing.EventId);
                transaction.Commit();
                return new WebhookEventCaptureResult(
                    existing, existingDeliveries, CreatedEvent: false);
            }

            var captured = record with
            {
                EventId = eventId,
                OrganizationId = organizationId,
                ProjectId = projectId,
                SchemaVersion = schemaVersion,
                EventKey = eventKey,
                SubjectType = subjectType,
                SubjectId = subjectId,
                PayloadJson = payloadJson,
                OccurredAt = occurredAt,
                CapturedAt = capturedAt,
                ExpiresAt = expiresAt,
            };
            using (var insert = connection.CreateCommand())
            {
                insert.Transaction = transaction;
                insert.CommandText = """
                    INSERT INTO webhook_events (
                        event_id, organization_id, project_id, event_type,
                        schema_version, event_key, subject_type, subject_id,
                        payload_json, occurred_at, captured_at, expires_at)
                    VALUES (
                        $event, $organization, $project, $type,
                        $schema, $key, $subjectType, $subjectId,
                        $payload, $occurred, $captured, $expires);
                    """;
                AddEventParameters(insert, captured);
                insert.ExecuteNonQuery();
            }

            var subscriptions = new List<WebhookSubscriptionRecord>();
            using (var query = connection.CreateCommand())
            {
                query.Transaction = transaction;
                query.CommandText = $"""
                    SELECT {SubscriptionColumns}
                    FROM webhook_subscriptions
                    WHERE organization_id = $organization AND status = 'active'
                    ORDER BY subscription_id;
                    """;
                Add(query, "$organization", organizationId);
                using var reader = query.ExecuteReader();
                while (reader.Read())
                {
                    subscriptions.Add(MapSubscription(reader));
                }
            }

            var deliveries = new List<WebhookDeliveryRecord>();
            foreach (var subscription in subscriptions)
            {
                if (subscription.SchemaVersion != schemaVersion
                    || !subscription.EventTypes.Contains(captured.EventType, StringComparer.Ordinal))
                {
                    continue;
                }

                if (subscription.ProjectId is not null
                    && !string.Equals(
                        subscription.ProjectId, captured.ProjectId, StringComparison.Ordinal))
                {
                    continue;
                }

                var delivery = NewPendingDelivery(subscription, captured, capturedAt, expiresAt);
                using var insert = connection.CreateCommand();
                insert.Transaction = transaction;
                insert.CommandText = """
                    INSERT INTO webhook_deliveries (
                        delivery_id, organization_id, subscription_id, event_id,
                        idempotency_key, status, attempts, timeout_seconds,
                        lease_owner, lease_expires_at, next_attempt_at,
                        last_error_code, last_error, response_status,
                        created_at, updated_at, completed_at, expires_at)
                    VALUES (
                        $delivery, $organization, $subscription, $event,
                        $idempotency, $status, $attempts, $timeout,
                        NULL, NULL, $nextAttempt,
                        NULL, NULL, NULL,
                        $createdAt, $updatedAt, NULL, $expiresAt);
                    """;
                AddDeliveryParameters(insert, delivery);
                insert.ExecuteNonQuery();
                deliveries.Add(delivery);
            }

            transaction.Commit();
            return new WebhookEventCaptureResult(captured, deliveries, CreatedEvent: true);
        }
    }

    public WebhookEventRecord? GetEvent(string organizationId, string eventId)
    {
        organizationId = RequireOrganization(organizationId);
        eventId = RequireId(eventId, "eventId");
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText =
                $"SELECT {EventColumns} FROM webhook_events "
                + "WHERE organization_id = $organization AND event_id = $event;";
            Add(command, "$organization", organizationId);
            Add(command, "$event", eventId);
            using var reader = command.ExecuteReader();
            return reader.Read() ? MapEvent(reader) : null;
        }
    }

    public WebhookDeliveryRecord? GetDelivery(string organizationId, string deliveryId)
    {
        organizationId = RequireOrganization(organizationId);
        deliveryId = RequireId(deliveryId, "deliveryId");
        lock (_gate)
        {
            using var connection = Open();
            return ReadDelivery(connection, transaction: null, organizationId, deliveryId);
        }
    }

    public WebhookDeliveryPageRecord ListDeliveries(
        string organizationId,
        WebhookDeliveryFilter? filter = null)
    {
        organizationId = RequireOrganization(organizationId);
        filter ??= new WebhookDeliveryFilter();
        var subscriptionId = string.IsNullOrWhiteSpace(filter.SubscriptionId)
            ? null
            : RequireId(filter.SubscriptionId, "subscriptionId");
        var status = string.IsNullOrWhiteSpace(filter.Status)
            ? null
            : filter.Status.Trim().ToLowerInvariant();
        if (status is not null && !WebhookDeliveryStatuses.IsValid(status))
        {
            throw new WebhookValidationException(
                "status must be pending, dispatching, succeeded, failed or unknown.");
        }

        var createdAfter = filter.CreatedAfter?.ToUniversalTime();
        var createdBefore = filter.CreatedBefore?.ToUniversalTime();
        if (createdAfter is not null && createdBefore is not null && createdAfter > createdBefore)
        {
            throw new WebhookValidationException(
                "createdAfter must not be later than createdBefore.");
        }

        if (filter.Limit < 1 || filter.Limit > WebhookLimits.MaxListLimit)
        {
            throw new WebhookValidationException(
                $"limit must be 1-{WebhookLimits.MaxListLimit}.");
        }

        DateTimeOffset? cursorCreatedAt = null;
        string? cursorDeliveryId = null;
        if (!string.IsNullOrWhiteSpace(filter.Cursor))
        {
            if (!WebhookDeliveryCursor.TryDecode(
                    filter.Cursor, out var decodedAt, out var decodedId))
            {
                throw new WebhookValidationException("cursor is invalid.");
            }

            cursorCreatedAt = decodedAt;
            cursorDeliveryId = decodedId;
        }

        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"""
                SELECT {DeliveryColumns}
                FROM webhook_deliveries
                WHERE organization_id = $organization
                  AND ($subscription IS NULL OR subscription_id = $subscription)
                  AND ($status IS NULL OR status = $status)
                  AND ($after IS NULL OR created_at >= $after)
                  AND ($before IS NULL OR created_at <= $before)
                  AND ($cursorAt IS NULL
                       OR created_at < $cursorAt
                       OR (created_at = $cursorAt AND delivery_id < $cursorDelivery))
                ORDER BY created_at DESC, delivery_id DESC
                LIMIT $limit;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$subscription", subscriptionId);
            Add(command, "$status", status);
            Add(command, "$after", createdAfter is null ? null : Timestamp(createdAfter.Value));
            Add(command, "$before", createdBefore is null ? null : Timestamp(createdBefore.Value));
            Add(command, "$cursorAt", cursorCreatedAt is null ? null : Timestamp(cursorCreatedAt.Value));
            Add(command, "$cursorDelivery", cursorDeliveryId);
            Add(command, "$limit", filter.Limit + 1);
            using var reader = command.ExecuteReader();
            var items = new List<WebhookDeliveryRecord>();
            while (reader.Read())
            {
                items.Add(MapDelivery(reader));
            }

            if (items.Count <= filter.Limit)
            {
                return new WebhookDeliveryPageRecord(items, null);
            }

            var page = items.GetRange(0, filter.Limit);
            return new WebhookDeliveryPageRecord(
                page,
                WebhookDeliveryCursor.Encode(page[^1].CreatedAt, page[^1].DeliveryId));
        }
    }

    public WebhookDeliveryExceptionRecord? GetDeliveryException(
        string organizationId,
        string exceptionId)
    {
        organizationId = RequireOrganization(organizationId);
        exceptionId = RequireId(exceptionId, "exceptionId");
        lock (_gate)
        {
            using var connection = Open();
            return ReadException(connection, transaction: null, organizationId, exceptionId);
        }
    }

    public WebhookDeliveryExceptionRecord? GetDeliveryExceptionByDelivery(
        string organizationId,
        string deliveryId)
    {
        organizationId = RequireOrganization(organizationId);
        deliveryId = RequireId(deliveryId, "deliveryId");
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"""
                SELECT {ExceptionColumns}
                FROM webhook_delivery_exceptions
                WHERE organization_id = $organization AND delivery_id = $delivery;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$delivery", deliveryId);
            using var reader = command.ExecuteReader();
            return reader.Read() ? MapException(reader) : null;
        }
    }

    private static WebhookDeliveryRecord NewPendingDelivery(
        WebhookSubscriptionRecord subscription,
        WebhookEventRecord captured,
        DateTimeOffset now,
        DateTimeOffset expiresAt) =>
        new(
            WebhookIds.NewDeliveryId(),
            captured.OrganizationId,
            subscription.SubscriptionId,
            captured.EventId,
            WebhookIds.DeliveryIdempotencyKey(subscription.SubscriptionId, captured.EventId),
            WebhookDeliveryStatuses.Pending,
            0,
            WebhookLimits.DefaultDeliveryTimeoutSeconds,
            null,
            null,
            now,
            null,
            null,
            null,
            now,
            now,
            null,
            expiresAt);

    private static WebhookEventRecord? ReadEventByKey(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string eventKey)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"SELECT {EventColumns} FROM webhook_events WHERE event_key = $key;";
        Add(command, "$key", eventKey);
        using var reader = command.ExecuteReader();
        return reader.Read() ? MapEvent(reader) : null;
    }

    private static IReadOnlyList<WebhookDeliveryRecord> ReadDeliveriesForEvent(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string organizationId,
        string eventId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            SELECT {DeliveryColumns}
            FROM webhook_deliveries
            WHERE organization_id = $organization AND event_id = $event
            ORDER BY created_at, delivery_id;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$event", eventId);
        using var reader = command.ExecuteReader();
        var rows = new List<WebhookDeliveryRecord>();
        while (reader.Read())
        {
            rows.Add(MapDelivery(reader));
        }

        return rows;
    }

    private static WebhookDeliveryRecord? ReadDelivery(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId,
        string deliveryId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            SELECT {DeliveryColumns}
            FROM webhook_deliveries
            WHERE organization_id = $organization AND delivery_id = $delivery;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$delivery", deliveryId);
        using var reader = command.ExecuteReader();
        return reader.Read() ? MapDelivery(reader) : null;
    }

    private static WebhookDeliveryExceptionRecord? ReadException(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId,
        string exceptionId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            SELECT {ExceptionColumns}
            FROM webhook_delivery_exceptions
            WHERE organization_id = $organization AND exception_id = $exception;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$exception", exceptionId);
        using var reader = command.ExecuteReader();
        return reader.Read() ? MapException(reader) : null;
    }

    private static WebhookEventRecord MapEvent(SqliteDataReader reader) =>
        new(
            reader.GetString(0),
            reader.GetString(1),
            reader.IsDBNull(2) ? null : reader.GetString(2),
            reader.GetString(3),
            reader.GetInt32(4),
            reader.GetString(5),
            reader.GetString(6),
            reader.GetString(7),
            reader.GetString(8),
            ParseTimestamp(reader.GetString(9)),
            ParseTimestamp(reader.GetString(10)),
            ParseTimestamp(reader.GetString(11)));

    private static WebhookDeliveryRecord MapDelivery(SqliteDataReader reader) =>
        new(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetString(3),
            reader.GetString(4),
            reader.GetString(5),
            reader.GetInt32(6),
            reader.GetInt32(7),
            reader.IsDBNull(8) ? null : reader.GetString(8),
            reader.IsDBNull(9) ? null : ParseTimestamp(reader.GetString(9)),
            ParseTimestamp(reader.GetString(10)),
            reader.IsDBNull(11) ? null : reader.GetString(11),
            reader.IsDBNull(12) ? null : reader.GetString(12),
            reader.IsDBNull(13) ? null : reader.GetInt32(13),
            ParseTimestamp(reader.GetString(14)),
            ParseTimestamp(reader.GetString(15)),
            reader.IsDBNull(16) ? null : ParseTimestamp(reader.GetString(16)),
            ParseTimestamp(reader.GetString(17)));

    private static WebhookDeliveryExceptionRecord MapException(SqliteDataReader reader) =>
        new(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetString(3),
            reader.GetString(4),
            reader.GetString(5),
            reader.GetString(6),
            reader.IsDBNull(7) ? null : reader.GetString(7),
            ParseTimestamp(reader.GetString(8)),
            reader.IsDBNull(9) ? null : ParseTimestamp(reader.GetString(9)),
            ParseTimestamp(reader.GetString(10)));

    private static void AddEventParameters(SqliteCommand command, WebhookEventRecord record)
    {
        Add(command, "$event", record.EventId);
        Add(command, "$organization", record.OrganizationId);
        Add(command, "$project", record.ProjectId);
        Add(command, "$type", record.EventType);
        Add(command, "$schema", record.SchemaVersion);
        Add(command, "$key", record.EventKey);
        Add(command, "$subjectType", record.SubjectType);
        Add(command, "$subjectId", record.SubjectId);
        Add(command, "$payload", record.PayloadJson);
        Add(command, "$occurred", Timestamp(record.OccurredAt));
        Add(command, "$captured", Timestamp(record.CapturedAt));
        Add(command, "$expires", Timestamp(record.ExpiresAt));
    }

    private static void AddDeliveryParameters(SqliteCommand command, WebhookDeliveryRecord record)
    {
        Add(command, "$delivery", record.DeliveryId);
        Add(command, "$organization", record.OrganizationId);
        Add(command, "$subscription", record.SubscriptionId);
        Add(command, "$event", record.EventId);
        Add(command, "$idempotency", record.IdempotencyKey);
        Add(command, "$status", record.Status);
        Add(command, "$attempts", record.Attempts);
        Add(command, "$timeout", record.TimeoutSeconds);
        Add(command, "$leaseOwner", record.LeaseOwner);
        Add(
            command,
            "$leaseExpires",
            record.LeaseExpiresAt is null ? null : Timestamp(record.LeaseExpiresAt.Value));
        Add(command, "$nextAttempt", Timestamp(record.NextAttemptAt));
        Add(command, "$lastErrorCode", record.LastErrorCode);
        Add(command, "$lastError", record.LastError);
        Add(command, "$responseStatus", record.ResponseStatus);
        Add(command, "$createdAt", Timestamp(record.CreatedAt));
        Add(command, "$updatedAt", Timestamp(record.UpdatedAt));
        Add(
            command,
            "$completedAt",
            record.CompletedAt is null ? null : Timestamp(record.CompletedAt.Value));
        Add(command, "$expiresAt", Timestamp(record.ExpiresAt));
    }

    private static void AddExceptionParameters(
        SqliteCommand command,
        WebhookDeliveryExceptionRecord record)
    {
        Add(command, "$exception", record.ExceptionId);
        Add(command, "$organization", record.OrganizationId);
        Add(command, "$delivery", record.DeliveryId);
        Add(command, "$subscription", record.SubscriptionId);
        Add(command, "$status", record.Status);
        Add(command, "$reason", record.ReasonCode);
        Add(command, "$detail", record.Detail);
        Add(command, "$note", record.ResolutionNote);
        Add(command, "$created", Timestamp(record.CreatedAt));
        Add(
            command,
            "$resolved",
            record.ResolvedAt is null ? null : Timestamp(record.ResolvedAt.Value));
        Add(command, "$updated", Timestamp(record.UpdatedAt));
    }

    private static string RequireEventKey(string? value)
    {
        var text = value?.Trim() ?? string.Empty;
        if (text.Length == 0
            || text.Length > WebhookLimits.MaxEventKeyLength
            || text.Any(char.IsControl))
        {
            throw new WebhookValidationException(
                $"eventKey must be 1-{WebhookLimits.MaxEventKeyLength} printable characters.");
        }

        return text;
    }

    private static string ValidateEventPayload(string? payloadJson)
    {
        if (string.IsNullOrWhiteSpace(payloadJson))
        {
            throw new WebhookValidationException("payloadJson is required.");
        }

        if (Encoding.UTF8.GetByteCount(payloadJson) > WebhookLimits.MaxEnvelopeBytes)
        {
            throw new WebhookValidationException(
                $"payloadJson must be at most {WebhookLimits.MaxEnvelopeBytes} UTF-8 bytes.");
        }

        try
        {
            using var document = JsonDocument.Parse(payloadJson);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                throw new WebhookValidationException("payloadJson must be a JSON object.");
            }
        }
        catch (JsonException)
        {
            throw new WebhookValidationException("payloadJson must be valid JSON.");
        }

        return payloadJson;
    }

    private static void ValidateAttempts(int attempts)
    {
        if (attempts < 0)
        {
            throw new WebhookValidationException("attempts must not be negative.");
        }
    }

    private static void ValidateResponseStatus(int responseStatus)
    {
        if (responseStatus < 100 || responseStatus > 599)
        {
            throw new WebhookValidationException("responseStatus must be 100-599.");
        }
    }

    private static void ValidateError(string? errorCode, string? errorText, int? responseStatus)
    {
        if (string.IsNullOrWhiteSpace(errorCode)
            || !WebhookSecretReferences.IsSafeId(errorCode)
            || errorCode.Length > 64)
        {
            throw new WebhookValidationException(
                "errorCode must be a bounded safe identifier.");
        }

        if (errorText is not null)
        {
            if (errorText.Length > WebhookLimits.MaxSafeErrorLength
                || errorText.Any(char.IsControl))
            {
                throw new WebhookValidationException(
                    $"errorText must be at most {WebhookLimits.MaxSafeErrorLength} printable characters.");
            }
        }

        if (responseStatus is not null)
        {
            ValidateResponseStatus(responseStatus.Value);
        }
    }

    private static string ValidateNote(string? note)
    {
        var text = note?.Trim() ?? string.Empty;
        if (text.Length == 0
            || text.Length > WebhookLimits.MaxExceptionNoteLength
            || text.Any(char.IsControl))
        {
            throw new WebhookValidationException(
                $"note must be 1-{WebhookLimits.MaxExceptionNoteLength} printable characters.");
        }

        return text;
    }

    private static string RequireCursorSource(string? value)
    {
        var text = value?.Trim() ?? string.Empty;
        if (text.Length == 0 || text.Length > 64 || !WebhookSecretReferences.IsSafeId(text))
        {
            throw new WebhookValidationException("source must be a bounded safe identifier.");
        }

        return text;
    }

    private static int DeleteBounded(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string sql,
        Action<SqliteCommand> bind,
        int batchSize)
    {
        var removed = 0;
        for (var round = 0; round < 100; round++)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = sql;
            bind(command);
            var affected = command.ExecuteNonQuery();
            removed += affected;
            if (affected < batchSize)
            {
                break;
            }
        }

        return removed;
    }
}
