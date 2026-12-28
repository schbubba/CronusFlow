using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace StoryForge.Webhooks;

public sealed partial class WebhookStore
{
    private static void InsertInboundReceipt(
        SqliteConnection connection,
        SqliteTransaction transaction,
        WebhookInboundReceiptRecord record)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO webhook_inbound_receipts (
                receipt_id, organization_id, endpoint_id, event_id, status,
                reason_code, payload_hash, payload_bytes, trigger_id,
                received_at, expires_at)
            VALUES (
                $receipt, $organization, $endpoint, $event, $status,
                $reason, $hash, $bytes, $trigger,
                $received, $expires);
            """;
        Add(command, "$receipt", record.ReceiptId);
        Add(command, "$organization", record.OrganizationId);
        Add(command, "$endpoint", record.EndpointId);
        Add(command, "$event", record.EventId);
        Add(command, "$status", record.Status);
        Add(command, "$reason", record.ReasonCode);
        Add(command, "$hash", record.PayloadHash);
        Add(command, "$bytes", record.PayloadBytes);
        Add(command, "$trigger", record.TriggerId);
        Add(command, "$received", Timestamp(record.ReceivedAt));
        Add(command, "$expires", Timestamp(record.ExpiresAt));
        command.ExecuteNonQuery();
    }

    private static void InsertInboundTrigger(
        SqliteConnection connection,
        SqliteTransaction transaction,
        WebhookInboundTriggerRecord record)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO webhook_inbound_triggers (
                trigger_id, organization_id, endpoint_id, receipt_id, event_id,
                request_key, project_id, workflow_id, workflow_version,
                service_identity_id, mapped_inputs_json, status, attempts,
                lease_owner, lease_expires_at, next_attempt_at, last_error_code,
                last_error, run_id, created_at, updated_at, completed_at, expires_at)
            VALUES (
                $trigger, $organization, $endpoint, $receipt, $event,
                $requestKey, $project, $workflow, $version,
                $service, $inputs, $status, $attempts,
                $leaseOwner, $leaseExpires, $next, $errorCode,
                $error, $run, $created, $updated, $completed, $expires);
            """;
        AddInboundTriggerParameters(command, record);
        command.ExecuteNonQuery();
    }

    private static void AddInboundTriggerParameters(
        SqliteCommand command,
        WebhookInboundTriggerRecord record)
    {
        Add(command, "$trigger", record.TriggerId);
        Add(command, "$organization", record.OrganizationId);
        Add(command, "$endpoint", record.EndpointId);
        Add(command, "$receipt", record.ReceiptId);
        Add(command, "$event", record.EventId);
        Add(command, "$requestKey", record.RequestKey);
        Add(command, "$project", record.ProjectId);
        Add(command, "$workflow", record.WorkflowId);
        Add(command, "$version", record.WorkflowVersion);
        Add(command, "$service", record.ServiceIdentityId);
        Add(command, "$inputs", record.MappedInputsJson);
        Add(command, "$status", record.Status);
        Add(command, "$attempts", record.Attempts);
        Add(command, "$leaseOwner", record.LeaseOwner);
        Add(command, "$leaseExpires", record.LeaseExpiresAt is null
            ? null
            : Timestamp(record.LeaseExpiresAt.Value));
        Add(command, "$next", Timestamp(record.NextAttemptAt));
        Add(command, "$errorCode", record.LastErrorCode);
        Add(command, "$error", record.LastError);
        Add(command, "$run", record.RunId);
        Add(command, "$created", Timestamp(record.CreatedAt));
        Add(command, "$updated", Timestamp(record.UpdatedAt));
        Add(command, "$completed", record.CompletedAt is null
            ? null
            : Timestamp(record.CompletedAt.Value));
        Add(command, "$expires", Timestamp(record.ExpiresAt));
    }

    private static WebhookInboundReceiptRecord? ReadInboundReceipt(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId,
        string receiptId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            SELECT {ReceiptColumns}
            FROM webhook_inbound_receipts
            WHERE organization_id = $organization AND receipt_id = $receipt;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$receipt", receiptId);
        using var reader = command.ExecuteReader();
        return reader.Read() ? MapInboundReceipt(reader) : null;
    }

    private static WebhookInboundReceiptRecord? ReadAcceptedInboundReceipt(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string organizationId,
        string endpointId,
        string eventId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            SELECT {ReceiptColumns}
            FROM webhook_inbound_receipts
            WHERE organization_id = $organization
              AND endpoint_id = $endpoint
              AND event_id = $event
              AND status = 'accepted';
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$endpoint", endpointId);
        Add(command, "$event", eventId);
        using var reader = command.ExecuteReader();
        return reader.Read() ? MapInboundReceipt(reader) : null;
    }

    private static WebhookInboundTriggerRecord? ReadInboundTrigger(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId,
        string triggerId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            SELECT {TriggerColumns}
            FROM webhook_inbound_triggers
            WHERE organization_id = $organization AND trigger_id = $trigger;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$trigger", triggerId);
        using var reader = command.ExecuteReader();
        return reader.Read() ? MapInboundTrigger(reader) : null;
    }

    private static WebhookInboundAcceptResult? ResolveExistingInbound(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string organizationId,
        string endpointId,
        string eventId,
        string payloadHash,
        int payloadBytes,
        DateTimeOffset nowUtc,
        DateTimeOffset expiresUtc)
    {
        var existing = ReadAcceptedInboundReceipt(
            connection, transaction, organizationId, endpointId, eventId);
        if (existing is null)
        {
            return null;
        }

        var existingTrigger = existing.TriggerId is null
            ? null
            : ReadInboundTrigger(
                connection, transaction, organizationId, existing.TriggerId);
        var duplicate = string.Equals(
            existing.PayloadHash, payloadHash, StringComparison.Ordinal);
        var receipt = new WebhookInboundReceiptRecord(
            WebhookIds.NewInboundReceiptId(),
            organizationId,
            endpointId,
            eventId,
            duplicate
                ? WebhookInboundReceiptStatuses.Duplicate
                : WebhookInboundReceiptStatuses.Rejected,
            duplicate ? null : WebhookInboundReasons.EventConflict,
            payloadHash,
            payloadBytes,
            duplicate ? existing.TriggerId : null,
            nowUtc,
            expiresUtc);
        InsertInboundReceipt(connection, transaction, receipt);
        return new WebhookInboundAcceptResult(
            duplicate
                ? WebhookInboundAcceptOutcome.Duplicate
                : WebhookInboundAcceptOutcome.Conflict,
            receipt,
            null,
            existing,
            existingTrigger);
    }

    private static void ValidateInboundRateLimit(int? rateLimitPerMinute)
    {
        if (rateLimitPerMinute is not null
            && rateLimitPerMinute is < 1 or > 600)
        {
            throw new WebhookValidationException(
                "rateLimitPerMinute must be 1-600.");
        }
    }

    private static void EnforceInboundRateLimit(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string organizationId,
        string endpointId,
        DateTimeOffset nowUtc,
        int? rateLimitPerMinute)
    {
        if (rateLimitPerMinute is null)
        {
            return;
        }

        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT COUNT(*)
            FROM webhook_inbound_receipts
            WHERE organization_id = $organization
              AND endpoint_id = $endpoint
              AND received_at >= $since;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$endpoint", endpointId);
        Add(command, "$since", Timestamp(nowUtc.AddSeconds(-60)));
        if (Convert.ToInt32(command.ExecuteScalar()) >= rateLimitPerMinute.Value)
        {
            throw new WebhookRateLimitedException();
        }
    }

    private static void ExtendAcceptedReceiptExpiry(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string organizationId,
        string triggerId,
        DateTimeOffset expiresUtc)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            UPDATE webhook_inbound_receipts
            SET expires_at = CASE
                WHEN expires_at < $expires THEN $expires
                ELSE expires_at
            END
            WHERE organization_id = $organization
              AND status = 'accepted'
              AND receipt_id = (
                  SELECT receipt_id FROM webhook_inbound_triggers
                  WHERE organization_id = $organization AND trigger_id = $trigger);
            """;
        Add(command, "$expires", Timestamp(expiresUtc));
        Add(command, "$organization", organizationId);
        Add(command, "$trigger", triggerId);
        command.ExecuteNonQuery();
    }

    private static WebhookInboundReceiptRecord MapInboundReceipt(SqliteDataReader reader) =>
        new(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.IsDBNull(3) ? null : reader.GetString(3),
            reader.GetString(4),
            reader.IsDBNull(5) ? null : reader.GetString(5),
            reader.IsDBNull(6) ? null : reader.GetString(6),
            reader.IsDBNull(7) ? null : reader.GetInt32(7),
            reader.IsDBNull(8) ? null : reader.GetString(8),
            ParseTimestamp(reader.GetString(9)),
            ParseTimestamp(reader.GetString(10)));

    private static WebhookInboundTriggerRecord MapInboundTrigger(SqliteDataReader reader) =>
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
            reader.GetString(11),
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

    private static string? ValidatePayloadHash(string? payloadHash)
    {
        if (payloadHash is null)
        {
            return null;
        }

        if (payloadHash.Length != 64
            || !payloadHash.All(character => char.IsAsciiHexDigitLower(character)))
        {
            throw new WebhookValidationException(
                "payloadHash must be 64 lowercase hexadecimal characters.");
        }

        return payloadHash;
    }

    private static string ValidateRequiredPayloadHash(string? payloadHash) =>
        ValidatePayloadHash(payloadHash)
        ?? throw new WebhookValidationException("payloadHash is required.");

    private static string ValidateMappedInputs(string? mappedInputsJson)
    {
        if (string.IsNullOrWhiteSpace(mappedInputsJson))
        {
            throw new WebhookValidationException("mappedInputsJson is required.");
        }

        if (Encoding.UTF8.GetByteCount(mappedInputsJson) > WebhookLimits.MaxMappingBytes)
        {
            throw new WebhookValidationException(
                $"mappedInputsJson must be at most {WebhookLimits.MaxMappingBytes} UTF-8 bytes.");
        }

        try
        {
            using var document = JsonDocument.Parse(mappedInputsJson);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                throw new WebhookValidationException(
                    "mappedInputsJson must be a JSON object.");
            }
        }
        catch (JsonException)
        {
            throw new WebhookValidationException("mappedInputsJson must be valid JSON.");
        }

        return mappedInputsJson;
    }
}
