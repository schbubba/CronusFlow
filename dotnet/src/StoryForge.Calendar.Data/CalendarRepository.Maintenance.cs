using Microsoft.EntityFrameworkCore;
using StoryForge.Calendar.Data;

namespace StoryForge.Calendar;

internal sealed partial class CalendarRepository
{
    public IReadOnlyList<CalendarMigrationRecord> AppliedMigrations()
    {
        UseTrusted("recovery");
        return _context.Migrations.AsNoTracking()
            .OrderBy(item => item.Version)
            .ToList()
            .Select(item => new CalendarMigrationRecord(
                item.Version,
                item.Name,
                CalendarRules.ParseTimestamp(item.AppliedAt)))
            .ToArray();
    }

    public int PurgeOrganization(string organizationId)
    {
        organizationId = CalendarRules.RequireOrganization(organizationId);
        UseTrusted("organization-purge", organizationId);
        using var transaction = _context.Database.BeginTransaction();
        var removed = 0;
        removed += _context.Outbox.Where(item => item.OrganizationId == organizationId).ExecuteDelete();
        removed += _context.Conflicts.Where(item => item.OrganizationId == organizationId).ExecuteDelete();
        removed += _context.Mappings.Where(item => item.OrganizationId == organizationId).ExecuteDelete();
        removed += _context.Bindings.Where(item => item.OrganizationId == organizationId).ExecuteDelete();
        removed += _context.Connections.Where(item => item.OrganizationId == organizationId).ExecuteDelete();
        removed += _context.Feeds.Where(item => item.OrganizationId == organizationId).ExecuteDelete();
        removed += _context.Reminders.Where(item => item.OrganizationId == organizationId).ExecuteDelete();
        removed += _context.Participants.Where(item => item.OrganizationId == organizationId).ExecuteDelete();
        removed += _context.Occurrences.Where(item => item.OrganizationId == organizationId).ExecuteDelete();
        removed += _context.Events.Where(item => item.OrganizationId == organizationId).ExecuteDelete();
        removed += _context.Calendars.Where(item => item.OrganizationId == organizationId).ExecuteDelete();
        transaction.Commit();
        return removed;
    }

    public int PurgeAllData()
    {
        UseTrusted("organization-purge");
        using var transaction = _context.Database.BeginTransaction();
        var removed = 0;
        removed += _context.Outbox.ExecuteDelete();
        removed += _context.Conflicts.ExecuteDelete();
        removed += _context.Mappings.ExecuteDelete();
        removed += _context.Bindings.ExecuteDelete();
        removed += _context.Connections.ExecuteDelete();
        removed += _context.Feeds.ExecuteDelete();
        removed += _context.Reminders.ExecuteDelete();
        removed += _context.Participants.ExecuteDelete();
        removed += _context.Occurrences.ExecuteDelete();
        removed += _context.Events.ExecuteDelete();
        removed += _context.Calendars.ExecuteDelete();
        transaction.Commit();
        return removed;
    }

    public CalendarRetentionPurgeResult PurgeRetention(DateTimeOffset now)
    {
        var nowUtc = now.ToUniversalTime();
        var cancelledCutoff = CalendarRules.Timestamp(
            nowUtc.AddDays(-CalendarRetention.CancelledEventTombstoneDays));
        var feedCutoff = CalendarRules.Timestamp(
            nowUtc.AddDays(-CalendarRetention.RevokedFeedRetentionDays));
        var conflictCutoff = CalendarRules.Timestamp(
            nowUtc.AddDays(-CalendarRetention.ResolvedConflictRetentionDays));
        var mappingCutoff = CalendarRules.Timestamp(
            nowUtc.AddDays(-CalendarRetention.SyncMappingTombstoneMinimumDays));
        var outboxCutoff = CalendarRules.Timestamp(
            nowUtc.AddDays(-CalendarRetention.OutboxHistoryRetentionDays));
        UseTrusted("background-worker");
        using var transaction = _context.Database.BeginTransaction();

        var cancelledIds = _context.Events.AsNoTracking()
            .Where(item => item.Status == "cancelled")
            .ToList()
            .Where(item => item.CancelledAt is not null
                && string.Compare(item.CancelledAt, cancelledCutoff, StringComparison.Ordinal) <= 0)
            .Select(item => item.EventId)
            .ToArray();
        if (cancelledIds.Length > 0)
        {
            _context.Reminders.Where(item => cancelledIds.Contains(item.EventId)).ExecuteDelete();
            _context.Participants.Where(item => cancelledIds.Contains(item.EventId)).ExecuteDelete();
            _context.Occurrences.Where(item => cancelledIds.Contains(item.EventId)).ExecuteDelete();
        }

        var cancelledEvents = _context.Events
            .Where(item => item.Status == "cancelled")
            .ToList()
            .Where(item => item.CancelledAt is not null
                && string.Compare(item.CancelledAt, cancelledCutoff, StringComparison.Ordinal) <= 0)
            .Select(item => item.EventId)
            .ToArray()
            .Length;
        if (cancelledIds.Length > 0)
        {
            _context.Events.Where(item => cancelledIds.Contains(item.EventId)).ExecuteDelete();
        }

        var feedIds = _context.Feeds.AsNoTracking()
            .Where(item => item.Status == "revoked")
            .ToList()
            .Where(item => item.RevokedAt is not null
                && string.Compare(item.RevokedAt, feedCutoff, StringComparison.Ordinal) <= 0)
            .Select(item => item.FeedId)
            .ToArray();
        var revokedFeeds = feedIds.Length;
        if (feedIds.Length > 0)
        {
            _context.Feeds.Where(item => feedIds.Contains(item.FeedId)).ExecuteDelete();
        }

        var conflictIds = _context.Conflicts.AsNoTracking()
            .Where(item => item.State == "resolved_local" || item.State == "resolved_external")
            .ToList()
            .Where(item => item.ResolvedAt is not null
                && string.Compare(item.ResolvedAt, conflictCutoff, StringComparison.Ordinal) <= 0)
            .Select(item => item.ConflictId)
            .ToArray();
        var resolvedConflicts = conflictIds.Length;
        if (conflictIds.Length > 0)
        {
            _context.Conflicts.Where(item => conflictIds.Contains(item.ConflictId)).ExecuteDelete();
        }

        var bindings = _context.Bindings.AsNoTracking()
            .Select(item => new { item.OrganizationId, item.BindingId })
            .ToList()
            .Select(item => (item.OrganizationId, item.BindingId))
            .ToHashSet();
        var mappingIds = _context.Mappings.AsNoTracking().ToList()
            .Where(item => item.LocalTombstoneAt is not null || item.ExternalTombstoneAt is not null)
            .Where(item =>
            {
                var latest = string.Compare(
                    item.LocalTombstoneAt ?? string.Empty,
                    item.ExternalTombstoneAt ?? string.Empty,
                    StringComparison.Ordinal) >= 0
                    ? item.LocalTombstoneAt ?? string.Empty
                    : item.ExternalTombstoneAt ?? string.Empty;
                if (string.Compare(latest, mappingCutoff, StringComparison.Ordinal) > 0)
                {
                    return false;
                }

                return (item.LocalTombstoneAt is not null && item.ExternalTombstoneAt is not null)
                    || !bindings.Contains((item.OrganizationId, item.BindingId));
            })
            .Select(item => item.MappingId)
            .ToArray();
        var mappings = mappingIds.Length;
        if (mappingIds.Length > 0)
        {
            _context.Mappings.Where(item => mappingIds.Contains(item.MappingId)).ExecuteDelete();
        }

        var outboxIds = _context.Outbox.AsNoTracking()
            .Where(item => item.Status == "succeeded" || item.Status == "failed")
            .ToList()
            .Where(item => item.CompletedAt is not null
                && string.Compare(item.CompletedAt, outboxCutoff, StringComparison.Ordinal) <= 0)
            .Select(item => item.OutboxId)
            .ToArray();
        var outboxEntries = outboxIds.Length;
        if (outboxIds.Length > 0)
        {
            _context.Outbox.Where(item => outboxIds.Contains(item.OutboxId)).ExecuteDelete();
        }

        transaction.Commit();
        return new CalendarRetentionPurgeResult(
            cancelledEvents,
            revokedFeeds,
            resolvedConflicts,
            mappings,
            outboxEntries);
    }
}
