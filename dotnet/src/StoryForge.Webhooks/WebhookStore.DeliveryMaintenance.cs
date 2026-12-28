using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace StoryForge.Webhooks;

public sealed partial class WebhookStore
{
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
}
