using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace StoryForge.Calendar;

public sealed partial class CalendarStore
{
    private const string EventColumns =
        """
        event_id, calendar_id, organization_id, organizer_user_id, title, description,
        location, meeting_url, visibility, status, all_day, start_at, end_at,
        start_date, end_date_exclusive, time_zone, recurrence_frequency,
        recurrence_interval, recurrence_by_day_json, recurrence_count,
        recurrence_until_kind, recurrence_until_value, sequence, version,
        created_at, updated_at, cancelled_at
        """;

    public CalendarEventRecord CreateEvent(
        CalendarEventRecord calendarEvent,
        DateTimeOffset writeTime)
    {
        ArgumentNullException.ThrowIfNull(calendarEvent);
        var organizationId = RequireOrganization(calendarEvent.OrganizationId);
        var calendarId = CalendarValidation.RequireId(calendarEvent.CalendarId, "calendarId");
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var calendar = ReadCalendar(connection, transaction, organizationId, calendarId)
                ?? throw new CalendarNotFoundException("Calendar was not found.");
            if (calendar.Status != CalendarStatus.Active)
            {
                throw Invalid("An archived calendar cannot be changed.");
            }

            var normalized = CalendarValidation.ValidateEventForWrite(
                calendarEvent,
                calendar,
                writeTime);
            if (normalized.Status == CalendarEventStatus.Cancelled)
            {
                throw Invalid("A new event cannot be cancelled.");
            }

            RequireDirectoryEvent(normalized);
            try
            {
                InsertEventRow(connection, transaction, normalized);
                ReplaceEventChildren(connection, transaction, normalized);
            }
            catch (SqliteException exception) when (IsUniqueViolation(exception))
            {
                throw new CalendarConflictException(
                    "An event with this id already exists.",
                    "calendar.event.id-conflict");
            }

            transaction.Commit();
            return normalized;
        }
    }

    public CalendarEventRecord? GetEvent(
        string organizationId,
        string eventId,
        bool includeCancelled = false)
    {
        organizationId = RequireOrganization(organizationId);
        eventId = CalendarValidation.RequireId(eventId, "eventId");
        lock (_gate)
        {
            using var connection = Open();
            return ReadEvent(connection, null, organizationId, eventId, includeCancelled);
        }
    }

    public IReadOnlyList<CalendarEventRecord> ListEvents(
        string organizationId,
        string? calendarId = null,
        bool includeCancelled = false,
        int limit = 200)
    {
        organizationId = RequireOrganization(organizationId);
        var bounded = Math.Clamp(limit, 1, 500);
        if (calendarId is not null)
        {
            calendarId = CalendarValidation.RequireId(calendarId, "calendarId");
        }

        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT event_id
                FROM platform_events
                WHERE organization_id = $organization
                  AND ($calendar IS NULL OR calendar_id = $calendar)
                  AND ($include_cancelled = 1 OR status <> 'cancelled')
                ORDER BY created_at, event_id
                LIMIT $limit;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$calendar", calendarId);
            Add(command, "$include_cancelled", includeCancelled ? 1 : 0);
            Add(command, "$limit", bounded);
            var ids = new List<string>();
            using (var reader = command.ExecuteReader())
            {
                while (reader.Read())
                {
                    ids.Add(reader.GetString(0));
                }
            }

            return ids
                .Select(id => ReadEvent(
                    connection,
                    null,
                    organizationId,
                    id,
                    includeCancelled)!)
                .ToArray();
        }
    }

    public CalendarEventRecord UpdateEvent(
        CalendarEventRecord calendarEvent,
        DateTimeOffset writeTime)
    {
        ArgumentNullException.ThrowIfNull(calendarEvent);
        var organizationId = RequireOrganization(calendarEvent.OrganizationId);
        var calendarId = CalendarValidation.RequireId(calendarEvent.CalendarId, "calendarId");
        var eventId = CalendarValidation.RequireId(calendarEvent.EventId, "eventId");
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var calendar = ReadCalendar(connection, transaction, organizationId, calendarId)
                ?? throw new CalendarNotFoundException("Calendar was not found.");
            if (calendar.Status != CalendarStatus.Active)
            {
                throw Invalid("An archived calendar cannot be changed.");
            }

            var current = ReadEvent(
                connection,
                transaction,
                organizationId,
                eventId,
                includeCancelled: true)
                ?? throw new CalendarNotFoundException("Event was not found.");
            if (current.Status == CalendarEventStatus.Cancelled)
            {
                throw new CalendarConflictException(
                    "A cancelled event cannot be updated.",
                    "calendar.event.cancelled");
            }

            var normalized = CalendarValidation.ValidateEventForWrite(
                calendarEvent,
                calendar,
                writeTime);
            if (normalized.Status == CalendarEventStatus.Cancelled)
            {
                throw Invalid("Use CancelEvent to cancel an event.");
            }

            RequireDirectoryEvent(normalized);
            if (!string.Equals(normalized.CalendarId, current.CalendarId, StringComparison.Ordinal))
            {
                throw Invalid("An event cannot move to a different calendar.");
            }

            if (normalized.CreatedAt != current.CreatedAt)
            {
                throw Invalid("createdAt cannot change.");
            }

            if (normalized.Version != current.Version + 1)
            {
                throw new CalendarConflictException(
                    "The event version does not match the current version.",
                    "calendar.event.version-conflict");
            }

            if (normalized.Sequence != current.Sequence + 1)
            {
                throw Invalid("An event update must increment sequence by one.");
            }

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
                      AND organization_id = $organization
                      AND version = $expected;
                    """;
                AddEventColumnParameters(update, normalized, includeCalendar: false);
                Add(update, "$expected", current.Version);
                if (update.ExecuteNonQuery() == 0)
                {
                    throw new CalendarConflictException(
                        "The event changed since it was read.",
                        "calendar.event.version-conflict");
                }
            }

            ReplaceEventChildren(connection, transaction, normalized);
            transaction.Commit();
            return normalized;
        }
    }

    public CalendarEventRecord CancelEvent(
        string organizationId,
        string eventId,
        int expectedVersion,
        DateTimeOffset at)
    {
        organizationId = RequireOrganization(organizationId);
        eventId = CalendarValidation.RequireId(eventId, "eventId");
        var cancelledAt = at.ToUniversalTime();
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var current = ReadEvent(
                connection,
                transaction,
                organizationId,
                eventId,
                includeCancelled: true)
                ?? throw new CalendarNotFoundException("Event was not found.");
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

            var calendar = ReadCalendar(
                connection,
                transaction,
                organizationId,
                current.CalendarId)
                ?? throw new CalendarNotFoundException("Calendar was not found.");
            if (calendar.Status != CalendarStatus.Active)
            {
                throw Invalid("An archived calendar cannot be changed.");
            }

            var cancelled = CalendarValidation.ValidateEvent(current with
            {
                Status = CalendarEventStatus.Cancelled,
                CancelledAt = cancelledAt,
                Sequence = current.Sequence + 1,
                Version = current.Version + 1,
                UpdatedAt = cancelledAt,
            }, calendar);
            using (var update = connection.CreateCommand())
            {
                update.Transaction = transaction;
                update.CommandText = """
                    UPDATE platform_events
                    SET status = 'cancelled',
                        cancelled_at = $cancelled,
                        sequence = $sequence,
                        version = $version,
                        updated_at = $updated
                    WHERE event_id = $event
                      AND organization_id = $organization
                      AND version = $expected;
                    """;
                Add(update, "$cancelled", Timestamp(cancelledAt));
                Add(update, "$sequence", cancelled.Sequence);
                Add(update, "$version", cancelled.Version);
                Add(update, "$updated", Timestamp(cancelled.UpdatedAt));
                Add(update, "$event", eventId);
                Add(update, "$organization", organizationId);
                Add(update, "$expected", expectedVersion);
                if (update.ExecuteNonQuery() == 0)
                {
                    throw new CalendarConflictException(
                        "The event changed since it was read.",
                        "calendar.event.version-conflict");
                }
            }

            transaction.Commit();
            return cancelled;
        }
    }

    private static CalendarEventRecord? ReadEvent(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId,
        string eventId,
        bool includeCancelled)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            SELECT {EventColumns}
            FROM platform_events
            WHERE organization_id = $organization AND event_id = $event;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$event", eventId);
        CalendarEventRecord? record = null;
        using (var reader = command.ExecuteReader())
        {
            if (reader.Read())
            {
                var status = ParseToken<CalendarEventStatus>(reader.GetString(9), "status");
                if (status == CalendarEventStatus.Cancelled && !includeCancelled)
                {
                    return null;
                }

                var allDay = reader.GetInt32(10) == 1;
                CalendarEventTime time;
                if (allDay)
                {
                    time = new CalendarEventTime.AllDay(
                        ParseDate(reader.GetString(13)),
                        ParseDate(reader.GetString(14)));
                }
                else
                {
                    time = new CalendarEventTime.Timed(
                        ParseTimestamp(reader.GetString(11)),
                        ParseTimestamp(reader.GetString(12)));
                }

                CalendarRecurrenceRule? recurrence = null;
                if (!reader.IsDBNull(16))
                {
                    CalendarRecurrenceUntil? until = null;
                    if (!reader.IsDBNull(20))
                    {
                        var kind = reader.GetString(20);
                        var value = reader.GetString(21);
                        until = kind == "local_date"
                            ? new CalendarRecurrenceUntil.LocalDate(ParseDate(value))
                            : kind == "utc_instant"
                                ? new CalendarRecurrenceUntil.UtcInstant(ParseTimestamp(value))
                                : throw Invalid("recurrence_until_kind contains an unsupported value.");
                    }

                    recurrence = new CalendarRecurrenceRule(
                        ParseToken<CalendarRecurrenceFrequency>(reader.GetString(16), "frequency"),
                        reader.GetInt32(17),
                        ParseWeekdays(reader.GetString(18)),
                        reader.IsDBNull(19) ? null : reader.GetInt32(19),
                        until);
                }

                record = new CalendarEventRecord(
                    reader.GetString(0),
                    reader.GetString(1),
                    reader.GetString(2),
                    reader.GetString(3),
                    reader.GetString(4),
                    reader.IsDBNull(5) ? null : reader.GetString(5),
                    reader.IsDBNull(6) ? null : reader.GetString(6),
                    reader.IsDBNull(7) ? null : reader.GetString(7),
                    ParseToken<CalendarEventVisibility>(reader.GetString(8), "visibility"),
                    status,
                    time,
                    reader.GetString(15),
                    recurrence,
                    [],
                    [],
                    [],
                    reader.GetInt32(22),
                    reader.GetInt32(23),
                    ParseTimestamp(reader.GetString(24)),
                    ParseTimestamp(reader.GetString(25)),
                    reader.IsDBNull(26) ? null : ParseTimestamp(reader.GetString(26)));
            }
        }

        if (record is null)
        {
            return null;
        }

        return record with
        {
            Exceptions = ReadOccurrenceExceptions(connection, transaction, organizationId, eventId),
            Participants = ReadParticipants(connection, transaction, organizationId, eventId),
            Reminders = ReadReminders(connection, transaction, organizationId, eventId),
        };
    }

    private static IReadOnlyList<CalendarOccurrenceException> ReadOccurrenceExceptions(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId,
        string eventId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT occurrence_key, action, replacement_all_day, replacement_start_at,
                   replacement_end_at, replacement_start_date, replacement_end_date_exclusive,
                   replacement_title, replacement_description, replacement_location,
                   replacement_meeting_url, replacement_reminders_json
            FROM platform_event_occurrences
            WHERE organization_id = $organization AND event_id = $event
            ORDER BY occurrence_key;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$event", eventId);
        using var reader = command.ExecuteReader();
        var rows = new List<CalendarOccurrenceException>();
        while (reader.Read())
        {
            CalendarEventTime? replacementTime = null;
            if (!reader.IsDBNull(2))
            {
                replacementTime = reader.GetInt32(2) == 1
                    ? new CalendarEventTime.AllDay(
                        ParseDate(reader.GetString(5)),
                        ParseDate(reader.GetString(6)))
                    : new CalendarEventTime.Timed(
                        ParseTimestamp(reader.GetString(3)),
                        ParseTimestamp(reader.GetString(4)));
            }

            rows.Add(new CalendarOccurrenceException(
                eventId,
                reader.GetString(0),
                ParseToken<CalendarOccurrenceExceptionAction>(reader.GetString(1), "action"),
                replacementTime,
                reader.IsDBNull(7) ? null : reader.GetString(7),
                reader.IsDBNull(8) ? null : reader.GetString(8),
                reader.IsDBNull(9) ? null : reader.GetString(9),
                reader.IsDBNull(10) ? null : reader.GetString(10),
                reader.IsDBNull(11)
                    ? null
                    : ParseReminders(reader.GetString(11))));
        }

        return rows;
    }

    private static IReadOnlyList<CalendarParticipant> ReadParticipants(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId,
        string eventId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT user_id, role, response
            FROM platform_event_participants
            WHERE organization_id = $organization AND event_id = $event
            ORDER BY user_id;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$event", eventId);
        using var reader = command.ExecuteReader();
        var rows = new List<CalendarParticipant>();
        while (reader.Read())
        {
            rows.Add(new CalendarParticipant(
                reader.GetString(0),
                ParseToken<CalendarParticipantRole>(reader.GetString(1), "role"),
                ParseToken<CalendarParticipantResponse>(reader.GetString(2), "response")));
        }

        return rows;
    }

    private static IReadOnlyList<CalendarReminder> ReadReminders(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId,
        string eventId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT minutes_before_start
            FROM platform_event_reminders
            WHERE organization_id = $organization AND event_id = $event
            ORDER BY minutes_before_start;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$event", eventId);
        using var reader = command.ExecuteReader();
        var rows = new List<CalendarReminder>();
        while (reader.Read())
        {
            rows.Add(new CalendarReminder(reader.GetInt32(0)));
        }

        return rows;
    }

    private static string SerializeWeekdays(IReadOnlyList<DayOfWeek> days) =>
        JsonSerializer.Serialize(days.Select(day => day.ToString()).ToArray());

    private static IReadOnlyList<DayOfWeek> ParseWeekdays(string json)
    {
        try
        {
            var names = JsonSerializer.Deserialize<string[]>(json) ?? [];
            return names
                .Select(name => Enum.TryParse<DayOfWeek>(name, ignoreCase: true, out var day)
                    && Enum.IsDefined(day)
                        ? day
                        : throw Invalid("recurrence_by_day_json contains an unsupported weekday."))
                .ToArray();
        }
        catch (JsonException exception)
        {
            throw Invalid("recurrence_by_day_json is not valid JSON.", exception);
        }
    }

    private static string? SerializeReminders(IReadOnlyList<CalendarReminder>? reminders) =>
        reminders is null
            ? null
            : JsonSerializer.Serialize(
                reminders.Select(reminder => reminder.MinutesBeforeStart).ToArray());

    private static IReadOnlyList<CalendarReminder> ParseReminders(string json)
    {
        try
        {
            var minutes = JsonSerializer.Deserialize<int[]>(json) ?? [];
            return minutes
                .Select(value => new CalendarReminder(value))
                .ToArray();
        }
        catch (JsonException exception)
        {
            throw Invalid("replacement_reminders_json is not valid JSON.", exception);
        }
    }
}
