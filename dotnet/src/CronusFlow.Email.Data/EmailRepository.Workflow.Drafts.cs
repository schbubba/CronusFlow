using Microsoft.EntityFrameworkCore;
using CronusFlow.Data;
using CronusFlow.Email;

namespace CronusFlow.Email.Data;

internal sealed partial class EmailRepository
{

    public EmailDraftRecord CreateDraft(EmailDraftRecord draft, EmailDraftVersionRecord version)
    {
        ArgumentNullException.ThrowIfNull(draft);
        ArgumentNullException.ThrowIfNull(version);
        lock (_gate)
        {
            using var context = Open(draft.OrganizationId);
            using var transaction = context.Database.BeginTransaction();
            if (!context.Connections.AsNoTracking().Any(
                    item => item.OrganizationId == draft.OrganizationId
                        && item.ConnectionId == draft.ConnectionId))
            {
                throw new EmailValidationException("The email connection does not exist.");
            }

            context.Drafts.Add(ToDraftEntity(draft));
            context.SaveChanges();
            context.DraftVersions.Add(ToVersionEntity(version));
            context.SaveChanges();
            transaction.Commit();
            return draft;
        }
    }

    public EmailDraftRecord? GetDraft(string organizationId, string draftId)
    {
        organizationId = EmailValidation.RequireSafeId(organizationId, "organizationId");
        draftId = EmailValidation.RequireSafeId(draftId, "draftId");
        lock (_gate)
        {
            using var context = Open(organizationId);
            return context.Drafts.AsNoTracking()
                .SingleOrDefault(item => item.OrganizationId == organizationId && item.DraftId == draftId)
                is { } entity ? ToDraft(entity) : null;
        }
    }

    public IReadOnlyList<EmailDraftRecord> ListDrafts(
        string organizationId,
        string? projectId = null,
        string? status = null,
        int limit = 50)
    {
        organizationId = EmailValidation.RequireSafeId(organizationId, "organizationId");
        if (status is not null && !EmailDraftStatuses.IsValid(status))
        {
            throw new EmailValidationException("draft status is not valid.");
        }

        limit = Math.Clamp(limit, 1, 100);
        var projectFilter = string.IsNullOrWhiteSpace(projectId) ? null : projectId;
        lock (_gate)
        {
            using var context = Open(organizationId);
            var query = context.Drafts.AsNoTracking()
                .Where(item => item.OrganizationId == organizationId);
            if (projectFilter is not null)
            {
                query = query.Where(item => item.ProjectId == projectFilter);
            }

            if (status is not null)
            {
                query = query.Where(item => item.Status == status);
            }

            return query
                .OrderByDescending(item => item.UpdatedAt)
                .ThenBy(item => item.DraftId)
                .Take(limit)
                .ToList()
                .Select(ToDraft)
                .ToArray();
        }
    }

    public EmailDraftVersionRecord? GetDraftVersion(string organizationId, string draftId, int version)
    {
        organizationId = EmailValidation.RequireSafeId(organizationId, "organizationId");
        draftId = EmailValidation.RequireSafeId(draftId, "draftId");
        lock (_gate)
        {
            using var context = Open(organizationId);
            return context.DraftVersions.AsNoTracking()
                .SingleOrDefault(item => item.OrganizationId == organizationId
                    && item.DraftId == draftId
                    && item.DraftVersion == version)
                is { } entity ? ToVersion(entity) : null;
        }
    }

    public IReadOnlyList<EmailDraftVersionRecord> ListDraftVersions(string organizationId, string draftId)
    {
        organizationId = EmailValidation.RequireSafeId(organizationId, "organizationId");
        draftId = EmailValidation.RequireSafeId(draftId, "draftId");
        lock (_gate)
        {
            using var context = Open(organizationId);
            return context.DraftVersions.AsNoTracking()
                .Where(item => item.OrganizationId == organizationId && item.DraftId == draftId)
                .OrderByDescending(item => item.DraftVersion)
                .ToList()
                .Select(ToVersion)
                .ToArray();
        }
    }

    public EmailDraftRecord SaveDraftVersion(
        string organizationId,
        string draftId,
        int expectedVersion,
        EmailDraftRecord updated,
        EmailDraftVersionRecord version)
    {
        organizationId = EmailValidation.RequireSafeId(organizationId, "organizationId");
        draftId = EmailValidation.RequireSafeId(draftId, "draftId");
        if (!string.Equals(updated.OrganizationId, organizationId, StringComparison.Ordinal)
            || !string.Equals(updated.DraftId, draftId, StringComparison.Ordinal))
        {
            throw new EmailValidationException("Draft identity does not match the update.");
        }

        lock (_gate)
        {
            using var context = Open(organizationId);
            using var transaction = context.Database.BeginTransaction();
            var current = context.Drafts.SingleOrDefault(
                item => item.OrganizationId == organizationId && item.DraftId == draftId)
                ?? throw new EmailNotFoundException("The email draft was not found.");
            if (current.Version != expectedVersion)
            {
                throw new EmailVersionConflictException();
            }

            if (current.ContentPurgedAt is not null)
            {
                throw new EmailStateException(
                    "email.draft.content_purged",
                    "The draft content was purged by retention and cannot be edited.");
            }

            if (current.Status is EmailDraftStatuses.Queued or EmailDraftStatuses.Sending
                or EmailDraftStatuses.Sent or EmailDraftStatuses.Unknown)
            {
                throw new EmailStateException(
                    "email.draft.locked",
                    "The draft is locked while a send is queued or in flight.");
            }

            current.ProjectId = updated.ProjectId;
            current.ConnectionId = updated.ConnectionId;
            current.RunId = updated.RunId;
            current.StepId = updated.StepId;
            current.OperationId = updated.OperationId;
            current.WorkItemId = updated.WorkItemId;
            current.Status = updated.Status;
            current.CurrentVersion = updated.CurrentVersion;
            current.CurrentContentHash = updated.CurrentContentHash;
            current.Version = expectedVersion + 1;
            current.UpdatedAt = updated.UpdatedAt.ToUniversalTime();
            current.ExpiresAt = updated.ExpiresAt.ToUniversalTime();
            context.DraftVersions.Add(ToVersionEntity(version));
            try
            {
                context.SaveChanges();
            }
            catch (DbUpdateConcurrencyException)
            {
                throw new EmailVersionConflictException();
            }

            transaction.Commit();
            return updated with { Version = expectedVersion + 1 };
        }
    }

    public EmailDraftRecord UpdateDraftStatus(
        string organizationId,
        string draftId,
        int expectedVersion,
        string status,
        DateTimeOffset now,
        string? errorCode = null)
    {
        organizationId = EmailValidation.RequireSafeId(organizationId, "organizationId");
        draftId = EmailValidation.RequireSafeId(draftId, "draftId");
        if (!EmailDraftStatuses.IsValid(status))
        {
            throw new EmailValidationException("draft status is not valid.");
        }

        var nowUtc = now.ToUniversalTime();
        lock (_gate)
        {
            using var context = Open(organizationId);
            using var transaction = context.Database.BeginTransaction();
            var current = context.Drafts.SingleOrDefault(
                item => item.OrganizationId == organizationId && item.DraftId == draftId)
                ?? throw new EmailNotFoundException("The email draft was not found.");
            if (current.Version != expectedVersion)
            {
                throw new EmailVersionConflictException();
            }

            current.Status = status;
            current.Version = expectedVersion + 1;
            current.UpdatedAt = nowUtc;
            if (errorCode is not null)
            {
                var sends = context.Sends.Where(item => item.OrganizationId == organizationId
                    && item.DraftId == draftId
                    && (item.Status == EmailSendStatuses.Pending
                        || item.Status == EmailSendStatuses.Failed
                        || item.Status == EmailSendStatuses.Cancelled)).ToList();
                foreach (var send in sends)
                {
                    send.LastErrorCode = errorCode;
                    send.UpdatedAt = nowUtc;
                }
            }

            try
            {
                context.SaveChanges();
            }
            catch (DbUpdateConcurrencyException)
            {
                throw new EmailVersionConflictException();
            }

            transaction.Commit();
            return ToDraft(current);
        }
    }

    private static void SetDraftStatus(
        EmailDbContext context, string organizationId, string draftId, string status, DateTimeOffset now)
    {
        var nowUtc = now.ToUniversalTime();
        context.Drafts
            .Where(item => item.OrganizationId == organizationId
                && item.DraftId == draftId
                && item.Status != EmailDraftStatuses.Sent)
            .ExecuteUpdate(setters => setters
                .SetProperty(item => item.Status, status)
                .SetProperty(item => item.Version, item => item.Version + 1)
                .SetProperty(item => item.UpdatedAt, nowUtc));
    }

    private static EmailSendExceptionRecord OpenException(
        EmailDbContext context,
        string organizationId,
        string sendId,
        string connectionId,
        string reasonCode,
        string detail,
        bool retryable,
        DateTimeOffset now)
    {
        var existing = context.SendExceptions.AsNoTracking().FirstOrDefault(
            item => item.OrganizationId == organizationId
                && item.SendId == sendId
                && item.Status == EmailSendExceptionStatuses.Open);
        if (existing is not null)
        {
            return ToException(existing);
        }

        var nowUtc = now.ToUniversalTime();
        var record = new EmailSendExceptionRecord(
            organizationId,
            EmailIds.NewExceptionId(),
            sendId,
            connectionId,
            EmailSendExceptionStatuses.Open,
            reasonCode,
            detail,
            retryable,
            null,
            null,
            nowUtc,
            nowUtc,
            null);
        context.SendExceptions.Add(new EmailSendExceptionEntity
        {
            OrganizationId = record.OrganizationId,
            ExceptionId = record.ExceptionId,
            SendId = record.SendId,
            ConnectionId = record.ConnectionId,
            Status = record.Status,
            ReasonCode = record.ReasonCode,
            Detail = record.Detail,
            Retryable = record.Retryable ? 1 : 0,
            ResolutionNote = null,
            ResolvedByUserId = null,
            CreatedAt = record.CreatedAt,
            UpdatedAt = record.UpdatedAt,
            ResolvedAt = null,
        });
        context.SaveChanges();
        return record;
    }

    public (EmailDraftRecord Draft, EmailDraftApprovalRecord Approval, EmailSendRecord? Send)
        DecideDraft(
            string organizationId,
            string draftId,
            int expectedVersion,
            EmailDraftApprovalRecord approval,
            EmailSendRecord? send,
            DateTimeOffset now)
    {
        organizationId = EmailValidation.RequireSafeId(organizationId, "organizationId");
        draftId = EmailValidation.RequireSafeId(draftId, "draftId");
        ArgumentNullException.ThrowIfNull(approval);
        if (!EmailApprovalDecisions.IsValid(approval.Decision))
        {
            throw new EmailValidationException("approval decision is not valid.");
        }

        lock (_gate)
        {
            using var context = Open(organizationId);
            using var transaction = context.Database.BeginTransaction();
            var current = context.Drafts.SingleOrDefault(
                item => item.OrganizationId == organizationId && item.DraftId == draftId)
                ?? throw new EmailNotFoundException("The email draft was not found.");
            if (current.Version != expectedVersion)
            {
                throw new EmailVersionConflictException();
            }

            if (current.Status != EmailDraftStatuses.PendingApproval)
            {
                throw new EmailStateException(
                    "email.draft.not_pending_approval",
                    "Only a draft pending approval can be approved or rejected.");
            }

            if (approval.DraftVersion != current.CurrentVersion
                || !string.Equals(approval.ContentHash, current.CurrentContentHash, StringComparison.Ordinal))
            {
                throw new EmailStateException(
                    "email.draft.stale_version",
                    "The approval does not match the current draft version and content hash.");
            }

            if (approval.Decision == EmailApprovalDecisions.Approved && send is null)
            {
                throw new EmailValidationException("An approval must queue one send.");
            }

            if (send is not null
                && (send.DraftId != draftId
                    || send.DraftVersion != current.CurrentVersion
                    || send.ContentHash != current.CurrentContentHash
                    || send.ApprovalId != approval.ApprovalId))
            {
                throw new EmailValidationException("The queued send does not match the approval.");
            }

            context.DraftApprovals.Add(ToApprovalEntity(approval));
            try
            {
                context.SaveChanges();
            }
            catch (DbUpdateException exception) when (IsUnique(exception))
            {
                throw new EmailConflictException("This draft version already has a decision.");
            }

            if (send is not null)
            {
                context.Sends.Add(ToSendEntity(send));
                try
                {
                    context.SaveChanges();
                }
                catch (DbUpdateException exception) when (IsUnique(exception))
                {
                    throw new EmailConflictException("A send with this idempotency key already exists.");
                }
            }

            var nextStatus = approval.Decision == EmailApprovalDecisions.Approved
                ? EmailDraftStatuses.Queued
                : EmailDraftStatuses.Rejected;
            current.Status = nextStatus;
            current.Version = expectedVersion + 1;
            current.UpdatedAt = now.ToUniversalTime();
            try
            {
                context.SaveChanges();
            }
            catch (DbUpdateConcurrencyException)
            {
                throw new EmailVersionConflictException();
            }

            transaction.Commit();
            return (
                context.Drafts.AsNoTracking().Single(
                    item => item.OrganizationId == organizationId && item.DraftId == draftId) is { } reloaded
                        ? ToDraft(reloaded)
                        : ToDraft(current),
                approval,
                send);
        }
    }

    public EmailDraftApprovalRecord? GetApproval(string organizationId, string draftId, int version)
    {
        organizationId = EmailValidation.RequireSafeId(organizationId, "organizationId");
        draftId = EmailValidation.RequireSafeId(draftId, "draftId");
        lock (_gate)
        {
            using var context = Open(organizationId);
            return context.DraftApprovals.AsNoTracking()
                .SingleOrDefault(item => item.OrganizationId == organizationId
                    && item.DraftId == draftId
                    && item.DraftVersion == version)
                is { } entity ? ToApproval(entity) : null;
        }
    }

    public IReadOnlyList<EmailDraftApprovalRecord> ListApprovals(string organizationId, string draftId)
    {
        organizationId = EmailValidation.RequireSafeId(organizationId, "organizationId");
        draftId = EmailValidation.RequireSafeId(draftId, "draftId");
        lock (_gate)
        {
            using var context = Open(organizationId);
            return context.DraftApprovals.AsNoTracking()
                .Where(item => item.OrganizationId == organizationId && item.DraftId == draftId)
                .OrderByDescending(item => item.DecidedAt)
                .ThenBy(item => item.ApprovalId)
                .ToList()
                .Select(ToApproval)
                .ToArray();
        }
    }
}
