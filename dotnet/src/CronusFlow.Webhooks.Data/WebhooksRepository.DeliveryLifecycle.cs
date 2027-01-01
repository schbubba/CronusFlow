using Microsoft.EntityFrameworkCore;
using CronusFlow.Data;

namespace CronusFlow.Webhooks.Data;

internal sealed partial class WebhooksRepository
{
    public async Task<IReadOnlyList<WebhookDeliveryRecord>> ClaimDueDeliveriesAsync(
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
        var candidates = await _context.Deliveries
            .AsNoTracking()
            .Where(item => (item.Status == WebhookDeliveryStatuses.Pending && item.NextAttemptAt <= nowUtc)
                || (item.Status == WebhookDeliveryStatuses.Dispatching
                    && item.LeaseExpiresAt != null
                    && item.LeaseExpiresAt <= nowUtc))
            .OrderBy(item => item.NextAttemptAt)
            .ThenBy(item => item.CreatedAt)
            .ThenBy(item => item.DeliveryId)
            .Take(limit)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var claimed = new List<WebhookDeliveryRecord>();
        foreach (var candidate in candidates)
        {
            var affected = await _context.Deliveries
                .Where(item => item.DeliveryId == candidate.DeliveryId
                    && item.OrganizationId == candidate.OrganizationId
                    && ((item.Status == WebhookDeliveryStatuses.Pending && item.NextAttemptAt <= nowUtc)
                        || (item.Status == WebhookDeliveryStatuses.Dispatching
                            && item.LeaseExpiresAt != null
                            && item.LeaseExpiresAt <= nowUtc)))
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(item => item.Status, WebhookDeliveryStatuses.Dispatching)
                    .SetProperty(item => item.LeaseOwner, leaseOwner)
                    .SetProperty(item => item.LeaseExpiresAt, leaseUtc)
                    .SetProperty(item => item.UpdatedAt, nowUtc), cancellationToken)
                .ConfigureAwait(false);
            if (affected == 1)
            {
                var record = ToRecord(candidate) with
                {
                    Status = WebhookDeliveryStatuses.Dispatching,
                    LeaseOwner = leaseOwner,
                    LeaseExpiresAt = leaseUtc,
                    UpdatedAt = nowUtc,
                };
                claimed.Add(record);
            }
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return claimed;
    }

    public async Task<bool> CompleteDeliverySuccessAsync(
        string organizationId,
        string deliveryId,
        string leaseOwner,
        int attempts,
        int responseStatus,
        DateTimeOffset now,
        int retentionDays,
        CancellationToken cancellationToken)
    {
        organizationId = WebhookStoreRules.RequireOrganization(organizationId);
        deliveryId = WebhookStoreRules.RequireId(deliveryId, "deliveryId");
        leaseOwner = WebhookStoreRules.RequireId(leaseOwner, "leaseOwner");
        WebhookStoreRules.ValidateAttempts(attempts);
        WebhookStoreRules.ValidateResponseStatus(responseStatus);
        var nowUtc = now.ToUniversalTime();
        var expiresUtc = WebhookRetention.ExpiryFrom(nowUtc, retentionDays);
        UseOrganizationScope(organizationId);
        await using var transaction = await _context.Database
            .BeginTransactionAsync(cancellationToken)
            .ConfigureAwait(false);
        var affected = await _context.Deliveries
            .Where(item => item.OrganizationId == organizationId
                && item.DeliveryId == deliveryId
                && item.Status == WebhookDeliveryStatuses.Dispatching
                && item.LeaseOwner == leaseOwner)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(item => item.Status, WebhookDeliveryStatuses.Succeeded)
                .SetProperty(item => item.Attempts, attempts)
                .SetProperty(item => item.LeaseOwner, (string?)null)
                .SetProperty(item => item.LeaseExpiresAt, (DateTimeOffset?)null)
                .SetProperty(item => item.LastErrorCode, (string?)null)
                .SetProperty(item => item.LastError, (string?)null)
                .SetProperty(item => item.ResponseStatus, responseStatus)
                .SetProperty(item => item.UpdatedAt, nowUtc)
                .SetProperty(item => item.CompletedAt, nowUtc), cancellationToken)
            .ConfigureAwait(false);
        if (affected != 1)
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return false;
        }

        await _context.Deliveries
            .Where(item => item.OrganizationId == organizationId
                && item.DeliveryId == deliveryId
                && item.ExpiresAt < expiresUtc)
            .ExecuteUpdateAsync(
                setters => setters.SetProperty(item => item.ExpiresAt, expiresUtc),
                cancellationToken)
            .ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    public async Task<bool> ReleaseSuccessfulDeliveryForAuditFailureAsync(
        string organizationId,
        string deliveryId,
        int completedAttempts,
        int restoredAttempts,
        int responseStatus,
        DateTimeOffset now,
        DateTimeOffset nextAttemptAt,
        CancellationToken cancellationToken)
    {
        organizationId = WebhookStoreRules.RequireOrganization(organizationId);
        deliveryId = WebhookStoreRules.RequireId(deliveryId, "deliveryId");
        WebhookStoreRules.ValidateAttempts(completedAttempts);
        WebhookStoreRules.ValidateAttempts(restoredAttempts);
        WebhookStoreRules.ValidateResponseStatus(responseStatus);
        var nowUtc = now.ToUniversalTime();
        var nextUtc = nextAttemptAt.ToUniversalTime();
        UseOrganizationScope(organizationId);
        var affected = await _context.Deliveries
            .Where(item => item.OrganizationId == organizationId
                && item.DeliveryId == deliveryId
                && item.Status == WebhookDeliveryStatuses.Succeeded
                && item.Attempts == completedAttempts
                && item.ResponseStatus == responseStatus)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(item => item.Status, WebhookDeliveryStatuses.Pending)
                .SetProperty(item => item.Attempts, restoredAttempts)
                .SetProperty(item => item.LeaseOwner, (string?)null)
                .SetProperty(item => item.LeaseExpiresAt, (DateTimeOffset?)null)
                .SetProperty(item => item.NextAttemptAt, nextUtc)
                .SetProperty(item => item.LastErrorCode, "audit.unavailable")
                .SetProperty(item => item.LastError, "The audit store is not available; success was not recorded.")
                .SetProperty(item => item.ResponseStatus, (int?)null)
                .SetProperty(item => item.UpdatedAt, nowUtc)
                .SetProperty(item => item.CompletedAt, (DateTimeOffset?)null), cancellationToken)
            .ConfigureAwait(false);
        return affected == 1;
    }

    public async Task<bool> RevertDeliveryRetryForAuditFailureAsync(
        string organizationId,
        string deliveryId,
        int completedAttempts,
        int restoredAttempts,
        string errorCode,
        DateTimeOffset scheduledNextAttemptAt,
        DateTimeOffset now,
        DateTimeOffset nextAttemptAt,
        CancellationToken cancellationToken)
    {
        organizationId = WebhookStoreRules.RequireOrganization(organizationId);
        deliveryId = WebhookStoreRules.RequireId(deliveryId, "deliveryId");
        WebhookStoreRules.ValidateAttempts(completedAttempts);
        WebhookStoreRules.ValidateAttempts(restoredAttempts);
        WebhookStoreRules.ValidateError(errorCode, null, null);
        var scheduledUtc = scheduledNextAttemptAt.ToUniversalTime();
        var nowUtc = now.ToUniversalTime();
        var nextUtc = nextAttemptAt.ToUniversalTime();
        UseOrganizationScope(organizationId);
        var affected = await _context.Deliveries
            .Where(item => item.OrganizationId == organizationId
                && item.DeliveryId == deliveryId
                && item.Status == WebhookDeliveryStatuses.Pending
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

    public async Task<bool> RevertFailedDeliveryForAuditFailureAsync(
        string organizationId,
        string deliveryId,
        int completedAttempts,
        int restoredAttempts,
        string errorCode,
        int? responseStatus,
        DateTimeOffset now,
        DateTimeOffset nextAttemptAt,
        CancellationToken cancellationToken)
    {
        organizationId = WebhookStoreRules.RequireOrganization(organizationId);
        deliveryId = WebhookStoreRules.RequireId(deliveryId, "deliveryId");
        WebhookStoreRules.ValidateAttempts(completedAttempts);
        WebhookStoreRules.ValidateAttempts(restoredAttempts);
        WebhookStoreRules.ValidateError(errorCode, null, responseStatus);
        var nowUtc = now.ToUniversalTime();
        var nextUtc = nextAttemptAt.ToUniversalTime();
        UseOrganizationScope(organizationId);
        var affected = await _context.Deliveries
            .Where(item => item.OrganizationId == organizationId
                && item.DeliveryId == deliveryId
                && item.Status == WebhookDeliveryStatuses.Failed
                && item.Attempts == completedAttempts
                && item.LastErrorCode == errorCode
                && item.ResponseStatus == responseStatus)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(item => item.Status, WebhookDeliveryStatuses.Pending)
                .SetProperty(item => item.Attempts, restoredAttempts)
                .SetProperty(item => item.NextAttemptAt, nextUtc)
                .SetProperty(item => item.LastErrorCode, "audit.unavailable")
                .SetProperty(item => item.LastError, "The audit store is not available; the failure was not recorded.")
                .SetProperty(item => item.UpdatedAt, nowUtc)
                .SetProperty(item => item.CompletedAt, (DateTimeOffset?)null), cancellationToken)
            .ConfigureAwait(false);
        return affected == 1;
    }

    public async Task<bool> ScheduleDeliveryRetryAsync(
        string organizationId,
        string deliveryId,
        string leaseOwner,
        int attempts,
        string errorCode,
        string? errorText,
        int? responseStatus,
        DateTimeOffset nextAttemptAt,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        organizationId = WebhookStoreRules.RequireOrganization(organizationId);
        deliveryId = WebhookStoreRules.RequireId(deliveryId, "deliveryId");
        leaseOwner = WebhookStoreRules.RequireId(leaseOwner, "leaseOwner");
        WebhookStoreRules.ValidateAttempts(attempts);
        WebhookStoreRules.ValidateError(errorCode, errorText, responseStatus);
        var nextUtc = nextAttemptAt.ToUniversalTime();
        var nowUtc = now.ToUniversalTime();
        UseOrganizationScope(organizationId);
        var affected = await _context.Deliveries
            .Where(item => item.OrganizationId == organizationId
                && item.DeliveryId == deliveryId
                && item.Status == WebhookDeliveryStatuses.Dispatching
                && item.LeaseOwner == leaseOwner)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(item => item.Status, WebhookDeliveryStatuses.Pending)
                .SetProperty(item => item.Attempts, attempts)
                .SetProperty(item => item.LeaseOwner, (string?)null)
                .SetProperty(item => item.LeaseExpiresAt, (DateTimeOffset?)null)
                .SetProperty(item => item.NextAttemptAt, nextUtc)
                .SetProperty(item => item.LastErrorCode, errorCode)
                .SetProperty(item => item.LastError, errorText)
                .SetProperty(item => item.ResponseStatus, responseStatus)
                .SetProperty(item => item.UpdatedAt, nowUtc)
                .SetProperty(item => item.CompletedAt, (DateTimeOffset?)null), cancellationToken)
            .ConfigureAwait(false);
        return affected == 1;
    }

    public async Task<bool> FailDeliveryAsync(
        string organizationId,
        string deliveryId,
        string leaseOwner,
        int attempts,
        string errorCode,
        string? errorText,
        int? responseStatus,
        DateTimeOffset now,
        int retentionDays,
        CancellationToken cancellationToken)
    {
        organizationId = WebhookStoreRules.RequireOrganization(organizationId);
        deliveryId = WebhookStoreRules.RequireId(deliveryId, "deliveryId");
        leaseOwner = WebhookStoreRules.RequireId(leaseOwner, "leaseOwner");
        WebhookStoreRules.ValidateAttempts(attempts);
        WebhookStoreRules.ValidateError(errorCode, errorText, responseStatus);
        var nowUtc = now.ToUniversalTime();
        var expiresUtc = WebhookRetention.ExpiryFrom(nowUtc, retentionDays);
        UseOrganizationScope(organizationId);
        await using var transaction = await _context.Database
            .BeginTransactionAsync(cancellationToken)
            .ConfigureAwait(false);
        var affected = await _context.Deliveries
            .Where(item => item.OrganizationId == organizationId
                && item.DeliveryId == deliveryId
                && item.Status == WebhookDeliveryStatuses.Dispatching
                && item.LeaseOwner == leaseOwner)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(item => item.Status, WebhookDeliveryStatuses.Failed)
                .SetProperty(item => item.Attempts, attempts)
                .SetProperty(item => item.LeaseOwner, (string?)null)
                .SetProperty(item => item.LeaseExpiresAt, (DateTimeOffset?)null)
                .SetProperty(item => item.LastErrorCode, errorCode)
                .SetProperty(item => item.LastError, errorText)
                .SetProperty(item => item.ResponseStatus, responseStatus)
                .SetProperty(item => item.UpdatedAt, nowUtc)
                .SetProperty(item => item.CompletedAt, nowUtc), cancellationToken)
            .ConfigureAwait(false);
        if (affected != 1)
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return false;
        }

        await _context.Deliveries
            .Where(item => item.OrganizationId == organizationId
                && item.DeliveryId == deliveryId
                && item.ExpiresAt < expiresUtc)
            .ExecuteUpdateAsync(
                setters => setters.SetProperty(item => item.ExpiresAt, expiresUtc),
                cancellationToken)
            .ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    public async Task<bool> ReleaseDeliveryClaimAsync(
        string organizationId,
        string deliveryId,
        string leaseOwner,
        string errorCode,
        string? errorText,
        DateTimeOffset now,
        DateTimeOffset nextAttemptAt,
        CancellationToken cancellationToken)
    {
        organizationId = WebhookStoreRules.RequireOrganization(organizationId);
        deliveryId = WebhookStoreRules.RequireId(deliveryId, "deliveryId");
        leaseOwner = WebhookStoreRules.RequireId(leaseOwner, "leaseOwner");
        WebhookStoreRules.ValidateError(errorCode, errorText, null);
        var nowUtc = now.ToUniversalTime();
        var nextUtc = nextAttemptAt.ToUniversalTime();
        UseOrganizationScope(organizationId);
        var affected = await _context.Deliveries
            .Where(item => item.OrganizationId == organizationId
                && item.DeliveryId == deliveryId
                && item.Status == WebhookDeliveryStatuses.Dispatching
                && item.LeaseOwner == leaseOwner)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(item => item.Status, WebhookDeliveryStatuses.Pending)
                .SetProperty(item => item.LeaseOwner, (string?)null)
                .SetProperty(item => item.LeaseExpiresAt, (DateTimeOffset?)null)
                .SetProperty(item => item.NextAttemptAt, nextUtc)
                .SetProperty(item => item.LastErrorCode, errorCode)
                .SetProperty(item => item.LastError, errorText)
                .SetProperty(item => item.UpdatedAt, nowUtc), cancellationToken)
            .ConfigureAwait(false);
        return affected == 1;
    }

    public async Task<WebhookDeliveryUnknownResult?> MarkDeliveryUnknownAsync(
        string organizationId,
        string deliveryId,
        string leaseOwner,
        int attempts,
        string reasonCode,
        string? detail,
        int? responseStatus,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        organizationId = WebhookStoreRules.RequireOrganization(organizationId);
        deliveryId = WebhookStoreRules.RequireId(deliveryId, "deliveryId");
        leaseOwner = WebhookStoreRules.RequireId(leaseOwner, "leaseOwner");
        WebhookStoreRules.ValidateAttempts(attempts);
        WebhookStoreRules.ValidateError(reasonCode, detail, responseStatus);
        var nowUtc = now.ToUniversalTime();
        UseOrganizationScope(organizationId);
        await using var transaction = await _context.Database
            .BeginTransactionAsync(cancellationToken)
            .ConfigureAwait(false);
        var current = await _context.Deliveries
            .AsNoTracking()
            .SingleOrDefaultAsync(
                item => item.OrganizationId == organizationId && item.DeliveryId == deliveryId,
                cancellationToken)
            .ConfigureAwait(false);
        if (current is null
            || current.Status != WebhookDeliveryStatuses.Dispatching
            || !string.Equals(current.LeaseOwner, leaseOwner, StringComparison.Ordinal))
        {
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return null;
        }

        var affected = await _context.Deliveries
            .Where(item => item.OrganizationId == organizationId
                && item.DeliveryId == deliveryId
                && item.Status == WebhookDeliveryStatuses.Dispatching
                && item.LeaseOwner == leaseOwner)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(item => item.Status, WebhookDeliveryStatuses.Unknown)
                .SetProperty(item => item.Attempts, attempts)
                .SetProperty(item => item.LeaseOwner, (string?)null)
                .SetProperty(item => item.LeaseExpiresAt, (DateTimeOffset?)null)
                .SetProperty(item => item.LastErrorCode, reasonCode)
                .SetProperty(item => item.LastError, detail)
                .SetProperty(item => item.ResponseStatus, responseStatus)
                .SetProperty(item => item.UpdatedAt, nowUtc)
                .SetProperty(item => item.CompletedAt, nowUtc), cancellationToken)
            .ConfigureAwait(false);
        if (affected != 1)
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return null;
        }

        var exception = new WebhookDeliveryExceptionRecord(
            WebhookIds.NewExceptionId(),
            organizationId,
            deliveryId,
            current.SubscriptionId,
            WebhookDeliveryExceptionStatuses.Open,
            reasonCode,
            detail ?? "The delivery outcome is unknown.",
            null,
            nowUtc,
            null,
            nowUtc);
        _context.DeliveryExceptions.Add(ToEntity(exception));
        await _context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        var updated = await _context.Deliveries
            .AsNoTracking()
            .SingleAsync(item => item.OrganizationId == organizationId && item.DeliveryId == deliveryId,
                cancellationToken)
            .ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new WebhookDeliveryUnknownResult(ToRecord(updated), exception);
    }

    public async Task<WebhookDeliveryRecord?> RetryFailedDeliveryAsync(
        string organizationId,
        string deliveryId,
        DateTimeOffset now,
        int retentionDays,
        CancellationToken cancellationToken)
    {
        organizationId = WebhookStoreRules.RequireOrganization(organizationId);
        deliveryId = WebhookStoreRules.RequireId(deliveryId, "deliveryId");
        var nowUtc = now.ToUniversalTime();
        var expiresAt = WebhookRetention.ExpiryFrom(nowUtc, retentionDays);
        UseOrganizationScope(organizationId);
        await using var transaction = await _context.Database
            .BeginTransactionAsync(cancellationToken)
            .ConfigureAwait(false);
        var current = await _context.Deliveries
            .AsNoTracking()
            .SingleOrDefaultAsync(
                item => item.OrganizationId == organizationId && item.DeliveryId == deliveryId,
                cancellationToken)
            .ConfigureAwait(false);
        if (current is null)
        {
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return null;
        }

        if (current.Status != WebhookDeliveryStatuses.Failed)
        {
            throw new WebhookConflictException("Only a failed delivery can be retried.");
        }

        await _context.Deliveries
            .Where(item => item.OrganizationId == organizationId && item.DeliveryId == deliveryId)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(item => item.Status, WebhookDeliveryStatuses.Pending)
                .SetProperty(item => item.Attempts, 0)
                .SetProperty(item => item.LeaseOwner, (string?)null)
                .SetProperty(item => item.LeaseExpiresAt, (DateTimeOffset?)null)
                .SetProperty(item => item.NextAttemptAt, nowUtc)
                .SetProperty(item => item.LastErrorCode, (string?)null)
                .SetProperty(item => item.LastError, (string?)null)
                .SetProperty(item => item.ResponseStatus, (int?)null)
                .SetProperty(item => item.UpdatedAt, nowUtc)
                .SetProperty(item => item.CompletedAt, (DateTimeOffset?)null)
                .SetProperty(item => item.ExpiresAt, expiresAt), cancellationToken)
            .ConfigureAwait(false);
        var updated = await _context.Deliveries
            .AsNoTracking()
            .SingleAsync(item => item.OrganizationId == organizationId && item.DeliveryId == deliveryId,
                cancellationToken)
            .ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return ToRecord(updated);
    }

    public async Task<WebhookDeliveryExceptionRecord?> ResolveDeliveryExceptionAsync(
        string organizationId,
        string exceptionId,
        string note,
        DateTimeOffset now,
        int retentionDays,
        CancellationToken cancellationToken)
    {
        organizationId = WebhookStoreRules.RequireOrganization(organizationId);
        exceptionId = WebhookStoreRules.RequireId(exceptionId, "exceptionId");
        var cleanNote = WebhookStoreRules.ValidateNote(note);
        var nowUtc = now.ToUniversalTime();
        var expiresAt = WebhookRetention.ExpiryFrom(nowUtc, retentionDays);
        UseOrganizationScope(organizationId);
        await using var transaction = await _context.Database
            .BeginTransactionAsync(cancellationToken)
            .ConfigureAwait(false);
        var current = await _context.DeliveryExceptions
            .AsNoTracking()
            .SingleOrDefaultAsync(
                item => item.OrganizationId == organizationId && item.ExceptionId == exceptionId,
                cancellationToken)
            .ConfigureAwait(false);
        if (current is null)
        {
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return null;
        }

        if (current.Status != WebhookDeliveryExceptionStatuses.Open)
        {
            throw new WebhookConflictException("The delivery exception is already resolved.");
        }

        await _context.DeliveryExceptions
            .Where(item => item.OrganizationId == organizationId && item.ExceptionId == exceptionId)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(item => item.Status, WebhookDeliveryExceptionStatuses.Resolved)
                .SetProperty(item => item.ResolutionNote, cleanNote)
                .SetProperty(item => item.ResolvedAt, nowUtc)
                .SetProperty(item => item.UpdatedAt, nowUtc), cancellationToken)
            .ConfigureAwait(false);
        await _context.Deliveries
            .Where(item => item.OrganizationId == organizationId && item.DeliveryId == current.DeliveryId)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(item => item.UpdatedAt, nowUtc), cancellationToken)
            .ConfigureAwait(false);
        await _context.Deliveries
            .Where(item => item.OrganizationId == organizationId
                && item.DeliveryId == current.DeliveryId
                && item.ExpiresAt < expiresAt)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(item => item.ExpiresAt, expiresAt), cancellationToken)
            .ConfigureAwait(false);
        var resolved = await _context.DeliveryExceptions
            .AsNoTracking()
            .SingleAsync(item => item.OrganizationId == organizationId && item.ExceptionId == exceptionId,
                cancellationToken)
            .ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return ToRecord(resolved);
    }
}
