using StoryForge.Email.Data;

namespace StoryForge.Email;

/// <summary>
/// EF Core-backed compatibility facade for existing synchronous email callers.
/// Each operation opens a fresh scoped context through <see cref="EmailRepository"/>.
/// </summary>
public sealed class EmailStore : IEmailStore
{
    private readonly EmailRepository _repository;

    public EmailStore(string databasePath)
        : this(databasePath, ensureMigrated: true)
    {
    }

    public EmailStore(string databasePath, bool ensureMigrated)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        _repository = new EmailRepository(databasePath);
        if (ensureMigrated)
        {
            Initialize();
        }
    }

    public string DatabasePath => _repository.DatabasePath;

    public int SchemaVersion => _repository.SchemaVersion;

    public void Initialize() => _repository.Initialize();

    public IReadOnlyList<EmailMigrationRecord> AppliedMigrations() => _repository.AppliedMigrations();

    public int PurgeOrganization(string organizationId) => _repository.PurgeOrganization(organizationId);

    public int PurgeAllData() => _repository.PurgeAllData();

    public int DisableAllForRestore(DateTimeOffset now) => _repository.DisableAllForRestore(now);

    public EmailConnectionRecord CreateConnection(EmailConnectionRecord record) =>
        _repository.CreateConnection(record);

    public EmailConnectionRecord? GetConnection(string organizationId, string connectionId) =>
        _repository.GetConnection(organizationId, connectionId);

    public IReadOnlyList<EmailConnectionRecord> ListConnections(string organizationId) =>
        _repository.ListConnections(organizationId);

    public IReadOnlyList<EmailConnectionRecord> ListAllConnections() =>
        _repository.ListAllConnections();

    public EmailConnectionRecord UpdateConnection(
        string organizationId,
        string connectionId,
        EmailConnectionUpdate update,
        int expectedVersion,
        DateTimeOffset now) =>
        _repository.UpdateConnection(organizationId, connectionId, update, expectedVersion, now);

    public EmailConnectionRecord MarkSecretChanged(
        string organizationId,
        string connectionId,
        int expectedVersion,
        DateTimeOffset now) =>
        _repository.MarkSecretChanged(organizationId, connectionId, expectedVersion, now);

    public EmailConnectionRecord RevokeConnection(
        string organizationId,
        string connectionId,
        int expectedVersion,
        DateTimeOffset now) =>
        _repository.RevokeConnection(organizationId, connectionId, expectedVersion, now);

    public EmailConnectionRecord MarkConnectionVerified(
        string organizationId,
        string connectionId,
        int expectedVersion,
        string accountLabel,
        string capabilitiesJson,
        DateTimeOffset now) =>
        _repository.MarkConnectionVerified(
            organizationId, connectionId, expectedVersion, accountLabel, capabilitiesJson, now);

    public EmailConnectionRecord MarkConnectionError(
        string organizationId,
        string connectionId,
        string? errorCode,
        bool needsReauth,
        DateTimeOffset now) =>
        _repository.MarkConnectionError(organizationId, connectionId, errorCode, needsReauth, now);

    public void RollbackDecision(
        string organizationId,
        string draftId,
        string approvalId,
        int originalVersion,
        DateTimeOffset now) =>
        _repository.RollbackDecision(organizationId, draftId, approvalId, originalVersion, now);

    public void RestoreConnection(EmailConnectionRecord record) => _repository.RestoreConnection(record);

    public void DeleteConnectionForRollback(string organizationId, string connectionId) =>
        _repository.DeleteConnectionForRollback(organizationId, connectionId);

    public EmailConnectionGrantRecord SetGrant(
        string organizationId,
        string connectionId,
        string projectId,
        IReadOnlyList<string>? operations,
        int? expectedVersion,
        DateTimeOffset now) =>
        _repository.SetGrant(organizationId, connectionId, projectId, operations, expectedVersion, now);

    public EmailConnectionGrantRecord? GetGrant(
        string organizationId,
        string connectionId,
        string projectId,
        bool includeRevoked = false) =>
        _repository.GetGrant(organizationId, connectionId, projectId, includeRevoked);

    public IReadOnlyList<EmailConnectionGrantRecord> ListGrants(
        string organizationId,
        string connectionId,
        bool includeRevoked = false) =>
        _repository.ListGrants(organizationId, connectionId, includeRevoked);

    public EmailConnectionGrantRecord RevokeGrant(
        string organizationId,
        string connectionId,
        string projectId,
        int expectedVersion,
        DateTimeOffset now) =>
        _repository.RevokeGrant(organizationId, connectionId, projectId, expectedVersion, now);

    public void RestoreGrant(EmailConnectionGrantRecord record) => _repository.RestoreGrant(record);

    public void DeleteGrantForRollback(
        string organizationId,
        string connectionId,
        string projectId,
        string? grantId = null) =>
        _repository.DeleteGrantForRollback(organizationId, connectionId, projectId, grantId);

    public bool TryGetIdempotency(
        string organizationId,
        string route,
        string idempotencyKey,
        out EmailIdempotencyRecord record,
        DateTimeOffset? now = null) =>
        _repository.TryGetIdempotency(organizationId, route, idempotencyKey, out record, now);

    public void SaveIdempotency(EmailIdempotencyRecord record) => _repository.SaveIdempotency(record);

    public int PurgeIdempotencyBefore(string organizationId, DateTimeOffset cutoff) =>
        _repository.PurgeIdempotencyBefore(organizationId, cutoff);

    public int PurgeAllIdempotencyBefore(DateTimeOffset cutoff) =>
        _repository.PurgeAllIdempotencyBefore(cutoff);

    public EmailDraftRecord CreateDraft(EmailDraftRecord draft, EmailDraftVersionRecord version) =>
        _repository.CreateDraft(draft, version);

    public EmailDraftRecord? GetDraft(string organizationId, string draftId) =>
        _repository.GetDraft(organizationId, draftId);

    public IReadOnlyList<EmailDraftRecord> ListDrafts(
        string organizationId,
        string? projectId = null,
        string? status = null,
        int limit = 50) =>
        _repository.ListDrafts(organizationId, projectId, status, limit);

    public EmailDraftVersionRecord? GetDraftVersion(string organizationId, string draftId, int version) =>
        _repository.GetDraftVersion(organizationId, draftId, version);

    public IReadOnlyList<EmailDraftVersionRecord> ListDraftVersions(string organizationId, string draftId) =>
        _repository.ListDraftVersions(organizationId, draftId);

    public EmailDraftRecord SaveDraftVersion(
        string organizationId,
        string draftId,
        int expectedVersion,
        EmailDraftRecord updated,
        EmailDraftVersionRecord version) =>
        _repository.SaveDraftVersion(organizationId, draftId, expectedVersion, updated, version);

    public EmailDraftRecord UpdateDraftStatus(
        string organizationId,
        string draftId,
        int expectedVersion,
        string status,
        DateTimeOffset now,
        string? errorCode = null) =>
        _repository.UpdateDraftStatus(organizationId, draftId, expectedVersion, status, now, errorCode);

    public (EmailDraftRecord Draft, EmailDraftApprovalRecord Approval, EmailSendRecord? Send) DecideDraft(
        string organizationId,
        string draftId,
        int expectedVersion,
        EmailDraftApprovalRecord approval,
        EmailSendRecord? send,
        DateTimeOffset now) =>
        _repository.DecideDraft(organizationId, draftId, expectedVersion, approval, send, now);

    public EmailDraftApprovalRecord? GetApproval(string organizationId, string draftId, int version) =>
        _repository.GetApproval(organizationId, draftId, version);

    public IReadOnlyList<EmailDraftApprovalRecord> ListApprovals(string organizationId, string draftId) =>
        _repository.ListApprovals(organizationId, draftId);

    public EmailSendRecord? GetSend(string organizationId, string sendId) =>
        _repository.GetSend(organizationId, sendId);

    public EmailSendRecord? GetSendForDraft(string organizationId, string draftId, string? status = null) =>
        _repository.GetSendForDraft(organizationId, draftId, status);

    public IReadOnlyList<EmailSendRecord> ListSends(
        string organizationId,
        string? projectId = null,
        string? status = null,
        int limit = 50) =>
        _repository.ListSends(organizationId, projectId, status, limit);

    public IReadOnlyList<EmailSendRecord> ListDueSends(DateTimeOffset now, int limit = 20) =>
        _repository.ListDueSends(now, limit);

    public EmailSendRecord? TryLeaseSend(
        string organizationId,
        string sendId,
        string leaseOwner,
        DateTimeOffset now,
        int leaseSeconds = EmailWorkflowLimits.SendLeaseSeconds) =>
        _repository.TryLeaseSend(organizationId, sendId, leaseOwner, now, leaseSeconds);

    public EmailSendRecord MarkHandoffStarted(
        string organizationId,
        string sendId,
        string leaseOwner,
        DateTimeOffset now) =>
        _repository.MarkHandoffStarted(organizationId, sendId, leaseOwner, now);

    public EmailSendRecord CompleteSendAccepted(
        string organizationId,
        string sendId,
        string leaseOwner,
        DateTimeOffset now,
        string? providerMessageId,
        string? providerThreadId,
        string? rfcMessageId) =>
        _repository.CompleteSendAccepted(
            organizationId, sendId, leaseOwner, now, providerMessageId, providerThreadId, rfcMessageId);

    public EmailSendRecord RecordSendFailure(
        string organizationId,
        string sendId,
        string leaseOwner,
        DateTimeOffset now,
        string errorCode,
        string error,
        bool retryable,
        bool handedOff,
        DateTimeOffset? nextAttemptAt = null) =>
        _repository.RecordSendFailure(
            organizationId, sendId, leaseOwner, now, errorCode, error, retryable, handedOff, nextAttemptAt);

    public EmailSendRecord MarkSendUnknown(
        string organizationId,
        string sendId,
        string? leaseOwner,
        DateTimeOffset now,
        string reasonCode,
        string detail) =>
        _repository.MarkSendUnknown(organizationId, sendId, leaseOwner, now, reasonCode, detail);

    public EmailSendRecord CancelQueuedSend(
        string organizationId,
        string sendId,
        DateTimeOffset now,
        string reasonCode = EmailSendReasonCodes.Cancelled) =>
        _repository.CancelQueuedSend(organizationId, sendId, now, reasonCode);

    public EmailSendRecord RetryFailedSend(string organizationId, string sendId, DateTimeOffset now) =>
        _repository.RetryFailedSend(organizationId, sendId, now);

    public EmailSendExceptionRecord? GetException(string organizationId, string exceptionId) =>
        _repository.GetException(organizationId, exceptionId);

    public IReadOnlyList<EmailSendExceptionRecord> ListExceptions(
        string organizationId,
        string? status = null,
        int limit = 50) =>
        _repository.ListExceptions(organizationId, status, limit);

    public EmailSendExceptionRecord ResolveException(
        string organizationId,
        string exceptionId,
        string actorUserId,
        string note,
        DateTimeOffset now) =>
        _repository.ResolveException(organizationId, exceptionId, actorUserId, note, now);

    public EmailSendExceptionRecord OpenAuditGapException(
        string organizationId,
        string sendId,
        DateTimeOffset now) =>
        _repository.OpenAuditGapException(organizationId, sendId, now);

    public EmailSendExceptionRecord OpenExceptionInternal(
        string organizationId,
        string sendId,
        string reasonCode,
        string detail,
        bool retryable,
        DateTimeOffset now) =>
        _repository.OpenExceptionInternal(organizationId, sendId, reasonCode, detail, retryable, now);

    public EmailInboundBindingRecord CreateInboundBinding(EmailInboundBindingRecord binding) =>
        _repository.CreateInboundBinding(binding);

    public EmailInboundBindingRecord? GetInboundBinding(string organizationId, string bindingId) =>
        _repository.GetInboundBinding(organizationId, bindingId);

    public IReadOnlyList<EmailInboundBindingRecord> ListInboundBindings(
        string organizationId,
        bool includeDisabled = true) =>
        _repository.ListInboundBindings(organizationId, includeDisabled);

    public IReadOnlyList<EmailInboundBindingRecord> ListActiveInboundBindings() =>
        _repository.ListActiveInboundBindings();

    public EmailInboundBindingRecord UpdateInboundBinding(
        string organizationId,
        string bindingId,
        int expectedVersion,
        EmailInboundBindingRecord updated,
        DateTimeOffset now) =>
        _repository.UpdateInboundBinding(organizationId, bindingId, expectedVersion, updated, now);

    public EmailInboundBindingRecord DisableInboundBinding(
        string organizationId,
        string bindingId,
        int expectedVersion,
        DateTimeOffset now) =>
        _repository.DisableInboundBinding(organizationId, bindingId, expectedVersion, now);

    public EmailInboundCursorRecord? GetInboundCursor(string organizationId, string bindingId) =>
        _repository.GetInboundCursor(organizationId, bindingId);

    public IReadOnlyList<EmailInboundCursorRecord> ListInboundCursors(string organizationId) =>
        _repository.ListInboundCursors(organizationId);

    public EmailInboundCursorRecord SaveInboundCursorError(
        string organizationId,
        string bindingId,
        string connectionId,
        string mailboxKey,
        string providerCursorJson,
        int uidValidity,
        int lastUid,
        string errorCode,
        DateTimeOffset now) =>
        _repository.SaveInboundCursorError(
            organizationId, bindingId, connectionId, mailboxKey, providerCursorJson, uidValidity, lastUid, errorCode, now);

    public EmailInboundReceiptRecord? GetInboundReceipt(string organizationId, string receiptId) =>
        _repository.GetInboundReceipt(organizationId, receiptId);

    public EmailInboundReceiptRecord? FindLatestInboundReceiptByIdentity(
        string organizationId,
        string connectionId,
        string mailboxKey,
        string providerMessageId) =>
        _repository.FindLatestInboundReceiptByIdentity(
            organizationId, connectionId, mailboxKey, providerMessageId);

    public EmailInboundReceiptRecord? FindLatestInboundReceiptByRfc(
        string organizationId,
        string connectionId,
        string rfcMessageId,
        string payloadHash) =>
        _repository.FindLatestInboundReceiptByRfc(
            organizationId, connectionId, rfcMessageId, payloadHash);

    public IReadOnlyList<EmailInboundReceiptRecord> ListInboundReceipts(
        string organizationId,
        string? bindingId = null,
        string? status = null,
        int limit = 50) =>
        _repository.ListInboundReceipts(organizationId, bindingId, status, limit);

    public IReadOnlyList<EmailInboundReceiptRecord> ListInboundQuarantine(
        string organizationId,
        int limit = 50) =>
        _repository.ListInboundQuarantine(organizationId, limit);

    public EmailSentSuppressionRecord GetSentSuppression(string organizationId, string connectionId) =>
        _repository.GetSentSuppression(organizationId, connectionId);

    public EmailInboundCommitResult CommitInboundPoll(
        string organizationId,
        EmailInboundBindingRecord binding,
        string mailboxKey,
        string providerCursorJson,
        int uidValidity,
        int lastUid,
        IReadOnlyList<EmailInboundReceiptRecord> receipts,
        IReadOnlyList<EmailTriggerJobRecord> triggers,
        DateTimeOffset now) =>
        _repository.CommitInboundPoll(
            organizationId, binding, mailboxKey, providerCursorJson, uidValidity, lastUid, receipts, triggers, now);

    public EmailInboundCommitResult RecordInboundRelease(
        string organizationId,
        EmailInboundReceiptRecord releasedReceipt,
        EmailTriggerJobRecord trigger,
        DateTimeOffset now) =>
        _repository.RecordInboundRelease(organizationId, releasedReceipt, trigger, now);

    public EmailInboundReceiptRecord RejectInboundReceipt(
        string organizationId,
        string receiptId,
        string reviewedByUserId,
        string? reviewNote,
        DateTimeOffset now) =>
        _repository.RejectInboundReceipt(organizationId, receiptId, reviewedByUserId, reviewNote, now);

    public EmailTriggerJobRecord? GetInboundTrigger(string organizationId, string triggerId) =>
        _repository.GetInboundTrigger(organizationId, triggerId);

    public IReadOnlyList<EmailTriggerJobRecord> ListInboundTriggers(
        string organizationId,
        string? bindingId = null,
        string? status = null,
        int limit = 50) =>
        _repository.ListInboundTriggers(organizationId, bindingId, status, limit);

    public IReadOnlyList<EmailTriggerJobRecord> ListDueInboundTriggers(
        DateTimeOffset now,
        int limit = 20) =>
        _repository.ListDueInboundTriggers(now, limit);

    public int ReapExpiredInboundTriggerLeases(DateTimeOffset now) =>
        _repository.ReapExpiredInboundTriggerLeases(now);

    public EmailTriggerJobRecord? TryLeaseInboundTrigger(
        string organizationId,
        string triggerId,
        string leaseOwner,
        DateTimeOffset now,
        int leaseSeconds = EmailInboundLimits.TriggerLeaseSeconds) =>
        _repository.TryLeaseInboundTrigger(organizationId, triggerId, leaseOwner, now, leaseSeconds);

    public bool CompleteInboundTriggerSuccess(
        string organizationId,
        string triggerId,
        string leaseOwner,
        string runId,
        DateTimeOffset now) =>
        _repository.CompleteInboundTriggerSuccess(organizationId, triggerId, leaseOwner, runId, now);

    public EmailTriggerJobRecord RecordInboundTriggerFailure(
        string organizationId,
        string triggerId,
        string leaseOwner,
        string errorCode,
        string error,
        bool retryable,
        DateTimeOffset now) =>
        _repository.RecordInboundTriggerFailure(
            organizationId, triggerId, leaseOwner, errorCode, error, retryable, now);

    public EmailTriggerJobRecord RetryFailedInboundTrigger(
        string organizationId,
        string triggerId,
        DateTimeOffset now) =>
        _repository.RetryFailedInboundTrigger(organizationId, triggerId, now);

    public int CountRecentInboundTriggers(string organizationId, string bindingId, DateTimeOffset since) =>
        _repository.CountRecentInboundTriggers(organizationId, bindingId, since);

    public int FailPendingInboundTriggersForBinding(
        string organizationId,
        string bindingId,
        string reasonCode,
        string detail,
        DateTimeOffset now) =>
        _repository.FailPendingInboundTriggersForBinding(
            organizationId, bindingId, reasonCode, detail, now);

    public int ReapExpiredSendLeases(DateTimeOffset now) =>
        _repository.ReapExpiredSendLeases(now);

    public EmailCleanupResult RunRetentionCleanup(
        DateTimeOffset now,
        int metadataRetentionDays = EmailWorkflowLimits.MetadataRetentionDays,
        int batchSize = EmailWorkflowLimits.CleanupBatchSize) =>
        _repository.RunRetentionCleanup(now, metadataRetentionDays, batchSize);
}
