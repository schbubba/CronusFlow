using Microsoft.EntityFrameworkCore;
using CronusFlow.Data;
using CronusFlow.Email;

namespace CronusFlow.Email.Data;

internal sealed partial class EmailRepository
{
    private static EmailDraftRecord ToDraft(EmailDraftEntity entity) =>
        new(
            entity.OrganizationId,
            entity.DraftId,
            entity.ProjectId,
            entity.ConnectionId,
            entity.RunId,
            entity.StepId,
            entity.OperationId,
            entity.WorkItemId,
            entity.Status,
            entity.CurrentVersion,
            entity.CurrentContentHash,
            entity.Version,
            entity.CreatedByUserId,
            entity.CreatedByServiceIdentityId,
            entity.CreatedAt,
            entity.UpdatedAt,
            entity.ExpiresAt,
            entity.ContentPurgedAt);

    private static EmailDraftEntity ToDraftEntity(EmailDraftRecord draft) =>
        new()
        {
            OrganizationId = draft.OrganizationId,
            DraftId = draft.DraftId,
            ProjectId = draft.ProjectId,
            ConnectionId = draft.ConnectionId,
            RunId = draft.RunId,
            StepId = draft.StepId,
            OperationId = draft.OperationId,
            WorkItemId = draft.WorkItemId,
            Status = draft.Status,
            CurrentVersion = draft.CurrentVersion,
            CurrentContentHash = draft.CurrentContentHash,
            Version = draft.Version,
            CreatedByUserId = draft.CreatedByUserId,
            CreatedByServiceIdentityId = draft.CreatedByServiceIdentityId,
            CreatedAt = draft.CreatedAt.ToUniversalTime(),
            UpdatedAt = draft.UpdatedAt.ToUniversalTime(),
            ExpiresAt = draft.ExpiresAt.ToUniversalTime(),
            ContentPurgedAt = draft.ContentPurgedAt?.ToUniversalTime(),
        };

    private static EmailDraftVersionRecord ToVersion(EmailDraftVersionEntity entity) =>
        new(
            entity.OrganizationId,
            entity.DraftId,
            entity.DraftVersion,
            entity.ConnectionId,
            entity.SenderIdentity,
            entity.RunId,
            entity.StepId,
            entity.OperationId,
            entity.WorkItemId,
            entity.Subject,
            entity.BodyText,
            entity.ToJson,
            entity.CcJson,
            entity.BccJson,
            entity.AttachmentsJson,
            entity.ContentHash,
            entity.CreatedByUserId,
            entity.CreatedByServiceIdentityId,
            entity.CreatedAt);

    private static EmailDraftVersionEntity ToVersionEntity(EmailDraftVersionRecord version) =>
        new()
        {
            OrganizationId = version.OrganizationId,
            DraftId = version.DraftId,
            DraftVersion = version.DraftVersion,
            ConnectionId = version.ConnectionId,
            SenderIdentity = version.SenderIdentity,
            RunId = version.RunId,
            StepId = version.StepId,
            OperationId = version.OperationId,
            WorkItemId = version.WorkItemId,
            Subject = version.Subject,
            BodyText = version.BodyText,
            ToJson = version.ToJson,
            CcJson = version.CcJson,
            BccJson = version.BccJson,
            AttachmentsJson = version.AttachmentsJson,
            ContentHash = version.ContentHash,
            CreatedByUserId = version.CreatedByUserId,
            CreatedByServiceIdentityId = version.CreatedByServiceIdentityId,
            CreatedAt = version.CreatedAt.ToUniversalTime(),
        };

    private static EmailDraftApprovalRecord ToApproval(EmailDraftApprovalEntity entity) =>
        new(
            entity.OrganizationId,
            entity.ApprovalId,
            entity.DraftId,
            entity.DraftVersion,
            entity.ContentHash,
            entity.Decision,
            entity.ActorUserId,
            entity.Note,
            entity.DecidedAt,
            entity.ExpiresAt);

    private static EmailDraftApprovalEntity ToApprovalEntity(EmailDraftApprovalRecord approval) =>
        new()
        {
            OrganizationId = approval.OrganizationId,
            ApprovalId = approval.ApprovalId,
            DraftId = approval.DraftId,
            DraftVersion = approval.DraftVersion,
            ContentHash = approval.ContentHash,
            Decision = approval.Decision,
            ActorUserId = approval.ActorUserId,
            Note = approval.Note,
            DecidedAt = approval.DecidedAt.ToUniversalTime(),
            ExpiresAt = approval.ExpiresAt.ToUniversalTime(),
        };

    private static EmailSendRecord ToSend(EmailSendEntity entity) =>
        new(
            entity.OrganizationId,
            entity.SendId,
            entity.DraftId,
            entity.DraftVersion,
            entity.ContentHash,
            entity.ConnectionId,
            entity.IdempotencyKey,
            entity.ApprovalId,
            entity.ApproverUserId,
            entity.Status,
            entity.HandoffPhase,
            entity.HandoffStartedAt,
            entity.Attempts,
            entity.MaxAttempts,
            entity.LeaseOwner,
            entity.LeaseExpiresAt,
            entity.NextAttemptAt,
            entity.LastErrorCode,
            entity.LastError,
            entity.ProviderMessageId,
            entity.ProviderThreadId,
            entity.RfcMessageId,
            entity.SentMarker,
            entity.AcceptedAt,
            entity.CreatedAt,
            entity.UpdatedAt,
            entity.CompletedAt,
            entity.FailureEnteredAt);

    private static EmailSendEntity ToSendEntity(EmailSendRecord send) =>
        new()
        {
            OrganizationId = send.OrganizationId,
            SendId = send.SendId,
            DraftId = send.DraftId,
            DraftVersion = send.DraftVersion,
            ContentHash = send.ContentHash,
            ConnectionId = send.ConnectionId,
            IdempotencyKey = send.IdempotencyKey,
            ApprovalId = send.ApprovalId,
            ApproverUserId = send.ApproverUserId,
            Status = send.Status,
            HandoffPhase = send.HandoffPhase,
            HandoffStartedAt = send.HandoffStartedAt?.ToUniversalTime(),
            Attempts = send.Attempts,
            MaxAttempts = send.MaxAttempts,
            LeaseOwner = send.LeaseOwner,
            LeaseExpiresAt = send.LeaseExpiresAt?.ToUniversalTime(),
            NextAttemptAt = send.NextAttemptAt.ToUniversalTime(),
            LastErrorCode = send.LastErrorCode,
            LastError = send.LastError,
            ProviderMessageId = send.ProviderMessageId,
            ProviderThreadId = send.ProviderThreadId,
            RfcMessageId = send.RfcMessageId,
            SentMarker = send.SentMarker,
            AcceptedAt = send.AcceptedAt?.ToUniversalTime(),
            CreatedAt = send.CreatedAt.ToUniversalTime(),
            UpdatedAt = send.UpdatedAt.ToUniversalTime(),
            CompletedAt = send.CompletedAt?.ToUniversalTime(),
            FailureEnteredAt = send.FailureEnteredAt?.ToUniversalTime(),
        };

    private static EmailSendExceptionRecord ToException(EmailSendExceptionEntity entity) =>
        new(
            entity.OrganizationId,
            entity.ExceptionId,
            entity.SendId,
            entity.ConnectionId,
            entity.Status,
            entity.ReasonCode,
            entity.Detail,
            entity.Retryable != 0,
            entity.ResolutionNote,
            entity.ResolvedByUserId,
            entity.CreatedAt,
            entity.UpdatedAt,
            entity.ResolvedAt);

    private static EmailSendEntity? ReadSend(EmailDbContext context, string organizationId, string sendId) =>
        context.Sends.AsNoTracking()
            .SingleOrDefault(item => item.OrganizationId == organizationId && item.SendId == sendId)
            is { } entity ? entity : null;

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
