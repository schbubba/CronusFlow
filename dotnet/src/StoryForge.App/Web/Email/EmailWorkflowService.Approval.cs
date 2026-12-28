using System.Text.Json;
using StoryForge.App.Audit;
using StoryForge.App.Security;
using StoryForge.Email;

namespace StoryForge.App.Web.Email;

internal sealed partial class EmailWorkflowService
{
    public async Task<(EmailDraftRecord Draft, EmailDraftApprovalRecord Approval, EmailSendRecord? Send)>
        DecideDraftAsync(
            string organizationId,
            string actorUserId,
            string draftId,
            int expectedVersion,
            string decision,
            string? note,
            CancellationToken cancellationToken = default)
    {
        if (!EmailApprovalDecisions.IsValid(decision))
        {
            throw new EmailValidationException("decision must be approved or rejected.");
        }

        var draft = _store.GetDraft(organizationId, draftId)
            ?? throw new EmailNotFoundException("The email draft was not found.");
        EnsureActiveHuman(organizationId, actorUserId);
        if (!_authority.HasProjectPermission(
                organizationId, draft.ProjectId, actorUserId, RbacPermissions.EmailSend))
        {
            throw new EmailAuthorizationException(
                "email.send_required",
                "Approving or rejecting a draft needs email.send on the project.");
        }

        EnsureDraftGrant(organizationId, draft.ConnectionId, draft.ProjectId);
        _audit.RequireAvailable();
        var version = _store.GetDraftVersion(organizationId, draftId, draft.CurrentVersion);
        if (version is null)
        {
            throw new EmailStateException(
                "email.draft.content_purged",
                "The draft content is not available.");
        }

        if (string.Equals(actorUserId, draft.CreatedByUserId, StringComparison.Ordinal)
            || string.Equals(actorUserId, version.CreatedByUserId, StringComparison.Ordinal))
        {
            throw new EmailAuthorizationException(
                "email.draft.self_approval_forbidden",
                "A different active human must approve or reject this draft.");
        }

        var prepared = await ValidateStoredDraftAsync(
                organizationId,
                draft,
                version,
                requireSendGrant: true,
                cancellationToken)
            .ConfigureAwait(false);
        if (!string.Equals(prepared.ContentHash, draft.CurrentContentHash, StringComparison.Ordinal))
        {
            throw new EmailStateException(
                "email.draft.content_mismatch",
                "The draft content no longer matches its recorded hash.");
        }

        var boundedNote = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        if (boundedNote is { Length: > 500 } || boundedNote?.Any(char.IsControl) == true)
        {
            throw new EmailValidationException("note must be bounded printable text.");
        }

        var now = Now;
        var approvalId = EmailIds.NewApprovalId();
        var approval = new EmailDraftApprovalRecord(
            organizationId,
            approvalId,
            draftId,
            draft.CurrentVersion,
            draft.CurrentContentHash,
            decision,
            actorUserId,
            boundedNote,
            now,
            now.AddHours(EmailWorkflowLimits.ApprovalLifetimeHours));
        EmailSendRecord? send = null;
        if (decision == EmailApprovalDecisions.Approved)
        {
            var sendId = EmailIds.NewSendId();
            send = new EmailSendRecord(
                organizationId,
                sendId,
                draftId,
                draft.CurrentVersion,
                draft.CurrentContentHash,
                draft.ConnectionId,
                $"email-send:{draftId}:{draft.CurrentVersion}:{draft.CurrentContentHash}",
                approvalId,
                actorUserId,
                EmailSendStatuses.Pending,
                EmailHandoffPhases.None,
                null,
                0,
                EmailWorkflowLimits.MaxSendAttempts,
                null,
                null,
                now,
                null,
                null,
                null,
                null,
                null,
                EmailIds.NewSentMarker(),
                null,
                now,
                now,
                null,
                null);
        }

        var result = _store.DecideDraft(organizationId, draftId, expectedVersion, approval, send, now);
        try
        {
            _audit.Record(
                decision == EmailApprovalDecisions.Approved
                    ? EmailAuditEvents.DraftApproved
                    : EmailAuditEvents.DraftRejected,
                decision,
                "email_draft",
                draftId,
                new Dictionary<string, object?>
                {
                    ["draftId"] = draftId,
                    ["approvalId"] = approvalId,
                    ["projectId"] = draft.ProjectId,
                    ["draftVersion"] = draft.CurrentVersion,
                    ["decision"] = decision,
                    ["status"] = result.Draft.Status,
                    ["version"] = result.Draft.Version,
                },
                actorUserId);
            if (send is not null)
            {
                _audit.Record(
                    EmailAuditEvents.SendQueued,
                    "queue",
                    "email_send",
                    send.SendId,
                    new Dictionary<string, object?>
                    {
                        ["draftId"] = draftId,
                        ["sendId"] = send.SendId,
                        ["projectId"] = draft.ProjectId,
                        ["connectionId"] = send.ConnectionId,
                        ["draftVersion"] = send.DraftVersion,
                        ["status"] = send.Status,
                        ["handoffPhase"] = send.HandoffPhase,
                    },
                    actorUserId);
            }
        }
        catch
        {
            _store.RollbackDecision(organizationId, draftId, approvalId, expectedVersion, now);
            throw;
        }

        return result;
    }

    public EmailDraftRecord CancelDraft(
        string organizationId,
        string actorUserId,
        string draftId,
        int expectedVersion)
    {
        EnsureActiveHuman(organizationId, actorUserId);
        var draft = _store.GetDraft(organizationId, draftId)
            ?? throw new EmailNotFoundException("The email draft was not found.");
        var canWrite = _authority.HasProjectPermission(
            organizationId, draft.ProjectId, actorUserId, RbacPermissions.EmailWrite);
        var canSend = _authority.HasProjectPermission(
            organizationId, draft.ProjectId, actorUserId, RbacPermissions.EmailSend);
        if (!canSend && !(canWrite && string.Equals(draft.CreatedByUserId, actorUserId, StringComparison.Ordinal)))
        {
            throw new EmailAuthorizationException(
                "email.cancel_required",
                "Cancelling this draft needs email.send or the creator's email.write permission.");
        }

        _audit.RequireAvailable();
        var send = _store.GetSendForDraft(organizationId, draftId);
        var now = Now;
        EmailDraftRecord updated;
        if (send is not null && send.Status is EmailSendStatuses.Pending or EmailSendStatuses.Cancelled)
        {
            if (send.Status == EmailSendStatuses.Pending)
            {
                _ = _store.CancelQueuedSend(organizationId, send.SendId, now);
            }

            updated = _store.GetDraft(organizationId, draftId)!;
        }
        else if (send is not null && send.Status is EmailSendStatuses.Dispatching
                 or EmailSendStatuses.Succeeded or EmailSendStatuses.Unknown)
        {
            throw new EmailStateException(
                "email.send.cannot_cancel",
                "A dispatching, unknown or accepted send cannot be cancelled.");
        }
        else
        {
            updated = _store.UpdateDraftStatus(
                organizationId, draftId, expectedVersion, EmailDraftStatuses.Cancelled, now);
        }

        _audit.Record(
            EmailAuditEvents.DraftCancelled,
            "cancel",
            "email_draft",
            draftId,
            new Dictionary<string, object?>
            {
                ["draftId"] = draftId,
                ["projectId"] = draft.ProjectId,
                ["status"] = updated.Status,
                ["version"] = updated.Version,
                ["reasonCode"] = EmailSendReasonCodes.Cancelled,
            },
            actorUserId);
        return updated;
    }

    public EmailSendRecord RetryFailedSend(
        string organizationId,
        string actorUserId,
        string sendId)
    {
        EnsureActiveHuman(organizationId, actorUserId);
        var send = _store.GetSend(organizationId, sendId)
            ?? throw new EmailNotFoundException("The email send was not found.");
        var draft = _store.GetDraft(organizationId, send.DraftId)
            ?? throw new EmailNotFoundException("The email draft was not found.");
        if (!_authority.HasProjectPermission(
                organizationId, draft.ProjectId, actorUserId, RbacPermissions.EmailSend))
        {
            throw new EmailAuthorizationException(
                "email.send_required", "Retrying a send needs email.send on the project.");
        }

        if (!_authority.IsActiveHuman(organizationId, send.ApproverUserId)
            || !_authority.HasProjectPermission(
                organizationId, draft.ProjectId, send.ApproverUserId, RbacPermissions.EmailSend))
        {
            throw new EmailAuthorizationException(
                EmailSendReasonCodes.ApproverUnauthorized,
                "The approving human is no longer active or authorized.");
        }

        _audit.RequireAvailable();
        var now = Now;
        var retried = _store.RetryFailedSend(organizationId, sendId, now);
        _audit.Record(
            EmailAuditEvents.SendRetried,
            "retry",
            "email_send",
            sendId,
            new Dictionary<string, object?>
            {
                ["sendId"] = sendId,
                ["draftId"] = send.DraftId,
                ["projectId"] = draft.ProjectId,
                ["status"] = retried.Status,
                ["attemptCount"] = retried.Attempts,
            },
            actorUserId);
        return retried;
    }

    public EmailSendExceptionRecord ResolveException(
        string organizationId,
        string actorUserId,
        string exceptionId,
        string note)
    {
        EnsureActiveHuman(organizationId, actorUserId);
        var exception = _store.GetException(organizationId, exceptionId)
            ?? throw new EmailNotFoundException("The email send exception was not found.");
        var send = _store.GetSend(organizationId, exception.SendId)
            ?? throw new EmailNotFoundException("The email send was not found.");
        var draft = _store.GetDraft(organizationId, send.DraftId)
            ?? throw new EmailNotFoundException("The email draft was not found.");
        if (!_authority.HasProjectPermission(
                organizationId, draft.ProjectId, actorUserId, RbacPermissions.EmailSend))
        {
            throw new EmailAuthorizationException(
                "email.send_required",
                "Resolving an unknown-outcome exception needs email.send on the project.");
        }

        _audit.RequireAvailable();
        var now = Now;
        var resolved = _store.ResolveException(organizationId, exceptionId, actorUserId, note, now);
        _audit.Record(
            EmailAuditEvents.SendExceptionResolved,
            "resolve",
            "email_send_exception",
            exceptionId,
            new Dictionary<string, object?>
            {
                ["sendId"] = exception.SendId,
                ["exceptionId"] = exceptionId,
                ["projectId"] = draft.ProjectId,
                ["reasonCode"] = resolved.ReasonCode,
                ["status"] = resolved.Status,
            },
            actorUserId);
        return resolved;
    }

    public async Task<EmailProviderVerifyResult> VerifyConnectionAsync(
        string organizationId,
        string actorUserId,
        string connectionId,
        int expectedVersion,
        CancellationToken cancellationToken = default)
    {
        EnsureActiveHuman(organizationId, actorUserId);
        var connection = _store.GetConnection(organizationId, connectionId)
            ?? throw new EmailNotFoundException("The email connection was not found.");
        if (connection.Version != expectedVersion)
        {
            throw new EmailVersionConflictException();
        }

        _audit.RequireAvailable();
        string? secretJson;
        try
        {
            secretJson = await _vault.ResolveAsync(organizationId, connectionId, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (EmailVaultException)
        {
            return new EmailProviderVerifyResult(
                false, "vault.unavailable", "The credential vault is not available.", null, []);
        }

        if (string.IsNullOrWhiteSpace(secretJson))
        {
            return new EmailProviderVerifyResult(
                false, "vault.unavailable", "The credential vault has no email secret.", null, []);
        }

        if (!_providers.TryGetValue(connection.ProviderKind, out var provider))
        {
            return new EmailProviderVerifyResult(
                false, "provider.unavailable", "The email provider is not available.", null, []);
        }

        var now = Now;
        var result = await provider.VerifyAsync(
                connection,
                secretJson,
                TimeSpan.FromSeconds(EmailWorkflowLimits.SendTimeoutSeconds),
                _allowlist,
                cancellationToken)
            .ConfigureAwait(false);
        if (result.Success)
        {
            if (!string.IsNullOrWhiteSpace(result.UpdatedSecretJson))
            {
                try
                {
                    await _vault.SetAsync(
                            organizationId,
                            connectionId,
                            result.UpdatedSecretJson,
                            cancellationToken)
                        .ConfigureAwait(false);
                }
                catch (EmailVaultException)
                {
                    return new EmailProviderVerifyResult(
                        false, "vault.unavailable", "The credential vault is not available.", null, []);
                }
            }

            var updated = _store.MarkConnectionVerified(
                organizationId,
                connectionId,
                expectedVersion,
                result.AccountLabel ?? connection.AccountLabel ?? connection.Id(),
                JsonSerializer.Serialize(result.Capabilities),
                now);
            _audit.Record(
                EmailAuditEvents.ConnectionVerified,
                "verify",
                "email_connection",
                connectionId,
                new Dictionary<string, object?>
                {
                    ["connectionId"] = connectionId,
                    ["providerKind"] = connection.ProviderKind,
                    ["status"] = updated.Status,
                    ["version"] = updated.Version,
                    ["secretSet"] = true,
                },
                actorUserId);
            return result;
        }

        var needsReauth = string.Equals(
            result.ErrorCode, "connection.auth_failed", StringComparison.OrdinalIgnoreCase);
        _ = _store.MarkConnectionError(
            organizationId,
            connectionId,
            result.ErrorCode,
            needsReauth,
            now);
        _audit.Record(
            EmailAuditEvents.ConnectionVerified,
            "verify",
            "email_connection",
            connectionId,
            new Dictionary<string, object?>
            {
                ["connectionId"] = connectionId,
                ["providerKind"] = connection.ProviderKind,
                ["status"] = needsReauth
                    ? EmailConnectionStatuses.NeedsReauth
                    : connection.Status,
                ["errorCode"] = result.ErrorCode ?? "connection.unavailable",
                ["secretSet"] = true,
            },
            actorUserId,
            outcome: "failure");
        return result;
    }
}
