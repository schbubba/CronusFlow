using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using StoryForge.App.Audit;
using StoryForge.App.Web.Workflows;
using StoryForge.Conductor.Workflows;
using StoryForge.Email;
using StoryForge.Webhooks;

namespace StoryForge.App.Web.Email;

internal sealed record EmailInboundBindingInput(
    string ConnectionId,
    string Name,
    string ProjectId,
    string WorkflowId,
    string WorkflowVersion,
    string ServiceIdentityId,
    string MappingJson,
    IReadOnlyList<string> SenderAllowlist,
    string SenderAuthPolicy,
    int MaxMessageBytes,
    int MaxMessagesPerPoll,
    int ProcessingIntervalSeconds,
    string Status = EmailInboundBindingStatuses.Active);

internal sealed record EmailInboundPollOutcome(
    bool Success,
    string? ErrorCode,
    string? SafeError,
    int Accepted,
    int Duplicates,
    int Rejected,
    int Quarantined,
    int TriggersCreated);

internal sealed record EmailInboundReleaseOutcome(
    EmailInboundReceiptRecord Receipt,
    EmailTriggerJobRecord Trigger);

internal sealed class EmailInboundService
{
    private readonly EmailStore _store;
    private readonly IEmailSecretVault _vault;
    private readonly IReadOnlyDictionary<string, IEmailProvider> _providers;
    private readonly IEmailPrincipalAuthority _principals;
    private readonly IEmailInboundTargetValidator _targets;
    private readonly EmailWorkflowAudit _audit;
    private readonly TimeProvider _time;
    private readonly int _retentionDays;
    private readonly LocalEmailHostAllowlist _allowlist;

    public EmailInboundService(
        EmailStore store,
        IEmailSecretVault vault,
        IEnumerable<IEmailProvider> providers,
        IEmailPrincipalAuthority principals,
        IEmailInboundTargetValidator targets,
        AuditTrail? audit = null,
        EmailWorkflowAudit? auditSink = null,
        TimeProvider? time = null,
        int retentionDays = EmailInboundLimits.ReceiptRetentionDays,
        LocalEmailHostAllowlist? allowlist = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentNullException.ThrowIfNull(providers);
        ArgumentNullException.ThrowIfNull(principals);
        ArgumentNullException.ThrowIfNull(targets);
        _store = store;
        _vault = vault;
        _providers = providers.ToDictionary(provider => provider.ProviderKind, StringComparer.Ordinal);
        _principals = principals;
        _targets = targets;
        _audit = auditSink ?? new EmailWorkflowAudit(audit);
        _time = time ?? TimeProvider.System;
        _retentionDays = Math.Clamp(retentionDays, 1, 365);
        _allowlist = allowlist ?? new LocalEmailHostAllowlist([]);
    }

    public EmailStore Store => _store;

    public EmailWorkflowAudit Audit => _audit;

    public EmailInboundBindingRecord CreateBinding(
        string organizationId,
        string actorUserId,
        EmailInboundBindingInput input,
        CancellationToken cancellationToken = default)
    {
        EnsureHuman(organizationId, actorUserId);
        var binding = ValidateInput(organizationId, input, existingBindingId: null);
        var now = _time.GetUtcNow();
        var record = new EmailInboundBindingRecord(
            organizationId,
            EmailIds.NewBindingId(),
            binding.ConnectionId,
            binding.Name,
            binding.ProjectId,
            binding.WorkflowId,
            binding.WorkflowVersion,
            binding.ServiceIdentityId,
            binding.MappingJson,
            binding.SenderAllowlistJson,
            binding.SenderAuthPolicy,
            binding.MaxMessageBytes,
            binding.MaxMessagesPerPoll,
            binding.ProcessingIntervalSeconds,
            binding.Status,
            1,
            now,
            now);
        _audit.RequireAvailable();
        var created = _store.CreateInboundBinding(record);
        _audit.Record(
            EmailAuditEvents.InboundBindingChanged,
            "create",
            "email_inbound_binding",
            created.BindingId,
            new Dictionary<string, object?>
            {
                ["bindingId"] = created.BindingId,
                ["connectionId"] = created.ConnectionId,
                ["projectId"] = created.ProjectId,
                ["status"] = created.Status,
                ["version"] = created.Version,
            },
            actorUserId);
        return created;
    }

    public EmailInboundBindingRecord UpdateBinding(
        string organizationId,
        string actorUserId,
        string bindingId,
        int expectedVersion,
        EmailInboundBindingInput input,
        CancellationToken cancellationToken = default)
    {
        EnsureHuman(organizationId, actorUserId);
        var current = _store.GetInboundBinding(organizationId, bindingId)
            ?? throw new EmailNotFoundException("The email inbound binding was not found.");
        var validated = ValidateInput(organizationId, input, bindingId);
        var now = _time.GetUtcNow();
        _audit.RequireAvailable();
        var updated = _store.UpdateInboundBinding(
            organizationId,
            bindingId,
            expectedVersion,
            current with
            {
                Name = validated.Name,
                ProjectId = validated.ProjectId,
                WorkflowId = validated.WorkflowId,
                WorkflowVersion = validated.WorkflowVersion,
                ServiceIdentityId = validated.ServiceIdentityId,
                MappingJson = validated.MappingJson,
                SenderAllowlistJson = validated.SenderAllowlistJson,
                SenderAuthPolicy = validated.SenderAuthPolicy,
                MaxMessageBytes = validated.MaxMessageBytes,
                MaxMessagesPerPoll = validated.MaxMessagesPerPoll,
                ProcessingIntervalSeconds = validated.ProcessingIntervalSeconds,
                Status = validated.Status,
            },
            now);
        if (updated.Status == EmailInboundBindingStatuses.Disabled)
        {
            _store.FailPendingInboundTriggersForBinding(
                organizationId, bindingId, EmailInboundReasons.EndpointDisabled,
                "The inbound binding was disabled.", now);
        }

        _audit.Record(
            EmailAuditEvents.InboundBindingChanged,
            "update",
            "email_inbound_binding",
            bindingId,
            new Dictionary<string, object?>
            {
                ["bindingId"] = bindingId,
                ["connectionId"] = updated.ConnectionId,
                ["projectId"] = updated.ProjectId,
                ["status"] = updated.Status,
                ["version"] = updated.Version,
            },
            actorUserId);
        return updated;
    }

    public EmailInboundBindingRecord DisableBinding(
        string organizationId,
        string actorUserId,
        string bindingId,
        int expectedVersion)
    {
        EnsureHuman(organizationId, actorUserId);
        var current = _store.GetInboundBinding(organizationId, bindingId)
            ?? throw new EmailNotFoundException("The email inbound binding was not found.");
        var now = _time.GetUtcNow();
        _audit.RequireAvailable();
        var updated = _store.DisableInboundBinding(organizationId, bindingId, expectedVersion, now);
        _store.FailPendingInboundTriggersForBinding(
            organizationId, bindingId, EmailInboundReasons.EndpointDisabled,
            "The inbound binding was disabled.", now);
        _audit.Record(
            EmailAuditEvents.InboundBindingChanged,
            "disable",
            "email_inbound_binding",
            bindingId,
            new Dictionary<string, object?>
            {
                ["bindingId"] = bindingId,
                ["connectionId"] = updated.ConnectionId,
                ["projectId"] = updated.ProjectId,
                ["status"] = updated.Status,
                ["version"] = updated.Version,
            },
            actorUserId);
        return updated;
    }

    public async Task<EmailInboundPollOutcome> PollDueBindingsAsync(
        CancellationToken cancellationToken = default)
    {
        var totals = new EmailInboundPollOutcome(true, null, null, 0, 0, 0, 0, 0);
        foreach (var binding in _store.ListActiveInboundBindings())
        {
            cancellationToken.ThrowIfCancellationRequested();
            var cursor = _store.GetInboundCursor(binding.OrganizationId, binding.BindingId);
            var now = _time.GetUtcNow();
            if (cursor?.LastPollAt is { } lastPoll
                && now - lastPoll < TimeSpan.FromSeconds(binding.ProcessingIntervalSeconds))
            {
                continue;
            }

            var outcome = await PollBindingAsync(
                    binding.OrganizationId, binding.BindingId, cancellationToken)
                .ConfigureAwait(false);
            totals = totals with
            {
                Success = totals.Success && outcome.Success,
                Accepted = totals.Accepted + outcome.Accepted,
                Duplicates = totals.Duplicates + outcome.Duplicates,
                Rejected = totals.Rejected + outcome.Rejected,
                Quarantined = totals.Quarantined + outcome.Quarantined,
                TriggersCreated = totals.TriggersCreated + outcome.TriggersCreated,
            };
        }

        return totals;
    }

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

            var loopSuppressed = message.HasStoryForgeSentMarker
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

    private static string EffectiveSenderAuthResult(
        EmailInboundBindingRecord binding,
        string providerKind,
        EmailFetchedMessage message)
    {
        var raw = EmailInboundSenderAuthResults.IsValid(message.SenderAuthResult)
            ? message.SenderAuthResult
            : EmailInboundSenderAuthResults.Unavailable;
        if (raw != EmailInboundSenderAuthResults.Pass)
        {
            return raw;
        }

        var policy = (binding.SenderAuthPolicy ?? string.Empty).Trim().ToLowerInvariant();
        if (policy == "provider_authenticated"
            && string.Equals(
                providerKind, EmailProviderKinds.LocalSmtpImap, StringComparison.Ordinal))
        {
            // A local IMAP mailbox authenticates the mailbox credential, not the
            // message sender; it cannot satisfy the provider-authenticated policy.
            return EmailInboundSenderAuthResults.Unavailable;
        }

        if (policy is "trusted_relay" or "spf_dkim_dmarc")
        {
            var evidence = (message.SenderAuthEvidence ?? string.Empty).ToLowerInvariant();
            var dmarcPass = evidence.Contains("dmarc=pass", StringComparison.Ordinal);
            var spfAndDkimPass = evidence.Contains("spf=pass", StringComparison.Ordinal)
                && evidence.Contains("dkim=pass", StringComparison.Ordinal);
            if (!dmarcPass && !spfAndDkimPass)
            {
                return EmailInboundSenderAuthResults.Unavailable;
            }
        }

        return raw;
    }

    private static bool TryMap(
        EmailFetchedMessage message,
        EmailInboundBindingRecord binding,
        WorkflowPackage package,
        out string mappedJson,
        out string? errorCode)
    {
        mappedJson = string.Empty;
        errorCode = null;
        try
        {
            var envelope = JsonSerializer.Serialize(new
            {
                from = new { address = message.SenderAddress, name = string.Empty },
                to = Array.Empty<object>(),
                cc = Array.Empty<object>(),
                subject = message.Subject,
                text = message.TextBody,
                htmlText = string.Empty,
                messageId = message.RfcMessageId,
                inReplyTo = (string?)null,
                references = Array.Empty<string>(),
                receivedAt = DateTimeOffset.UtcNow,
                senderAuth = new
                {
                    result = message.SenderAuthResult,
                    evidence = message.SenderAuthEvidence,
                },
                attachmentCount = 0,
                totalAttachmentBytes = 0,
            });
            using var envelopeDocument = JsonDocument.Parse(envelope);
            mappedJson = WebhookInputMapping.Apply(
                binding.MappingJson, envelopeDocument.RootElement, package.Inputs
                    .Select(input => new WebhookWorkflowInput(input.Name, input.Required))
                    .ToArray());
            using var mappedDocument = JsonDocument.Parse(mappedJson);
            var mappedRoot = mappedDocument.RootElement;
            var modelsByPath = package.Models.ToDictionary(
                model => model.SourcePath, StringComparer.Ordinal);
            foreach (var input in package.Inputs)
            {
                if (!mappedRoot.TryGetProperty(input.Name, out var valueElement))
                {
                    if (input.Required)
                    {
                        errorCode = EmailInboundReasons.InputInvalid;
                        return false;
                    }

                    continue;
                }

                if (!modelsByPath.TryGetValue(input.ModelPath, out var model))
                {
                    errorCode = EmailInboundReasons.InputInvalid;
                    return false;
                }

                var node = JsonNode.Parse(valueElement.GetRawText());
                var errors = WorkflowValueValidator.Validate(model, node, modelsByPath);
                if (errors.Count > 0)
                {
                    errorCode = EmailInboundReasons.InputInvalid;
                    return false;
                }
            }

            return true;
        }
        catch (Exception exception) when (exception is WebhookValidationException
            or JsonException or ArgumentException or InvalidOperationException)
        {
            errorCode = EmailInboundReasons.MappingFailed;
            return false;
        }
    }

    private static string HashPayload(
        string canonicalId,
        string? rfcMessageId,
        string sender,
        string subject,
        string body)
    {
        var payload = $"{canonicalId}\n{rfcMessageId ?? string.Empty}\n{sender}\n{subject}\n{body}";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload)))
            .ToLowerInvariant();
    }

    private static string ParseFolder(EmailConnectionRecord connection)
    {
        try
        {
            using var document = JsonDocument.Parse(connection.ConfigJson);
            if (document.RootElement.TryGetProperty("folder", out var folder)
                && folder.ValueKind == JsonValueKind.String
                && !string.IsNullOrWhiteSpace(folder.GetString()))
            {
                var value = folder.GetString()!.Trim();
                if (value.Length <= 200 && !value.Any(char.IsControl))
                {
                    return value;
                }
            }
        }
        catch (JsonException)
        {
        }

        return "INBOX";
    }

    private void EnsureHuman(string organizationId, string actorUserId)
    {
        if (!_principals.IsActiveHuman(organizationId, actorUserId))
        {
            throw new EmailAuthorizationException(
                "email.permission_required", "An active human user is required.");
        }
    }
}

internal sealed class EmailInboundWorker
{
    private readonly EmailInboundService _service;

    public EmailInboundWorker(EmailInboundService service) => _service = service;

    public Task<EmailInboundPollOutcome> PollOnceAsync(CancellationToken cancellationToken = default) =>
        _service.PollDueBindingsAsync(cancellationToken);
}
