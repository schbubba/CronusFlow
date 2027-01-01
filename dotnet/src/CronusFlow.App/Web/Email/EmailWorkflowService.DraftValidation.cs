using System.Text.Json;
using CronusFlow.App.Audit;
using CronusFlow.App.Security;
using CronusFlow.Email;

namespace CronusFlow.App.Web.Email;

internal sealed partial class EmailWorkflowService
{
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
