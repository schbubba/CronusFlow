using System.Text.Json;

namespace CronusFlow.Email;

public static class EmailDraftStatuses
{
    public const string Draft = "draft";
    public const string PendingApproval = "pending_approval";
    public const string Approved = "approved";
    public const string Queued = "queued";
    public const string Sending = "sending";
    public const string Sent = "sent";
    public const string Failed = "failed";
    public const string Rejected = "rejected";
    public const string Cancelled = "cancelled";
    public const string Expired = "expired";
    public const string Unknown = "unknown";

    public static bool IsValid(string? value) =>
        value is Draft or PendingApproval or Approved or Queued or Sending or Sent
            or Failed or Rejected or Cancelled or Expired or Unknown;
}

public static class EmailSendStatuses
{
    public const string Pending = "pending";
    public const string Dispatching = "dispatching";
    public const string Succeeded = "succeeded";
    public const string Failed = "failed";
    public const string Unknown = "unknown";
    public const string Cancelled = "cancelled";

    public static bool IsValid(string? value) =>
        value is Pending or Dispatching or Succeeded or Failed or Unknown or Cancelled;
}

public static class EmailHandoffPhases
{
    public const string None = "none";
    public const string HandoffStarted = "handoff_started";
    public const string ProviderAccepted = "provider_accepted";
    public const string ProviderRejected = "provider_rejected";

    public static bool IsValid(string? value) =>
        value is None or HandoffStarted or ProviderAccepted or ProviderRejected;
}

public static class EmailApprovalDecisions
{
    public const string Approved = "approved";
    public const string Rejected = "rejected";

    public static bool IsValid(string? value) => value is Approved or Rejected;
}

public static class EmailSendExceptionStatuses
{
    public const string Open = "open";
    public const string Resolved = "resolved";

    public static bool IsValid(string? value) => value is Open or Resolved;
}

public static class EmailSendReasonCodes
{
    public const string ApprovalExpired = "approval.expired";
    public const string ApproverUnauthorized = "approval.approver_unauthorized";
    public const string ConnectionUnavailable = "connection.unavailable";
    public const string GrantMissing = "grant.missing";
    public const string ProviderRetryable = "provider.retryable";
    public const string ProviderRejected = "provider.rejected";
    public const string ProviderUnknown = "provider.unknown";
    public const string RetryExpired = "email.send.retry_expired";
    public const string AuditGap = "email.send.audit_gap";
    public const string VaultUnavailable = "vault.unavailable";
    public const string Cancelled = "email.send.cancelled";
}

public static class EmailWorkflowLimits
{
    public const int MaxRecipients = 50;
    public const int MaxSubjectLength = 200;
    public const int MaxBodyBytes = 64 * 1024;
    public const int MaxAttachments = 5;
    public const long MaxAttachmentBytes = 15L * 1024 * 1024;
    public const int MaxSendAttempts = 5;
    public const int SendLeaseSeconds = 120;
    public const int SendTimeoutSeconds = 30;
    public const int ApprovalLifetimeHours = 24;
    public const int DraftLifetimeDays = 30;
    public const int TerminalBodyRetentionDays = 7;
    public const int FailedRetryWindowDays = 7;
    public const int MetadataRetentionDays = 30;
    public const int CleanupBatchSize = 100;
}

public sealed record EmailDraftAttachment(
    string ProjectId,
    string ArtifactId,
    int Version,
    string FileName,
    string MediaType,
    long ByteLength,
    string? Sha256 = null);

public sealed record EmailDraftRecord(
    string OrganizationId,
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
    DateTimeOffset? ContentPurgedAt);

public sealed record EmailDraftVersionRecord(
    string OrganizationId,
    string DraftId,
    int DraftVersion,
    string ConnectionId,
    string SenderIdentity,
    string? RunId,
    string? StepId,
    string? OperationId,
    string? WorkItemId,
    string Subject,
    string BodyText,
    string ToJson,
    string CcJson,
    string BccJson,
    string AttachmentsJson,
    string ContentHash,
    string CreatedByUserId,
    string? CreatedByServiceIdentityId,
    DateTimeOffset CreatedAt);

public sealed record EmailDraftApprovalRecord(
    string OrganizationId,
    string ApprovalId,
    string DraftId,
    int DraftVersion,
    string ContentHash,
    string Decision,
    string ActorUserId,
    string? Note,
    DateTimeOffset DecidedAt,
    DateTimeOffset ExpiresAt);

public sealed record EmailSendRecord(
    string OrganizationId,
    string SendId,
    string DraftId,
    int DraftVersion,
    string ContentHash,
    string ConnectionId,
    string IdempotencyKey,
    string ApprovalId,
    string ApproverUserId,
    string Status,
    string HandoffPhase,
    DateTimeOffset? HandoffStartedAt,
    int Attempts,
    int MaxAttempts,
    string? LeaseOwner,
    DateTimeOffset? LeaseExpiresAt,
    DateTimeOffset NextAttemptAt,
    string? LastErrorCode,
    string? LastError,
    string? ProviderMessageId,
    string? ProviderThreadId,
    string? RfcMessageId,
    string SentMarker,
    DateTimeOffset? AcceptedAt,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? CompletedAt,
    DateTimeOffset? FailureEnteredAt);

public sealed record EmailSendExceptionRecord(
    string OrganizationId,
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

public sealed class EmailAuthorizationException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

public sealed class EmailStateException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

public sealed class EmailRetentionException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}
