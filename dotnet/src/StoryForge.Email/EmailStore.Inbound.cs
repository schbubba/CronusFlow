using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace StoryForge.Email;

public sealed record EmailSentSuppressionRecord(
    IReadOnlySet<string> SentMarkers,
    IReadOnlySet<string> ProviderMessageIds,
    IReadOnlySet<string> ProviderThreadIds,
    IReadOnlySet<string> RfcMessageIds);

public sealed partial class EmailStore
{
    private const string BindingColumns =
        "organization_id, binding_id, connection_id, name, project_id, workflow_id, "
        + "workflow_version, service_identity_id, mapping_json, sender_allowlist_json, "
        + "sender_auth_policy, max_message_bytes, max_messages_per_poll, "
        + "processing_interval_seconds, status, version, created_at, updated_at";

    private const string CursorColumns =
        "organization_id, binding_id, connection_id, mailbox_key, provider_cursor_json, "
        + "uid_validity, last_uid, last_poll_at, last_success_at, last_error_code, "
        + "version, updated_at";

    private const string ReceiptColumns =
        "organization_id, receipt_id, connection_id, binding_id, mailbox_key, "
        + "provider_message_id, rfc_message_id, payload_hash, sender_auth_result, "
        + "sender_auth_evidence, status, reason_code, trigger_id, review_note, "
        + "reviewed_by_user_id, reviewed_at, received_at, expires_at";

    private const string TriggerColumns =
        "organization_id, trigger_id, receipt_id, binding_id, project_id, workflow_id, "
        + "workflow_version, service_identity_id, request_key, mapped_inputs_json, "
        + "status, attempts, max_attempts, lease_owner, lease_expires_at, "
        + "next_attempt_at, run_id, last_error_code, last_error, created_at, "
        + "updated_at, completed_at, expires_at";

    public EmailInboundBindingRecord CreateInboundBinding(EmailInboundBindingRecord binding)
    {
        ArgumentNullException.ThrowIfNull(binding);
        var normalized = ValidateBinding(binding);
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            if (ReadConnection(connection, transaction, normalized.OrganizationId, normalized.ConnectionId) is null)
            {
                throw new EmailValidationException("The email connection does not exist.");
            }

            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = $"""
                INSERT INTO email_inbound_bindings ({BindingColumns})
                VALUES ($organization, $binding, $connection, $name, $project, $workflow,
                    $version, $identity, $mapping, $allowlist, $authPolicy, $maxBytes,
                    $maxMessages, $interval, $status, $versionNumber, $createdAt, $updatedAt);
                """;
            BindBinding(command, normalized);
            try
            {
                command.ExecuteNonQuery();
            }
            catch (SqliteException exception) when (IsUniqueViolation(exception))
            {
                throw new EmailConflictException(
                    "An active inbound binding or a binding with this name already exists for this connection.");
            }

            transaction.Commit();
            return normalized;
        }
    }

    public EmailInboundBindingRecord? GetInboundBinding(string organizationId, string bindingId)
    {
        organizationId = RequireOrganization(organizationId);
        bindingId = RequireId(bindingId, "bindingId");
        lock (_gate)
        {
            using var connection = Open();
            return ReadBinding(connection, null, organizationId, bindingId);
        }
    }

    public IReadOnlyList<EmailInboundBindingRecord> ListInboundBindings(
        string organizationId,
        bool includeDisabled = true)
    {
        organizationId = RequireOrganization(organizationId);
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"""
                SELECT {BindingColumns}
                FROM email_inbound_bindings
                WHERE organization_id = $organization
                  AND ($includeDisabled = 1 OR status = 'active')
                ORDER BY updated_at DESC, binding_id;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$includeDisabled", includeDisabled ? 1 : 0);
            using var reader = command.ExecuteReader();
            var rows = new List<EmailInboundBindingRecord>();
            while (reader.Read())
            {
                rows.Add(MapBinding(reader));
            }

            return rows;
        }
    }

    public IReadOnlyList<EmailInboundBindingRecord> ListActiveInboundBindings()
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"""
                SELECT {BindingColumns}
                FROM email_inbound_bindings
                WHERE status = 'active'
                ORDER BY organization_id, binding_id;
                """;
            using var reader = command.ExecuteReader();
            var rows = new List<EmailInboundBindingRecord>();
            while (reader.Read())
            {
                rows.Add(MapBinding(reader));
            }

            return rows;
        }
    }

    public EmailInboundBindingRecord UpdateInboundBinding(
        string organizationId,
        string bindingId,
        int expectedVersion,
        EmailInboundBindingRecord updated,
        DateTimeOffset now)
    {
        organizationId = RequireOrganization(organizationId);
        bindingId = RequireId(bindingId, "bindingId");
        ArgumentNullException.ThrowIfNull(updated);
        var normalized = ValidateBinding(updated with
        {
            OrganizationId = organizationId,
            BindingId = bindingId,
            Version = expectedVersion + 1,
            UpdatedAt = now.ToUniversalTime(),
        });
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var current = ReadBinding(connection, transaction, organizationId, bindingId)
                ?? throw new EmailNotFoundException("The email inbound binding was not found.");
            if (current.Version != expectedVersion)
            {
                throw new EmailVersionConflictException();
            }

            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                UPDATE email_inbound_bindings
                SET name = $name,
                    project_id = $project,
                    workflow_id = $workflow,
                    workflow_version = $version,
                    service_identity_id = $identity,
                    mapping_json = $mapping,
                    sender_allowlist_json = $allowlist,
                    sender_auth_policy = $authPolicy,
                    max_message_bytes = $maxBytes,
                    max_messages_per_poll = $maxMessages,
                    processing_interval_seconds = $interval,
                    status = $status,
                    version = version + 1,
                    updated_at = $updatedAt
                WHERE organization_id = $organization AND binding_id = $binding
                  AND version = $expectedVersion;
                """;
            BindBinding(command, normalized);
            Add(command, "$expectedVersion", expectedVersion);
            try
            {
                if (command.ExecuteNonQuery() != 1)
                {
                    throw new EmailVersionConflictException();
                }
            }
            catch (SqliteException exception) when (IsUniqueViolation(exception))
            {
                throw new EmailConflictException(
                    "An active inbound binding or a binding with this name already exists for this connection.");
            }

            var result = ReadBinding(connection, transaction, organizationId, bindingId)!;
            transaction.Commit();
            return result;
        }
    }

    public EmailInboundBindingRecord DisableInboundBinding(
        string organizationId,
        string bindingId,
        int expectedVersion,
        DateTimeOffset now)
    {
        var current = GetInboundBinding(organizationId, bindingId)
            ?? throw new EmailNotFoundException("The email inbound binding was not found.");
        return UpdateInboundBinding(
            organizationId,
            bindingId,
            expectedVersion,
            current with
            {
                Status = EmailInboundBindingStatuses.Disabled,
                UpdatedAt = now.ToUniversalTime(),
            },
            now);
    }

    public EmailInboundCursorRecord? GetInboundCursor(string organizationId, string bindingId)
    {
        organizationId = RequireOrganization(organizationId);
        bindingId = RequireId(bindingId, "bindingId");
        lock (_gate)
        {
            using var connection = Open();
            return ReadCursor(connection, null, organizationId, bindingId);
        }
    }

    public IReadOnlyList<EmailInboundCursorRecord> ListInboundCursors(string organizationId)
    {
        organizationId = RequireOrganization(organizationId);
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"""
                SELECT {CursorColumns}
                FROM email_inbound_cursors
                WHERE organization_id = $organization
                ORDER BY binding_id;
                """;
            Add(command, "$organization", organizationId);
            using var reader = command.ExecuteReader();
            var rows = new List<EmailInboundCursorRecord>();
            while (reader.Read())
            {
                rows.Add(MapCursor(reader));
            }

            return rows;
        }
    }

    public EmailInboundCursorRecord SaveInboundCursorError(
        string organizationId,
        string bindingId,
        string connectionId,
        string mailboxKey,
        string providerCursorJson,
        int uidValidity,
        int lastUid,
        string errorCode,
        DateTimeOffset now)
    {
        organizationId = RequireOrganization(organizationId);
        bindingId = RequireId(bindingId, "bindingId");
        connectionId = RequireId(connectionId, "connectionId");
        mailboxKey = RequireMailboxKey(mailboxKey);
        providerCursorJson = NormalizeCursorJson(providerCursorJson);
        errorCode = RequireErrorCode(errorCode);
        now = now.ToUniversalTime();
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var current = ReadCursor(connection, transaction, organizationId, bindingId);
            var version = current is null ? 1 : current.Version + 1;
            if (current is null)
            {
                using var insert = connection.CreateCommand();
                insert.Transaction = transaction;
                insert.CommandText = $"""
                    INSERT INTO email_inbound_cursors ({CursorColumns})
                    VALUES ($organization, $binding, $connection, $mailbox, $cursor,
                        $uidValidity, $lastUid, $now, NULL, $error, $version, $now);
                    """;
                Add(insert, "$organization", organizationId);
                Add(insert, "$binding", bindingId);
                Add(insert, "$connection", connectionId);
                Add(insert, "$mailbox", mailboxKey);
                Add(insert, "$cursor", providerCursorJson);
                Add(insert, "$uidValidity", uidValidity);
                Add(insert, "$lastUid", lastUid);
                Add(insert, "$now", Timestamp(now));
                Add(insert, "$error", errorCode);
                Add(insert, "$version", version);
                insert.ExecuteNonQuery();
            }
            else
            {
                using var update = connection.CreateCommand();
                update.Transaction = transaction;
                update.CommandText = """
                    UPDATE email_inbound_cursors
                    SET provider_cursor_json = $cursor,
                        uid_validity = $uidValidity,
                        last_uid = $lastUid,
                        last_poll_at = $now,
                        last_error_code = $error,
                        version = version + 1,
                        updated_at = $now
                    WHERE organization_id = $organization AND binding_id = $binding;
                    """;
                Add(update, "$cursor", providerCursorJson);
                Add(update, "$uidValidity", uidValidity);
                Add(update, "$lastUid", lastUid);
                Add(update, "$now", Timestamp(now));
                Add(update, "$error", errorCode);
                Add(update, "$organization", organizationId);
                Add(update, "$binding", bindingId);
                update.ExecuteNonQuery();
            }

            var saved = ReadCursor(connection, transaction, organizationId, bindingId)!;
            transaction.Commit();
            return saved;
        }
    }

    public EmailInboundReceiptRecord? GetInboundReceipt(string organizationId, string receiptId)
    {
        organizationId = RequireOrganization(organizationId);
        receiptId = RequireId(receiptId, "receiptId");
        lock (_gate)
        {
            using var connection = Open();
            return ReadReceipt(connection, null, organizationId, receiptId);
        }
    }

    public EmailInboundReceiptRecord? FindLatestInboundReceiptByIdentity(
        string organizationId,
        string connectionId,
        string mailboxKey,
        string providerMessageId)
    {
        organizationId = RequireOrganization(organizationId);
        connectionId = RequireId(connectionId, "connectionId");
        mailboxKey = RequireMailboxKey(mailboxKey);
        if (string.IsNullOrWhiteSpace(providerMessageId) || providerMessageId.Length > 512)
        {
            return null;
        }

        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"""
                SELECT {ReceiptColumns}
                FROM email_inbound_receipts
                WHERE organization_id = $organization
                  AND connection_id = $connection
                  AND mailbox_key = $mailbox
                  AND provider_message_id = $message
                ORDER BY received_at DESC, receipt_id DESC
                LIMIT 1;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$connection", connectionId);
            Add(command, "$mailbox", mailboxKey);
            Add(command, "$message", providerMessageId.Trim());
            using var reader = command.ExecuteReader();
            return reader.Read() ? MapReceipt(reader) : null;
        }
    }

    public EmailInboundReceiptRecord? FindLatestInboundReceiptByRfc(
        string organizationId,
        string connectionId,
        string rfcMessageId,
        string payloadHash)
    {
        organizationId = RequireOrganization(organizationId);
        connectionId = RequireId(connectionId, "connectionId");
        if (string.IsNullOrWhiteSpace(rfcMessageId) || rfcMessageId.Length > 512)
        {
            return null;
        }

        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"""
                SELECT {ReceiptColumns}
                FROM email_inbound_receipts
                WHERE organization_id = $organization
                  AND connection_id = $connection
                  AND rfc_message_id = $rfc
                ORDER BY CASE WHEN payload_hash = $hash THEN 0 ELSE 1 END,
                         received_at DESC, receipt_id DESC
                LIMIT 1;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$connection", connectionId);
            Add(command, "$rfc", rfcMessageId.Trim());
            Add(command, "$hash", payloadHash);
            using var reader = command.ExecuteReader();
            return reader.Read() ? MapReceipt(reader) : null;
        }
    }

    public IReadOnlyList<EmailInboundReceiptRecord> ListInboundReceipts(
        string organizationId,
        string? bindingId = null,
        string? status = null,
        int limit = 50)
    {
        organizationId = RequireOrganization(organizationId);
        if (status is not null && !EmailInboundReceiptStatuses.IsValid(status))
        {
            throw new EmailValidationException("receipt status is not valid.");
        }

        limit = Math.Clamp(limit, 1, 100);
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"""
                SELECT {ReceiptColumns}
                FROM email_inbound_receipts
                WHERE organization_id = $organization
                  AND ($binding IS NULL OR binding_id = $binding)
                  AND ($status IS NULL OR status = $status)
                ORDER BY received_at DESC, receipt_id DESC
                LIMIT $limit;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$binding", string.IsNullOrWhiteSpace(bindingId) ? null : bindingId);
            Add(command, "$status", status);
            Add(command, "$limit", limit);
            using var reader = command.ExecuteReader();
            var rows = new List<EmailInboundReceiptRecord>();
            while (reader.Read())
            {
                rows.Add(MapReceipt(reader));
            }

            return rows;
        }
    }

    public IReadOnlyList<EmailInboundReceiptRecord> ListInboundQuarantine(
        string organizationId,
        int limit = 50) =>
        ListInboundReceipts(
            organizationId,
            status: EmailInboundReceiptStatuses.Quarantined,
            limit: limit);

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

    public EmailSentSuppressionRecord GetSentSuppression(string organizationId, string connectionId)
    {
        organizationId = RequireOrganization(organizationId);
        connectionId = RequireId(connectionId, "connectionId");
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT sent_marker, provider_message_id, provider_thread_id, rfc_message_id
                FROM email_send_outbox
                WHERE organization_id = $organization
                  AND connection_id = $connection
                  AND status IN ('succeeded', 'unknown');
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$connection", connectionId);
            var markers = new HashSet<string>(StringComparer.Ordinal);
            var messages = new HashSet<string>(StringComparer.Ordinal);
            var threads = new HashSet<string>(StringComparer.Ordinal);
            var rfcIds = new HashSet<string>(StringComparer.Ordinal);
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                markers.Add(reader.GetString(0));
                AddOptional(reader, 1, messages);
                AddOptional(reader, 2, threads);
                AddOptional(reader, 3, rfcIds);
            }

            return new EmailSentSuppressionRecord(markers, messages, threads, rfcIds);
        }
    }

    public EmailInboundCommitResult CommitInboundPoll(
        string organizationId,
        EmailInboundBindingRecord binding,
        string mailboxKey,
        string providerCursorJson,
        int uidValidity,
        int lastUid,
        IReadOnlyList<EmailInboundReceiptRecord> receipts,
        IReadOnlyList<EmailTriggerJobRecord> triggers,
        DateTimeOffset now)
    {
        organizationId = RequireOrganization(organizationId);
        ArgumentNullException.ThrowIfNull(binding);
        ArgumentNullException.ThrowIfNull(receipts);
        ArgumentNullException.ThrowIfNull(triggers);
        mailboxKey = RequireMailboxKey(mailboxKey);
        providerCursorJson = NormalizeCursorJson(providerCursorJson);
        now = now.ToUniversalTime();
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            foreach (var receipt in receipts)
            {
                ValidateReceipt(receipt, organizationId);
                InsertReceipt(connection, transaction, receipt);
            }

            foreach (var trigger in triggers)
            {
                ValidateTrigger(trigger, organizationId);
                InsertTrigger(connection, transaction, trigger);
            }

            UpsertCursorSuccess(
                connection, transaction, organizationId, binding, mailboxKey,
                providerCursorJson, uidValidity, lastUid, now);
            transaction.Commit();
            return new EmailInboundCommitResult(
                receipts.Count,
                triggers.Count,
                ReadCursor(connection, null, organizationId, binding.BindingId));
        }
    }

    public EmailInboundCommitResult RecordInboundRelease(
        string organizationId,
        EmailInboundReceiptRecord releasedReceipt,
        EmailTriggerJobRecord trigger,
        DateTimeOffset now)
    {
        organizationId = RequireOrganization(organizationId);
        ArgumentNullException.ThrowIfNull(releasedReceipt);
        ArgumentNullException.ThrowIfNull(trigger);
        ValidateReceipt(releasedReceipt, organizationId);
        now = now.ToUniversalTime();
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var current = ReadReceipt(connection, transaction, organizationId, releasedReceipt.ReceiptId)
                ?? throw new EmailNotFoundException("The email inbound receipt was not found.");
            if (!string.Equals(current.Status, EmailInboundReceiptStatuses.Quarantined, StringComparison.Ordinal))
            {
                throw new EmailStateException(
                    "email.inbound.not_quarantined",
                    "Only a quarantined receipt can be released.");
            }

            ValidateTrigger(trigger, organizationId);
            InsertTrigger(connection, transaction, trigger);
            using (var update = connection.CreateCommand())
            {
                update.Transaction = transaction;
                update.CommandText = """
                    UPDATE email_inbound_receipts
                    SET status = 'accepted',
                        reason_code = NULL,
                        trigger_id = $trigger,
                        rfc_message_id = $rfc,
                        payload_hash = $hash,
                        sender_auth_result = $authResult,
                        sender_auth_evidence = $authEvidence,
                        review_note = $note,
                        reviewed_by_user_id = $reviewedBy,
                        reviewed_at = $now
                    WHERE organization_id = $organization AND receipt_id = $receipt
                      AND status = 'quarantined';
                    """;
                Add(update, "$trigger", trigger.TriggerId);
                Add(update, "$rfc", releasedReceipt.RfcMessageId);
                Add(update, "$hash", releasedReceipt.PayloadHash);
                Add(update, "$authResult", releasedReceipt.SenderAuthResult);
                Add(update, "$authEvidence", releasedReceipt.SenderAuthEvidence);
                Add(update, "$note", NormalizeReviewNote(releasedReceipt.ReviewNote));
                Add(update, "$reviewedBy", RequireId(releasedReceipt.ReviewedByUserId!, "reviewedByUserId"));
                Add(update, "$now", Timestamp(now));
                Add(update, "$organization", organizationId);
                Add(update, "$receipt", releasedReceipt.ReceiptId);
                if (update.ExecuteNonQuery() != 1)
                {
                    throw new EmailVersionConflictException();
                }
            }

            transaction.Commit();
            return new EmailInboundCommitResult(
                1,
                1,
                Cursor: null,
                Receipt: ReadInboundReceipt(connection, organizationId, releasedReceipt.ReceiptId)!,
                Trigger: ReadTrigger(connection, null, organizationId, trigger.TriggerId)!);
        }
    }

    public EmailInboundReceiptRecord RejectInboundReceipt(
        string organizationId,
        string receiptId,
        string reviewedByUserId,
        string? reviewNote,
        DateTimeOffset now)
    {
        organizationId = RequireOrganization(organizationId);
        receiptId = RequireId(receiptId, "receiptId");
        reviewedByUserId = RequireId(reviewedByUserId, "reviewedByUserId");
        reviewNote = NormalizeReviewNote(reviewNote);
        now = now.ToUniversalTime();
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var current = ReadReceipt(connection, transaction, organizationId, receiptId)
                ?? throw new EmailNotFoundException("The email inbound receipt was not found.");
            if (!string.Equals(current.Status, EmailInboundReceiptStatuses.Quarantined, StringComparison.Ordinal))
            {
                throw new EmailStateException(
                    "email.inbound.not_quarantined",
                    "Only a quarantined receipt can be rejected.");
            }

            using var update = connection.CreateCommand();
            update.Transaction = transaction;
            update.CommandText = """
                UPDATE email_inbound_receipts
                SET status = 'rejected',
                    reason_code = 'human.rejected',
                    review_note = $note,
                    reviewed_by_user_id = $reviewedBy,
                    reviewed_at = $now
                WHERE organization_id = $organization AND receipt_id = $receipt
                  AND status = 'quarantined';
                """;
            Add(update, "$note", reviewNote);
            Add(update, "$reviewedBy", reviewedByUserId);
            Add(update, "$now", Timestamp(now));
            Add(update, "$organization", organizationId);
            Add(update, "$receipt", receiptId);
            if (update.ExecuteNonQuery() != 1)
            {
                throw new EmailVersionConflictException();
            }

            var result = ReadReceipt(connection, transaction, organizationId, receiptId)!;
            transaction.Commit();
            return result;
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

    private static EmailInboundBindingRecord ValidateBinding(EmailInboundBindingRecord binding)
    {
        var organizationId = RequireOrganization(binding.OrganizationId);
        var bindingId = RequireId(binding.BindingId, "bindingId");
        var connectionId = RequireId(binding.ConnectionId, "connectionId");
        var projectId = RequireId(binding.ProjectId, "projectId");
        var workflowId = RequireId(binding.WorkflowId, "workflowId");
        var serviceIdentityId = RequireId(binding.ServiceIdentityId, "serviceIdentityId");
        var name = EmailValidation.NormalizeName(binding.Name);
        var workflowVersion = (binding.WorkflowVersion ?? string.Empty).Trim();
        if (workflowVersion.Length is < 1 or > 64
            || workflowVersion.Any(character => !char.IsAsciiLetterOrDigit(character)
                && character is not ('.' or '-' or '_' or '+')))
        {
            throw new EmailValidationException("workflowVersion must be a bounded safe version.");
        }

        var mapping = binding.MappingJson?.Trim() ?? string.Empty;
        if (mapping.Length < 3 || System.Text.Encoding.UTF8.GetByteCount(mapping) > EmailInboundLimits.MaxMappingBytes)
        {
            throw new EmailValidationException("mappingJson must be bounded JSON.");
        }

        try
        {
            using var document = JsonDocument.Parse(mapping);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                throw new EmailValidationException("mappingJson must be a JSON object.");
            }
        }
        catch (JsonException)
        {
            throw new EmailValidationException("mappingJson must be valid JSON.");
        }

        if (!EmailInboundModelValidation.TryValidateAllowlist(
                binding.SenderAllowlistJson, out var allowlistJson))
        {
            throw new EmailValidationException(
                "senderAllowlistJson must contain 1 to 50 unique addresses or domains.");
        }

        var policy = (binding.SenderAuthPolicy ?? string.Empty).Trim().ToLowerInvariant();
        if (policy is not ("provider_authenticated" or "trusted_relay" or "spf_dkim_dmarc"))
        {
            throw new EmailValidationException(
                "senderAuthPolicy must be provider_authenticated, trusted_relay or spf_dkim_dmarc.");
        }

        if (binding.MaxMessageBytes is < EmailInboundLimits.MinMessageBytes
            or > EmailInboundLimits.MaxMessageBytes)
        {
            throw new EmailValidationException("maxMessageBytes must be between 262144 and 1048576.");
        }

        if (binding.MaxMessagesPerPoll is < 1 or > EmailInboundLimits.MaxMessagesPerPoll)
        {
            throw new EmailValidationException("maxMessagesPerPoll must be between 1 and 50.");
        }

        if (binding.ProcessingIntervalSeconds is < EmailInboundLimits.MinPollIntervalSeconds
            or > EmailInboundLimits.MaxPollIntervalSeconds)
        {
            throw new EmailValidationException("processingIntervalSeconds must be between 60 and 3600.");
        }

        var status = (binding.Status ?? string.Empty).Trim().ToLowerInvariant();
        if (!EmailInboundBindingStatuses.IsValid(status))
        {
            throw new EmailValidationException("status must be active or disabled.");
        }

        return binding with
        {
            OrganizationId = organizationId,
            BindingId = bindingId,
            ConnectionId = connectionId,
            ProjectId = projectId,
            WorkflowId = workflowId,
            WorkflowVersion = workflowVersion,
            ServiceIdentityId = serviceIdentityId,
            Name = name,
            MappingJson = mapping,
            SenderAllowlistJson = allowlistJson,
            SenderAuthPolicy = policy,
            Status = status,
            Version = binding.Version < 1 ? 1 : binding.Version,
            CreatedAt = binding.CreatedAt.ToUniversalTime(),
            UpdatedAt = binding.UpdatedAt.ToUniversalTime(),
        };
    }

    private static void ValidateReceipt(EmailInboundReceiptRecord receipt, string organizationId)
    {
        if (!string.Equals(receipt.OrganizationId, organizationId, StringComparison.Ordinal))
        {
            throw new EmailValidationException("The receipt organization does not match.");
        }

        _ = RequireId(receipt.ReceiptId, "receiptId");
        _ = RequireId(receipt.ConnectionId, "connectionId");
        _ = RequireId(receipt.BindingId, "bindingId");
        _ = RequireMailboxKey(receipt.MailboxKey);
        if (string.IsNullOrWhiteSpace(receipt.ProviderMessageId)
            || receipt.ProviderMessageId.Length > 512
            || receipt.ProviderMessageId.Any(char.IsControl))
        {
            throw new EmailValidationException("providerMessageId is not valid.");
        }

        if (receipt.PayloadHash.Length != 64
            || receipt.PayloadHash.Any(character => !char.IsAsciiHexDigit(character)))
        {
            throw new EmailValidationException("payloadHash must be 64 hex characters.");
        }

        if (!EmailInboundSenderAuthResults.IsValid(receipt.SenderAuthResult)
            || !EmailInboundReceiptStatuses.IsValid(receipt.Status))
        {
            throw new EmailValidationException("The receipt status or sender authentication result is not valid.");
        }

        if (string.IsNullOrWhiteSpace(receipt.SenderAuthEvidence)
            || receipt.SenderAuthEvidence.Length > 128
            || receipt.SenderAuthEvidence.Any(char.IsControl))
        {
            throw new EmailValidationException("senderAuthEvidence is not valid.");
        }
    }

    private static void ValidateTrigger(EmailTriggerJobRecord trigger, string organizationId)
    {
        if (!string.Equals(trigger.OrganizationId, organizationId, StringComparison.Ordinal))
        {
            throw new EmailValidationException("The trigger organization does not match.");
        }

        _ = RequireId(trigger.TriggerId, "triggerId");
        _ = RequireId(trigger.ReceiptId, "receiptId");
        _ = RequireId(trigger.BindingId, "bindingId");
        _ = RequireId(trigger.ProjectId, "projectId");
        _ = RequireId(trigger.WorkflowId, "workflowId");
        _ = RequireId(trigger.ServiceIdentityId, "serviceIdentityId");
        if (trigger.RequestKey.Length is < 1 or > 200 || trigger.RequestKey.Any(char.IsControl))
        {
            throw new EmailValidationException("requestKey is not valid.");
        }

        if (trigger.MappedInputsJson.Length > EmailInboundLimits.MaxMappingBytes)
        {
            throw new EmailValidationException("mappedInputsJson is too large.");
        }

        if (!EmailTriggerStatuses.IsValid(trigger.Status)
            || trigger.MaxAttempts is < 1 or > EmailInboundLimits.MaxTriggerAttempts
            || trigger.Attempts < 0)
        {
            throw new EmailValidationException("The trigger job is not valid.");
        }
    }

    private static void BindBinding(SqliteCommand command, EmailInboundBindingRecord binding)
    {
        Add(command, "$organization", binding.OrganizationId);
        Add(command, "$binding", binding.BindingId);
        Add(command, "$connection", binding.ConnectionId);
        Add(command, "$name", binding.Name);
        Add(command, "$project", binding.ProjectId);
        Add(command, "$workflow", binding.WorkflowId);
        Add(command, "$version", binding.WorkflowVersion);
        Add(command, "$identity", binding.ServiceIdentityId);
        Add(command, "$mapping", binding.MappingJson);
        Add(command, "$allowlist", binding.SenderAllowlistJson);
        Add(command, "$authPolicy", binding.SenderAuthPolicy);
        Add(command, "$maxBytes", binding.MaxMessageBytes);
        Add(command, "$maxMessages", binding.MaxMessagesPerPoll);
        Add(command, "$interval", binding.ProcessingIntervalSeconds);
        Add(command, "$status", binding.Status);
        Add(command, "$versionNumber", binding.Version);
        Add(command, "$createdAt", Timestamp(binding.CreatedAt));
        Add(command, "$updatedAt", Timestamp(binding.UpdatedAt));
    }

    private static void BindReceipt(SqliteCommand command, EmailInboundReceiptRecord receipt)
    {
        Add(command, "$organization", receipt.OrganizationId);
        Add(command, "$receipt", receipt.ReceiptId);
        Add(command, "$connection", receipt.ConnectionId);
        Add(command, "$binding", receipt.BindingId);
        Add(command, "$mailbox", receipt.MailboxKey);
        Add(command, "$message", receipt.ProviderMessageId);
        Add(command, "$rfc", receipt.RfcMessageId);
        Add(command, "$hash", receipt.PayloadHash);
        Add(command, "$auth", receipt.SenderAuthResult);
        Add(command, "$evidence", receipt.SenderAuthEvidence);
        Add(command, "$status", receipt.Status);
        Add(command, "$reason", receipt.ReasonCode);
        Add(command, "$trigger", receipt.TriggerId);
        Add(command, "$note", receipt.ReviewNote);
        Add(command, "$reviewedBy", receipt.ReviewedByUserId);
        Add(command, "$reviewedAt", receipt.ReviewedAt is null ? null : Timestamp(receipt.ReviewedAt.Value));
        Add(command, "$receivedAt", Timestamp(receipt.ReceivedAt));
        Add(command, "$expiresAt", Timestamp(receipt.ExpiresAt));
    }

    private static void BindTrigger(SqliteCommand command, EmailTriggerJobRecord trigger)
    {
        Add(command, "$organization", trigger.OrganizationId);
        Add(command, "$trigger", trigger.TriggerId);
        Add(command, "$receipt", trigger.ReceiptId);
        Add(command, "$binding", trigger.BindingId);
        Add(command, "$project", trigger.ProjectId);
        Add(command, "$workflow", trigger.WorkflowId);
        Add(command, "$workflowVersion", trigger.WorkflowVersion);
        Add(command, "$identity", trigger.ServiceIdentityId);
        Add(command, "$requestKey", trigger.RequestKey);
        Add(command, "$mapped", trigger.MappedInputsJson);
        Add(command, "$status", trigger.Status);
        Add(command, "$attempts", trigger.Attempts);
        Add(command, "$maxAttempts", trigger.MaxAttempts);
        Add(command, "$owner", trigger.LeaseOwner);
        Add(command, "$lease", trigger.LeaseExpiresAt is null ? null : Timestamp(trigger.LeaseExpiresAt.Value));
        Add(command, "$next", Timestamp(trigger.NextAttemptAt));
        Add(command, "$run", trigger.RunId);
        Add(command, "$code", trigger.LastErrorCode);
        Add(command, "$error", trigger.LastError);
        Add(command, "$createdAt", Timestamp(trigger.CreatedAt));
        Add(command, "$updatedAt", Timestamp(trigger.UpdatedAt));
        Add(command, "$completedAt", trigger.CompletedAt is null ? null : Timestamp(trigger.CompletedAt.Value));
        Add(command, "$expiresAt", Timestamp(trigger.ExpiresAt));
    }

    private static void InsertReceipt(
        SqliteConnection connection,
        SqliteTransaction transaction,
        EmailInboundReceiptRecord receipt)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            INSERT INTO email_inbound_receipts ({ReceiptColumns})
            VALUES ($organization, $receipt, $connection, $binding, $mailbox, $message,
                $rfc, $hash, $auth, $evidence, $status, $reason, $trigger, $note,
                $reviewedBy, $reviewedAt, $receivedAt, $expiresAt);
            """;
        BindReceipt(command, receipt);
        command.ExecuteNonQuery();
    }

    private static void InsertTrigger(
        SqliteConnection connection,
        SqliteTransaction transaction,
        EmailTriggerJobRecord trigger)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            INSERT INTO email_trigger_jobs ({TriggerColumns})
            VALUES ($organization, $trigger, $receipt, $binding, $project, $workflow,
                $workflowVersion, $identity, $requestKey, $mapped, $status, $attempts,
                $maxAttempts, $owner, $lease, $next, $run, $code, $error, $createdAt,
                $updatedAt, $completedAt, $expiresAt);
            """;
        BindTrigger(command, trigger);
        try
        {
            command.ExecuteNonQuery();
        }
        catch (SqliteException exception) when (IsUniqueViolation(exception))
        {
            throw new EmailConflictException("An inbound trigger with this request key already exists.");
        }
    }

    private static void UpsertCursorSuccess(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string organizationId,
        EmailInboundBindingRecord binding,
        string mailboxKey,
        string providerCursorJson,
        int uidValidity,
        int lastUid,
        DateTimeOffset now)
    {
        var current = ReadCursor(connection, transaction, organizationId, binding.BindingId);
        if (current is null)
        {
            using var insert = connection.CreateCommand();
            insert.Transaction = transaction;
            insert.CommandText = $"""
                INSERT INTO email_inbound_cursors ({CursorColumns})
                VALUES ($organization, $binding, $connection, $mailbox, $cursor,
                    $uidValidity, $lastUid, $now, $now, NULL, 1, $now);
                """;
            Add(insert, "$organization", organizationId);
            Add(insert, "$binding", binding.BindingId);
            Add(insert, "$connection", binding.ConnectionId);
            Add(insert, "$mailbox", mailboxKey);
            Add(insert, "$cursor", providerCursorJson);
            Add(insert, "$uidValidity", uidValidity);
            Add(insert, "$lastUid", lastUid);
            Add(insert, "$now", Timestamp(now));
            insert.ExecuteNonQuery();
            return;
        }

        using var update = connection.CreateCommand();
        update.Transaction = transaction;
        update.CommandText = """
            UPDATE email_inbound_cursors
            SET provider_cursor_json = $cursor,
                uid_validity = $uidValidity,
                last_uid = $lastUid,
                last_poll_at = $now,
                last_success_at = $now,
                last_error_code = NULL,
                version = version + 1,
                updated_at = $now
            WHERE organization_id = $organization AND binding_id = $binding;
            """;
        Add(update, "$cursor", providerCursorJson);
        Add(update, "$uidValidity", uidValidity);
        Add(update, "$lastUid", lastUid);
        Add(update, "$now", Timestamp(now));
        Add(update, "$organization", organizationId);
        Add(update, "$binding", binding.BindingId);
        update.ExecuteNonQuery();
    }

    private static EmailInboundBindingRecord? ReadBinding(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId,
        string bindingId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            SELECT {BindingColumns}
            FROM email_inbound_bindings
            WHERE organization_id = $organization AND binding_id = $binding;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$binding", bindingId);
        using var reader = command.ExecuteReader();
        return reader.Read() ? MapBinding(reader) : null;
    }

    private static EmailInboundCursorRecord? ReadCursor(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId,
        string bindingId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            SELECT {CursorColumns}
            FROM email_inbound_cursors
            WHERE organization_id = $organization AND binding_id = $binding;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$binding", bindingId);
        using var reader = command.ExecuteReader();
        return reader.Read() ? MapCursor(reader) : null;
    }

    private static EmailInboundReceiptRecord ReadInboundReceipt(
        SqliteConnection connection,
        string organizationId,
        string receiptId) =>
        ReadReceipt(connection, null, organizationId, receiptId)!;

    private static EmailInboundReceiptRecord? ReadReceipt(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId,
        string receiptId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            SELECT {ReceiptColumns}
            FROM email_inbound_receipts
            WHERE organization_id = $organization AND receipt_id = $receipt;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$receipt", receiptId);
        using var reader = command.ExecuteReader();
        return reader.Read() ? MapReceipt(reader) : null;
    }

    private static EmailTriggerJobRecord? ReadTrigger(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId,
        string triggerId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            SELECT {TriggerColumns}
            FROM email_trigger_jobs
            WHERE organization_id = $organization AND trigger_id = $trigger;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$trigger", triggerId);
        using var reader = command.ExecuteReader();
        return reader.Read() ? MapTrigger(reader) : null;
    }

    private static EmailInboundBindingRecord MapBinding(SqliteDataReader reader) =>
        new(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetString(3),
            reader.GetString(4),
            reader.GetString(5),
            reader.GetString(6),
            reader.GetString(7),
            reader.GetString(8),
            reader.GetString(9),
            reader.GetString(10),
            reader.GetInt32(11),
            reader.GetInt32(12),
            reader.GetInt32(13),
            reader.GetString(14),
            reader.GetInt32(15),
            ParseTimestamp(reader.GetString(16)),
            ParseTimestamp(reader.GetString(17)));

    private static EmailInboundCursorRecord MapCursor(SqliteDataReader reader) =>
        new(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetString(3),
            reader.GetString(4),
            reader.GetInt32(5),
            reader.GetInt32(6),
            reader.IsDBNull(7) ? null : ParseTimestamp(reader.GetString(7)),
            reader.IsDBNull(8) ? null : ParseTimestamp(reader.GetString(8)),
            reader.IsDBNull(9) ? null : reader.GetString(9),
            reader.GetInt32(10),
            ParseTimestamp(reader.GetString(11)));

    private static EmailInboundReceiptRecord MapReceipt(SqliteDataReader reader) =>
        new(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetString(3),
            reader.GetString(4),
            reader.GetString(5),
            reader.IsDBNull(6) ? null : reader.GetString(6),
            reader.GetString(7),
            reader.GetString(8),
            reader.GetString(9),
            reader.GetString(10),
            reader.IsDBNull(11) ? null : reader.GetString(11),
            reader.IsDBNull(12) ? null : reader.GetString(12),
            reader.IsDBNull(13) ? null : reader.GetString(13),
            reader.IsDBNull(14) ? null : reader.GetString(14),
            reader.IsDBNull(15) ? null : ParseTimestamp(reader.GetString(15)),
            ParseTimestamp(reader.GetString(16)),
            ParseTimestamp(reader.GetString(17)));

    private static EmailTriggerJobRecord MapTrigger(SqliteDataReader reader) =>
        new(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetString(3),
            reader.GetString(4),
            reader.GetString(5),
            reader.GetString(6),
            reader.GetString(7),
            reader.GetString(8),
            reader.GetString(9),
            reader.GetString(10),
            reader.GetInt32(11),
            reader.GetInt32(12),
            reader.IsDBNull(13) ? null : reader.GetString(13),
            reader.IsDBNull(14) ? null : ParseTimestamp(reader.GetString(14)),
            ParseTimestamp(reader.GetString(15)),
            reader.IsDBNull(16) ? null : reader.GetString(16),
            reader.IsDBNull(17) ? null : reader.GetString(17),
            reader.IsDBNull(18) ? null : reader.GetString(18),
            ParseTimestamp(reader.GetString(19)),
            ParseTimestamp(reader.GetString(20)),
            reader.IsDBNull(21) ? null : ParseTimestamp(reader.GetString(21)),
            ParseTimestamp(reader.GetString(22)));

    private static void AddOptional(SqliteDataReader reader, int index, HashSet<string> target)
    {
        if (!reader.IsDBNull(index))
        {
            var value = reader.GetString(index);
            if (!string.IsNullOrWhiteSpace(value))
            {
                target.Add(value);
            }
        }
    }

    private static string RequireMailboxKey(string? value)
    {
        var key = (value ?? string.Empty).Trim();
        if (key.Length is < 1 or > 256 || key.Any(char.IsControl))
        {
            throw new EmailValidationException("mailboxKey must be bounded printable text.");
        }

        return key;
    }

    private static string NormalizeCursorJson(string? value)
    {
        var json = string.IsNullOrWhiteSpace(value) ? "{}" : value.Trim();
        if (json.Length > 8192)
        {
            throw new EmailValidationException("providerCursorJson is too large.");
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                throw new EmailValidationException("providerCursorJson must be a JSON object.");
            }
        }
        catch (JsonException)
        {
            throw new EmailValidationException("providerCursorJson must be valid JSON.");
        }

        return json;
    }

    private static string? NormalizeReviewNote(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var note = value.Trim();
        if (note.Length > 500 || note.Any(character => char.IsControl(character) && character != '\t'))
        {
            throw new EmailValidationException("reviewNote must be bounded printable text.");
        }

        return note;
    }
}

public sealed record EmailInboundCommitResult(
    int ReceiptCount,
    int TriggerCount,
    EmailInboundCursorRecord? Cursor,
    EmailInboundReceiptRecord? Receipt = null,
    EmailTriggerJobRecord? Trigger = null);

public static class EmailInboundModelValidation
{
    private static readonly System.Text.RegularExpressions.Regex AddressPattern = new(
        "^[a-z0-9.!#$%&'*+/=?^_`{|}~-]+@[a-z0-9.-]+\\.[a-z]{2,}$",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    private static readonly System.Text.RegularExpressions.Regex DomainPattern = new(
        "^[a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?(\\.[a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?)+$",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    public static bool TryValidateAllowlist(string? json, out string normalized)
    {
        normalized = "[]";
        if (string.IsNullOrWhiteSpace(json))
        {
            return false;
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Array)
            {
                return false;
            }

            var entries = new List<string>();
            foreach (var item in document.RootElement.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String)
                {
                    return false;
                }

                var raw = (item.GetString() ?? string.Empty).Trim().ToLowerInvariant();
                if (raw.StartsWith('@'))
                {
                    raw = raw[1..];
                }

                if (raw.Length is < 3 or > 254
                    || raw.Any(character => char.IsControl(character) || char.IsWhiteSpace(character)))
                {
                    return false;
                }

                if (raw.Contains('@'))
                {
                    if (!AddressPattern.IsMatch(raw))
                    {
                        return false;
                    }
                }
                else if (!DomainPattern.IsMatch(raw))
                {
                    return false;
                }

                if (!entries.Contains(raw, StringComparer.Ordinal))
                {
                    entries.Add(raw);
                }
            }

            if (entries.Count is < 1 or > EmailInboundLimits.MaxAllowlistEntries)
            {
                return false;
            }

            normalized = JsonSerializer.Serialize(entries);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    public static bool AllowlistMatches(string allowlistJson, string senderAddress)
    {
        var sender = (senderAddress ?? string.Empty).Trim().ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(sender) || !sender.Contains('@'))
        {
            return false;
        }

        var domain = sender[(sender.LastIndexOf('@') + 1)..];
        try
        {
            var entries = JsonSerializer.Deserialize<List<string>>(allowlistJson) ?? [];
            return entries.Any(entry =>
                string.Equals(entry, sender, StringComparison.Ordinal)
                || string.Equals(entry, domain, StringComparison.Ordinal));
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
