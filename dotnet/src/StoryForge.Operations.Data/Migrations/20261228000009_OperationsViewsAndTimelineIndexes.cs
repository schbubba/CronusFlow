using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace StoryForge.Operations.Data.Migrations;

[DbContext(typeof(OperationsDbContext))]
[Migration("20261228000009_OperationsViewsAndTimelineIndexes")]
public sealed class OperationsViewsAndTimelineIndexes : Migration
{
    public const string MigrationId = "20261228000009_OperationsViewsAndTimelineIndexes";

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""

            CREATE INDEX IF NOT EXISTS operation_timeline_org_sequence
                ON operation_timeline (organization_id, sequence DESC);
            CREATE INDEX IF NOT EXISTS operation_timeline_org_operation_sequence
                ON operation_timeline (organization_id, operation_id, sequence);
            CREATE INDEX IF NOT EXISTS work_items_org_due
                ON work_items (organization_id, due_at, status);
            CREATE INDEX IF NOT EXISTS work_item_decisions_org_status_due
                ON work_item_decisions (organization_id, status, due_at);
            CREATE INDEX IF NOT EXISTS commitments_org_due
                ON commitments (organization_id, due_at, state);
            INSERT OR IGNORE INTO schema_migrations (version, name, applied_at)
            VALUES (4, 'operations_views_and_timeline_indexes', '2026-12-28T00:00:00.0000000+00:00');

            """);
    }
}
