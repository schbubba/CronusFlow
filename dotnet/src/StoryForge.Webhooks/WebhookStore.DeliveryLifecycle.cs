using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace StoryForge.Webhooks;

public sealed partial class WebhookStore
{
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
}
