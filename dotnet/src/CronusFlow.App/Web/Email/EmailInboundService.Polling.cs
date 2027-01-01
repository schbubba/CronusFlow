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
    public async Task<EmailInboundPollOutcome> PollBindingAsync(
        string organizationId,
        string bindingId,
        CancellationToken cancellationToken = default)
    {
        var now = _time.GetUtcNow();
        var binding = _store.GetInboundBinding(organizationId, bindingId);
        if (binding is null || binding.Status != EmailInboundBindingStatuses.Active)
        {
            return new EmailInboundPollOutcome(false, EmailInboundReasons.EndpointDisabled,
                "The inbound binding is disabled or missing.", 0, 0, 0, 0, 0);
        }

        if (!_audit.Enabled)
        {
            return new EmailInboundPollOutcome(false, "audit.unavailable",
                "Audit is not available; inbound polling was skipped.", 0, 0, 0, 0, 0);
        }

        var connection = _store.GetConnection(organizationId, binding.ConnectionId);
        if (connection is null || connection.Status != EmailConnectionStatuses.Active)
        {
            return new EmailInboundPollOutcome(false, EmailInboundReasons.ConnectionDisabled,
                "The email connection is not active.", 0, 0, 0, 0, 0);
        }

        var grant = _store.GetGrant(organizationId, binding.ConnectionId, binding.ProjectId);
        if (grant is null
            || !grant.Operations.Contains(EmailGrantOperations.Inbound, StringComparer.Ordinal))
        {
            return new EmailInboundPollOutcome(false, EmailInboundReasons.TriggerUnavailable,
                "The connection has no active inbound grant on the project.", 0, 0, 0, 0, 0);
        }

        if (!_providers.TryGetValue(connection.ProviderKind, out var provider))
        {
            return new EmailInboundPollOutcome(false, "provider.unavailable",
                "The email provider is not available.", 0, 0, 0, 0, 0);
        }

        var target = _targets.Validate(
            organizationId, binding.ProjectId, binding.WorkflowId,
            binding.WorkflowVersion, binding.ServiceIdentityId);
        if (!target.Valid || target.Package is null)
        {
            return new EmailInboundPollOutcome(false,
                target.ReasonCode ?? EmailInboundReasons.TriggerUnavailable,
                target.SafeError ?? "The inbound target is not available.", 0, 0, 0, 0, 0);
        }

        var folder = ParseFolder(connection);
        var mailboxKey = $"{connection.ProviderKind}:{folder}";
        var cursor = _store.GetInboundCursor(organizationId, binding.BindingId);
        var providerCursor = cursor?.ProviderCursorJson ?? "{}";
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
            _store.SaveInboundCursorError(
                organizationId, binding.BindingId, connection.ConnectionId, mailboxKey,
                providerCursor, cursor?.UidValidity ?? 0, cursor?.LastUid ?? 0,
                EmailSendReasonCodes.VaultUnavailable, now);
            return new EmailInboundPollOutcome(false, EmailSendReasonCodes.VaultUnavailable,
                "The email credential vault is not available.", 0, 0, 0, 0, 0);
        }

        var suppression = _store.GetSentSuppression(organizationId, connection.ConnectionId);
        var fetch = await provider.FetchAsync(
                new EmailProviderFetchRequest(
                    connection,
                    secretJson,
                    folder,
                    cursor?.UidValidity ?? 0,
                    cursor?.LastUid ?? 0,
                    binding.MaxMessageBytes,
                    binding.MaxMessagesPerPoll,
                    TimeSpan.FromSeconds(EmailWorkflowLimits.SendTimeoutSeconds),
                    suppression.SentMarkers,
                    suppression.RfcMessageIds,
                    CursorJson: providerCursor,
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
            _store.SaveInboundCursorError(
                organizationId, binding.BindingId, connection.ConnectionId, mailboxKey,
                providerCursor, cursor?.UidValidity ?? 0, cursor?.LastUid ?? 0,
                fetch.ErrorCode ?? "provider.fetch_failed", _time.GetUtcNow());
            return new EmailInboundPollOutcome(false, fetch.ErrorCode, fetch.SafeError,
                0, 0, 0, 0, 0);
        }

        var receipts = new List<EmailInboundReceiptRecord>();
        var triggers = new List<EmailTriggerJobRecord>();
        var knownIdentities = new Dictionary<string, string?>(StringComparer.Ordinal);
        var accepted = 0;
        var duplicates = 0;
        var rejected = 0;
        var quarantined = 0;
        var recentTriggers = _store.CountRecentInboundTriggers(
            organizationId, binding.BindingId, now.AddSeconds(-60));

        EmailInboundReceiptRecord MakeReceipt(
            string providerMessageId,
            string? rfcMessageId,
            string payloadHash,
            string authResult,
            string authEvidence,
            string status,
            string? reasonCode,
            string? triggerId = null) =>
            new(
                organizationId,
                EmailIds.NewReceiptId(),
                connection.ConnectionId,
                binding.BindingId,
                mailboxKey,
                providerMessageId,
                rfcMessageId,
                payloadHash,
                EmailInboundSenderAuthResults.IsValid(authResult)
                    ? authResult : EmailInboundSenderAuthResults.Unavailable,
                string.IsNullOrWhiteSpace(authEvidence) ? "unknown" : authEvidence[..Math.Min(128, authEvidence.Length)],
                status,
                reasonCode,
                triggerId,
                null,
                null,
                null,
                now,
                now.AddDays(_retentionDays));

        foreach (var message in fetch.Messages)
        {
            var payloadHash = HashPayload(
                message.CanonicalId, message.RfcMessageId, message.SenderAddress,
                message.Subject, message.TextBody);
            var existingIdentity = _store.FindLatestInboundReceiptByIdentity(
                organizationId, connection.ConnectionId, mailboxKey, message.CanonicalId);
            if (existingIdentity is not null)
            {
                if (string.Equals(existingIdentity.PayloadHash, payloadHash, StringComparison.Ordinal))
                {
                    duplicates++;
                    receipts.Add(MakeReceipt(
                        message.CanonicalId, message.RfcMessageId, payloadHash,
                        message.SenderAuthResult, message.SenderAuthEvidence,
                        EmailInboundReceiptStatuses.Duplicate, "duplicate.identity"));
                }
                else
                {
                    rejected++;
                    receipts.Add(MakeReceipt(
                        message.CanonicalId, message.RfcMessageId, payloadHash,
                        message.SenderAuthResult, message.SenderAuthEvidence,
                        EmailInboundReceiptStatuses.Rejected, EmailInboundReasons.EventConflict));
                }

                continue;
            }

            if (knownIdentities.TryGetValue(message.CanonicalId, out var existingHash))
            {
                if (string.Equals(existingHash, payloadHash, StringComparison.Ordinal))
                {
                    duplicates++;
                    receipts.Add(MakeReceipt(
                        message.CanonicalId, message.RfcMessageId, payloadHash,
                        message.SenderAuthResult, message.SenderAuthEvidence,
                        EmailInboundReceiptStatuses.Duplicate, "duplicate.identity"));
                }
                else
                {
                    rejected++;
                    receipts.Add(MakeReceipt(
                        message.CanonicalId, message.RfcMessageId, payloadHash,
                        message.SenderAuthResult, message.SenderAuthEvidence,
                        EmailInboundReceiptStatuses.Rejected, EmailInboundReasons.EventConflict));
                }

                continue;
            }

            knownIdentities[message.CanonicalId] = payloadHash;
            if (message.RfcMessageId is not null)
            {
                var existingRfc = _store.FindLatestInboundReceiptByRfc(
                    organizationId, connection.ConnectionId, message.RfcMessageId, payloadHash);
                if (existingRfc is not null)
                {
                    if (!string.Equals(existingRfc.PayloadHash, payloadHash, StringComparison.Ordinal))
                    {
                        rejected++;
                        receipts.Add(MakeReceipt(
                            message.CanonicalId, message.RfcMessageId, payloadHash,
                            message.SenderAuthResult, message.SenderAuthEvidence,
                            EmailInboundReceiptStatuses.Rejected, EmailInboundReasons.EventConflict));
                    }
                    else
                    {
                        duplicates++;
                        receipts.Add(MakeReceipt(
                            message.CanonicalId, message.RfcMessageId, payloadHash,
                            message.SenderAuthResult, message.SenderAuthEvidence,
                            EmailInboundReceiptStatuses.Duplicate, "duplicate.rfc_message_id"));
                    }

                    continue;
                }
            }

            var loopSuppressed = message.HasCronusFlowSentMarker
                || (message.RfcMessageId is not null
                    && suppression.RfcMessageIds.Contains(message.RfcMessageId))
                || (message.ProviderMessageId is not null
                    && suppression.ProviderMessageIds.Contains(message.ProviderMessageId))
                || (message.ProviderThreadId is not null
                    && suppression.ProviderThreadIds.Contains(message.ProviderThreadId));
            if (loopSuppressed)
            {
                rejected++;
                receipts.Add(MakeReceipt(
                    message.CanonicalId, message.RfcMessageId, payloadHash,
                    message.SenderAuthResult, message.SenderAuthEvidence,
                    EmailInboundReceiptStatuses.Rejected, EmailInboundReasons.LoopSelfSent));
                continue;
            }

            if (!EmailInboundModelValidation.AllowlistMatches(
                    binding.SenderAllowlistJson, message.SenderAddress))
            {
                rejected++;
                receipts.Add(MakeReceipt(
                    message.CanonicalId, message.RfcMessageId, payloadHash,
                    message.SenderAuthResult, message.SenderAuthEvidence,
                    EmailInboundReceiptStatuses.Rejected, EmailInboundReasons.SenderNotAllowed));
                continue;
            }

            var authResult = EffectiveSenderAuthResult(binding, connection.ProviderKind, message);
            if (authResult != EmailInboundSenderAuthResults.Pass)
            {
                quarantined++;
                receipts.Add(MakeReceipt(
                    message.CanonicalId, message.RfcMessageId, payloadHash,
                    authResult, message.SenderAuthEvidence,
                    EmailInboundReceiptStatuses.Quarantined,
                    authResult == EmailInboundSenderAuthResults.Fail
                        ? EmailInboundReasons.SenderAuthFailed
                        : EmailInboundReasons.SenderAuthUnavailable));
                continue;
            }

            if (recentTriggers >= EmailInboundLimits.MaxTriggersPerMinute)
            {
                rejected++;
                receipts.Add(MakeReceipt(
                    message.CanonicalId, message.RfcMessageId, payloadHash,
                    authResult, message.SenderAuthEvidence,
                    EmailInboundReceiptStatuses.Rejected, "rate.limited"));
                continue;
            }

            string mappedJson;
            string? mappingFailure;
            if (!TryMap(message, binding, target.Package, out mappedJson, out mappingFailure))
            {
                rejected++;
                receipts.Add(MakeReceipt(
                    message.CanonicalId, message.RfcMessageId, payloadHash,
                    authResult, message.SenderAuthEvidence,
                    EmailInboundReceiptStatuses.Rejected, mappingFailure));
                continue;
            }

            var triggerId = EmailIds.NewTriggerId();
            var trigger = new EmailTriggerJobRecord(
                organizationId,
                triggerId,
                string.Empty,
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
            var receipt = MakeReceipt(
                message.CanonicalId, message.RfcMessageId, payloadHash,
                authResult, message.SenderAuthEvidence,
                EmailInboundReceiptStatuses.Accepted, null, triggerId) with
            {
                TriggerId = triggerId,
            };
            triggers.Add(trigger with { ReceiptId = receipt.ReceiptId });
            receipts.Add(receipt);
            accepted++;
            recentTriggers++;
        }

        foreach (var rejectedFetch in fetch.Rejected)
        {
            var hash = HashPayload(rejectedFetch.CanonicalId, null, string.Empty,
                rejectedFetch.ReasonCode, string.Empty);
            var existing = _store.FindLatestInboundReceiptByIdentity(
                organizationId, connection.ConnectionId, mailboxKey, rejectedFetch.CanonicalId);
            if (existing is not null)
            {
                if (!string.Equals(existing.PayloadHash, hash, StringComparison.Ordinal))
                {
                    rejected++;
                    receipts.Add(MakeReceipt(
                        rejectedFetch.CanonicalId, null, hash,
                        EmailInboundSenderAuthResults.Unavailable, "provider.fetch_rejected",
                        EmailInboundReceiptStatuses.Rejected, EmailInboundReasons.EventConflict));
                }
                else
                {
                    duplicates++;
                    receipts.Add(MakeReceipt(
                        rejectedFetch.CanonicalId, null, hash,
                        EmailInboundSenderAuthResults.Unavailable, "provider.fetch_rejected",
                        EmailInboundReceiptStatuses.Duplicate, "duplicate.identity"));
                }

                continue;
            }

            knownIdentities[rejectedFetch.CanonicalId] = hash;
            rejected++;
            receipts.Add(MakeReceipt(
                rejectedFetch.CanonicalId, null, hash,
                EmailInboundSenderAuthResults.Unavailable, "provider.fetch_rejected",
                EmailInboundReceiptStatuses.Rejected, rejectedFetch.ReasonCode));
        }

        var newUidValidity = fetch.UidValidity;
        var previousValidity = cursor?.UidValidity ?? 0;
        var maxUid = fetch.Messages.Select(message => message.Uid)
            .Concat(fetch.Rejected.Select(item => item.Uid))
            .DefaultIfEmpty(0)
            .Max();
        var lastUid = newUidValidity == previousValidity
            ? Math.Max(cursor?.LastUid ?? 0, maxUid)
            : maxUid;
        var nextCursor = string.IsNullOrWhiteSpace(fetch.NextCursorJson)
            ? providerCursor
            : fetch.NextCursorJson!;
        var pollNow = _time.GetUtcNow();
        _ = _store.CommitInboundPoll(
            organizationId,
            binding,
            mailboxKey,
            nextCursor,
            newUidValidity,
            lastUid,
            receipts,
            triggers,
            pollNow);

        foreach (var receipt in receipts)
        {
            var eventType = receipt.Status switch
            {
                EmailInboundReceiptStatuses.Accepted => EmailAuditEvents.InboundReceiptAccepted,
                EmailInboundReceiptStatuses.Duplicate => EmailAuditEvents.InboundReceiptDuplicate,
                EmailInboundReceiptStatuses.Quarantined => EmailAuditEvents.InboundReceiptQuarantined,
                _ => EmailAuditEvents.InboundReceiptRejected,
            };
            _audit.Record(
                eventType,
                "ingest",
                "email_inbound_receipt",
                receipt.ReceiptId,
                new Dictionary<string, object?>
                {
                    ["bindingId"] = binding.BindingId,
                    ["receiptId"] = receipt.ReceiptId,
                    ["triggerId"] = receipt.TriggerId,
                    ["projectId"] = binding.ProjectId,
                    ["providerKind"] = connection.ProviderKind,
                    ["inboundStatus"] = receipt.Status,
                    ["reasonCode"] = receipt.ReasonCode,
                    ["senderAuthResult"] = receipt.SenderAuthResult,
                },
                actorType: "system");
        }

        return new EmailInboundPollOutcome(
            true, null, null, accepted, duplicates, rejected, quarantined, triggers.Count);
    }
}
