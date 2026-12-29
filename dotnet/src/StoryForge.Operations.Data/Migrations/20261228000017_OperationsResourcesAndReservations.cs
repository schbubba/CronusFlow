using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace StoryForge.Operations.Data.Migrations;

[DbContext(typeof(OperationsDbContext))]
[Migration("20261228000017_OperationsResourcesAndReservations")]
public sealed class OperationsResourcesAndReservations : Migration
{
    public const string MigrationId = "20261228000017_OperationsResourcesAndReservations";

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""

            CREATE TABLE IF NOT EXISTS resource_types (
                resource_type_id TEXT PRIMARY KEY,
                organization_id TEXT NOT NULL,
                type_key TEXT NOT NULL,
                name TEXT NOT NULL,
                description TEXT NULL,
                capacity_shape TEXT NOT NULL CHECK (
                    capacity_shape IN ('calendar_time', 'quantity', 'external_slot')),
                max_capacity INTEGER NOT NULL CHECK (max_capacity BETWEEN 1 AND 1000000),
                default_capacity INTEGER NOT NULL CHECK (
                    default_capacity BETWEEN 1 AND max_capacity),
                allow_same_operation_overlap INTEGER NOT NULL CHECK (
                    allow_same_operation_overlap IN (0, 1)),
                default_setup_buffer_seconds INTEGER NOT NULL CHECK (
                    default_setup_buffer_seconds BETWEEN 0 AND 86400),
                default_teardown_buffer_seconds INTEGER NOT NULL CHECK (
                    default_teardown_buffer_seconds BETWEEN 0 AND 86400),
                default_min_gap_seconds INTEGER NOT NULL CHECK (
                    default_min_gap_seconds BETWEEN 0 AND 604800),
                version INTEGER NOT NULL CHECK (version > 0),
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                UNIQUE (organization_id, type_key)
            );
            CREATE INDEX IF NOT EXISTS resource_types_org_name
                ON resource_types (organization_id, name COLLATE NOCASE, resource_type_id);

            CREATE TABLE IF NOT EXISTS resources (
                resource_id TEXT PRIMARY KEY,
                organization_id TEXT NOT NULL,
                resource_type_id TEXT NOT NULL,
                name TEXT NOT NULL,
                description TEXT NULL,
                status TEXT NOT NULL CHECK (status IN ('active', 'disabled')),
                time_zone TEXT NOT NULL,
                calendar_id TEXT NULL,
                reference_type TEXT NULL,
                reference_id TEXT NULL,
                capacity INTEGER NOT NULL CHECK (capacity BETWEEN 0 AND 1000000),
                location TEXT NULL,
                weekly_windows_json TEXT NOT NULL,
                exceptions_json TEXT NOT NULL,
                setup_buffer_seconds INTEGER NOT NULL CHECK (
                    setup_buffer_seconds BETWEEN 0 AND 86400),
                teardown_buffer_seconds INTEGER NOT NULL CHECK (
                    teardown_buffer_seconds BETWEEN 0 AND 86400),
                min_gap_seconds INTEGER NOT NULL CHECK (
                    min_gap_seconds BETWEEN 0 AND 604800),
                allow_same_operation_overlap INTEGER NOT NULL CHECK (
                    allow_same_operation_overlap IN (0, 1)),
                version INTEGER NOT NULL CHECK (version > 0),
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS resources_org_name
                ON resources (organization_id, name COLLATE NOCASE, resource_id);
            CREATE INDEX IF NOT EXISTS resources_org_type
                ON resources (organization_id, resource_type_id, resource_id);
            CREATE INDEX IF NOT EXISTS resources_org_calendar
                ON resources (organization_id, calendar_id);
            CREATE INDEX IF NOT EXISTS resources_org_status
                ON resources (organization_id, status, resource_id);

            CREATE TABLE IF NOT EXISTS reservation_sets (
                reservation_set_id TEXT PRIMARY KEY,
                organization_id TEXT NOT NULL,
                status TEXT NOT NULL CHECK (
                    status IN ('held', 'confirmed', 'cancelled', 'fulfilled', 'no_show', 'expired')),
                version INTEGER NOT NULL CHECK (version > 0),
                operation_id TEXT NULL,
                commitment_id TEXT NULL,
                work_item_id TEXT NULL,
                hold_expires_at TEXT NULL,
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                cancelled_at TEXT NULL,
                fulfilled_at TEXT NULL,
                no_show_at TEXT NULL
            );
            CREATE INDEX IF NOT EXISTS reservation_sets_org_updated
                ON reservation_sets (organization_id, updated_at DESC, reservation_set_id);
            CREATE INDEX IF NOT EXISTS reservation_sets_org_status
                ON reservation_sets (organization_id, status, updated_at DESC);
            CREATE INDEX IF NOT EXISTS reservation_sets_org_operation
                ON reservation_sets (organization_id, operation_id);
            CREATE INDEX IF NOT EXISTS reservation_sets_org_commitment
                ON reservation_sets (organization_id, commitment_id);
            CREATE INDEX IF NOT EXISTS reservation_sets_org_work_item
                ON reservation_sets (organization_id, work_item_id);
            CREATE INDEX IF NOT EXISTS reservation_sets_org_hold_expiry
                ON reservation_sets (organization_id, status, hold_expires_at);

            CREATE TABLE IF NOT EXISTS reservations (
                reservation_id TEXT PRIMARY KEY,
                organization_id TEXT NOT NULL,
                reservation_set_id TEXT NOT NULL,
                resource_id TEXT NOT NULL,
                resource_type_id TEXT NOT NULL,
                operation_id TEXT NULL,
                commitment_id TEXT NULL,
                work_item_id TEXT NULL,
                quantity INTEGER NOT NULL CHECK (quantity > 0),
                start_at TEXT NOT NULL,
                end_at TEXT NOT NULL,
                blocked_start_at TEXT NOT NULL,
                blocked_end_at TEXT NOT NULL,
                status TEXT NOT NULL CHECK (
                    status IN ('held', 'confirmed', 'cancelled', 'fulfilled', 'no_show', 'expired')),
                version INTEGER NOT NULL CHECK (version > 0),
                hold_expires_at TEXT NULL,
                setup_buffer_seconds INTEGER NOT NULL CHECK (
                    setup_buffer_seconds BETWEEN 0 AND 86400),
                teardown_buffer_seconds INTEGER NOT NULL CHECK (
                    teardown_buffer_seconds BETWEEN 0 AND 86400),
                min_gap_seconds INTEGER NOT NULL CHECK (
                    min_gap_seconds BETWEEN 0 AND 604800),
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                UNIQUE (organization_id, reservation_set_id, resource_id)
            );
            CREATE INDEX IF NOT EXISTS reservations_org_resource_status_interval
                ON reservations (organization_id, resource_id, status, start_at, end_at);
            CREATE INDEX IF NOT EXISTS reservations_org_resource_blocked
                ON reservations (organization_id, resource_id, status, blocked_start_at, blocked_end_at);
            CREATE INDEX IF NOT EXISTS reservations_org_set
                ON reservations (organization_id, reservation_set_id, reservation_id);
            CREATE INDEX IF NOT EXISTS reservations_org_resource
                ON reservations (organization_id, resource_id, reservation_id);
            INSERT OR IGNORE INTO schema_migrations (version, name, applied_at)
            VALUES (12, 'operations_resources_and_reservations', '2026-12-28T00:00:00.0000000+00:00');

            """);
    }
}
