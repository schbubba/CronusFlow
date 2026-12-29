using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace StoryForge.Calendar.Data.Migrations;

[DbContext(typeof(CalendarDbContext))]
[Migration("20261228000021_CalendarCore")]
public sealed class CalendarCore : Migration
{
    public const string MigrationId = "20261228000021_CalendarCore";

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            CREATE TABLE IF NOT EXISTS schema_migrations (
                version INTEGER PRIMARY KEY,
                name TEXT NOT NULL,
                applied_at TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS platform_calendars (
                calendar_id TEXT PRIMARY KEY,
                organization_id TEXT NOT NULL,
                scope TEXT NOT NULL CHECK (scope IN ('personal', 'organization', 'project')),
                owner_user_id TEXT NULL,
                project_id TEXT NULL,
                name TEXT NOT NULL,
                description TEXT NULL,
                time_zone TEXT NOT NULL,
                status TEXT NOT NULL CHECK (status IN ('active', 'archived')),
                version INTEGER NOT NULL CHECK (version > 0),
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                CHECK (
                    (scope = 'personal' AND owner_user_id IS NOT NULL AND project_id IS NULL)
                    OR (scope = 'organization' AND owner_user_id IS NULL AND project_id IS NULL)
                    OR (scope = 'project' AND owner_user_id IS NULL AND project_id IS NOT NULL)
                )
            );
            CREATE INDEX IF NOT EXISTS platform_calendars_org_scope_status
                ON platform_calendars (organization_id, scope, status, calendar_id);

            CREATE TABLE IF NOT EXISTS platform_events (
                event_id TEXT PRIMARY KEY,
                calendar_id TEXT NOT NULL,
                organization_id TEXT NOT NULL,
                organizer_user_id TEXT NOT NULL,
                title TEXT NOT NULL,
                description TEXT NULL,
                location TEXT NULL,
                meeting_url TEXT NULL,
                visibility TEXT NOT NULL CHECK (visibility IN ('default', 'private')),
                status TEXT NOT NULL CHECK (status IN ('tentative', 'confirmed', 'cancelled')),
                all_day INTEGER NOT NULL CHECK (all_day IN (0, 1)),
                start_at TEXT NULL,
                end_at TEXT NULL,
                start_date TEXT NULL,
                end_date_exclusive TEXT NULL,
                time_zone TEXT NOT NULL,
                recurrence_frequency TEXT NULL CHECK (
                    recurrence_frequency IS NULL OR recurrence_frequency IN ('daily', 'weekly')),
                recurrence_interval INTEGER NULL CHECK (
                    recurrence_interval IS NULL OR recurrence_interval BETWEEN 1 AND 52),
                recurrence_by_day_json TEXT NOT NULL DEFAULT '[]',
                recurrence_count INTEGER NULL CHECK (
                    recurrence_count IS NULL OR recurrence_count BETWEEN 1 AND 500),
                recurrence_until_kind TEXT NULL CHECK (
                    recurrence_until_kind IS NULL
                    OR recurrence_until_kind IN ('local_date', 'utc_instant')),
                recurrence_until_value TEXT NULL,
                sequence INTEGER NOT NULL CHECK (sequence >= 0),
                version INTEGER NOT NULL CHECK (version > 0),
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                cancelled_at TEXT NULL,
                CHECK (
                    (all_day = 1 AND start_at IS NULL AND end_at IS NULL
                        AND start_date IS NOT NULL AND end_date_exclusive IS NOT NULL
                        AND end_date_exclusive > start_date)
                    OR (all_day = 0 AND start_at IS NOT NULL AND end_at IS NOT NULL
                        AND start_date IS NULL AND end_date_exclusive IS NULL
                        AND end_at > start_at)
                ),
                CHECK (
                    (status = 'cancelled' AND cancelled_at IS NOT NULL)
                    OR (status <> 'cancelled' AND cancelled_at IS NULL)
                ),
                CHECK (
                    (recurrence_frequency IS NULL
                        AND recurrence_interval IS NULL
                        AND recurrence_by_day_json = '[]'
                        AND recurrence_count IS NULL
                        AND recurrence_until_kind IS NULL
                        AND recurrence_until_value IS NULL)
                    OR (recurrence_frequency IS NOT NULL
                        AND recurrence_interval BETWEEN 1 AND 52
                        AND (
                            (recurrence_count BETWEEN 1 AND 500
                                AND recurrence_until_kind IS NULL
                                AND recurrence_until_value IS NULL)
                            OR (recurrence_count IS NULL
                                AND recurrence_until_kind IS NOT NULL
                                AND recurrence_until_value IS NOT NULL)
                        ))
                )
            );
            CREATE INDEX IF NOT EXISTS platform_events_org_calendar_start_end
                ON platform_events (organization_id, calendar_id, start_at, end_at);
            CREATE INDEX IF NOT EXISTS platform_events_org_calendar_all_day
                ON platform_events (
                    organization_id, calendar_id, start_date, end_date_exclusive);
            CREATE INDEX IF NOT EXISTS platform_events_cancelled_retention
                ON platform_events (status, cancelled_at, organization_id, event_id);
            CREATE INDEX IF NOT EXISTS platform_events_org_calendar_status
                ON platform_events (organization_id, calendar_id, status, event_id);

            CREATE TABLE IF NOT EXISTS platform_event_occurrences (
                occurrence_id TEXT PRIMARY KEY,
                event_id TEXT NOT NULL,
                organization_id TEXT NOT NULL,
                occurrence_key TEXT NOT NULL,
                action TEXT NOT NULL CHECK (action IN ('modified', 'cancelled')),
                replacement_all_day INTEGER NULL CHECK (
                    replacement_all_day IS NULL OR replacement_all_day IN (0, 1)),
                replacement_start_at TEXT NULL,
                replacement_end_at TEXT NULL,
                replacement_start_date TEXT NULL,
                replacement_end_date_exclusive TEXT NULL,
                replacement_title TEXT NULL,
                replacement_description TEXT NULL,
                replacement_location TEXT NULL,
                replacement_meeting_url TEXT NULL,
                replacement_reminders_json TEXT NULL,
                version INTEGER NOT NULL CHECK (version > 0),
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                UNIQUE (event_id, occurrence_key),
                CHECK (
                    (action = 'cancelled'
                        AND replacement_all_day IS NULL
                        AND replacement_start_at IS NULL
                        AND replacement_end_at IS NULL
                        AND replacement_start_date IS NULL
                        AND replacement_end_date_exclusive IS NULL
                        AND replacement_title IS NULL
                        AND replacement_description IS NULL
                        AND replacement_location IS NULL
                        AND replacement_meeting_url IS NULL
                        AND replacement_reminders_json IS NULL)
                    OR (action = 'modified'
                        AND replacement_all_day IS NOT NULL
                        AND (
                            (replacement_all_day = 1
                                AND replacement_start_date IS NOT NULL
                                AND replacement_end_date_exclusive IS NOT NULL
                                AND replacement_start_date < replacement_end_date_exclusive
                                AND replacement_start_at IS NULL
                                AND replacement_end_at IS NULL)
                            OR (replacement_all_day = 0
                                AND replacement_start_at IS NOT NULL
                                AND replacement_end_at IS NOT NULL
                                AND replacement_start_at < replacement_end_at
                                AND replacement_start_date IS NULL
                                AND replacement_end_date_exclusive IS NULL)
                        ))
                )
            );
            CREATE INDEX IF NOT EXISTS platform_event_occurrences_event
                ON platform_event_occurrences (event_id, occurrence_key);
            CREATE INDEX IF NOT EXISTS platform_event_occurrences_org
                ON platform_event_occurrences (organization_id, event_id);

            CREATE TABLE IF NOT EXISTS platform_event_participants (
                event_id TEXT NOT NULL,
                organization_id TEXT NOT NULL,
                user_id TEXT NOT NULL,
                role TEXT NOT NULL CHECK (role IN ('organizer', 'attendee')),
                response TEXT NOT NULL CHECK (
                    response IN ('pending', 'accepted', 'tentative', 'declined')),
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                PRIMARY KEY (event_id, user_id)
            );
            CREATE INDEX IF NOT EXISTS platform_event_participants_org
                ON platform_event_participants (organization_id, event_id, user_id);

            CREATE TABLE IF NOT EXISTS platform_event_reminders (
                event_id TEXT NOT NULL,
                organization_id TEXT NOT NULL,
                minutes_before_start INTEGER NOT NULL CHECK (
                    minutes_before_start BETWEEN 0 AND 10080),
                display_method TEXT NOT NULL DEFAULT 'display' CHECK (display_method = 'display'),
                created_at TEXT NOT NULL,
                PRIMARY KEY (event_id, minutes_before_start)
            );
            CREATE INDEX IF NOT EXISTS platform_event_reminders_org
                ON platform_event_reminders (organization_id, event_id);
            
            INSERT OR IGNORE INTO schema_migrations (version, name, applied_at)
            VALUES (1, 'calendar_core', '2026-12-28T00:00:00.0000000+00:00');

            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("StoryForge EF Core migrations are forward-only.");

    protected override void BuildTargetModel(ModelBuilder modelBuilder)
    {
        // Runtime migrations execute the reviewed SQL above. The context model
        // is defined by CalendarDbContext configurations.
    }
}
