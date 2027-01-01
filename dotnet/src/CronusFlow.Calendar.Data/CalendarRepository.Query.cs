using Microsoft.EntityFrameworkCore;
using CronusFlow.Calendar.Data;

namespace CronusFlow.Calendar;

internal sealed partial class CalendarRepository
{
    public CalendarEventRangeResult QueryEventsForRange(
        string organizationId,
        IReadOnlyList<string> calendarIds,
        DateTimeOffset fromInclusive,
        DateTimeOffset toExclusive,
        bool includeCancelled = false,
        int limit = 2000)
    {
        organizationId = UseOrganization(organizationId);
        ArgumentNullException.ThrowIfNull(calendarIds);
        var fromUtc = fromInclusive.ToUniversalTime();
        var toUtc = toExclusive.ToUniversalTime();
        if (toUtc <= fromUtc)
        {
            throw CalendarRules.Invalid("The query window end must be after the start.");
        }

        var bounded = Math.Clamp(limit, 1, 5000);
        var calendars = calendarIds
            .Select(id => CalendarValidation.RequireId(id, "calendarId"))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (calendars.Length == 0)
        {
            return new CalendarEventRangeResult([], false);
        }

        var fromText = CalendarRules.Timestamp(fromUtc);
        var toText = CalendarRules.Timestamp(toUtc);
        var fromDate = CalendarRules.DateText(DateOnly.FromDateTime(fromUtc.AddDays(-2).UtcDateTime));
        var toDate = CalendarRules.DateText(DateOnly.FromDateTime(toUtc.AddDays(2).UtcDateTime));
        var ids = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var truncated = false;
        foreach (var calendarId in calendars)
        {
            if (ids.Count > bounded)
            {
                truncated = true;
                break;
            }

            var remaining = bounded - ids.Count + 1;
            var rows = new List<(string EventId, string SortKey)>();
            var timedNonRecurring = _context.Events.AsNoTracking()
                .Where(item => item.OrganizationId == organizationId
                    && item.CalendarId == calendarId
                    && item.AllDay == 0
                    && item.RecurrenceFrequency == null
                    && (includeCancelled || item.Status != "cancelled")
                    && string.Compare(item.StartAt!, toText) < 0
                    && string.Compare(item.EndAt!, fromText) > 0)
                .OrderBy(item => item.StartAt)
                .ThenBy(item => item.EventId)
                .Take(remaining)
                .Select(item => new { item.EventId, item.StartAt })
                .ToList();
            rows.AddRange(timedNonRecurring.Select(item => (item.EventId, item.StartAt ?? string.Empty)));

            var timedRecurring = _context.Events.AsNoTracking()
                .Where(item => item.OrganizationId == organizationId
                    && item.CalendarId == calendarId
                    && item.AllDay == 0
                    && item.RecurrenceFrequency != null
                    && (includeCancelled || item.Status != "cancelled")
                    && string.Compare(item.StartAt!, toText) < 0)
                .OrderBy(item => item.StartAt)
                .ThenBy(item => item.EventId)
                .Take(remaining)
                .Select(item => new { item.EventId, item.StartAt })
                .ToList();
            rows.AddRange(timedRecurring.Select(item => (item.EventId, item.StartAt ?? string.Empty)));

            var allDayNonRecurring = _context.Events.AsNoTracking()
                .Where(item => item.OrganizationId == organizationId
                    && item.CalendarId == calendarId
                    && item.AllDay == 1
                    && item.RecurrenceFrequency == null
                    && (includeCancelled || item.Status != "cancelled")
                    && string.Compare(item.StartDate!, toDate) < 0
                    && string.Compare(item.EndDateExclusive!, fromDate) > 0)
                .OrderBy(item => item.StartDate)
                .ThenBy(item => item.EventId)
                .Take(remaining)
                .Select(item => new { item.EventId, item.StartDate })
                .ToList();
            rows.AddRange(allDayNonRecurring.Select(item => (item.EventId, item.StartDate ?? string.Empty)));

            var allDayRecurring = _context.Events.AsNoTracking()
                .Where(item => item.OrganizationId == organizationId
                    && item.CalendarId == calendarId
                    && item.AllDay == 1
                    && item.RecurrenceFrequency != null
                    && (includeCancelled || item.Status != "cancelled")
                    && string.Compare(item.StartDate!, toDate) < 0)
                .OrderBy(item => item.StartDate)
                .ThenBy(item => item.EventId)
                .Take(remaining)
                .Select(item => new { item.EventId, item.StartDate })
                .ToList();
            rows.AddRange(allDayRecurring.Select(item => (item.EventId, item.StartDate ?? string.Empty)));

            foreach (var row in rows
                .OrderBy(item => item.SortKey, StringComparer.Ordinal)
                .ThenBy(item => item.EventId, StringComparer.Ordinal))
            {
                if (!seen.Add(row.EventId))
                {
                    continue;
                }

                if (ids.Count >= bounded)
                {
                    truncated = true;
                    break;
                }

                ids.Add(row.EventId);
            }

            if (truncated)
            {
                break;
            }
        }

        if (ids.Count == 0)
        {
            return new CalendarEventRangeResult([], truncated);
        }

        var eventEntities = _context.Events.AsNoTracking()
            .Where(item => item.OrganizationId == organizationId && ids.Contains(item.EventId))
            .ToList()
            .ToDictionary(item => item.EventId, StringComparer.Ordinal);
        var occurrenceRows = _context.Occurrences.AsNoTracking()
            .Where(item => item.OrganizationId == organizationId && ids.Contains(item.EventId))
            .ToList()
            .GroupBy(item => item.EventId, StringComparer.Ordinal)
            .ToDictionary(
                group => group.Key,
                group => group.OrderBy(item => item.OccurrenceKey, StringComparer.Ordinal).ToList(),
                StringComparer.Ordinal);
        var participantRows = _context.Participants.AsNoTracking()
            .Where(item => item.OrganizationId == organizationId && ids.Contains(item.EventId))
            .ToList()
            .GroupBy(item => item.EventId, StringComparer.Ordinal)
            .ToDictionary(
                group => group.Key,
                group => group.OrderBy(item => item.UserId, StringComparer.Ordinal).ToList(),
                StringComparer.Ordinal);
        var reminderRows = _context.Reminders.AsNoTracking()
            .Where(item => item.OrganizationId == organizationId && ids.Contains(item.EventId))
            .ToList()
            .GroupBy(item => item.EventId, StringComparer.Ordinal)
            .ToDictionary(
                group => group.Key,
                group => group.OrderBy(item => item.MinutesBeforeStart).ToList(),
                StringComparer.Ordinal);
        var events = new List<CalendarEventRecord>(ids.Count);
        foreach (var eventId in ids)
        {
            if (!eventEntities.TryGetValue(eventId, out var entity))
            {
                continue;
            }

            if (!includeCancelled && entity.Status == "cancelled")
            {
                continue;
            }

            events.Add(BuildEventRecord(
                entity,
                occurrenceRows.GetValueOrDefault(eventId) ?? [],
                participantRows.GetValueOrDefault(eventId) ?? [],
                reminderRows.GetValueOrDefault(eventId) ?? []));
        }
        return new CalendarEventRangeResult(events, truncated);
    }

    private static CalendarEventRecord BuildEventRecord(
        PlatformEventEntity entity,
        IReadOnlyList<PlatformEventOccurrenceEntity> occurrenceEntities,
        IReadOnlyList<PlatformEventParticipantEntity> participantEntities,
        IReadOnlyList<PlatformEventReminderEntity> reminderEntities)
    {
        var status = CalendarRules.ParseToken<CalendarEventStatus>(entity.Status, "status");
        var allDay = entity.AllDay == 1;
        CalendarEventTime time = allDay
            ? new CalendarEventTime.AllDay(
                CalendarRules.ParseDate(entity.StartDate!),
                CalendarRules.ParseDate(entity.EndDateExclusive!))
            : new CalendarEventTime.Timed(
                CalendarRules.ParseTimestamp(entity.StartAt!),
                CalendarRules.ParseTimestamp(entity.EndAt!));
        CalendarRecurrenceRule? recurrence = null;
        if (entity.RecurrenceFrequency is not null)
        {
            CalendarRecurrenceUntil? until = null;
            if (entity.RecurrenceUntilKind is not null)
            {
                var value = entity.RecurrenceUntilValue!;
                until = entity.RecurrenceUntilKind == "local_date"
                    ? new CalendarRecurrenceUntil.LocalDate(CalendarRules.ParseDate(value))
                    : entity.RecurrenceUntilKind == "utc_instant"
                        ? new CalendarRecurrenceUntil.UtcInstant(CalendarRules.ParseTimestamp(value))
                        : throw CalendarRules.Invalid(
                            "recurrence_until_kind contains an unsupported value.");
            }

            recurrence = new CalendarRecurrenceRule(
                CalendarRules.ParseToken<CalendarRecurrenceFrequency>(
                    entity.RecurrenceFrequency, "frequency"),
                entity.RecurrenceInterval!.Value,
                CalendarRules.ParseWeekdays(entity.RecurrenceByDayJson),
                entity.RecurrenceCount,
                until);
        }

        var exceptions = occurrenceEntities.Select(item =>
        {
            CalendarEventTime? replacementTime = null;
            if (item.ReplacementAllDay is not null)
            {
                replacementTime = item.ReplacementAllDay == 1
                    ? new CalendarEventTime.AllDay(
                        CalendarRules.ParseDate(item.ReplacementStartDate!),
                        CalendarRules.ParseDate(item.ReplacementEndDateExclusive!))
                    : new CalendarEventTime.Timed(
                        CalendarRules.ParseTimestamp(item.ReplacementStartAt!),
                        CalendarRules.ParseTimestamp(item.ReplacementEndAt!));
            }

            return new CalendarOccurrenceException(
                entity.EventId,
                item.OccurrenceKey,
                CalendarRules.ParseToken<CalendarOccurrenceExceptionAction>(item.Action, "action"),
                replacementTime,
                item.ReplacementTitle,
                item.ReplacementDescription,
                item.ReplacementLocation,
                item.ReplacementMeetingUrl,
                item.ReplacementRemindersJson is null
                    ? null
                    : CalendarRules.ParseReminders(item.ReplacementRemindersJson));
        }).ToArray();
        var participants = participantEntities.Select(item => new CalendarParticipant(
            item.UserId,
            CalendarRules.ParseToken<CalendarParticipantRole>(item.Role, "role"),
            CalendarRules.ParseToken<CalendarParticipantResponse>(item.Response, "response"))).ToArray();
        var reminders = reminderEntities.Select(item => new CalendarReminder(item.MinutesBeforeStart)).ToArray();
        return new CalendarEventRecord(
            entity.EventId,
            entity.CalendarId,
            entity.OrganizationId,
            entity.OrganizerUserId,
            entity.Title,
            entity.Description,
            entity.Location,
            entity.MeetingUrl,
            CalendarRules.ParseToken<CalendarEventVisibility>(entity.Visibility, "visibility"),
            status,
            time,
            entity.TimeZone,
            recurrence,
            exceptions,
            participants,
            reminders,
            entity.Sequence,
            entity.Version,
            CalendarRules.ParseTimestamp(entity.CreatedAt),
            CalendarRules.ParseTimestamp(entity.UpdatedAt),
            CalendarRules.ParseNullableTimestamp(entity.CancelledAt));
    }
}
