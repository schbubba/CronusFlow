using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using CronusFlow.Data;
using CronusFlow.Email;

namespace CronusFlow.Email.Data;

internal sealed partial class EmailRepository
{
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

}
