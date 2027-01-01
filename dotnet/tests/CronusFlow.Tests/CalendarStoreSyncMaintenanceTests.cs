using Microsoft.Data.Sqlite;
using CronusFlow.Calendar;

namespace CronusFlow.Tests;

/// <summary>Focused coverage for the split calendar sync partials.</summary>
public sealed class CalendarStoreSyncMaintenanceTests
{
    private static readonly DateTimeOffset BaseTime = CalendarTestSupport.BaseTime;

    [Fact]
    public void Split_binding_and_mapping_partials_preserve_scope_and_tombstone_updates()
    {
        using var temp = new TempDirectory();
        var store = new CalendarStore(Path.Combine(temp.Path, "calendar.db"));
        var fixture = CreateFixture(store, "org_split_mapping", "m");
        var organizationId = fixture.Calendar.OrganizationId;

        var mapping = store.CreateMapping(Mapping(fixture, "map_split"));
        Assert.Single(store.ListBindings(organizationId));
        Assert.Equal(
            fixture.Binding,
            store.GetBinding(organizationId, fixture.Binding.BindingId));
        Assert.Single(
            store.ListMappings(organizationId, fixture.Binding.BindingId));
        Assert.Equal(
            mapping,
            store.GetMapping(organizationId, "map_split"));
        Assert.Null(store.GetMapping("other_org", "map_split"));

        Assert.Throws<CalendarValidationException>(() => store.CreateMapping(
            Mapping(fixture, "map_wrong_external", "other@group.calendar.google.com")));

        var localTombstone = BaseTime.AddDays(1);
        var localOnly = store.SetMappingTombstone(
            organizationId,
            "map_split",
            local: true,
            localTombstone);
        Assert.Equal(localTombstone, localOnly.LocalTombstoneAt);
        Assert.Null(localOnly.ExternalTombstoneAt);

        var externalTombstone = BaseTime.AddDays(2);
        var both = store.SetMappingTombstone(
            organizationId,
            "map_split",
            local: false,
            externalTombstone);
        Assert.Equal(localTombstone, both.LocalTombstoneAt);
        Assert.Equal(externalTombstone, both.ExternalTombstoneAt);

        Assert.True(store.DeleteBinding(organizationId, fixture.Binding.BindingId));
        Assert.Null(store.GetBinding(organizationId, fixture.Binding.BindingId));
        var retained = store.GetMapping(organizationId, "map_split");
        Assert.NotNull(retained);
        Assert.Equal(localTombstone, retained.LocalTombstoneAt);
        Assert.Equal(externalTombstone, retained.ExternalTombstoneAt);
    }

    [Fact]
    public void Split_conflict_partial_enforces_version_and_resolution_state()
    {
        using var temp = new TempDirectory();
        var store = new CalendarStore(Path.Combine(temp.Path, "calendar.db"));
        var fixture = CreateFixture(store, "org_split_conflict", "c");
        var organizationId = fixture.Calendar.OrganizationId;

        var open = store.CreateConflict(Conflict(fixture, "conf_split"));
        Assert.Equal(CalendarSyncConflictState.Open, open.State);
        Assert.Single(store.ListConflicts(organizationId, CalendarSyncConflictState.Open));
        Assert.Throws<CalendarValidationException>(() => store.CreateConflict(
            Conflict(fixture, "conf_invalid") with
            {
                State = CalendarSyncConflictState.ResolvedLocal,
            }));

        var versionConflict = Assert.Throws<CalendarConflictException>(() =>
            store.ResolveConflict(
                organizationId,
                "conf_split",
                CalendarSyncConflictState.ResolvedExternal,
                2,
                BaseTime.AddHours(1)));
        Assert.Equal("calendar.conflict.version-conflict", versionConflict.Code);

        var resolvedAt = BaseTime.AddHours(1);
        var resolved = store.ResolveConflict(
            organizationId,
            "conf_split",
            CalendarSyncConflictState.ResolvedExternal,
            1,
            resolvedAt);
        Assert.Equal(CalendarSyncConflictState.ResolvedExternal, resolved.State);
        Assert.Equal(2, resolved.Version);
        Assert.Equal(resolvedAt, resolved.ResolvedAt);
        Assert.Single(store.ListConflicts(organizationId, CalendarSyncConflictState.ResolvedExternal));
        Assert.Empty(store.ListConflicts(organizationId, CalendarSyncConflictState.Open));

        var alreadyResolved = Assert.Throws<CalendarConflictException>(() =>
            store.ResolveConflict(
                organizationId,
                "conf_split",
                CalendarSyncConflictState.ResolvedLocal,
                2,
                resolvedAt.AddMinutes(1)));
        Assert.Equal("calendar.conflict.already-resolved", alreadyResolved.Code);
    }

    [Fact]
    public void Split_outbox_partial_preserves_idempotency_retry_and_unknown_state()
    {
        using var temp = new TempDirectory();
        var store = new CalendarStore(Path.Combine(temp.Path, "calendar.db"));
        var fixture = CreateFixture(store, "org_split_outbox", "o");
        var organizationId = fixture.Calendar.OrganizationId;

        var outbox = store.EnqueueOutbox(Outbox(fixture, "cout_split", "idem-split"));
        Assert.Equal(CalendarSyncOutboxStatus.Pending, outbox.Status);
        Assert.Equal(
            outbox,
            store.EnqueueOutbox(Outbox(fixture, "cout_split", "idem-split")));

        var conflict = Assert.Throws<CalendarConflictException>(() =>
            store.EnqueueOutbox(
                Outbox(fixture, "cout_split_other", "idem-split") with
                {
                    EventVersion = 2,
                }));
        Assert.Equal("calendar.outbox.idempotency-conflict", conflict.Code);

        var firstClaim = store.ClaimDueOutbox(
            "worker",
            BaseTime.AddMinutes(1),
            TimeSpan.FromMinutes(5),
            limit: 1,
            organizationId: organizationId);
        var claimed = Assert.Single(firstClaim);
        Assert.Equal(CalendarSyncOutboxStatus.Dispatching, claimed.Status);
        Assert.Equal(1, claimed.Attempts);
        Assert.Equal("worker", claimed.LeaseOwner);

        var failed = Assert.IsType<CalendarSyncOutboxRecord>(store.FailOutbox(
            organizationId,
            "cout_split",
            "worker",
            "retryable",
            BaseTime.AddMinutes(2),
            BaseTime.AddMinutes(1)));
        Assert.Equal(CalendarSyncOutboxStatus.Pending, failed.Status);
        Assert.Equal(1, failed.Attempts);
        Assert.Null(failed.LeaseOwner);
        Assert.Equal(BaseTime.AddMinutes(2), failed.NextAttemptAt);
        Assert.Equal("retryable", failed.LastErrorCode);
        Assert.Null(failed.CompletedAt);

        var retryClaim = Assert.Single(store.ClaimDueOutbox(
            "worker",
            BaseTime.AddMinutes(2),
            TimeSpan.FromMinutes(5),
            limit: 1,
            organizationId: organizationId));
        Assert.Equal(2, retryClaim.Attempts);
        Assert.Equal(CalendarSyncOutboxStatus.Dispatching, retryClaim.Status);

        var unknown = Assert.IsType<CalendarSyncOutboxRecord>(store.MarkOutboxUnknown(
            organizationId,
            "cout_split",
            "worker",
            "timeout",
            BaseTime.AddMinutes(3)));
        Assert.Equal(CalendarSyncOutboxStatus.Unknown, unknown.Status);
        Assert.Null(unknown.LeaseOwner);
        Assert.Null(unknown.CompletedAt);
        Assert.Equal("timeout", unknown.LastErrorCode);
        Assert.Empty(store.ClaimDueOutbox(
            "worker",
            BaseTime.AddHours(1),
            TimeSpan.FromMinutes(5),
            organizationId: organizationId));

        _ = store.EnqueueOutbox(Outbox(
            fixture,
            "cout_complete",
            "idem-complete",
            BaseTime.AddMinutes(3)));
        var completionClaim = Assert.Single(store.ClaimDueOutbox(
            "worker",
            BaseTime.AddMinutes(3),
            TimeSpan.FromMinutes(5),
            organizationId: organizationId));
        Assert.Equal("cout_complete", completionClaim.OutboxId);

        Assert.Null(store.CompleteOutbox(
            organizationId,
            "cout_complete",
            "other-worker",
            "external-123",
            BaseTime.AddMinutes(4)));
        var completed = Assert.IsType<CalendarSyncOutboxRecord>(store.CompleteOutbox(
            organizationId,
            "cout_complete",
            "worker",
            "external-123",
            BaseTime.AddMinutes(4)));
        Assert.Equal(CalendarSyncOutboxStatus.Succeeded, completed.Status);
        Assert.Equal("external-123", completed.ExternalEventId);
        Assert.Null(completed.LeaseOwner);
        Assert.Equal(BaseTime.AddMinutes(4), completed.CompletedAt);
    }

    private static CalendarSyncMappingRecord Mapping(
        Fixture fixture,
        string mappingId,
        string? externalCalendarId = null) =>
        new(
            mappingId,
            fixture.Calendar.OrganizationId,
            fixture.Binding.BindingId,
            fixture.Event.EventId,
            externalCalendarId ?? fixture.ExternalCalendarId,
            "external-event@google.com",
            "ical-uid-split",
            "etag-split",
            BaseTime,
            1,
            new string('b', 64),
            null,
            null,
            BaseTime,
            BaseTime);

    private static CalendarSyncConflictRecord Conflict(
        Fixture fixture,
        string conflictId) =>
        new(
            conflictId,
            fixture.Calendar.OrganizationId,
            fixture.Connection.ConnectionId,
            fixture.Binding.BindingId,
            fixture.Event.EventId,
            """["title","start"]""",
            1,
            new string('b', 64),
            "etag-split",
            new string('c', 64),
            CalendarSyncConflictState.Open,
            1,
            BaseTime,
            BaseTime,
            null);

    private static CalendarSyncOutboxRecord Outbox(
        Fixture fixture,
        string outboxId,
        string idempotencyKey,
        DateTimeOffset? nextAttemptAt = null) =>
        new(
            outboxId,
            fixture.Calendar.OrganizationId,
            fixture.Connection.ConnectionId,
            fixture.Binding.BindingId,
            fixture.Event.EventId,
            1,
            CalendarSyncOutboxOperation.Upsert,
            idempotencyKey,
            CalendarSyncOutboxStatus.Pending,
            0,
            null,
            null,
            nextAttemptAt ?? BaseTime,
            null,
            null,
            BaseTime,
            BaseTime,
            null);

    private static Fixture CreateFixture(
        CalendarStore store,
        string organizationId,
        string suffix)
    {
        var calendar = store.CreateCalendar(
            CalendarTestSupport.SharedCalendar(
                organizationId: organizationId,
                calendarId: $"cal_{suffix}"));
        var eventRecord = store.CreateEvent(
            CalendarTestSupport.EventRecord(calendar, eventId: $"cevt_{suffix}"),
            BaseTime);
        var connection = store.CreateConnection(new CalendarConnectionRecord(
            $"cconn_{suffix}",
            organizationId,
            $"user_owner_{suffix}",
            CalendarConnectionOwnerType.User,
            "google",
            CalendarConnectionStatus.Connected,
            $"vault://calendar/cconn_{suffix}",
            """["calendar.events"]""",
            "owner@example.com",
            1,
            BaseTime,
            BaseTime,
            null));
        var externalCalendarId = $"ext_cal_{suffix}@group.calendar.google.com";
        var binding = store.CreateBinding(new CalendarSyncBindingRecord(
            $"bind_{suffix}",
            organizationId,
            connection.ConnectionId,
            calendar.CalendarId,
            CalendarSyncBindingDirection.TwoWay,
            CalendarSyncBindingStatus.Active,
            externalCalendarId,
            "sync-token-1",
            """{"channelId":"ch1"}""",
            null,
            null,
            1,
            BaseTime,
            BaseTime));
        return new Fixture(calendar, eventRecord, connection, binding, externalCalendarId);
    }

    private sealed record Fixture(
        CalendarRecord Calendar,
        CalendarEventRecord Event,
        CalendarConnectionRecord Connection,
        CalendarSyncBindingRecord Binding,
        string ExternalCalendarId);

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "cronusflow-calendar-sync-split-" + Guid.NewGuid().ToString("N"));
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
