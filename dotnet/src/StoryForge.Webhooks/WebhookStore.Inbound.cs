using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace StoryForge.Webhooks;

public sealed partial class WebhookStore
{
    private const string ReceiptColumns =
        "receipt_id, organization_id, endpoint_id, event_id, status, reason_code, "
        + "payload_hash, payload_bytes, trigger_id, received_at, expires_at";

    private const string TriggerColumns =
        "trigger_id, organization_id, endpoint_id, receipt_id, event_id, request_key, "
        + "project_id, workflow_id, workflow_version, service_identity_id, "
        + "mapped_inputs_json, status, attempts, lease_owner, lease_expires_at, "
        + "next_attempt_at, last_error_code, last_error, run_id, created_at, "
        + "updated_at, completed_at, expires_at";

    /// <summary>
    /// Finds a non-deleted inbound endpoint by its public routing id. The id is
    /// globally unique; an invalid or ambiguous id behaves as unknown.
    /// </summary>
    public WebhookInboundEndpointRecord? FindInboundEndpoint(
        string endpointId,
        bool includeDeleted = false)
    {
        if (!WebhookSecretReferences.IsSafeId(endpointId))
        {
            return null;
        }

        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"""
                SELECT {EndpointColumns}
                FROM webhook_inbound_endpoints
                WHERE endpoint_id = $id
                  AND ($includeDeleted = 1 OR status <> 'deleted')
                ORDER BY organization_id
                LIMIT 2;
                """;
            Add(command, "$includeDeleted", includeDeleted ? 1 : 0);
            Add(command, "$id", endpointId);
            using var reader = command.ExecuteReader();
            if (!reader.Read())
            {
                return null;
            }

            var record = MapEndpoint(reader);
            return reader.Read() ? null : record;
        }
    }

    public int CountRecentInboundReceipts(
        string organizationId,
        string endpointId,
        DateTimeOffset since)
    {
        organizationId = RequireOrganization(organizationId);
        endpointId = RequireId(endpointId, "endpointId");
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT COUNT(*)
                FROM webhook_inbound_receipts
                WHERE organization_id = $organization
                  AND endpoint_id = $endpoint
                  AND received_at >= $since;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$endpoint", endpointId);
            Add(command, "$since", Timestamp(since));
            return Convert.ToInt32(command.ExecuteScalar());
        }
    }

    public WebhookInboundReceiptRecord RecordInboundRejected(
        string organizationId,
        string endpointId,
        string? eventId,
        string reasonCode,
        string? payloadHash,
        int? payloadBytes,
        DateTimeOffset now,
        int retentionDays = WebhookRetention.DefaultDays,
        int? rateLimitPerMinute = null,
        Action<WebhookInboundReceiptRecord>? beforeCommit = null)
    {
        organizationId = RequireOrganization(organizationId);
        endpointId = RequireId(endpointId, "endpointId");
        eventId = eventId is null ? null : RequireId(eventId, "eventId");
        ValidateError(reasonCode, null, responseStatus: null);
        payloadHash = ValidatePayloadHash(payloadHash);
        if (payloadBytes is < 0)
        {
            throw new WebhookValidationException("payloadBytes must not be negative.");
        }

        ValidateInboundRateLimit(rateLimitPerMinute);
        var nowUtc = now.ToUniversalTime();
        var record = new WebhookInboundReceiptRecord(
            WebhookIds.NewInboundReceiptId(),
            organizationId,
            endpointId,
            eventId,
            WebhookInboundReceiptStatuses.Rejected,
            reasonCode,
            payloadHash,
            payloadBytes,
            null,
            nowUtc,
            WebhookRetention.ExpiryFrom(nowUtc, retentionDays));
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            EnforceInboundRateLimit(
                connection, transaction, organizationId, endpointId, nowUtc, rateLimitPerMinute);
            InsertInboundReceipt(connection, transaction, record);
            beforeCommit?.Invoke(record);
            transaction.Commit();
        }

        return record;
    }

    public WebhookInboundReceiptRecord? GetInboundReceipt(
        string organizationId,
        string receiptId)
    {
        organizationId = RequireOrganization(organizationId);
        receiptId = RequireId(receiptId, "receiptId");
        lock (_gate)
        {
            using var connection = Open();
            return ReadInboundReceipt(connection, transaction: null, organizationId, receiptId);
        }
    }

    public WebhookInboundTriggerRecord? GetInboundTrigger(
        string organizationId,
        string triggerId)
    {
        organizationId = RequireOrganization(organizationId);
        triggerId = RequireId(triggerId, "triggerId");
        lock (_gate)
        {
            using var connection = Open();
            return ReadInboundTrigger(connection, transaction: null, organizationId, triggerId);
        }
    }

    public WebhookInboundReceiptPageRecord ListInboundReceipts(
        string organizationId,
        WebhookInboundReceiptFilter? filter = null)
    {
        organizationId = RequireOrganization(organizationId);
        filter ??= new WebhookInboundReceiptFilter();
        var endpointId = string.IsNullOrWhiteSpace(filter.EndpointId)
            ? null
            : RequireId(filter.EndpointId, "endpointId");
        var status = string.IsNullOrWhiteSpace(filter.Status)
            ? null
            : filter.Status.Trim().ToLowerInvariant();
        if (status is not null && !WebhookInboundReceiptStatuses.IsValid(status))
        {
            throw new WebhookValidationException(
                "status must be accepted, duplicate or rejected.");
        }

        var receivedAfter = filter.ReceivedAfter?.ToUniversalTime();
        var receivedBefore = filter.ReceivedBefore?.ToUniversalTime();
        if (receivedAfter is not null
            && receivedBefore is not null
            && receivedAfter > receivedBefore)
        {
            throw new WebhookValidationException(
                "receivedAfter must not be later than receivedBefore.");
        }

        if (filter.Limit < 1 || filter.Limit > WebhookLimits.MaxListLimit)
        {
            throw new WebhookValidationException(
                $"limit must be 1-{WebhookLimits.MaxListLimit}.");
        }

        DateTimeOffset? cursorAt = null;
        string? cursorId = null;
        if (!string.IsNullOrWhiteSpace(filter.Cursor))
        {
            if (!WebhookInboundReceiptCursor.TryDecode(
                    filter.Cursor, out var decodedAt, out var decodedId))
            {
                throw new WebhookValidationException("cursor is invalid.");
            }

            cursorAt = decodedAt;
            cursorId = decodedId;
        }

        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"""
                SELECT {ReceiptColumns}
                FROM webhook_inbound_receipts
                WHERE organization_id = $organization
                  AND ($endpoint IS NULL OR endpoint_id = $endpoint)
                  AND ($status IS NULL OR status = $status)
                  AND ($after IS NULL OR received_at >= $after)
                  AND ($before IS NULL OR received_at <= $before)
                  AND ($cursorAt IS NULL
                       OR received_at < $cursorAt
                       OR (received_at = $cursorAt AND receipt_id < $cursor))
                ORDER BY received_at DESC, receipt_id DESC
                LIMIT $limit;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$endpoint", endpointId);
            Add(command, "$status", status);
            Add(command, "$after", receivedAfter is null ? null : Timestamp(receivedAfter.Value));
            Add(command, "$before", receivedBefore is null ? null : Timestamp(receivedBefore.Value));
            Add(command, "$cursorAt", cursorAt is null ? null : Timestamp(cursorAt.Value));
            Add(command, "$cursor", cursorId);
            Add(command, "$limit", filter.Limit + 1);
            using var reader = command.ExecuteReader();
            var items = new List<WebhookInboundReceiptRecord>();
            while (reader.Read())
            {
                items.Add(MapInboundReceipt(reader));
            }

            if (items.Count <= filter.Limit)
            {
                return new WebhookInboundReceiptPageRecord(items, null);
            }

            var page = items.GetRange(0, filter.Limit);
            return new WebhookInboundReceiptPageRecord(
                page,
                WebhookInboundReceiptCursor.Encode(page[^1].ReceivedAt, page[^1].ReceiptId));
        }
    }

    public WebhookInboundTriggerPageRecord ListInboundTriggers(
        string organizationId,
        WebhookInboundTriggerFilter? filter = null)
    {
        organizationId = RequireOrganization(organizationId);
        filter ??= new WebhookInboundTriggerFilter();
        var endpointId = string.IsNullOrWhiteSpace(filter.EndpointId)
            ? null
            : RequireId(filter.EndpointId, "endpointId");
        var status = string.IsNullOrWhiteSpace(filter.Status)
            ? null
            : filter.Status.Trim().ToLowerInvariant();
        if (status is not null && !WebhookInboundTriggerStatuses.IsValid(status))
        {
            throw new WebhookValidationException(
                "status must be pending, dispatching, succeeded or failed.");
        }

        var createdAfter = filter.CreatedAfter?.ToUniversalTime();
        var createdBefore = filter.CreatedBefore?.ToUniversalTime();
        if (createdAfter is not null && createdBefore is not null && createdAfter > createdBefore)
        {
            throw new WebhookValidationException(
                "createdAfter must not be later than createdBefore.");
        }

        if (filter.Limit < 1 || filter.Limit > WebhookLimits.MaxListLimit)
        {
            throw new WebhookValidationException(
                $"limit must be 1-{WebhookLimits.MaxListLimit}.");
        }

        DateTimeOffset? cursorAt = null;
        string? cursorId = null;
        if (!string.IsNullOrWhiteSpace(filter.Cursor))
        {
            if (!WebhookInboundTriggerCursor.TryDecode(
                    filter.Cursor, out var decodedAt, out var decodedId))
            {
                throw new WebhookValidationException("cursor is invalid.");
            }

            cursorAt = decodedAt;
            cursorId = decodedId;
        }

        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"""
                SELECT {TriggerColumns}
                FROM webhook_inbound_triggers
                WHERE organization_id = $organization
                  AND ($endpoint IS NULL OR endpoint_id = $endpoint)
                  AND ($status IS NULL OR status = $status)
                  AND ($after IS NULL OR created_at >= $after)
                  AND ($before IS NULL OR created_at <= $before)
                  AND ($cursorAt IS NULL
                       OR created_at < $cursorAt
                       OR (created_at = $cursorAt AND trigger_id < $cursor))
                ORDER BY created_at DESC, trigger_id DESC
                LIMIT $limit;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$endpoint", endpointId);
            Add(command, "$status", status);
            Add(command, "$after", createdAfter is null ? null : Timestamp(createdAfter.Value));
            Add(command, "$before", createdBefore is null ? null : Timestamp(createdBefore.Value));
            Add(command, "$cursorAt", cursorAt is null ? null : Timestamp(cursorAt.Value));
            Add(command, "$cursor", cursorId);
            Add(command, "$limit", filter.Limit + 1);
            using var reader = command.ExecuteReader();
            var items = new List<WebhookInboundTriggerRecord>();
            while (reader.Read())
            {
                items.Add(MapInboundTrigger(reader));
            }

            if (items.Count <= filter.Limit)
            {
                return new WebhookInboundTriggerPageRecord(items, null);
            }

            var page = items.GetRange(0, filter.Limit);
            return new WebhookInboundTriggerPageRecord(
                page,
                WebhookInboundTriggerCursor.Encode(page[^1].CreatedAt, page[^1].TriggerId));
        }
    }

    /// <summary>
    /// Checks for an existing accepted receipt before payload parsing. A
    /// matching payload hash inserts a duplicate receipt; a different hash
    /// inserts a rejected conflict receipt. Returns null when no accepted
    /// receipt exists for the endpoint and event id.
    /// </summary>
    public WebhookInboundAcceptResult? RecordInboundDuplicateOrConflict(
        string organizationId,
        string endpointId,
        string eventId,
        string payloadHash,
        int payloadBytes,
        DateTimeOffset now,
        int retentionDays = WebhookRetention.DefaultDays,
        int? rateLimitPerMinute = null,
        Action<WebhookInboundAcceptResult>? beforeCommit = null)
    {
        organizationId = RequireOrganization(organizationId);
        endpointId = RequireId(endpointId, "endpointId");
        eventId = RequireId(eventId, "eventId");
        payloadHash = ValidateRequiredPayloadHash(payloadHash);
        if (payloadBytes < 0)
        {
            throw new WebhookValidationException("payloadBytes must not be negative.");
        }

        ValidateInboundRateLimit(rateLimitPerMinute);
        var nowUtc = now.ToUniversalTime();
        var expiresUtc = WebhookRetention.ExpiryFrom(nowUtc, retentionDays);
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            EnforceInboundRateLimit(
                connection, transaction, organizationId, endpointId, nowUtc, rateLimitPerMinute);
            var result = ResolveExistingInbound(
                connection, transaction, organizationId, endpointId, eventId,
                payloadHash, payloadBytes, nowUtc, expiresUtc);
            if (result is null)
            {
                transaction.Commit();
                return null;
            }

            beforeCommit?.Invoke(result);
            transaction.Commit();
            return result;
        }
    }

    /// <summary>
    /// Commits one authenticated inbound outcome in one transaction. An
    /// existing accepted receipt with the same payload hash creates a
    /// duplicate receipt; a different hash records an event conflict. A new
    /// event inserts the accepted receipt and pending trigger together.
    /// </summary>
    public WebhookInboundAcceptResult AcceptInboundEvent(
        string organizationId,
        string endpointId,
        string eventId,
        string payloadHash,
        int payloadBytes,
        string mappedInputsJson,
        string projectId,
        string workflowId,
        string workflowVersion,
        string serviceIdentityId,
        string requestKey,
        DateTimeOffset now,
        int retentionDays = WebhookRetention.DefaultDays,
        int? rateLimitPerMinute = null,
        Action<WebhookInboundAcceptResult>? beforeCommit = null)
    {
        organizationId = RequireOrganization(organizationId);
        endpointId = RequireId(endpointId, "endpointId");
        eventId = RequireId(eventId, "eventId");
        payloadHash = ValidateRequiredPayloadHash(payloadHash);
        if (payloadBytes < 0)
        {
            throw new WebhookValidationException("payloadBytes must not be negative.");
        }

        mappedInputsJson = ValidateMappedInputs(mappedInputsJson);
        projectId = RequireId(projectId, "projectId");
        workflowId = RequireId(workflowId, "workflowId");
        workflowVersion = WebhookValidation.ValidateWorkflowVersion(workflowVersion);
        serviceIdentityId = RequireId(serviceIdentityId, "serviceIdentityId");
        requestKey = RequireId(requestKey, "requestKey");
        if (requestKey.Length > 128)
        {
            throw new WebhookValidationException("requestKey must be at most 128 characters.");
        }

        ValidateInboundRateLimit(rateLimitPerMinute);
        var nowUtc = now.ToUniversalTime();
        var expiresUtc = WebhookRetention.ExpiryFrom(nowUtc, retentionDays);
        lock (_gate)
        {
            using var connection = Open();
            for (var attempt = 0; attempt < 2; attempt++)
            {
                try
                {
                    using var transaction = connection.BeginTransaction(deferred: false);
                    EnforceInboundRateLimit(
                        connection, transaction, organizationId, endpointId, nowUtc, rateLimitPerMinute);
                    var existingResult = ResolveExistingInbound(
                        connection, transaction, organizationId, endpointId, eventId,
                        payloadHash, payloadBytes, nowUtc, expiresUtc);
                    if (existingResult is not null)
                    {
                        beforeCommit?.Invoke(existingResult);
                        transaction.Commit();
                        return existingResult;
                    }

                    var triggerId = WebhookIds.NewInboundTriggerId();
                    var accepted = new WebhookInboundReceiptRecord(
                        WebhookIds.NewInboundReceiptId(),
                        organizationId,
                        endpointId,
                        eventId,
                        WebhookInboundReceiptStatuses.Accepted,
                        null,
                        payloadHash,
                        payloadBytes,
                        triggerId,
                        nowUtc,
                        expiresUtc);
                    var trigger = new WebhookInboundTriggerRecord(
                        triggerId,
                        organizationId,
                        endpointId,
                        accepted.ReceiptId,
                        eventId,
                        requestKey,
                        projectId,
                        workflowId,
                        workflowVersion,
                        serviceIdentityId,
                        mappedInputsJson,
                        WebhookInboundTriggerStatuses.Pending,
                        0,
                        null,
                        null,
                        nowUtc,
                        null,
                        null,
                        null,
                        nowUtc,
                        nowUtc,
                        null,
                        expiresUtc);
                    InsertInboundReceipt(connection, transaction, accepted);
                    InsertInboundTrigger(connection, transaction, trigger);
                    var acceptedResult = new WebhookInboundAcceptResult(
                        WebhookInboundAcceptOutcome.Accepted,
                        accepted,
                        trigger,
                        null,
                        null);
                    beforeCommit?.Invoke(acceptedResult);
                    transaction.Commit();
                    return acceptedResult;
                }
                catch (SqliteException exception) when (IsUniqueViolation(exception))
                {
                    // A concurrent writer inserted the accepted receipt or
                    // trigger first. Re-read and resolve as duplicate/conflict.
                    if (attempt == 1)
                    {
                        throw new WebhookConflictException(
                            "The inbound event could not be committed.");
                    }
                }
            }
        }

        throw new WebhookConflictException("The inbound event could not be committed.");
    }

    public WebhookInboundTriggerRecord? RetryFailedInboundTrigger(
        string organizationId,
        string triggerId,
        DateTimeOffset now,
        int retentionDays = WebhookRetention.DefaultDays,
        Action<WebhookInboundTriggerRecord>? beforeCommit = null)
    {
        organizationId = RequireOrganization(organizationId);
        triggerId = RequireId(triggerId, "triggerId");
        var nowUtc = now.ToUniversalTime();
        var expiresUtc = WebhookRetention.ExpiryFrom(nowUtc, retentionDays);
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var current = ReadInboundTrigger(
                connection, transaction, organizationId, triggerId);
            if (current is null)
            {
                transaction.Commit();
                return null;
            }

            if (current.Status != WebhookInboundTriggerStatuses.Failed)
            {
                throw new WebhookConflictException(
                    "Only a failed inbound trigger can be retried.");
            }

            using (var update = connection.CreateCommand())
            {
                update.Transaction = transaction;
                update.CommandText = """
                    UPDATE webhook_inbound_triggers
                    SET status = 'pending',
                        attempts = 0,
                        lease_owner = NULL,
                        lease_expires_at = NULL,
                        next_attempt_at = $now,
                        last_error_code = NULL,
                        last_error = NULL,
                        run_id = NULL,
                        updated_at = $now,
                        completed_at = NULL,
                        expires_at = $expires
                    WHERE organization_id = $organization AND trigger_id = $trigger;
                    """;
                Add(update, "$now", Timestamp(nowUtc));
                Add(update, "$expires", Timestamp(expiresUtc));
                Add(update, "$organization", organizationId);
                Add(update, "$trigger", triggerId);
                update.ExecuteNonQuery();
            }

            var updated = ReadInboundTrigger(
                connection, transaction, organizationId, triggerId)!;
            beforeCommit?.Invoke(updated);
            transaction.Commit();
            return updated;
        }
    }

}
