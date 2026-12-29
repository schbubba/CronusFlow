using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using StoryForge.Calendar;
using StoryForge.Calendar.Data;
using StoryForge.Data;

namespace StoryForge.Tests;

[Collection("EfCorePersistenceSequential")]
public sealed class CalendarEfCoreTests
{
    private static readonly DateTimeOffset BaseTime = CalendarTestSupport.BaseTime;

    private static SqliteConnection Open(string path)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Pooling = false,
        }.ToString());
        connection.Open();
        return connection;
    }

    private static long Scalar(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToInt64(command.ExecuteScalar());
    }

    private static string DatabasePath(SqliteTestDatabase database) =>
        Path.Combine(database.DataDirectory, CalendarModuleDatabase.DatabaseFileName);

    private static async Task<SqliteTestDatabase> FreshAsync()
    {
        var database = new SqliteTestDatabase("storyforge-calendar-ef");
        var results = await database.MigrateAsync(CalendarModuleDatabase.CreateDescriptor());
        Assert.Equal(StoryForgeMigrationResultKind.Fresh, results[0].Kind);
        return database;
    }

    private static void DowngradeToLegacy(string path, int version)
    {
        using var connection = Open(path);
        using var command = connection.CreateCommand();
        command.CommandText = version == 1
            ? """
                DROP TABLE platform_sync_outbox;
                DROP TABLE platform_sync_conflicts;
                DROP TABLE platform_sync_mappings;
                DROP TABLE platform_sync_bindings;
                DROP TABLE platform_connections;
                DROP TABLE platform_feeds;
                DELETE FROM schema_migrations WHERE version >= 2;
                DROP TABLE "__EFMigrationsHistory";
                """
            : """
                DROP TABLE platform_sync_outbox;
                DROP TABLE platform_sync_conflicts;
                DROP TABLE platform_sync_mappings;
                DELETE FROM schema_migrations WHERE version >= 3;
                DROP TABLE "__EFMigrationsHistory";
                """;
        command.ExecuteNonQuery();
    }

    [Fact]
    public void Module_assembly_is_ef_free_and_data_assembly_owns_one_context()
    {
        var moduleAssembly = typeof(ICalendarStore).Assembly;
        var references = moduleAssembly.GetReferencedAssemblies().Select(item => item.Name).ToArray();
        Assert.DoesNotContain("Microsoft.EntityFrameworkCore", references);
        Assert.DoesNotContain("Microsoft.Data.Sqlite", references);
        Assert.DoesNotContain("StoryForge.Data", references);
        Assert.DoesNotContain("StoryForge.Calendar.Data", references);
        Assert.DoesNotContain(
            moduleAssembly.GetTypes(),
            type => typeof(DbContext).IsAssignableFrom(type));
        Assert.DoesNotContain(
            typeof(CalendarModuleDatabase).Assembly.GetTypes(),
            type => typeof(DbContext).IsAssignableFrom(type) && type != typeof(CalendarDbContext));
    }

    [Fact]
    public async Task Fresh_install_creates_expected_tables_indexes_constraints_and_fingerprint()
    {
        using var database = await FreshAsync();
        var path = DatabasePath(database);
        using var connection = Open(path);
        Assert.Equal(12L, Scalar(connection,
            "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite_%' "
            + "AND name <> '__EFMigrationsHistory';"));
        Assert.Equal(24L, Scalar(connection,
            "SELECT COUNT(*) FROM sqlite_master WHERE type = 'index' AND name NOT LIKE 'sqlite_%';"));
        Assert.Equal(0L, Scalar(connection,
            "SELECT COUNT(*) FROM sqlite_master WHERE type = 'trigger';"));
        Assert.Equal(3L, Scalar(connection, "SELECT COUNT(*) FROM schema_migrations;"));
        Assert.Equal(3L, Scalar(connection, "SELECT COUNT(*) FROM \"__EFMigrationsHistory\";"));
        Assert.Equal(
            "1,2,3",
            string.Join(",", new CalendarStore(path, ensureMigrated: false)
                .AppliedMigrations().Select(item => item.Version)));

        using (var invalid = connection.CreateCommand())
        {
            invalid.CommandText = """
                INSERT INTO platform_calendars (
                    calendar_id, organization_id, scope, owner_user_id, project_id,
                    name, description, time_zone, status, version, created_at, updated_at)
                VALUES ('cal_bad', 'org_bad', 'invalid', NULL, NULL,
                    'Bad', NULL, 'UTC', 'active', 1, 'x', 'x');
                """;
            var error = Assert.Throws<SqliteException>(() => invalid.ExecuteNonQuery());
            Assert.Equal(19, error.SqliteErrorCode);
        }

        var check = await CalendarModuleDatabase.ValidateCurrentSchemaAsync(
            connection, CancellationToken.None);
        Assert.True(check.Valid, check.Reason);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task Legacy_v1_and_v2_databases_upgrade_through_ef_migrations_preserving_rows(
        int version)
    {
        using var database = await FreshAsync();
        var path = DatabasePath(database);
        var seed = new CalendarStore(path, ensureMigrated: false);
        var calendar = seed.CreateCalendar(
            CalendarTestSupport.SharedCalendar(organizationId: "org_legacy", calendarId: "cal_keep"));
        seed.CreateEvent(
            CalendarTestSupport.EventRecord(calendar, eventId: "cevt_keep"),
            BaseTime);
        DowngradeToLegacy(path, version);

        var results = await database.MigrateAsync(CalendarModuleDatabase.CreateDescriptor());
        Assert.Equal(StoryForgeMigrationResultKind.Upgraded, results[0].Kind);
        Assert.NotNull(results[0].BackupPath);
        Assert.True(File.Exists(results[0].BackupPath));

        var reopened = new CalendarStore(path, ensureMigrated: false);
        Assert.Equal([1, 2, 3], reopened.AppliedMigrations().Select(item => item.Version));
        var kept = reopened.GetEvent("org_legacy", "cevt_keep");
        Assert.NotNull(kept);
        Assert.Equal("Team sync", kept.Title);
        Assert.Equal("cal_keep", reopened.GetCalendar("org_legacy", "cal_keep")!.CalendarId);
        var feed = reopened.CreateFeed(CreateFeed("org_legacy", "cal_keep", "feed_after_upgrade"));
        Assert.Equal("feed_after_upgrade", feed.FeedId);
    }

    [Fact]
    public async Task Unknown_and_newer_history_fails_closed()
    {
        using var database = await FreshAsync();
        var path = DatabasePath(database);
        using (var connection = Open(path))
        using (var command = connection.CreateCommand())
        {
            command.CommandText =
                "INSERT INTO \"__EFMigrationsHistory\" (\"MigrationId\", \"ProductVersion\") "
                + "VALUES ('20990101000000_Newer', '99.0.0');";
            command.ExecuteNonQuery();
        }

        var error = await Assert.ThrowsAsync<StoryForgeMigrationException>(() =>
            database.MigrateAsync(CalendarModuleDatabase.CreateDescriptor()));
        Assert.Equal("migration_history_unknown", error.Code);

        var legacyDatabase = await FreshAsync();
        var legacyPath = DatabasePath(legacyDatabase);
        DowngradeToLegacy(legacyPath, 1);
        using (var connection = Open(legacyPath))
        using (var command = connection.CreateCommand())
        {
            command.CommandText =
                "INSERT INTO schema_migrations (version, name, applied_at) "
                + "VALUES (99, 'future_calendar', '2026-12-28T00:00:00.0000000+00:00');";
            command.ExecuteNonQuery();
        }

        var legacyError = await Assert.ThrowsAsync<StoryForgeMigrationException>(() =>
            legacyDatabase.MigrateAsync(CalendarModuleDatabase.CreateDescriptor()));
        Assert.Equal("migration_legacy_invalid", legacyError.Code);
    }

    [Fact]
    public async Task Tampered_legacy_schema_fails_closed()
    {
        using var database = await FreshAsync();
        var path = DatabasePath(database);
        DowngradeToLegacy(path, 1);
        using (var connection = Open(path))
        using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                PRAGMA writable_schema = ON;
                UPDATE sqlite_master SET sql = replace(sql, 'TEXT', 'text')
                WHERE type = 'table' AND name = 'platform_calendars';
                PRAGMA writable_schema = OFF;
                PRAGMA schema_version = 2;
                """;
            command.ExecuteNonQuery();
        }

        using (var connection = Open(path))
        {
            var check = await CalendarModuleDatabase.ValidateLegacyBaselineAsync(
                connection, CalendarModuleDatabase.LegacySchemaVersion, CancellationToken.None);
            Assert.False(check.Valid);
        }

        var error = await Assert.ThrowsAsync<StoryForgeMigrationException>(() =>
            database.MigrateAsync(CalendarModuleDatabase.CreateDescriptor()));
        Assert.Equal("migration_legacy_invalid", error.Code);
    }

    [Fact]
    public async Task Tampered_schema_objects_and_constraints_fail_closed()
    {
        using var database = await FreshAsync();
        var path = DatabasePath(database);
        using var connection = Open(path);
        using (var tamper = connection.CreateCommand())
        {
            tamper.CommandText = "DROP INDEX platform_sync_outbox_due;";
            tamper.ExecuteNonQuery();
        }

        var check = await CalendarModuleDatabase.ValidateCurrentSchemaAsync(
            connection, CancellationToken.None);
        Assert.False(check.Valid);
        var error = await Assert.ThrowsAsync<StoryForgeMigrationException>(() =>
            database.MigrateAsync(CalendarModuleDatabase.CreateDescriptor()));
        Assert.Equal("migration_schema_invalid", error.Code);
    }

    [Fact]
    public async Task Repository_scope_concurrency_rollback_purge_and_outbox_leases_work()
    {
        using var database = await FreshAsync();
        var path = DatabasePath(database);
        var store = new CalendarStore(path, ensureMigrated: false);
        var calendar = store.CreateCalendar(
            CalendarTestSupport.SharedCalendar(organizationId: "org_a", calendarId: "cal_a"));
        var other = store.CreateCalendar(
            CalendarTestSupport.SharedCalendar(organizationId: "org_b", calendarId: "cal_b"));
        Assert.Null(store.GetCalendar("org_b", "cal_a"));
        Assert.DoesNotContain(store.ListCalendars("org_b"), item => item.CalendarId == "cal_a");

        Assert.Throws<InvalidOperationException>(() =>
            store.ArchiveCalendar(
                "org_a", "cal_a", 1, BaseTime,
                beforeCommit: () => throw new InvalidOperationException("rollback")));
        var unchanged = store.GetCalendar("org_a", "cal_a")!;
        Assert.Equal(CalendarStatus.Active, unchanged.Status);
        Assert.Equal(1, unchanged.Version);

        var archived = store.ArchiveCalendar("org_a", "cal_a", 1, BaseTime);
        Assert.Equal(CalendarStatus.Archived, archived.Status);
        Assert.Equal(2, archived.Version);
        var restored = store.UnarchiveCalendar("org_a", "cal_a", 2, BaseTime);
        Assert.Equal(CalendarStatus.Active, restored.Status);
        Assert.Equal(3, restored.Version);
        var versionConflict = Assert.Throws<CalendarConflictException>(() =>
            store.UpdateCalendar(CalendarTestSupport.SharedCalendar(
                organizationId: "org_a", calendarId: "cal_a", name: "Stale", version: 2)));
        Assert.Equal("calendar.calendar.version-conflict", versionConflict.Code);
        _ = other;

        var connection = store.CreateConnection(new CalendarConnectionRecord(
            "cconn_a", "org_a", "user_owner", CalendarConnectionOwnerType.User,
            "google", CalendarConnectionStatus.Connected,
            "vault://calendar/connections/cconn_a", "[]", "Account", 1,
            BaseTime, BaseTime, null));
        var binding = store.CreateBinding(new CalendarSyncBindingRecord(
            "bind_a", "org_a", connection.ConnectionId, calendar.CalendarId,
            CalendarSyncBindingDirection.Outbound, CalendarSyncBindingStatus.Active,
            "ext_cal_a", null, null, null, null, 1, BaseTime, BaseTime));
        var eventStore = new CalendarStore(path, ensureMigrated: false);
        eventStore.CreateEvent(
            CalendarTestSupport.EventRecord(calendar, eventId: "cevt_1"),
            BaseTime);
        var outbox = eventStore.EnqueueOutbox(new CalendarSyncOutboxRecord(
            "cout_a", "org_a", connection.ConnectionId, binding.BindingId, "cevt_1",
            1, CalendarSyncOutboxOperation.Upsert, "key-a", CalendarSyncOutboxStatus.Pending,
            0, null, null, BaseTime, null, null, BaseTime, BaseTime, null));
        var claimed = eventStore.ClaimDueOutbox("worker", BaseTime, TimeSpan.FromMinutes(1));
        var lease = Assert.Single(claimed);
        Assert.Equal(outbox.OutboxId, lease.OutboxId);
        Assert.Equal(CalendarSyncOutboxStatus.Dispatching, lease.Status);
        Assert.Equal(1, lease.Attempts);
        Assert.Empty(eventStore.ClaimDueOutbox("other", BaseTime, TimeSpan.FromMinutes(1)));
        var completed = eventStore.CompleteOutbox(
            "org_a", outbox.OutboxId, "worker", "ext_evt_1", BaseTime.AddSeconds(1));
        Assert.NotNull(completed);
        Assert.Equal(CalendarSyncOutboxStatus.Succeeded, completed.Status);

        var removed = eventStore.PurgeOrganization("org_a");
        Assert.True(removed > 0);
        Assert.Null(eventStore.GetCalendar("org_a", "cal_a"));
        Assert.NotNull(eventStore.GetCalendar("org_b", "cal_b"));
    }

    [Fact]
    public async Task Transaction_runner_commits_and_rolls_back_changes()
    {
        using var database = await FreshAsync();
        var path = DatabasePath(database);
        using (var context = CalendarModuleDatabase.CreateDbContext(path))
        {
            context.UseScope(DataScope.ForOrganization("org_tx"));
            var runner = new CalendarTransactionRunner(context);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                runner.ExecuteAsync<bool>(async cancellationToken =>
                {
                    context.Calendars.Add(new PlatformCalendarEntity
                    {
                        CalendarId = "cal_rollback",
                        OrganizationId = "org_tx",
                        Scope = "organization",
                        Name = "Rollback",
                        TimeZone = "UTC",
                        Status = "active",
                        Version = 1,
                        CreatedAt = CalendarRules.Timestamp(BaseTime),
                        UpdatedAt = CalendarRules.Timestamp(BaseTime),
                    });
                    await context.SaveChangesAsync(cancellationToken);
                    throw new InvalidOperationException("rollback");
                }, CancellationToken.None));
        }

        using (var context = CalendarModuleDatabase.CreateDbContext(path))
        {
            context.UseScope(DataScope.ForOrganization("org_tx"));
            var runner = new CalendarTransactionRunner(context);
            var committed = await runner.ExecuteAsync(async cancellationToken =>
            {
                context.Calendars.Add(new PlatformCalendarEntity
                {
                    CalendarId = "cal_commit",
                    OrganizationId = "org_tx",
                    Scope = "organization",
                    Name = "Commit",
                    TimeZone = "UTC",
                    Status = "active",
                    Version = 1,
                    CreatedAt = CalendarRules.Timestamp(BaseTime),
                    UpdatedAt = CalendarRules.Timestamp(BaseTime),
                });
                await context.SaveChangesAsync(cancellationToken);
                return true;
            }, CancellationToken.None);
            Assert.True(committed);
        }

        Assert.Null(new CalendarStore(path, ensureMigrated: false).GetCalendar("org_tx", "cal_rollback"));
        Assert.NotNull(new CalendarStore(path, ensureMigrated: false).GetCalendar("org_tx", "cal_commit"));
    }

    private static CalendarFeedRecord CreateFeed(
        string organizationId,
        string calendarId,
        string feedId) =>
        new(
            feedId,
            organizationId,
            calendarId,
            CalendarScope.Organization,
            "user_owner",
            "[\"title\"]",
            "selector_" + feedId,
            new string('a', 32),
            1,
            CalendarFeedStatus.Active,
            BaseTime,
            null,
            null,
            BaseTime,
            1);
}
