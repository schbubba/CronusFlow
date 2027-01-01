using Microsoft.Data.Sqlite;
using CronusFlow.Calendar;

namespace CronusFlow.Tests;

/// <summary>Focused coverage for event persistence and rollback partials.</summary>
public sealed class CalendarStoreEventsMaintenanceTests
{
    private static readonly DateTimeOffset BaseTime = CalendarTestSupport.BaseTime;

    [Fact]
    public void Event_persistence_and_restore_rollback_preserve_columns_and_children()
    {
        using var temp = new TempDirectory();
        var store = new CalendarStore(Path.Combine(temp.Path, "calendar.db"));
        const string organizationId = "org_events_maintenance";
        var calendar = store.CreateCalendar(
            CalendarTestSupport.SharedCalendar(
                organizationId: organizationId,
                calendarId: "cal_events_maintenance"));
        var start = new DateTimeOffset(2026, 3, 1, 9, 0, 0, TimeSpan.Zero);
        var rule = new CalendarRecurrenceRule(
            CalendarRecurrenceFrequency.Daily,
            1,
            [],
            4,
            null);
        var exceptions = new[]
        {
            new CalendarOccurrenceException(
                "cevt_maint",
                "20260302T090000",
                CalendarOccurrenceExceptionAction.Modified,
                new CalendarEventTime.Timed(
                    new DateTimeOffset(2026, 3, 2, 14, 0, 0, TimeSpan.Zero),
                    new DateTimeOffset(2026, 3, 2, 15, 0, 0, TimeSpan.Zero)),
                Title: "Moved occurrence",
                Reminders: [new CalendarReminder(15)]),
        };
        var participants = new[]
        {
            new CalendarParticipant(
                "user_owner",
                CalendarParticipantRole.Organizer,
                CalendarParticipantResponse.Accepted),
        };
        var reminders = new[] { new CalendarReminder(10), new CalendarReminder(0) };
        var original = store.CreateEvent(
            CalendarTestSupport.EventRecord(
                calendar,
                eventId: "cevt_maint",
                title: "Daily series",
                time: new CalendarEventTime.Timed(start, start.AddHours(1)),
                recurrence: rule,
                exceptions: exceptions,
                participants: participants,
                reminders: reminders),
            BaseTime);

        var updateTime = BaseTime.AddDays(1);
        var updated = store.UpdateEvent(
            original with
            {
                Title = "Updated series",
                Exceptions = [],
                Participants = participants,
                Reminders = [new CalendarReminder(5)],
                Sequence = 1,
                Version = 2,
                UpdatedAt = updateTime,
            },
            updateTime);
        Assert.Equal("Updated series", updated.Title);

        store.RestoreEventForRollback(original);
        var restored = store.GetEvent(organizationId, original.EventId)!;
        Assert.Equal(original.Title, restored.Title);
        Assert.Equal(original.Time, restored.Time);
        Assert.Equal(original.Recurrence, restored.Recurrence);
        Assert.Equal(original.Sequence, restored.Sequence);
        Assert.Equal(original.Version, restored.Version);
        Assert.Equal(original.CreatedAt, restored.CreatedAt);
        Assert.Equal(original.UpdatedAt, restored.UpdatedAt);
        Assert.Equal(original.Participants, restored.Participants);
        Assert.Equal(original.Reminders, restored.Reminders);
        var restoredException = Assert.Single(restored.Exceptions);
        Assert.Equal("20260302T090000", restoredException.OccurrenceKey);
        Assert.Equal(CalendarOccurrenceExceptionAction.Modified, restoredException.Action);
        Assert.Equal("Moved occurrence", restoredException.Title);
        Assert.Equal(
            [15],
            restoredException.Reminders!.Select(item => item.MinutesBeforeStart));
    }

    [Fact]
    public void Delete_event_rollback_removes_only_the_scoped_event_and_children()
    {
        using var temp = new TempDirectory();
        var path = Path.Combine(temp.Path, "calendar.db");
        var store = new CalendarStore(path);
        const string organizationId = "org_rollback_delete";
        var calendar = store.CreateCalendar(
            CalendarTestSupport.SharedCalendar(
                organizationId: organizationId,
                calendarId: "cal_rollback_delete"));
        var participants = new[]
        {
            new CalendarParticipant(
                "user_owner",
                CalendarParticipantRole.Organizer,
                CalendarParticipantResponse.Accepted),
        };
        var reminders = new[] { new CalendarReminder(10) };
        _ = store.CreateEvent(
            CalendarTestSupport.EventRecord(
                calendar,
                eventId: "cevt_remove",
                participants: participants,
                reminders: reminders),
            BaseTime);
        _ = store.CreateEvent(
            CalendarTestSupport.EventRecord(
                calendar,
                eventId: "cevt_keep",
                participants: participants,
                reminders: reminders),
            BaseTime);

        store.DeleteEventForRollback(organizationId, "cevt_remove");

        Assert.Null(store.GetEvent(organizationId, "cevt_remove", includeCancelled: true));
        Assert.NotNull(store.GetEvent(organizationId, "cevt_keep"));
        Assert.Equal(
            ["cevt_keep"],
            store.ListEvents(organizationId, includeCancelled: true).Select(item => item.EventId));
        Assert.Equal(0, CountRows(path, "platform_event_participants", "cevt_remove"));
        Assert.Equal(0, CountRows(path, "platform_event_reminders", "cevt_remove"));
        Assert.Equal(0, CountRows(path, "platform_event_occurrences", "cevt_remove"));
        Assert.Equal(1, CountRows(path, "platform_event_participants", "cevt_keep"));
        Assert.Equal(1, CountRows(path, "platform_event_reminders", "cevt_keep"));
    }

    private static long CountRows(string path, string table, string eventId)
    {
        using var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = path,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false,
            }.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT COUNT(*) FROM {table} WHERE event_id = $event;";
        command.Parameters.AddWithValue("$event", eventId);
        return Convert.ToInt64(command.ExecuteScalar());
    }

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "cronusflow-calendar-events-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            SqliteConnection.ClearAllPools();
            try
            {
                Directory.Delete(Path, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}
