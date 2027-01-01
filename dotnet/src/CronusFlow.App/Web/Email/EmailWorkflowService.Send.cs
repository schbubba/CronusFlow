using CronusFlow.App.Audit;
using CronusFlow.App.Security;
using CronusFlow.Email;

namespace CronusFlow.App.Web.Email;

internal sealed partial class EmailWorkflowService
{
    public async Task<EmailSendOutcome> ProcessSendAsync(
        string organizationId,
        string sendId,
        string leaseOwner,
        CancellationToken cancellationToken = default)
    {
        try
        {
            _audit.RequireAvailable();
        }
        catch (Exception)
        {
            return new EmailSendOutcome(false, "audit.unavailable");
        }

        var now = Now;
        var leased = _store.TryLeaseSend(organizationId, sendId, leaseOwner, now);
        if (leased is null)
        {
            return new EmailSendOutcome(false, "send.not_leased");
        }

        var send = leased;
        var draft = _store.GetDraft(organizationId, send.DraftId);
        var version = draft is null
            ? null
            : _store.GetDraftVersion(organizationId, send.DraftId, send.DraftVersion);
        if (draft is null || version is null)
        {
            _store.RecordSendFailure(
                organizationId, sendId, leaseOwner, now,
                EmailSendReasonCodes.GrantMissing, "The draft is not available.",
                retryable: false, handedOff: false);
            AuditBestEffort(EmailAuditEvents.SendFailed, send, draft, null, "send.failed", "failure");
            return new EmailSendOutcome(false, EmailSendReasonCodes.GrantMissing);
        }

        var connection = _store.GetConnection(organizationId, send.ConnectionId);
        if (connection is null
            || connection.Status != EmailConnectionStatuses.Active
            || !_authority.IsActiveHuman(organizationId, send.ApproverUserId)
            || !_authority.HasProjectPermission(
                organizationId, draft.ProjectId, send.ApproverUserId, RbacPermissions.EmailSend))
        {
            var code = connection is null || connection.Status != EmailConnectionStatuses.Active
                ? EmailSendReasonCodes.ConnectionUnavailable
                : EmailSendReasonCodes.ApproverUnauthorized;
            var rejected = _store.RecordSendFailure(
                organizationId, sendId, leaseOwner, now, code,
                code == EmailSendReasonCodes.ApproverUnauthorized
                    ? "The approving human is no longer active or authorized."
                    : "The email connection is no longer active.",
                retryable: false, handedOff: false);
            AuditBestEffort(EmailAuditEvents.SendFailed, rejected, draft, connection, code, "failure");
            return new EmailSendOutcome(false, code);
        }

        var grant = _store.GetGrant(organizationId, connection.ConnectionId, draft.ProjectId);
        if (grant is null
            || !grant.Operations.Contains(EmailGrantOperations.Send, StringComparer.Ordinal))
        {
            var failed = _store.RecordSendFailure(
                organizationId, sendId, leaseOwner, now,
                EmailSendReasonCodes.GrantMissing,
                "The connection no longer has an active send grant on the project.",
                retryable: false, handedOff: false);
            AuditBestEffort(EmailAuditEvents.SendFailed, failed, draft, connection,
                EmailSendReasonCodes.GrantMissing, "failure");
            return new EmailSendOutcome(false, EmailSendReasonCodes.GrantMissing);
        }

        if (!_providers.TryGetValue(connection.ProviderKind, out var provider))
        {
            var failed = _store.RecordSendFailure(
                organizationId, sendId, leaseOwner, now,
                "provider.unavailable", "The email provider is not available.",
                retryable: false, handedOff: false);
            AuditBestEffort(EmailAuditEvents.SendFailed, failed, draft, connection,
                "provider.unavailable", "failure");
            return new EmailSendOutcome(false, "provider.unavailable");
        }

        string? secretJson;
        try
        {
            secretJson = await _vault.ResolveAsync(organizationId, connection.ConnectionId, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (EmailVaultException)
        {
            secretJson = null;
        }

        if (string.IsNullOrWhiteSpace(secretJson))
        {
            var retryableSend = _store.RecordSendFailure(
                organizationId, sendId, leaseOwner, now,
                EmailSendReasonCodes.VaultUnavailable,
                "The credential vault is not available; the send was not handed off.",
                retryable: true, handedOff: false);
            if (retryableSend.Status == EmailSendStatuses.Failed)
            {
                AuditBestEffort(EmailAuditEvents.SendFailed, retryableSend, draft, connection,
                    EmailSendReasonCodes.VaultUnavailable, "failure");
            }

            return new EmailSendOutcome(false, EmailSendReasonCodes.VaultUnavailable);
        }

        var attachments = EmailValidation.ReadAttachments(version.AttachmentsJson);
        var attachmentContents = new List<EmailProviderAttachment>();
        foreach (var attachment in attachments)
        {
            var content = _attachments is null
                ? null
                : await _attachments.ResolveAsync(
                        organizationId, draft.ProjectId, attachment, cancellationToken)
                    .ConfigureAwait(false);
            if (content is null
                || content.Bytes.Length != attachment.ByteLength
                || (attachment.Sha256 is not null
                    && !string.Equals(attachment.Sha256, content.Sha256, StringComparison.OrdinalIgnoreCase)))
            {
                var failed = _store.RecordSendFailure(
                    organizationId, sendId, leaseOwner, now,
                    "attachment.unavailable",
                    "An attachment reference is no longer accessible or within its recorded size.",
                    retryable: false, handedOff: false);
                AuditBestEffort(EmailAuditEvents.SendFailed, failed, draft, connection,
                    "attachment.unavailable", "failure");
                return new EmailSendOutcome(false, "attachment.unavailable");
            }

            attachmentContents.Add(new EmailProviderAttachment(
                attachment.FileName, attachment.MediaType, content.Bytes));
        }

        try
        {
            var result = await provider.SendAsync(
                    new EmailProviderSendRequest(
                        connection,
                        secretJson,
                        version,
                        attachments,
                        attachmentContents,
                        send.SentMarker,
                        TimeSpan.FromSeconds(EmailWorkflowLimits.SendTimeoutSeconds),
                        async token =>
                        {
                            _store.MarkHandoffStarted(organizationId, sendId, leaseOwner, Now);
                            await Task.CompletedTask.ConfigureAwait(false);
                        },
                        leaseOwner,
                        async updatedJson =>
                        {
                            await _vault.SetAsync(
                                    organizationId,
                                    connection.ConnectionId,
                                    updatedJson,
                                    cancellationToken)
                                .ConfigureAwait(false);
                        }),
                    _allowlist,
                    cancellationToken)
                .ConfigureAwait(false);
            now = Now;
            switch (result.Outcome)
            {
                case EmailProviderSendOutcome.Accepted:
                {
                    var accepted = _store.CompleteSendAccepted(
                        organizationId,
                        sendId,
                        leaseOwner,
                        now,
                        result.ProviderMessageId,
                        result.ProviderThreadId,
                        result.RfcMessageId);
                    try
                    {
                        _audit.Record(
                            EmailAuditEvents.SendSucceeded,
                            "send",
                            "email_send",
                            sendId,
                            new Dictionary<string, object?>
                            {
                                ["sendId"] = sendId,
                                ["draftId"] = accepted.DraftId,
                                ["projectId"] = draft.ProjectId,
                                ["connectionId"] = accepted.ConnectionId,
                                ["status"] = accepted.Status,
                                ["handoffPhase"] = accepted.HandoffPhase,
                                ["attemptCount"] = accepted.Attempts,
                            });
                    }
                    catch (Exception)
                    {
                        // The provider accepted the message. Never reset or retry it.
                        _store.OpenAuditGapException(organizationId, sendId, now);
                        _audit.Record(
                            EmailAuditEvents.SendAuditGap,
                            "audit_gap",
                            "email_send",
                            sendId,
                            new Dictionary<string, object?>
                            {
                                ["sendId"] = sendId,
                                ["draftId"] = accepted.DraftId,
                                ["status"] = accepted.Status,
                                ["handoffPhase"] = accepted.HandoffPhase,
                            },
                            bestEffort: true,
                            outcome: "failure");
                    }

                    return new EmailSendOutcome(true, accepted.Status);
                }
                case EmailProviderSendOutcome.PreHandoffRetryable:
                {
                    var failed = _store.RecordSendFailure(
                        organizationId,
                        sendId,
                        leaseOwner,
                        now,
                        result.ErrorCode ?? EmailSendReasonCodes.ProviderRetryable,
                        result.SafeError ?? "The provider request failed before handoff.",
                        retryable: true,
                        handedOff: false,
                        nextAttemptAt: result.RetryAfter is { } retryAfter
                            ? now.Add(retryAfter)
                            : null);
                    if (failed.Status == EmailSendStatuses.Failed)
                    {
                        AuditBestEffort(EmailAuditEvents.SendFailed, failed, draft, connection,
                            failed.LastErrorCode ?? EmailSendReasonCodes.ProviderRetryable,
                            "failure");
                    }

                    return new EmailSendOutcome(false, failed.LastErrorCode ?? "provider.retryable");
                }
                case EmailProviderSendOutcome.PreHandoffFailed:
                {
                    var code = result.ErrorCode ?? EmailSendReasonCodes.ProviderRejected;
                    if (code == "connection.auth_failed")
                    {
                        _ = _store.MarkConnectionError(
                            organizationId, connection.ConnectionId, code, needsReauth: true, now);
                    }

                    var failed = _store.RecordSendFailure(
                        organizationId,
                        sendId,
                        leaseOwner,
                        now,
                        code,
                        result.SafeError ?? "The provider rejected the message before handoff.",
                        retryable: false,
                        handedOff: false);
                    AuditBestEffort(EmailAuditEvents.SendFailed, failed, draft, connection,
                        code, "failure");
                    return new EmailSendOutcome(false, code);
                }
                case EmailProviderSendOutcome.PostHandoffRejected:
                {
                    var code = result.ErrorCode ?? EmailSendReasonCodes.ProviderRejected;
                    var failed = _store.RecordSendFailure(
                        organizationId,
                        sendId,
                        leaseOwner,
                        now,
                        code,
                        result.SafeError ?? "The provider rejected the message after handoff.",
                        retryable: false,
                        handedOff: true);
                    AuditBestEffort(EmailAuditEvents.SendFailed, failed, draft, connection,
                        code, "failure");
                    return new EmailSendOutcome(false, code);
                }
                default:
                {
                    var code = result.ErrorCode ?? EmailSendReasonCodes.ProviderUnknown;
                    var unknown = _store.MarkSendUnknown(
                        organizationId,
                        sendId,
                        leaseOwner,
                        now,
                        code,
                        result.SafeError ?? "The provider outcome is unknown.");
                    _audit.Record(
                        EmailAuditEvents.SendUnknown,
                        "send_unknown",
                        "email_send",
                        sendId,
                        new Dictionary<string, object?>
                        {
                            ["sendId"] = sendId,
                            ["draftId"] = unknown.DraftId,
                            ["projectId"] = draft.ProjectId,
                            ["status"] = unknown.Status,
                            ["handoffPhase"] = unknown.HandoffPhase,
                            ["reasonCode"] = code,
                        },
                        outcome: "failure");
                    return new EmailSendOutcome(false, code);
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            var unknown = _store.MarkSendUnknown(
                organizationId, sendId, leaseOwner, Now,
                EmailSendReasonCodes.ProviderUnknown,
                "The host stopped while the provider attempt was in flight.");
            AuditBestEffort(EmailAuditEvents.SendUnknown, unknown, draft, connection,
                EmailSendReasonCodes.ProviderUnknown, "failure");
            throw;
        }
    }

    public async Task<int> ProcessDueSendsAsync(
        string leaseOwner,
        CancellationToken cancellationToken = default)
    {
        _store.ReapExpiredSendLeases(Now);
        var due = _store.ListDueSends(Now, limit: 20);
        var processed = 0;
        foreach (var send in due)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await ProcessSendAsync(send.OrganizationId, send.SendId, leaseOwner, cancellationToken)
                .ConfigureAwait(false);
            processed++;
        }

        return processed;
    }

    public EmailCleanupResult RunCleanup(
        int metadataRetentionDays = EmailWorkflowLimits.MetadataRetentionDays)
    {
        var now = Now;
        var result = _store.RunRetentionCleanup(now, metadataRetentionDays);
        _audit.Record(
            EmailAuditEvents.CleanupCompleted,
            "cleanup",
            "email_store",
            "global",
            new Dictionary<string, object?>
            {
                ["expiredApprovals"] = result.ExpiredApprovals,
                ["expiredDrafts"] = result.ExpiredDrafts,
                ["purgedDraftBodies"] = result.PurgedDraftBodies,
                ["deletedSends"] = result.DeletedSends,
                ["deletedExceptions"] = result.DeletedExceptions,
                ["deletedReceipts"] = result.DeletedInboundReceipts,
                ["deletedTriggers"] = result.DeletedInboundTriggers,
            },
            actorType: "system",
            bestEffort: true);
        return result;
    }
}
