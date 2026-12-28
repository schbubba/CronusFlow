using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace StoryForge.Email;

public sealed record EmailCleanupResult(
    int ExpiredApprovals,
    int ExpiredDrafts,
    int PurgedDraftBodies,
    int DeletedSends,
    int DeletedExceptions,
    int DeletedInboundReceipts = 0,
    int DeletedInboundTriggers = 0);

public sealed partial class EmailStore
{
    private const string DraftColumns =
        "organization_id, draft_id, project_id, connection_id, run_id, step_id, "
        + "operation_id, work_item_id, status, current_version, current_content_hash, "
        + "version, created_by_user_id, created_by_service_identity_id, created_at, "
        + "updated_at, expires_at, content_purged_at";

    private const string VersionColumns =
        "organization_id, draft_id, draft_version, connection_id, sender_identity, "
        + "run_id, step_id, operation_id, work_item_id, subject, body_text, to_json, "
        + "cc_json, bcc_json, attachments_json, content_hash, created_by_user_id, "
        + "created_by_service_identity_id, created_at";

    private const string ApprovalColumns =
        "organization_id, approval_id, draft_id, draft_version, content_hash, decision, "
        + "actor_user_id, note, decided_at, expires_at";

    private const string SendColumns =
        "organization_id, send_id, draft_id, draft_version, content_hash, connection_id, "
        + "idempotency_key, approval_id, approver_user_id, status, handoff_phase, "
        + "handoff_started_at, attempts, max_attempts, lease_owner, lease_expires_at, "
        + "next_attempt_at, last_error_code, last_error, provider_message_id, "
        + "provider_thread_id, rfc_message_id, sent_marker, accepted_at, created_at, "
        + "updated_at, completed_at, failure_entered_at";

    private const string ExceptionColumns =
        "organization_id, exception_id, send_id, connection_id, status, reason_code, "
        + "detail, retryable, resolution_note, resolved_by_user_id, created_at, "
        + "updated_at, resolved_at";

    public EmailDraftRecord CreateDraft(
        EmailDraftRecord draft,
        EmailDraftVersionRecord version)
    {
        ArgumentNullException.ThrowIfNull(draft);
        ArgumentNullException.ThrowIfNull(version);
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            if (ReadConnection(connection, transaction, draft.OrganizationId, draft.ConnectionId) is null)
            {
                throw new EmailValidationException("The email connection does not exist.");
            }

            using (var insert = connection.CreateCommand())
            {
                insert.Transaction = transaction;
                insert.CommandText = $"""
                    INSERT INTO email_drafts ({DraftColumns})
                    VALUES ($organization, $draft, $project, $connection, $run, $step,
                        $operation, $work, $status, $currentVersion, $currentHash, $version,
                        $createdBy, $createdByService, $createdAt, $updatedAt, $expiresAt, $purgedAt);
                    """;
                BindDraft(insert, draft);
                insert.ExecuteNonQuery();
            }

            InsertVersion(connection, transaction, version);
            transaction.Commit();
            return draft;
        }
    }

    public EmailDraftRecord? GetDraft(string organizationId, string draftId)
    {
        organizationId = RequireOrganization(organizationId);
        draftId = RequireId(draftId, "draftId");
        lock (_gate)
        {
            using var connection = Open();
            return ReadDraft(connection, null, organizationId, draftId);
        }
    }

    public IReadOnlyList<EmailDraftRecord> ListDrafts(
        string organizationId,
        string? projectId = null,
        string? status = null,
        int limit = 50)
    {
        organizationId = RequireOrganization(organizationId);
        if (status is not null && !EmailDraftStatuses.IsValid(status))
        {
            throw new EmailValidationException("draft status is not valid.");
        }

        limit = Math.Clamp(limit, 1, 100);
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"""
                SELECT {DraftColumns}
                FROM email_drafts
                WHERE organization_id = $organization
                  AND ($project IS NULL OR project_id = $project)
                  AND ($status IS NULL OR status = $status)
                ORDER BY updated_at DESC, draft_id
                LIMIT $limit;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$project", string.IsNullOrWhiteSpace(projectId) ? null : projectId);
            Add(command, "$status", status);
            Add(command, "$limit", limit);
            using var reader = command.ExecuteReader();
            var rows = new List<EmailDraftRecord>();
            while (reader.Read())
            {
                rows.Add(MapDraft(reader));
            }

            return rows;
        }
    }

    public EmailDraftVersionRecord? GetDraftVersion(
        string organizationId,
        string draftId,
        int version)
    {
        organizationId = RequireOrganization(organizationId);
        draftId = RequireId(draftId, "draftId");
        lock (_gate)
        {
            using var connection = Open();
            return ReadVersion(connection, null, organizationId, draftId, version);
        }
    }

    public IReadOnlyList<EmailDraftVersionRecord> ListDraftVersions(
        string organizationId,
        string draftId)
    {
        organizationId = RequireOrganization(organizationId);
        draftId = RequireId(draftId, "draftId");
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"""
                SELECT {VersionColumns}
                FROM email_draft_versions
                WHERE organization_id = $organization AND draft_id = $draft
                ORDER BY draft_version DESC;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$draft", draftId);
            using var reader = command.ExecuteReader();
            var rows = new List<EmailDraftVersionRecord>();
            while (reader.Read())
            {
                rows.Add(MapVersion(reader));
            }

            return rows;
        }
    }

    public EmailDraftRecord SaveDraftVersion(
        string organizationId,
        string draftId,
        int expectedVersion,
        EmailDraftRecord updated,
        EmailDraftVersionRecord version)
    {
        organizationId = RequireOrganization(organizationId);
        draftId = RequireId(draftId, "draftId");
        if (!string.Equals(updated.OrganizationId, organizationId, StringComparison.Ordinal)
            || !string.Equals(updated.DraftId, draftId, StringComparison.Ordinal))
        {
            throw new EmailValidationException("Draft identity does not match the update.");
        }

        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var current = ReadDraft(connection, transaction, organizationId, draftId)
                ?? throw new EmailNotFoundException("The email draft was not found.");
            if (current.Version != expectedVersion)
            {
                throw new EmailVersionConflictException();
            }

            if (current.ContentPurgedAt is not null)
            {
                throw new EmailStateException(
                    "email.draft.content_purged",
                    "The draft content was purged by retention and cannot be edited.");
            }

            if (current.Status is EmailDraftStatuses.Queued or EmailDraftStatuses.Sending
                or EmailDraftStatuses.Sent or EmailDraftStatuses.Unknown)
            {
                throw new EmailStateException(
                    "email.draft.locked",
                    "The draft is locked while a send is queued or in flight.");
            }

            using (var update = connection.CreateCommand())
            {
                update.Transaction = transaction;
                update.CommandText = """
                    UPDATE email_drafts
                    SET project_id = $project,
                        connection_id = $connection,
                        run_id = $run,
                        step_id = $step,
                        operation_id = $operation,
                        work_item_id = $work,
                        status = $status,
                        current_version = $currentVersion,
                        current_content_hash = $currentHash,
                        version = version + 1,
                        updated_at = $updatedAt,
                        expires_at = $expiresAt
                    WHERE organization_id = $organization AND draft_id = $draft
                      AND version = $expectedVersion;
                    """;
                BindDraft(update, updated);
                Add(update, "$expectedVersion", expectedVersion);
                if (update.ExecuteNonQuery() != 1)
                {
                    throw new EmailVersionConflictException();
                }
            }

            InsertVersion(connection, transaction, version);
            transaction.Commit();
            return updated with { Version = expectedVersion + 1 };
        }
    }

    public EmailDraftRecord UpdateDraftStatus(
        string organizationId,
        string draftId,
        int expectedVersion,
        string status,
        DateTimeOffset now,
        string? errorCode = null)
    {
        organizationId = RequireOrganization(organizationId);
        draftId = RequireId(draftId, "draftId");
        if (!EmailDraftStatuses.IsValid(status))
        {
            throw new EmailValidationException("draft status is not valid.");
        }

        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var current = ReadDraft(connection, transaction, organizationId, draftId)
                ?? throw new EmailNotFoundException("The email draft was not found.");
            if (current.Version != expectedVersion)
            {
                throw new EmailVersionConflictException();
            }

            using (var update = connection.CreateCommand())
            {
                update.Transaction = transaction;
                update.CommandText = """
                    UPDATE email_drafts
                    SET status = $status, version = version + 1, updated_at = $updatedAt
                    WHERE organization_id = $organization AND draft_id = $draft
                      AND version = $expectedVersion;
                    """;
                Add(update, "$status", status);
                Add(update, "$updatedAt", Timestamp(now));
                Add(update, "$organization", organizationId);
                Add(update, "$draft", draftId);
                Add(update, "$expectedVersion", expectedVersion);
                update.ExecuteNonQuery();
            }

            if (errorCode is not null)
            {
                using var touch = connection.CreateCommand();
                touch.Transaction = transaction;
                touch.CommandText = """
                    UPDATE email_send_outbox
                    SET last_error_code = $code, updated_at = $updatedAt
                    WHERE organization_id = $organization AND draft_id = $draft
                      AND status IN ('pending', 'failed', 'cancelled');
                    """;
                Add(touch, "$code", errorCode);
                Add(touch, "$updatedAt", Timestamp(now));
                Add(touch, "$organization", organizationId);
                Add(touch, "$draft", draftId);
                touch.ExecuteNonQuery();
            }

            transaction.Commit();
            return ReadDraft(connection, null, organizationId, draftId)!;
        }
    }

    public (EmailDraftRecord Draft, EmailDraftApprovalRecord Approval, EmailSendRecord? Send)
        DecideDraft(
            string organizationId,
            string draftId,
            int expectedVersion,
            EmailDraftApprovalRecord approval,
            EmailSendRecord? send,
            DateTimeOffset now)
    {
        organizationId = RequireOrganization(organizationId);
        draftId = RequireId(draftId, "draftId");
        ArgumentNullException.ThrowIfNull(approval);
        if (!EmailApprovalDecisions.IsValid(approval.Decision))
        {
            throw new EmailValidationException("approval decision is not valid.");
        }

        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var current = ReadDraft(connection, transaction, organizationId, draftId)
                ?? throw new EmailNotFoundException("The email draft was not found.");
            if (current.Version != expectedVersion)
            {
                throw new EmailVersionConflictException();
            }

            if (current.Status != EmailDraftStatuses.PendingApproval)
            {
                throw new EmailStateException(
                    "email.draft.not_pending_approval",
                    "Only a draft pending approval can be approved or rejected.");
            }

            if (approval.DraftVersion != current.CurrentVersion
                || !string.Equals(approval.ContentHash, current.CurrentContentHash, StringComparison.Ordinal))
            {
                throw new EmailStateException(
                    "email.draft.stale_version",
                    "The approval does not match the current draft version and content hash.");
            }

            if (approval.Decision == EmailApprovalDecisions.Approved && send is null)
            {
                throw new EmailValidationException("An approval must queue one send.");
            }

            if (send is not null
                && (send.DraftId != draftId
                    || send.DraftVersion != current.CurrentVersion
                    || send.ContentHash != current.CurrentContentHash
                    || send.ApprovalId != approval.ApprovalId))
            {
                throw new EmailValidationException("The queued send does not match the approval.");
            }

            using (var insert = connection.CreateCommand())
            {
                insert.Transaction = transaction;
                insert.CommandText = $"""
                    INSERT INTO email_draft_approvals ({ApprovalColumns})
                    VALUES ($organization, $approval, $draft, $version, $hash, $decision,
                        $actor, $note, $decidedAt, $expiresAt);
                    """;
                BindApproval(insert, approval);
                try
                {
                    insert.ExecuteNonQuery();
                }
                catch (SqliteException exception) when (exception.SqliteErrorCode == 19)
                {
                    throw new EmailConflictException("This draft version already has a decision.");
                }
            }

            if (send is not null)
            {
                InsertSend(connection, transaction, send);
            }

            var nextStatus = approval.Decision == EmailApprovalDecisions.Approved
                ? EmailDraftStatuses.Queued
                : EmailDraftStatuses.Rejected;
            using (var update = connection.CreateCommand())
            {
                update.Transaction = transaction;
                update.CommandText = """
                    UPDATE email_drafts
                    SET status = $status, version = version + 1, updated_at = $updatedAt
                    WHERE organization_id = $organization AND draft_id = $draft
                      AND version = $expectedVersion;
                    """;
                Add(update, "$status", nextStatus);
                Add(update, "$updatedAt", Timestamp(now));
                Add(update, "$organization", organizationId);
                Add(update, "$draft", draftId);
                Add(update, "$expectedVersion", expectedVersion);
                update.ExecuteNonQuery();
            }

            transaction.Commit();
            return (
                ReadDraft(connection, null, organizationId, draftId)!,
                approval,
                send);
        }
    }

    public EmailDraftApprovalRecord? GetApproval(
        string organizationId,
        string draftId,
        int version)
    {
        organizationId = RequireOrganization(organizationId);
        draftId = RequireId(draftId, "draftId");
        lock (_gate)
        {
            using var connection = Open();
            return ReadApproval(connection, null, organizationId, draftId, version);
        }
    }

    public IReadOnlyList<EmailDraftApprovalRecord> ListApprovals(
        string organizationId,
        string draftId)
    {
        organizationId = RequireOrganization(organizationId);
        draftId = RequireId(draftId, "draftId");
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"""
                SELECT {ApprovalColumns}
                FROM email_draft_approvals
                WHERE organization_id = $organization AND draft_id = $draft
                ORDER BY decided_at DESC, approval_id;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$draft", draftId);
            using var reader = command.ExecuteReader();
            var rows = new List<EmailDraftApprovalRecord>();
            while (reader.Read())
            {
                rows.Add(MapApproval(reader));
            }

            return rows;
        }
    }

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

    public EmailSendExceptionRecord? GetException(string organizationId, string exceptionId)
    {
        organizationId = RequireOrganization(organizationId);
        exceptionId = RequireId(exceptionId, "exceptionId");
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"""
                SELECT {ExceptionColumns}
                FROM email_send_exceptions
                WHERE organization_id = $organization AND exception_id = $exception;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$exception", exceptionId);
            using var reader = command.ExecuteReader();
            return reader.Read() ? MapException(reader) : null;
        }
    }

    public IReadOnlyList<EmailSendExceptionRecord> ListExceptions(
        string organizationId,
        string? status = null,
        int limit = 50)
    {
        organizationId = RequireOrganization(organizationId);
        limit = Math.Clamp(limit, 1, 100);
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"""
                SELECT {ExceptionColumns}
                FROM email_send_exceptions
                WHERE organization_id = $organization
                  AND ($status IS NULL OR status = $status)
                ORDER BY created_at DESC, exception_id
                LIMIT $limit;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$status", status);
            Add(command, "$limit", limit);
            using var reader = command.ExecuteReader();
            var rows = new List<EmailSendExceptionRecord>();
            while (reader.Read())
            {
                rows.Add(MapException(reader));
            }

            return rows;
        }
    }

    public EmailSendExceptionRecord ResolveException(
        string organizationId,
        string exceptionId,
        string actorUserId,
        string note,
        DateTimeOffset now)
    {
        organizationId = RequireOrganization(organizationId);
        exceptionId = RequireId(exceptionId, "exceptionId");
        actorUserId = RequireId(actorUserId, "actorUserId");
        note = (note ?? string.Empty).Trim();
        if (note.Length is < 1 or > 500 || note.Any(char.IsControl))
        {
            throw new EmailValidationException("resolutionNote must be bounded printable text.");
        }

        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var current = GetExceptionInTransaction(connection, transaction, organizationId, exceptionId)
                ?? throw new EmailNotFoundException("The email send exception was not found.");
            if (current.Status != EmailSendExceptionStatuses.Open)
            {
                throw new EmailStateException(
                    "email.send_exception.already_resolved",
                    "The email send exception is already resolved.");
            }

            using var update = connection.CreateCommand();
            update.Transaction = transaction;
            update.CommandText = """
                UPDATE email_send_exceptions
                SET status = 'resolved',
                    resolution_note = $note,
                    resolved_by_user_id = $actor,
                    resolved_at = $now,
                    updated_at = $now
                WHERE organization_id = $organization AND exception_id = $exception;
                """;
            Add(update, "$note", note);
            Add(update, "$actor", actorUserId);
            Add(update, "$now", Timestamp(now));
            Add(update, "$organization", organizationId);
            Add(update, "$exception", exceptionId);
            update.ExecuteNonQuery();
            transaction.Commit();
            return GetException(organizationId, exceptionId)!;
        }
    }

    public EmailSendExceptionRecord OpenAuditGapException(
        string organizationId,
        string sendId,
        DateTimeOffset now) =>
        OpenExceptionInternal(
            organizationId,
            sendId,
            EmailSendReasonCodes.AuditGap,
            "The provider-accepted send could not be recorded in the audit trail.",
            retryable: false,
            now);

    public EmailSendExceptionRecord OpenExceptionInternal(
        string organizationId,
        string sendId,
        string reasonCode,
        string detail,
        bool retryable,
        DateTimeOffset now)
    {
        organizationId = RequireOrganization(organizationId);
        sendId = RequireId(sendId, "sendId");
        reasonCode = RequireErrorCode(reasonCode);
        detail = BoundError(detail);
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var send = ReadSend(connection, transaction, organizationId, sendId)
                ?? throw new EmailNotFoundException("The email send was not found.");
            var record = OpenException(
                connection,
                transaction,
                organizationId,
                sendId,
                send.ConnectionId,
                reasonCode,
                detail,
                retryable,
                now);
            transaction.Commit();
            return record;
        }
    }

    public int ReapExpiredSendLeases(DateTimeOffset now)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            using var select = connection.CreateCommand();
            select.Transaction = transaction;
            select.CommandText = $"""
                SELECT {SendColumns}
                FROM email_send_outbox
                WHERE status = 'dispatching'
                  AND lease_expires_at IS NOT NULL
                  AND lease_expires_at <= $now;
                """;
            Add(select, "$now", Timestamp(now));
            var expired = new List<EmailSendRecord>();
            using (var reader = select.ExecuteReader())
            {
                while (reader.Read())
                {
                    expired.Add(MapSend(reader));
                }
            }

            var handled = 0;
            foreach (var send in expired)
            {
                if (send.HandoffPhase == EmailHandoffPhases.None)
                {
                    using var reset = connection.CreateCommand();
                    reset.Transaction = transaction;
                    reset.CommandText = """
                        UPDATE email_send_outbox
                        SET status = 'pending',
                            handoff_phase = 'none',
                            lease_owner = NULL,
                            lease_expires_at = NULL,
                            next_attempt_at = $now,
                            last_error_code = $code,
                            last_error = 'The dispatch lease expired before handoff.',
                            updated_at = $now
                        WHERE organization_id = $organization AND send_id = $send;
                        """;
                    Add(reset, "$now", Timestamp(now));
                    Add(reset, "$code", EmailSendReasonCodes.ProviderRetryable);
                    Add(reset, "$organization", send.OrganizationId);
                    Add(reset, "$send", send.SendId);
                    reset.ExecuteNonQuery();
                }
                else
                {
                    using var unknown = connection.CreateCommand();
                    unknown.Transaction = transaction;
                    unknown.CommandText = """
                        UPDATE email_send_outbox
                        SET status = 'unknown',
                            lease_owner = NULL,
                            lease_expires_at = NULL,
                            last_error_code = $code,
                            last_error = 'The dispatch lease expired after handoff started.',
                            updated_at = $now,
                            completed_at = COALESCE(completed_at, $now)
                        WHERE organization_id = $organization AND send_id = $send;
                        """;
                    Add(unknown, "$code", EmailSendReasonCodes.ProviderUnknown);
                    Add(unknown, "$now", Timestamp(now));
                    Add(unknown, "$organization", send.OrganizationId);
                    Add(unknown, "$send", send.SendId);
                    unknown.ExecuteNonQuery();
                    OpenException(
                        connection,
                        transaction,
                        send.OrganizationId,
                        send.SendId,
                        send.ConnectionId,
                        EmailSendReasonCodes.ProviderUnknown,
                        "The provider may have accepted the message before the lease expired.",
                        retryable: false,
                        now);
                    SetDraftStatus(connection, transaction, send.OrganizationId,
                        send.DraftId, EmailDraftStatuses.Unknown, now);
                }

                handled++;
            }

            transaction.Commit();
            return handled;
        }
    }

    public EmailCleanupResult RunRetentionCleanup(
        DateTimeOffset now,
        int metadataRetentionDays = EmailWorkflowLimits.MetadataRetentionDays,
        int batchSize = EmailWorkflowLimits.CleanupBatchSize)
    {
        metadataRetentionDays = Math.Clamp(metadataRetentionDays, 1, 365);
        batchSize = Math.Clamp(batchSize, 1, 500);
        var expiredApprovals = 0;
        var expiredDrafts = 0;
        var purgedBodies = 0;
        var deletedSends = 0;
        var deletedExceptions = 0;
        var deletedInboundReceipts = 0;
        var deletedInboundTriggers = 0;
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);

            // Queued approvals expire after 24 hours without dispatch.
            var approvalCutoff = now.AddHours(-EmailWorkflowLimits.ApprovalLifetimeHours);
            using (var select = connection.CreateCommand())
            {
                select.Transaction = transaction;
                select.CommandText = $"""
                    SELECT s.organization_id, s.send_id, s.draft_id
                    FROM email_send_outbox s
                    JOIN email_draft_approvals a
                      ON a.organization_id = s.organization_id
                     AND a.approval_id = s.approval_id
                    WHERE s.status = 'pending'
                      AND a.decided_at <= $cutoff
                    LIMIT $batch;
                    """;
                Add(select, "$cutoff", Timestamp(approvalCutoff));
                Add(select, "$batch", batchSize);
                var rows = new List<(string Org, string SendId, string DraftId)>();
                using (var reader = select.ExecuteReader())
                {
                    while (reader.Read())
                    {
                        rows.Add((reader.GetString(0), reader.GetString(1), reader.GetString(2)));
                    }
                }

                foreach (var row in rows)
                {
                    using var cancel = connection.CreateCommand();
                    cancel.Transaction = transaction;
                    cancel.CommandText = """
                        UPDATE email_send_outbox
                        SET status = 'failed',
                            handoff_phase = 'none',
                            lease_owner = NULL,
                            lease_expires_at = NULL,
                            last_error_code = $code,
                            last_error = 'The approval expired before dispatch.',
                            updated_at = $now,
                            completed_at = $now,
                            failure_entered_at = COALESCE(failure_entered_at, $now)
                        WHERE organization_id = $organization AND send_id = $send;
                        """;
                    Add(cancel, "$code", EmailSendReasonCodes.ApprovalExpired);
                    Add(cancel, "$now", Timestamp(now));
                    Add(cancel, "$organization", row.Org);
                    Add(cancel, "$send", row.SendId);
                    cancel.ExecuteNonQuery();
                    SetDraftStatus(connection, transaction, row.Org, row.DraftId,
                        EmailDraftStatuses.Expired, now);
                    expiredApprovals++;
                }
            }

            // Active drafts expire after 30 days.
            var draftCutoff = now.AddDays(-EmailWorkflowLimits.DraftLifetimeDays);
            using (var expire = connection.CreateCommand())
            {
                expire.Transaction = transaction;
                expire.CommandText = """
                    UPDATE email_drafts
                    SET status = 'expired', version = version + 1, updated_at = $now
                    WHERE organization_id IN (
                        SELECT organization_id FROM email_drafts
                        WHERE status IN ('draft', 'pending_approval', 'rejected')
                          AND expires_at <= $cutoff
                        ORDER BY expires_at
                        LIMIT $batch)
                      AND status IN ('draft', 'pending_approval', 'rejected')
                      AND expires_at <= $cutoff;
                    """;
                Add(expire, "$now", Timestamp(now));
                Add(expire, "$cutoff", Timestamp(draftCutoff));
                Add(expire, "$batch", batchSize);
                expiredDrafts = expire.ExecuteNonQuery();
            }

            // Terminal draft bodies and recipients are purged 7 days after terminal state.
            var bodyCutoff = now.AddDays(-EmailWorkflowLimits.TerminalBodyRetentionDays);
            using (var select = connection.CreateCommand())
            {
                select.Transaction = transaction;
                select.CommandText = """
                    SELECT d.organization_id, d.draft_id
                    FROM email_drafts d
                    WHERE d.content_purged_at IS NULL
                      AND d.updated_at <= $cutoff
                      AND (
                        d.status IN ('sent', 'rejected', 'cancelled', 'expired', 'unknown')
                        OR EXISTS (
                            SELECT 1 FROM email_send_outbox s
                            WHERE s.organization_id = d.organization_id
                              AND s.draft_id = d.draft_id
                              AND s.status = 'failed'
                              AND s.handoff_phase = 'none'
                              AND s.failure_entered_at IS NOT NULL
                              AND s.failure_entered_at <= $cutoff))
                    ORDER BY d.updated_at
                    LIMIT $batch;
                    """;
                Add(select, "$cutoff", Timestamp(bodyCutoff));
                Add(select, "$batch", batchSize);
                var rows = new List<(string Org, string DraftId)>();
                using (var reader = select.ExecuteReader())
                {
                    while (reader.Read())
                    {
                        rows.Add((reader.GetString(0), reader.GetString(1)));
                    }
                }

                foreach (var row in rows)
                {
                    using var purge = connection.CreateCommand();
                    purge.Transaction = transaction;
                    purge.CommandText = """
                        DELETE FROM email_draft_versions
                        WHERE organization_id = $organization AND draft_id = $draft;
                        UPDATE email_drafts
                        SET content_purged_at = $now, updated_at = $now
                        WHERE organization_id = $organization AND draft_id = $draft;
                        """;
                    Add(purge, "$organization", row.Org);
                    Add(purge, "$draft", row.DraftId);
                    Add(purge, "$now", Timestamp(now));
                    purge.ExecuteNonQuery();
                    purgedBodies++;
                }
            }

            // Metadata retention: resolved exceptions and terminal sends without open exceptions.
            var metadataCutoff = now.AddDays(-metadataRetentionDays);
            using (var deleteExceptions = connection.CreateCommand())
            {
                deleteExceptions.Transaction = transaction;
                deleteExceptions.CommandText = """
                    DELETE FROM email_send_exceptions
                    WHERE exception_id IN (
                        SELECT exception_id FROM email_send_exceptions
                        WHERE status = 'resolved' AND resolved_at IS NOT NULL
                          AND resolved_at <= $cutoff
                        ORDER BY resolved_at
                        LIMIT $batch);
                    """;
                Add(deleteExceptions, "$cutoff", Timestamp(metadataCutoff));
                Add(deleteExceptions, "$batch", batchSize);
                deletedExceptions = deleteExceptions.ExecuteNonQuery();
            }

            using (var selectSends = connection.CreateCommand())
            {
                selectSends.Transaction = transaction;
                selectSends.CommandText = """
                    SELECT s.organization_id, s.send_id, s.draft_id
                    FROM email_send_outbox s
                    WHERE s.status IN ('succeeded', 'failed', 'cancelled')
                      AND COALESCE(s.completed_at, s.updated_at) <= $cutoff
                      AND NOT EXISTS (
                          SELECT 1 FROM email_send_exceptions e
                          WHERE e.organization_id = s.organization_id
                            AND e.send_id = s.send_id
                            AND e.status = 'open')
                    ORDER BY s.updated_at
                    LIMIT $batch;
                    """;
                Add(selectSends, "$cutoff", Timestamp(metadataCutoff));
                Add(selectSends, "$batch", batchSize);
                var rows = new List<(string Org, string SendId, string DraftId)>();
                using (var reader = selectSends.ExecuteReader())
                {
                    while (reader.Read())
                    {
                        rows.Add((reader.GetString(0), reader.GetString(1), reader.GetString(2)));
                    }
                }

                foreach (var row in rows)
                {
                    using var deleteSend = connection.CreateCommand();
                    deleteSend.Transaction = transaction;
                    deleteSend.CommandText = """
                        DELETE FROM email_send_outbox
                        WHERE organization_id = $organization AND send_id = $send;
                        """;
                    Add(deleteSend, "$organization", row.Org);
                    Add(deleteSend, "$send", row.SendId);
                    deleteSend.ExecuteNonQuery();
                    using var cleanupDraft = connection.CreateCommand();
                    cleanupDraft.Transaction = transaction;
                    cleanupDraft.CommandText = """
                        DELETE FROM email_draft_approvals
                        WHERE organization_id = $organization AND draft_id = $draft;
                        DELETE FROM email_draft_versions
                        WHERE organization_id = $organization AND draft_id = $draft;
                        DELETE FROM email_drafts
                        WHERE organization_id = $organization AND draft_id = $draft
                          AND NOT EXISTS (
                              SELECT 1 FROM email_send_outbox s
                              WHERE s.organization_id = email_drafts.organization_id
                                AND s.draft_id = email_drafts.draft_id);
                        """;
                    Add(cleanupDraft, "$organization", row.Org);
                    Add(cleanupDraft, "$draft", row.DraftId);
                    cleanupDraft.ExecuteNonQuery();
                    deletedSends++;
                }
            }

            using (var deleteTriggers = connection.CreateCommand())
            {
                deleteTriggers.Transaction = transaction;
                deleteTriggers.CommandText = """
                    DELETE FROM email_trigger_jobs
                    WHERE rowid IN (
                        SELECT rowid FROM email_trigger_jobs
                        WHERE expires_at <= $now
                        ORDER BY expires_at
                        LIMIT $batch);
                    """;
                Add(deleteTriggers, "$now", Timestamp(now));
                Add(deleteTriggers, "$batch", batchSize);
                deletedInboundTriggers = deleteTriggers.ExecuteNonQuery();
            }

            using (var deleteReceipts = connection.CreateCommand())
            {
                deleteReceipts.Transaction = transaction;
                deleteReceipts.CommandText = """
                    DELETE FROM email_inbound_receipts
                    WHERE rowid IN (
                        SELECT r.rowid FROM email_inbound_receipts r
                        WHERE r.expires_at <= $now
                          AND NOT EXISTS (
                              SELECT 1 FROM email_trigger_jobs t
                              WHERE t.organization_id = r.organization_id
                                AND t.receipt_id = r.receipt_id)
                        ORDER BY r.expires_at
                        LIMIT $batch);
                    """;
                Add(deleteReceipts, "$now", Timestamp(now));
                Add(deleteReceipts, "$batch", batchSize);
                deletedInboundReceipts = deleteReceipts.ExecuteNonQuery();
            }

            transaction.Commit();
        }

        return new EmailCleanupResult(
            expiredApprovals,
            expiredDrafts,
            purgedBodies,
            deletedSends,
            deletedExceptions,
            deletedInboundReceipts,
            deletedInboundTriggers);
    }

    private EmailSendExceptionRecord OpenException(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string organizationId,
        string sendId,
        string connectionId,
        string reasonCode,
        string detail,
        bool retryable,
        DateTimeOffset now)
    {
        using (var existing = connection.CreateCommand())
        {
            existing.Transaction = transaction;
            existing.CommandText = $"""
                SELECT {ExceptionColumns}
                FROM email_send_exceptions
                WHERE organization_id = $organization AND send_id = $send
                  AND status = 'open'
                LIMIT 1;
                """;
            Add(existing, "$organization", organizationId);
            Add(existing, "$send", sendId);
            using var reader = existing.ExecuteReader();
            if (reader.Read())
            {
                return MapException(reader);
            }
        }

        var record = new EmailSendExceptionRecord(
            organizationId,
            EmailIds.NewExceptionId(),
            sendId,
            connectionId,
            EmailSendExceptionStatuses.Open,
            reasonCode,
            detail,
            retryable,
            null,
            null,
            now,
            now,
            null);
        using var insert = connection.CreateCommand();
        insert.Transaction = transaction;
        insert.CommandText = $"""
            INSERT INTO email_send_exceptions ({ExceptionColumns})
            VALUES ($organization, $exception, $send, $connection, $status, $code,
                $detail, $retryable, $note, $resolvedBy, $createdAt, $updatedAt, $resolvedAt);
            """;
        BindException(insert, record);
        insert.ExecuteNonQuery();
        return record;
    }

    private static void SetDraftStatus(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string organizationId,
        string draftId,
        string status,
        DateTimeOffset now)
    {
        using var update = connection.CreateCommand();
        update.Transaction = transaction;
        update.CommandText = """
            UPDATE email_drafts
            SET status = $status, version = version + 1, updated_at = $updatedAt
            WHERE organization_id = $organization AND draft_id = $draft
              AND status NOT IN ('sent');
            """;
        Add(update, "$status", status);
        Add(update, "$updatedAt", Timestamp(now));
        Add(update, "$organization", organizationId);
        Add(update, "$draft", draftId);
        update.ExecuteNonQuery();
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

    private static void InsertVersion(
        SqliteConnection connection,
        SqliteTransaction transaction,
        EmailDraftVersionRecord version)
    {
        using var insert = connection.CreateCommand();
        insert.Transaction = transaction;
        insert.CommandText = $"""
            INSERT INTO email_draft_versions ({VersionColumns})
            VALUES ($organization, $draft, $version, $connection, $sender, $run, $step,
                $operation, $work, $subject, $body, $to, $cc, $bcc, $attachments,
                $hash, $createdBy, $createdByService, $createdAt);
            """;
        BindVersion(insert, version);
        insert.ExecuteNonQuery();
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

    private static EmailDraftRecord? ReadDraft(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId,
        string draftId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            SELECT {DraftColumns} FROM email_drafts
            WHERE organization_id = $organization AND draft_id = $draft;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$draft", draftId);
        using var reader = command.ExecuteReader();
        return reader.Read() ? MapDraft(reader) : null;
    }

    private static EmailDraftVersionRecord? ReadVersion(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId,
        string draftId,
        int version)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            SELECT {VersionColumns} FROM email_draft_versions
            WHERE organization_id = $organization AND draft_id = $draft
              AND draft_version = $version;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$draft", draftId);
        Add(command, "$version", version);
        using var reader = command.ExecuteReader();
        return reader.Read() ? MapVersion(reader) : null;
    }

    private static EmailDraftApprovalRecord? ReadApproval(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId,
        string draftId,
        int version)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            SELECT {ApprovalColumns} FROM email_draft_approvals
            WHERE organization_id = $organization AND draft_id = $draft
              AND draft_version = $version;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$draft", draftId);
        Add(command, "$version", version);
        using var reader = command.ExecuteReader();
        return reader.Read() ? MapApproval(reader) : null;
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

    private static EmailSendExceptionRecord? GetExceptionInTransaction(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string organizationId,
        string exceptionId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            SELECT {ExceptionColumns} FROM email_send_exceptions
            WHERE organization_id = $organization AND exception_id = $exception;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$exception", exceptionId);
        using var reader = command.ExecuteReader();
        return reader.Read() ? MapException(reader) : null;
    }

    private static EmailDraftRecord MapDraft(SqliteDataReader reader) =>
        new(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetString(3),
            reader.IsDBNull(4) ? null : reader.GetString(4),
            reader.IsDBNull(5) ? null : reader.GetString(5),
            reader.IsDBNull(6) ? null : reader.GetString(6),
            reader.IsDBNull(7) ? null : reader.GetString(7),
            reader.GetString(8),
            reader.GetInt32(9),
            reader.GetString(10),
            reader.GetInt32(11),
            reader.GetString(12),
            reader.IsDBNull(13) ? null : reader.GetString(13),
            ParseTimestamp(reader.GetString(14)),
            ParseTimestamp(reader.GetString(15)),
            ParseTimestamp(reader.GetString(16)),
            reader.IsDBNull(17) ? null : ParseTimestamp(reader.GetString(17)));

    private static EmailDraftVersionRecord MapVersion(SqliteDataReader reader) =>
        new(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetInt32(2),
            reader.GetString(3),
            reader.GetString(4),
            reader.IsDBNull(5) ? null : reader.GetString(5),
            reader.IsDBNull(6) ? null : reader.GetString(6),
            reader.IsDBNull(7) ? null : reader.GetString(7),
            reader.IsDBNull(8) ? null : reader.GetString(8),
            reader.GetString(9),
            reader.GetString(10),
            reader.GetString(11),
            reader.GetString(12),
            reader.GetString(13),
            reader.GetString(14),
            reader.GetString(15),
            reader.GetString(16),
            reader.IsDBNull(17) ? null : reader.GetString(17),
            ParseTimestamp(reader.GetString(18)));

    private static EmailDraftApprovalRecord MapApproval(SqliteDataReader reader) =>
        new(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetInt32(3),
            reader.GetString(4),
            reader.GetString(5),
            reader.GetString(6),
            reader.IsDBNull(7) ? null : reader.GetString(7),
            ParseTimestamp(reader.GetString(8)),
            ParseTimestamp(reader.GetString(9)));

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

    private static EmailSendExceptionRecord MapException(SqliteDataReader reader) =>
        new(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetString(3),
            reader.GetString(4),
            reader.GetString(5),
            reader.IsDBNull(6) ? null : reader.GetString(6),
            reader.GetInt32(7) == 1,
            reader.IsDBNull(8) ? null : reader.GetString(8),
            reader.IsDBNull(9) ? null : reader.GetString(9),
            ParseTimestamp(reader.GetString(10)),
            ParseTimestamp(reader.GetString(11)),
            reader.IsDBNull(12) ? null : ParseTimestamp(reader.GetString(12)));

    private static void BindDraft(SqliteCommand command, EmailDraftRecord draft)
    {
        Add(command, "$organization", draft.OrganizationId);
        Add(command, "$draft", draft.DraftId);
        Add(command, "$project", draft.ProjectId);
        Add(command, "$connection", draft.ConnectionId);
        Add(command, "$run", draft.RunId);
        Add(command, "$step", draft.StepId);
        Add(command, "$operation", draft.OperationId);
        Add(command, "$work", draft.WorkItemId);
        Add(command, "$status", draft.Status);
        Add(command, "$currentVersion", draft.CurrentVersion);
        Add(command, "$currentHash", draft.CurrentContentHash);
        Add(command, "$version", draft.Version);
        Add(command, "$createdBy", draft.CreatedByUserId);
        Add(command, "$createdByService", draft.CreatedByServiceIdentityId);
        Add(command, "$createdAt", Timestamp(draft.CreatedAt));
        Add(command, "$updatedAt", Timestamp(draft.UpdatedAt));
        Add(command, "$expiresAt", Timestamp(draft.ExpiresAt));
        Add(command, "$purgedAt", draft.ContentPurgedAt is null
            ? null
            : Timestamp(draft.ContentPurgedAt.Value));
    }

    private static void BindVersion(SqliteCommand command, EmailDraftVersionRecord version)
    {
        Add(command, "$organization", version.OrganizationId);
        Add(command, "$draft", version.DraftId);
        Add(command, "$version", version.DraftVersion);
        Add(command, "$connection", version.ConnectionId);
        Add(command, "$sender", version.SenderIdentity);
        Add(command, "$run", version.RunId);
        Add(command, "$step", version.StepId);
        Add(command, "$operation", version.OperationId);
        Add(command, "$work", version.WorkItemId);
        Add(command, "$subject", version.Subject);
        Add(command, "$body", version.BodyText);
        Add(command, "$to", version.ToJson);
        Add(command, "$cc", version.CcJson);
        Add(command, "$bcc", version.BccJson);
        Add(command, "$attachments", version.AttachmentsJson);
        Add(command, "$hash", version.ContentHash);
        Add(command, "$createdBy", version.CreatedByUserId);
        Add(command, "$createdByService", version.CreatedByServiceIdentityId);
        Add(command, "$createdAt", Timestamp(version.CreatedAt));
    }

    private static void BindApproval(SqliteCommand command, EmailDraftApprovalRecord approval)
    {
        Add(command, "$organization", approval.OrganizationId);
        Add(command, "$approval", approval.ApprovalId);
        Add(command, "$draft", approval.DraftId);
        Add(command, "$version", approval.DraftVersion);
        Add(command, "$hash", approval.ContentHash);
        Add(command, "$decision", approval.Decision);
        Add(command, "$actor", approval.ActorUserId);
        Add(command, "$note", approval.Note);
        Add(command, "$decidedAt", Timestamp(approval.DecidedAt));
        Add(command, "$expiresAt", Timestamp(approval.ExpiresAt));
    }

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

    private static void BindException(SqliteCommand command, EmailSendExceptionRecord exception)
    {
        Add(command, "$organization", exception.OrganizationId);
        Add(command, "$exception", exception.ExceptionId);
        Add(command, "$send", exception.SendId);
        Add(command, "$connection", exception.ConnectionId);
        Add(command, "$status", exception.Status);
        Add(command, "$code", exception.ReasonCode);
        Add(command, "$detail", exception.Detail);
        Add(command, "$retryable", exception.Retryable ? 1 : 0);
        Add(command, "$note", exception.ResolutionNote);
        Add(command, "$resolvedBy", exception.ResolvedByUserId);
        Add(command, "$createdAt", Timestamp(exception.CreatedAt));
        Add(command, "$updatedAt", Timestamp(exception.UpdatedAt));
        Add(command, "$resolvedAt", exception.ResolvedAt is null
            ? null
            : Timestamp(exception.ResolvedAt.Value));
    }

    private static string RequireErrorCode(string? value)
    {
        var code = (value ?? string.Empty).Trim().ToLowerInvariant();
        if (code.Length is < 1 or > 64
            || code.Any(character => !(char.IsAsciiLetterOrDigit(character)
                || character is '.' or '_' or '-' or ':')))
        {
            throw new EmailValidationException("errorCode must be a safe error code.");
        }

        return code;
    }

    private static string BoundError(string? value)
    {
        var text = (value ?? "The email operation failed.").Trim();
        if (text.Length is < 1 or > 500 || text.Any(char.IsControl))
        {
            return "The email operation failed.";
        }

        return text;
    }

    private static string? BoundOptional(string? value, int max)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var text = value.Trim();
        if (text.Length > max || text.Any(char.IsControl))
        {
            throw new EmailValidationException("Provider identifier is not valid.");
        }

        return text;
    }

    private static TimeSpan BackoffFor(int attempts)
    {
        var seconds = 30 * Math.Pow(2, Math.Max(0, attempts - 1));
        return TimeSpan.FromSeconds(Math.Min(seconds, 15 * 60));
    }
}
