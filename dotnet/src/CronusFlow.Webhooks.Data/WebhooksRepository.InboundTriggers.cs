using Microsoft.EntityFrameworkCore;
using CronusFlow.Data;

namespace CronusFlow.Webhooks.Data;

internal sealed partial class WebhooksRepository
{
    public async Task<IReadOnlyList<WebhookInboundTriggerRecord>> ClaimDueInboundTriggersAsync(
        string leaseOwner,
        DateTimeOffset leaseExpiresAt,
        DateTimeOffset now,
        int limit,
        CancellationToken cancellationToken)
    {
        leaseOwner = WebhookStoreRules.RequireId(leaseOwner, "leaseOwner");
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

        UseTrustedScope("background-worker");
        await using var transaction = await _context.Database
            .BeginTransactionAsync(cancellationToken)
            .ConfigureAwait(false);
        var candidates = await _context.InboundTriggers
            .AsNoTracking()
            .Where(item => (item.Status == WebhookInboundTriggerStatuses.Pending
                    && item.NextAttemptAt <= nowUtc)
                || (item.Status == WebhookInboundTriggerStatuses.Dispatching
                    && item.LeaseExpiresAt != null
                    && item.LeaseExpiresAt <= nowUtc))
            .OrderBy(item => item.NextAttemptAt)
            .ThenBy(item => item.CreatedAt)
            .ThenBy(item => item.TriggerId)
            .Take(limit)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var claimed = new List<WebhookInboundTriggerRecord>();
        foreach (var candidate in candidates)
        {
            var affected = await _context.InboundTriggers
                .Where(item => item.TriggerId == candidate.TriggerId
                    && item.OrganizationId == candidate.OrganizationId
                    && ((item.Status == WebhookInboundTriggerStatuses.Pending
                            && item.NextAttemptAt <= nowUtc)
                        || (item.Status == WebhookInboundTriggerStatuses.Dispatching
                            && item.LeaseExpiresAt != null
                            && item.LeaseExpiresAt <= nowUtc)))
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(item => item.Status, WebhookInboundTriggerStatuses.Dispatching)
                    .SetProperty(item => item.LeaseOwner, leaseOwner)
                    .SetProperty(item => item.LeaseExpiresAt, leaseUtc)
                    .SetProperty(item => item.UpdatedAt, nowUtc), cancellationToken)
                .ConfigureAwait(false);
            if (affected == 1)
            {
                claimed.Add(ToRecord(candidate) with
                {
                    Status = WebhookInboundTriggerStatuses.Dispatching,
                    LeaseOwner = leaseOwner,
                    LeaseExpiresAt = leaseUtc,
                    UpdatedAt = nowUtc,
                });
            }
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return claimed;
    }

    public async Task<bool> CompleteInboundTriggerSuccessAsync(
        string organizationId,
        string triggerId,
        string leaseOwner,
        int attempts,
        string runId,
        DateTimeOffset now,
        int retentionDays,
        CancellationToken cancellationToken)
    {
        organizationId = WebhookStoreRules.RequireOrganization(organizationId);
        triggerId = WebhookStoreRules.RequireId(triggerId, "triggerId");
        leaseOwner = WebhookStoreRules.RequireId(leaseOwner, "leaseOwner");
        runId = WebhookStoreRules.RequireId(runId, "runId");
        WebhookStoreRules.ValidateAttempts(attempts);
        var nowUtc = now.ToUniversalTime();
        var expiresUtc = WebhookRetention.ExpiryFrom(nowUtc, retentionDays);
        UseOrganizationScope(organizationId);
        await using var transaction = await _context.Database
            .BeginTransactionAsync(cancellationToken)
            .ConfigureAwait(false);
        var affected = await _context.InboundTriggers
            .Where(item => item.OrganizationId == organizationId
                && item.TriggerId == triggerId
                && item.Status == WebhookInboundTriggerStatuses.Dispatching
                && item.LeaseOwner == leaseOwner)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(item => item.Status, WebhookInboundTriggerStatuses.Succeeded)
                .SetProperty(item => item.Attempts, attempts)
                .SetProperty(item => item.LeaseOwner, (string?)null)
                .SetProperty(item => item.LeaseExpiresAt, (DateTimeOffset?)null)
                .SetProperty(item => item.LastErrorCode, (string?)null)
                .SetProperty(item => item.LastError, (string?)null)
                .SetProperty(item => item.RunId, runId)
                .SetProperty(item => item.UpdatedAt, nowUtc)
                .SetProperty(item => item.CompletedAt, nowUtc)
                .SetProperty(item => item.ExpiresAt, expiresUtc), cancellationToken)
            .ConfigureAwait(false);
        if (affected != 1)
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return false;
        }

        await ExtendAcceptedReceiptExpiryAsync(organizationId, triggerId, expiresUtc, cancellationToken)
            .ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    public async Task<bool> ScheduleInboundTriggerRetryAsync(
        string organizationId,
        string triggerId,
        string leaseOwner,
        int attempts,
        string errorCode,
        string? errorText,
        DateTimeOffset nextAttemptAt,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        organizationId = WebhookStoreRules.RequireOrganization(organizationId);
        triggerId = WebhookStoreRules.RequireId(triggerId, "triggerId");
        leaseOwner = WebhookStoreRules.RequireId(leaseOwner, "leaseOwner");
        WebhookStoreRules.ValidateAttempts(attempts);
        WebhookStoreRules.ValidateError(errorCode, errorText, null);
        var nextUtc = nextAttemptAt.ToUniversalTime();
        var nowUtc = now.ToUniversalTime();
        UseOrganizationScope(organizationId);
        var affected = await _context.InboundTriggers
            .Where(item => item.OrganizationId == organizationId
                && item.TriggerId == triggerId
                && item.Status == WebhookInboundTriggerStatuses.Dispatching
                && item.LeaseOwner == leaseOwner)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(item => item.Status, WebhookInboundTriggerStatuses.Pending)
                .SetProperty(item => item.Attempts, attempts)
                .SetProperty(item => item.LeaseOwner, (string?)null)
                .SetProperty(item => item.LeaseExpiresAt, (DateTimeOffset?)null)
                .SetProperty(item => item.NextAttemptAt, nextUtc)
                .SetProperty(item => item.LastErrorCode, errorCode)
                .SetProperty(item => item.LastError, errorText)
                .SetProperty(item => item.UpdatedAt, nowUtc), cancellationToken)
            .ConfigureAwait(false);
        return affected == 1;
    }

    public async Task<bool> FailInboundTriggerAsync(
        string organizationId,
        string triggerId,
        string leaseOwner,
        int attempts,
        string errorCode,
        string? errorText,
        DateTimeOffset now,
        int retentionDays,
        CancellationToken cancellationToken)
    {
        organizationId = WebhookStoreRules.RequireOrganization(organizationId);
        triggerId = WebhookStoreRules.RequireId(triggerId, "triggerId");
        leaseOwner = WebhookStoreRules.RequireId(leaseOwner, "leaseOwner");
        WebhookStoreRules.ValidateAttempts(attempts);
        WebhookStoreRules.ValidateError(errorCode, errorText, null);
        var nowUtc = now.ToUniversalTime();
        var expiresUtc = WebhookRetention.ExpiryFrom(nowUtc, retentionDays);
        UseOrganizationScope(organizationId);
        await using var transaction = await _context.Database
            .BeginTransactionAsync(cancellationToken)
            .ConfigureAwait(false);
        var affected = await _context.InboundTriggers
            .Where(item => item.OrganizationId == organizationId
                && item.TriggerId == triggerId
                && item.Status == WebhookInboundTriggerStatuses.Dispatching
                && item.LeaseOwner == leaseOwner)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(item => item.Status, WebhookInboundTriggerStatuses.Failed)
                .SetProperty(item => item.Attempts, attempts)
                .SetProperty(item => item.LeaseOwner, (string?)null)
                .SetProperty(item => item.LeaseExpiresAt, (DateTimeOffset?)null)
                .SetProperty(item => item.LastErrorCode, errorCode)
                .SetProperty(item => item.LastError, errorText)
                .SetProperty(item => item.UpdatedAt, nowUtc)
                .SetProperty(item => item.CompletedAt, nowUtc)
                .SetProperty(item => item.ExpiresAt, expiresUtc), cancellationToken)
            .ConfigureAwait(false);
        if (affected != 1)
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return false;
        }

        await ExtendAcceptedReceiptExpiryAsync(organizationId, triggerId, expiresUtc, cancellationToken)
            .ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    public async Task<bool> ReleaseInboundTriggerClaimAsync(
        string organizationId,
        string triggerId,
        string leaseOwner,
        string errorCode,
        string? errorText,
        DateTimeOffset now,
        DateTimeOffset nextAttemptAt,
        CancellationToken cancellationToken)
    {
        organizationId = WebhookStoreRules.RequireOrganization(organizationId);
        triggerId = WebhookStoreRules.RequireId(triggerId, "triggerId");
        leaseOwner = WebhookStoreRules.RequireId(leaseOwner, "leaseOwner");
        WebhookStoreRules.ValidateError(errorCode, errorText, null);
        var nowUtc = now.ToUniversalTime();
        var nextUtc = nextAttemptAt.ToUniversalTime();
        UseOrganizationScope(organizationId);
        var affected = await _context.InboundTriggers
            .Where(item => item.OrganizationId == organizationId
                && item.TriggerId == triggerId
                && item.Status == WebhookInboundTriggerStatuses.Dispatching
                && item.LeaseOwner == leaseOwner)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(item => item.Status, WebhookInboundTriggerStatuses.Pending)
                .SetProperty(item => item.LeaseOwner, (string?)null)
                .SetProperty(item => item.LeaseExpiresAt, (DateTimeOffset?)null)
                .SetProperty(item => item.NextAttemptAt, nextUtc)
                .SetProperty(item => item.LastErrorCode, errorCode)
                .SetProperty(item => item.LastError, errorText)
                .SetProperty(item => item.UpdatedAt, nowUtc), cancellationToken)
            .ConfigureAwait(false);
        return affected == 1;
    }

    public async Task<bool> ReleaseSuccessfulInboundTriggerForAuditFailureAsync(
        string organizationId,
        string triggerId,
        int completedAttempts,
        int restoredAttempts,
        string runId,
        DateTimeOffset now,
        DateTimeOffset nextAttemptAt,
        CancellationToken cancellationToken)
    {
        organizationId = WebhookStoreRules.RequireOrganization(organizationId);
        triggerId = WebhookStoreRules.RequireId(triggerId, "triggerId");
        runId = WebhookStoreRules.RequireId(runId, "runId");
        WebhookStoreRules.ValidateAttempts(completedAttempts);
        WebhookStoreRules.ValidateAttempts(restoredAttempts);
        var nowUtc = now.ToUniversalTime();
        var nextUtc = nextAttemptAt.ToUniversalTime();
        UseOrganizationScope(organizationId);
        var affected = await _context.InboundTriggers
            .Where(item => item.OrganizationId == organizationId
                && item.TriggerId == triggerId
                && item.Status == WebhookInboundTriggerStatuses.Succeeded
                && item.Attempts == completedAttempts
                && item.RunId == runId)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(item => item.Status, WebhookInboundTriggerStatuses.Pending)
                .SetProperty(item => item.Attempts, restoredAttempts)
                .SetProperty(item => item.LeaseOwner, (string?)null)
                .SetProperty(item => item.LeaseExpiresAt, (DateTimeOffset?)null)
                .SetProperty(item => item.NextAttemptAt, nextUtc)
                .SetProperty(item => item.LastErrorCode, "audit.unavailable")
                .SetProperty(item => item.LastError, "The audit store is not available; success was not recorded.")
                .SetProperty(item => item.RunId, (string?)null)
                .SetProperty(item => item.UpdatedAt, nowUtc)
                .SetProperty(item => item.CompletedAt, (DateTimeOffset?)null), cancellationToken)
            .ConfigureAwait(false);
        return affected == 1;
    }

    public async Task<bool> RevertInboundTriggerRetryForAuditFailureAsync(
        string organizationId,
        string triggerId,
        int completedAttempts,
        int restoredAttempts,
        string errorCode,
        DateTimeOffset scheduledNextAttemptAt,
        DateTimeOffset now,
        DateTimeOffset nextAttemptAt,
        CancellationToken cancellationToken)
    {
        organizationId = WebhookStoreRules.RequireOrganization(organizationId);
        triggerId = WebhookStoreRules.RequireId(triggerId, "triggerId");
        WebhookStoreRules.ValidateAttempts(completedAttempts);
        WebhookStoreRules.ValidateAttempts(restoredAttempts);
        WebhookStoreRules.ValidateError(errorCode, null, null);
        var scheduledUtc = scheduledNextAttemptAt.ToUniversalTime();
        var nowUtc = now.ToUniversalTime();
        var nextUtc = nextAttemptAt.ToUniversalTime();
        UseOrganizationScope(organizationId);
        var affected = await _context.InboundTriggers
            .Where(item => item.OrganizationId == organizationId
                && item.TriggerId == triggerId
                && item.Status == WebhookInboundTriggerStatuses.Pending
                && item.Attempts == completedAttempts
                && item.LastErrorCode == errorCode
                && item.NextAttemptAt == scheduledUtc)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(item => item.Attempts, restoredAttempts)
                .SetProperty(item => item.NextAttemptAt, nextUtc)
                .SetProperty(item => item.LastErrorCode, "audit.unavailable")
                .SetProperty(item => item.LastError, "The audit store is not available; the attempt was not recorded.")
                .SetProperty(item => item.UpdatedAt, nowUtc), cancellationToken)
            .ConfigureAwait(false);
        return affected == 1;
    }

    public async Task<bool> RevertFailedInboundTriggerForAuditFailureAsync(
        string organizationId,
        string triggerId,
        int completedAttempts,
        int restoredAttempts,
        string errorCode,
        DateTimeOffset now,
        DateTimeOffset nextAttemptAt,
        CancellationToken cancellationToken)
    {
        organizationId = WebhookStoreRules.RequireOrganization(organizationId);
        triggerId = WebhookStoreRules.RequireId(triggerId, "triggerId");
        WebhookStoreRules.ValidateAttempts(completedAttempts);
        WebhookStoreRules.ValidateAttempts(restoredAttempts);
        WebhookStoreRules.ValidateError(errorCode, null, null);
        var nowUtc = now.ToUniversalTime();
        var nextUtc = nextAttemptAt.ToUniversalTime();
        UseOrganizationScope(organizationId);
        var affected = await _context.InboundTriggers
            .Where(item => item.OrganizationId == organizationId
                && item.TriggerId == triggerId
                && item.Status == WebhookInboundTriggerStatuses.Failed
                && item.Attempts == completedAttempts
                && item.LastErrorCode == errorCode)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(item => item.Status, WebhookInboundTriggerStatuses.Pending)
                .SetProperty(item => item.Attempts, restoredAttempts)
                .SetProperty(item => item.LeaseOwner, (string?)null)
                .SetProperty(item => item.LeaseExpiresAt, (DateTimeOffset?)null)
                .SetProperty(item => item.NextAttemptAt, nextUtc)
                .SetProperty(item => item.LastErrorCode, "audit.unavailable")
                .SetProperty(item => item.LastError, "The audit store is not available; failure was not recorded.")
                .SetProperty(item => item.UpdatedAt, nowUtc)
                .SetProperty(item => item.CompletedAt, (DateTimeOffset?)null), cancellationToken)
            .ConfigureAwait(false);
        return affected == 1;
    }
}
