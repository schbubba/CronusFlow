using Microsoft.EntityFrameworkCore;
using CronusFlow.Calendar.Data;

namespace CronusFlow.Calendar;

internal sealed partial class CalendarRepository
{
    public CalendarSyncOutboxRecord EnqueueOutbox(CalendarSyncOutboxRecord outbox)
    {
        ArgumentNullException.ThrowIfNull(outbox);
        var normalized = CalendarRules.ValidateOutbox(outbox);
        if (normalized.Status != CalendarSyncOutboxStatus.Pending
            || normalized.Attempts != 0
            || normalized.LeaseOwner is not null
            || normalized.LeaseExpiresAt is not null
            || normalized.CompletedAt is not null)
        {
            throw CalendarRules.Invalid("A new outbox item must be pending with no lease or attempts.");
        }

        var organizationId = UseOrganization(normalized.OrganizationId);
        using var transaction = _context.Database.BeginTransaction();
        var binding = _context.Bindings.AsNoTracking().SingleOrDefault(
            item => item.OrganizationId == organizationId
                && item.BindingId == normalized.BindingId)
            ?? throw new CalendarNotFoundException("Binding was not found.");
        var bindingRecord = ToRecord(binding);
        if (!string.Equals(
                bindingRecord.ConnectionId,
                normalized.ConnectionId,
                StringComparison.Ordinal))
        {
            throw CalendarRules.Invalid("outbox.connectionId must match the binding.");
        }

        RequireEventInBindingCalendar(organizationId, bindingRecord, normalized.EventId);
        var existingEntity = _context.Outbox.AsNoTracking().SingleOrDefault(
            item => item.BindingId == normalized.BindingId
                && item.IdempotencyKey == normalized.IdempotencyKey);
        if (existingEntity is not null)
        {
            var existing = ToRecord(existingEntity);
            if (!string.Equals(existing.OrganizationId, normalized.OrganizationId, StringComparison.Ordinal)
                || !string.Equals(existing.EventId, normalized.EventId, StringComparison.Ordinal)
                || existing.EventVersion != normalized.EventVersion
                || existing.Operation != normalized.Operation)
            {
                throw new CalendarConflictException(
                    "The outbox idempotency key was used with a different request.",
                    "calendar.outbox.idempotency-conflict");
            }

            transaction.Commit();
            return existing;
        }

        _context.Outbox.Add(ToEntity(normalized));
        SaveConflict(
            "An outbox item with this id already exists.",
            "calendar.outbox.conflict");
        transaction.Commit();
        return normalized;
    }

    public CalendarSyncOutboxRecord? GetOutbox(string organizationId, string outboxId)
    {
        organizationId = UseOrganization(organizationId);
        outboxId = CalendarValidation.RequireId(outboxId, "outboxId");
        var entity = _context.Outbox.AsNoTracking().SingleOrDefault(
            item => item.OrganizationId == organizationId && item.OutboxId == outboxId);
        return entity is null ? null : ToRecord(entity);
    }

    public IReadOnlyList<CalendarSyncOutboxRecord> ListOutbox(
        string organizationId,
        CalendarSyncOutboxStatus? status = null,
        int limit = 200)
    {
        organizationId = UseOrganization(organizationId);
        var bounded = Math.Clamp(limit, 1, 500);
        var query = _context.Outbox.AsNoTracking()
            .Where(item => item.OrganizationId == organizationId);
        if (status is not null)
        {
            var statusToken = CalendarRules.Token(status.Value);
            query = query.Where(item => item.Status == statusToken);
        }

        return query.OrderBy(item => item.CreatedAt).ThenBy(item => item.OutboxId)
            .Take(bounded).ToList().Select(ToRecord).ToArray();
    }

    public IReadOnlyList<CalendarSyncOutboxRecord> ClaimDueOutbox(
        string leaseOwner,
        DateTimeOffset now,
        TimeSpan leaseDuration,
        int limit = 20,
        string? organizationId = null,
        string? connectionId = null)
    {
        leaseOwner = CalendarText.RequireId(leaseOwner, "leaseOwner");
        organizationId = string.IsNullOrWhiteSpace(organizationId)
            ? null
            : UseOrganization(organizationId);
        if (organizationId is null)
        {
            UseTrusted("background-worker");
        }

        connectionId = string.IsNullOrWhiteSpace(connectionId)
            ? null
            : CalendarValidation.RequireId(connectionId, "connectionId");
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(leaseDuration, TimeSpan.Zero);
        if (leaseDuration > TimeSpan.FromHours(1))
        {
            throw new ArgumentOutOfRangeException(
                nameof(leaseDuration),
                leaseDuration,
                "leaseDuration must be at most one hour.");
        }

        var nowUtc = now.ToUniversalTime();
        var expiresAt = nowUtc.Add(leaseDuration);
        var nowText = CalendarRules.Timestamp(nowUtc);
        var expiresText = CalendarRules.Timestamp(expiresAt);
        var bounded = Math.Clamp(limit, 1, 100);
        using var transaction = _context.Database.BeginTransaction();
        var query = _context.Outbox.AsNoTracking()
            .Where(item => item.Status == "pending" || item.Status == "dispatching");
        if (organizationId is not null)
        {
            query = query.Where(item => item.OrganizationId == organizationId);
        }

        if (connectionId is not null)
        {
            query = query.Where(item => item.ConnectionId == connectionId);
        }

        var candidates = query.ToList()
            .Where(item => (item.Status == "pending"
                    && string.Compare(item.NextAttemptAt, nowText, StringComparison.Ordinal) <= 0)
                || (item.Status == "dispatching"
                    && item.LeaseExpiresAt is not null
                    && string.Compare(item.LeaseExpiresAt, nowText, StringComparison.Ordinal) <= 0))
            .OrderBy(item => item.NextAttemptAt, StringComparer.Ordinal)
            .ThenBy(item => item.CreatedAt, StringComparer.Ordinal)
            .ThenBy(item => item.OutboxId, StringComparer.Ordinal)
            .Take(bounded)
            .ToList();
        var claimed = new List<CalendarSyncOutboxRecord>(candidates.Count);
        foreach (var candidate in candidates)
        {
            var expectedStatus = candidate.Status;
            var updated = _context.Outbox
                .Where(item => item.OrganizationId == candidate.OrganizationId
                    && item.OutboxId == candidate.OutboxId
                    && item.Status == expectedStatus)
                .ExecuteUpdate(setters => setters
                    .SetProperty(item => item.Status, CalendarSyncOutboxStatuses.Dispatching)
                    .SetProperty(item => item.LeaseOwner, leaseOwner)
                    .SetProperty(item => item.LeaseExpiresAt, expiresText)
                    .SetProperty(item => item.Attempts, item => item.Attempts + 1)
                    .SetProperty(item => item.UpdatedAt, nowText));
            if (updated != 1)
            {
                throw new CalendarConflictException(
                    "The outbox item changed while it was being claimed.",
                    "calendar.outbox.claim-conflict");
            }

            var record = ToRecord(candidate) with
            {
                Status = CalendarSyncOutboxStatus.Dispatching,
                Attempts = candidate.Attempts + 1,
                LeaseOwner = leaseOwner,
                LeaseExpiresAt = expiresAt,
                UpdatedAt = nowUtc,
            };
            claimed.Add(record);
        }

        transaction.Commit();
        return claimed;
    }

    public CalendarSyncOutboxRecord? CompleteOutbox(
        string organizationId,
        string outboxId,
        string leaseOwner,
        string? externalEventId,
        DateTimeOffset now)
    {
        organizationId = UseOrganization(organizationId);
        outboxId = CalendarValidation.RequireId(outboxId, "outboxId");
        leaseOwner = CalendarValidation.RequireId(leaseOwner, "leaseOwner");
        var externalId = CalendarRules.OptionalExternalId(externalEventId, "externalEventId");
        var nowUtc = now.ToUniversalTime();
        using var transaction = _context.Database.BeginTransaction();
        var current = _context.Outbox.AsNoTracking().SingleOrDefault(
            item => item.OrganizationId == organizationId && item.OutboxId == outboxId);
        if (current is null
            || current.Status != CalendarSyncOutboxStatuses.Dispatching
            || !string.Equals(current.LeaseOwner, leaseOwner, StringComparison.Ordinal))
        {
            return null;
        }

        var currentRecord = ToRecord(current);
        var updated = CalendarRules.ValidateOutbox(currentRecord with
        {
            Status = CalendarSyncOutboxStatus.Succeeded,
            LeaseOwner = null,
            LeaseExpiresAt = null,
            LastErrorCode = null,
            ExternalEventId = externalId ?? currentRecord.ExternalEventId,
            UpdatedAt = nowUtc,
            CompletedAt = nowUtc,
        });
        var nowText = CalendarRules.Timestamp(nowUtc);
        var count = _context.Outbox
            .Where(item => item.OrganizationId == organizationId
                && item.OutboxId == outboxId
                && item.Status == CalendarSyncOutboxStatuses.Dispatching
                && item.LeaseOwner == leaseOwner)
            .ExecuteUpdate(setters => setters
                .SetProperty(item => item.Status, CalendarSyncOutboxStatuses.Succeeded)
                .SetProperty(item => item.LeaseOwner, (string?)null)
                .SetProperty(item => item.LeaseExpiresAt, (string?)null)
                .SetProperty(item => item.LastErrorCode, (string?)null)
                .SetProperty(item => item.ExternalEventId, updated.ExternalEventId)
                .SetProperty(item => item.UpdatedAt, nowText)
                .SetProperty(item => item.CompletedAt, nowText));
        if (count != 1)
        {
            return null;
        }

        transaction.Commit();
        return updated;
    }

    public CalendarSyncOutboxRecord? FailOutbox(
        string organizationId,
        string outboxId,
        string leaseOwner,
        string? errorCode,
        DateTimeOffset? nextAttemptAt,
        DateTimeOffset now)
    {
        organizationId = UseOrganization(organizationId);
        outboxId = CalendarValidation.RequireId(outboxId, "outboxId");
        leaseOwner = CalendarValidation.RequireId(leaseOwner, "leaseOwner");
        var code = CalendarRules.OptionalErrorCode(errorCode);
        var nowUtc = now.ToUniversalTime();
        var nextUtc = nextAttemptAt?.ToUniversalTime();
        if (nextUtc is not null && nextUtc < nowUtc)
        {
            throw CalendarRules.Invalid("nextAttemptAt must not be earlier than now.");
        }

        using var transaction = _context.Database.BeginTransaction();
        var current = _context.Outbox.AsNoTracking().SingleOrDefault(
            item => item.OrganizationId == organizationId && item.OutboxId == outboxId);
        if (current is null
            || current.Status != CalendarSyncOutboxStatuses.Dispatching
            || !string.Equals(current.LeaseOwner, leaseOwner, StringComparison.Ordinal))
        {
            return null;
        }

        var currentRecord = ToRecord(current);
        var terminal = nextUtc is null;
        var updated = CalendarRules.ValidateOutbox(currentRecord with
        {
            Status = terminal ? CalendarSyncOutboxStatus.Failed : CalendarSyncOutboxStatus.Pending,
            LeaseOwner = null,
            LeaseExpiresAt = null,
            NextAttemptAt = nextUtc ?? currentRecord.NextAttemptAt,
            LastErrorCode = code,
            UpdatedAt = nowUtc,
            CompletedAt = terminal ? nowUtc : null,
        });
        var statusToken = CalendarRules.Token(updated.Status);
        var nextText = CalendarRules.Timestamp(updated.NextAttemptAt);
        var nowText = CalendarRules.Timestamp(nowUtc);
        var completedText = updated.CompletedAt is null
            ? null
            : CalendarRules.Timestamp(updated.CompletedAt.Value);
        var count = _context.Outbox
            .Where(item => item.OrganizationId == organizationId
                && item.OutboxId == outboxId
                && item.Status == CalendarSyncOutboxStatuses.Dispatching
                && item.LeaseOwner == leaseOwner)
            .ExecuteUpdate(setters => setters
                .SetProperty(item => item.Status, statusToken)
                .SetProperty(item => item.LeaseOwner, (string?)null)
                .SetProperty(item => item.LeaseExpiresAt, (string?)null)
                .SetProperty(item => item.NextAttemptAt, nextText)
                .SetProperty(item => item.LastErrorCode, updated.LastErrorCode)
                .SetProperty(item => item.UpdatedAt, nowText)
                .SetProperty(item => item.CompletedAt, completedText));
        if (count != 1)
        {
            return null;
        }

        transaction.Commit();
        return updated;
    }

    public CalendarSyncOutboxRecord? MarkOutboxUnknown(
        string organizationId,
        string outboxId,
        string leaseOwner,
        string? errorCode,
        DateTimeOffset now)
    {
        organizationId = UseOrganization(organizationId);
        outboxId = CalendarValidation.RequireId(outboxId, "outboxId");
        leaseOwner = CalendarValidation.RequireId(leaseOwner, "leaseOwner");
        var code = CalendarRules.OptionalErrorCode(errorCode);
        var nowUtc = now.ToUniversalTime();
        using var transaction = _context.Database.BeginTransaction();
        var current = _context.Outbox.AsNoTracking().SingleOrDefault(
            item => item.OrganizationId == organizationId && item.OutboxId == outboxId);
        if (current is null
            || current.Status != CalendarSyncOutboxStatuses.Dispatching
            || !string.Equals(current.LeaseOwner, leaseOwner, StringComparison.Ordinal))
        {
            return null;
        }

        var currentRecord = ToRecord(current);
        var updated = CalendarRules.ValidateOutbox(currentRecord with
        {
            Status = CalendarSyncOutboxStatus.Unknown,
            LeaseOwner = null,
            LeaseExpiresAt = null,
            LastErrorCode = code,
            UpdatedAt = nowUtc,
            CompletedAt = null,
        });
        var nowText = CalendarRules.Timestamp(nowUtc);
        var count = _context.Outbox
            .Where(item => item.OrganizationId == organizationId
                && item.OutboxId == outboxId
                && item.Status == CalendarSyncOutboxStatuses.Dispatching
                && item.LeaseOwner == leaseOwner)
            .ExecuteUpdate(setters => setters
                .SetProperty(item => item.Status, CalendarSyncOutboxStatuses.Unknown)
                .SetProperty(item => item.LeaseOwner, (string?)null)
                .SetProperty(item => item.LeaseExpiresAt, (string?)null)
                .SetProperty(item => item.LastErrorCode, updated.LastErrorCode)
                .SetProperty(item => item.UpdatedAt, nowText));
        if (count != 1)
        {
            return null;
        }

        transaction.Commit();
        return updated;
    }

    public int StopOutboxForConnection(
        string organizationId,
        string connectionId,
        string? errorCode,
        DateTimeOffset now)
    {
        organizationId = UseOrganization(organizationId);
        connectionId = CalendarValidation.RequireId(connectionId, "connectionId");
        var code = CalendarRules.OptionalErrorCode(errorCode);
        var nowText = CalendarRules.Timestamp(now.ToUniversalTime());
        return _context.Outbox
            .Where(item => item.OrganizationId == organizationId
                && item.ConnectionId == connectionId
                && item.Status == "pending")
            .ExecuteUpdate(setters => setters
                .SetProperty(item => item.Status, CalendarSyncOutboxStatuses.Failed)
                .SetProperty(item => item.LeaseOwner, (string?)null)
                .SetProperty(item => item.LeaseExpiresAt, (string?)null)
                .SetProperty(item => item.LastErrorCode, code)
                .SetProperty(item => item.UpdatedAt, nowText)
                .SetProperty(item => item.CompletedAt, nowText));
    }

    public CalendarSyncOutboxRecord? ResolveUnknownOutbox(
        string organizationId,
        string outboxId,
        bool succeeded,
        string? externalEventId,
        string? errorCode,
        DateTimeOffset? nextAttemptAt,
        DateTimeOffset now)
    {
        organizationId = UseOrganization(organizationId);
        outboxId = CalendarValidation.RequireId(outboxId, "outboxId");
        var external = CalendarRules.OptionalExternalId(externalEventId, "externalEventId");
        var code = CalendarRules.OptionalErrorCode(errorCode);
        var nowUtc = now.ToUniversalTime();
        var nextUtc = nextAttemptAt?.ToUniversalTime();
        if (nextUtc is not null && nextUtc < nowUtc)
        {
            throw CalendarRules.Invalid("nextAttemptAt must not be earlier than now.");
        }

        using var transaction = _context.Database.BeginTransaction();
        var current = _context.Outbox.AsNoTracking().SingleOrDefault(
            item => item.OrganizationId == organizationId && item.OutboxId == outboxId);
        if (current is null || current.Status != CalendarSyncOutboxStatuses.Unknown)
        {
            return null;
        }

        var currentRecord = ToRecord(current);
        var updated = CalendarRules.ValidateOutbox(currentRecord with
        {
            Status = succeeded
                ? CalendarSyncOutboxStatus.Succeeded
                : nextUtc is not null
                    ? CalendarSyncOutboxStatus.Pending
                    : CalendarSyncOutboxStatus.Failed,
            NextAttemptAt = nextUtc ?? currentRecord.NextAttemptAt,
            LastErrorCode = succeeded ? null : code,
            ExternalEventId = succeeded ? external ?? currentRecord.ExternalEventId : currentRecord.ExternalEventId,
            UpdatedAt = nowUtc,
            CompletedAt = succeeded || nextUtc is null ? nowUtc : null,
        });
        var statusToken = CalendarRules.Token(updated.Status);
        var nextText = CalendarRules.Timestamp(updated.NextAttemptAt);
        var nowText = CalendarRules.Timestamp(nowUtc);
        var completedText = updated.CompletedAt is null
            ? null
            : CalendarRules.Timestamp(updated.CompletedAt.Value);
        var count = _context.Outbox
            .Where(item => item.OrganizationId == organizationId
                && item.OutboxId == outboxId
                && item.Status == CalendarSyncOutboxStatuses.Unknown)
            .ExecuteUpdate(setters => setters
                .SetProperty(item => item.Status, statusToken)
                .SetProperty(item => item.NextAttemptAt, nextText)
                .SetProperty(item => item.LastErrorCode, updated.LastErrorCode)
                .SetProperty(item => item.ExternalEventId, updated.ExternalEventId)
                .SetProperty(item => item.UpdatedAt, nowText)
                .SetProperty(item => item.CompletedAt, completedText));
        if (count != 1)
        {
            return null;
        }

        transaction.Commit();
        return updated;
    }
}

internal static class CalendarSyncOutboxStatuses
{
    public const string Pending = "pending";
    public const string Dispatching = "dispatching";
    public const string Succeeded = "succeeded";
    public const string Failed = "failed";
    public const string Unknown = "unknown";
}
