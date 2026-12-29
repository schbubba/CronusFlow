namespace StoryForge.Calendar;

public sealed record CalendarMigrationRecord(
    int Version,
    string Name,
    DateTimeOffset AppliedAt);

public sealed record CalendarEventRangeResult(
    IReadOnlyList<CalendarEventRecord> Events,
    bool Truncated);

/// <summary>
/// EF-free synchronous compatibility contract for the calendar persistence port.
/// No EF Core or provider type appears in these contracts.
/// </summary>
public interface ICalendarStore :
    ICalendarAdministrationRepository,
    ICalendarCalendarsRepository,
    ICalendarEventsRepository,
    ICalendarFeedsRepository,
    ICalendarSyncRepository,
    ICalendarReadQueries
{
}

public interface ICalendarAdministrationRepository
{
    string DatabasePath { get; }
    int SchemaVersion { get; }
    void Initialize();
    IReadOnlyList<CalendarMigrationRecord> AppliedMigrations();
    int PurgeOrganization(string organizationId);
    int PurgeAllData();
    CalendarRetentionPurgeResult PurgeRetention(DateTimeOffset now);
}

public interface ICalendarCalendarsRepository
{
    CalendarRecord CreateCalendar(CalendarRecord calendar);
    CalendarRecord? GetCalendar(string organizationId, string calendarId);
    IReadOnlyList<CalendarRecord> ListCalendars(
        string organizationId,
        CalendarScope? scope = null,
        CalendarStatus? status = null,
        int limit = 200);
    CalendarRecord UpdateCalendar(CalendarRecord calendar);
    CalendarRecord ArchiveCalendar(
        string organizationId,
        string calendarId,
        int expectedVersion,
        DateTimeOffset at,
        Action? beforeCommit = null);
    CalendarRecord UnarchiveCalendar(
        string organizationId,
        string calendarId,
        int expectedVersion,
        DateTimeOffset at);
    bool DeleteCalendar(
        string organizationId,
        string calendarId,
        DateTimeOffset at,
        Action? beforeCommit = null);
}

public interface ICalendarEventsRepository
{
    CalendarEventRecord CreateEvent(CalendarEventRecord calendarEvent, DateTimeOffset writeTime);
    CalendarEventRecord? GetEvent(string organizationId, string eventId, bool includeCancelled = false);
    IReadOnlyList<CalendarEventRecord> ListEvents(
        string organizationId,
        string? calendarId = null,
        bool includeCancelled = false,
        int limit = 200);
    CalendarEventRecord UpdateEvent(CalendarEventRecord calendarEvent, DateTimeOffset writeTime);
    CalendarEventRecord CancelEvent(
        string organizationId,
        string eventId,
        int expectedVersion,
        DateTimeOffset at);
    void DeleteEventForRollback(string organizationId, string eventId);
    void RestoreEventForRollback(CalendarEventRecord calendarEvent);
}

public interface ICalendarFeedsRepository
{
    CalendarFeedRecord CreateFeed(CalendarFeedRecord feed);
    CalendarFeedRecord? GetFeed(string organizationId, string feedId);
    IReadOnlyList<CalendarFeedRecord> ListFeeds(
        string organizationId,
        string? calendarId = null,
        CalendarFeedStatus? status = null,
        int limit = 200);
    CalendarFeedRecord RevokeFeed(
        string organizationId,
        string feedId,
        int expectedVersion,
        DateTimeOffset at);
    CalendarFeedRecord? GetFeedByTokenSelector(string? tokenSelector);
    CalendarFeedRecord UpdateFeedSelection(
        string organizationId,
        string feedId,
        string fieldSelectionJson,
        bool rotate,
        string? tokenSelector,
        string? tokenHash,
        int expectedVersion,
        DateTimeOffset at);
    CalendarFeedRecord RotateFeed(
        string organizationId,
        string feedId,
        string tokenSelector,
        string tokenHash,
        int expectedVersion,
        DateTimeOffset at);
    CalendarFeedRecord? RestoreFeedForRollback(CalendarFeedRecord feed);
    CalendarConnectionRecord CreateConnection(CalendarConnectionRecord connectionRecord);
    CalendarConnectionRecord? GetConnection(string organizationId, string connectionId);
    IReadOnlyList<CalendarConnectionRecord> ListConnections(
        string organizationId,
        CalendarConnectionStatus? status = null,
        int limit = 200);
    CalendarConnectionRecord RevokeConnection(
        string organizationId,
        string connectionId,
        int expectedVersion,
        DateTimeOffset at);
    CalendarConnectionRecord UpdateConnection(
        CalendarConnectionRecord connection,
        int expectedVersion,
        DateTimeOffset at);
    CalendarConnectionRecord RestoreConnectionForRollback(CalendarConnectionRecord connection);
}

public interface ICalendarSyncRepository
{
    CalendarSyncBindingRecord CreateBinding(CalendarSyncBindingRecord binding);
    CalendarSyncBindingRecord? GetBinding(string organizationId, string bindingId);
    IReadOnlyList<CalendarSyncBindingRecord> ListBindings(
        string organizationId,
        string? calendarId = null,
        int limit = 200);
    bool DeleteBinding(string organizationId, string bindingId);
    IReadOnlyList<CalendarSyncBindingRecord> ListBindingsForConnection(
        string organizationId,
        string connectionId,
        int limit = 200);
    CalendarSyncBindingRecord UpdateBinding(
        CalendarSyncBindingRecord binding,
        int expectedVersion,
        DateTimeOffset at);
    CalendarSyncBindingRecord RestoreBindingForRollback(CalendarSyncBindingRecord binding);
    CalendarSyncMappingRecord CreateMapping(CalendarSyncMappingRecord mapping);
    CalendarSyncMappingRecord? GetMapping(string organizationId, string mappingId);
    IReadOnlyList<CalendarSyncMappingRecord> ListMappings(
        string organizationId,
        string? bindingId = null,
        int limit = 200);
    CalendarSyncMappingRecord SetMappingTombstone(
        string organizationId,
        string mappingId,
        bool local,
        DateTimeOffset at);
    CalendarSyncMappingRecord? GetMappingForEvent(
        string organizationId,
        string bindingId,
        string eventId);
    CalendarSyncMappingRecord? GetMappingByExternalEvent(
        string organizationId,
        string bindingId,
        string externalEventId);
    CalendarSyncMappingRecord UpdateMapping(
        CalendarSyncMappingRecord mapping,
        DateTimeOffset expectedUpdatedAt);
    CalendarSyncConflictRecord CreateConflict(CalendarSyncConflictRecord conflict);
    CalendarSyncConflictRecord? GetConflict(string organizationId, string conflictId);
    IReadOnlyList<CalendarSyncConflictRecord> ListConflicts(
        string organizationId,
        CalendarSyncConflictState? state = null,
        int limit = 200);
    CalendarSyncConflictRecord ResolveConflict(
        string organizationId,
        string conflictId,
        CalendarSyncConflictState resolution,
        int expectedVersion,
        DateTimeOffset at);
    CalendarSyncOutboxRecord EnqueueOutbox(CalendarSyncOutboxRecord outbox);
    CalendarSyncOutboxRecord? GetOutbox(string organizationId, string outboxId);
    IReadOnlyList<CalendarSyncOutboxRecord> ListOutbox(
        string organizationId,
        CalendarSyncOutboxStatus? status = null,
        int limit = 200);
    IReadOnlyList<CalendarSyncOutboxRecord> ClaimDueOutbox(
        string leaseOwner,
        DateTimeOffset now,
        TimeSpan leaseDuration,
        int limit = 20,
        string? organizationId = null,
        string? connectionId = null);
    CalendarSyncOutboxRecord? CompleteOutbox(
        string organizationId,
        string outboxId,
        string leaseOwner,
        string? externalEventId,
        DateTimeOffset now);
    CalendarSyncOutboxRecord? FailOutbox(
        string organizationId,
        string outboxId,
        string leaseOwner,
        string? errorCode,
        DateTimeOffset? nextAttemptAt,
        DateTimeOffset now);
    CalendarSyncOutboxRecord? MarkOutboxUnknown(
        string organizationId,
        string outboxId,
        string leaseOwner,
        string? errorCode,
        DateTimeOffset now);
    int StopOutboxForConnection(
        string organizationId,
        string connectionId,
        string? errorCode,
        DateTimeOffset now);
    CalendarSyncOutboxRecord? ResolveUnknownOutbox(
        string organizationId,
        string outboxId,
        bool succeeded,
        string? externalEventId,
        string? errorCode,
        DateTimeOffset? nextAttemptAt,
        DateTimeOffset now);
}

public interface ICalendarReadQueries
{
    CalendarEventRangeResult QueryEventsForRange(
        string organizationId,
        IReadOnlyList<string> calendarIds,
        DateTimeOffset fromInclusive,
        DateTimeOffset toExclusive,
        bool includeCancelled = false,
        int limit = 2000);
}

public interface ICalendarTransactionRunner
{
    Task<T> ExecuteAsync<T>(
        Func<CancellationToken, Task<T>> operation,
        CancellationToken cancellationToken);
}
