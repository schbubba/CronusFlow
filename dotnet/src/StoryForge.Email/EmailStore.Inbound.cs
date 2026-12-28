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
}
