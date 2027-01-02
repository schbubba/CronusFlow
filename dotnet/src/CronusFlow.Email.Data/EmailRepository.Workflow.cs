using Microsoft.EntityFrameworkCore;
using CronusFlow.Data;
using CronusFlow.Email;

namespace CronusFlow.Email.Data;

internal sealed partial class EmailRepository
{

    public EmailSendExceptionRecord? GetException(string organizationId, string exceptionId)
    {
        organizationId = EmailValidation.RequireSafeId(organizationId, "organizationId");
        exceptionId = EmailValidation.RequireSafeId(exceptionId, "exceptionId");
        lock (_gate)
        {
            using var context = Open(organizationId);
            return context.SendExceptions.AsNoTracking()
                .SingleOrDefault(item => item.OrganizationId == organizationId
                    && item.ExceptionId == exceptionId)
                is { } entity ? ToException(entity) : null;
        }
    }

    public IReadOnlyList<EmailSendExceptionRecord> ListExceptions(
        string organizationId,
        string? status = null,
        int limit = 50)
    {
        organizationId = EmailValidation.RequireSafeId(organizationId, "organizationId");
        limit = Math.Clamp(limit, 1, 100);
        lock (_gate)
        {
            using var context = Open(organizationId);
            var query = context.SendExceptions.AsNoTracking()
                .Where(item => item.OrganizationId == organizationId);
            if (status is not null)
            {
                query = query.Where(item => item.Status == status);
            }

            return query
                .OrderByDescending(item => item.CreatedAt)
                .ThenBy(item => item.ExceptionId)
                .Take(limit)
                .ToList()
                .Select(ToException)
                .ToArray();
        }
    }

    public EmailSendExceptionRecord ResolveException(
        string organizationId,
        string exceptionId,
        string actorUserId,
        string note,
        DateTimeOffset now)
    {
        organizationId = EmailValidation.RequireSafeId(organizationId, "organizationId");
        exceptionId = EmailValidation.RequireSafeId(exceptionId, "exceptionId");
        actorUserId = EmailValidation.RequireSafeId(actorUserId, "actorUserId");
        note = (note ?? string.Empty).Trim();
        if (note.Length is < 1 or > 500 || note.Any(char.IsControl))
        {
            throw new EmailValidationException("resolutionNote must be bounded printable text.");
        }

        var nowUtc = now.ToUniversalTime();
        lock (_gate)
        {
            using var context = Open(organizationId);
            using var transaction = context.Database.BeginTransaction();
            var current = context.SendExceptions.SingleOrDefault(
                item => item.OrganizationId == organizationId && item.ExceptionId == exceptionId)
                ?? throw new EmailNotFoundException("The email send exception was not found.");
            if (current.Status != EmailSendExceptionStatuses.Open)
            {
                throw new EmailStateException(
                    "email.send_exception.already_resolved",
                    "The email send exception is already resolved.");
            }

            current.Status = EmailSendExceptionStatuses.Resolved;
            current.ResolutionNote = note;
            current.ResolvedByUserId = actorUserId;
            current.ResolvedAt = nowUtc;
            current.UpdatedAt = nowUtc;
            context.SaveChanges();
            transaction.Commit();
            return ToException(current);
        }
    }

    public EmailSendExceptionRecord OpenAuditGapException(
        string organizationId, string sendId, DateTimeOffset now) =>
        OpenExceptionInternal(
            organizationId,
            sendId,
            EmailSendReasonCodes.AuditGap,
            "The provider-accepted send could not be recorded in the audit trail.",
            retryable: false,
            now);

    public EmailSendExceptionRecord OpenExceptionInternal(
        string organizationId,
        string sendId,
        string reasonCode,
        string detail,
        bool retryable,
        DateTimeOffset now)
    {
        organizationId = EmailValidation.RequireSafeId(organizationId, "organizationId");
        sendId = EmailValidation.RequireSafeId(sendId, "sendId");
        reasonCode = RequireErrorCode(reasonCode);
        detail = BoundError(detail);
        lock (_gate)
        {
            using var context = Open(organizationId);
            using var transaction = context.Database.BeginTransaction();
            var send = context.Sends.AsNoTracking().SingleOrDefault(
                item => item.OrganizationId == organizationId && item.SendId == sendId)
                ?? throw new EmailNotFoundException("The email send was not found.");
            var record = OpenException(
                context, organizationId, sendId, send.ConnectionId, reasonCode, detail, retryable, now);
            transaction.Commit();
            return record;
        }
    }

    public int ReapExpiredSendLeases(DateTimeOffset now)
    {
        var nowUtc = now.ToUniversalTime();
        lock (_gate)
        {
            using var context = OpenTrusted("background-worker");
            using var transaction = context.Database.BeginTransaction();
            var expired = context.Sends
                .Where(item => item.Status == EmailSendStatuses.Dispatching
                    && item.LeaseExpiresAt != null
                    && item.LeaseExpiresAt <= nowUtc)
                .ToList();
            var handled = 0;
            foreach (var send in expired)
            {
                if (send.HandoffPhase == EmailHandoffPhases.None)
                {
                    send.Status = EmailSendStatuses.Pending;
                    send.HandoffPhase = EmailHandoffPhases.None;
                    send.LeaseOwner = null;
                    send.LeaseExpiresAt = null;
                    send.NextAttemptAt = nowUtc;
                    send.LastErrorCode = EmailSendReasonCodes.ProviderRetryable;
                    send.LastError = "The dispatch lease expired before handoff.";
                    send.UpdatedAt = nowUtc;
                }
                else
                {
                    send.Status = EmailSendStatuses.Unknown;
                    send.LeaseOwner = null;
                    send.LeaseExpiresAt = null;
                    send.LastErrorCode = EmailSendReasonCodes.ProviderUnknown;
                    send.LastError = "The dispatch lease expired after handoff started.";
                    send.UpdatedAt = nowUtc;
                    send.CompletedAt ??= nowUtc;
                    context.SaveChanges();
                    OpenException(context, send.OrganizationId, send.SendId, send.ConnectionId,
                        EmailSendReasonCodes.ProviderUnknown,
                        "The provider may have accepted the message before the lease expired.",
                        retryable: false, nowUtc);
                    SetDraftStatus(context, send.OrganizationId, send.DraftId,
                        EmailDraftStatuses.Unknown, nowUtc);
                }

                handled++;
            }

            context.SaveChanges();
            transaction.Commit();
            return handled;
        }
    }

    public EmailCleanupResult RunRetentionCleanup(
        DateTimeOffset now,
        int metadataRetentionDays = EmailWorkflowLimits.MetadataRetentionDays,
        int batchSize = EmailWorkflowLimits.CleanupBatchSize)
    {
        metadataRetentionDays = Math.Clamp(metadataRetentionDays, 1, 365);
        batchSize = Math.Clamp(batchSize, 1, 500);
        var nowUtc = now.ToUniversalTime();
        var expiredApprovals = 0;
        var expiredDrafts = 0;
        var purgedBodies = 0;
        var deletedSends = 0;
        var deletedExceptions = 0;
        var deletedInboundReceipts = 0;
        var deletedInboundTriggers = 0;
        lock (_gate)
        {
            using var context = OpenTrusted("organization-purge");
            using var transaction = context.Database.BeginTransaction();

            var approvalCutoff = nowUtc.AddHours(-EmailWorkflowLimits.ApprovalLifetimeHours);
            var expired = (
                from s in context.Sends
                join a in context.DraftApprovals on new { s.OrganizationId, ApprovalId = s.ApprovalId }
                    equals new { a.OrganizationId, a.ApprovalId }
                where s.Status == EmailSendStatuses.Pending && a.DecidedAt <= approvalCutoff
                select new { s.OrganizationId, s.SendId, s.DraftId }).Take(batchSize).ToList();
            foreach (var row in expired)
            {
                context.Sends
                    .Where(item => item.OrganizationId == row.OrganizationId && item.SendId == row.SendId)
                    .ExecuteUpdate(setters => setters
                        .SetProperty(item => item.Status, EmailSendStatuses.Failed)
                        .SetProperty(item => item.HandoffPhase, EmailHandoffPhases.None)
                        .SetProperty(item => item.LeaseOwner, (string?)null)
                        .SetProperty(item => item.LeaseExpiresAt, (DateTimeOffset?)null)
                        .SetProperty(item => item.LastErrorCode, EmailSendReasonCodes.ApprovalExpired)
                        .SetProperty(item => item.LastError, "The approval expired before dispatch.")
                        .SetProperty(item => item.UpdatedAt, nowUtc)
                        .SetProperty(item => item.CompletedAt, nowUtc)
                        .SetProperty(item => item.FailureEnteredAt,
                            item => item.FailureEnteredAt ?? nowUtc));
                SetDraftStatus(context, row.OrganizationId, row.DraftId, EmailDraftStatuses.Expired, nowUtc);
                expiredApprovals++;
            }

            var draftCutoff = nowUtc.AddDays(-EmailWorkflowLimits.DraftLifetimeDays);
            var draftIds = context.Drafts
                .Where(item => (item.Status == EmailDraftStatuses.Draft
                        || item.Status == EmailDraftStatuses.PendingApproval
                        || item.Status == EmailDraftStatuses.Rejected)
                    && item.ExpiresAt <= draftCutoff)
                .OrderBy(item => item.ExpiresAt)
                .Take(batchSize)
                .Select(item => new { item.OrganizationId, item.DraftId })
                .ToList();
            foreach (var row in draftIds)
            {
                context.Drafts
                    .Where(item => item.OrganizationId == row.OrganizationId && item.DraftId == row.DraftId)
                    .ExecuteUpdate(setters => setters
                        .SetProperty(item => item.Status, EmailDraftStatuses.Expired)
                        .SetProperty(item => item.Version, item => item.Version + 1)
                        .SetProperty(item => item.UpdatedAt, nowUtc));
                expiredDrafts++;
            }

            var bodyCutoff = nowUtc.AddDays(-EmailWorkflowLimits.TerminalBodyRetentionDays);
            var purgeCandidates = context.Drafts
                .Where(item => item.ContentPurgedAt == null && item.UpdatedAt <= bodyCutoff)
                .OrderBy(item => item.UpdatedAt)
                .ToList()
                .Where(item => item.Status is EmailDraftStatuses.Sent or EmailDraftStatuses.Rejected
                        or EmailDraftStatuses.Cancelled or EmailDraftStatuses.Expired
                        or EmailDraftStatuses.Unknown
                    || context.Sends.Any(send => send.OrganizationId == item.OrganizationId
                        && send.DraftId == item.DraftId
                        && send.Status == EmailSendStatuses.Failed
                        && send.HandoffPhase == EmailHandoffPhases.None
                        && send.FailureEnteredAt != null
                        && send.FailureEnteredAt <= bodyCutoff))
                .Take(batchSize)
                .ToList();
            foreach (var draft in purgeCandidates)
            {
                context.DraftVersions
                    .Where(item => item.OrganizationId == draft.OrganizationId
                        && item.DraftId == draft.DraftId)
                    .ExecuteDelete();
                context.Drafts
                    .Where(item => item.OrganizationId == draft.OrganizationId
                        && item.DraftId == draft.DraftId)
                    .ExecuteUpdate(setters => setters
                        .SetProperty(item => item.ContentPurgedAt, nowUtc)
                        .SetProperty(item => item.UpdatedAt, nowUtc));
                purgedBodies++;
            }

            var metadataCutoff = nowUtc.AddDays(-metadataRetentionDays);
            var resolvedIds = context.SendExceptions
                .Where(item => item.Status == EmailSendExceptionStatuses.Resolved
                    && item.ResolvedAt != null
                    && item.ResolvedAt <= metadataCutoff)
                .OrderBy(item => item.ResolvedAt)
                .Take(batchSize)
                .Select(item => item.ExceptionId)
                .ToList();
            if (resolvedIds.Count > 0)
            {
                deletedExceptions = context.SendExceptions
                    .Where(item => resolvedIds.Contains(item.ExceptionId))
                    .ExecuteDelete();
            }

            var sendCandidates = context.Sends
                .Where(item => (item.Status == EmailSendStatuses.Succeeded
                        || item.Status == EmailSendStatuses.Failed
                        || item.Status == EmailSendStatuses.Cancelled)
                    && (item.CompletedAt ?? item.UpdatedAt) <= metadataCutoff)
                .OrderBy(item => item.UpdatedAt)
                .ToList()
                .Where(item => !context.SendExceptions.Any(exception =>
                    exception.OrganizationId == item.OrganizationId
                    && exception.SendId == item.SendId
                    && exception.Status == EmailSendExceptionStatuses.Open))
                .Take(batchSize)
                .ToList();
            foreach (var send in sendCandidates)
            {
                context.Sends
                    .Where(item => item.OrganizationId == send.OrganizationId && item.SendId == send.SendId)
                    .ExecuteDelete();
                context.DraftApprovals
                    .Where(item => item.OrganizationId == send.OrganizationId
                        && item.DraftId == send.DraftId)
                    .ExecuteDelete();
                context.DraftVersions
                    .Where(item => item.OrganizationId == send.OrganizationId
                        && item.DraftId == send.DraftId)
                    .ExecuteDelete();
                if (!context.Sends.Any(item => item.OrganizationId == send.OrganizationId
                        && item.DraftId == send.DraftId))
                {
                    context.Drafts
                        .Where(item => item.OrganizationId == send.OrganizationId
                            && item.DraftId == send.DraftId)
                        .ExecuteDelete();
                }

                deletedSends++;
            }

            var triggerIds = context.TriggerJobs
                .Where(item => item.ExpiresAt <= nowUtc)
                .OrderBy(item => item.ExpiresAt)
                .Take(batchSize)
                .Select(item => item.TriggerId)
                .ToList();
            if (triggerIds.Count > 0)
            {
                deletedInboundTriggers = context.TriggerJobs
                    .Where(item => triggerIds.Contains(item.TriggerId))
                    .ExecuteDelete();
            }

            var receiptCandidates = context.InboundReceipts
                .Where(item => item.ExpiresAt <= nowUtc)
                .OrderBy(item => item.ExpiresAt)
                .ToList()
                .Where(item => !context.TriggerJobs.Any(trigger =>
                    trigger.OrganizationId == item.OrganizationId
                    && trigger.ReceiptId == item.ReceiptId))
                .Take(batchSize)
                .Select(item => item.ReceiptId)
                .ToList();
            if (receiptCandidates.Count > 0)
            {
                deletedInboundReceipts = context.InboundReceipts
                    .Where(item => receiptCandidates.Contains(item.ReceiptId))
                    .ExecuteDelete();
            }

            transaction.Commit();
        }

        return new EmailCleanupResult(
            expiredApprovals,
            expiredDrafts,
            purgedBodies,
            deletedSends,
            deletedExceptions,
            deletedInboundReceipts,
            deletedInboundTriggers);
    }
}
