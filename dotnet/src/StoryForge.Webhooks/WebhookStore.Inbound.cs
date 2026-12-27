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
