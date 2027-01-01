using Microsoft.EntityFrameworkCore;
using CronusFlow.Calendar.Data;

namespace CronusFlow.Calendar;

internal sealed partial class CalendarRepository
{
    private static PlatformEventEntity ToEntity(CalendarEventRecord calendarEvent)
    {
        var entity = new PlatformEventEntity
        {
            EventId = calendarEvent.EventId,
            CalendarId = calendarEvent.CalendarId,
            OrganizationId = calendarEvent.OrganizationId,
            CreatedAt = CalendarRules.Timestamp(calendarEvent.CreatedAt),
        };
        ApplyEvent(entity, calendarEvent);
        return entity;
    }

    private static void ApplyEvent(PlatformEventEntity entity, CalendarEventRecord calendarEvent)
    {
        entity.OrganizerUserId = calendarEvent.OrganizerUserId;
        entity.Title = calendarEvent.Title;
        entity.Description = calendarEvent.Description;
        entity.Location = calendarEvent.Location;
        entity.MeetingUrl = calendarEvent.MeetingUrl;
        entity.Visibility = CalendarRules.Token(calendarEvent.Visibility);
        entity.Status = CalendarRules.Token(calendarEvent.Status);
        var allDay = calendarEvent.Time is CalendarEventTime.AllDay;
        entity.AllDay = allDay ? 1 : 0;
        if (calendarEvent.Time is CalendarEventTime.Timed timed)
        {
            entity.StartAt = CalendarRules.Timestamp(timed.StartAt);
            entity.EndAt = CalendarRules.Timestamp(timed.EndAt);
            entity.StartDate = null;
            entity.EndDateExclusive = null;
        }
        else
        {
            var date = (CalendarEventTime.AllDay)calendarEvent.Time;
            entity.StartAt = null;
            entity.EndAt = null;
            entity.StartDate = CalendarRules.DateText(date.StartDate);
            entity.EndDateExclusive = CalendarRules.DateText(date.EndDateExclusive);
        }

        entity.TimeZone = calendarEvent.TimeZone;
        if (calendarEvent.Recurrence is { } rule)
        {
            entity.RecurrenceFrequency = CalendarRules.Token(rule.Frequency);
            entity.RecurrenceInterval = rule.Interval;
            entity.RecurrenceByDayJson = CalendarRules.SerializeWeekdays(rule.ByDay);
            entity.RecurrenceCount = rule.Count;
            if (rule.Until is CalendarRecurrenceUntil.LocalDate localDate)
            {
                entity.RecurrenceUntilKind = "local_date";
                entity.RecurrenceUntilValue = CalendarRules.DateText(localDate.Date);
            }
            else if (rule.Until is CalendarRecurrenceUntil.UtcInstant instant)
            {
                entity.RecurrenceUntilKind = "utc_instant";
                entity.RecurrenceUntilValue = CalendarRules.Timestamp(instant.Utc);
            }
            else
            {
                entity.RecurrenceUntilKind = null;
                entity.RecurrenceUntilValue = null;
            }
        }
        else
        {
            entity.RecurrenceFrequency = null;
            entity.RecurrenceInterval = null;
            entity.RecurrenceByDayJson = "[]";
            entity.RecurrenceCount = null;
            entity.RecurrenceUntilKind = null;
            entity.RecurrenceUntilValue = null;
        }

        entity.Sequence = calendarEvent.Sequence;
        entity.Version = calendarEvent.Version;
        entity.UpdatedAt = CalendarRules.Timestamp(calendarEvent.UpdatedAt);
        entity.CancelledAt = calendarEvent.CancelledAt is null
            ? null
            : CalendarRules.Timestamp(calendarEvent.CancelledAt.Value);
    }

    private CalendarEventRecord BuildEventRecord(PlatformEventEntity entity)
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

        var exceptions = _context.Occurrences.AsNoTracking()
            .Where(item => item.OrganizationId == entity.OrganizationId
                && item.EventId == entity.EventId)
            .OrderBy(item => item.OccurrenceKey)
            .ToList()
            .Select(item =>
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
                    CalendarRules.ParseToken<CalendarOccurrenceExceptionAction>(
                        item.Action, "action"),
                    replacementTime,
                    item.ReplacementTitle,
                    item.ReplacementDescription,
                    item.ReplacementLocation,
                    item.ReplacementMeetingUrl,
                    item.ReplacementRemindersJson is null
                        ? null
                        : CalendarRules.ParseReminders(item.ReplacementRemindersJson));
            })
            .ToArray();
        var participants = _context.Participants.AsNoTracking()
            .Where(item => item.OrganizationId == entity.OrganizationId
                && item.EventId == entity.EventId)
            .OrderBy(item => item.UserId)
            .ToList()
            .Select(item => new CalendarParticipant(
                item.UserId,
                CalendarRules.ParseToken<CalendarParticipantRole>(item.Role, "role"),
                CalendarRules.ParseToken<CalendarParticipantResponse>(item.Response, "response")))
            .ToArray();
        var reminders = _context.Reminders.AsNoTracking()
            .Where(item => item.OrganizationId == entity.OrganizationId
                && item.EventId == entity.EventId)
            .OrderBy(item => item.MinutesBeforeStart)
            .ToList()
            .Select(item => new CalendarReminder(item.MinutesBeforeStart))
            .ToArray();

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

    private CalendarEventRecord? ReadEvent(
        string organizationId,
        string eventId,
        bool includeCancelled)
    {
        var entity = _context.Events.AsNoTracking()
            .SingleOrDefault(item => item.OrganizationId == organizationId
                && item.EventId == eventId);
        if (entity is null)
        {
            return null;
        }

        if (entity.Status == CalendarRules.Token(CalendarEventStatus.Cancelled) && !includeCancelled)
        {
            return null;
        }

        return BuildEventRecord(entity);
    }

    private void ReplaceEventChildren(CalendarEventRecord calendarEvent)
    {
        _context.Occurrences.Where(item => item.OrganizationId == calendarEvent.OrganizationId
            && item.EventId == calendarEvent.EventId).ExecuteDelete();
        _context.Participants.Where(item => item.OrganizationId == calendarEvent.OrganizationId
            && item.EventId == calendarEvent.EventId).ExecuteDelete();
        _context.Reminders.Where(item => item.OrganizationId == calendarEvent.OrganizationId
            && item.EventId == calendarEvent.EventId).ExecuteDelete();

        foreach (var exception in calendarEvent.Exceptions)
        {
            var entity = new PlatformEventOccurrenceEntity
            {
                OccurrenceId = CalendarIds.NewOccurrence(),
                EventId = calendarEvent.EventId,
                OrganizationId = calendarEvent.OrganizationId,
                OccurrenceKey = exception.OccurrenceKey,
                Action = CalendarRules.Token(exception.Action),
                ReplacementTitle = exception.Title,
                ReplacementDescription = exception.Description,
                ReplacementLocation = exception.Location,
                ReplacementMeetingUrl = exception.MeetingUrl,
                ReplacementRemindersJson = CalendarRules.SerializeReminders(exception.Reminders),
                Version = calendarEvent.Version,
                CreatedAt = CalendarRules.Timestamp(calendarEvent.CreatedAt),
                UpdatedAt = CalendarRules.Timestamp(calendarEvent.UpdatedAt),
            };
            if (exception.ReplacementTime is CalendarEventTime.Timed timed)
            {
                entity.ReplacementAllDay = 0;
                entity.ReplacementStartAt = CalendarRules.Timestamp(timed.StartAt);
                entity.ReplacementEndAt = CalendarRules.Timestamp(timed.EndAt);
            }
            else if (exception.ReplacementTime is CalendarEventTime.AllDay date)
            {
                entity.ReplacementAllDay = 1;
                entity.ReplacementStartDate = CalendarRules.DateText(date.StartDate);
                entity.ReplacementEndDateExclusive = CalendarRules.DateText(date.EndDateExclusive);
            }

            _context.Occurrences.Add(entity);
        }

        foreach (var participant in calendarEvent.Participants)
        {
            _context.Participants.Add(new PlatformEventParticipantEntity
            {
                EventId = calendarEvent.EventId,
                OrganizationId = calendarEvent.OrganizationId,
                UserId = participant.UserId,
                Role = CalendarRules.Token(participant.Role),
                Response = CalendarRules.Token(participant.Response),
                CreatedAt = CalendarRules.Timestamp(calendarEvent.CreatedAt),
                UpdatedAt = CalendarRules.Timestamp(calendarEvent.UpdatedAt),
            });
        }

        foreach (var reminder in calendarEvent.Reminders)
        {
            _context.Reminders.Add(new PlatformEventReminderEntity
            {
                EventId = calendarEvent.EventId,
                OrganizationId = calendarEvent.OrganizationId,
                MinutesBeforeStart = reminder.MinutesBeforeStart,
                DisplayMethod = "display",
                CreatedAt = CalendarRules.Timestamp(calendarEvent.CreatedAt),
            });
        }
    }

    public CalendarEventRecord CreateEvent(CalendarEventRecord calendarEvent, DateTimeOffset writeTime)
    {
        ArgumentNullException.ThrowIfNull(calendarEvent);
        var organizationId = CalendarRules.RequireOrganization(calendarEvent.OrganizationId);
        var calendarId = CalendarValidation.RequireId(calendarEvent.CalendarId, "calendarId");
        UseOrganization(organizationId);
        using var transaction = _context.Database.BeginTransaction();
        var calendarEntity = _context.Calendars.AsNoTracking().SingleOrDefault(
            item => item.OrganizationId == organizationId && item.CalendarId == calendarId)
            ?? throw new CalendarNotFoundException("Calendar was not found.");
        var calendar = ToRecord(calendarEntity);
        if (calendar.Status != CalendarStatus.Active)
        {
            throw CalendarRules.Invalid("An archived calendar cannot be changed.");
        }

        var normalized = CalendarValidation.ValidateEventForWrite(calendarEvent, calendar, writeTime);
        if (normalized.Status == CalendarEventStatus.Cancelled)
        {
            throw CalendarRules.Invalid("A new event cannot be cancelled.");
        }

        CalendarRules.RequireDirectoryEvent(normalized, _directory);
        _context.Events.Add(ToEntity(normalized));
        ReplaceEventChildren(normalized);
        SaveConflict(
            "An event with this id already exists.",
            "calendar.event.id-conflict");
        transaction.Commit();
        return normalized;
    }

    public CalendarEventRecord? GetEvent(
        string organizationId,
        string eventId,
        bool includeCancelled = false)
    {
        organizationId = UseOrganization(organizationId);
        eventId = CalendarValidation.RequireId(eventId, "eventId");
        return ReadEvent(organizationId, eventId, includeCancelled);
    }

    public IReadOnlyList<CalendarEventRecord> ListEvents(
        string organizationId,
        string? calendarId = null,
        bool includeCancelled = false,
        int limit = 200)
    {
        organizationId = UseOrganization(organizationId);
        var bounded = Math.Clamp(limit, 1, 500);
        if (calendarId is not null)
        {
            calendarId = CalendarValidation.RequireId(calendarId, "calendarId");
        }

        var query = _context.Events.AsNoTracking()
            .Where(item => item.OrganizationId == organizationId);
        if (calendarId is not null)
        {
            query = query.Where(item => item.CalendarId == calendarId);
        }

        if (!includeCancelled)
        {
            query = query.Where(item => item.Status != "cancelled");
        }

        var ids = query.OrderBy(item => item.CreatedAt).ThenBy(item => item.EventId)
            .Take(bounded).Select(item => item.EventId).ToList();
        return ids.Select(id => ReadEvent(organizationId, id, includeCancelled)!)
            .Where(item => item is not null)
            .ToArray();
    }

    public CalendarEventRecord UpdateEvent(CalendarEventRecord calendarEvent, DateTimeOffset writeTime)
    {
        ArgumentNullException.ThrowIfNull(calendarEvent);
        var organizationId = CalendarRules.RequireOrganization(calendarEvent.OrganizationId);
        var calendarId = CalendarValidation.RequireId(calendarEvent.CalendarId, "calendarId");
        var eventId = CalendarValidation.RequireId(calendarEvent.EventId, "eventId");
        UseOrganization(organizationId);
        using var transaction = _context.Database.BeginTransaction();
        var calendarEntity = _context.Calendars.AsNoTracking().SingleOrDefault(
            item => item.OrganizationId == organizationId && item.CalendarId == calendarId)
            ?? throw new CalendarNotFoundException("Calendar was not found.");
        var calendar = ToRecord(calendarEntity);
        if (calendar.Status != CalendarStatus.Active)
        {
            throw CalendarRules.Invalid("An archived calendar cannot be changed.");
        }

        var currentEntity = _context.Events.SingleOrDefault(
            item => item.OrganizationId == organizationId && item.EventId == eventId)
            ?? throw new CalendarNotFoundException("Event was not found.");
        var current = BuildEventRecord(currentEntity);
        if (current.Status == CalendarEventStatus.Cancelled)
        {
            throw new CalendarConflictException(
                "A cancelled event cannot be updated.",
                "calendar.event.cancelled");
        }

        var normalized = CalendarValidation.ValidateEventForWrite(calendarEvent, calendar, writeTime);
        if (normalized.Status == CalendarEventStatus.Cancelled)
        {
            throw CalendarRules.Invalid("Use CancelEvent to cancel an event.");
        }

        CalendarRules.RequireDirectoryEvent(normalized, _directory);
        if (!string.Equals(normalized.CalendarId, current.CalendarId, StringComparison.Ordinal))
        {
            throw CalendarRules.Invalid("An event cannot move to a different calendar.");
        }

        if (normalized.CreatedAt != current.CreatedAt)
        {
            throw CalendarRules.Invalid("createdAt cannot change.");
        }

        if (normalized.Version != current.Version + 1)
        {
            throw new CalendarConflictException(
                "The event version does not match the current version.",
                "calendar.event.version-conflict");
        }

        if (normalized.Sequence != current.Sequence + 1)
        {
            throw CalendarRules.Invalid("An event update must increment sequence by one.");
        }

        ApplyEvent(currentEntity, normalized);
        ReplaceEventChildren(normalized);
        SaveConflict(
            "The event changed since it was read.",
            "calendar.event.version-conflict");
        transaction.Commit();
        return normalized;
    }

    public CalendarEventRecord CancelEvent(
        string organizationId,
        string eventId,
        int expectedVersion,
        DateTimeOffset at)
    {
        organizationId = UseOrganization(organizationId);
        eventId = CalendarValidation.RequireId(eventId, "eventId");
        var cancelledAt = at.ToUniversalTime();
        using var transaction = _context.Database.BeginTransaction();
        var currentEntity = _context.Events.SingleOrDefault(
            item => item.OrganizationId == organizationId && item.EventId == eventId)
            ?? throw new CalendarNotFoundException("Event was not found.");
        var current = BuildEventRecord(currentEntity);
        if (current.Version != expectedVersion)
        {
            throw new CalendarConflictException(
                "The event version does not match the current version.",
                "calendar.event.version-conflict");
        }

        if (current.Status == CalendarEventStatus.Cancelled)
        {
            transaction.Commit();
            return current;
        }

        var calendarEntity = _context.Calendars.AsNoTracking().SingleOrDefault(
            item => item.OrganizationId == organizationId && item.CalendarId == current.CalendarId)
            ?? throw new CalendarNotFoundException("Calendar was not found.");
        var calendar = ToRecord(calendarEntity);
        if (calendar.Status != CalendarStatus.Active)
        {
            throw CalendarRules.Invalid("An archived calendar cannot be changed.");
        }

        var cancelled = CalendarValidation.ValidateEvent(current with
        {
            Status = CalendarEventStatus.Cancelled,
            CancelledAt = cancelledAt,
            Sequence = current.Sequence + 1,
            Version = current.Version + 1,
            UpdatedAt = cancelledAt,
        }, calendar);
        currentEntity.Status = CalendarRules.Token(cancelled.Status);
        currentEntity.CancelledAt = CalendarRules.Timestamp(cancelledAt);
        currentEntity.Sequence = cancelled.Sequence;
        currentEntity.Version = cancelled.Version;
        currentEntity.UpdatedAt = CalendarRules.Timestamp(cancelled.UpdatedAt);
        SaveConflict(
            "The event changed since it was read.",
            "calendar.event.version-conflict");
        transaction.Commit();
        return cancelled;
    }

    public void DeleteEventForRollback(string organizationId, string eventId)
    {
        organizationId = UseOrganization(organizationId);
        eventId = CalendarValidation.RequireId(eventId, "eventId");
        using var transaction = _context.Database.BeginTransaction();
        _context.Occurrences.Where(item => item.OrganizationId == organizationId
            && item.EventId == eventId).ExecuteDelete();
        _context.Participants.Where(item => item.OrganizationId == organizationId
            && item.EventId == eventId).ExecuteDelete();
        _context.Reminders.Where(item => item.OrganizationId == organizationId
            && item.EventId == eventId).ExecuteDelete();
        _context.Events.Where(item => item.OrganizationId == organizationId
            && item.EventId == eventId).ExecuteDelete();
        transaction.Commit();
    }

    public void RestoreEventForRollback(CalendarEventRecord calendarEvent)
    {
        ArgumentNullException.ThrowIfNull(calendarEvent);
        var organizationId = CalendarRules.RequireOrganization(calendarEvent.OrganizationId);
        var eventId = CalendarValidation.RequireId(calendarEvent.EventId, "eventId");
        UseOrganization(organizationId);
        using var transaction = _context.Database.BeginTransaction();
        var current = _context.Events.SingleOrDefault(
            item => item.OrganizationId == organizationId && item.EventId == eventId);
        if (current is not null)
        {
            ApplyEvent(current, calendarEvent);
            Save();
        }

        ReplaceEventChildren(calendarEvent);
        Save();
        transaction.Commit();
    }
}
