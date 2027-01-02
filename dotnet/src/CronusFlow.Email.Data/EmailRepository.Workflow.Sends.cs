using Microsoft.EntityFrameworkCore;
using CronusFlow.Data;
using CronusFlow.Email;

namespace CronusFlow.Email.Data;

internal sealed partial class EmailRepository
{

    public EmailSendRecord? GetSend(string organizationId, string sendId)
    {
        organizationId = EmailValidation.RequireSafeId(organizationId, "organizationId");
        sendId = EmailValidation.RequireSafeId(sendId, "sendId");
        lock (_gate)
        {
            using var context = Open(organizationId);
            return ReadSend(context, organizationId, sendId) is { } entity ? ToSend(entity) : null;
        }
    }

    public EmailSendRecord? GetSendForDraft(string organizationId, string draftId, string? status = null)
    {
        organizationId = EmailValidation.RequireSafeId(organizationId, "organizationId");
        draftId = EmailValidation.RequireSafeId(draftId, "draftId");
        lock (_gate)
        {
            using var context = Open(organizationId);
            var query = context.Sends.AsNoTracking()
                .Where(item => item.OrganizationId == organizationId && item.DraftId == draftId);
            if (status is not null)
            {
                query = query.Where(item => item.Status == status);
            }

            return query.OrderByDescending(item => item.CreatedAt).ThenBy(item => item.SendId).FirstOrDefault()
                is { } entity ? ToSend(entity) : null;
        }
    }

    public IReadOnlyList<EmailSendRecord> ListSends(
        string organizationId,
        string? projectId = null,
        string? status = null,
        int limit = 50)
    {
        organizationId = EmailValidation.RequireSafeId(organizationId, "organizationId");
        if (status is not null && !EmailSendStatuses.IsValid(status))
        {
            throw new EmailValidationException("send status is not valid.");
        }

        limit = Math.Clamp(limit, 1, 100);
        var projectFilter = string.IsNullOrWhiteSpace(projectId) ? null : projectId;
        lock (_gate)
        {
            using var context = Open(organizationId);
            var query = context.Sends.AsNoTracking()
                .Where(item => item.OrganizationId == organizationId);
            if (status is not null)
            {
                query = query.Where(item => item.Status == status);
            }

            if (projectFilter is not null)
            {
                var draftIds = context.Drafts.AsNoTracking()
                    .Where(item => item.OrganizationId == organizationId
                        && item.ProjectId == projectFilter)
                    .Select(item => item.DraftId);
                query = query.Where(item => draftIds.Contains(item.DraftId));
            }

            return query
                .OrderByDescending(item => item.CreatedAt)
                .ThenBy(item => item.SendId)
                .Take(limit)
                .ToList()
                .Select(ToSend)
                .ToArray();
        }
    }

    public IReadOnlyList<EmailSendRecord> ListDueSends(DateTimeOffset now, int limit = 20)
    {
        limit = Math.Clamp(limit, 1, 100);
        var nowUtc = now.ToUniversalTime();
        lock (_gate)
        {
            using var context = OpenTrusted("background-worker");
            return context.Sends.AsNoTracking()
                .Where(item => item.Status == EmailSendStatuses.Pending
                    && item.NextAttemptAt <= nowUtc
                    && (item.LeaseExpiresAt == null || item.LeaseExpiresAt <= nowUtc))
                .OrderBy(item => item.NextAttemptAt)
                .ThenBy(item => item.SendId)
                .Take(limit)
                .ToList()
                .Select(ToSend)
                .ToArray();
        }
    }

    public EmailSendRecord? TryLeaseSend(
        string organizationId,
        string sendId,
        string leaseOwner,
        DateTimeOffset now,
        int leaseSeconds = EmailWorkflowLimits.SendLeaseSeconds)
    {
        organizationId = EmailValidation.RequireSafeId(organizationId, "organizationId");
        sendId = EmailValidation.RequireSafeId(sendId, "sendId");
        leaseOwner = EmailValidation.RequireSafeId(leaseOwner, "leaseOwner");
        var nowUtc = now.ToUniversalTime();
        var leaseUtc = nowUtc.AddSeconds(leaseSeconds);
        lock (_gate)
        {
            using var context = Open(organizationId);
            using var transaction = context.Database.BeginTransaction();
            var current = ReadSend(context, organizationId, sendId);
            if (current is null || current.Status != EmailSendStatuses.Pending
                || current.NextAttemptAt > nowUtc
                || (current.LeaseExpiresAt is not null && current.LeaseExpiresAt > nowUtc)
                || current.Attempts >= current.MaxAttempts)
            {
                transaction.Rollback();
                return null;
            }

            var affected = context.Sends
                .Where(item => item.OrganizationId == organizationId
                    && item.SendId == sendId
                    && item.Status == EmailSendStatuses.Pending)
                .ExecuteUpdate(setters => setters
                    .SetProperty(item => item.Status, EmailSendStatuses.Dispatching)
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
            return ReadSend(context, organizationId, sendId) is { } updated ? ToSend(updated) : null;
        }
    }

    public EmailSendRecord MarkHandoffStarted(
        string organizationId,
        string sendId,
        string leaseOwner,
        DateTimeOffset now)
    {
        organizationId = EmailValidation.RequireSafeId(organizationId, "organizationId");
        sendId = EmailValidation.RequireSafeId(sendId, "sendId");
        var nowUtc = now.ToUniversalTime();
        lock (_gate)
        {
            using var context = Open(organizationId);
            using var transaction = context.Database.BeginTransaction();
            var current = ReadSend(context, organizationId, sendId)
                ?? throw new EmailNotFoundException("The email send was not found.");
            if (current.Status != EmailSendStatuses.Dispatching
                || current.LeaseOwner != leaseOwner
                || current.HandoffPhase != EmailHandoffPhases.None)
            {
                throw new EmailStateException(
                    "email.send.handoff_not_allowed",
                    "Only a leased pre-handoff send can start handoff.");
            }

            context.Sends
                .Where(item => item.OrganizationId == organizationId
                    && item.SendId == sendId
                    && item.Status == EmailSendStatuses.Dispatching
                    && item.LeaseOwner == leaseOwner)
                .ExecuteUpdate(setters => setters
                    .SetProperty(item => item.HandoffPhase, EmailHandoffPhases.HandoffStarted)
                    .SetProperty(item => item.HandoffStartedAt, nowUtc)
                    .SetProperty(item => item.UpdatedAt, nowUtc));
            transaction.Commit();
            return ToSend(ReadSend(context, organizationId, sendId)!);
        }
    }

    public EmailSendRecord CompleteSendAccepted(
        string organizationId,
        string sendId,
        string leaseOwner,
        DateTimeOffset now,
        string? providerMessageId,
        string? providerThreadId,
        string? rfcMessageId)
    {
        organizationId = EmailValidation.RequireSafeId(organizationId, "organizationId");
        sendId = EmailValidation.RequireSafeId(sendId, "sendId");
        var nowUtc = now.ToUniversalTime();
        var providerId = BoundOptional(providerMessageId, 256);
        var threadId = BoundOptional(providerThreadId, 256);
        var rfcId = BoundOptional(rfcMessageId, 512);
        lock (_gate)
        {
            using var context = Open(organizationId);
            using var transaction = context.Database.BeginTransaction();
            var current = context.Sends.SingleOrDefault(
                item => item.OrganizationId == organizationId && item.SendId == sendId)
                ?? throw new EmailNotFoundException("The email send was not found.");
            if (current.Status is EmailSendStatuses.Succeeded or EmailSendStatuses.Unknown
                or EmailSendStatuses.Cancelled)
            {
                transaction.Rollback();
                return ToSend(current);
            }

            current.Status = EmailSendStatuses.Succeeded;
            current.HandoffPhase = EmailHandoffPhases.ProviderAccepted;
            current.LeaseOwner = null;
            current.LeaseExpiresAt = null;
            current.LastErrorCode = null;
            current.LastError = null;
            current.ProviderMessageId = providerId;
            current.ProviderThreadId = threadId;
            current.RfcMessageId = rfcId;
            current.AcceptedAt = nowUtc;
            current.UpdatedAt = nowUtc;
            current.CompletedAt = nowUtc;
            context.SaveChanges();
            SetDraftStatus(context, organizationId, current.DraftId, EmailDraftStatuses.Sent, nowUtc);
            var connection = context.Connections.SingleOrDefault(
                item => item.OrganizationId == organizationId && item.ConnectionId == current.ConnectionId);
            if (connection is not null)
            {
                connection.LastVerifiedAt ??= nowUtc;
                connection.UpdatedAt = nowUtc;
                context.SaveChanges();
            }

            transaction.Commit();
            return ToSend(ReadSend(context, organizationId, sendId)!);
        }
    }

    public EmailSendRecord RecordSendFailure(
        string organizationId,
        string sendId,
        string leaseOwner,
        DateTimeOffset now,
        string errorCode,
        string error,
        bool retryable,
        bool handedOff,
        DateTimeOffset? nextAttemptAt = null)
    {
        organizationId = EmailValidation.RequireSafeId(organizationId, "organizationId");
        sendId = EmailValidation.RequireSafeId(sendId, "sendId");
        errorCode = RequireErrorCode(errorCode);
        error = BoundError(error);
        var nowUtc = now.ToUniversalTime();
        lock (_gate)
        {
            using var context = Open(organizationId);
            using var transaction = context.Database.BeginTransaction();
            var current = context.Sends.SingleOrDefault(
                item => item.OrganizationId == organizationId && item.SendId == sendId)
                ?? throw new EmailNotFoundException("The email send was not found.");
            if (current.Status == EmailSendStatuses.Succeeded)
            {
                transaction.Rollback();
                return ToSend(current);
            }

            if (retryable && current.Attempts < current.MaxAttempts && !handedOff)
            {
                var next = (nextAttemptAt ?? now.Add(BackoffFor(current.Attempts))).ToUniversalTime();
                current.Status = EmailSendStatuses.Pending;
                current.HandoffPhase = EmailHandoffPhases.None;
                current.HandoffStartedAt = null;
                current.LeaseOwner = null;
                current.LeaseExpiresAt = null;
                current.NextAttemptAt = next;
                current.LastErrorCode = errorCode;
                current.LastError = error;
                current.UpdatedAt = nowUtc;
            }
            else
            {
                current.Status = EmailSendStatuses.Failed;
                current.HandoffPhase = handedOff
                    ? EmailHandoffPhases.ProviderRejected
                    : EmailHandoffPhases.None;
                current.LeaseOwner = null;
                current.LeaseExpiresAt = null;
                current.LastErrorCode = errorCode;
                current.LastError = error;
                current.UpdatedAt = nowUtc;
                current.CompletedAt = nowUtc;
                current.FailureEnteredAt ??= nowUtc;
                SetDraftStatus(context, organizationId, current.DraftId, EmailDraftStatuses.Failed, nowUtc);
            }

            context.SaveChanges();
            transaction.Commit();
            return ToSend(ReadSend(context, organizationId, sendId)!);
        }
    }

    public EmailSendRecord MarkSendUnknown(
        string organizationId,
        string sendId,
        string? leaseOwner,
        DateTimeOffset now,
        string reasonCode,
        string detail)
    {
        organizationId = EmailValidation.RequireSafeId(organizationId, "organizationId");
        sendId = EmailValidation.RequireSafeId(sendId, "sendId");
        reasonCode = RequireErrorCode(reasonCode);
        detail = BoundError(detail);
        var nowUtc = now.ToUniversalTime();
        lock (_gate)
        {
            using var context = Open(organizationId);
            using var transaction = context.Database.BeginTransaction();
            var current = context.Sends.SingleOrDefault(
                item => item.OrganizationId == organizationId && item.SendId == sendId)
                ?? throw new EmailNotFoundException("The email send was not found.");
            if (current.Status == EmailSendStatuses.Succeeded)
            {
                transaction.Rollback();
                return ToSend(current);
            }

            current.Status = EmailSendStatuses.Unknown;
            current.LeaseOwner = null;
            current.LeaseExpiresAt = null;
            current.LastErrorCode = reasonCode;
            current.LastError = detail;
            current.UpdatedAt = nowUtc;
            current.CompletedAt ??= nowUtc;
            context.SaveChanges();
            OpenException(context, organizationId, current.SendId, current.ConnectionId,
                reasonCode, detail, retryable: false, nowUtc);
            SetDraftStatus(context, organizationId, current.DraftId, EmailDraftStatuses.Unknown, nowUtc);
            transaction.Commit();
            return ToSend(ReadSend(context, organizationId, sendId)!);
        }
    }

    public EmailSendRecord CancelQueuedSend(
        string organizationId,
        string sendId,
        DateTimeOffset now,
        string reasonCode = EmailSendReasonCodes.Cancelled)
    {
        organizationId = EmailValidation.RequireSafeId(organizationId, "organizationId");
        sendId = EmailValidation.RequireSafeId(sendId, "sendId");
        var nowUtc = now.ToUniversalTime();
        lock (_gate)
        {
            using var context = Open(organizationId);
            using var transaction = context.Database.BeginTransaction();
            var current = context.Sends.SingleOrDefault(
                item => item.OrganizationId == organizationId && item.SendId == sendId)
                ?? throw new EmailNotFoundException("The email send was not found.");
            if (current.Status is EmailSendStatuses.Succeeded or EmailSendStatuses.Unknown
                or EmailSendStatuses.Dispatching)
            {
                throw new EmailStateException(
                    "email.send.cannot_cancel",
                    "A dispatching, unknown or accepted send cannot be cancelled.");
            }

            current.Status = EmailSendStatuses.Cancelled;
            current.HandoffPhase = EmailHandoffPhases.None;
            current.LeaseOwner = null;
            current.LeaseExpiresAt = null;
            current.LastErrorCode = reasonCode;
            current.LastError = "The queued email send was cancelled.";
            current.UpdatedAt = nowUtc;
            current.CompletedAt = nowUtc;
            context.SaveChanges();
            SetDraftStatus(context, organizationId, current.DraftId, EmailDraftStatuses.Cancelled, nowUtc);
            transaction.Commit();
            return ToSend(ReadSend(context, organizationId, sendId)!);
        }
    }

    public EmailSendRecord RetryFailedSend(string organizationId, string sendId, DateTimeOffset now)
    {
        organizationId = EmailValidation.RequireSafeId(organizationId, "organizationId");
        sendId = EmailValidation.RequireSafeId(sendId, "sendId");
        var nowUtc = now.ToUniversalTime();
        lock (_gate)
        {
            using var context = Open(organizationId);
            using var transaction = context.Database.BeginTransaction();
            var current = context.Sends.SingleOrDefault(
                item => item.OrganizationId == organizationId && item.SendId == sendId)
                ?? throw new EmailNotFoundException("The email send was not found.");
            if (current.Status != EmailSendStatuses.Failed
                || current.HandoffPhase != EmailHandoffPhases.None)
            {
                throw new EmailStateException(
                    "email.send.retry_not_allowed",
                    "Only a failed pre-handoff send can be retried.");
            }

            if (current.LastErrorCode == EmailSendReasonCodes.ApprovalExpired)
            {
                throw new EmailStateException(
                    "email.send.approval_expired",
                    "The approval expired; create a new draft version and obtain a fresh approval.");
            }

            if (current.FailureEnteredAt is { } failedAt
                && failedAt.AddDays(EmailWorkflowLimits.FailedRetryWindowDays) <= nowUtc)
            {
                throw new EmailRetentionException(
                    EmailSendReasonCodes.RetryExpired,
                    "The failed-send retry window has expired.");
            }

            var draft = context.Drafts.AsNoTracking().SingleOrDefault(
                item => item.OrganizationId == organizationId && item.DraftId == current.DraftId)
                ?? throw new EmailNotFoundException("The email draft was not found.");
            if (draft.ContentPurgedAt is not null)
            {
                throw new EmailRetentionException(
                    EmailSendReasonCodes.RetryExpired,
                    "The draft content was purged; create and approve a new draft version.");
            }

            current.Status = EmailSendStatuses.Pending;
            current.HandoffPhase = EmailHandoffPhases.None;
            current.Attempts = 0;
            current.LeaseOwner = null;
            current.LeaseExpiresAt = null;
            current.NextAttemptAt = nowUtc;
            current.LastErrorCode = null;
            current.LastError = null;
            current.UpdatedAt = nowUtc;
            current.CompletedAt = null;
            context.SaveChanges();
            SetDraftStatus(context, organizationId, current.DraftId, EmailDraftStatuses.Queued, nowUtc);
            transaction.Commit();
            return ToSend(ReadSend(context, organizationId, sendId)!);
        }
    }
}
