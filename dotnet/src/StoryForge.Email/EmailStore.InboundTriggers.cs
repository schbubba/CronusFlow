namespace StoryForge.Email;

public sealed partial class EmailStore
{
    public EmailTriggerJobRecord? GetInboundTrigger(string organizationId, string triggerId)
    {
        organizationId = RequireOrganization(organizationId);
        triggerId = RequireId(triggerId, "triggerId");
        lock (_gate)
        {
            using var connection = Open();
            return ReadTrigger(connection, null, organizationId, triggerId);
        }
    }

    public IReadOnlyList<EmailTriggerJobRecord> ListInboundTriggers(
        string organizationId,
        string? bindingId = null,
        string? status = null,
        int limit = 50)
    {
        organizationId = RequireOrganization(organizationId);
        if (status is not null && !EmailTriggerStatuses.IsValid(status))
        {
            throw new EmailValidationException("trigger status is not valid.");
        }

        limit = Math.Clamp(limit, 1, 100);
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"""
                SELECT {TriggerColumns}
                FROM email_trigger_jobs
                WHERE organization_id = $organization
                  AND ($binding IS NULL OR binding_id = $binding)
                  AND ($status IS NULL OR status = $status)
                ORDER BY created_at DESC, trigger_id DESC
                LIMIT $limit;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$binding", string.IsNullOrWhiteSpace(bindingId) ? null : bindingId);
            Add(command, "$status", status);
            Add(command, "$limit", limit);
            using var reader = command.ExecuteReader();
            var rows = new List<EmailTriggerJobRecord>();
            while (reader.Read())
            {
                rows.Add(MapTrigger(reader));
            }

            return rows;
        }
    }

    public IReadOnlyList<EmailTriggerJobRecord> ListDueInboundTriggers(
        DateTimeOffset now,
        int limit = 20)
    {
        limit = Math.Clamp(limit, 1, 100);
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"""
                SELECT {TriggerColumns}
                FROM email_trigger_jobs
                WHERE status = 'pending'
                  AND next_attempt_at <= $now
                  AND (lease_expires_at IS NULL OR lease_expires_at <= $now)
                ORDER BY next_attempt_at, trigger_id
                LIMIT $limit;
                """;
            Add(command, "$now", Timestamp(now));
            Add(command, "$limit", limit);
            using var reader = command.ExecuteReader();
            var rows = new List<EmailTriggerJobRecord>();
            while (reader.Read())
            {
                rows.Add(MapTrigger(reader));
            }

            return rows;
        }
    }

    public int ReapExpiredInboundTriggerLeases(DateTimeOffset now)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE email_trigger_jobs
                SET status = CASE WHEN attempts < max_attempts THEN 'pending' ELSE 'failed' END,
                    lease_owner = NULL,
                    lease_expires_at = NULL,
                    next_attempt_at = $now,
                    last_error_code = 'trigger.unavailable',
                    last_error = 'The trigger lease expired.',
                    updated_at = $now,
                    completed_at = CASE WHEN attempts < max_attempts THEN NULL ELSE $now END
                WHERE status = 'dispatching'
                  AND lease_expires_at IS NOT NULL
                  AND lease_expires_at <= $now;
                """;
            Add(command, "$now", Timestamp(now));
            return command.ExecuteNonQuery();
        }
    }

    public EmailTriggerJobRecord? TryLeaseInboundTrigger(
        string organizationId,
        string triggerId,
        string leaseOwner,
        DateTimeOffset now,
        int leaseSeconds = EmailInboundLimits.TriggerLeaseSeconds)
    {
        organizationId = RequireOrganization(organizationId);
        triggerId = RequireId(triggerId, "triggerId");
        leaseOwner = RequireId(leaseOwner, "leaseOwner");
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var current = ReadTrigger(connection, transaction, organizationId, triggerId);
            if (current is null || current.Status != EmailTriggerStatuses.Pending
                || current.NextAttemptAt > now
                || (current.LeaseExpiresAt is not null && current.LeaseExpiresAt > now)
                || current.Attempts >= current.MaxAttempts)
            {
                transaction.Rollback();
                return null;
            }

            using var update = connection.CreateCommand();
            update.Transaction = transaction;
            update.CommandText = """
                UPDATE email_trigger_jobs
                SET status = 'dispatching',
                    lease_owner = $owner,
                    lease_expires_at = $lease,
                    attempts = attempts + 1,
                    updated_at = $now
                WHERE organization_id = $organization AND trigger_id = $trigger
                  AND status = 'pending';
                """;
            Add(update, "$owner", leaseOwner);
            Add(update, "$lease", Timestamp(now.AddSeconds(leaseSeconds)));
            Add(update, "$now", Timestamp(now));
            Add(update, "$organization", organizationId);
            Add(update, "$trigger", triggerId);
            if (update.ExecuteNonQuery() != 1)
            {
                transaction.Rollback();
                return null;
            }

            transaction.Commit();
            return ReadTrigger(connection, null, organizationId, triggerId);
        }
    }

    public bool CompleteInboundTriggerSuccess(
        string organizationId,
        string triggerId,
        string leaseOwner,
        string runId,
        DateTimeOffset now)
    {
        organizationId = RequireOrganization(organizationId);
        triggerId = RequireId(triggerId, "triggerId");
        leaseOwner = RequireId(leaseOwner, "leaseOwner");
        runId = RequireId(runId, "runId");
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE email_trigger_jobs
                SET status = 'succeeded',
                    run_id = $run,
                    lease_owner = NULL,
                    lease_expires_at = NULL,
                    last_error_code = NULL,
                    last_error = NULL,
                    updated_at = $now,
                    completed_at = $now
                WHERE organization_id = $organization AND trigger_id = $trigger
                  AND status = 'dispatching' AND lease_owner = $owner;
                """;
            Add(command, "$run", runId);
            Add(command, "$now", Timestamp(now));
            Add(command, "$organization", organizationId);
            Add(command, "$trigger", triggerId);
            Add(command, "$owner", leaseOwner);
            return command.ExecuteNonQuery() == 1;
        }
    }

    public EmailTriggerJobRecord RecordInboundTriggerFailure(
        string organizationId,
        string triggerId,
        string leaseOwner,
        string errorCode,
        string error,
        bool retryable,
        DateTimeOffset now)
    {
        organizationId = RequireOrganization(organizationId);
        triggerId = RequireId(triggerId, "triggerId");
        leaseOwner = RequireId(leaseOwner, "leaseOwner");
        errorCode = RequireErrorCode(errorCode);
        error = BoundError(error);
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var current = ReadTrigger(connection, transaction, organizationId, triggerId)
                ?? throw new EmailNotFoundException("The email trigger was not found.");
            if (current.Status != EmailTriggerStatuses.Dispatching
                || current.LeaseOwner != leaseOwner)
            {
                transaction.Rollback();
                return current;
            }

            var canRetry = retryable && current.Attempts < current.MaxAttempts;
            using var update = connection.CreateCommand();
            update.Transaction = transaction;
            update.CommandText = """
                UPDATE email_trigger_jobs
                SET status = $status,
                    lease_owner = NULL,
                    lease_expires_at = NULL,
                    next_attempt_at = $next,
                    last_error_code = $code,
                    last_error = $error,
                    updated_at = $now,
                    completed_at = $completed
                WHERE organization_id = $organization AND trigger_id = $trigger;
                """;
            Add(update, "$status", canRetry ? EmailTriggerStatuses.Pending : EmailTriggerStatuses.Failed);
            Add(update, "$next", Timestamp(canRetry ? now.Add(BackoffFor(current.Attempts)) : now));
            Add(update, "$code", errorCode);
            Add(update, "$error", error);
            Add(update, "$now", Timestamp(now));
            Add(update, "$completed", canRetry ? null : Timestamp(now));
            Add(update, "$organization", organizationId);
            Add(update, "$trigger", triggerId);
            update.ExecuteNonQuery();
            var result = ReadTrigger(connection, transaction, organizationId, triggerId)!;
            transaction.Commit();
            return result;
        }
    }

    public EmailTriggerJobRecord RetryFailedInboundTrigger(
        string organizationId,
        string triggerId,
        DateTimeOffset now)
    {
        organizationId = RequireOrganization(organizationId);
        triggerId = RequireId(triggerId, "triggerId");
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var current = ReadTrigger(connection, transaction, organizationId, triggerId)
                ?? throw new EmailNotFoundException("The email trigger was not found.");
            if (current.Status != EmailTriggerStatuses.Failed)
            {
                throw new EmailStateException(
                    "email.trigger.not_failed",
                    "Only a failed inbound trigger can be retried.");
            }

            using var update = connection.CreateCommand();
            update.Transaction = transaction;
            update.CommandText = """
                UPDATE email_trigger_jobs
                SET status = 'pending',
                    attempts = 0,
                    lease_owner = NULL,
                    lease_expires_at = NULL,
                    next_attempt_at = $now,
                    last_error_code = NULL,
                    last_error = NULL,
                    updated_at = $now,
                    completed_at = NULL
                WHERE organization_id = $organization AND trigger_id = $trigger;
                """;
            Add(update, "$now", Timestamp(now));
            Add(update, "$organization", organizationId);
            Add(update, "$trigger", triggerId);
            update.ExecuteNonQuery();
            var result = ReadTrigger(connection, transaction, organizationId, triggerId)!;
            transaction.Commit();
            return result;
        }
    }

    public int CountRecentInboundTriggers(string organizationId, string bindingId, DateTimeOffset since)
    {
        organizationId = RequireOrganization(organizationId);
        bindingId = RequireId(bindingId, "bindingId");
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT COUNT(*) FROM email_trigger_jobs
                WHERE organization_id = $organization AND binding_id = $binding
                  AND created_at >= $since;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$binding", bindingId);
            Add(command, "$since", Timestamp(since));
            return Convert.ToInt32(command.ExecuteScalar());
        }
    }

    public int FailPendingInboundTriggersForBinding(
        string organizationId,
        string bindingId,
        string reasonCode,
        string detail,
        DateTimeOffset now)
    {
        organizationId = RequireOrganization(organizationId);
        bindingId = RequireId(bindingId, "bindingId");
        reasonCode = RequireErrorCode(reasonCode);
        detail = BoundError(detail);
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE email_trigger_jobs
                SET status = 'failed',
                    lease_owner = NULL,
                    lease_expires_at = NULL,
                    last_error_code = $code,
                    last_error = $error,
                    updated_at = $now,
                    completed_at = $now
                WHERE organization_id = $organization AND binding_id = $binding
                  AND status IN ('pending', 'dispatching');
                """;
            Add(command, "$code", reasonCode);
            Add(command, "$error", detail);
            Add(command, "$now", Timestamp(now));
            Add(command, "$organization", organizationId);
            Add(command, "$binding", bindingId);
            return command.ExecuteNonQuery();
        }
    }
}
