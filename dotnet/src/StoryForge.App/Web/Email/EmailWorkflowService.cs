using System.Text.Json;
using StoryForge.App.Audit;
using StoryForge.App.Security;
using StoryForge.Email;

namespace StoryForge.App.Web.Email;

internal interface IEmailPrincipalAuthority
{
    bool IsActiveHuman(string organizationId, string userId);

    bool HasProjectPermission(
        string organizationId,
        string projectId,
        string userId,
        string permission);
}

internal sealed class RbacEmailPrincipalAuthority : IEmailPrincipalAuthority
{
    private readonly RbacService _rbac;
    private readonly StoryForge.Conductor.Projects.ProjectStore _projects;

    public RbacEmailPrincipalAuthority(
        RbacService rbac,
        StoryForge.Conductor.Projects.ProjectStore projects)
    {
        ArgumentNullException.ThrowIfNull(rbac);
        ArgumentNullException.ThrowIfNull(projects);
        _rbac = rbac;
        _projects = projects;
    }

    public bool IsActiveHuman(string organizationId, string userId)
    {
        var user = _rbac.Store.GetUser(userId);
        if (user is null || !string.Equals(user.Status, "active", StringComparison.Ordinal))
        {
            return false;
        }

        var organization = _rbac.Store.GetOrganization(organizationId);
        return organization is not null
            && string.Equals(organization.Status, "active", StringComparison.Ordinal);
    }

    public bool HasProjectPermission(
        string organizationId,
        string projectId,
        string userId,
        string permission)
    {
        if (!IsActiveHuman(organizationId, userId))
        {
            return false;
        }

        var project = _projects.Get(projectId);
        if (project is null
            || !string.Equals(
                RbacService.EffectiveOrganizationId(project),
                organizationId,
                StringComparison.Ordinal))
        {
            return false;
        }

        var principal = new RbacPrincipal(RbacPrincipal.UserType, userId);
        return _rbac.HasProjectPermission(principal, project, permission);
    }
}

internal sealed record EmailDraftInput(
    string ProjectId,
    string ConnectionId,
    IReadOnlyList<string> To,
    IReadOnlyList<string> Cc,
    IReadOnlyList<string> Bcc,
    string Subject,
    string BodyText,
    IReadOnlyList<EmailDraftAttachment> Attachments,
    string? RunId,
    string? StepId,
    string? OperationId,
    string? WorkItemId);

internal sealed record EmailAttachmentContent(byte[] Bytes, string Sha256);

internal interface IEmailAttachmentContentSource
{
    Task<EmailAttachmentContent?> ResolveAsync(
        string organizationId,
        string projectId,
        EmailDraftAttachment attachment,
        CancellationToken cancellationToken);
}

internal interface IEmailLinkValidator
{
    Task<bool> ValidateAsync(
        string organizationId,
        string projectId,
        string? runId,
        string? stepId,
        string? operationId,
        string? workItemId,
        CancellationToken cancellationToken);
}

internal class EmailWorkflowAudit
{
    private static readonly HashSet<string> AllowedKeys = new(StringComparer.Ordinal)
    {
        "draftId", "sendId", "exceptionId", "connectionId", "approvalId", "grantId",
        "projectId", "providerKind", "status", "version", "draftVersion", "operations",
        "secretSet", "removed", "restartRequired", "credentialAction", "reasonCode",
        "connectionCount", "attemptCount", "recipientCount", "attachmentCount",
        "byteSize", "handoffPhase", "decision", "expiredApprovals", "expiredDrafts",
        "purgedDraftBodies", "deletedSends", "deletedExceptions", "retryCount",
        "contentHashPrefix", "errorCode", "errorFamily", "bindingId", "receiptId",
        "triggerId", "runId", "senderAuthResult", "acceptedCount", "duplicateCount",
        "quarantinedCount", "rejectedCount", "deletedReceipts", "deletedTriggers",
        "reviewedByUserId", "overrideApplied", "inboundStatus",
    };

    private readonly AuditTrail? _audit;

    public EmailWorkflowAudit(AuditTrail? audit) => _audit = audit;

    public bool Enabled => _audit is { Enabled: true };

    public virtual void RequireAvailable()
    {
        if (_audit is null || !_audit.Enabled)
        {
            throw new AuditUnavailableException("Audit is not configured.");
        }

        _audit.RequireAvailable();
    }

    public virtual void Record(
        string eventType,
        string action,
        string targetType,
        string targetId,
        IReadOnlyDictionary<string, object?> metadata,
        string? actorUserId = null,
        string actorType = "human",
        bool bestEffort = false,
        string outcome = "success",
        string severity = "info")
    {
        foreach (var key in metadata.Keys)
        {
            if (!AllowedKeys.Contains(key))
            {
                throw new EmailValidationException("Audit metadata contains an unapproved field.");
            }
        }

        if (_audit is null || !_audit.Enabled)
        {
            if (bestEffort)
            {
                return;
            }

            throw new AuditUnavailableException("Audit is not configured.");
        }

        var actor = string.Equals(actorType, "human", StringComparison.Ordinal)
            && !string.IsNullOrWhiteSpace(actorUserId)
                ? new AuditActorRef("human", actorUserId, actorUserId)
                : new AuditActorRef(actorType, actorUserId, "StoryForge host");
        var submission = new AuditEventSubmission(
            AuditContract.SchemaVersion,
            null,
            eventType,
            EmailAuditEvents.EmailCategory,
            DateTimeOffset.UtcNow,
            outcome,
            severity,
            actor,
            null,
            new AuditTargetRef(targetType, targetId),
            action,
            null,
            JsonSerializer.SerializeToElement(metadata, AuditContract.Json),
            new AuditSourceRef(AuditService.HostProducer));
        if (bestEffort)
        {
            _audit.RecordBestEffort(submission);
            return;
        }

        _audit.Record(submission);
    }
}

internal sealed class EmailWorkflowService
{
    private readonly EmailStore _store;
    private readonly IEmailSecretVault _vault;
    private readonly IReadOnlyDictionary<string, IEmailProvider> _providers;
    private readonly LocalEmailHostAllowlist _allowlist;
    private readonly IEmailPrincipalAuthority _authority;
    private readonly EmailWorkflowAudit _audit;
    private readonly IEmailAttachmentContentSource? _attachments;
    private readonly IEmailLinkValidator? _links;
    private readonly TimeProvider _time;

    public EmailWorkflowService(
        EmailStore store,
        IEmailSecretVault vault,
        IEnumerable<IEmailProvider> providers,
        LocalEmailHostAllowlist allowlist,
        IEmailPrincipalAuthority authority,
        AuditTrail? audit = null,
        IEmailAttachmentContentSource? attachments = null,
        IEmailLinkValidator? links = null,
        TimeProvider? time = null,
        EmailWorkflowAudit? auditSink = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentNullException.ThrowIfNull(providers);
        ArgumentNullException.ThrowIfNull(allowlist);
        ArgumentNullException.ThrowIfNull(authority);
        _store = store;
        _vault = vault;
        _providers = providers.ToDictionary(provider => provider.ProviderKind, StringComparer.Ordinal);
        _allowlist = allowlist;
        _authority = authority;
        _audit = auditSink ?? new EmailWorkflowAudit(audit);
        _attachments = attachments;
        _links = links;
        _time = time ?? TimeProvider.System;
    }

    public EmailWorkflowAudit Audit => _audit;

    public EmailStore Store => _store;

    public IReadOnlyDictionary<string, IEmailProvider> Providers => _providers;

    public DateTimeOffset Now => _time.GetUtcNow();

    public async Task<EmailDraftRecord> CreateDraftAsync(
        string organizationId,
        string actorUserId,
        EmailDraftInput input,
        string? recordedHumanActorId = null,
        string? serviceIdentityId = null,
        CancellationToken cancellationToken = default)
    {
        var creator = recordedHumanActorId ?? actorUserId;
        EnsureHumanPermission(organizationId, creator, input.ProjectId, RbacPermissions.EmailWrite);
        _audit.RequireAvailable();
        var now = Now;
        var prepared = await PrepareDraftAsync(
                organizationId,
                input,
                requireDraftGrant: true,
                cancellationToken)
            .ConfigureAwait(false);
        var draftId = EmailIds.NewDraftId();
        var draft = new EmailDraftRecord(
            organizationId,
            draftId,
            input.ProjectId,
            input.ConnectionId,
            prepared.RunId,
            prepared.StepId,
            prepared.OperationId,
            prepared.WorkItemId,
            EmailDraftStatuses.Draft,
            1,
            prepared.ContentHash,
            1,
            creator,
            string.IsNullOrWhiteSpace(serviceIdentityId) ? null : EmailValidation.RequireSafeId(serviceIdentityId, "serviceIdentityId"),
            now,
            now,
            now.AddDays(EmailWorkflowLimits.DraftLifetimeDays),
            null);
        var version = new EmailDraftVersionRecord(
            organizationId,
            draftId,
            1,
            input.ConnectionId,
            prepared.SenderIdentity,
            prepared.RunId,
            prepared.StepId,
            prepared.OperationId,
            prepared.WorkItemId,
            prepared.Subject,
            prepared.BodyText,
            prepared.ToJson,
            prepared.CcJson,
            prepared.BccJson,
            prepared.AttachmentsJson,
            prepared.ContentHash,
            actorUserId,
            draft.CreatedByServiceIdentityId,
            now);
        _store.CreateDraft(draft, version);
        try
        {
            _audit.Record(
                EmailAuditEvents.DraftCreated,
                "create",
                "email_draft",
                draftId,
                new Dictionary<string, object?>
                {
                    ["draftId"] = draftId,
                    ["projectId"] = input.ProjectId,
                    ["connectionId"] = input.ConnectionId,
                    ["version"] = 1,
                    ["draftVersion"] = 1,
                    ["status"] = EmailDraftStatuses.Draft,
                    ["recipientCount"] = EmailValidation.ReadAddressList(prepared.ToJson, "to").Count
                        + EmailValidation.ReadAddressList(prepared.CcJson, "cc").Count
                        + EmailValidation.ReadAddressList(prepared.BccJson, "bcc").Count,
                    ["attachmentCount"] = EmailValidation.ReadAttachments(prepared.AttachmentsJson).Count,
                },
                actorUserId);
        }
        catch
        {
            _store.UpdateDraftStatus(
                organizationId, draftId, 1, EmailDraftStatuses.Cancelled, now, "audit.unavailable");
            throw;
        }

        return draft;
    }

    public async Task<EmailDraftRecord> UpdateDraftAsync(
        string organizationId,
        string actorUserId,
        string draftId,
        int expectedVersion,
        EmailDraftInput input,
        CancellationToken cancellationToken = default)
    {
        var draft = _store.GetDraft(organizationId, draftId)
            ?? throw new EmailNotFoundException("The email draft was not found.");
        if (!string.Equals(draft.ProjectId, input.ProjectId, StringComparison.Ordinal))
        {
            throw new EmailValidationException("A draft cannot be moved to another project.");
        }

        EnsureHumanPermission(organizationId, actorUserId, draft.ProjectId, RbacPermissions.EmailWrite);
        _audit.RequireAvailable();
        var now = Now;
        var prepared = await PrepareDraftAsync(
                organizationId,
                input,
                requireDraftGrant: true,
                cancellationToken)
            .ConfigureAwait(false);
        var versionNumber = draft.CurrentVersion + 1;
        var updated = draft with
        {
            ConnectionId = input.ConnectionId,
            RunId = prepared.RunId,
            StepId = prepared.StepId,
            OperationId = prepared.OperationId,
            WorkItemId = prepared.WorkItemId,
            Status = EmailDraftStatuses.Draft,
            CurrentVersion = versionNumber,
            CurrentContentHash = prepared.ContentHash,
            UpdatedAt = now,
            ExpiresAt = now.AddDays(EmailWorkflowLimits.DraftLifetimeDays),
        };
        var version = new EmailDraftVersionRecord(
            organizationId,
            draftId,
            versionNumber,
            input.ConnectionId,
            prepared.SenderIdentity,
            prepared.RunId,
            prepared.StepId,
            prepared.OperationId,
            prepared.WorkItemId,
            prepared.Subject,
            prepared.BodyText,
            prepared.ToJson,
            prepared.CcJson,
            prepared.BccJson,
            prepared.AttachmentsJson,
            prepared.ContentHash,
            actorUserId,
            draft.CreatedByServiceIdentityId,
            now);
        var saved = _store.SaveDraftVersion(organizationId, draftId, expectedVersion, updated, version);
        _audit.Record(
            EmailAuditEvents.DraftChanged,
            "update",
            "email_draft",
            draftId,
            new Dictionary<string, object?>
            {
                ["draftId"] = draftId,
                ["projectId"] = draft.ProjectId,
                ["connectionId"] = input.ConnectionId,
                ["version"] = saved.Version,
                ["draftVersion"] = versionNumber,
                ["status"] = saved.Status,
            },
            actorUserId);
        return saved;
    }

    public void SubmitDraft(
        string organizationId,
        string actorUserId,
        string draftId,
        int expectedVersion)
    {
        var draft = _store.GetDraft(organizationId, draftId)
            ?? throw new EmailNotFoundException("The email draft was not found.");
        EnsureHumanPermission(organizationId, actorUserId, draft.ProjectId, RbacPermissions.EmailWrite);
        EnsureDraftGrant(organizationId, draft.ConnectionId, draft.ProjectId);
        _audit.RequireAvailable();
        if (draft.Status is not (EmailDraftStatuses.Draft or EmailDraftStatuses.Rejected))
        {
            throw new EmailStateException(
                "email.draft.not_submittable",
                "Only a draft or rejected draft can be submitted for approval.");
        }

        var now = Now;
        var updated = _store.UpdateDraftStatus(
            organizationId, draftId, expectedVersion, EmailDraftStatuses.PendingApproval, now);
        _audit.Record(
            EmailAuditEvents.DraftSubmitted,
            "submit",
            "email_draft",
            draftId,
            new Dictionary<string, object?>
            {
                ["draftId"] = draftId,
                ["projectId"] = draft.ProjectId,
                ["version"] = updated.Version,
                ["draftVersion"] = updated.CurrentVersion,
                ["status"] = updated.Status,
            },
            actorUserId);
    }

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

    private sealed record PreparedDraft(
        string SenderIdentity,
        string Subject,
        string BodyText,
        string ToJson,
        string CcJson,
        string BccJson,
        string AttachmentsJson,
        string ContentHash,
        string? RunId,
        string? StepId,
        string? OperationId,
        string? WorkItemId);

    private async Task<PreparedDraft> PrepareDraftAsync(
        string organizationId,
        EmailDraftInput input,
        bool requireDraftGrant,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(input.ProjectId)
            || !EmailValidation.IsSafeOptionalId(input.ProjectId))
        {
            throw new EmailValidationException("projectId is required.");
        }

        if (string.IsNullOrWhiteSpace(input.ConnectionId))
        {
            throw new EmailValidationException("connectionId is required.");
        }

        var connection = _store.GetConnection(organizationId, input.ConnectionId)
            ?? throw new EmailNotFoundException("The email connection was not found.");
        if (connection.Status != EmailConnectionStatuses.Active)
        {
            throw new EmailValidationException("The email connection is not active.");
        }

        if (requireDraftGrant)
        {
            EnsureDraftGrant(organizationId, connection.ConnectionId, input.ProjectId);
        }

        var toJson = EmailValidation.NormalizeAddressList(input.To, "to", EmailWorkflowLimits.MaxRecipients);
        var ccJson = EmailValidation.NormalizeAddressList(input.Cc, "cc", EmailWorkflowLimits.MaxRecipients);
        var bccJson = EmailValidation.NormalizeAddressList(input.Bcc, "bcc", EmailWorkflowLimits.MaxRecipients);
        var total = EmailValidation.ReadAddressList(toJson, "to").Count
            + EmailValidation.ReadAddressList(ccJson, "cc").Count
            + EmailValidation.ReadAddressList(bccJson, "bcc").Count;
        if (total is < 1 or > EmailWorkflowLimits.MaxRecipients)
        {
            throw new EmailValidationException(
                "A draft needs between 1 and 50 recipients in total.");
        }

        var subject = EmailValidation.ValidateSubject(input.Subject);
        var bodyText = EmailValidation.ValidateBodyText(input.BodyText);
        var attachments = input.Attachments ?? [];
        var attachmentsJson = EmailValidation.NormalizeAttachments(attachments, input.ProjectId);
        var parsedAttachments = EmailValidation.ReadAttachments(attachmentsJson);
        if (parsedAttachments.Count > 0 && _attachments is null)
        {
            throw new EmailValidationException(
                "Attachment metadata cannot be validated by this host.");
        }

        foreach (var attachment in parsedAttachments)
        {
            var content = await _attachments!
                .ResolveAsync(organizationId, input.ProjectId, attachment, cancellationToken)
                .ConfigureAwait(false);
            if (content is null
                || content.Bytes.Length != attachment.ByteLength
                || (attachment.Sha256 is not null
                    && !string.Equals(attachment.Sha256, content.Sha256, StringComparison.OrdinalIgnoreCase)))
            {
                throw new EmailValidationException(
                    "The attachment reference is not accessible in this project.");
            }
        }

        var runId = EmailValidation.ValidateOptionalContextId(input.RunId, "runId");
        var stepId = EmailValidation.ValidateOptionalContextId(input.StepId, "stepId");
        var operationId = EmailValidation.ValidateOptionalContextId(input.OperationId, "operationId");
        var workItemId = EmailValidation.ValidateOptionalContextId(input.WorkItemId, "workItemId");
        if (_links is not null
            && !await _links.ValidateAsync(
                    organizationId,
                    input.ProjectId,
                    runId,
                    stepId,
                    operationId,
                    workItemId,
                    cancellationToken)
                .ConfigureAwait(false))
        {
            throw new EmailValidationException(
                "A draft context link is not visible in this organization and project.");
        }

        var senderIdentity = SenderIdentityFor(connection);
        var contentHash = EmailValidation.ComputeDraftContentHash(
            connection.ConnectionId,
            senderIdentity,
            toJson,
            ccJson,
            bccJson,
            subject,
            bodyText,
            attachmentsJson,
            runId,
            stepId,
            operationId,
            workItemId);
        return new PreparedDraft(
            senderIdentity, subject, bodyText, toJson, ccJson, bccJson,
            attachmentsJson, contentHash, runId, stepId, operationId, workItemId);
    }

    private async Task<PreparedDraft> ValidateStoredDraftAsync(
        string organizationId,
        EmailDraftRecord draft,
        EmailDraftVersionRecord version,
        bool requireSendGrant,
        CancellationToken cancellationToken)
    {
        var connection = _store.GetConnection(organizationId, draft.ConnectionId)
            ?? throw new EmailStateException(
                "connection.unavailable", "The email connection is not available.");
        if (connection.Status != EmailConnectionStatuses.Active)
        {
            throw new EmailStateException(
                "connection.unavailable", "The email connection is not active.");
        }

        var grant = _store.GetGrant(organizationId, draft.ConnectionId, draft.ProjectId);
        if (grant is null
            || grant.Operations.Count == 0
            || (requireSendGrant && !grant.Operations.Contains(EmailGrantOperations.Send, StringComparer.Ordinal)))
        {
            throw new EmailStateException(
                EmailSendReasonCodes.GrantMissing,
                "The email connection lacks the required active project grant.");
        }

        var sender = SenderIdentityFor(connection);
        if (!string.Equals(sender, version.SenderIdentity, StringComparison.Ordinal))
        {
            throw new EmailStateException(
                "email.draft.sender_changed",
                "The connection sender changed after the draft version was created.");
        }

        var elements = EmailValidation.ReadAttachments(version.AttachmentsJson);
        foreach (var attachment in elements)
        {
            if (_attachments is null)
            {
                throw new EmailStateException(
                    "attachment.unavailable", "Attachment references cannot be validated.");
            }

            var content = await _attachments.ResolveAsync(
                    organizationId, draft.ProjectId, attachment, cancellationToken)
                .ConfigureAwait(false);
            if (content is null
                || content.Bytes.Length != attachment.ByteLength
                || (attachment.Sha256 is not null
                    && !string.Equals(attachment.Sha256, content.Sha256, StringComparison.OrdinalIgnoreCase)))
            {
                throw new EmailStateException(
                    "attachment.unavailable",
                    "An attachment reference is no longer accessible or within its recorded size.");
            }
        }

        if (_links is not null
            && !await _links.ValidateAsync(
                    organizationId,
                    draft.ProjectId,
                    version.RunId,
                    version.StepId,
                    version.OperationId,
                    version.WorkItemId,
                    cancellationToken)
                .ConfigureAwait(false))
        {
            throw new EmailStateException(
                "email.draft.context_invalid",
                "A draft context link is no longer visible in this project.");
        }

        var hash = EmailValidation.ComputeDraftContentHash(
            version.ConnectionId,
            sender,
            version.ToJson,
            version.CcJson,
            version.BccJson,
            version.Subject,
            version.BodyText,
            version.AttachmentsJson,
            version.RunId,
            version.StepId,
            version.OperationId,
            version.WorkItemId);
        return new PreparedDraft(
            sender,
            version.Subject,
            version.BodyText,
            version.ToJson,
            version.CcJson,
            version.BccJson,
            version.AttachmentsJson,
            hash,
            version.RunId,
            version.StepId,
            version.OperationId,
            version.WorkItemId);
    }

    private void EnsureActiveHuman(string organizationId, string userId)
    {
        if (string.IsNullOrWhiteSpace(userId) || !_authority.IsActiveHuman(organizationId, userId))
        {
            throw new EmailAuthorizationException(
                "email.human_required", "An active human user is required.");
        }
    }

    private void EnsureHumanPermission(
        string organizationId,
        string userId,
        string projectId,
        string permission)
    {
        EnsureActiveHuman(organizationId, userId);
        if (!_authority.HasProjectPermission(organizationId, projectId, userId, permission))
        {
            throw new EmailAuthorizationException(
                "email.permission_required",
                $"The actor needs {permission} on the project.");
        }
    }

    private void EnsureDraftGrant(string organizationId, string connectionId, string projectId)
    {
        var connection = _store.GetConnection(organizationId, connectionId)
            ?? throw new EmailStateException(
                "connection.unavailable", "The email connection is not available.");
        if (connection.Status != EmailConnectionStatuses.Active)
        {
            throw new EmailStateException(
                "connection.unavailable", "The email connection is not active.");
        }

        var grant = _store.GetGrant(organizationId, connectionId, projectId);
        if (grant is null
            || !grant.Operations.Contains(EmailGrantOperations.Draft, StringComparer.Ordinal))
        {
            throw new EmailAuthorizationException(
                EmailSendReasonCodes.GrantMissing,
                "The email connection lacks an active draft grant on the project.");
        }
    }

    private static string SenderIdentityFor(EmailConnectionRecord connection)
    {
        try
        {
            using var document = JsonDocument.Parse(connection.ConfigJson);
            if (document.RootElement.TryGetProperty("fromAddress", out var fromAddress)
                && fromAddress.GetString() is { Length: > 0 } address)
            {
                return address.Trim().ToLowerInvariant();
            }
        }
        catch (JsonException)
        {
            // Fall through to the safe account label.
        }

        return connection.AccountLabel ?? connection.ConnectionId;
    }

    private void AuditBestEffort(
        string eventType,
        EmailSendRecord send,
        EmailDraftRecord? draft,
        EmailConnectionRecord? connection,
        string reasonCode,
        string outcome)
    {
        try
        {
            _audit.Record(
                eventType,
                "send",
                "email_send",
                send.SendId,
                new Dictionary<string, object?>
                {
                    ["sendId"] = send.SendId,
                    ["draftId"] = send.DraftId,
                    ["projectId"] = draft?.ProjectId,
                    ["connectionId"] = connection?.ConnectionId ?? send.ConnectionId,
                    ["status"] = send.Status,
                    ["handoffPhase"] = send.HandoffPhase,
                    ["attemptCount"] = send.Attempts,
                    ["reasonCode"] = reasonCode,
                },
                actorUserId: send.ApproverUserId,
                outcome: outcome,
                bestEffort: true);
        }
        catch (Exception)
        {
            // Visible send state is already persisted; audit failure must not reverse it.
        }
    }
}

internal sealed record EmailSendOutcome(bool Processed, string ResultCode);

internal static class EmailConnectionRecordExtensions
{
    public static string Id(this EmailConnectionRecord record) => record.ConnectionId;
}
