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

internal sealed partial class EmailInboundService
{
    private readonly IEmailStore _store;
    private readonly IEmailSecretVault _vault;
    private readonly IReadOnlyDictionary<string, IEmailProvider> _providers;
    private readonly IEmailPrincipalAuthority _principals;
    private readonly IEmailInboundTargetValidator _targets;
    private readonly EmailWorkflowAudit _audit;
    private readonly TimeProvider _time;
    private readonly int _retentionDays;
    private readonly LocalEmailHostAllowlist _allowlist;

    public EmailInboundService(
        IEmailStore store,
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

    public IEmailStore Store => _store;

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
