using Microsoft.Data.Sqlite;

namespace StoryForge.Calendar;

public sealed partial class CalendarStore
{
    public void DeleteEventForRollback(string organizationId, string eventId)
    {
        organizationId = RequireOrganization(organizationId);
        eventId = CalendarValidation.RequireId(eventId, "eventId");
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            foreach (var table in new[]
                     {
                         "platform_event_occurrences",
                         "platform_event_participants",
                         "platform_event_reminders",
                     })
            {
                using var deleteChildren = connection.CreateCommand();
                deleteChildren.Transaction = transaction;
                deleteChildren.CommandText =
                    $"DELETE FROM {table} WHERE organization_id = $organization AND event_id = $event;";
                Add(deleteChildren, "$organization", organizationId);
                Add(deleteChildren, "$event", eventId);
                deleteChildren.ExecuteNonQuery();
            }

            using var delete = connection.CreateCommand();
            delete.Transaction = transaction;
            delete.CommandText = """
                DELETE FROM platform_events
                WHERE organization_id = $organization AND event_id = $event;
                """;
            Add(delete, "$organization", organizationId);
            Add(delete, "$event", eventId);
            delete.ExecuteNonQuery();
            transaction.Commit();
        }
    }

    public void RestoreEventForRollback(CalendarEventRecord calendarEvent)
    {
        ArgumentNullException.ThrowIfNull(calendarEvent);
        var organizationId = RequireOrganization(calendarEvent.OrganizationId);
        var eventId = CalendarValidation.RequireId(calendarEvent.EventId, "eventId");
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            using (var update = connection.CreateCommand())
            {
                update.Transaction = transaction;
                update.CommandText = """
                    UPDATE platform_events
                    SET organizer_user_id = $organizer,
                        title = $title,
                        description = $description,
                        location = $location,
                        meeting_url = $meeting_url,
                        visibility = $visibility,
                        status = $status,
                        all_day = $all_day,
                        start_at = $start_at,
                        end_at = $end_at,
                        start_date = $start_date,
                        end_date_exclusive = $end_date,
                        time_zone = $time_zone,
                        recurrence_frequency = $frequency,
                        recurrence_interval = $interval,
                        recurrence_by_day_json = $by_day,
                        recurrence_count = $count,
                        recurrence_until_kind = $until_kind,
                        recurrence_until_value = $until_value,
                        sequence = $sequence,
                        version = $version,
                        updated_at = $updated,
                        cancelled_at = $cancelled_at
                    WHERE event_id = $event
                      AND organization_id = $organization;
                    """;
                AddEventColumnParameters(update, calendarEvent, includeCalendar: false);
                update.ExecuteNonQuery();
            }

            ReplaceEventChildren(connection, transaction, calendarEvent);
            transaction.Commit();
        }
    }

    private static void InsertEventRow(
        SqliteConnection connection,
        SqliteTransaction transaction,
        CalendarEventRecord calendarEvent)
    {
        using var insert = connection.CreateCommand();
        insert.Transaction = transaction;
        insert.CommandText = """
            INSERT INTO platform_events (
                event_id, calendar_id, organization_id, organizer_user_id, title,
                description, location, meeting_url, visibility, status, all_day,
                start_at, end_at, start_date, end_date_exclusive, time_zone,
                recurrence_frequency, recurrence_interval, recurrence_by_day_json,
                recurrence_count, recurrence_until_kind, recurrence_until_value,
                sequence, version, created_at, updated_at, cancelled_at)
            VALUES (
                $event, $calendar, $organization, $organizer, $title,
                $description, $location, $meeting_url, $visibility, $status, $all_day,
                $start_at, $end_at, $start_date, $end_date, $time_zone,
                $frequency, $interval, $by_day, $count, $until_kind, $until_value,
                $sequence, $version, $created, $updated, $cancelled_at);
            """;
        AddEventColumnParameters(insert, calendarEvent);
        insert.ExecuteNonQuery();
    }

    private static void AddEventColumnParameters(
        SqliteCommand command,
        CalendarEventRecord calendarEvent,
        bool includeCalendar = true)
    {
        Add(command, "$event", calendarEvent.EventId);
        if (includeCalendar)
        {
            Add(command, "$calendar", calendarEvent.CalendarId);
        }

        Add(command, "$organization", calendarEvent.OrganizationId);
        Add(command, "$organizer", calendarEvent.OrganizerUserId);
        Add(command, "$title", calendarEvent.Title);
        Add(command, "$description", calendarEvent.Description);
        Add(command, "$location", calendarEvent.Location);
        Add(command, "$meeting_url", calendarEvent.MeetingUrl);
        Add(command, "$visibility", Token(calendarEvent.Visibility));
        Add(command, "$status", Token(calendarEvent.Status));
        var allDay = calendarEvent.Time is CalendarEventTime.AllDay;
        Add(command, "$all_day", allDay ? 1 : 0);
        if (calendarEvent.Time is CalendarEventTime.Timed timed)
        {
            Add(command, "$start_at", Timestamp(timed.StartAt));
            Add(command, "$end_at", Timestamp(timed.EndAt));
            Add(command, "$start_date", null);
            Add(command, "$end_date", null);
        }
        else
        {
            var date = (CalendarEventTime.AllDay)calendarEvent.Time;
            Add(command, "$start_at", null);
            Add(command, "$end_at", null);
            Add(command, "$start_date", DateText(date.StartDate));
            Add(command, "$end_date", DateText(date.EndDateExclusive));
        }

        Add(command, "$time_zone", calendarEvent.TimeZone);
        if (calendarEvent.Recurrence is { } rule)
        {
            Add(command, "$frequency", Token(rule.Frequency));
            Add(command, "$interval", rule.Interval);
            Add(command, "$by_day", SerializeWeekdays(rule.ByDay));
            Add(command, "$count", rule.Count);
            if (rule.Until is CalendarRecurrenceUntil.LocalDate localDate)
            {
                Add(command, "$until_kind", "local_date");
                Add(command, "$until_value", DateText(localDate.Date));
            }
            else if (rule.Until is CalendarRecurrenceUntil.UtcInstant instant)
            {
                Add(command, "$until_kind", "utc_instant");
                Add(command, "$until_value", Timestamp(instant.Utc));
            }
            else
            {
                Add(command, "$until_kind", null);
                Add(command, "$until_value", null);
            }
        }
        else
        {
            Add(command, "$frequency", null);
            Add(command, "$interval", null);
            Add(command, "$by_day", "[]");
            Add(command, "$count", null);
            Add(command, "$until_kind", null);
            Add(command, "$until_value", null);
        }

        Add(command, "$sequence", calendarEvent.Sequence);
        Add(command, "$version", calendarEvent.Version);
        Add(command, "$created", Timestamp(calendarEvent.CreatedAt));
        Add(command, "$updated", Timestamp(calendarEvent.UpdatedAt));
        Add(command, "$cancelled_at",
            calendarEvent.CancelledAt is null ? null : Timestamp(calendarEvent.CancelledAt.Value));
    }

    private static void ReplaceEventChildren(
        SqliteConnection connection,
        SqliteTransaction transaction,
        CalendarEventRecord calendarEvent)
    {
        foreach (var table in new[]
                 {
                     "platform_event_occurrences",
                     "platform_event_participants",
                     "platform_event_reminders",
                 })
        {
            using var delete = connection.CreateCommand();
            delete.Transaction = transaction;
            delete.CommandText =
                $"DELETE FROM {table} WHERE organization_id = $organization AND event_id = $event;";
            Add(delete, "$organization", calendarEvent.OrganizationId);
            Add(delete, "$event", calendarEvent.EventId);
            delete.ExecuteNonQuery();
        }

        foreach (var exception in calendarEvent.Exceptions)
        {
            using var insert = connection.CreateCommand();
            insert.Transaction = transaction;
            insert.CommandText = """
                INSERT INTO platform_event_occurrences (
                    occurrence_id, event_id, organization_id, occurrence_key, action,
                    replacement_all_day, replacement_start_at, replacement_end_at,
                    replacement_start_date, replacement_end_date_exclusive,
                    replacement_title, replacement_description, replacement_location,
                    replacement_meeting_url, replacement_reminders_json, version,
                    created_at, updated_at)
                VALUES (
                    $id, $event, $organization, $key, $action,
                    $all_day, $start_at, $end_at, $start_date, $end_date,
                    $title, $description, $location, $meeting_url, $reminders, $version,
                    $created, $updated);
                """;
            Add(insert, "$id", CalendarIds.NewOccurrence());
            Add(insert, "$event", calendarEvent.EventId);
            Add(insert, "$organization", calendarEvent.OrganizationId);
            Add(insert, "$key", exception.OccurrenceKey);
            Add(insert, "$action", Token(exception.Action));
            if (exception.ReplacementTime is CalendarEventTime.Timed timed)
            {
                Add(insert, "$all_day", 0);
                Add(insert, "$start_at", Timestamp(timed.StartAt));
                Add(insert, "$end_at", Timestamp(timed.EndAt));
                Add(insert, "$start_date", null);
                Add(insert, "$end_date", null);
            }
            else if (exception.ReplacementTime is CalendarEventTime.AllDay date)
            {
                Add(insert, "$all_day", 1);
                Add(insert, "$start_at", null);
                Add(insert, "$end_at", null);
                Add(insert, "$start_date", DateText(date.StartDate));
                Add(insert, "$end_date", DateText(date.EndDateExclusive));
            }
            else
            {
                Add(insert, "$all_day", null);
                Add(insert, "$start_at", null);
                Add(insert, "$end_at", null);
                Add(insert, "$start_date", null);
                Add(insert, "$end_date", null);
            }

            Add(insert, "$title", exception.Title);
            Add(insert, "$description", exception.Description);
            Add(insert, "$location", exception.Location);
            Add(insert, "$meeting_url", exception.MeetingUrl);
            Add(insert, "$reminders", SerializeReminders(exception.Reminders));
            Add(insert, "$version", calendarEvent.Version);
            Add(insert, "$created", Timestamp(calendarEvent.CreatedAt));
            Add(insert, "$updated", Timestamp(calendarEvent.UpdatedAt));
            insert.ExecuteNonQuery();
        }

        foreach (var participant in calendarEvent.Participants)
        {
            using var insert = connection.CreateCommand();
            insert.Transaction = transaction;
            insert.CommandText = """
                INSERT INTO platform_event_participants (
                    event_id, organization_id, user_id, role, response, created_at, updated_at)
                VALUES ($event, $organization, $user, $role, $response, $created, $updated);
                """;
            Add(insert, "$event", calendarEvent.EventId);
            Add(insert, "$organization", calendarEvent.OrganizationId);
            Add(insert, "$user", participant.UserId);
            Add(insert, "$role", Token(participant.Role));
            Add(insert, "$response", Token(participant.Response));
            Add(insert, "$created", Timestamp(calendarEvent.CreatedAt));
            Add(insert, "$updated", Timestamp(calendarEvent.UpdatedAt));
            insert.ExecuteNonQuery();
        }

        foreach (var reminder in calendarEvent.Reminders)
        {
            using var insert = connection.CreateCommand();
            insert.Transaction = transaction;
            insert.CommandText = """
                INSERT INTO platform_event_reminders (
                    event_id, organization_id, minutes_before_start, display_method, created_at)
                VALUES ($event, $organization, $minutes, 'display', $created);
                """;
            Add(insert, "$event", calendarEvent.EventId);
            Add(insert, "$organization", calendarEvent.OrganizationId);
            Add(insert, "$minutes", reminder.MinutesBeforeStart);
            Add(insert, "$created", Timestamp(calendarEvent.CreatedAt));
            insert.ExecuteNonQuery();
        }
    }
}
