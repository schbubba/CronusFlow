using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace StoryForge.Operations.Data.Migrations;

[DbContext(typeof(OperationsDbContext))]
[Migration("20261228000011_OperationsRunOutboxAndObservations")]
public sealed class OperationsRunOutboxAndObservations : Migration
{
    public const string MigrationId = "20261228000011_OperationsRunOutboxAndObservations";

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""

            CREATE TABLE IF NOT EXISTS operations_outbox (
                organization_id TEXT NOT NULL,
                outbox_id TEXT NOT NULL,
                source_type TEXT NOT NULL CHECK (source_type IN ('work_item', 'operation')),
                source_id TEXT NOT NULL,
                operation_id TEXT NULL,
                work_item_id TEXT NULL,
                project_id TEXT NOT NULL,
                workflow_id TEXT NOT NULL,
                workflow_version TEXT NOT NULL,
                inputs_json TEXT NOT NULL,
                provider TEXT NULL,
                model TEXT NULL,
                connections_json TEXT NULL,
                request_key TEXT NOT NULL,
                actor_type TEXT NOT NULL,
                actor_id TEXT NULL,
                actor_name TEXT NOT NULL,
                actor_user_id TEXT NULL,
                actor_service_identity_id TEXT NULL,
                actor_agent_id TEXT NULL,
                actor_scopes_json TEXT NOT NULL,
                status TEXT NOT NULL CHECK (status IN (
                    'pending', 'dispatching', 'dispatched', 'failed')),
                attempts INTEGER NOT NULL DEFAULT 0 CHECK (attempts >= 0),
                lease_owner TEXT NULL,
                lease_expires_at TEXT NULL,
                next_attempt_at TEXT NOT NULL,
                last_error TEXT NULL,
                run_id TEXT NULL,
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                dispatched_at TEXT NULL,
                PRIMARY KEY (organization_id, outbox_id),
                UNIQUE (organization_id, request_key)
            );
            CREATE INDEX IF NOT EXISTS operations_outbox_due
                ON operations_outbox (status, next_attempt_at, created_at);
            CREATE INDEX IF NOT EXISTS operations_outbox_source
                ON operations_outbox (
                    organization_id, source_type, source_id, created_at, outbox_id);
            CREATE INDEX IF NOT EXISTS operations_outbox_operation
                ON operations_outbox (
                    organization_id, operation_id, created_at, outbox_id);
            CREATE INDEX IF NOT EXISTS operations_outbox_run
                ON operations_outbox (organization_id, run_id);

            CREATE TABLE IF NOT EXISTS operation_run_inbox (
                organization_id TEXT NOT NULL,
                run_id TEXT NOT NULL,
                run_sequence INTEGER NOT NULL CHECK (run_sequence > 0),
                inbox_id TEXT NOT NULL UNIQUE,
                project_id TEXT NULL,
                event_type TEXT NOT NULL,
                status TEXT NULL,
                waiting_step_id TEXT NULL,
                occurred_at TEXT NOT NULL,
                observed_at TEXT NOT NULL,
                PRIMARY KEY (organization_id, run_id, run_sequence)
            );
            CREATE INDEX IF NOT EXISTS operation_run_inbox_run
                ON operation_run_inbox (organization_id, run_id, run_sequence);

            CREATE TABLE IF NOT EXISTS operation_run_states (
                organization_id TEXT NOT NULL,
                run_id TEXT NOT NULL,
                project_id TEXT NULL,
                status TEXT NULL,
                waiting_step_id TEXT NULL,
                last_sequence INTEGER NOT NULL DEFAULT 0 CHECK (last_sequence >= 0),
                observed_at TEXT NOT NULL,
                PRIMARY KEY (organization_id, run_id)
            );
            CREATE INDEX IF NOT EXISTS operation_run_states_org_status
                ON operation_run_states (organization_id, status, observed_at);
            INSERT OR IGNORE INTO schema_migrations (version, name, applied_at)
            VALUES (6, 'operations_run_outbox_and_observations', '2026-12-28T00:00:00.0000000+00:00');

            """);
    }
}
