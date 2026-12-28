namespace StoryForge.Email;

public sealed partial class EmailStore
{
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
}
