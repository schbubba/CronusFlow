using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using CronusFlow.Data;
using CronusFlow.Email;

namespace CronusFlow.Email.Data;

internal sealed partial class EmailRepository
{
    public EmailTriggerJobRecord? GetInboundTrigger(string organizationId, string triggerId)
    {
        organizationId = EmailValidation.RequireSafeId(organizationId, "organizationId");
        triggerId = EmailValidation.RequireSafeId(triggerId, "triggerId");
        lock (_gate)
        {
            using var context = Open(organizationId);
            return ReadTrigger(context, organizationId, triggerId) is { } entity ? ToTrigger(entity) : null;
        }
    }

    public IReadOnlyList<EmailTriggerJobRecord> ListInboundTriggers(
        string organizationId,
        string? bindingId = null,
        string? status = null,
        int limit = 50)
    {
        organizationId = EmailValidation.RequireSafeId(organizationId, "organizationId");
        if (status is not null && !EmailTriggerStatuses.IsValid(status))
        {
            throw new EmailValidationException("trigger status is not valid.");
        }

        limit = Math.Clamp(limit, 1, 100);
        var bindingFilter = string.IsNullOrWhiteSpace(bindingId) ? null : bindingId;
        lock (_gate)
        {
            using var context = Open(organizationId);
            var query = context.TriggerJobs.AsNoTracking()
                .Where(item => item.OrganizationId == organizationId);
            if (bindingFilter is not null)
            {
                query = query.Where(item => item.BindingId == bindingFilter);
            }

            if (status is not null)
            {
                query = query.Where(item => item.Status == status);
            }

            return query
                .OrderByDescending(item => item.CreatedAt)
                .ThenByDescending(item => item.TriggerId)
                .Take(limit)
                .ToList()
                .Select(ToTrigger)
                .ToArray();
        }
    }

    public IReadOnlyList<EmailTriggerJobRecord> ListDueInboundTriggers(
        DateTimeOffset now,
        int limit = 20)
    {
        limit = Math.Clamp(limit, 1, 100);
        var nowUtc = now.ToUniversalTime();
        lock (_gate)
        {
            using var context = OpenTrusted("background-worker");
            return context.TriggerJobs.AsNoTracking()
                .Where(item => item.Status == EmailTriggerStatuses.Pending
                    && item.NextAttemptAt <= nowUtc
                    && (item.LeaseExpiresAt == null || item.LeaseExpiresAt <= nowUtc))
                .OrderBy(item => item.NextAttemptAt)
                .ThenBy(item => item.TriggerId)
                .Take(limit)
                .ToList()
                .Select(ToTrigger)
                .ToArray();
        }
    }

    public int ReapExpiredInboundTriggerLeases(DateTimeOffset now)
    {
        var nowUtc = now.ToUniversalTime();
        lock (_gate)
        {
            using var context = OpenTrusted("background-worker");
            return context.TriggerJobs
                .Where(item => item.Status == EmailTriggerStatuses.Dispatching
                    && item.LeaseExpiresAt != null
                    && item.LeaseExpiresAt <= nowUtc)
                .ExecuteUpdate(setters => setters
                    .SetProperty(item => item.Status,
                        item => item.Attempts < item.MaxAttempts
                            ? EmailTriggerStatuses.Pending
                            : EmailTriggerStatuses.Failed)
                    .SetProperty(item => item.LeaseOwner, (string?)null)
                    .SetProperty(item => item.LeaseExpiresAt, (DateTimeOffset?)null)
                    .SetProperty(item => item.NextAttemptAt, nowUtc)
                    .SetProperty(item => item.LastErrorCode, "trigger.unavailable")
                    .SetProperty(item => item.LastError, "The trigger lease expired.")
                    .SetProperty(item => item.UpdatedAt, nowUtc)
                    .SetProperty(item => item.CompletedAt,
                        item => item.Attempts < item.MaxAttempts ? (DateTimeOffset?)null : nowUtc));
        }
    }

    public EmailTriggerJobRecord? TryLeaseInboundTrigger(
        string organizationId,
        string triggerId,
        string leaseOwner,
        DateTimeOffset now,
        int leaseSeconds = EmailInboundLimits.TriggerLeaseSeconds)
    {
        organizationId = EmailValidation.RequireSafeId(organizationId, "organizationId");
        triggerId = EmailValidation.RequireSafeId(triggerId, "triggerId");
        leaseOwner = EmailValidation.RequireSafeId(leaseOwner, "leaseOwner");
        var nowUtc = now.ToUniversalTime();
        var leaseUtc = nowUtc.AddSeconds(leaseSeconds);
        lock (_gate)
        {
            using var context = Open(organizationId);
            using var transaction = context.Database.BeginTransaction();
            var current = ReadTrigger(context, organizationId, triggerId);
            if (current is null || current.Status != EmailTriggerStatuses.Pending
                || current.NextAttemptAt > nowUtc
                || (current.LeaseExpiresAt is not null && current.LeaseExpiresAt > nowUtc)
                || current.Attempts >= current.MaxAttempts)
            {
                transaction.Rollback();
                return null;
            }

            var affected = context.TriggerJobs
                .Where(item => item.OrganizationId == organizationId
                    && item.TriggerId == triggerId
                    && item.Status == EmailTriggerStatuses.Pending)
                .ExecuteUpdate(setters => setters
                    .SetProperty(item => item.Status, EmailTriggerStatuses.Dispatching)
                    .SetProperty(item => item.LeaseOwner, leaseOwner)
                    .SetProperty(item => item.LeaseExpiresAt, leaseUtc)
                    .SetProperty(item => item.Attempts, item => item.Attempts + 1)
                    .SetProperty(item => item.UpdatedAt, nowUtc));
            if (affected != 1)
            {
                transaction.Rollback();
                return null;
            }

            transaction.Commit();
            return ReadTrigger(context, organizationId, triggerId) is { } updated ? ToTrigger(updated) : null;
        }
    }

    public bool CompleteInboundTriggerSuccess(
        string organizationId,
        string triggerId,
        string leaseOwner,
        string runId,
        DateTimeOffset now)
    {
        organizationId = EmailValidation.RequireSafeId(organizationId, "organizationId");
        triggerId = EmailValidation.RequireSafeId(triggerId, "triggerId");
        leaseOwner = EmailValidation.RequireSafeId(leaseOwner, "leaseOwner");
        runId = EmailValidation.RequireSafeId(runId, "runId");
        var nowUtc = now.ToUniversalTime();
        lock (_gate)
        {
            using var context = Open(organizationId);
            return context.TriggerJobs
                .Where(item => item.OrganizationId == organizationId
                    && item.TriggerId == triggerId
                    && item.Status == EmailTriggerStatuses.Dispatching
                    && item.LeaseOwner == leaseOwner)
                .ExecuteUpdate(setters => setters
                    .SetProperty(item => item.Status, EmailTriggerStatuses.Succeeded)
                    .SetProperty(item => item.RunId, runId)
                    .SetProperty(item => item.LeaseOwner, (string?)null)
                    .SetProperty(item => item.LeaseExpiresAt, (DateTimeOffset?)null)
                    .SetProperty(item => item.LastErrorCode, (string?)null)
                    .SetProperty(item => item.LastError, (string?)null)
                    .SetProperty(item => item.UpdatedAt, nowUtc)
                    .SetProperty(item => item.CompletedAt, nowUtc)) == 1;
        }
    }

    public EmailTriggerJobRecord RecordInboundTriggerFailure(
        string organizationId,
        string triggerId,
        string leaseOwner,
        string errorCode,
        string error,
        bool retryable,
        DateTimeOffset now)
    {
        organizationId = EmailValidation.RequireSafeId(organizationId, "organizationId");
        triggerId = EmailValidation.RequireSafeId(triggerId, "triggerId");
        leaseOwner = EmailValidation.RequireSafeId(leaseOwner, "leaseOwner");
        errorCode = RequireErrorCode(errorCode);
        error = BoundError(error);
        var nowUtc = now.ToUniversalTime();
        lock (_gate)
        {
            using var context = Open(organizationId);
            using var transaction = context.Database.BeginTransaction();
            var current = context.TriggerJobs.SingleOrDefault(
                item => item.OrganizationId == organizationId && item.TriggerId == triggerId)
                ?? throw new EmailNotFoundException("The email trigger was not found.");
            if (current.Status != EmailTriggerStatuses.Dispatching
                || current.LeaseOwner != leaseOwner)
            {
                transaction.Rollback();
                return ToTrigger(current);
            }

            var canRetry = retryable && current.Attempts < current.MaxAttempts;
            current.Status = canRetry ? EmailTriggerStatuses.Pending : EmailTriggerStatuses.Failed;
            current.LeaseOwner = null;
            current.LeaseExpiresAt = null;
            current.NextAttemptAt = canRetry ? nowUtc.Add(BackoffFor(current.Attempts)) : nowUtc;
            current.LastErrorCode = errorCode;
            current.LastError = error;
            current.UpdatedAt = nowUtc;
            current.CompletedAt = canRetry ? null : nowUtc;
            context.SaveChanges();
            transaction.Commit();
            return ToTrigger(current);
        }
    }

    public EmailTriggerJobRecord RetryFailedInboundTrigger(
        string organizationId,
        string triggerId,
        DateTimeOffset now)
    {
        organizationId = EmailValidation.RequireSafeId(organizationId, "organizationId");
        triggerId = EmailValidation.RequireSafeId(triggerId, "triggerId");
        var nowUtc = now.ToUniversalTime();
        lock (_gate)
        {
            using var context = Open(organizationId);
            using var transaction = context.Database.BeginTransaction();
            var current = context.TriggerJobs.SingleOrDefault(
                item => item.OrganizationId == organizationId && item.TriggerId == triggerId)
                ?? throw new EmailNotFoundException("The email trigger was not found.");
            if (current.Status != EmailTriggerStatuses.Failed)
            {
                throw new EmailStateException(
                    "email.trigger.not_failed",
                    "Only a failed inbound trigger can be retried.");
            }

            current.Status = EmailTriggerStatuses.Pending;
            current.Attempts = 0;
            current.LeaseOwner = null;
            current.LeaseExpiresAt = null;
            current.NextAttemptAt = nowUtc;
            current.LastErrorCode = null;
            current.LastError = null;
            current.UpdatedAt = nowUtc;
            current.CompletedAt = null;
            context.SaveChanges();
            transaction.Commit();
            return ToTrigger(current);
        }
    }

    public int CountRecentInboundTriggers(string organizationId, string bindingId, DateTimeOffset since)
    {
        organizationId = EmailValidation.RequireSafeId(organizationId, "organizationId");
        bindingId = EmailValidation.RequireSafeId(bindingId, "bindingId");
        var sinceUtc = since.ToUniversalTime();
        lock (_gate)
        {
            using var context = Open(organizationId);
            return context.TriggerJobs.Count(item => item.OrganizationId == organizationId
                && item.BindingId == bindingId
                && item.CreatedAt >= sinceUtc);
        }
    }

    public int FailPendingInboundTriggersForBinding(
        string organizationId,
        string bindingId,
        string reasonCode,
        string detail,
        DateTimeOffset now)
    {
        organizationId = EmailValidation.RequireSafeId(organizationId, "organizationId");
        bindingId = EmailValidation.RequireSafeId(bindingId, "bindingId");
        reasonCode = RequireErrorCode(reasonCode);
        detail = BoundError(detail);
        var nowUtc = now.ToUniversalTime();
        lock (_gate)
        {
            using var context = Open(organizationId);
            return context.TriggerJobs
                .Where(item => item.OrganizationId == organizationId
                    && item.BindingId == bindingId
                    && (item.Status == EmailTriggerStatuses.Pending
                        || item.Status == EmailTriggerStatuses.Dispatching))
                .ExecuteUpdate(setters => setters
                    .SetProperty(item => item.Status, EmailTriggerStatuses.Failed)
                    .SetProperty(item => item.LeaseOwner, (string?)null)
                    .SetProperty(item => item.LeaseExpiresAt, (DateTimeOffset?)null)
                    .SetProperty(item => item.LastErrorCode, reasonCode)
                    .SetProperty(item => item.LastError, detail)
                    .SetProperty(item => item.UpdatedAt, nowUtc)
                    .SetProperty(item => item.CompletedAt, nowUtc));
        }
    }
}
