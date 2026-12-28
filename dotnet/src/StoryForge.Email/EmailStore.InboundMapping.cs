using Microsoft.Data.Sqlite;

namespace StoryForge.Email;

public sealed partial class EmailStore
{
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
}
