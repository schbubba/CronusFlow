using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace StoryForge.Webhooks;

public sealed partial class WebhookStore
{
    public IReadOnlyList<WebhookInboundTriggerRecord> ClaimDueInboundTriggers(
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
            var candidates = new List<WebhookInboundTriggerRecord>();
            using (var query = connection.CreateCommand())
            {
                query.Transaction = transaction;
                query.CommandText = $"""
                    SELECT {TriggerColumns}
                    FROM webhook_inbound_triggers
                    WHERE (status = 'pending' AND next_attempt_at <= $now)
                       OR (status = 'dispatching'
                           AND lease_expires_at IS NOT NULL
                           AND lease_expires_at <= $now)
                    ORDER BY next_attempt_at, created_at, trigger_id
                    LIMIT $limit;
                    """;
                Add(query, "$now", Timestamp(nowUtc));
                Add(query, "$limit", limit);
                using var reader = query.ExecuteReader();
                while (reader.Read())
                {
                    candidates.Add(MapInboundTrigger(reader));
                }
            }

            var claimed = new List<WebhookInboundTriggerRecord>();
            foreach (var candidate in candidates)
            {
                using var update = connection.CreateCommand();
                update.Transaction = transaction;
                update.CommandText = """
                    UPDATE webhook_inbound_triggers
                    SET status = 'dispatching',
                        lease_owner = $owner,
                        lease_expires_at = $lease,
                        updated_at = $now
                    WHERE trigger_id = $trigger
                      AND organization_id = $organization
                      AND ((status = 'pending' AND next_attempt_at <= $now)
                        OR (status = 'dispatching'
                            AND lease_expires_at IS NOT NULL
                            AND lease_expires_at <= $now));
                    """;
                Add(update, "$owner", leaseOwner);
                Add(update, "$lease", Timestamp(leaseUtc));
                Add(update, "$now", Timestamp(nowUtc));
                Add(update, "$trigger", candidate.TriggerId);
                Add(update, "$organization", candidate.OrganizationId);
                if (update.ExecuteNonQuery() == 1)
                {
                    claimed.Add(candidate with
                    {
                        Status = WebhookInboundTriggerStatuses.Dispatching,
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

    public bool CompleteInboundTriggerSuccess(
        string organizationId,
        string triggerId,
        string leaseOwner,
        int attempts,
        string runId,
        DateTimeOffset now,
        int retentionDays = WebhookRetention.DefaultDays)
    {
        organizationId = RequireOrganization(organizationId);
        triggerId = RequireId(triggerId, "triggerId");
        leaseOwner = RequireId(leaseOwner, "leaseOwner");
        runId = RequireId(runId, "runId");
        ValidateAttempts(attempts);
        var nowUtc = now.ToUniversalTime();
        var expiresUtc = WebhookRetention.ExpiryFrom(nowUtc, retentionDays);
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            using (var command = connection.CreateCommand())
            {
                command.Transaction = transaction;
                command.CommandText = """
                    UPDATE webhook_inbound_triggers
                    SET status = 'succeeded',
                        attempts = $attempts,
                        lease_owner = NULL,
                        lease_expires_at = NULL,
                        last_error_code = NULL,
                        last_error = NULL,
                        run_id = $run,
                        updated_at = $now,
                        completed_at = $now,
                        expires_at = CASE
                            WHEN expires_at < $expires THEN $expires
                            ELSE expires_at
                        END
                    WHERE organization_id = $organization
                      AND trigger_id = $trigger
                      AND status = 'dispatching'
                      AND lease_owner = $owner;
                    """;
                Add(command, "$attempts", attempts);
                Add(command, "$run", runId);
                Add(command, "$now", Timestamp(nowUtc));
                Add(command, "$expires", Timestamp(expiresUtc));
                Add(command, "$organization", organizationId);
                Add(command, "$trigger", triggerId);
                Add(command, "$owner", leaseOwner);
                if (command.ExecuteNonQuery() != 1)
                {
                    transaction.Rollback();
                    return false;
                }
            }

            ExtendAcceptedReceiptExpiry(
                connection, transaction, organizationId, triggerId, expiresUtc);
            transaction.Commit();
            return true;
        }
    }

    public bool ScheduleInboundTriggerRetry(
        string organizationId,
        string triggerId,
        string leaseOwner,
        int attempts,
        string errorCode,
        string? errorText,
        DateTimeOffset nextAttemptAt,
        DateTimeOffset now)
    {
        organizationId = RequireOrganization(organizationId);
        triggerId = RequireId(triggerId, "triggerId");
        leaseOwner = RequireId(leaseOwner, "leaseOwner");
        ValidateAttempts(attempts);
        ValidateError(errorCode, errorText, responseStatus: null);
        var nextUtc = nextAttemptAt.ToUniversalTime();
        var nowUtc = now.ToUniversalTime();
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE webhook_inbound_triggers
                SET status = 'pending',
                    attempts = $attempts,
                    lease_owner = NULL,
                    lease_expires_at = NULL,
                    next_attempt_at = $next,
                    last_error_code = $code,
                    last_error = $error,
                    updated_at = $now
                WHERE organization_id = $organization
                  AND trigger_id = $trigger
                  AND status = 'dispatching'
                  AND lease_owner = $owner;
                """;
            Add(command, "$attempts", attempts);
            Add(command, "$next", Timestamp(nextUtc));
            Add(command, "$code", errorCode);
            Add(command, "$error", errorText);
            Add(command, "$now", Timestamp(nowUtc));
            Add(command, "$organization", organizationId);
            Add(command, "$trigger", triggerId);
            Add(command, "$owner", leaseOwner);
            return command.ExecuteNonQuery() == 1;
        }
    }

    public bool FailInboundTrigger(
        string organizationId,
        string triggerId,
        string leaseOwner,
        int attempts,
        string errorCode,
        string? errorText,
        DateTimeOffset now,
        int retentionDays = WebhookRetention.DefaultDays)
    {
        organizationId = RequireOrganization(organizationId);
        triggerId = RequireId(triggerId, "triggerId");
        leaseOwner = RequireId(leaseOwner, "leaseOwner");
        ValidateAttempts(attempts);
        ValidateError(errorCode, errorText, responseStatus: null);
        var nowUtc = now.ToUniversalTime();
        var expiresUtc = WebhookRetention.ExpiryFrom(nowUtc, retentionDays);
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            using (var command = connection.CreateCommand())
            {
                command.Transaction = transaction;
                command.CommandText = """
                    UPDATE webhook_inbound_triggers
                    SET status = 'failed',
                        attempts = $attempts,
                        lease_owner = NULL,
                        lease_expires_at = NULL,
                        last_error_code = $code,
                        last_error = $error,
                        updated_at = $now,
                        completed_at = $now,
                        expires_at = CASE
                            WHEN expires_at < $expires THEN $expires
                            ELSE expires_at
                        END
                    WHERE organization_id = $organization
                      AND trigger_id = $trigger
                      AND status = 'dispatching'
                      AND lease_owner = $owner;
                    """;
                Add(command, "$attempts", attempts);
                Add(command, "$code", errorCode);
                Add(command, "$error", errorText);
                Add(command, "$now", Timestamp(nowUtc));
                Add(command, "$expires", Timestamp(expiresUtc));
                Add(command, "$organization", organizationId);
                Add(command, "$trigger", triggerId);
                Add(command, "$owner", leaseOwner);
                if (command.ExecuteNonQuery() != 1)
                {
                    transaction.Rollback();
                    return false;
                }
            }

            ExtendAcceptedReceiptExpiry(
                connection, transaction, organizationId, triggerId, expiresUtc);
            transaction.Commit();
            return true;
        }
    }

    public bool ReleaseInboundTriggerClaim(
        string organizationId,
        string triggerId,
        string leaseOwner,
        string errorCode,
        string? errorText,
        DateTimeOffset now,
        DateTimeOffset nextAttemptAt)
    {
        organizationId = RequireOrganization(organizationId);
        triggerId = RequireId(triggerId, "triggerId");
        leaseOwner = RequireId(leaseOwner, "leaseOwner");
        ValidateError(errorCode, errorText, responseStatus: null);
        var nowUtc = now.ToUniversalTime();
        var nextUtc = nextAttemptAt.ToUniversalTime();
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE webhook_inbound_triggers
                SET status = 'pending',
                    lease_owner = NULL,
                    lease_expires_at = NULL,
                    next_attempt_at = $next,
                    last_error_code = $code,
                    last_error = $error,
                    updated_at = $now
                WHERE organization_id = $organization
                  AND trigger_id = $trigger
                  AND status = 'dispatching'
                  AND lease_owner = $owner;
                """;
            Add(command, "$now", Timestamp(nowUtc));
            Add(command, "$next", Timestamp(nextUtc));
            Add(command, "$code", errorCode);
            Add(command, "$error", errorText);
            Add(command, "$organization", organizationId);
            Add(command, "$trigger", triggerId);
            Add(command, "$owner", leaseOwner);
            return command.ExecuteNonQuery() == 1;
        }
    }

    public bool ReleaseSuccessfulInboundTriggerForAuditFailure(
        string organizationId,
        string triggerId,
        int completedAttempts,
        int restoredAttempts,
        string runId,
        DateTimeOffset now,
        DateTimeOffset nextAttemptAt)
    {
        organizationId = RequireOrganization(organizationId);
        triggerId = RequireId(triggerId, "triggerId");
        runId = RequireId(runId, "runId");
        ValidateAttempts(completedAttempts);
        ValidateAttempts(restoredAttempts);
        var nowUtc = now.ToUniversalTime();
        var nextUtc = nextAttemptAt.ToUniversalTime();
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE webhook_inbound_triggers
                SET status = 'pending',
                    attempts = $restored,
                    lease_owner = NULL,
                    lease_expires_at = NULL,
                    next_attempt_at = $next,
                    last_error_code = 'audit.unavailable',
                    last_error = $error,
                    run_id = NULL,
                    updated_at = $now,
                    completed_at = NULL
                WHERE organization_id = $organization
                  AND trigger_id = $trigger
                  AND status = 'succeeded'
                  AND attempts = $completed
                  AND run_id = $run;
                """;
            Add(command, "$restored", restoredAttempts);
            Add(command, "$next", Timestamp(nextUtc));
            Add(command, "$error", "The audit store is not available; success was not recorded.");
            Add(command, "$now", Timestamp(nowUtc));
            Add(command, "$organization", organizationId);
            Add(command, "$trigger", triggerId);
            Add(command, "$completed", completedAttempts);
            Add(command, "$run", runId);
            return command.ExecuteNonQuery() == 1;
        }
    }

    public bool RevertInboundTriggerRetryForAuditFailure(
        string organizationId,
        string triggerId,
        int completedAttempts,
        int restoredAttempts,
        string errorCode,
        DateTimeOffset scheduledNextAttemptAt,
        DateTimeOffset now,
        DateTimeOffset nextAttemptAt)
    {
        organizationId = RequireOrganization(organizationId);
        triggerId = RequireId(triggerId, "triggerId");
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
                UPDATE webhook_inbound_triggers
                SET attempts = $restored,
                    next_attempt_at = $next,
                    last_error_code = 'audit.unavailable',
                    last_error = $error,
                    updated_at = $now
                WHERE organization_id = $organization
                  AND trigger_id = $trigger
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
            Add(command, "$trigger", triggerId);
            Add(command, "$completed", completedAttempts);
            Add(command, "$code", errorCode);
            Add(command, "$scheduled", Timestamp(scheduledUtc));
            return command.ExecuteNonQuery() == 1;
        }
    }

    public bool RevertFailedInboundTriggerForAuditFailure(
        string organizationId,
        string triggerId,
        int completedAttempts,
        int restoredAttempts,
        string errorCode,
        DateTimeOffset now,
        DateTimeOffset nextAttemptAt)
    {
        organizationId = RequireOrganization(organizationId);
        triggerId = RequireId(triggerId, "triggerId");
        ValidateAttempts(completedAttempts);
        ValidateAttempts(restoredAttempts);
        ValidateError(errorCode, null, responseStatus: null);
        var nowUtc = now.ToUniversalTime();
        var nextUtc = nextAttemptAt.ToUniversalTime();
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE webhook_inbound_triggers
                SET status = 'pending',
                    attempts = $restored,
                    lease_owner = NULL,
                    lease_expires_at = NULL,
                    next_attempt_at = $next,
                    last_error_code = 'audit.unavailable',
                    last_error = $error,
                    updated_at = $now,
                    completed_at = NULL
                WHERE organization_id = $organization
                  AND trigger_id = $trigger
                  AND status = 'failed'
                  AND attempts = $completed
                  AND last_error_code = $code;
                """;
            Add(command, "$restored", restoredAttempts);
            Add(command, "$next", Timestamp(nextUtc));
            Add(command, "$error", "The audit store is not available; failure was not recorded.");
            Add(command, "$now", Timestamp(nowUtc));
            Add(command, "$organization", organizationId);
            Add(command, "$trigger", triggerId);
            Add(command, "$completed", completedAttempts);
            Add(command, "$code", errorCode);
            return command.ExecuteNonQuery() == 1;
        }
    }
}
