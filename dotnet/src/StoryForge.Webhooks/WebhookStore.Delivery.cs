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

    public IReadOnlyList<WebhookDeliveryRecord> ClaimDueDeliveries(
        string leaseOwner,
        DateTimeOffset leaseExpiresAt,
        DateTimeOffset now,
        int limit = 20)
    {
        leaseOwner = RequireId(leaseOwner, "leaseOwner");
        var nowUtc = now.ToUniversalTime();
        var leaseUtc = leaseExpiresAt.ToUniversalTime();
        if (leaseUtc <= nowUtc)
        {
            throw new WebhookValidationException("leaseExpiresAt must be later than now.");
        }

        if (limit < 1 || limit > 100)
        {
            throw new WebhookValidationException("limit must be 1-100.");
        }

        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var candidates = new List<WebhookDeliveryRecord>();
            using (var query = connection.CreateCommand())
            {
                query.Transaction = transaction;
                query.CommandText = $"""
                    SELECT {DeliveryColumns}
                    FROM webhook_deliveries
                    WHERE (status = 'pending' AND next_attempt_at <= $now)
                       OR (status = 'dispatching'
                           AND lease_expires_at IS NOT NULL
                           AND lease_expires_at <= $now)
                    ORDER BY next_attempt_at, created_at, delivery_id
                    LIMIT $limit;
                    """;
                Add(query, "$now", Timestamp(nowUtc));
                Add(query, "$limit", limit);
                using var reader = query.ExecuteReader();
                while (reader.Read())
                {
                    candidates.Add(MapDelivery(reader));
                }
            }

            var claimed = new List<WebhookDeliveryRecord>();
            foreach (var candidate in candidates)
            {
                using var update = connection.CreateCommand();
                update.Transaction = transaction;
                update.CommandText = """
                    UPDATE webhook_deliveries
                    SET status = 'dispatching',
                        lease_owner = $owner,
                        lease_expires_at = $lease,
                        updated_at = $now
                    WHERE delivery_id = $delivery
                      AND organization_id = $organization
                      AND ((status = 'pending' AND next_attempt_at <= $now)
                        OR (status = 'dispatching'
                            AND lease_expires_at IS NOT NULL
                            AND lease_expires_at <= $now));
                    """;
                Add(update, "$owner", leaseOwner);
                Add(update, "$lease", Timestamp(leaseUtc));
                Add(update, "$now", Timestamp(nowUtc));
                Add(update, "$delivery", candidate.DeliveryId);
                Add(update, "$organization", candidate.OrganizationId);
                if (update.ExecuteNonQuery() == 1)
                {
                    claimed.Add(candidate with
                    {
                        Status = WebhookDeliveryStatuses.Dispatching,
                        LeaseOwner = leaseOwner,
                        LeaseExpiresAt = leaseUtc,
                        UpdatedAt = nowUtc,
                    });
                }
            }

            transaction.Commit();
            return claimed;
        }
    }

    public bool CompleteDeliverySuccess(
        string organizationId,
        string deliveryId,
        string leaseOwner,
        int attempts,
        int responseStatus,
        DateTimeOffset now,
        int retentionDays = WebhookRetention.DefaultDays)
    {
        organizationId = RequireOrganization(organizationId);
        deliveryId = RequireId(deliveryId, "deliveryId");
        leaseOwner = RequireId(leaseOwner, "leaseOwner");
        ValidateAttempts(attempts);
        ValidateResponseStatus(responseStatus);
        var nowUtc = now.ToUniversalTime();
        var expiresUtc = WebhookRetention.ExpiryFrom(nowUtc, retentionDays);
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE webhook_deliveries
                SET status = 'succeeded',
                    attempts = $attempts,
                    lease_owner = NULL,
                    lease_expires_at = NULL,
                    last_error_code = NULL,
                    last_error = NULL,
                    response_status = $status,
                    updated_at = $now,
                    completed_at = $now,
                    expires_at = CASE
                        WHEN expires_at < $expires THEN $expires
                        ELSE expires_at
                    END
                WHERE organization_id = $organization
                  AND delivery_id = $delivery
                  AND status = 'dispatching'
                  AND lease_owner = $owner;
                """;
            Add(command, "$attempts", attempts);
            Add(command, "$status", responseStatus);
            Add(command, "$now", Timestamp(nowUtc));
            Add(command, "$expires", Timestamp(expiresUtc));
            Add(command, "$organization", organizationId);
            Add(command, "$delivery", deliveryId);
            Add(command, "$owner", leaseOwner);
            return command.ExecuteNonQuery() == 1;
        }
    }

    /// <summary>
    /// Returns a just-completed success to pending when mandatory background
    /// audit cannot be recorded, so history never shows an unaudited success.
    /// </summary>
    public bool ReleaseSuccessfulDeliveryForAuditFailure(
        string organizationId,
        string deliveryId,
        int completedAttempts,
        int restoredAttempts,
        int responseStatus,
        DateTimeOffset now,
        DateTimeOffset nextAttemptAt)
    {
        organizationId = RequireOrganization(organizationId);
        deliveryId = RequireId(deliveryId, "deliveryId");
        ValidateAttempts(completedAttempts);
        ValidateAttempts(restoredAttempts);
        ValidateResponseStatus(responseStatus);
        var nowUtc = now.ToUniversalTime();
        var nextUtc = nextAttemptAt.ToUniversalTime();
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE webhook_deliveries
                SET status = 'pending',
                    attempts = $restored,
                    lease_owner = NULL,
                    lease_expires_at = NULL,
                    next_attempt_at = $next,
                    last_error_code = 'audit.unavailable',
                    last_error = $error,
                    response_status = NULL,
                    updated_at = $now,
                    completed_at = NULL
                WHERE organization_id = $organization
                  AND delivery_id = $delivery
                  AND status = 'succeeded'
                  AND attempts = $completed
                  AND response_status = $status;
                """;
            Add(command, "$restored", restoredAttempts);
            Add(command, "$next", Timestamp(nextUtc));
            Add(command, "$error", "The audit store is not available; success was not recorded.");
            Add(command, "$now", Timestamp(nowUtc));
            Add(command, "$organization", organizationId);
            Add(command, "$delivery", deliveryId);
            Add(command, "$completed", completedAttempts);
            Add(command, "$status", responseStatus);
            return command.ExecuteNonQuery() == 1;
        }
    }

    public bool RevertDeliveryRetryForAuditFailure(
        string organizationId,
        string deliveryId,
        int completedAttempts,
        int restoredAttempts,
        string errorCode,
        DateTimeOffset scheduledNextAttemptAt,
        DateTimeOffset now,
        DateTimeOffset nextAttemptAt)
    {
        organizationId = RequireOrganization(organizationId);
        deliveryId = RequireId(deliveryId, "deliveryId");
        ValidateAttempts(completedAttempts);
        ValidateAttempts(restoredAttempts);
        ValidateError(errorCode, null, responseStatus: null);
        var scheduledUtc = scheduledNextAttemptAt.ToUniversalTime();
        var nowUtc = now.ToUniversalTime();
        var nextUtc = nextAttemptAt.ToUniversalTime();
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE webhook_deliveries
                SET attempts = $restored,
                    next_attempt_at = $next,
                    last_error_code = 'audit.unavailable',
                    last_error = $error,
                    updated_at = $now
                WHERE organization_id = $organization
                  AND delivery_id = $delivery
                  AND status = 'pending'
                  AND attempts = $completed
                  AND last_error_code = $code
                  AND next_attempt_at = $scheduled;
                """;
            Add(command, "$restored", restoredAttempts);
            Add(command, "$next", Timestamp(nextUtc));
            Add(command, "$error", "The audit store is not available; the attempt was not recorded.");
            Add(command, "$now", Timestamp(nowUtc));
            Add(command, "$organization", organizationId);
            Add(command, "$delivery", deliveryId);
            Add(command, "$completed", completedAttempts);
            Add(command, "$code", errorCode);
            Add(command, "$scheduled", Timestamp(scheduledUtc));
            return command.ExecuteNonQuery() == 1;
        }
    }

    public bool RevertFailedDeliveryForAuditFailure(
        string organizationId,
        string deliveryId,
        int completedAttempts,
        int restoredAttempts,
        string errorCode,
        int? responseStatus,
        DateTimeOffset now,
        DateTimeOffset nextAttemptAt)
    {
        organizationId = RequireOrganization(organizationId);
        deliveryId = RequireId(deliveryId, "deliveryId");
        ValidateAttempts(completedAttempts);
        ValidateAttempts(restoredAttempts);
        ValidateError(errorCode, null, responseStatus);
        var nowUtc = now.ToUniversalTime();
        var nextUtc = nextAttemptAt.ToUniversalTime();
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE webhook_deliveries
                SET status = 'pending',
                    attempts = $restored,
                    next_attempt_at = $next,
                    last_error_code = 'audit.unavailable',
                    last_error = $error,
                    updated_at = $now,
                    completed_at = NULL
                WHERE organization_id = $organization
                  AND delivery_id = $delivery
                  AND status = 'failed'
                  AND attempts = $completed
                  AND last_error_code = $code
                  AND response_status IS $status;
                """;
            Add(command, "$restored", restoredAttempts);
            Add(command, "$next", Timestamp(nextUtc));
            Add(command, "$error", "The audit store is not available; the failure was not recorded.");
            Add(command, "$now", Timestamp(nowUtc));
            Add(command, "$organization", organizationId);
            Add(command, "$delivery", deliveryId);
            Add(command, "$completed", completedAttempts);
            Add(command, "$code", errorCode);
            Add(command, "$status", responseStatus);
            return command.ExecuteNonQuery() == 1;
        }
    }

    public bool ScheduleDeliveryRetry(
        string organizationId,
        string deliveryId,
        string leaseOwner,
        int attempts,
        string errorCode,
        string? errorText,
        int? responseStatus,
        DateTimeOffset nextAttemptAt,
        DateTimeOffset now)
    {
        organizationId = RequireOrganization(organizationId);
        deliveryId = RequireId(deliveryId, "deliveryId");
        leaseOwner = RequireId(leaseOwner, "leaseOwner");
        ValidateAttempts(attempts);
        ValidateError(errorCode, errorText, responseStatus);
        var nextUtc = nextAttemptAt.ToUniversalTime();
        var nowUtc = now.ToUniversalTime();
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE webhook_deliveries
                SET status = 'pending',
                    attempts = $attempts,
                    lease_owner = NULL,
                    lease_expires_at = NULL,
                    next_attempt_at = $next,
                    last_error_code = $code,
                    last_error = $error,
                    response_status = $status,
                    updated_at = $now,
                    completed_at = NULL
                WHERE organization_id = $organization
                  AND delivery_id = $delivery
                  AND status = 'dispatching'
                  AND lease_owner = $owner;
                """;
            Add(command, "$attempts", attempts);
            Add(command, "$next", Timestamp(nextUtc));
            Add(command, "$code", errorCode);
            Add(command, "$error", errorText);
            Add(command, "$status", responseStatus);
            Add(command, "$now", Timestamp(nowUtc));
            Add(command, "$organization", organizationId);
            Add(command, "$delivery", deliveryId);
            Add(command, "$owner", leaseOwner);
            return command.ExecuteNonQuery() == 1;
        }
    }

    public bool FailDelivery(
        string organizationId,
        string deliveryId,
        string leaseOwner,
        int attempts,
        string errorCode,
        string? errorText,
        int? responseStatus,
        DateTimeOffset now,
        int retentionDays = WebhookRetention.DefaultDays)
    {
        organizationId = RequireOrganization(organizationId);
        deliveryId = RequireId(deliveryId, "deliveryId");
        leaseOwner = RequireId(leaseOwner, "leaseOwner");
        ValidateAttempts(attempts);
        ValidateError(errorCode, errorText, responseStatus);
        var nowUtc = now.ToUniversalTime();
        var expiresUtc = WebhookRetention.ExpiryFrom(nowUtc, retentionDays);
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE webhook_deliveries
                SET status = 'failed',
                    attempts = $attempts,
                    lease_owner = NULL,
                    lease_expires_at = NULL,
                    last_error_code = $code,
                    last_error = $error,
                    response_status = $status,
                    updated_at = $now,
                    completed_at = $now,
                    expires_at = CASE
                        WHEN expires_at < $expires THEN $expires
                        ELSE expires_at
                    END
                WHERE organization_id = $organization
                  AND delivery_id = $delivery
                  AND status = 'dispatching'
                  AND lease_owner = $owner;
                """;
            Add(command, "$attempts", attempts);
            Add(command, "$code", errorCode);
            Add(command, "$error", errorText);
            Add(command, "$status", responseStatus);
            Add(command, "$now", Timestamp(nowUtc));
            Add(command, "$expires", Timestamp(expiresUtc));
            Add(command, "$organization", organizationId);
            Add(command, "$delivery", deliveryId);
            Add(command, "$owner", leaseOwner);
            return command.ExecuteNonQuery() == 1;
        }
    }

    public bool ReleaseDeliveryClaim(
        string organizationId,
        string deliveryId,
        string leaseOwner,
        string errorCode,
        string? errorText,
        DateTimeOffset now,
        DateTimeOffset nextAttemptAt)
    {
        organizationId = RequireOrganization(organizationId);
        deliveryId = RequireId(deliveryId, "deliveryId");
        leaseOwner = RequireId(leaseOwner, "leaseOwner");
        ValidateError(errorCode, errorText, responseStatus: null);
        var nowUtc = now.ToUniversalTime();
        var nextUtc = nextAttemptAt.ToUniversalTime();
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE webhook_deliveries
                SET status = 'pending',
                    lease_owner = NULL,
                    lease_expires_at = NULL,
                    next_attempt_at = $next,
                    last_error_code = $code,
                    last_error = $error,
                    updated_at = $now
                WHERE organization_id = $organization
                  AND delivery_id = $delivery
                  AND status = 'dispatching'
                  AND lease_owner = $owner;
                """;
            Add(command, "$now", Timestamp(nowUtc));
            Add(command, "$next", Timestamp(nextUtc));
            Add(command, "$code", errorCode);
            Add(command, "$error", errorText);
            Add(command, "$organization", organizationId);
            Add(command, "$delivery", deliveryId);
            Add(command, "$owner", leaseOwner);
            return command.ExecuteNonQuery() == 1;
        }
    }

    public WebhookDeliveryUnknownResult? MarkDeliveryUnknown(
        string organizationId,
        string deliveryId,
        string leaseOwner,
        int attempts,
        string reasonCode,
        string? detail,
        int? responseStatus,
        DateTimeOffset now)
    {
        organizationId = RequireOrganization(organizationId);
        deliveryId = RequireId(deliveryId, "deliveryId");
        leaseOwner = RequireId(leaseOwner, "leaseOwner");
        ValidateAttempts(attempts);
        ValidateError(reasonCode, detail, responseStatus);
        var nowUtc = now.ToUniversalTime();
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var current = ReadDelivery(connection, transaction, organizationId, deliveryId);
            if (current is null
                || current.Status != WebhookDeliveryStatuses.Dispatching
                || !string.Equals(current.LeaseOwner, leaseOwner, StringComparison.Ordinal))
            {
                transaction.Commit();
                return null;
            }

            using (var update = connection.CreateCommand())
            {
                update.Transaction = transaction;
                update.CommandText = """
                    UPDATE webhook_deliveries
                    SET status = 'unknown',
                        attempts = $attempts,
                        lease_owner = NULL,
                        lease_expires_at = NULL,
                        last_error_code = $code,
                        last_error = $detail,
                        response_status = $status,
                        updated_at = $now,
                        completed_at = $now
                    WHERE organization_id = $organization
                      AND delivery_id = $delivery
                      AND status = 'dispatching'
                      AND lease_owner = $owner;
                    """;
                Add(update, "$attempts", attempts);
                Add(update, "$code", reasonCode);
                Add(update, "$detail", detail);
                Add(update, "$status", responseStatus);
                Add(update, "$now", Timestamp(nowUtc));
                Add(update, "$organization", organizationId);
                Add(update, "$delivery", deliveryId);
                Add(update, "$owner", leaseOwner);
                if (update.ExecuteNonQuery() != 1)
                {
                    transaction.Commit();
                    return null;
                }
            }

            var exception = new WebhookDeliveryExceptionRecord(
                WebhookIds.NewExceptionId(),
                organizationId,
                deliveryId,
                current.SubscriptionId,
                WebhookDeliveryExceptionStatuses.Open,
                reasonCode,
                detail ?? "The delivery outcome is unknown.",
                null,
                nowUtc,
                null,
                nowUtc);
            using (var insert = connection.CreateCommand())
            {
                insert.Transaction = transaction;
                insert.CommandText = """
                    INSERT INTO webhook_delivery_exceptions (
                        exception_id, organization_id, delivery_id, subscription_id,
                        status, reason_code, detail, resolution_note,
                        created_at, resolved_at, updated_at)
                    VALUES (
                        $exception, $organization, $delivery, $subscription,
                        $status, $reason, $detail, NULL,
                        $created, NULL, $updated);
                    """;
                AddExceptionParameters(insert, exception);
                insert.ExecuteNonQuery();
            }

            var updated = ReadDelivery(connection, transaction, organizationId, deliveryId)!;
            transaction.Commit();
            return new WebhookDeliveryUnknownResult(updated, exception);
        }
    }

    public WebhookDeliveryRecord? RetryFailedDelivery(
        string organizationId,
        string deliveryId,
        DateTimeOffset now,
        int retentionDays)
    {
        organizationId = RequireOrganization(organizationId);
        deliveryId = RequireId(deliveryId, "deliveryId");
        var nowUtc = now.ToUniversalTime();
        var expiresAt = WebhookRetention.ExpiryFrom(nowUtc, retentionDays);
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var current = ReadDelivery(connection, transaction, organizationId, deliveryId);
            if (current is null)
            {
                transaction.Commit();
                return null;
            }

            if (current.Status != WebhookDeliveryStatuses.Failed)
            {
                throw new WebhookConflictException(
                    "Only a failed delivery can be retried.");
            }

            using (var update = connection.CreateCommand())
            {
                update.Transaction = transaction;
                update.CommandText = """
                    UPDATE webhook_deliveries
                    SET status = 'pending',
                        attempts = 0,
                        lease_owner = NULL,
                        lease_expires_at = NULL,
                        next_attempt_at = $now,
                        last_error_code = NULL,
                        last_error = NULL,
                        response_status = NULL,
                        updated_at = $now,
                        completed_at = NULL,
                        expires_at = $expires
                    WHERE organization_id = $organization AND delivery_id = $delivery;
                    """;
                Add(update, "$now", Timestamp(nowUtc));
                Add(update, "$expires", Timestamp(expiresAt));
                Add(update, "$organization", organizationId);
                Add(update, "$delivery", deliveryId);
                update.ExecuteNonQuery();
            }

            var updated = ReadDelivery(connection, transaction, organizationId, deliveryId)!;
            transaction.Commit();
            return updated;
        }
    }

    public WebhookDeliveryExceptionRecord? ResolveDeliveryException(
        string organizationId,
        string exceptionId,
        string note,
        DateTimeOffset now,
        int retentionDays)
    {
        organizationId = RequireOrganization(organizationId);
        exceptionId = RequireId(exceptionId, "exceptionId");
        var cleanNote = ValidateNote(note);
        var nowUtc = now.ToUniversalTime();
        var expiresAt = WebhookRetention.ExpiryFrom(nowUtc, retentionDays);
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var current = ReadException(connection, transaction, organizationId, exceptionId);
            if (current is null)
            {
                transaction.Commit();
                return null;
            }

            if (current.Status != WebhookDeliveryExceptionStatuses.Open)
            {
                throw new WebhookConflictException(
                    "The delivery exception is already resolved.");
            }

            using (var update = connection.CreateCommand())
            {
                update.Transaction = transaction;
                update.CommandText = """
                    UPDATE webhook_delivery_exceptions
                    SET status = 'resolved',
                        resolution_note = $note,
                        resolved_at = $now,
                        updated_at = $now
                    WHERE organization_id = $organization AND exception_id = $exception;
                    """;
                Add(update, "$note", cleanNote);
                Add(update, "$now", Timestamp(nowUtc));
                Add(update, "$organization", organizationId);
                Add(update, "$exception", exceptionId);
                update.ExecuteNonQuery();
            }

            using (var updateDelivery = connection.CreateCommand())
            {
                updateDelivery.Transaction = transaction;
                updateDelivery.CommandText = """
                    UPDATE webhook_deliveries
                    SET updated_at = $now,
                        expires_at = CASE
                            WHEN expires_at < $expires THEN $expires
                            ELSE expires_at
                        END
                    WHERE organization_id = $organization AND delivery_id = $delivery;
                    """;
                Add(updateDelivery, "$now", Timestamp(nowUtc));
                Add(updateDelivery, "$expires", Timestamp(expiresAt));
                Add(updateDelivery, "$organization", organizationId);
                Add(updateDelivery, "$delivery", current.DeliveryId);
                updateDelivery.ExecuteNonQuery();
            }

            var resolved = ReadException(
                connection, transaction, organizationId, exceptionId)!;
            transaction.Commit();
            return resolved;
        }
    }

    public void RestoreDelivery(WebhookDeliveryRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO webhook_deliveries (
                    delivery_id, organization_id, subscription_id, event_id,
                    idempotency_key, status, attempts, timeout_seconds,
                    lease_owner, lease_expires_at, next_attempt_at,
                    last_error_code, last_error, response_status,
                    created_at, updated_at, completed_at, expires_at)
                VALUES (
                    $delivery, $organization, $subscription, $event,
                    $idempotency, $status, $attempts, $timeout,
                    $leaseOwner, $leaseExpires, $nextAttempt,
                    $lastErrorCode, $lastError, $responseStatus,
                    $createdAt, $updatedAt, $completedAt, $expiresAt)
                ON CONFLICT(delivery_id) DO UPDATE SET
                    organization_id = excluded.organization_id,
                    subscription_id = excluded.subscription_id,
                    event_id = excluded.event_id,
                    idempotency_key = excluded.idempotency_key,
                    status = excluded.status,
                    attempts = excluded.attempts,
                    timeout_seconds = excluded.timeout_seconds,
                    lease_owner = excluded.lease_owner,
                    lease_expires_at = excluded.lease_expires_at,
                    next_attempt_at = excluded.next_attempt_at,
                    last_error_code = excluded.last_error_code,
                    last_error = excluded.last_error,
                    response_status = excluded.response_status,
                    created_at = excluded.created_at,
                    updated_at = excluded.updated_at,
                    completed_at = excluded.completed_at,
                    expires_at = excluded.expires_at;
                """;
            AddDeliveryParameters(command, record);
            command.ExecuteNonQuery();
        }
    }

    public void RestoreDeliveryException(WebhookDeliveryExceptionRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO webhook_delivery_exceptions (
                    exception_id, organization_id, delivery_id, subscription_id,
                    status, reason_code, detail, resolution_note,
                    created_at, resolved_at, updated_at)
                VALUES (
                    $exception, $organization, $delivery, $subscription,
                    $status, $reason, $detail, $note,
                    $created, $resolved, $updated)
                ON CONFLICT(exception_id) DO UPDATE SET
                    organization_id = excluded.organization_id,
                    delivery_id = excluded.delivery_id,
                    subscription_id = excluded.subscription_id,
                    status = excluded.status,
                    reason_code = excluded.reason_code,
                    detail = excluded.detail,
                    resolution_note = excluded.resolution_note,
                    created_at = excluded.created_at,
                    resolved_at = excluded.resolved_at,
                    updated_at = excluded.updated_at;
                """;
            AddExceptionParameters(command, record);
            command.ExecuteNonQuery();
        }
    }

    /// <summary>
    /// Deletes expired terminal delivery/event history in bounded batches.
    /// Active deliveries, open exceptions and events still needed by them stay.
    /// </summary>
    public int PurgeExpired(
        DateTimeOffset now,
        int retentionDays,
        int batchSize = 500)
    {
        var nowUtc = now.ToUniversalTime();
        var cutoff = Timestamp(nowUtc.AddDays(-WebhookRetention.ValidateDays(retentionDays)));
        if (batchSize < 1 || batchSize > 1000)
        {
            throw new WebhookValidationException("batchSize must be 1-1000.");
        }

        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var removed = 0;
            removed += DeleteBounded(
                connection,
                transaction,
                """
                DELETE FROM webhook_deliveries
                WHERE rowid IN (
                    SELECT d.rowid FROM webhook_deliveries d
                    WHERE d.expires_at <= $now
                      AND (d.status IN ('succeeded', 'failed')
                        OR (d.status = 'unknown' AND NOT EXISTS (
                            SELECT 1 FROM webhook_delivery_exceptions x
                            WHERE x.organization_id = d.organization_id
                              AND x.delivery_id = d.delivery_id
                              AND x.status = 'open')))
                    LIMIT $limit);
                """,
                command =>
                {
                    Add(command, "$now", Timestamp(nowUtc));
                    Add(command, "$limit", batchSize);
                },
                batchSize);
            removed += DeleteBounded(
                connection,
                transaction,
                """
                DELETE FROM webhook_delivery_exceptions
                WHERE rowid IN (
                    SELECT x.rowid FROM webhook_delivery_exceptions x
                    WHERE x.status = 'resolved'
                      AND x.resolved_at <= $cutoff
                      AND NOT EXISTS (
                          SELECT 1 FROM webhook_deliveries d
                          WHERE d.organization_id = x.organization_id
                            AND d.delivery_id = x.delivery_id)
                    LIMIT $limit);
                """,
                command =>
                {
                    Add(command, "$cutoff", cutoff);
                    Add(command, "$limit", batchSize);
                },
                batchSize);
            removed += DeleteBounded(
                connection,
                transaction,
                """
                DELETE FROM webhook_events
                WHERE rowid IN (
                    SELECT e.rowid FROM webhook_events e
                    WHERE e.expires_at <= $now
                      AND NOT EXISTS (
                          SELECT 1 FROM webhook_deliveries d
                          WHERE d.event_id = e.event_id)
                    LIMIT $limit);
                """,
                command =>
                {
                    Add(command, "$now", Timestamp(nowUtc));
                    Add(command, "$limit", batchSize);
                },
                batchSize);
            removed += DeleteBounded(
                connection,
                transaction,
                """
                DELETE FROM webhook_subscriptions
                WHERE rowid IN (
                    SELECT s.rowid FROM webhook_subscriptions s
                    WHERE s.status = 'deleted'
                      AND NOT EXISTS (
                          SELECT 1 FROM webhook_deliveries d
                          WHERE d.organization_id = s.organization_id
                            AND d.subscription_id = s.subscription_id)
                      AND NOT EXISTS (
                          SELECT 1 FROM webhook_delivery_exceptions x
                          WHERE x.organization_id = s.organization_id
                            AND x.subscription_id = s.subscription_id)
                    LIMIT $limit);
                """,
                command => Add(command, "$limit", batchSize),
                batchSize);
            removed += DeleteBounded(
                connection,
                transaction,
                """
                DELETE FROM webhook_inbound_triggers
                WHERE rowid IN (
                    SELECT t.rowid FROM webhook_inbound_triggers t
                    WHERE t.expires_at <= $now
                      AND t.status IN ('succeeded', 'failed')
                    LIMIT $limit);
                """,
                command =>
                {
                    Add(command, "$now", Timestamp(nowUtc));
                    Add(command, "$limit", batchSize);
                },
                batchSize);
            removed += DeleteBounded(
                connection,
                transaction,
                """
                DELETE FROM webhook_inbound_receipts
                WHERE rowid IN (
                    SELECT r.rowid FROM webhook_inbound_receipts r
                    WHERE r.expires_at <= $now
                      AND NOT EXISTS (
                          SELECT 1 FROM webhook_inbound_triggers t
                          WHERE t.organization_id = r.organization_id
                            AND (t.receipt_id = r.receipt_id
                                OR t.trigger_id = r.trigger_id))
                    LIMIT $limit);
                """,
                command =>
                {
                    Add(command, "$now", Timestamp(nowUtc));
                    Add(command, "$limit", batchSize);
                },
                batchSize);
            removed += DeleteBounded(
                connection,
                transaction,
                """
                DELETE FROM webhook_inbound_endpoints
                WHERE rowid IN (
                    SELECT e.rowid FROM webhook_inbound_endpoints e
                    WHERE e.status = 'deleted'
                      AND NOT EXISTS (
                          SELECT 1 FROM webhook_inbound_receipts r
                          WHERE r.organization_id = e.organization_id
                            AND r.endpoint_id = e.endpoint_id)
                      AND NOT EXISTS (
                          SELECT 1 FROM webhook_inbound_triggers t
                          WHERE t.organization_id = e.organization_id
                            AND t.endpoint_id = e.endpoint_id)
                    LIMIT $limit);
                """,
                command => Add(command, "$limit", batchSize),
                batchSize);
            transaction.Commit();
            return removed;
        }
    }

    public long GetEventCursor(string organizationId, string source)
    {
        organizationId = RequireOrganization(organizationId);
        source = RequireCursorSource(source);
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT last_sequence FROM webhook_event_cursors
                WHERE organization_id = $organization AND source = $source;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$source", source);
            return command.ExecuteScalar() is long sequence ? sequence : 0;
        }
    }

    public void SaveEventCursor(
        string organizationId,
        string source,
        long lastSequence,
        DateTimeOffset now)
    {
        organizationId = RequireOrganization(organizationId);
        source = RequireCursorSource(source);
        if (lastSequence < 0)
        {
            throw new WebhookValidationException("lastSequence must not be negative.");
        }

        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO webhook_event_cursors (
                    organization_id, source, last_sequence, updated_at)
                VALUES ($organization, $source, $sequence, $updatedAt)
                ON CONFLICT(organization_id, source) DO UPDATE SET
                    last_sequence = excluded.last_sequence,
                    updated_at = excluded.updated_at;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$source", source);
            Add(command, "$sequence", lastSequence);
            Add(command, "$updatedAt", Timestamp(now.ToUniversalTime()));
            command.ExecuteNonQuery();
            transaction.Commit();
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
