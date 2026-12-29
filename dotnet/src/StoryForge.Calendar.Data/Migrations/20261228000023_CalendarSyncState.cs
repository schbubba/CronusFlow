using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace StoryForge.Calendar.Data.Migrations;

[DbContext(typeof(CalendarDbContext))]
[Migration("20261228000023_CalendarSyncState")]
public sealed class CalendarSyncState : Migration
{
    public const string MigrationId = "20261228000023_CalendarSyncState";

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""

            CREATE TABLE IF NOT EXISTS platform_sync_mappings (
                mapping_id TEXT PRIMARY KEY,
                organization_id TEXT NOT NULL,
                binding_id TEXT NOT NULL,
                event_id TEXT NOT NULL,
                external_calendar_id TEXT NOT NULL,
                external_event_id TEXT NULL,
                ical_uid TEXT NOT NULL,
                external_etag TEXT NULL,
                external_updated_at TEXT NULL,
                last_synced_local_version INTEGER NOT NULL DEFAULT 0 CHECK (
                    last_synced_local_version >= 0),
                last_synced_hash TEXT NULL,
                local_tombstone_at TEXT NULL,
                external_tombstone_at TEXT NULL,
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL
            );
            CREATE UNIQUE INDEX IF NOT EXISTS platform_sync_mappings_binding_event
                ON platform_sync_mappings (binding_id, event_id);
            CREATE INDEX IF NOT EXISTS platform_sync_mappings_org_event
                ON platform_sync_mappings (organization_id, event_id, binding_id);
            CREATE INDEX IF NOT EXISTS platform_sync_mappings_tombstones
                ON platform_sync_mappings (
                    local_tombstone_at, external_tombstone_at, organization_id, mapping_id);

            CREATE TABLE IF NOT EXISTS platform_sync_conflicts (
                conflict_id TEXT PRIMARY KEY,
                organization_id TEXT NOT NULL,
                connection_id TEXT NOT NULL,
                binding_id TEXT NOT NULL,
                event_id TEXT NOT NULL,
                fields_json TEXT NOT NULL,
                local_version INTEGER NOT NULL CHECK (local_version > 0),
                local_hash TEXT NOT NULL,
                external_etag TEXT NULL,
                external_hash TEXT NULL,
                state TEXT NOT NULL CHECK (
                    state IN ('open', 'resolved_local', 'resolved_external')),
                version INTEGER NOT NULL CHECK (version > 0),
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                resolved_at TEXT NULL,
                CHECK (
                    (state = 'open' AND resolved_at IS NULL)
                    OR (state IN ('resolved_local', 'resolved_external')
                        AND resolved_at IS NOT NULL)
                )
            );
            CREATE INDEX IF NOT EXISTS platform_sync_conflicts_org_state
                ON platform_sync_conflicts (organization_id, state, created_at, conflict_id);
            CREATE INDEX IF NOT EXISTS platform_sync_conflicts_retention
                ON platform_sync_conflicts (state, resolved_at, organization_id, conflict_id);

            CREATE TABLE IF NOT EXISTS platform_sync_outbox (
                outbox_id TEXT PRIMARY KEY,
                organization_id TEXT NOT NULL,
                connection_id TEXT NOT NULL,
                binding_id TEXT NOT NULL,
                event_id TEXT NOT NULL,
                event_version INTEGER NOT NULL CHECK (event_version > 0),
                operation TEXT NOT NULL CHECK (operation IN ('upsert', 'delete')),
                idempotency_key TEXT NOT NULL,
                status TEXT NOT NULL CHECK (
                    status IN ('pending', 'dispatching', 'succeeded', 'failed', 'unknown')),
                attempts INTEGER NOT NULL DEFAULT 0 CHECK (attempts >= 0),
                lease_owner TEXT NULL,
                lease_expires_at TEXT NULL,
                next_attempt_at TEXT NOT NULL,
                last_error_code TEXT NULL,
                external_event_id TEXT NULL,
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                completed_at TEXT NULL,
                UNIQUE (binding_id, idempotency_key),
                CHECK (
                    (status = 'dispatching'
                        AND lease_owner IS NOT NULL
                        AND lease_expires_at IS NOT NULL)
                    OR (status <> 'dispatching'
                        AND lease_owner IS NULL
                        AND lease_expires_at IS NULL)
                ),
                CHECK (
                    (status IN ('succeeded', 'failed') AND completed_at IS NOT NULL)
                    OR (status IN ('pending', 'dispatching', 'unknown') AND completed_at IS NULL)
                )
            );
            CREATE INDEX IF NOT EXISTS platform_sync_outbox_due
                ON platform_sync_outbox (status, next_attempt_at, created_at);
            CREATE INDEX IF NOT EXISTS platform_sync_outbox_binding_event
                ON platform_sync_outbox (
                    organization_id, binding_id, event_id, created_at, outbox_id);
            CREATE INDEX IF NOT EXISTS platform_sync_outbox_org_status
                ON platform_sync_outbox (organization_id, status, updated_at, outbox_id);
            
            INSERT OR IGNORE INTO schema_migrations (version, name, applied_at)
            VALUES (3, 'calendar_sync_state', '2026-12-28T00:00:00.0000000+00:00');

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
