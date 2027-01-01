using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CronusFlow.App.Audit;
using CronusFlow.App.Web.Workflows;
using CronusFlow.Conductor.Workflows;
using CronusFlow.Email;
using CronusFlow.Webhooks;

namespace CronusFlow.App.Web.Email;

internal sealed partial class EmailInboundService
{
    public async Task<EmailInboundReleaseOutcome> ReleaseQuarantineAsync(
        string organizationId,
        string actorUserId,
        string receiptId,
        string? reason,
        CancellationToken cancellationToken = default)
    {
        EnsureHuman(organizationId, actorUserId);
        var receipt = _store.GetInboundReceipt(organizationId, receiptId)
            ?? throw new EmailNotFoundException("The email inbound receipt was not found.");
        if (receipt.Status != EmailInboundReceiptStatuses.Quarantined)
        {
            throw new EmailStateException(
                "email.inbound.not_quarantined",
                "Only a quarantined receipt can be released.");
        }

        var binding = _store.GetInboundBinding(organizationId, receipt.BindingId)
            ?? throw new EmailNotFoundException("The email inbound binding was not found.");
        if (binding.Status != EmailInboundBindingStatuses.Active)
        {
            throw new EmailStateException(
                EmailInboundReasons.EndpointDisabled, "The inbound binding is disabled.");
        }

        var connection = _store.GetConnection(organizationId, receipt.ConnectionId)
            ?? throw new EmailNotFoundException("The email connection was not found.");
        if (connection.Status != EmailConnectionStatuses.Active)
        {
            throw new EmailStateException(
                EmailInboundReasons.ConnectionDisabled, "The email connection is not active.");
        }

        var grant = _store.GetGrant(organizationId, connection.ConnectionId, binding.ProjectId);
        if (grant is null
            || !grant.Operations.Contains(EmailGrantOperations.Inbound, StringComparer.Ordinal))
        {
            throw new EmailAuthorizationException(
                "email.grant_required", "The connection has no active inbound grant.");
        }

        var target = _targets.Validate(
            organizationId, binding.ProjectId, binding.WorkflowId,
            binding.WorkflowVersion, binding.ServiceIdentityId);
        if (!target.Valid || target.Package is null)
        {
            throw new EmailStateException(
                EmailInboundReasons.TriggerUnavailable,
                target.SafeError ?? "The inbound target is not available.");
        }

        if (!_providers.TryGetValue(connection.ProviderKind, out var provider))
        {
            throw new EmailStateException(
                "provider.unavailable", "The email provider is not available.");
        }

        var note = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();
        if (note is { Length: > 500 } || note?.Any(character =>
                char.IsControl(character) && character != '\t') == true)
        {
            throw new EmailValidationException("reason must be bounded printable text.");
        }

        if (receipt.SenderAuthResult != EmailInboundSenderAuthResults.Pass && note is null)
        {
            throw new EmailValidationException(
                "An explicit human override reason is required when sender authentication failed or was unavailable.");
        }

        _audit.RequireAvailable();
        var now = _time.GetUtcNow();
        string? secretJson;
        try
        {
            secretJson = await _vault.ResolveAsync(
                    organizationId, connection.ConnectionId, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (EmailVaultException)
        {
            secretJson = null;
        }

        if (string.IsNullOrWhiteSpace(secretJson))
        {
            throw new EmailVaultException("The credential vault is not available.");
        }

        var folder = ParseFolder(connection);
        var suppression = _store.GetSentSuppression(organizationId, connection.ConnectionId);
        var fetch = await provider.FetchAsync(
                new EmailProviderFetchRequest(
                    connection,
                    secretJson,
                    folder,
                    0,
                    0,
                    binding.MaxMessageBytes,
                    1,
                    TimeSpan.FromSeconds(EmailWorkflowLimits.SendTimeoutSeconds),
                    suppression.SentMarkers,
                    suppression.RfcMessageIds,
                    CursorJson: receipt.MailboxKey.Split(':', 2).LastOrDefault() ?? "{}",
                    CanonicalId: receipt.ProviderMessageId,
                    PersistSecretAsync: async updated =>
                    {
                        await _vault.SetAsync(
                                organizationId, connection.ConnectionId, updated, cancellationToken)
                            .ConfigureAwait(false);
                    }),
                _allowlist,
                cancellationToken)
            .ConfigureAwait(false);
        if (!fetch.Success)
        {
            throw new EmailStateException(
                fetch.ErrorCode ?? "provider.fetch_failed",
                fetch.SafeError ?? "The quarantined message could not be re-fetched.");
        }

        var message = fetch.Messages.FirstOrDefault(item =>
            string.Equals(item.CanonicalId, receipt.ProviderMessageId, StringComparison.Ordinal));
        if (message is null)
        {
            throw new EmailStateException(
                "email.fetch.rejected",
                "The quarantined message is no longer available or no longer meets the fetch bounds.");
        }

        if (!EmailInboundModelValidation.AllowlistMatches(
                binding.SenderAllowlistJson, message.SenderAddress))
        {
            throw new EmailValidationException(
                "The sender is no longer in the binding allowlist.");
        }

        var authResult = EffectiveSenderAuthResult(binding, connection.ProviderKind, message);
        if (authResult != EmailInboundSenderAuthResults.Pass && note is null)
        {
            throw new EmailValidationException(
                "An explicit human override reason is required when sender authentication failed or was unavailable.");
        }

        if (!TryMap(message, binding, target.Package, out var mappedJson, out var mappingFailure))
        {
            throw new EmailValidationException(mappingFailure ?? "The message mapping is invalid.");
        }

        var payloadHash = HashPayload(
            message.CanonicalId, message.RfcMessageId, message.SenderAddress,
            message.Subject, message.TextBody);
        var triggerId = EmailIds.NewTriggerId();
        var trigger = new EmailTriggerJobRecord(
            organizationId,
            triggerId,
            receipt.ReceiptId,
            binding.BindingId,
            binding.ProjectId,
            binding.WorkflowId,
            binding.WorkflowVersion,
            binding.ServiceIdentityId,
            EmailInboundIds.RequestKey(binding.BindingId, message.CanonicalId),
            mappedJson,
            EmailTriggerStatuses.Pending,
            0,
            EmailInboundLimits.MaxTriggerAttempts,
            null,
            null,
            now,
            null,
            null,
            null,
            now,
            now,
            null,
            now.AddDays(_retentionDays));
        var released = receipt with
        {
            PayloadHash = payloadHash,
            RfcMessageId = message.RfcMessageId,
            SenderAuthResult = authResult,
            SenderAuthEvidence = string.IsNullOrWhiteSpace(message.SenderAuthEvidence)
                ? receipt.SenderAuthEvidence
                : message.SenderAuthEvidence[..Math.Min(128, message.SenderAuthEvidence.Length)],
            ReviewNote = note,
            ReviewedByUserId = actorUserId,
            ReviewedAt = now,
            Status = EmailInboundReceiptStatuses.Accepted,
            TriggerId = triggerId,
        };
        var result = _store.RecordInboundRelease(organizationId, released, trigger, now);
        _audit.Record(
            EmailAuditEvents.InboundReceiptReleased,
            "release",
            "email_inbound_receipt",
            receiptId,
            new Dictionary<string, object?>
            {
                ["bindingId"] = binding.BindingId,
                ["receiptId"] = receiptId,
                ["triggerId"] = triggerId,
                ["projectId"] = binding.ProjectId,
                ["providerKind"] = connection.ProviderKind,
                ["reviewedByUserId"] = actorUserId,
                ["senderAuthResult"] = authResult,
                ["overrideApplied"] = authResult != EmailInboundSenderAuthResults.Pass,
                ["reasonCode"] = authResult == EmailInboundSenderAuthResults.Pass
                    ? null : EmailInboundReasons.AuthOverrideApplied,
            },
            actorUserId);
        return new EmailInboundReleaseOutcome(result.Receipt!, result.Trigger!);
    }

    public EmailInboundReceiptRecord RejectQuarantine(
        string organizationId,
        string actorUserId,
        string receiptId,
        string? note)
    {
        EnsureHuman(organizationId, actorUserId);
        var receipt = _store.GetInboundReceipt(organizationId, receiptId)
            ?? throw new EmailNotFoundException("The email inbound receipt was not found.");
        _audit.RequireAvailable();
        var now = _time.GetUtcNow();
        var result = _store.RejectInboundReceipt(organizationId, receiptId, actorUserId, note, now);
        _audit.Record(
            EmailAuditEvents.InboundReceiptRejected,
            "reject",
            "email_inbound_receipt",
            receiptId,
            new Dictionary<string, object?>
            {
                ["bindingId"] = receipt.BindingId,
                ["receiptId"] = receiptId,
                ["projectId"] = _store.GetInboundBinding(organizationId, receipt.BindingId)?.ProjectId,
                ["reviewedByUserId"] = actorUserId,
                ["reasonCode"] = EmailInboundReasons.HumanRejected,
                ["inboundStatus"] = result.Status,
            },
            actorUserId);
        return result;
    }

    public EmailTriggerJobRecord RetryFailedTrigger(
        string organizationId,
        string actorUserId,
        string triggerId)
    {
        EnsureHuman(organizationId, actorUserId);
        _audit.RequireAvailable();
        var now = _time.GetUtcNow();
        var trigger = _store.RetryFailedInboundTrigger(organizationId, triggerId, now);
        _audit.Record(
            EmailAuditEvents.TriggerRetried,
            "retry",
            "email_trigger",
            triggerId,
            new Dictionary<string, object?>
            {
                ["triggerId"] = triggerId,
                ["bindingId"] = trigger.BindingId,
                ["projectId"] = trigger.ProjectId,
                ["status"] = trigger.Status,
                ["attemptCount"] = trigger.Attempts,
            },
            actorUserId);
        return trigger;
    }

    private EmailInboundBindingRecord ValidateInput(
        string organizationId,
        EmailInboundBindingInput input,
        string? existingBindingId)
    {
        var connection = _store.GetConnection(organizationId, input.ConnectionId)
            ?? throw new EmailNotFoundException("The email connection was not found.");
        if (connection.Status != EmailConnectionStatuses.Active)
        {
            throw new EmailValidationException("The email connection is not active or not verified.");
        }

        var grant = _store.GetGrant(organizationId, input.ConnectionId, input.ProjectId);
        if (grant is null
            || !grant.Operations.Contains(EmailGrantOperations.Inbound, StringComparer.Ordinal))
        {
            throw new EmailValidationException(
                "The connection needs an active inbound project grant.");
        }

        var target = _targets.Validate(
            organizationId, input.ProjectId, input.WorkflowId,
            input.WorkflowVersion, input.ServiceIdentityId);
        if (!target.Valid || target.Package is null)
        {
            throw new EmailValidationException(
                target.SafeError ?? "The inbox project, workflow or service identity is not available.");
        }

        string normalizedMapping;
        try
        {
            normalizedMapping = WebhookInputMapping.ValidateAndNormalize(
                input.MappingJson, target.Inputs);
        }
        catch (WebhookValidationException exception)
        {
            throw new EmailValidationException(exception.Message);
        }

        if (!EmailInboundModelValidation.TryValidateAllowlist(
                JsonSerializer.Serialize(input.SenderAllowlist), out var allowlistJson))
        {
            throw new EmailValidationException(
                "senderAllowlist must contain 1 to 50 unique addresses or domains.");
        }

        var status = (input.Status ?? string.Empty).Trim().ToLowerInvariant();
        if (!EmailInboundBindingStatuses.IsValid(status))
        {
            throw new EmailValidationException("status must be active or disabled.");
        }

        if (status == EmailInboundBindingStatuses.Active
            && _store.ListInboundBindings(organizationId, includeDisabled: false)
                .Any(binding => binding.ConnectionId == input.ConnectionId
                    && !string.Equals(binding.BindingId, existingBindingId, StringComparison.Ordinal)))
        {
            throw new EmailConflictException(
                "Only one active inbound binding is allowed per mailbox connection.");
        }

        var now = _time.GetUtcNow();
        return new EmailInboundBindingRecord(
            organizationId,
            existingBindingId ?? string.Empty,
            input.ConnectionId,
            EmailValidation.NormalizeName(input.Name),
            input.ProjectId,
            input.WorkflowId,
            input.WorkflowVersion,
            input.ServiceIdentityId,
            normalizedMapping,
            allowlistJson,
            input.SenderAuthPolicy,
            input.MaxMessageBytes,
            input.MaxMessagesPerPoll,
            input.ProcessingIntervalSeconds,
            status,
            1,
            now,
            now);
    }
}
