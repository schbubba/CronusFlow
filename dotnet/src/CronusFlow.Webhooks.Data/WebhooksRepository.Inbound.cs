using Microsoft.EntityFrameworkCore;
using CronusFlow.Data;

namespace CronusFlow.Webhooks.Data;

internal sealed partial class WebhooksRepository
{
    public async Task<WebhookInboundEndpointRecord?> FindInboundEndpointAsync(
        string endpointId,
        bool includeDeleted,
        CancellationToken cancellationToken)
    {
        if (!WebhookSecretReferences.IsSafeId(endpointId))
        {
            return null;
        }

        UseTrustedScope("background-worker");
        var rows = await _context.InboundEndpoints
            .AsNoTracking()
            .Where(item => item.EndpointId == endpointId
                && (includeDeleted || item.Status != WebhookInboundEndpointStatuses.Deleted))
            .OrderBy(item => item.OrganizationId)
            .Take(2)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        return rows.Count == 1 ? ToRecord(rows[0]) : null;
    }

    public async Task<int> CountRecentInboundReceiptsAsync(
        string organizationId,
        string endpointId,
        DateTimeOffset since,
        CancellationToken cancellationToken)
    {
        organizationId = WebhookStoreRules.RequireOrganization(organizationId);
        endpointId = WebhookStoreRules.RequireId(endpointId, "endpointId");
        UseOrganizationScope(organizationId);
        var sinceUtc = since.ToUniversalTime();
        return await _context.InboundReceipts
            .AsNoTracking()
            .CountAsync(
                item => item.OrganizationId == organizationId
                    && item.EndpointId == endpointId
                    && item.ReceivedAt >= sinceUtc,
                cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<WebhookInboundReceiptRecord> RecordInboundRejectedAsync(
        string organizationId,
        string endpointId,
        string? eventId,
        string reasonCode,
        string? payloadHash,
        int? payloadBytes,
        DateTimeOffset now,
        int retentionDays,
        int? rateLimitPerMinute,
        Action<WebhookInboundReceiptRecord>? beforeCommit,
        CancellationToken cancellationToken)
    {
        organizationId = WebhookStoreRules.RequireOrganization(organizationId);
        endpointId = WebhookStoreRules.RequireId(endpointId, "endpointId");
        eventId = eventId is null ? null : WebhookStoreRules.RequireId(eventId, "eventId");
        WebhookStoreRules.ValidateError(reasonCode, null, null);
        payloadHash = WebhookStoreRules.ValidatePayloadHash(payloadHash);
        if (payloadBytes is < 0)
        {
            throw new WebhookValidationException("payloadBytes must not be negative.");
        }

        WebhookStoreRules.ValidateInboundRateLimit(rateLimitPerMinute);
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
        UseOrganizationScope(organizationId);
        await using var transaction = await _context.Database
            .BeginTransactionAsync(cancellationToken)
            .ConfigureAwait(false);
        await EnforceInboundRateLimitAsync(
            organizationId, endpointId, nowUtc, rateLimitPerMinute, cancellationToken).ConfigureAwait(false);
        InsertInboundReceipt(record);
        await _context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        beforeCommit?.Invoke(record);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return record;
    }

    public async Task<WebhookInboundReceiptRecord?> GetInboundReceiptAsync(
        string organizationId,
        string receiptId,
        CancellationToken cancellationToken)
    {
        organizationId = WebhookStoreRules.RequireOrganization(organizationId);
        receiptId = WebhookStoreRules.RequireId(receiptId, "receiptId");
        UseOrganizationScope(organizationId);
        var entity = await _context.InboundReceipts
            .AsNoTracking()
            .SingleOrDefaultAsync(
                item => item.OrganizationId == organizationId && item.ReceiptId == receiptId,
                cancellationToken)
            .ConfigureAwait(false);
        return entity is null ? null : ToRecord(entity);
    }

    public async Task<WebhookInboundTriggerRecord?> GetInboundTriggerAsync(
        string organizationId,
        string triggerId,
        CancellationToken cancellationToken)
    {
        organizationId = WebhookStoreRules.RequireOrganization(organizationId);
        triggerId = WebhookStoreRules.RequireId(triggerId, "triggerId");
        UseOrganizationScope(organizationId);
        var entity = await _context.InboundTriggers
            .AsNoTracking()
            .SingleOrDefaultAsync(
                item => item.OrganizationId == organizationId && item.TriggerId == triggerId,
                cancellationToken)
            .ConfigureAwait(false);
        return entity is null ? null : ToRecord(entity);
    }

    public async Task<WebhookInboundReceiptPageRecord> ListInboundReceiptsAsync(
        string organizationId,
        WebhookInboundReceiptFilter filter,
        CancellationToken cancellationToken)
    {
        organizationId = WebhookStoreRules.RequireOrganization(organizationId);
        var endpointId = string.IsNullOrWhiteSpace(filter.EndpointId)
            ? null
            : WebhookStoreRules.RequireId(filter.EndpointId, "endpointId");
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
        if (receivedAfter is not null && receivedBefore is not null && receivedAfter > receivedBefore)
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
            if (!WebhookInboundReceiptCursor.TryDecode(filter.Cursor, out var decodedAt, out var decodedId))
            {
                throw new WebhookValidationException("cursor is invalid.");
            }

            cursorAt = decodedAt;
            cursorId = decodedId;
        }

        UseOrganizationScope(organizationId);
        var query = _context.InboundReceipts
            .AsNoTracking()
            .Where(item => item.OrganizationId == organizationId);
        if (endpointId is not null)
        {
            query = query.Where(item => item.EndpointId == endpointId);
        }

        if (status is not null)
        {
            query = query.Where(item => item.Status == status);
        }

        if (receivedAfter is not null)
        {
            query = query.Where(item => item.ReceivedAt >= receivedAfter.Value);
        }

        if (receivedBefore is not null)
        {
            query = query.Where(item => item.ReceivedAt <= receivedBefore.Value);
        }

        if (cursorAt is not null)
        {
            var at = cursorAt.Value;
            var id = cursorId!;
            query = query.Where(item =>
                item.ReceivedAt < at
                || (item.ReceivedAt == at && string.Compare(item.ReceiptId, id) < 0));
        }

        var rows = await query
            .OrderByDescending(item => item.ReceivedAt)
            .ThenByDescending(item => item.ReceiptId)
            .Take(filter.Limit + 1)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        if (rows.Count <= filter.Limit)
        {
            return new WebhookInboundReceiptPageRecord(rows.Select(ToRecord).ToArray(), null);
        }

        var page = rows.Take(filter.Limit).Select(ToRecord).ToArray();
        return new WebhookInboundReceiptPageRecord(
            page,
            WebhookInboundReceiptCursor.Encode(page[^1].ReceivedAt, page[^1].ReceiptId));
    }

    public async Task<WebhookInboundTriggerPageRecord> ListInboundTriggersAsync(
        string organizationId,
        WebhookInboundTriggerFilter filter,
        CancellationToken cancellationToken)
    {
        organizationId = WebhookStoreRules.RequireOrganization(organizationId);
        var endpointId = string.IsNullOrWhiteSpace(filter.EndpointId)
            ? null
            : WebhookStoreRules.RequireId(filter.EndpointId, "endpointId");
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
            if (!WebhookInboundTriggerCursor.TryDecode(filter.Cursor, out var decodedAt, out var decodedId))
            {
                throw new WebhookValidationException("cursor is invalid.");
            }

            cursorAt = decodedAt;
            cursorId = decodedId;
        }

        UseOrganizationScope(organizationId);
        var query = _context.InboundTriggers
            .AsNoTracking()
            .Where(item => item.OrganizationId == organizationId);
        if (endpointId is not null)
        {
            query = query.Where(item => item.EndpointId == endpointId);
        }

        if (status is not null)
        {
            query = query.Where(item => item.Status == status);
        }

        if (createdAfter is not null)
        {
            query = query.Where(item => item.CreatedAt >= createdAfter.Value);
        }

        if (createdBefore is not null)
        {
            query = query.Where(item => item.CreatedAt <= createdBefore.Value);
        }

        if (cursorAt is not null)
        {
            var at = cursorAt.Value;
            var id = cursorId!;
            query = query.Where(item =>
                item.CreatedAt < at
                || (item.CreatedAt == at && string.Compare(item.TriggerId, id) < 0));
        }

        var rows = await query
            .OrderByDescending(item => item.CreatedAt)
            .ThenByDescending(item => item.TriggerId)
            .Take(filter.Limit + 1)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        if (rows.Count <= filter.Limit)
        {
            return new WebhookInboundTriggerPageRecord(rows.Select(ToRecord).ToArray(), null);
        }

        var page = rows.Take(filter.Limit).Select(ToRecord).ToArray();
        return new WebhookInboundTriggerPageRecord(
            page,
            WebhookInboundTriggerCursor.Encode(page[^1].CreatedAt, page[^1].TriggerId));
    }

    public async Task<WebhookInboundAcceptResult?> RecordInboundDuplicateOrConflictAsync(
        string organizationId,
        string endpointId,
        string eventId,
        string payloadHash,
        int payloadBytes,
        DateTimeOffset now,
        int retentionDays,
        int? rateLimitPerMinute,
        Action<WebhookInboundAcceptResult>? beforeCommit,
        CancellationToken cancellationToken)
    {
        organizationId = WebhookStoreRules.RequireOrganization(organizationId);
        endpointId = WebhookStoreRules.RequireId(endpointId, "endpointId");
        eventId = WebhookStoreRules.RequireId(eventId, "eventId");
        payloadHash = WebhookStoreRules.ValidateRequiredPayloadHash(payloadHash);
        if (payloadBytes < 0)
        {
            throw new WebhookValidationException("payloadBytes must not be negative.");
        }

        WebhookStoreRules.ValidateInboundRateLimit(rateLimitPerMinute);
        var nowUtc = now.ToUniversalTime();
        var expiresUtc = WebhookRetention.ExpiryFrom(nowUtc, retentionDays);
        UseOrganizationScope(organizationId);
        await using var transaction = await _context.Database
            .BeginTransactionAsync(cancellationToken)
            .ConfigureAwait(false);
        await EnforceInboundRateLimitAsync(
            organizationId, endpointId, nowUtc, rateLimitPerMinute, cancellationToken).ConfigureAwait(false);
        var result = await ResolveExistingInboundAsync(
            organizationId, endpointId, eventId, payloadHash, payloadBytes, nowUtc, expiresUtc, cancellationToken)
            .ConfigureAwait(false);
        if (result is null)
        {
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return null;
        }

        await _context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        beforeCommit?.Invoke(result);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return result;
    }

    public async Task<WebhookInboundAcceptResult> AcceptInboundEventAsync(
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
        int retentionDays,
        int? rateLimitPerMinute,
        Action<WebhookInboundAcceptResult>? beforeCommit,
        CancellationToken cancellationToken)
    {
        organizationId = WebhookStoreRules.RequireOrganization(organizationId);
        endpointId = WebhookStoreRules.RequireId(endpointId, "endpointId");
        eventId = WebhookStoreRules.RequireId(eventId, "eventId");
        payloadHash = WebhookStoreRules.ValidateRequiredPayloadHash(payloadHash);
        if (payloadBytes < 0)
        {
            throw new WebhookValidationException("payloadBytes must not be negative.");
        }

        mappedInputsJson = WebhookStoreRules.ValidateMappedInputs(mappedInputsJson);
        projectId = WebhookStoreRules.RequireId(projectId, "projectId");
        workflowId = WebhookStoreRules.RequireId(workflowId, "workflowId");
        workflowVersion = WebhookValidation.ValidateWorkflowVersion(workflowVersion);
        serviceIdentityId = WebhookStoreRules.RequireId(serviceIdentityId, "serviceIdentityId");
        requestKey = WebhookStoreRules.RequireId(requestKey, "requestKey");
        if (requestKey.Length > 128)
        {
            throw new WebhookValidationException("requestKey must be at most 128 characters.");
        }

        WebhookStoreRules.ValidateInboundRateLimit(rateLimitPerMinute);
        var nowUtc = now.ToUniversalTime();
        var expiresUtc = WebhookRetention.ExpiryFrom(nowUtc, retentionDays);
        UseOrganizationScope(organizationId);
        for (var attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                await using var transaction = await _context.Database
                    .BeginTransactionAsync(cancellationToken)
                    .ConfigureAwait(false);
                await EnforceInboundRateLimitAsync(
                    organizationId, endpointId, nowUtc, rateLimitPerMinute, cancellationToken).ConfigureAwait(false);
                var existingResult = await ResolveExistingInboundAsync(
                    organizationId, endpointId, eventId, payloadHash, payloadBytes, nowUtc, expiresUtc, cancellationToken)
                    .ConfigureAwait(false);
                if (existingResult is not null)
                {
                    await _context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                    beforeCommit?.Invoke(existingResult);
                    await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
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
                InsertInboundReceipt(accepted);
                InsertInboundTrigger(trigger);
                await _context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                var acceptedResult = new WebhookInboundAcceptResult(
                    WebhookInboundAcceptOutcome.Accepted,
                    accepted,
                    trigger,
                    null,
                    null);
                beforeCommit?.Invoke(acceptedResult);
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                return acceptedResult;
            }
            catch (DbUpdateException exception) when (IsUniqueViolation(exception))
            {
                _context.ChangeTracker.Clear();
                if (attempt == 1)
                {
                    throw new WebhookConflictException("The inbound event could not be committed.");
                }
            }
        }

        throw new WebhookConflictException("The inbound event could not be committed.");
    }

    public async Task<WebhookInboundTriggerRecord?> RetryFailedInboundTriggerAsync(
        string organizationId,
        string triggerId,
        DateTimeOffset now,
        int retentionDays,
        Action<WebhookInboundTriggerRecord>? beforeCommit,
        CancellationToken cancellationToken)
    {
        organizationId = WebhookStoreRules.RequireOrganization(organizationId);
        triggerId = WebhookStoreRules.RequireId(triggerId, "triggerId");
        var nowUtc = now.ToUniversalTime();
        var expiresUtc = WebhookRetention.ExpiryFrom(nowUtc, retentionDays);
        UseOrganizationScope(organizationId);
        await using var transaction = await _context.Database
            .BeginTransactionAsync(cancellationToken)
            .ConfigureAwait(false);
        var current = await _context.InboundTriggers
            .AsNoTracking()
            .SingleOrDefaultAsync(
                item => item.OrganizationId == organizationId && item.TriggerId == triggerId,
                cancellationToken)
            .ConfigureAwait(false);
        if (current is null)
        {
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return null;
        }

        if (current.Status != WebhookInboundTriggerStatuses.Failed)
        {
            throw new WebhookConflictException("Only a failed inbound trigger can be retried.");
        }

        await _context.InboundTriggers
            .Where(item => item.OrganizationId == organizationId && item.TriggerId == triggerId)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(item => item.Status, WebhookInboundTriggerStatuses.Pending)
                .SetProperty(item => item.Attempts, 0)
                .SetProperty(item => item.LeaseOwner, (string?)null)
                .SetProperty(item => item.LeaseExpiresAt, (DateTimeOffset?)null)
                .SetProperty(item => item.NextAttemptAt, nowUtc)
                .SetProperty(item => item.LastErrorCode, (string?)null)
                .SetProperty(item => item.LastError, (string?)null)
                .SetProperty(item => item.RunId, (string?)null)
                .SetProperty(item => item.UpdatedAt, nowUtc)
                .SetProperty(item => item.CompletedAt, (DateTimeOffset?)null)
                .SetProperty(item => item.ExpiresAt, expiresUtc), cancellationToken)
            .ConfigureAwait(false);
        var updated = await _context.InboundTriggers
            .AsNoTracking()
            .SingleAsync(item => item.OrganizationId == organizationId && item.TriggerId == triggerId,
                cancellationToken)
            .ConfigureAwait(false);
        var record = ToRecord(updated);
        beforeCommit?.Invoke(record);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return record;
    }
}
