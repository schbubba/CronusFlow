using StoryForge.Calendar.Data;
using StoryForge.Data;

namespace StoryForge.Calendar;

/// <summary>
/// EF Core-backed compatibility facade for existing calendar callers. Each
/// operation opens a fresh scoped context and delegates to <see cref="CalendarRepository"/>.
/// </summary>
public sealed class CalendarStore : ICalendarStore
{
    private readonly string _databasePath;
    private readonly ICalendarDirectoryPort? _directory;
    private readonly TrustedDataScopeSource _trustedScopes;
    private readonly object _gate = new();

    public CalendarStore(
        string databasePath,
        ICalendarDirectoryPort? directory = null,
        bool ensureMigrated = true)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        _directory = directory;
        DatabasePath = Path.GetFullPath(databasePath);
        _databasePath = DatabasePath;
        Directory.CreateDirectory(Path.GetDirectoryName(DatabasePath)!);
        _trustedScopes = CalendarModuleDatabase.CreateHostTrustedScopeSource();
        if (ensureMigrated)
        {
            Initialize();
        }
    }

    public string DatabasePath { get; }

    public int SchemaVersion => CalendarModuleDatabase.LegacySchemaVersion;

    public void Initialize()
    {
        var directory = Path.GetDirectoryName(DatabasePath)!;
        var coordinator = new StoryForgeMigrationCoordinator(
            new StoryForgeDataOptions(StoryForgeDataProvider.Sqlite, directory));
        coordinator.MigrateAsync(
                [CalendarModuleDatabase.CreateDescriptor()],
                CancellationToken.None)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult();
        CalendarRules.RestrictFile(DatabasePath);
    }

    private T Read<T>(Func<CalendarRepository, T> action)
    {
        lock (_gate)
        {
            using var context = CalendarModuleDatabase.CreateDbContext(_databasePath);
            return action(new CalendarRepository(context, _directory, _trustedScopes));
        }
    }

    public IReadOnlyList<CalendarMigrationRecord> AppliedMigrations() =>
        Read(repository => repository.AppliedMigrations());

    public int PurgeOrganization(string organizationId) =>
        Read(repository => repository.PurgeOrganization(organizationId));

    public int PurgeAllData() =>
        Read(repository => repository.PurgeAllData());

    public CalendarRetentionPurgeResult PurgeRetention(DateTimeOffset now) =>
        Read(repository => repository.PurgeRetention(now));

    public CalendarRecord CreateCalendar(CalendarRecord calendar) =>
        Read(repository => repository.CreateCalendar(calendar));

    public CalendarRecord? GetCalendar(string organizationId, string calendarId) =>
        Read(repository => repository.GetCalendar(organizationId, calendarId));

    public IReadOnlyList<CalendarRecord> ListCalendars(
        string organizationId,
        CalendarScope? scope = null,
        CalendarStatus? status = null,
        int limit = 200) =>
        Read(repository => repository.ListCalendars(organizationId, scope, status, limit));

    public CalendarRecord UpdateCalendar(CalendarRecord calendar) =>
        Read(repository => repository.UpdateCalendar(calendar));

    public CalendarRecord ArchiveCalendar(
        string organizationId,
        string calendarId,
        int expectedVersion,
        DateTimeOffset at,
        Action? beforeCommit = null) =>
        Read(repository => repository.ArchiveCalendar(
            organizationId, calendarId, expectedVersion, at, beforeCommit));

    public CalendarRecord UnarchiveCalendar(
        string organizationId,
        string calendarId,
        int expectedVersion,
        DateTimeOffset at) =>
        Read(repository => repository.UnarchiveCalendar(
            organizationId, calendarId, expectedVersion, at));

    public bool DeleteCalendar(
        string organizationId,
        string calendarId,
        DateTimeOffset at,
        Action? beforeCommit = null) =>
        Read(repository => repository.DeleteCalendar(
            organizationId, calendarId, at, beforeCommit));

    public CalendarEventRecord CreateEvent(CalendarEventRecord calendarEvent, DateTimeOffset writeTime) =>
        Read(repository => repository.CreateEvent(calendarEvent, writeTime));

    public CalendarEventRecord? GetEvent(
        string organizationId,
        string eventId,
        bool includeCancelled = false) =>
        Read(repository => repository.GetEvent(organizationId, eventId, includeCancelled));

    public IReadOnlyList<CalendarEventRecord> ListEvents(
        string organizationId,
        string? calendarId = null,
        bool includeCancelled = false,
        int limit = 200) =>
        Read(repository => repository.ListEvents(
            organizationId, calendarId, includeCancelled, limit));

    public CalendarEventRecord UpdateEvent(CalendarEventRecord calendarEvent, DateTimeOffset writeTime) =>
        Read(repository => repository.UpdateEvent(calendarEvent, writeTime));

    public CalendarEventRecord CancelEvent(
        string organizationId,
        string eventId,
        int expectedVersion,
        DateTimeOffset at) =>
        Read(repository => repository.CancelEvent(organizationId, eventId, expectedVersion, at));

    public void DeleteEventForRollback(string organizationId, string eventId) =>
        Read(repository =>
        {
            repository.DeleteEventForRollback(organizationId, eventId);
            return true;
        });

    public void RestoreEventForRollback(CalendarEventRecord calendarEvent) =>
        Read(repository =>
        {
            repository.RestoreEventForRollback(calendarEvent);
            return true;
        });

    public CalendarEventRangeResult QueryEventsForRange(
        string organizationId,
        IReadOnlyList<string> calendarIds,
        DateTimeOffset fromInclusive,
        DateTimeOffset toExclusive,
        bool includeCancelled = false,
        int limit = 2000) =>
        Read(repository => repository.QueryEventsForRange(
            organizationId, calendarIds, fromInclusive, toExclusive, includeCancelled, limit));

    public CalendarFeedRecord CreateFeed(CalendarFeedRecord feed) =>
        Read(repository => repository.CreateFeed(feed));

    public CalendarFeedRecord? GetFeed(string organizationId, string feedId) =>
        Read(repository => repository.GetFeed(organizationId, feedId));

    public IReadOnlyList<CalendarFeedRecord> ListFeeds(
        string organizationId,
        string? calendarId = null,
        CalendarFeedStatus? status = null,
        int limit = 200) =>
        Read(repository => repository.ListFeeds(organizationId, calendarId, status, limit));

    public CalendarFeedRecord RevokeFeed(
        string organizationId,
        string feedId,
        int expectedVersion,
        DateTimeOffset at) =>
        Read(repository => repository.RevokeFeed(organizationId, feedId, expectedVersion, at));

    public CalendarFeedRecord? GetFeedByTokenSelector(string? tokenSelector) =>
        Read(repository => repository.GetFeedByTokenSelector(tokenSelector));

    public CalendarFeedRecord UpdateFeedSelection(
        string organizationId,
        string feedId,
        string fieldSelectionJson,
        bool rotate,
        string? tokenSelector,
        string? tokenHash,
        int expectedVersion,
        DateTimeOffset at) =>
        Read(repository => repository.UpdateFeedSelection(
            organizationId, feedId, fieldSelectionJson, rotate, tokenSelector, tokenHash,
            expectedVersion, at));

    public CalendarFeedRecord RotateFeed(
        string organizationId,
        string feedId,
        string tokenSelector,
        string tokenHash,
        int expectedVersion,
        DateTimeOffset at) =>
        Read(repository => repository.RotateFeed(
            organizationId, feedId, tokenSelector, tokenHash, expectedVersion, at));

    public CalendarFeedRecord? RestoreFeedForRollback(CalendarFeedRecord feed) =>
        Read(repository => repository.RestoreFeedForRollback(feed));

    public CalendarConnectionRecord CreateConnection(CalendarConnectionRecord connectionRecord) =>
        Read(repository => repository.CreateConnection(connectionRecord));

    public CalendarConnectionRecord? GetConnection(string organizationId, string connectionId) =>
        Read(repository => repository.GetConnection(organizationId, connectionId));

    public IReadOnlyList<CalendarConnectionRecord> ListConnections(
        string organizationId,
        CalendarConnectionStatus? status = null,
        int limit = 200) =>
        Read(repository => repository.ListConnections(organizationId, status, limit));

    public CalendarConnectionRecord RevokeConnection(
        string organizationId,
        string connectionId,
        int expectedVersion,
        DateTimeOffset at) =>
        Read(repository => repository.RevokeConnection(
            organizationId, connectionId, expectedVersion, at));

    public CalendarConnectionRecord UpdateConnection(
        CalendarConnectionRecord connection,
        int expectedVersion,
        DateTimeOffset at) =>
        Read(repository => repository.UpdateConnection(connection, expectedVersion, at));

    public CalendarConnectionRecord RestoreConnectionForRollback(CalendarConnectionRecord connection) =>
        Read(repository => repository.RestoreConnectionForRollback(connection));

    public CalendarSyncBindingRecord CreateBinding(CalendarSyncBindingRecord binding) =>
        Read(repository => repository.CreateBinding(binding));

    public CalendarSyncBindingRecord? GetBinding(string organizationId, string bindingId) =>
        Read(repository => repository.GetBinding(organizationId, bindingId));

    public IReadOnlyList<CalendarSyncBindingRecord> ListBindings(
        string organizationId,
        string? calendarId = null,
        int limit = 200) =>
        Read(repository => repository.ListBindings(organizationId, calendarId, limit));

    public bool DeleteBinding(string organizationId, string bindingId) =>
        Read(repository => repository.DeleteBinding(organizationId, bindingId));

    public IReadOnlyList<CalendarSyncBindingRecord> ListBindingsForConnection(
        string organizationId,
        string connectionId,
        int limit = 200) =>
        Read(repository => repository.ListBindingsForConnection(organizationId, connectionId, limit));

    public CalendarSyncBindingRecord UpdateBinding(
        CalendarSyncBindingRecord binding,
        int expectedVersion,
        DateTimeOffset at) =>
        Read(repository => repository.UpdateBinding(binding, expectedVersion, at));

    public CalendarSyncBindingRecord RestoreBindingForRollback(CalendarSyncBindingRecord binding) =>
        Read(repository => repository.RestoreBindingForRollback(binding));

    public CalendarSyncMappingRecord CreateMapping(CalendarSyncMappingRecord mapping) =>
        Read(repository => repository.CreateMapping(mapping));

    public CalendarSyncMappingRecord? GetMapping(string organizationId, string mappingId) =>
        Read(repository => repository.GetMapping(organizationId, mappingId));

    public IReadOnlyList<CalendarSyncMappingRecord> ListMappings(
        string organizationId,
        string? bindingId = null,
        int limit = 200) =>
        Read(repository => repository.ListMappings(organizationId, bindingId, limit));

    public CalendarSyncMappingRecord SetMappingTombstone(
        string organizationId,
        string mappingId,
        bool local,
        DateTimeOffset at) =>
        Read(repository => repository.SetMappingTombstone(organizationId, mappingId, local, at));

    public CalendarSyncMappingRecord? GetMappingForEvent(
        string organizationId,
        string bindingId,
        string eventId) =>
        Read(repository => repository.GetMappingForEvent(organizationId, bindingId, eventId));

    public CalendarSyncMappingRecord? GetMappingByExternalEvent(
        string organizationId,
        string bindingId,
        string externalEventId) =>
        Read(repository => repository.GetMappingByExternalEvent(
            organizationId, bindingId, externalEventId));

    public CalendarSyncMappingRecord UpdateMapping(
        CalendarSyncMappingRecord mapping,
        DateTimeOffset expectedUpdatedAt) =>
        Read(repository => repository.UpdateMapping(mapping, expectedUpdatedAt));

    public CalendarSyncConflictRecord CreateConflict(CalendarSyncConflictRecord conflict) =>
        Read(repository => repository.CreateConflict(conflict));

    public CalendarSyncConflictRecord? GetConflict(string organizationId, string conflictId) =>
        Read(repository => repository.GetConflict(organizationId, conflictId));

    public IReadOnlyList<CalendarSyncConflictRecord> ListConflicts(
        string organizationId,
        CalendarSyncConflictState? state = null,
        int limit = 200) =>
        Read(repository => repository.ListConflicts(organizationId, state, limit));

    public CalendarSyncConflictRecord ResolveConflict(
        string organizationId,
        string conflictId,
        CalendarSyncConflictState resolution,
        int expectedVersion,
        DateTimeOffset at) =>
        Read(repository => repository.ResolveConflict(
            organizationId, conflictId, resolution, expectedVersion, at));

    public CalendarSyncOutboxRecord EnqueueOutbox(CalendarSyncOutboxRecord outbox) =>
        Read(repository => repository.EnqueueOutbox(outbox));

    public CalendarSyncOutboxRecord? GetOutbox(string organizationId, string outboxId) =>
        Read(repository => repository.GetOutbox(organizationId, outboxId));

    public IReadOnlyList<CalendarSyncOutboxRecord> ListOutbox(
        string organizationId,
        CalendarSyncOutboxStatus? status = null,
        int limit = 200) =>
        Read(repository => repository.ListOutbox(organizationId, status, limit));

    public IReadOnlyList<CalendarSyncOutboxRecord> ClaimDueOutbox(
        string leaseOwner,
        DateTimeOffset now,
        TimeSpan leaseDuration,
        int limit = 20,
        string? organizationId = null,
        string? connectionId = null) =>
        Read(repository => repository.ClaimDueOutbox(
            leaseOwner, now, leaseDuration, limit, organizationId, connectionId));

    public CalendarSyncOutboxRecord? CompleteOutbox(
        string organizationId,
        string outboxId,
        string leaseOwner,
        string? externalEventId,
        DateTimeOffset now) =>
        Read(repository => repository.CompleteOutbox(
            organizationId, outboxId, leaseOwner, externalEventId, now));

    public CalendarSyncOutboxRecord? FailOutbox(
        string organizationId,
        string outboxId,
        string leaseOwner,
        string? errorCode,
        DateTimeOffset? nextAttemptAt,
        DateTimeOffset now) =>
        Read(repository => repository.FailOutbox(
            organizationId, outboxId, leaseOwner, errorCode, nextAttemptAt, now));

    public CalendarSyncOutboxRecord? MarkOutboxUnknown(
        string organizationId,
        string outboxId,
        string leaseOwner,
        string? errorCode,
        DateTimeOffset now) =>
        Read(repository => repository.MarkOutboxUnknown(
            organizationId, outboxId, leaseOwner, errorCode, now));

    public int StopOutboxForConnection(
        string organizationId,
        string connectionId,
        string? errorCode,
        DateTimeOffset now) =>
        Read(repository => repository.StopOutboxForConnection(
            organizationId, connectionId, errorCode, now));

    public CalendarSyncOutboxRecord? ResolveUnknownOutbox(
        string organizationId,
        string outboxId,
        bool succeeded,
        string? externalEventId,
        string? errorCode,
        DateTimeOffset? nextAttemptAt,
        DateTimeOffset now) =>
        Read(repository => repository.ResolveUnknownOutbox(
            organizationId, outboxId, succeeded, externalEventId, errorCode, nextAttemptAt, now));
}
