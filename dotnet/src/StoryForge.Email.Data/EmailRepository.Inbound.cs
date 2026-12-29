using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using StoryForge.Data;
using StoryForge.Email;

namespace StoryForge.Email.Data;

internal sealed partial class EmailRepository
{
    private static EmailInboundBindingRecord ToBinding(EmailInboundBindingEntity entity) =>
        new(
            entity.OrganizationId,
            entity.BindingId,
            entity.ConnectionId,
            entity.Name,
            entity.ProjectId,
            entity.WorkflowId,
            entity.WorkflowVersion,
            entity.ServiceIdentityId,
            entity.MappingJson,
            entity.SenderAllowlistJson,
            entity.SenderAuthPolicy,
            entity.MaxMessageBytes,
            entity.MaxMessagesPerPoll,
            entity.ProcessingIntervalSeconds,
            entity.Status,
            entity.Version,
            entity.CreatedAt,
            entity.UpdatedAt);

    private static EmailInboundBindingEntity ToBindingEntity(EmailInboundBindingRecord binding) =>
        new()
        {
            OrganizationId = binding.OrganizationId,
            BindingId = binding.BindingId,
            ConnectionId = binding.ConnectionId,
            Name = binding.Name,
            ProjectId = binding.ProjectId,
            WorkflowId = binding.WorkflowId,
            WorkflowVersion = binding.WorkflowVersion,
            ServiceIdentityId = binding.ServiceIdentityId,
            MappingJson = binding.MappingJson,
            SenderAllowlistJson = binding.SenderAllowlistJson,
            SenderAuthPolicy = binding.SenderAuthPolicy,
            MaxMessageBytes = binding.MaxMessageBytes,
            MaxMessagesPerPoll = binding.MaxMessagesPerPoll,
            ProcessingIntervalSeconds = binding.ProcessingIntervalSeconds,
            Status = binding.Status,
            Version = binding.Version,
            CreatedAt = binding.CreatedAt.ToUniversalTime(),
            UpdatedAt = binding.UpdatedAt.ToUniversalTime(),
        };

    private static EmailInboundCursorRecord ToCursor(EmailInboundCursorEntity entity) =>
        new(
            entity.OrganizationId,
            entity.BindingId,
            entity.ConnectionId,
            entity.MailboxKey,
            entity.ProviderCursorJson,
            entity.UidValidity,
            entity.LastUid,
            entity.LastPollAt,
            entity.LastSuccessAt,
            entity.LastErrorCode,
            entity.Version,
            entity.UpdatedAt);

    private static EmailInboundReceiptRecord ToReceipt(EmailInboundReceiptEntity entity) =>
        new(
            entity.OrganizationId,
            entity.ReceiptId,
            entity.ConnectionId,
            entity.BindingId,
            entity.MailboxKey,
            entity.ProviderMessageId,
            entity.RfcMessageId,
            entity.PayloadHash,
            entity.SenderAuthResult,
            entity.SenderAuthEvidence,
            entity.Status,
            entity.ReasonCode,
            entity.TriggerId,
            entity.ReviewNote,
            entity.ReviewedByUserId,
            entity.ReviewedAt,
            entity.ReceivedAt,
            entity.ExpiresAt);

    private static EmailInboundReceiptEntity ToReceiptEntity(EmailInboundReceiptRecord receipt) =>
        new()
        {
            OrganizationId = receipt.OrganizationId,
            ReceiptId = receipt.ReceiptId,
            ConnectionId = receipt.ConnectionId,
            BindingId = receipt.BindingId,
            MailboxKey = receipt.MailboxKey,
            ProviderMessageId = receipt.ProviderMessageId,
            RfcMessageId = receipt.RfcMessageId,
            PayloadHash = receipt.PayloadHash,
            SenderAuthResult = receipt.SenderAuthResult,
            SenderAuthEvidence = receipt.SenderAuthEvidence,
            Status = receipt.Status,
            ReasonCode = receipt.ReasonCode,
            TriggerId = receipt.TriggerId,
            ReviewNote = receipt.ReviewNote,
            ReviewedByUserId = receipt.ReviewedByUserId,
            ReviewedAt = receipt.ReviewedAt?.ToUniversalTime(),
            ReceivedAt = receipt.ReceivedAt.ToUniversalTime(),
            ExpiresAt = receipt.ExpiresAt.ToUniversalTime(),
        };

    private static EmailTriggerJobRecord ToTrigger(EmailTriggerJobEntity entity) =>
        new(
            entity.OrganizationId,
            entity.TriggerId,
            entity.ReceiptId,
            entity.BindingId,
            entity.ProjectId,
            entity.WorkflowId,
            entity.WorkflowVersion,
            entity.ServiceIdentityId,
            entity.RequestKey,
            entity.MappedInputsJson,
            entity.Status,
            entity.Attempts,
            entity.MaxAttempts,
            entity.LeaseOwner,
            entity.LeaseExpiresAt,
            entity.NextAttemptAt,
            entity.RunId,
            entity.LastErrorCode,
            entity.LastError,
            entity.CreatedAt,
            entity.UpdatedAt,
            entity.CompletedAt,
            entity.ExpiresAt);

    private static EmailTriggerJobEntity ToTriggerEntity(EmailTriggerJobRecord trigger) =>
        new()
        {
            OrganizationId = trigger.OrganizationId,
            TriggerId = trigger.TriggerId,
            ReceiptId = trigger.ReceiptId,
            BindingId = trigger.BindingId,
            ProjectId = trigger.ProjectId,
            WorkflowId = trigger.WorkflowId,
            WorkflowVersion = trigger.WorkflowVersion,
            ServiceIdentityId = trigger.ServiceIdentityId,
            RequestKey = trigger.RequestKey,
            MappedInputsJson = trigger.MappedInputsJson,
            Status = trigger.Status,
            Attempts = trigger.Attempts,
            MaxAttempts = trigger.MaxAttempts,
            LeaseOwner = trigger.LeaseOwner,
            LeaseExpiresAt = trigger.LeaseExpiresAt?.ToUniversalTime(),
            NextAttemptAt = trigger.NextAttemptAt.ToUniversalTime(),
            RunId = trigger.RunId,
            LastErrorCode = trigger.LastErrorCode,
            LastError = trigger.LastError,
            CreatedAt = trigger.CreatedAt.ToUniversalTime(),
            UpdatedAt = trigger.UpdatedAt.ToUniversalTime(),
            CompletedAt = trigger.CompletedAt?.ToUniversalTime(),
            ExpiresAt = trigger.ExpiresAt.ToUniversalTime(),
        };

    private static EmailInboundBindingRecord ValidateBinding(EmailInboundBindingRecord binding)
    {
        var organizationId = EmailValidation.RequireSafeId(binding.OrganizationId, "organizationId");
        var bindingId = EmailValidation.RequireSafeId(binding.BindingId, "bindingId");
        var connectionId = EmailValidation.RequireSafeId(binding.ConnectionId, "connectionId");
        var projectId = EmailValidation.RequireSafeId(binding.ProjectId, "projectId");
        var workflowId = EmailValidation.RequireSafeId(binding.WorkflowId, "workflowId");
        var serviceIdentityId = EmailValidation.RequireSafeId(binding.ServiceIdentityId, "serviceIdentityId");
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

        _ = EmailValidation.RequireSafeId(receipt.ReceiptId, "receiptId");
        _ = EmailValidation.RequireSafeId(receipt.ConnectionId, "connectionId");
        _ = EmailValidation.RequireSafeId(receipt.BindingId, "bindingId");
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

        _ = EmailValidation.RequireSafeId(trigger.TriggerId, "triggerId");
        _ = EmailValidation.RequireSafeId(trigger.ReceiptId, "receiptId");
        _ = EmailValidation.RequireSafeId(trigger.BindingId, "bindingId");
        _ = EmailValidation.RequireSafeId(trigger.ProjectId, "projectId");
        _ = EmailValidation.RequireSafeId(trigger.WorkflowId, "workflowId");
        _ = EmailValidation.RequireSafeId(trigger.ServiceIdentityId, "serviceIdentityId");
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

    public EmailInboundBindingRecord CreateInboundBinding(EmailInboundBindingRecord binding)
    {
        ArgumentNullException.ThrowIfNull(binding);
        var normalized = ValidateBinding(binding);
        lock (_gate)
        {
            using var context = Open(normalized.OrganizationId);
            using var transaction = context.Database.BeginTransaction();
            if (!context.Connections.AsNoTracking().Any(
                    item => item.OrganizationId == normalized.OrganizationId
                        && item.ConnectionId == normalized.ConnectionId))
            {
                throw new EmailValidationException("The email connection does not exist.");
            }

            context.InboundBindings.Add(ToBindingEntity(normalized));
            try
            {
                context.SaveChanges();
            }
            catch (DbUpdateException exception) when (IsUnique(exception))
            {
                throw new EmailConflictException(
                    "An active inbound binding or a binding with this name already exists for this connection.");
            }

            transaction.Commit();
            return normalized;
        }
    }

    public EmailInboundBindingRecord? GetInboundBinding(string organizationId, string bindingId)
    {
        organizationId = EmailValidation.RequireSafeId(organizationId, "organizationId");
        bindingId = EmailValidation.RequireSafeId(bindingId, "bindingId");
        lock (_gate)
        {
            using var context = Open(organizationId);
            return context.InboundBindings.AsNoTracking()
                .SingleOrDefault(item => item.OrganizationId == organizationId
                    && item.BindingId == bindingId)
                is { } entity ? ToBinding(entity) : null;
        }
    }

    public IReadOnlyList<EmailInboundBindingRecord> ListInboundBindings(
        string organizationId,
        bool includeDisabled = true)
    {
        organizationId = EmailValidation.RequireSafeId(organizationId, "organizationId");
        lock (_gate)
        {
            using var context = Open(organizationId);
            var query = context.InboundBindings.AsNoTracking()
                .Where(item => item.OrganizationId == organizationId);
            if (!includeDisabled)
            {
                query = query.Where(item => item.Status == EmailInboundBindingStatuses.Active);
            }

            return query
                .OrderByDescending(item => item.UpdatedAt)
                .ThenBy(item => item.BindingId)
                .ToList()
                .Select(ToBinding)
                .ToArray();
        }
    }

    public IReadOnlyList<EmailInboundBindingRecord> ListActiveInboundBindings()
    {
        lock (_gate)
        {
            using var context = OpenTrusted("background-worker");
            return context.InboundBindings.AsNoTracking()
                .Where(item => item.Status == EmailInboundBindingStatuses.Active)
                .OrderBy(item => item.OrganizationId)
                .ThenBy(item => item.BindingId)
                .ToList()
                .Select(ToBinding)
                .ToArray();
        }
    }

    public EmailInboundBindingRecord UpdateInboundBinding(
        string organizationId,
        string bindingId,
        int expectedVersion,
        EmailInboundBindingRecord updated,
        DateTimeOffset now)
    {
        organizationId = EmailValidation.RequireSafeId(organizationId, "organizationId");
        bindingId = EmailValidation.RequireSafeId(bindingId, "bindingId");
        ArgumentNullException.ThrowIfNull(updated);
        var normalized = ValidateBinding(updated with
        {
            OrganizationId = organizationId,
            BindingId = bindingId,
            Version = expectedVersion + 1,
            UpdatedAt = now.ToUniversalTime(),
        });
        lock (_gate)
        {
            using var context = Open(organizationId);
            using var transaction = context.Database.BeginTransaction();
            var current = context.InboundBindings.SingleOrDefault(
                item => item.OrganizationId == organizationId && item.BindingId == bindingId)
                ?? throw new EmailNotFoundException("The email inbound binding was not found.");
            if (current.Version != expectedVersion)
            {
                throw new EmailVersionConflictException();
            }

            current.Name = normalized.Name;
            current.ProjectId = normalized.ProjectId;
            current.WorkflowId = normalized.WorkflowId;
            current.WorkflowVersion = normalized.WorkflowVersion;
            current.ServiceIdentityId = normalized.ServiceIdentityId;
            current.MappingJson = normalized.MappingJson;
            current.SenderAllowlistJson = normalized.SenderAllowlistJson;
            current.SenderAuthPolicy = normalized.SenderAuthPolicy;
            current.MaxMessageBytes = normalized.MaxMessageBytes;
            current.MaxMessagesPerPoll = normalized.MaxMessagesPerPoll;
            current.ProcessingIntervalSeconds = normalized.ProcessingIntervalSeconds;
            current.Status = normalized.Status;
            current.Version += 1;
            current.UpdatedAt = normalized.UpdatedAt;
            try
            {
                context.SaveChanges();
            }
            catch (DbUpdateException exception) when (IsUnique(exception))
            {
                throw new EmailConflictException(
                    "An active inbound binding or a binding with this name already exists for this connection.");
            }
            catch (DbUpdateConcurrencyException)
            {
                throw new EmailVersionConflictException();
            }

            transaction.Commit();
            return ToBinding(current);
        }
    }

    public EmailInboundBindingRecord DisableInboundBinding(
        string organizationId,
        string bindingId,
        int expectedVersion,
        DateTimeOffset now)
    {
        var current = GetInboundBinding(organizationId, bindingId)
            ?? throw new EmailNotFoundException("The email inbound binding was not found.");
        return UpdateInboundBinding(
            organizationId,
            bindingId,
            expectedVersion,
            current with
            {
                Status = EmailInboundBindingStatuses.Disabled,
                UpdatedAt = now.ToUniversalTime(),
            },
            now);
    }

    private static EmailInboundCursorRecord? ReadCursor(
        EmailDbContext context, string organizationId, string bindingId) =>
        context.InboundCursors.AsNoTracking().SingleOrDefault(
            item => item.OrganizationId == organizationId && item.BindingId == bindingId)
        is { } entity ? ToCursor(entity) : null;

    public EmailInboundCursorRecord? GetInboundCursor(string organizationId, string bindingId)
    {
        organizationId = EmailValidation.RequireSafeId(organizationId, "organizationId");
        bindingId = EmailValidation.RequireSafeId(bindingId, "bindingId");
        lock (_gate)
        {
            using var context = Open(organizationId);
            return ReadCursor(context, organizationId, bindingId);
        }
    }

    public IReadOnlyList<EmailInboundCursorRecord> ListInboundCursors(string organizationId)
    {
        organizationId = EmailValidation.RequireSafeId(organizationId, "organizationId");
        lock (_gate)
        {
            using var context = Open(organizationId);
            return context.InboundCursors.AsNoTracking()
                .Where(item => item.OrganizationId == organizationId)
                .OrderBy(item => item.BindingId)
                .ToList()
                .Select(ToCursor)
                .ToArray();
        }
    }

    public EmailInboundCursorRecord SaveInboundCursorError(
        string organizationId,
        string bindingId,
        string connectionId,
        string mailboxKey,
        string providerCursorJson,
        int uidValidity,
        int lastUid,
        string errorCode,
        DateTimeOffset now)
    {
        organizationId = EmailValidation.RequireSafeId(organizationId, "organizationId");
        bindingId = EmailValidation.RequireSafeId(bindingId, "bindingId");
        connectionId = EmailValidation.RequireSafeId(connectionId, "connectionId");
        mailboxKey = RequireMailboxKey(mailboxKey);
        providerCursorJson = NormalizeCursorJson(providerCursorJson);
        errorCode = RequireErrorCode(errorCode);
        var nowUtc = now.ToUniversalTime();
        lock (_gate)
        {
            using var context = Open(organizationId);
            using var transaction = context.Database.BeginTransaction();
            var current = context.InboundCursors.SingleOrDefault(
                item => item.OrganizationId == organizationId && item.BindingId == bindingId);
            if (current is null)
            {
                current = new EmailInboundCursorEntity
                {
                    OrganizationId = organizationId,
                    BindingId = bindingId,
                    ConnectionId = connectionId,
                    MailboxKey = mailboxKey,
                    ProviderCursorJson = providerCursorJson,
                    UidValidity = uidValidity,
                    LastUid = lastUid,
                    LastPollAt = nowUtc,
                    LastSuccessAt = null,
                    LastErrorCode = errorCode,
                    Version = 1,
                    UpdatedAt = nowUtc,
                };
                context.InboundCursors.Add(current);
            }
            else
            {
                current.ProviderCursorJson = providerCursorJson;
                current.UidValidity = uidValidity;
                current.LastUid = lastUid;
                current.LastPollAt = nowUtc;
                current.LastErrorCode = errorCode;
                current.Version += 1;
                current.UpdatedAt = nowUtc;
            }

            context.SaveChanges();
            transaction.Commit();
            return ToCursor(current);
        }
    }

    public EmailInboundReceiptRecord? GetInboundReceipt(string organizationId, string receiptId)
    {
        organizationId = EmailValidation.RequireSafeId(organizationId, "organizationId");
        receiptId = EmailValidation.RequireSafeId(receiptId, "receiptId");
        lock (_gate)
        {
            using var context = Open(organizationId);
            return context.InboundReceipts.AsNoTracking()
                .SingleOrDefault(item => item.OrganizationId == organizationId
                    && item.ReceiptId == receiptId)
                is { } entity ? ToReceipt(entity) : null;
        }
    }

    public EmailInboundReceiptRecord? FindLatestInboundReceiptByIdentity(
        string organizationId,
        string connectionId,
        string mailboxKey,
        string providerMessageId)
    {
        organizationId = EmailValidation.RequireSafeId(organizationId, "organizationId");
        connectionId = EmailValidation.RequireSafeId(connectionId, "connectionId");
        mailboxKey = RequireMailboxKey(mailboxKey);
        if (string.IsNullOrWhiteSpace(providerMessageId) || providerMessageId.Length > 512)
        {
            return null;
        }

        lock (_gate)
        {
            using var context = Open(organizationId);
            return context.InboundReceipts.AsNoTracking()
                .Where(item => item.OrganizationId == organizationId
                    && item.ConnectionId == connectionId
                    && item.MailboxKey == mailboxKey
                    && item.ProviderMessageId == providerMessageId.Trim())
                .OrderByDescending(item => item.ReceivedAt)
                .ThenByDescending(item => item.ReceiptId)
                .FirstOrDefault() is { } entity ? ToReceipt(entity) : null;
        }
    }

    public EmailInboundReceiptRecord? FindLatestInboundReceiptByRfc(
        string organizationId,
        string connectionId,
        string rfcMessageId,
        string payloadHash)
    {
        organizationId = EmailValidation.RequireSafeId(organizationId, "organizationId");
        connectionId = EmailValidation.RequireSafeId(connectionId, "connectionId");
        if (string.IsNullOrWhiteSpace(rfcMessageId) || rfcMessageId.Length > 512)
        {
            return null;
        }

        lock (_gate)
        {
            using var context = Open(organizationId);
            var trimmed = rfcMessageId.Trim();
            return context.InboundReceipts.AsNoTracking()
                .Where(item => item.OrganizationId == organizationId
                    && item.ConnectionId == connectionId
                    && item.RfcMessageId == trimmed)
                .OrderBy(item => item.PayloadHash == payloadHash ? 0 : 1)
                .ThenByDescending(item => item.ReceivedAt)
                .ThenByDescending(item => item.ReceiptId)
                .FirstOrDefault() is { } entity ? ToReceipt(entity) : null;
        }
    }

    public IReadOnlyList<EmailInboundReceiptRecord> ListInboundReceipts(
        string organizationId,
        string? bindingId = null,
        string? status = null,
        int limit = 50)
    {
        organizationId = EmailValidation.RequireSafeId(organizationId, "organizationId");
        if (status is not null && !EmailInboundReceiptStatuses.IsValid(status))
        {
            throw new EmailValidationException("receipt status is not valid.");
        }

        limit = Math.Clamp(limit, 1, 100);
        var bindingFilter = string.IsNullOrWhiteSpace(bindingId) ? null : bindingId;
        lock (_gate)
        {
            using var context = Open(organizationId);
            var query = context.InboundReceipts.AsNoTracking()
                .Where(item => item.OrganizationId == organizationId);
            if (bindingFilter is not null)
            {
                query = query.Where(item => item.BindingId == bindingFilter);
            }

            if (status is not null)
            {
                query = query.Where(item => item.Status == status);
            }

            return query
                .OrderByDescending(item => item.ReceivedAt)
                .ThenByDescending(item => item.ReceiptId)
                .Take(limit)
                .ToList()
                .Select(ToReceipt)
                .ToArray();
        }
    }

    public IReadOnlyList<EmailInboundReceiptRecord> ListInboundQuarantine(
        string organizationId,
        int limit = 50) =>
        ListInboundReceipts(
            organizationId,
            status: EmailInboundReceiptStatuses.Quarantined,
            limit: limit);

    public EmailSentSuppressionRecord GetSentSuppression(string organizationId, string connectionId)
    {
        organizationId = EmailValidation.RequireSafeId(organizationId, "organizationId");
        connectionId = EmailValidation.RequireSafeId(connectionId, "connectionId");
        lock (_gate)
        {
            using var context = Open(organizationId);
            var rows = context.Sends.AsNoTracking()
                .Where(item => item.OrganizationId == organizationId
                    && item.ConnectionId == connectionId
                    && (item.Status == EmailSendStatuses.Succeeded
                        || item.Status == EmailSendStatuses.Unknown))
                .Select(item => new { item.SentMarker, item.ProviderMessageId, item.ProviderThreadId, item.RfcMessageId })
                .ToList();
            var markers = new HashSet<string>(StringComparer.Ordinal);
            var messages = new HashSet<string>(StringComparer.Ordinal);
            var threads = new HashSet<string>(StringComparer.Ordinal);
            var rfcIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var row in rows)
            {
                markers.Add(row.SentMarker);
                AddOptional(row.ProviderMessageId, messages);
                AddOptional(row.ProviderThreadId, threads);
                AddOptional(row.RfcMessageId, rfcIds);
            }

            return new EmailSentSuppressionRecord(markers, messages, threads, rfcIds);
        }
    }

    private static void AddOptional(string? value, HashSet<string> target)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            target.Add(value);
        }
    }

    private static EmailTriggerJobEntity? ReadTrigger(
        EmailDbContext context, string organizationId, string triggerId) =>
        context.TriggerJobs.AsNoTracking().SingleOrDefault(
            item => item.OrganizationId == organizationId && item.TriggerId == triggerId)
        is { } entity ? entity : null;

    private static EmailInboundReceiptEntity? ReadReceipt(
        EmailDbContext context, string organizationId, string receiptId) =>
        context.InboundReceipts.AsNoTracking().SingleOrDefault(
            item => item.OrganizationId == organizationId && item.ReceiptId == receiptId)
        is { } entity ? entity : null;

    public EmailInboundCommitResult CommitInboundPoll(
        string organizationId,
        EmailInboundBindingRecord binding,
        string mailboxKey,
        string providerCursorJson,
        int uidValidity,
        int lastUid,
        IReadOnlyList<EmailInboundReceiptRecord> receipts,
        IReadOnlyList<EmailTriggerJobRecord> triggers,
        DateTimeOffset now)
    {
        organizationId = EmailValidation.RequireSafeId(organizationId, "organizationId");
        ArgumentNullException.ThrowIfNull(binding);
        ArgumentNullException.ThrowIfNull(receipts);
        ArgumentNullException.ThrowIfNull(triggers);
        mailboxKey = RequireMailboxKey(mailboxKey);
        providerCursorJson = NormalizeCursorJson(providerCursorJson);
        var nowUtc = now.ToUniversalTime();
        lock (_gate)
        {
            using var context = Open(organizationId);
            using var transaction = context.Database.BeginTransaction();
            foreach (var receipt in receipts)
            {
                ValidateReceipt(receipt, organizationId);
                context.InboundReceipts.Add(ToReceiptEntity(receipt));
            }

            context.SaveChanges();
            foreach (var trigger in triggers)
            {
                ValidateTrigger(trigger, organizationId);
                context.TriggerJobs.Add(ToTriggerEntity(trigger));
            }

            try
            {
                context.SaveChanges();
            }
            catch (DbUpdateException exception) when (IsUnique(exception))
            {
                throw new EmailConflictException("An inbound trigger with this request key already exists.");
            }

            var current = context.InboundCursors.SingleOrDefault(
                item => item.OrganizationId == organizationId && item.BindingId == binding.BindingId);
            if (current is null)
            {
                context.InboundCursors.Add(new EmailInboundCursorEntity
                {
                    OrganizationId = organizationId,
                    BindingId = binding.BindingId,
                    ConnectionId = binding.ConnectionId,
                    MailboxKey = mailboxKey,
                    ProviderCursorJson = providerCursorJson,
                    UidValidity = uidValidity,
                    LastUid = lastUid,
                    LastPollAt = nowUtc,
                    LastSuccessAt = nowUtc,
                    LastErrorCode = null,
                    Version = 1,
                    UpdatedAt = nowUtc,
                });
            }
            else
            {
                current.ProviderCursorJson = providerCursorJson;
                current.UidValidity = uidValidity;
                current.LastUid = lastUid;
                current.LastPollAt = nowUtc;
                current.LastSuccessAt = nowUtc;
                current.LastErrorCode = null;
                current.Version += 1;
                current.UpdatedAt = nowUtc;
            }

            context.SaveChanges();
            transaction.Commit();
            return new EmailInboundCommitResult(
                receipts.Count,
                triggers.Count,
                ReadCursor(context, organizationId, binding.BindingId));
        }
    }

    public EmailInboundCommitResult RecordInboundRelease(
        string organizationId,
        EmailInboundReceiptRecord releasedReceipt,
        EmailTriggerJobRecord trigger,
        DateTimeOffset now)
    {
        organizationId = EmailValidation.RequireSafeId(organizationId, "organizationId");
        ArgumentNullException.ThrowIfNull(releasedReceipt);
        ArgumentNullException.ThrowIfNull(trigger);
        ValidateReceipt(releasedReceipt, organizationId);
        var nowUtc = now.ToUniversalTime();
        var reviewedBy = EmailValidation.RequireSafeId(releasedReceipt.ReviewedByUserId, "reviewedByUserId");
        lock (_gate)
        {
            using var context = Open(organizationId);
            using var transaction = context.Database.BeginTransaction();
            var current = context.InboundReceipts.SingleOrDefault(
                item => item.OrganizationId == organizationId
                    && item.ReceiptId == releasedReceipt.ReceiptId)
                ?? throw new EmailNotFoundException("The email inbound receipt was not found.");
            if (!string.Equals(current.Status, EmailInboundReceiptStatuses.Quarantined, StringComparison.Ordinal))
            {
                throw new EmailStateException(
                    "email.inbound.not_quarantined",
                    "Only a quarantined receipt can be released.");
            }

            ValidateTrigger(trigger, organizationId);
            context.TriggerJobs.Add(ToTriggerEntity(trigger));
            current.Status = EmailInboundReceiptStatuses.Accepted;
            current.ReasonCode = null;
            current.TriggerId = trigger.TriggerId;
            current.RfcMessageId = releasedReceipt.RfcMessageId;
            current.PayloadHash = releasedReceipt.PayloadHash;
            current.SenderAuthResult = releasedReceipt.SenderAuthResult;
            current.SenderAuthEvidence = releasedReceipt.SenderAuthEvidence;
            current.ReviewNote = NormalizeReviewNote(releasedReceipt.ReviewNote);
            current.ReviewedByUserId = reviewedBy;
            current.ReviewedAt = nowUtc;
            try
            {
                context.SaveChanges();
            }
            catch (DbUpdateException exception) when (IsUnique(exception))
            {
                throw new EmailConflictException("An inbound trigger with this request key already exists.");
            }

            transaction.Commit();
            return new EmailInboundCommitResult(
                1,
                1,
                Cursor: null,
                Receipt: ToReceipt(ReadReceipt(context, organizationId, releasedReceipt.ReceiptId)!),
                Trigger: ToTrigger(ReadTrigger(context, organizationId, trigger.TriggerId)!));
        }
    }

    public EmailInboundReceiptRecord RejectInboundReceipt(
        string organizationId,
        string receiptId,
        string reviewedByUserId,
        string? reviewNote,
        DateTimeOffset now)
    {
        organizationId = EmailValidation.RequireSafeId(organizationId, "organizationId");
        receiptId = EmailValidation.RequireSafeId(receiptId, "receiptId");
        reviewedByUserId = EmailValidation.RequireSafeId(reviewedByUserId, "reviewedByUserId");
        reviewNote = NormalizeReviewNote(reviewNote);
        var nowUtc = now.ToUniversalTime();
        lock (_gate)
        {
            using var context = Open(organizationId);
            using var transaction = context.Database.BeginTransaction();
            var current = context.InboundReceipts.SingleOrDefault(
                item => item.OrganizationId == organizationId && item.ReceiptId == receiptId)
                ?? throw new EmailNotFoundException("The email inbound receipt was not found.");
            if (!string.Equals(current.Status, EmailInboundReceiptStatuses.Quarantined, StringComparison.Ordinal))
            {
                throw new EmailStateException(
                    "email.inbound.not_quarantined",
                    "Only a quarantined receipt can be rejected.");
            }

            current.Status = EmailInboundReceiptStatuses.Rejected;
            current.ReasonCode = EmailInboundReasons.HumanRejected;
            current.ReviewNote = reviewNote;
            current.ReviewedByUserId = reviewedByUserId;
            current.ReviewedAt = nowUtc;
            context.SaveChanges();
            transaction.Commit();
            return ToReceipt(current);
        }
    }

    public EmailTriggerJobRecord? GetInboundTrigger(string organizationId, string triggerId)
    {
        organizationId = EmailValidation.RequireSafeId(organizationId, "organizationId");
        triggerId = EmailValidation.RequireSafeId(triggerId, "triggerId");
        lock (_gate)
        {
            using var context = Open(organizationId);
            return ReadTrigger(context, organizationId, triggerId) is { } entity ? ToTrigger(entity) : null;
        }
    }

    public IReadOnlyList<EmailTriggerJobRecord> ListInboundTriggers(
        string organizationId,
        string? bindingId = null,
        string? status = null,
        int limit = 50)
    {
        organizationId = EmailValidation.RequireSafeId(organizationId, "organizationId");
        if (status is not null && !EmailTriggerStatuses.IsValid(status))
        {
            throw new EmailValidationException("trigger status is not valid.");
        }

        limit = Math.Clamp(limit, 1, 100);
        var bindingFilter = string.IsNullOrWhiteSpace(bindingId) ? null : bindingId;
        lock (_gate)
        {
            using var context = Open(organizationId);
            var query = context.TriggerJobs.AsNoTracking()
                .Where(item => item.OrganizationId == organizationId);
            if (bindingFilter is not null)
            {
                query = query.Where(item => item.BindingId == bindingFilter);
            }

            if (status is not null)
            {
                query = query.Where(item => item.Status == status);
            }

            return query
                .OrderByDescending(item => item.CreatedAt)
                .ThenByDescending(item => item.TriggerId)
                .Take(limit)
                .ToList()
                .Select(ToTrigger)
                .ToArray();
        }
    }

    public IReadOnlyList<EmailTriggerJobRecord> ListDueInboundTriggers(
        DateTimeOffset now,
        int limit = 20)
    {
        limit = Math.Clamp(limit, 1, 100);
        var nowUtc = now.ToUniversalTime();
        lock (_gate)
        {
            using var context = OpenTrusted("background-worker");
            return context.TriggerJobs.AsNoTracking()
                .Where(item => item.Status == EmailTriggerStatuses.Pending
                    && item.NextAttemptAt <= nowUtc
                    && (item.LeaseExpiresAt == null || item.LeaseExpiresAt <= nowUtc))
                .OrderBy(item => item.NextAttemptAt)
                .ThenBy(item => item.TriggerId)
                .Take(limit)
                .ToList()
                .Select(ToTrigger)
                .ToArray();
        }
    }

    public int ReapExpiredInboundTriggerLeases(DateTimeOffset now)
    {
        var nowUtc = now.ToUniversalTime();
        lock (_gate)
        {
            using var context = OpenTrusted("background-worker");
            return context.TriggerJobs
                .Where(item => item.Status == EmailTriggerStatuses.Dispatching
                    && item.LeaseExpiresAt != null
                    && item.LeaseExpiresAt <= nowUtc)
                .ExecuteUpdate(setters => setters
                    .SetProperty(item => item.Status,
                        item => item.Attempts < item.MaxAttempts
                            ? EmailTriggerStatuses.Pending
                            : EmailTriggerStatuses.Failed)
                    .SetProperty(item => item.LeaseOwner, (string?)null)
                    .SetProperty(item => item.LeaseExpiresAt, (DateTimeOffset?)null)
                    .SetProperty(item => item.NextAttemptAt, nowUtc)
                    .SetProperty(item => item.LastErrorCode, "trigger.unavailable")
                    .SetProperty(item => item.LastError, "The trigger lease expired.")
                    .SetProperty(item => item.UpdatedAt, nowUtc)
                    .SetProperty(item => item.CompletedAt,
                        item => item.Attempts < item.MaxAttempts ? (DateTimeOffset?)null : nowUtc));
        }
    }

    public EmailTriggerJobRecord? TryLeaseInboundTrigger(
        string organizationId,
        string triggerId,
        string leaseOwner,
        DateTimeOffset now,
        int leaseSeconds = EmailInboundLimits.TriggerLeaseSeconds)
    {
        organizationId = EmailValidation.RequireSafeId(organizationId, "organizationId");
        triggerId = EmailValidation.RequireSafeId(triggerId, "triggerId");
        leaseOwner = EmailValidation.RequireSafeId(leaseOwner, "leaseOwner");
        var nowUtc = now.ToUniversalTime();
        var leaseUtc = nowUtc.AddSeconds(leaseSeconds);
        lock (_gate)
        {
            using var context = Open(organizationId);
            using var transaction = context.Database.BeginTransaction();
            var current = ReadTrigger(context, organizationId, triggerId);
            if (current is null || current.Status != EmailTriggerStatuses.Pending
                || current.NextAttemptAt > nowUtc
                || (current.LeaseExpiresAt is not null && current.LeaseExpiresAt > nowUtc)
                || current.Attempts >= current.MaxAttempts)
            {
                transaction.Rollback();
                return null;
            }

            var affected = context.TriggerJobs
                .Where(item => item.OrganizationId == organizationId
                    && item.TriggerId == triggerId
                    && item.Status == EmailTriggerStatuses.Pending)
                .ExecuteUpdate(setters => setters
                    .SetProperty(item => item.Status, EmailTriggerStatuses.Dispatching)
                    .SetProperty(item => item.LeaseOwner, leaseOwner)
                    .SetProperty(item => item.LeaseExpiresAt, leaseUtc)
                    .SetProperty(item => item.Attempts, item => item.Attempts + 1)
                    .SetProperty(item => item.UpdatedAt, nowUtc));
            if (affected != 1)
            {
                transaction.Rollback();
                return null;
            }

            transaction.Commit();
            return ReadTrigger(context, organizationId, triggerId) is { } updated ? ToTrigger(updated) : null;
        }
    }

    public bool CompleteInboundTriggerSuccess(
        string organizationId,
        string triggerId,
        string leaseOwner,
        string runId,
        DateTimeOffset now)
    {
        organizationId = EmailValidation.RequireSafeId(organizationId, "organizationId");
        triggerId = EmailValidation.RequireSafeId(triggerId, "triggerId");
        leaseOwner = EmailValidation.RequireSafeId(leaseOwner, "leaseOwner");
        runId = EmailValidation.RequireSafeId(runId, "runId");
        var nowUtc = now.ToUniversalTime();
        lock (_gate)
        {
            using var context = Open(organizationId);
            return context.TriggerJobs
                .Where(item => item.OrganizationId == organizationId
                    && item.TriggerId == triggerId
                    && item.Status == EmailTriggerStatuses.Dispatching
                    && item.LeaseOwner == leaseOwner)
                .ExecuteUpdate(setters => setters
                    .SetProperty(item => item.Status, EmailTriggerStatuses.Succeeded)
                    .SetProperty(item => item.RunId, runId)
                    .SetProperty(item => item.LeaseOwner, (string?)null)
                    .SetProperty(item => item.LeaseExpiresAt, (DateTimeOffset?)null)
                    .SetProperty(item => item.LastErrorCode, (string?)null)
                    .SetProperty(item => item.LastError, (string?)null)
                    .SetProperty(item => item.UpdatedAt, nowUtc)
                    .SetProperty(item => item.CompletedAt, nowUtc)) == 1;
        }
    }

    public EmailTriggerJobRecord RecordInboundTriggerFailure(
        string organizationId,
        string triggerId,
        string leaseOwner,
        string errorCode,
        string error,
        bool retryable,
        DateTimeOffset now)
    {
        organizationId = EmailValidation.RequireSafeId(organizationId, "organizationId");
        triggerId = EmailValidation.RequireSafeId(triggerId, "triggerId");
        leaseOwner = EmailValidation.RequireSafeId(leaseOwner, "leaseOwner");
        errorCode = RequireErrorCode(errorCode);
        error = BoundError(error);
        var nowUtc = now.ToUniversalTime();
        lock (_gate)
        {
            using var context = Open(organizationId);
            using var transaction = context.Database.BeginTransaction();
            var current = context.TriggerJobs.SingleOrDefault(
                item => item.OrganizationId == organizationId && item.TriggerId == triggerId)
                ?? throw new EmailNotFoundException("The email trigger was not found.");
            if (current.Status != EmailTriggerStatuses.Dispatching
                || current.LeaseOwner != leaseOwner)
            {
                transaction.Rollback();
                return ToTrigger(current);
            }

            var canRetry = retryable && current.Attempts < current.MaxAttempts;
            current.Status = canRetry ? EmailTriggerStatuses.Pending : EmailTriggerStatuses.Failed;
            current.LeaseOwner = null;
            current.LeaseExpiresAt = null;
            current.NextAttemptAt = canRetry ? nowUtc.Add(BackoffFor(current.Attempts)) : nowUtc;
            current.LastErrorCode = errorCode;
            current.LastError = error;
            current.UpdatedAt = nowUtc;
            current.CompletedAt = canRetry ? null : nowUtc;
            context.SaveChanges();
            transaction.Commit();
            return ToTrigger(current);
        }
    }

    public EmailTriggerJobRecord RetryFailedInboundTrigger(
        string organizationId,
        string triggerId,
        DateTimeOffset now)
    {
        organizationId = EmailValidation.RequireSafeId(organizationId, "organizationId");
        triggerId = EmailValidation.RequireSafeId(triggerId, "triggerId");
        var nowUtc = now.ToUniversalTime();
        lock (_gate)
        {
            using var context = Open(organizationId);
            using var transaction = context.Database.BeginTransaction();
            var current = context.TriggerJobs.SingleOrDefault(
                item => item.OrganizationId == organizationId && item.TriggerId == triggerId)
                ?? throw new EmailNotFoundException("The email trigger was not found.");
            if (current.Status != EmailTriggerStatuses.Failed)
            {
                throw new EmailStateException(
                    "email.trigger.not_failed",
                    "Only a failed inbound trigger can be retried.");
            }

            current.Status = EmailTriggerStatuses.Pending;
            current.Attempts = 0;
            current.LeaseOwner = null;
            current.LeaseExpiresAt = null;
            current.NextAttemptAt = nowUtc;
            current.LastErrorCode = null;
            current.LastError = null;
            current.UpdatedAt = nowUtc;
            current.CompletedAt = null;
            context.SaveChanges();
            transaction.Commit();
            return ToTrigger(current);
        }
    }

    public int CountRecentInboundTriggers(string organizationId, string bindingId, DateTimeOffset since)
    {
        organizationId = EmailValidation.RequireSafeId(organizationId, "organizationId");
        bindingId = EmailValidation.RequireSafeId(bindingId, "bindingId");
        var sinceUtc = since.ToUniversalTime();
        lock (_gate)
        {
            using var context = Open(organizationId);
            return context.TriggerJobs.Count(item => item.OrganizationId == organizationId
                && item.BindingId == bindingId
                && item.CreatedAt >= sinceUtc);
        }
    }

    public int FailPendingInboundTriggersForBinding(
        string organizationId,
        string bindingId,
        string reasonCode,
        string detail,
        DateTimeOffset now)
    {
        organizationId = EmailValidation.RequireSafeId(organizationId, "organizationId");
        bindingId = EmailValidation.RequireSafeId(bindingId, "bindingId");
        reasonCode = RequireErrorCode(reasonCode);
        detail = BoundError(detail);
        var nowUtc = now.ToUniversalTime();
        lock (_gate)
        {
            using var context = Open(organizationId);
            return context.TriggerJobs
                .Where(item => item.OrganizationId == organizationId
                    && item.BindingId == bindingId
                    && (item.Status == EmailTriggerStatuses.Pending
                        || item.Status == EmailTriggerStatuses.Dispatching))
                .ExecuteUpdate(setters => setters
                    .SetProperty(item => item.Status, EmailTriggerStatuses.Failed)
                    .SetProperty(item => item.LeaseOwner, (string?)null)
                    .SetProperty(item => item.LeaseExpiresAt, (DateTimeOffset?)null)
                    .SetProperty(item => item.LastErrorCode, reasonCode)
                    .SetProperty(item => item.LastError, detail)
                    .SetProperty(item => item.UpdatedAt, nowUtc)
                    .SetProperty(item => item.CompletedAt, nowUtc));
        }
    }
}
