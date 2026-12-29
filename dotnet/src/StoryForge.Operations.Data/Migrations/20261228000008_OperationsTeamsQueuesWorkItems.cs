using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace StoryForge.Operations.Data.Migrations;

[DbContext(typeof(OperationsDbContext))]
[Migration("20261228000008_OperationsTeamsQueuesWorkItems")]
public sealed class OperationsTeamsQueuesWorkItems : Migration
{
    public const string MigrationId = "20261228000008_OperationsTeamsQueuesWorkItems";

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""

            CREATE TABLE IF NOT EXISTS teams (
                team_id TEXT PRIMARY KEY,
                organization_id TEXT NOT NULL,
                name TEXT NOT NULL,
                description TEXT NULL,
                status TEXT NOT NULL CHECK (status IN ('active', 'disabled')),
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                disabled_at TEXT NULL
            );
            CREATE INDEX IF NOT EXISTS teams_org_status
                ON teams (organization_id, status, name, team_id);
            CREATE TABLE IF NOT EXISTS team_members (
                organization_id TEXT NOT NULL,
                team_id TEXT NOT NULL,
                user_id TEXT NOT NULL,
                created_at TEXT NOT NULL,
                PRIMARY KEY (organization_id, team_id, user_id)
            );
            CREATE TABLE IF NOT EXISTS queues (
                queue_id TEXT PRIMARY KEY,
                organization_id TEXT NOT NULL,
                name TEXT NOT NULL,
                description TEXT NULL,
                status TEXT NOT NULL CHECK (status IN ('active', 'disabled')),
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                disabled_at TEXT NULL
            );
            CREATE INDEX IF NOT EXISTS queues_org_status
                ON queues (organization_id, status, name, queue_id);
            CREATE TABLE IF NOT EXISTS queue_members (
                organization_id TEXT NOT NULL,
                queue_id TEXT NOT NULL,
                user_id TEXT NOT NULL,
                created_at TEXT NOT NULL,
                PRIMARY KEY (organization_id, queue_id, user_id)
            );
            CREATE TABLE IF NOT EXISTS work_items (
                work_item_id TEXT PRIMARY KEY,
                organization_id TEXT NOT NULL,
                operation_id TEXT NULL,
                queue_id TEXT NULL,
                kind TEXT NOT NULL,
                title TEXT NOT NULL,
                description TEXT NULL,
                status TEXT NOT NULL CHECK (status IN (
                    'open', 'assigned', 'in_progress', 'blocked',
                    'waiting_for_decision', 'done', 'cancelled')),
                priority TEXT NOT NULL,
                assignee_type TEXT NULL CHECK (
                    assignee_type IS NULL OR assignee_type IN ('person', 'team', 'queue')),
                assignee_id TEXT NULL,
                due_at TEXT NULL,
                completion_criteria_json TEXT NOT NULL,
                blocked_reason_code TEXT NULL,
                cancellation_reason_code TEXT NULL,
                version INTEGER NOT NULL CHECK (version > 0),
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                completed_at TEXT NULL,
                cancelled_at TEXT NULL,
                CHECK ((assignee_type IS NULL AND assignee_id IS NULL)
                    OR (assignee_type IS NOT NULL AND assignee_id IS NOT NULL))
            );
            CREATE INDEX IF NOT EXISTS work_items_org_updated
                ON work_items (organization_id, updated_at DESC, work_item_id);
            CREATE INDEX IF NOT EXISTS work_items_org_queue
                ON work_items (organization_id, queue_id, status, updated_at DESC);
            CREATE INDEX IF NOT EXISTS work_items_org_assignee
                ON work_items (organization_id, assignee_type, assignee_id, status);
            CREATE INDEX IF NOT EXISTS work_items_org_operation
                ON work_items (organization_id, operation_id, status);
            CREATE INDEX IF NOT EXISTS work_items_org_status
                ON work_items (organization_id, status, due_at);
            CREATE TABLE IF NOT EXISTS work_item_dependencies (
                organization_id TEXT NOT NULL,
                work_item_id TEXT NOT NULL,
                depends_on_work_item_id TEXT NOT NULL,
                created_by_user_id TEXT NULL,
                created_at TEXT NOT NULL,
                PRIMARY KEY (organization_id, work_item_id, depends_on_work_item_id),
                CHECK (work_item_id <> depends_on_work_item_id)
            );
            CREATE INDEX IF NOT EXISTS work_item_dependencies_org_target
                ON work_item_dependencies (organization_id, depends_on_work_item_id);
            CREATE TABLE IF NOT EXISTS work_item_events (
                sequence INTEGER PRIMARY KEY AUTOINCREMENT,
                event_id TEXT NOT NULL UNIQUE,
                organization_id TEXT NOT NULL,
                work_item_id TEXT NOT NULL,
                operation_id TEXT NULL,
                event_type TEXT NOT NULL,
                actor_type TEXT NOT NULL,
                actor_id TEXT NULL,
                summary_code TEXT NOT NULL,
                metadata_json TEXT NOT NULL,
                occurred_at TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS work_item_events_org_item
                ON work_item_events (organization_id, work_item_id, sequence);
            CREATE TABLE IF NOT EXISTS work_item_decisions (
                decision_id TEXT PRIMARY KEY,
                organization_id TEXT NOT NULL,
                work_item_id TEXT NOT NULL,
                operation_id TEXT NULL,
                prompt TEXT NOT NULL,
                due_at TEXT NULL,
                status TEXT NOT NULL CHECK (status IN ('open', 'recorded')),
                outcome TEXT NULL CHECK (
                    outcome IS NULL OR outcome IN ('approved', 'rejected', 'change_requested')),
                note TEXT NULL,
                decider_user_id TEXT NULL,
                created_by_user_id TEXT NULL,
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                decided_at TEXT NULL,
                CHECK ((status = 'open' AND outcome IS NULL)
                    OR (status = 'recorded' AND outcome IS NOT NULL))
            );
            CREATE INDEX IF NOT EXISTS work_item_decisions_org_item
                ON work_item_decisions (organization_id, work_item_id, created_at, decision_id);
            CREATE UNIQUE INDEX IF NOT EXISTS work_item_decisions_one_open
                ON work_item_decisions (organization_id, work_item_id)
                WHERE status = 'open';
            CREATE TRIGGER IF NOT EXISTS work_item_decisions_recorded_immutable
            BEFORE UPDATE ON work_item_decisions
            WHEN OLD.status = 'recorded'
            BEGIN
                SELECT RAISE(ABORT, 'recorded decision is immutable');
            END;
            INSERT OR IGNORE INTO schema_migrations (version, name, applied_at)
            VALUES (3, 'operations_teams_queues_work_items', '2026-12-28T00:00:00.0000000+00:00');

            """);
    }
}
