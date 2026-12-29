namespace StoryForge.Email;

/// <summary>EF-free compatibility contract for existing host and workflow callers.</summary>
public interface IEmailStore
{
    string DatabasePath { get; }
    int SchemaVersion { get; }
    void Initialize();
    IReadOnlyList<EmailMigrationRecord> AppliedMigrations();
    int PurgeOrganization(string organizationId);
    int PurgeAllData();
    int DisableAllForRestore(DateTimeOffset now);

    EmailConnectionRecord CreateConnection(EmailConnectionRecord record);
    EmailConnectionRecord? GetConnection(string organizationId, string connectionId);
    IReadOnlyList<EmailConnectionRecord> ListConnections(string organizationId);
    IReadOnlyList<EmailConnectionRecord> ListAllConnections();
    EmailConnectionRecord UpdateConnection(string organizationId, string connectionId, EmailConnectionUpdate update, int expectedVersion, DateTimeOffset now);
    EmailConnectionRecord MarkSecretChanged(string organizationId, string connectionId, int expectedVersion, DateTimeOffset now);
    EmailConnectionRecord RevokeConnection(string organizationId, string connectionId, int expectedVersion, DateTimeOffset now);
    EmailConnectionRecord MarkConnectionVerified(string organizationId, string connectionId, int expectedVersion, string accountLabel, string capabilitiesJson, DateTimeOffset now);
    EmailConnectionRecord MarkConnectionError(string organizationId, string connectionId, string? errorCode, bool needsReauth, DateTimeOffset now);
    void RollbackDecision(string organizationId, string draftId, string approvalId, int originalVersion, DateTimeOffset now);
    void RestoreConnection(EmailConnectionRecord record);
    void DeleteConnectionForRollback(string organizationId, string connectionId);

    EmailConnectionGrantRecord SetGrant(string organizationId, string connectionId, string projectId, IReadOnlyList<string>? operations, int? expectedVersion, DateTimeOffset now);
    EmailConnectionGrantRecord? GetGrant(string organizationId, string connectionId, string projectId, bool includeRevoked = false);
    IReadOnlyList<EmailConnectionGrantRecord> ListGrants(string organizationId, string connectionId, bool includeRevoked = false);
    EmailConnectionGrantRecord RevokeGrant(string organizationId, string connectionId, string projectId, int expectedVersion, DateTimeOffset now);
    void RestoreGrant(EmailConnectionGrantRecord record);
    void DeleteGrantForRollback(string organizationId, string connectionId, string projectId, string? grantId = null);

    bool TryGetIdempotency(string organizationId, string route, string idempotencyKey, out EmailIdempotencyRecord record, DateTimeOffset? now = null);
    void SaveIdempotency(EmailIdempotencyRecord record);
    int PurgeIdempotencyBefore(string organizationId, DateTimeOffset cutoff);
    int PurgeAllIdempotencyBefore(DateTimeOffset cutoff);

    EmailDraftRecord CreateDraft(EmailDraftRecord draft, EmailDraftVersionRecord version);
    EmailDraftRecord? GetDraft(string organizationId, string draftId);
    IReadOnlyList<EmailDraftRecord> ListDrafts(string organizationId, string? projectId = null, string? status = null, int limit = 50);
    EmailDraftVersionRecord? GetDraftVersion(string organizationId, string draftId, int version);
    IReadOnlyList<EmailDraftVersionRecord> ListDraftVersions(string organizationId, string draftId);
    EmailDraftRecord SaveDraftVersion(string organizationId, string draftId, int expectedVersion, EmailDraftRecord updated, EmailDraftVersionRecord version);
    EmailDraftRecord UpdateDraftStatus(string organizationId, string draftId, int expectedVersion, string status, DateTimeOffset now, string? errorCode = null);
    (EmailDraftRecord Draft, EmailDraftApprovalRecord Approval, EmailSendRecord? Send) DecideDraft(string organizationId, string draftId, int expectedVersion, EmailDraftApprovalRecord approval, EmailSendRecord? send, DateTimeOffset now);
    EmailDraftApprovalRecord? GetApproval(string organizationId, string draftId, int version);
    IReadOnlyList<EmailDraftApprovalRecord> ListApprovals(string organizationId, string draftId);

    EmailSendRecord? GetSend(string organizationId, string sendId);
    EmailSendRecord? GetSendForDraft(string organizationId, string draftId, string? status = null);
    IReadOnlyList<EmailSendRecord> ListSends(string organizationId, string? projectId = null, string? status = null, int limit = 50);
    IReadOnlyList<EmailSendRecord> ListDueSends(DateTimeOffset now, int limit = 20);
    EmailSendRecord? TryLeaseSend(string organizationId, string sendId, string leaseOwner, DateTimeOffset now, int leaseSeconds = EmailWorkflowLimits.SendLeaseSeconds);
    EmailSendRecord MarkHandoffStarted(string organizationId, string sendId, string leaseOwner, DateTimeOffset now);
    EmailSendRecord CompleteSendAccepted(string organizationId, string sendId, string leaseOwner, DateTimeOffset now, string? providerMessageId, string? providerThreadId, string? rfcMessageId);
    EmailSendRecord RecordSendFailure(string organizationId, string sendId, string leaseOwner, DateTimeOffset now, string errorCode, string error, bool retryable, bool handedOff, DateTimeOffset? nextAttemptAt = null);
    EmailSendRecord MarkSendUnknown(string organizationId, string sendId, string? leaseOwner, DateTimeOffset now, string reasonCode, string detail);
    EmailSendRecord CancelQueuedSend(string organizationId, string sendId, DateTimeOffset now, string reasonCode = EmailSendReasonCodes.Cancelled);
    EmailSendRecord RetryFailedSend(string organizationId, string sendId, DateTimeOffset now);

    EmailSendExceptionRecord? GetException(string organizationId, string exceptionId);
    IReadOnlyList<EmailSendExceptionRecord> ListExceptions(string organizationId, string? status = null, int limit = 50);
    EmailSendExceptionRecord ResolveException(string organizationId, string exceptionId, string actorUserId, string note, DateTimeOffset now);
    EmailSendExceptionRecord OpenAuditGapException(string organizationId, string sendId, DateTimeOffset now);
    EmailSendExceptionRecord OpenExceptionInternal(string organizationId, string sendId, string reasonCode, string detail, bool retryable, DateTimeOffset now);

    EmailInboundBindingRecord CreateInboundBinding(EmailInboundBindingRecord binding);
    EmailInboundBindingRecord? GetInboundBinding(string organizationId, string bindingId);
    IReadOnlyList<EmailInboundBindingRecord> ListInboundBindings(string organizationId, bool includeDisabled = true);
    IReadOnlyList<EmailInboundBindingRecord> ListActiveInboundBindings();
    EmailInboundBindingRecord UpdateInboundBinding(string organizationId, string bindingId, int expectedVersion, EmailInboundBindingRecord updated, DateTimeOffset now);
    EmailInboundBindingRecord DisableInboundBinding(string organizationId, string bindingId, int expectedVersion, DateTimeOffset now);
    EmailInboundCursorRecord? GetInboundCursor(string organizationId, string bindingId);
    IReadOnlyList<EmailInboundCursorRecord> ListInboundCursors(string organizationId);
    EmailInboundCursorRecord SaveInboundCursorError(string organizationId, string bindingId, string connectionId, string mailboxKey, string providerCursorJson, int uidValidity, int lastUid, string errorCode, DateTimeOffset now);
    EmailInboundReceiptRecord? GetInboundReceipt(string organizationId, string receiptId);
    EmailInboundReceiptRecord? FindLatestInboundReceiptByIdentity(string organizationId, string connectionId, string mailboxKey, string providerMessageId);
    EmailInboundReceiptRecord? FindLatestInboundReceiptByRfc(string organizationId, string connectionId, string rfcMessageId, string payloadHash);
    IReadOnlyList<EmailInboundReceiptRecord> ListInboundReceipts(string organizationId, string? bindingId = null, string? status = null, int limit = 50);
    IReadOnlyList<EmailInboundReceiptRecord> ListInboundQuarantine(string organizationId, int limit = 50);
    EmailSentSuppressionRecord GetSentSuppression(string organizationId, string connectionId);
    EmailInboundCommitResult CommitInboundPoll(string organizationId, EmailInboundBindingRecord binding, string mailboxKey, string providerCursorJson, int uidValidity, int lastUid, IReadOnlyList<EmailInboundReceiptRecord> receipts, IReadOnlyList<EmailTriggerJobRecord> triggers, DateTimeOffset now);
    EmailInboundCommitResult RecordInboundRelease(string organizationId, EmailInboundReceiptRecord releasedReceipt, EmailTriggerJobRecord trigger, DateTimeOffset now);
    EmailInboundReceiptRecord RejectInboundReceipt(string organizationId, string receiptId, string reviewedByUserId, string? reviewNote, DateTimeOffset now);
    EmailTriggerJobRecord? GetInboundTrigger(string organizationId, string triggerId);
    IReadOnlyList<EmailTriggerJobRecord> ListInboundTriggers(string organizationId, string? bindingId = null, string? status = null, int limit = 50);
    IReadOnlyList<EmailTriggerJobRecord> ListDueInboundTriggers(DateTimeOffset now, int limit = 20);
    int ReapExpiredInboundTriggerLeases(DateTimeOffset now);
    EmailTriggerJobRecord? TryLeaseInboundTrigger(string organizationId, string triggerId, string leaseOwner, DateTimeOffset now, int leaseSeconds = EmailInboundLimits.TriggerLeaseSeconds);
    bool CompleteInboundTriggerSuccess(string organizationId, string triggerId, string leaseOwner, string runId, DateTimeOffset now);
    EmailTriggerJobRecord RecordInboundTriggerFailure(string organizationId, string triggerId, string leaseOwner, string errorCode, string error, bool retryable, DateTimeOffset now);
    EmailTriggerJobRecord RetryFailedInboundTrigger(string organizationId, string triggerId, DateTimeOffset now);
    int CountRecentInboundTriggers(string organizationId, string bindingId, DateTimeOffset since);
    int FailPendingInboundTriggersForBinding(string organizationId, string bindingId, string reasonCode, string detail, DateTimeOffset now);

    int ReapExpiredSendLeases(DateTimeOffset now);
    EmailCleanupResult RunRetentionCleanup(DateTimeOffset now, int metadataRetentionDays = EmailWorkflowLimits.MetadataRetentionDays, int batchSize = EmailWorkflowLimits.CleanupBatchSize);
}

/// <summary>Module-owned transaction port. No EF Core type appears in this contract.</summary>
public interface IEmailTransactionRunner
{
    Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> operation, CancellationToken cancellationToken);
}

public interface IEmailConnectionRepository
{
    EmailConnectionRecord CreateConnection(EmailConnectionRecord record);
    EmailConnectionRecord? GetConnection(string organizationId, string connectionId);
    IReadOnlyList<EmailConnectionRecord> ListConnections(string organizationId);
    EmailConnectionRecord UpdateConnection(string organizationId, string connectionId, EmailConnectionUpdate update, int expectedVersion, DateTimeOffset now);
    EmailConnectionRecord RevokeConnection(string organizationId, string connectionId, int expectedVersion, DateTimeOffset now);
    EmailConnectionGrantRecord SetGrant(string organizationId, string connectionId, string projectId, IReadOnlyList<string>? operations, int? expectedVersion, DateTimeOffset now);
    EmailConnectionGrantRecord? GetGrant(string organizationId, string connectionId, string projectId, bool includeRevoked = false);
    IReadOnlyList<EmailConnectionGrantRecord> ListGrants(string organizationId, string connectionId, bool includeRevoked = false);
    EmailConnectionGrantRecord RevokeGrant(string organizationId, string connectionId, string projectId, int expectedVersion, DateTimeOffset now);
}

public interface IEmailWorkflowRepository
{
    EmailDraftRecord CreateDraft(EmailDraftRecord draft, EmailDraftVersionRecord version);
    EmailDraftRecord? GetDraft(string organizationId, string draftId);
    IReadOnlyList<EmailDraftRecord> ListDrafts(string organizationId, string? projectId = null, string? status = null, int limit = 50);
    EmailDraftRecord SaveDraftVersion(string organizationId, string draftId, int expectedVersion, EmailDraftRecord updated, EmailDraftVersionRecord version);
    (EmailDraftRecord Draft, EmailDraftApprovalRecord Approval, EmailSendRecord? Send) DecideDraft(string organizationId, string draftId, int expectedVersion, EmailDraftApprovalRecord approval, EmailSendRecord? send, DateTimeOffset now);
    EmailSendRecord? GetSend(string organizationId, string sendId);
    EmailSendRecord? TryLeaseSend(string organizationId, string sendId, string leaseOwner, DateTimeOffset now, int leaseSeconds = EmailWorkflowLimits.SendLeaseSeconds);
    EmailSendRecord CompleteSendAccepted(string organizationId, string sendId, string leaseOwner, DateTimeOffset now, string? providerMessageId, string? providerThreadId, string? rfcMessageId);
    EmailSendRecord RecordSendFailure(string organizationId, string sendId, string leaseOwner, DateTimeOffset now, string errorCode, string error, bool retryable, bool handedOff, DateTimeOffset? nextAttemptAt = null);
    EmailSendRecord MarkSendUnknown(string organizationId, string sendId, string? leaseOwner, DateTimeOffset now, string reasonCode, string detail);
    EmailSendRecord CancelQueuedSend(string organizationId, string sendId, DateTimeOffset now, string reasonCode = EmailSendReasonCodes.Cancelled);
    EmailSendRecord RetryFailedSend(string organizationId, string sendId, DateTimeOffset now);
}

public interface IEmailInboundRepository
{
    EmailInboundBindingRecord CreateInboundBinding(EmailInboundBindingRecord binding);
    EmailInboundBindingRecord? GetInboundBinding(string organizationId, string bindingId);
    IReadOnlyList<EmailInboundBindingRecord> ListInboundBindings(string organizationId, bool includeDisabled = true);
    EmailInboundBindingRecord UpdateInboundBinding(string organizationId, string bindingId, int expectedVersion, EmailInboundBindingRecord updated, DateTimeOffset now);
    EmailInboundReceiptRecord? GetInboundReceipt(string organizationId, string receiptId);
    IReadOnlyList<EmailInboundReceiptRecord> ListInboundReceipts(string organizationId, string? bindingId = null, string? status = null, int limit = 50);
    EmailInboundCommitResult CommitInboundPoll(string organizationId, EmailInboundBindingRecord binding, string mailboxKey, string providerCursorJson, int uidValidity, int lastUid, IReadOnlyList<EmailInboundReceiptRecord> receipts, IReadOnlyList<EmailTriggerJobRecord> triggers, DateTimeOffset now);
    EmailInboundReceiptRecord RejectInboundReceipt(string organizationId, string receiptId, string reviewedByUserId, string? reviewNote, DateTimeOffset now);
    EmailTriggerJobRecord? GetInboundTrigger(string organizationId, string triggerId);
    IReadOnlyList<EmailTriggerJobRecord> ListDueInboundTriggers(DateTimeOffset now, int limit = 20);
    EmailTriggerJobRecord? TryLeaseInboundTrigger(string organizationId, string triggerId, string leaseOwner, DateTimeOffset now, int leaseSeconds = EmailInboundLimits.TriggerLeaseSeconds);
    bool CompleteInboundTriggerSuccess(string organizationId, string triggerId, string leaseOwner, string runId, DateTimeOffset now);
}

public interface IEmailIdempotencyRepository
{
    bool TryGetIdempotency(string organizationId, string route, string idempotencyKey, out EmailIdempotencyRecord record, DateTimeOffset? now = null);
    void SaveIdempotency(EmailIdempotencyRecord record);
    int PurgeIdempotencyBefore(string organizationId, DateTimeOffset cutoff);
    int PurgeAllIdempotencyBefore(DateTimeOffset cutoff);
}

public interface IEmailReadQueries
{
    IReadOnlyList<EmailMigrationRecord> AppliedMigrations();
    IReadOnlyList<EmailConnectionRecord> ListAllConnections();
    IReadOnlyList<EmailSendRecord> ListDueSends(DateTimeOffset now, int limit = 20);
    IReadOnlyList<EmailInboundBindingRecord> ListActiveInboundBindings();
    EmailSentSuppressionRecord GetSentSuppression(string organizationId, string connectionId);
}

public sealed record EmailSentSuppressionRecord(
    IReadOnlySet<string> SentMarkers,
    IReadOnlySet<string> ProviderMessageIds,
    IReadOnlySet<string> ProviderThreadIds,
    IReadOnlySet<string> RfcMessageIds);

public sealed record EmailCleanupResult(
    int ExpiredApprovals,
    int ExpiredDrafts,
    int PurgedDraftBodies,
    int DeletedSends,
    int DeletedExceptions,
    int DeletedInboundReceipts = 0,
    int DeletedInboundTriggers = 0);
