using Microsoft.Data.Sqlite;

namespace StoryForge.Email;

public sealed partial class EmailStore
{
    public EmailSendRecord? GetSend(string organizationId, string sendId)
    {
        organizationId = RequireOrganization(organizationId);
        sendId = RequireId(sendId, "sendId");
        lock (_gate)
        {
            using var connection = Open();
            return ReadSend(connection, null, organizationId, sendId);
        }
    }

    public EmailSendRecord? GetSendForDraft(
        string organizationId,
        string draftId,
        string? status = null)
    {
        organizationId = RequireOrganization(organizationId);
        draftId = RequireId(draftId, "draftId");
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"""
                SELECT {SendColumns}
                FROM email_send_outbox
                WHERE organization_id = $organization AND draft_id = $draft
                  AND ($status IS NULL OR status = $status)
                ORDER BY created_at DESC, send_id
                LIMIT 1;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$draft", draftId);
            Add(command, "$status", status);
            using var reader = command.ExecuteReader();
            return reader.Read() ? MapSend(reader) : null;
        }
    }

    public IReadOnlyList<EmailSendRecord> ListSends(
        string organizationId,
        string? projectId = null,
        string? status = null,
        int limit = 50)
    {
        organizationId = RequireOrganization(organizationId);
        if (status is not null && !EmailSendStatuses.IsValid(status))
        {
            throw new EmailValidationException("send status is not valid.");
        }

        limit = Math.Clamp(limit, 1, 100);
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"""
                SELECT {SendColumns}
                FROM email_send_outbox s
                WHERE s.organization_id = $organization
                  AND ($status IS NULL OR s.status = $status)
                  AND ($project IS NULL OR EXISTS (
                      SELECT 1 FROM email_drafts d
                      WHERE d.organization_id = s.organization_id
                        AND d.draft_id = s.draft_id
                        AND d.project_id = $project))
                ORDER BY s.created_at DESC, s.send_id
                LIMIT $limit;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$project", string.IsNullOrWhiteSpace(projectId) ? null : projectId);
            Add(command, "$status", status);
            Add(command, "$limit", limit);
            using var reader = command.ExecuteReader();
            var rows = new List<EmailSendRecord>();
            while (reader.Read())
            {
                rows.Add(MapSend(reader));
            }

            return rows;
        }
    }

    public IReadOnlyList<EmailSendRecord> ListDueSends(DateTimeOffset now, int limit = 20)
    {
        limit = Math.Clamp(limit, 1, 100);
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"""
                SELECT {SendColumns}
                FROM email_send_outbox
                WHERE status = 'pending'
                  AND next_attempt_at <= $now
                  AND (lease_expires_at IS NULL OR lease_expires_at <= $now)
                ORDER BY next_attempt_at, send_id
                LIMIT $limit;
                """;
            Add(command, "$now", Timestamp(now));
            Add(command, "$limit", limit);
            using var reader = command.ExecuteReader();
            var rows = new List<EmailSendRecord>();
            while (reader.Read())
            {
                rows.Add(MapSend(reader));
            }

            return rows;
        }
    }

    public EmailSendRecord? TryLeaseSend(
        string organizationId,
        string sendId,
        string leaseOwner,
        DateTimeOffset now,
        int leaseSeconds = EmailWorkflowLimits.SendLeaseSeconds)
    {
        organizationId = RequireOrganization(organizationId);
        sendId = RequireId(sendId, "sendId");
        leaseOwner = RequireId(leaseOwner, "leaseOwner");
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var current = ReadSend(connection, transaction, organizationId, sendId);
            if (current is null || current.Status != EmailSendStatuses.Pending)
            {
                transaction.Rollback();
                return null;
            }

            if (current.NextAttemptAt > now
                || (current.LeaseExpiresAt is not null && current.LeaseExpiresAt > now))
            {
                transaction.Rollback();
                return null;
            }

            if (current.Attempts >= current.MaxAttempts)
            {
                transaction.Rollback();
                return null;
            }

            using var update = connection.CreateCommand();
            update.Transaction = transaction;
            update.CommandText = """
                UPDATE email_send_outbox
                SET status = 'dispatching',
                    lease_owner = $owner,
                    lease_expires_at = $lease,
                    attempts = attempts + 1,
                    updated_at = $updated
                WHERE organization_id = $organization AND send_id = $send
                  AND status = 'pending';
                """;
            Add(update, "$owner", leaseOwner);
            Add(update, "$lease", Timestamp(now.AddSeconds(leaseSeconds)));
            Add(update, "$updated", Timestamp(now));
            Add(update, "$organization", organizationId);
            Add(update, "$send", sendId);
            if (update.ExecuteNonQuery() != 1)
            {
                transaction.Rollback();
                return null;
            }

            transaction.Commit();
            return ReadSend(connection, null, organizationId, sendId);
        }
    }

    public EmailSendRecord MarkHandoffStarted(
        string organizationId,
        string sendId,
        string leaseOwner,
        DateTimeOffset now)
    {
        organizationId = RequireOrganization(organizationId);
        sendId = RequireId(sendId, "sendId");
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var current = ReadSend(connection, transaction, organizationId, sendId)
                ?? throw new EmailNotFoundException("The email send was not found.");
            if (current.Status != EmailSendStatuses.Dispatching
                || current.LeaseOwner != leaseOwner
                || current.HandoffPhase != EmailHandoffPhases.None)
            {
                throw new EmailStateException(
                    "email.send.handoff_not_allowed",
                    "Only a leased pre-handoff send can start handoff.");
            }

            using var update = connection.CreateCommand();
            update.Transaction = transaction;
            update.CommandText = """
                UPDATE email_send_outbox
                SET handoff_phase = 'handoff_started',
                    handoff_started_at = $now,
                    updated_at = $now
                WHERE organization_id = $organization AND send_id = $send
                  AND status = 'dispatching' AND lease_owner = $owner;
                """;
            Add(update, "$now", Timestamp(now));
            Add(update, "$organization", organizationId);
            Add(update, "$send", sendId);
            Add(update, "$owner", leaseOwner);
            update.ExecuteNonQuery();
            transaction.Commit();
            return ReadSend(connection, null, organizationId, sendId)!;
        }
    }

    public EmailSendRecord CompleteSendAccepted(
        string organizationId,
        string sendId,
        string leaseOwner,
        DateTimeOffset now,
        string? providerMessageId,
        string? providerThreadId,
        string? rfcMessageId)
    {
        organizationId = RequireOrganization(organizationId);
        sendId = RequireId(sendId, "sendId");
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var current = ReadSend(connection, transaction, organizationId, sendId)
                ?? throw new EmailNotFoundException("The email send was not found.");
            if (current.Status is EmailSendStatuses.Succeeded or EmailSendStatuses.Unknown
                or EmailSendStatuses.Cancelled)
            {
                transaction.Rollback();
                return current;
            }

            using (var update = connection.CreateCommand())
            {
                update.Transaction = transaction;
                update.CommandText = """
                    UPDATE email_send_outbox
                    SET status = 'succeeded',
                        handoff_phase = 'provider_accepted',
                        lease_owner = NULL,
                        lease_expires_at = NULL,
                        last_error_code = NULL,
                        last_error = NULL,
                        provider_message_id = $providerId,
                        provider_thread_id = $threadId,
                        rfc_message_id = $rfcId,
                        accepted_at = $now,
                        updated_at = $now,
                        completed_at = $now
                    WHERE organization_id = $organization AND send_id = $send;
                    """;
                Add(update, "$providerId", BoundOptional(providerMessageId, 256));
                Add(update, "$threadId", BoundOptional(providerThreadId, 256));
                Add(update, "$rfcId", BoundOptional(rfcMessageId, 512));
                Add(update, "$now", Timestamp(now));
                Add(update, "$organization", organizationId);
                Add(update, "$send", sendId);
                update.ExecuteNonQuery();
            }

            UpdateDraftAndConnectionAfterAccept(connection, transaction, current, now);
            transaction.Commit();
            return ReadSend(connection, null, organizationId, sendId)!;
        }
    }

    public EmailSendRecord RecordSendFailure(
        string organizationId,
        string sendId,
        string leaseOwner,
        DateTimeOffset now,
        string errorCode,
        string error,
        bool retryable,
        bool handedOff,
        DateTimeOffset? nextAttemptAt = null)
    {
        organizationId = RequireOrganization(organizationId);
        sendId = RequireId(sendId, "sendId");
        errorCode = RequireErrorCode(errorCode);
        error = BoundError(error);
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var current = ReadSend(connection, transaction, organizationId, sendId)
                ?? throw new EmailNotFoundException("The email send was not found.");
            if (current.Status == EmailSendStatuses.Succeeded)
            {
                transaction.Rollback();
                return current;
            }

            var phase = handedOff
                ? EmailHandoffPhases.ProviderRejected
                : EmailHandoffPhases.None;
            if (retryable && current.Attempts < current.MaxAttempts && !handedOff)
            {
                var delay = BackoffFor(current.Attempts);
                var next = nextAttemptAt ?? now.Add(delay);
                using var update = connection.CreateCommand();
                update.Transaction = transaction;
                update.CommandText = """
                    UPDATE email_send_outbox
                    SET status = 'pending',
                        handoff_phase = 'none',
                        handoff_started_at = NULL,
                        lease_owner = NULL,
                        lease_expires_at = NULL,
                        next_attempt_at = $next,
                        last_error_code = $code,
                        last_error = $error,
                        updated_at = $now
                    WHERE organization_id = $organization AND send_id = $send;
                    """;
                Add(update, "$next", Timestamp(next));
                Add(update, "$code", errorCode);
                Add(update, "$error", error);
                Add(update, "$now", Timestamp(now));
                Add(update, "$organization", organizationId);
                Add(update, "$send", sendId);
                update.ExecuteNonQuery();
            }
            else
            {
                using var update = connection.CreateCommand();
                update.Transaction = transaction;
                update.CommandText = """
                    UPDATE email_send_outbox
                    SET status = 'failed',
                        handoff_phase = $phase,
                        lease_owner = NULL,
                        lease_expires_at = NULL,
                        last_error_code = $code,
                        last_error = $error,
                        updated_at = $now,
                        completed_at = $now,
                        failure_entered_at = COALESCE(failure_entered_at, $now)
                    WHERE organization_id = $organization AND send_id = $send;
                    """;
                Add(update, "$phase", phase);
                Add(update, "$code", errorCode);
                Add(update, "$error", error);
                Add(update, "$now", Timestamp(now));
                Add(update, "$organization", organizationId);
                Add(update, "$send", sendId);
                update.ExecuteNonQuery();
                SetDraftStatus(connection, transaction, organizationId, current.DraftId,
                    EmailDraftStatuses.Failed, now);
            }

            transaction.Commit();
            return ReadSend(connection, null, organizationId, sendId)!;
        }
    }

    public EmailSendRecord MarkSendUnknown(
        string organizationId,
        string sendId,
        string? leaseOwner,
        DateTimeOffset now,
        string reasonCode,
        string detail)
    {
        organizationId = RequireOrganization(organizationId);
        sendId = RequireId(sendId, "sendId");
        reasonCode = RequireErrorCode(reasonCode);
        detail = BoundError(detail);
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var current = ReadSend(connection, transaction, organizationId, sendId)
                ?? throw new EmailNotFoundException("The email send was not found.");
            if (current.Status == EmailSendStatuses.Succeeded)
            {
                transaction.Rollback();
                return current;
            }

            using (var update = connection.CreateCommand())
            {
                update.Transaction = transaction;
                update.CommandText = """
                    UPDATE email_send_outbox
                    SET status = 'unknown',
                        lease_owner = NULL,
                        lease_expires_at = NULL,
                        last_error_code = $code,
                        last_error = $detail,
                        updated_at = $now,
                        completed_at = COALESCE(completed_at, $now)
                    WHERE organization_id = $organization AND send_id = $send;
                    """;
                Add(update, "$code", reasonCode);
                Add(update, "$detail", detail);
                Add(update, "$now", Timestamp(now));
                Add(update, "$organization", organizationId);
                Add(update, "$send", sendId);
                update.ExecuteNonQuery();
            }

            OpenException(
                connection,
                transaction,
                organizationId,
                current.SendId,
                current.ConnectionId,
                reasonCode,
                detail,
                retryable: false,
                now);
            SetDraftStatus(connection, transaction, organizationId, current.DraftId,
                EmailDraftStatuses.Unknown, now);
            transaction.Commit();
            return ReadSend(connection, null, organizationId, sendId)!;
        }
    }

    public EmailSendRecord CancelQueuedSend(
        string organizationId,
        string sendId,
        DateTimeOffset now,
        string reasonCode = EmailSendReasonCodes.Cancelled)
    {
        organizationId = RequireOrganization(organizationId);
        sendId = RequireId(sendId, "sendId");
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var current = ReadSend(connection, transaction, organizationId, sendId)
                ?? throw new EmailNotFoundException("The email send was not found.");
            if (current.Status is EmailSendStatuses.Succeeded or EmailSendStatuses.Unknown
                or EmailSendStatuses.Dispatching)
            {
                throw new EmailStateException(
                    "email.send.cannot_cancel",
                    "A dispatching, unknown or accepted send cannot be cancelled.");
            }

            using var update = connection.CreateCommand();
            update.Transaction = transaction;
            update.CommandText = """
                UPDATE email_send_outbox
                SET status = 'cancelled',
                    handoff_phase = 'none',
                    lease_owner = NULL,
                    lease_expires_at = NULL,
                    last_error_code = $code,
                    last_error = 'The queued email send was cancelled.',
                    updated_at = $now,
                    completed_at = $now
                WHERE organization_id = $organization AND send_id = $send;
                """;
            Add(update, "$code", reasonCode);
            Add(update, "$now", Timestamp(now));
            Add(update, "$organization", organizationId);
            Add(update, "$send", sendId);
            update.ExecuteNonQuery();
            SetDraftStatus(connection, transaction, organizationId, current.DraftId,
                EmailDraftStatuses.Cancelled, now);
            transaction.Commit();
            return ReadSend(connection, null, organizationId, sendId)!;
        }
    }

    public EmailSendRecord RetryFailedSend(
        string organizationId,
        string sendId,
        DateTimeOffset now)
    {
        organizationId = RequireOrganization(organizationId);
        sendId = RequireId(sendId, "sendId");
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var current = ReadSend(connection, transaction, organizationId, sendId)
                ?? throw new EmailNotFoundException("The email send was not found.");
            if (current.Status != EmailSendStatuses.Failed
                || current.HandoffPhase != EmailHandoffPhases.None)
            {
                throw new EmailStateException(
                    "email.send.retry_not_allowed",
                    "Only a failed pre-handoff send can be retried.");
            }

            if (current.LastErrorCode == EmailSendReasonCodes.ApprovalExpired)
            {
                throw new EmailStateException(
                    "email.send.approval_expired",
                    "The approval expired; create a new draft version and obtain a fresh approval.");
            }

            if (current.FailureEnteredAt is { } failedAt
                && failedAt.AddDays(EmailWorkflowLimits.FailedRetryWindowDays) <= now)
            {
                throw new EmailRetentionException(
                    EmailSendReasonCodes.RetryExpired,
                    "The failed-send retry window has expired.");
            }

            var draft = ReadDraft(connection, transaction, organizationId, current.DraftId)
                ?? throw new EmailNotFoundException("The email draft was not found.");
            if (draft.ContentPurgedAt is not null)
            {
                throw new EmailRetentionException(
                    EmailSendReasonCodes.RetryExpired,
                    "The draft content was purged; create and approve a new draft version.");
            }

            using var update = connection.CreateCommand();
            update.Transaction = transaction;
            update.CommandText = """
                UPDATE email_send_outbox
                SET status = 'pending',
                    handoff_phase = 'none',
                    attempts = 0,
                    lease_owner = NULL,
                    lease_expires_at = NULL,
                    next_attempt_at = $now,
                    last_error_code = NULL,
                    last_error = NULL,
                    updated_at = $now,
                    completed_at = NULL
                WHERE organization_id = $organization AND send_id = $send;
                """;
            Add(update, "$now", Timestamp(now));
            Add(update, "$organization", organizationId);
            Add(update, "$send", sendId);
            update.ExecuteNonQuery();
            SetDraftStatus(connection, transaction, organizationId, current.DraftId,
                EmailDraftStatuses.Queued, now);
            transaction.Commit();
            return ReadSend(connection, null, organizationId, sendId)!;
        }
    }

    private static void UpdateDraftAndConnectionAfterAccept(
        SqliteConnection connection,
        SqliteTransaction transaction,
        EmailSendRecord send,
        DateTimeOffset now)
    {
        SetDraftStatus(connection, transaction, send.OrganizationId, send.DraftId,
            EmailDraftStatuses.Sent, now);
        using var touchConnection = connection.CreateCommand();
        touchConnection.Transaction = transaction;
        touchConnection.CommandText = """
            UPDATE email_connections
            SET last_verified_at = COALESCE(last_verified_at, $now), updated_at = $now
            WHERE organization_id = $organization AND connection_id = $connection;
            """;
        Add(touchConnection, "$now", Timestamp(now));
        Add(touchConnection, "$organization", send.OrganizationId);
        Add(touchConnection, "$connection", send.ConnectionId);
        touchConnection.ExecuteNonQuery();
    }

    private static void InsertSend(
        SqliteConnection connection,
        SqliteTransaction transaction,
        EmailSendRecord send)
    {
        using var insert = connection.CreateCommand();
        insert.Transaction = transaction;
        insert.CommandText = $"""
            INSERT INTO email_send_outbox ({SendColumns})
            VALUES ($organization, $send, $draft, $version, $hash, $connection,
                $key, $approval, $approver, $status, $phase, $handoffStartedAt,
                $attempts, $maxAttempts, $owner, $leaseExpires, $nextAttempt,
                $errorCode, $error, $providerId, $threadId, $rfcId, $marker,
                $acceptedAt, $createdAt, $updatedAt, $completedAt, $failureEnteredAt);
            """;
        BindSend(insert, send);
        try
        {
            insert.ExecuteNonQuery();
        }
        catch (SqliteException exception) when (exception.SqliteErrorCode == 19)
        {
            throw new EmailConflictException("A send with this idempotency key already exists.");
        }
    }

    private static EmailSendRecord? ReadSend(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId,
        string sendId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            SELECT {SendColumns} FROM email_send_outbox
            WHERE organization_id = $organization AND send_id = $send;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$send", sendId);
        using var reader = command.ExecuteReader();
        return reader.Read() ? MapSend(reader) : null;
    }

    private static EmailSendRecord MapSend(SqliteDataReader reader) =>
        new(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetInt32(3),
            reader.GetString(4),
            reader.GetString(5),
            reader.GetString(6),
            reader.GetString(7),
            reader.GetString(8),
            reader.GetString(9),
            reader.GetString(10),
            reader.IsDBNull(11) ? null : ParseTimestamp(reader.GetString(11)),
            reader.GetInt32(12),
            reader.GetInt32(13),
            reader.IsDBNull(14) ? null : reader.GetString(14),
            reader.IsDBNull(15) ? null : ParseTimestamp(reader.GetString(15)),
            ParseTimestamp(reader.GetString(16)),
            reader.IsDBNull(17) ? null : reader.GetString(17),
            reader.IsDBNull(18) ? null : reader.GetString(18),
            reader.IsDBNull(19) ? null : reader.GetString(19),
            reader.IsDBNull(20) ? null : reader.GetString(20),
            reader.IsDBNull(21) ? null : reader.GetString(21),
            reader.GetString(22),
            reader.IsDBNull(23) ? null : ParseTimestamp(reader.GetString(23)),
            ParseTimestamp(reader.GetString(24)),
            ParseTimestamp(reader.GetString(25)),
            reader.IsDBNull(26) ? null : ParseTimestamp(reader.GetString(26)),
            reader.IsDBNull(27) ? null : ParseTimestamp(reader.GetString(27)));

    private static void BindSend(SqliteCommand command, EmailSendRecord send)
    {
        Add(command, "$organization", send.OrganizationId);
        Add(command, "$send", send.SendId);
        Add(command, "$draft", send.DraftId);
        Add(command, "$version", send.DraftVersion);
        Add(command, "$hash", send.ContentHash);
        Add(command, "$connection", send.ConnectionId);
        Add(command, "$key", send.IdempotencyKey);
        Add(command, "$approval", send.ApprovalId);
        Add(command, "$approver", send.ApproverUserId);
        Add(command, "$status", send.Status);
        Add(command, "$phase", send.HandoffPhase);
        Add(command, "$handoffStartedAt", send.HandoffStartedAt is null
            ? null
            : Timestamp(send.HandoffStartedAt.Value));
        Add(command, "$attempts", send.Attempts);
        Add(command, "$maxAttempts", send.MaxAttempts);
        Add(command, "$owner", send.LeaseOwner);
        Add(command, "$leaseExpires", send.LeaseExpiresAt is null
            ? null
            : Timestamp(send.LeaseExpiresAt.Value));
        Add(command, "$nextAttempt", Timestamp(send.NextAttemptAt));
        Add(command, "$errorCode", send.LastErrorCode);
        Add(command, "$error", send.LastError);
        Add(command, "$providerId", send.ProviderMessageId);
        Add(command, "$threadId", send.ProviderThreadId);
        Add(command, "$rfcId", send.RfcMessageId);
        Add(command, "$marker", send.SentMarker);
        Add(command, "$acceptedAt", send.AcceptedAt is null
            ? null
            : Timestamp(send.AcceptedAt.Value));
        Add(command, "$createdAt", Timestamp(send.CreatedAt));
        Add(command, "$updatedAt", Timestamp(send.UpdatedAt));
        Add(command, "$completedAt", send.CompletedAt is null
            ? null
            : Timestamp(send.CompletedAt.Value));
        Add(command, "$failureEnteredAt", send.FailureEnteredAt is null
            ? null
            : Timestamp(send.FailureEnteredAt.Value));
    }
}
