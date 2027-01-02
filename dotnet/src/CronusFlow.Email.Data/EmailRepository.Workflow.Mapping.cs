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
}
