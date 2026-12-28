using System.Text.Json;

namespace StoryForge.Email;

public sealed partial class EmailStore
{
    private static EmailInboundBindingRecord ValidateBinding(EmailInboundBindingRecord binding)
    {
        var organizationId = RequireOrganization(binding.OrganizationId);
        var bindingId = RequireId(binding.BindingId, "bindingId");
        var connectionId = RequireId(binding.ConnectionId, "connectionId");
        var projectId = RequireId(binding.ProjectId, "projectId");
        var workflowId = RequireId(binding.WorkflowId, "workflowId");
        var serviceIdentityId = RequireId(binding.ServiceIdentityId, "serviceIdentityId");
        var name = EmailValidation.NormalizeName(binding.Name);
        var workflowVersion = (binding.WorkflowVersion ?? string.Empty).Trim();
        if (workflowVersion.Length is < 1 or > 64
            || workflowVersion.Any(character => !char.IsAsciiLetterOrDigit(character)
                && character is not ('.' or '-' or '_' or '+')))
        {
            throw new EmailValidationException("workflowVersion must be a bounded safe version.");
        }

        var mapping = binding.MappingJson?.Trim() ?? string.Empty;
        if (mapping.Length < 3 || System.Text.Encoding.UTF8.GetByteCount(mapping) > EmailInboundLimits.MaxMappingBytes)
        {
            throw new EmailValidationException("mappingJson must be bounded JSON.");
        }

        try
        {
            using var document = JsonDocument.Parse(mapping);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                throw new EmailValidationException("mappingJson must be a JSON object.");
            }
        }
        catch (JsonException)
        {
            throw new EmailValidationException("mappingJson must be valid JSON.");
        }

        if (!EmailInboundModelValidation.TryValidateAllowlist(
                binding.SenderAllowlistJson, out var allowlistJson))
        {
            throw new EmailValidationException(
                "senderAllowlistJson must contain 1 to 50 unique addresses or domains.");
        }

        var policy = (binding.SenderAuthPolicy ?? string.Empty).Trim().ToLowerInvariant();
        if (policy is not ("provider_authenticated" or "trusted_relay" or "spf_dkim_dmarc"))
        {
            throw new EmailValidationException(
                "senderAuthPolicy must be provider_authenticated, trusted_relay or spf_dkim_dmarc.");
        }

        if (binding.MaxMessageBytes is < EmailInboundLimits.MinMessageBytes
            or > EmailInboundLimits.MaxMessageBytes)
        {
            throw new EmailValidationException("maxMessageBytes must be between 262144 and 1048576.");
        }

        if (binding.MaxMessagesPerPoll is < 1 or > EmailInboundLimits.MaxMessagesPerPoll)
        {
            throw new EmailValidationException("maxMessagesPerPoll must be between 1 and 50.");
        }

        if (binding.ProcessingIntervalSeconds is < EmailInboundLimits.MinPollIntervalSeconds
            or > EmailInboundLimits.MaxPollIntervalSeconds)
        {
            throw new EmailValidationException("processingIntervalSeconds must be between 60 and 3600.");
        }

        var status = (binding.Status ?? string.Empty).Trim().ToLowerInvariant();
        if (!EmailInboundBindingStatuses.IsValid(status))
        {
            throw new EmailValidationException("status must be active or disabled.");
        }

        return binding with
        {
            OrganizationId = organizationId,
            BindingId = bindingId,
            ConnectionId = connectionId,
            ProjectId = projectId,
            WorkflowId = workflowId,
            WorkflowVersion = workflowVersion,
            ServiceIdentityId = serviceIdentityId,
            Name = name,
            MappingJson = mapping,
            SenderAllowlistJson = allowlistJson,
            SenderAuthPolicy = policy,
            Status = status,
            Version = binding.Version < 1 ? 1 : binding.Version,
            CreatedAt = binding.CreatedAt.ToUniversalTime(),
            UpdatedAt = binding.UpdatedAt.ToUniversalTime(),
        };
    }

    private static void ValidateReceipt(EmailInboundReceiptRecord receipt, string organizationId)
    {
        if (!string.Equals(receipt.OrganizationId, organizationId, StringComparison.Ordinal))
        {
            throw new EmailValidationException("The receipt organization does not match.");
        }

        _ = RequireId(receipt.ReceiptId, "receiptId");
        _ = RequireId(receipt.ConnectionId, "connectionId");
        _ = RequireId(receipt.BindingId, "bindingId");
        _ = RequireMailboxKey(receipt.MailboxKey);
        if (string.IsNullOrWhiteSpace(receipt.ProviderMessageId)
            || receipt.ProviderMessageId.Length > 512
            || receipt.ProviderMessageId.Any(char.IsControl))
        {
            throw new EmailValidationException("providerMessageId is not valid.");
        }

        if (receipt.PayloadHash.Length != 64
            || receipt.PayloadHash.Any(character => !char.IsAsciiHexDigit(character)))
        {
            throw new EmailValidationException("payloadHash must be 64 hex characters.");
        }

        if (!EmailInboundSenderAuthResults.IsValid(receipt.SenderAuthResult)
            || !EmailInboundReceiptStatuses.IsValid(receipt.Status))
        {
            throw new EmailValidationException("The receipt status or sender authentication result is not valid.");
        }

        if (string.IsNullOrWhiteSpace(receipt.SenderAuthEvidence)
            || receipt.SenderAuthEvidence.Length > 128
            || receipt.SenderAuthEvidence.Any(char.IsControl))
        {
            throw new EmailValidationException("senderAuthEvidence is not valid.");
        }
    }

    private static void ValidateTrigger(EmailTriggerJobRecord trigger, string organizationId)
    {
        if (!string.Equals(trigger.OrganizationId, organizationId, StringComparison.Ordinal))
        {
            throw new EmailValidationException("The trigger organization does not match.");
        }

        _ = RequireId(trigger.TriggerId, "triggerId");
        _ = RequireId(trigger.ReceiptId, "receiptId");
        _ = RequireId(trigger.BindingId, "bindingId");
        _ = RequireId(trigger.ProjectId, "projectId");
        _ = RequireId(trigger.WorkflowId, "workflowId");
        _ = RequireId(trigger.ServiceIdentityId, "serviceIdentityId");
        if (trigger.RequestKey.Length is < 1 or > 200 || trigger.RequestKey.Any(char.IsControl))
        {
            throw new EmailValidationException("requestKey is not valid.");
        }

        if (trigger.MappedInputsJson.Length > EmailInboundLimits.MaxMappingBytes)
        {
            throw new EmailValidationException("mappedInputsJson is too large.");
        }

        if (!EmailTriggerStatuses.IsValid(trigger.Status)
            || trigger.MaxAttempts is < 1 or > EmailInboundLimits.MaxTriggerAttempts
            || trigger.Attempts < 0)
        {
            throw new EmailValidationException("The trigger job is not valid.");
        }
    }

    private static string RequireMailboxKey(string? value)
    {
        var key = (value ?? string.Empty).Trim();
        if (key.Length is < 1 or > 256 || key.Any(char.IsControl))
        {
            throw new EmailValidationException("mailboxKey must be bounded printable text.");
        }

        return key;
    }

    private static string NormalizeCursorJson(string? value)
    {
        var json = string.IsNullOrWhiteSpace(value) ? "{}" : value.Trim();
        if (json.Length > 8192)
        {
            throw new EmailValidationException("providerCursorJson is too large.");
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                throw new EmailValidationException("providerCursorJson must be a JSON object.");
            }
        }
        catch (JsonException)
        {
            throw new EmailValidationException("providerCursorJson must be valid JSON.");
        }

        return json;
    }

    private static string? NormalizeReviewNote(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var note = value.Trim();
        if (note.Length > 500 || note.Any(character => char.IsControl(character) && character != '\t'))
        {
            throw new EmailValidationException("reviewNote must be bounded printable text.");
        }

        return note;
    }
}
