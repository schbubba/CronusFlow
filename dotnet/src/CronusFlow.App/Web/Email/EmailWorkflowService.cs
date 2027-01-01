using System.Text.Json;
using CronusFlow.App.Audit;
using CronusFlow.App.Security;
using CronusFlow.Email;

namespace CronusFlow.App.Web.Email;

internal sealed partial class EmailWorkflowService
{
    private readonly IEmailStore _store;
    private readonly IEmailSecretVault _vault;
    private readonly IReadOnlyDictionary<string, IEmailProvider> _providers;
    private readonly LocalEmailHostAllowlist _allowlist;
    private readonly IEmailPrincipalAuthority _authority;
    private readonly EmailWorkflowAudit _audit;
    private readonly IEmailAttachmentContentSource? _attachments;
    private readonly IEmailLinkValidator? _links;
    private readonly TimeProvider _time;

    public EmailWorkflowService(
        IEmailStore store,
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

    public IEmailStore Store => _store;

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
}
