using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace StoryForge.Operations.Data.Migrations;

[DbContext(typeof(OperationsDbContext))]
[Migration("20261228000015_OperationsTimeTriggers")]
public sealed class OperationsTimeTriggers : Migration
{
    public const string MigrationId = "20261228000015_OperationsTimeTriggers";

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""

            ALTER TABLE triggers ADD COLUMN next_due_at TEXT NULL;
            ALTER TABLE triggers ADD COLUMN last_fired_at TEXT NULL;
            ALTER TABLE triggers ADD COLUMN status TEXT NOT NULL DEFAULT 'scheduled'
                CHECK (status IN (
                    'scheduled', 'due', 'running', 'succeeded', 'failed',
                    'disabled', 'cancelled'));
            ALTER TABLE triggers ADD COLUMN catch_up_policy TEXT NOT NULL DEFAULT 'latest'
                CHECK (catch_up_policy IN ('latest', 'skip', 'all'));
            ALTER TABLE triggers ADD COLUMN catch_up_limit INTEGER NOT NULL DEFAULT 5
                CHECK (catch_up_limit BETWEEN 1 AND 100);
            ALTER TABLE triggers ADD COLUMN retry_max_attempts INTEGER NOT NULL DEFAULT 3
                CHECK (retry_max_attempts BETWEEN 1 AND 10);
            ALTER TABLE triggers ADD COLUMN retry_base_seconds INTEGER NOT NULL DEFAULT 5
                CHECK (retry_base_seconds BETWEEN 1 AND 300);
            ALTER TABLE triggers ADD COLUMN claimed_by TEXT NULL;
            ALTER TABLE triggers ADD COLUMN claimed_at TEXT NULL;
            ALTER TABLE triggers ADD COLUMN claimed_scheduled_for TEXT NULL;
            ALTER TABLE triggers ADD COLUMN lease_token TEXT NULL;
            ALTER TABLE triggers ADD COLUMN lease_expires_at TEXT NULL;
            ALTER TABLE triggers ADD COLUMN attempt_count INTEGER NOT NULL DEFAULT 0;
            ALTER TABLE triggers ADD COLUMN failure_code TEXT NULL;
            ALTER TABLE triggers ADD COLUMN last_outcome TEXT NULL;
            ALTER TABLE triggers ADD COLUMN scheduled_reference_at TEXT NULL;
            ALTER TABLE triggers ADD COLUMN last_skipped_count INTEGER NOT NULL DEFAULT 0;
            ALTER TABLE triggers ADD COLUMN last_skipped_first_for TEXT NULL;
            ALTER TABLE triggers ADD COLUMN last_skipped_last_for TEXT NULL;
            ALTER TABLE triggers ADD COLUMN catch_up_remaining INTEGER NOT NULL DEFAULT 0;

            UPDATE triggers SET status = 'disabled' WHERE enabled = 0;

            CREATE INDEX IF NOT EXISTS triggers_due
                ON triggers (kind, enabled, next_due_at, organization_id);
            CREATE INDEX IF NOT EXISTS triggers_lease
                ON triggers (kind, status, lease_expires_at);

            CREATE TABLE IF NOT EXISTS trigger_fires (
                trigger_fire_id TEXT PRIMARY KEY,
                organization_id TEXT NOT NULL,
                trigger_id TEXT NOT NULL,
                scheduled_for TEXT NOT NULL,
                status TEXT NOT NULL CHECK (
                    status IN ('claimed', 'succeeded', 'not_matched', 'failed', 'skipped')),
                rule_run_id TEXT NULL,
                lease_token TEXT NULL,
                failure_code TEXT NULL,
                outcome TEXT NULL,
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                UNIQUE (trigger_id, scheduled_for)
            );
            CREATE INDEX IF NOT EXISTS trigger_fires_org
                ON trigger_fires (organization_id, trigger_id, scheduled_for);
            INSERT OR IGNORE INTO schema_migrations (version, name, applied_at)
            VALUES (10, 'operations_time_triggers', '2026-12-28T00:00:00.0000000+00:00');

            """);
    }
}
