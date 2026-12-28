using Microsoft.EntityFrameworkCore;

namespace StoryForge.Webhooks.Data;

internal sealed partial class WebhooksRepository
{
    private void InsertInboundReceipt(WebhookInboundReceiptRecord record) =>
        _context.InboundReceipts.Add(new WebhookInboundReceiptEntity
        {
            ReceiptId = record.ReceiptId,
            OrganizationId = record.OrganizationId,
            EndpointId = record.EndpointId,
            EventId = record.EventId,
            Status = record.Status,
            ReasonCode = record.ReasonCode,
            PayloadHash = record.PayloadHash,
            PayloadBytes = record.PayloadBytes,
            TriggerId = record.TriggerId,
            ReceivedAt = record.ReceivedAt,
            ExpiresAt = record.ExpiresAt,
        });

    private void InsertInboundTrigger(WebhookInboundTriggerRecord record) =>
        _context.InboundTriggers.Add(new WebhookInboundTriggerEntity
        {
            TriggerId = record.TriggerId,
            OrganizationId = record.OrganizationId,
            EndpointId = record.EndpointId,
            ReceiptId = record.ReceiptId,
            EventId = record.EventId,
            RequestKey = record.RequestKey,
            ProjectId = record.ProjectId,
            WorkflowId = record.WorkflowId,
            WorkflowVersion = record.WorkflowVersion,
            ServiceIdentityId = record.ServiceIdentityId,
            MappedInputsJson = record.MappedInputsJson,
            Status = record.Status,
            Attempts = record.Attempts,
            LeaseOwner = record.LeaseOwner,
            LeaseExpiresAt = record.LeaseExpiresAt,
            NextAttemptAt = record.NextAttemptAt,
            LastErrorCode = record.LastErrorCode,
            LastError = record.LastError,
            RunId = record.RunId,
            CreatedAt = record.CreatedAt,
            UpdatedAt = record.UpdatedAt,
            CompletedAt = record.CompletedAt,
            ExpiresAt = record.ExpiresAt,
        });

    public async Task<WebhookInboundAcceptResult?> ResolveExistingInboundAsync(
        string organizationId,
        string endpointId,
        string eventId,
        string payloadHash,
        int payloadBytes,
        DateTimeOffset nowUtc,
        DateTimeOffset expiresUtc,
        CancellationToken cancellationToken)
    {
        var existing = await _context.InboundReceipts
            .AsNoTracking()
            .SingleOrDefaultAsync(
                item => item.OrganizationId == organizationId
                    && item.EndpointId == endpointId
                    && item.EventId == eventId
                    && item.Status == WebhookInboundReceiptStatuses.Accepted,
                cancellationToken)
            .ConfigureAwait(false);
        if (existing is null)
        {
            return null;
        }

        WebhookInboundTriggerRecord? existingTrigger = null;
        if (existing.TriggerId is not null)
        {
            var trigger = await _context.InboundTriggers
                .AsNoTracking()
                .SingleOrDefaultAsync(
                    item => item.OrganizationId == organizationId && item.TriggerId == existing.TriggerId,
                    cancellationToken)
                .ConfigureAwait(false);
            existingTrigger = trigger is null ? null : ToRecord(trigger);
        }

        var duplicate = string.Equals(existing.PayloadHash, payloadHash, StringComparison.Ordinal);
        var receipt = new WebhookInboundReceiptRecord(
            WebhookIds.NewInboundReceiptId(),
            organizationId,
            endpointId,
            eventId,
            duplicate ? WebhookInboundReceiptStatuses.Duplicate : WebhookInboundReceiptStatuses.Rejected,
            duplicate ? null : WebhookInboundReasons.EventConflict,
            payloadHash,
            payloadBytes,
            duplicate ? existing.TriggerId : null,
            nowUtc,
            expiresUtc);
        InsertInboundReceipt(receipt);
        return new WebhookInboundAcceptResult(
            duplicate ? WebhookInboundAcceptOutcome.Duplicate : WebhookInboundAcceptOutcome.Conflict,
            receipt,
            null,
            ToRecord(existing),
            existingTrigger);
    }

    public async Task EnforceInboundRateLimitAsync(
        string organizationId,
        string endpointId,
        DateTimeOffset nowUtc,
        int? rateLimitPerMinute,
        CancellationToken cancellationToken)
    {
        if (rateLimitPerMinute is null)
        {
            return;
        }

        var since = nowUtc.AddSeconds(-60);
        var count = await _context.InboundReceipts
            .AsNoTracking()
            .CountAsync(
                item => item.OrganizationId == organizationId
                    && item.EndpointId == endpointId
                    && item.ReceivedAt >= since,
                cancellationToken)
            .ConfigureAwait(false);
        if (count >= rateLimitPerMinute.Value)
        {
            throw new WebhookRateLimitedException();
        }
    }

    public async Task ExtendAcceptedReceiptExpiryAsync(
        string organizationId,
        string triggerId,
        DateTimeOffset expiresUtc,
        CancellationToken cancellationToken)
    {
        var trigger = await _context.InboundTriggers
            .AsNoTracking()
            .SingleOrDefaultAsync(
                item => item.OrganizationId == organizationId && item.TriggerId == triggerId,
                cancellationToken)
            .ConfigureAwait(false);
        if (trigger is null)
        {
            return;
        }

        await _context.InboundReceipts
            .Where(item => item.OrganizationId == organizationId
                && item.Status == WebhookInboundReceiptStatuses.Accepted
                && item.ReceiptId == trigger.ReceiptId
                && item.ExpiresAt < expiresUtc)
            .ExecuteUpdateAsync(
                setters => setters.SetProperty(item => item.ExpiresAt, expiresUtc),
                cancellationToken)
            .ConfigureAwait(false);
    }
}
