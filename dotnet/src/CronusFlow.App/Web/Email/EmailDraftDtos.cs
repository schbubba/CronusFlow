using CronusFlow.Email;

namespace CronusFlow.App.Web.Email;

internal sealed record EmailAttachmentDto(
    string ProjectId,
    string ArtifactId,
    int Version,
    string FileName,
    string MediaType,
    long ByteLength,
    string? Sha256);

internal sealed record EmailDraftVersionDto(
    int DraftVersion,
    string ConnectionId,
    string SenderIdentity,
    string? RunId,
    string? StepId,
    string? OperationId,
    string? WorkItemId,
    string Subject,
    string BodyText,
    string ContentHash,
    IReadOnlyList<string> To,
    IReadOnlyList<string> Cc,
    IReadOnlyList<string> Bcc,
    IReadOnlyList<EmailAttachmentDto> Attachments,
    string CreatedByUserId,
    string? CreatedByServiceIdentityId,
    DateTimeOffset CreatedAt);

internal sealed record EmailDraftApprovalDto(
    string ApprovalId,
    int DraftVersion,
    string ContentHash,
    string Decision,
    string ActorUserId,
    string? Note,
    DateTimeOffset DecidedAt,
    DateTimeOffset ExpiresAt);

internal sealed record EmailDraftDto(
    string DraftId,
    string ProjectId,
    string ConnectionId,
    string? RunId,
    string? StepId,
    string? OperationId,
    string? WorkItemId,
    string Status,
    int CurrentVersion,
    string CurrentContentHash,
    int Version,
    string CreatedByUserId,
    string? CreatedByServiceIdentityId,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset ExpiresAt,
    DateTimeOffset? ContentPurgedAt,
    EmailDraftVersionDto? Current,
    IReadOnlyList<EmailDraftApprovalDto> Approvals,
    EmailSendDto? Send);

internal sealed record EmailDraftListDto(IReadOnlyList<EmailDraftDto> Items);

internal sealed record EmailSendDto(
    string SendId,
    string DraftId,
    int DraftVersion,
    string ContentHash,
    string ConnectionId,
    string ApprovalId,
    string ApproverUserId,
    string Status,
    string HandoffPhase,
    DateTimeOffset? HandoffStartedAt,
    int Attempts,
    int MaxAttempts,
    DateTimeOffset NextAttemptAt,
    DateTimeOffset? LeaseExpiresAt,
    string? LastErrorCode,
    string? LastError,
    string? ProviderMessageId,
    string? ProviderThreadId,
    string? RfcMessageId,
    DateTimeOffset? AcceptedAt,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? CompletedAt,
    DateTimeOffset? FailureEnteredAt);

internal sealed record EmailSendListDto(IReadOnlyList<EmailSendDto> Items);

internal sealed record EmailSendExceptionDto(
    string ExceptionId,
    string SendId,
    string ConnectionId,
    string Status,
    string ReasonCode,
    string? Detail,
    bool Retryable,
    string? ResolutionNote,
    string? ResolvedByUserId,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? ResolvedAt);

internal sealed record EmailSendExceptionListDto(IReadOnlyList<EmailSendExceptionDto> Items);

internal static class EmailWorkflowDtoMapper
{
    public static EmailDraftDto ToDto(
        IEmailStore store,
        EmailDraftRecord draft)
    {
        var current = store.GetDraftVersion(draft.OrganizationId, draft.DraftId, draft.CurrentVersion);
        return new EmailDraftDto(
            draft.DraftId,
            draft.ProjectId,
            draft.ConnectionId,
            draft.RunId,
            draft.StepId,
            draft.OperationId,
            draft.WorkItemId,
            draft.Status,
            draft.CurrentVersion,
            draft.CurrentContentHash,
            draft.Version,
            draft.CreatedByUserId,
            draft.CreatedByServiceIdentityId,
            draft.CreatedAt,
            draft.UpdatedAt,
            draft.ExpiresAt,
            draft.ContentPurgedAt,
            current is null ? null : ToDto(current),
            store.ListApprovals(draft.OrganizationId, draft.DraftId).Select(ToDto).ToArray(),
            store.GetSendForDraft(draft.OrganizationId, draft.DraftId) is { } send
                ? ToDto(send)
                : null);
    }

    public static EmailDraftVersionDto ToDto(EmailDraftVersionRecord version) =>
        new(
            version.DraftVersion,
            version.ConnectionId,
            version.SenderIdentity,
            version.RunId,
            version.StepId,
            version.OperationId,
            version.WorkItemId,
            version.Subject,
            version.BodyText,
            version.ContentHash,
            EmailValidation.ReadAddressList(version.ToJson, "to"),
            EmailValidation.ReadAddressList(version.CcJson, "cc"),
            EmailValidation.ReadAddressList(version.BccJson, "bcc"),
            EmailValidation.ReadAttachments(version.AttachmentsJson)
                .Select(attachment => new EmailAttachmentDto(
                    attachment.ProjectId,
                    attachment.ArtifactId,
                    attachment.Version,
                    attachment.FileName,
                    attachment.MediaType,
                    attachment.ByteLength,
                    attachment.Sha256))
                .ToArray(),
            version.CreatedByUserId,
            version.CreatedByServiceIdentityId,
            version.CreatedAt);

    public static EmailDraftApprovalDto ToDto(EmailDraftApprovalRecord approval) =>
        new(
            approval.ApprovalId,
            approval.DraftVersion,
            approval.ContentHash,
            approval.Decision,
            approval.ActorUserId,
            approval.Note,
            approval.DecidedAt,
            approval.ExpiresAt);

    public static EmailSendDto ToDto(EmailSendRecord send) =>
        new(
            send.SendId,
            send.DraftId,
            send.DraftVersion,
            send.ContentHash,
            send.ConnectionId,
            send.ApprovalId,
            send.ApproverUserId,
            send.Status,
            send.HandoffPhase,
            send.HandoffStartedAt,
            send.Attempts,
            send.MaxAttempts,
            send.NextAttemptAt,
            send.LeaseExpiresAt,
            send.LastErrorCode,
            send.LastError,
            send.ProviderMessageId,
            send.ProviderThreadId,
            send.RfcMessageId,
            send.AcceptedAt,
            send.CreatedAt,
            send.UpdatedAt,
            send.CompletedAt,
            send.FailureEnteredAt);

    public static EmailSendExceptionDto ToDto(EmailSendExceptionRecord exception) =>
        new(
            exception.ExceptionId,
            exception.SendId,
            exception.ConnectionId,
            exception.Status,
            exception.ReasonCode,
            exception.Detail,
            exception.Retryable,
            exception.ResolutionNote,
            exception.ResolvedByUserId,
            exception.CreatedAt,
            exception.UpdatedAt,
            exception.ResolvedAt);
}
