using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace StoryForge.Operations.Data.Migrations;

[DbContext(typeof(OperationsDbContext))]
[Migration("20261228000019_OperationsSavedViews")]
public sealed class OperationsSavedViews : Migration
{
    public const string MigrationId = "20261228000019_OperationsSavedViews";

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""

            CREATE TABLE IF NOT EXISTS operations_saved_views (
                organization_id TEXT NOT NULL,
                view_id TEXT NOT NULL,
                owner_user_id TEXT NOT NULL,
                name TEXT NOT NULL,
                view_type TEXT NOT NULL CHECK (
                    view_type IN ('today', 'overdue', 'work_items', 'queues',
                        'operations', 'commitments', 'resources', 'reservations', 'events')),
                filters_json TEXT NOT NULL,
                display_json TEXT NOT NULL,
                shared INTEGER NOT NULL CHECK (shared IN (0, 1)),
                version INTEGER NOT NULL CHECK (version > 0),
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                PRIMARY KEY (organization_id, view_id)
            );
            CREATE INDEX IF NOT EXISTS operations_saved_views_org_type
                ON operations_saved_views (organization_id, view_type, shared, updated_at DESC);
            CREATE INDEX IF NOT EXISTS operations_saved_views_org_owner
                ON operations_saved_views (organization_id, owner_user_id, updated_at DESC);
            INSERT OR IGNORE INTO schema_migrations (version, name, applied_at)
            VALUES (14, 'operations_saved_views', '2026-12-28T00:00:00.0000000+00:00');

            """);
    }
}
