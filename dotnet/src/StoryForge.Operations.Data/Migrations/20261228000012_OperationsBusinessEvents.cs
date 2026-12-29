using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace StoryForge.Operations.Data.Migrations;

[DbContext(typeof(OperationsDbContext))]
[Migration("20261228000012_OperationsBusinessEvents")]
public sealed class OperationsBusinessEvents : Migration
{
    public const string MigrationId = "20261228000012_OperationsBusinessEvents";

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""

            CREATE TABLE IF NOT EXISTS business_events (
                sequence INTEGER PRIMARY KEY AUTOINCREMENT,
                event_id TEXT NOT NULL UNIQUE,
                organization_id TEXT NOT NULL,
                event_type TEXT NOT NULL,
                subject_type TEXT NOT NULL,
                subject_id TEXT NOT NULL,
                source TEXT NOT NULL CHECK (
                    source IN ('internal', 'run', 'integration', 'user', 'system')),
                correlation_id TEXT NULL,
                event_key TEXT NOT NULL,
                payload_json TEXT NOT NULL,
                occurred_at TEXT NOT NULL,
                created_at TEXT NOT NULL,
                UNIQUE (organization_id, event_key)
            );
            CREATE INDEX IF NOT EXISTS business_events_org_sequence
                ON business_events (organization_id, sequence);
            CREATE INDEX IF NOT EXISTS business_events_org_type_sequence
                ON business_events (organization_id, event_type, sequence);
            CREATE INDEX IF NOT EXISTS business_events_org_subject_sequence
                ON business_events (
                    organization_id, subject_type, subject_id, sequence);
            CREATE INDEX IF NOT EXISTS business_events_org_source_sequence
                ON business_events (organization_id, source, sequence);
            CREATE INDEX IF NOT EXISTS business_events_org_occurred
                ON business_events (organization_id, occurred_at, sequence);
            CREATE TRIGGER IF NOT EXISTS business_events_immutable
            BEFORE UPDATE ON business_events
            BEGIN
                SELECT RAISE(ABORT, 'business event is immutable');
            END;

            CREATE TABLE IF NOT EXISTS business_event_maintenance (
                singleton INTEGER PRIMARY KEY CHECK (singleton = 1)
            );
            CREATE TRIGGER IF NOT EXISTS business_events_append_only
            BEFORE DELETE ON business_events
            WHEN NOT EXISTS (
                SELECT 1 FROM business_event_maintenance WHERE singleton = 1)
            BEGIN
                SELECT RAISE(ABORT, 'business event log is append-only');
            END;

            CREATE TABLE IF NOT EXISTS business_event_duplicates (
                organization_id TEXT NOT NULL,
                event_key TEXT NOT NULL,
                event_type TEXT NOT NULL,
                duplicate_count INTEGER NOT NULL DEFAULT 0,
                first_duplicate_at TEXT NOT NULL,
                last_duplicate_at TEXT NOT NULL,
                PRIMARY KEY (organization_id, event_key)
            );
            INSERT OR IGNORE INTO schema_migrations (version, name, applied_at)
            VALUES (7, 'operations_business_events', '2026-12-28T00:00:00.0000000+00:00');

            """);
    }
}
