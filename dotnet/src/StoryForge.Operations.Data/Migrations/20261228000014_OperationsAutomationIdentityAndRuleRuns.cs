using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace StoryForge.Operations.Data.Migrations;

[DbContext(typeof(OperationsDbContext))]
[Migration("20261228000014_OperationsAutomationIdentityAndRuleRuns")]
public sealed class OperationsAutomationIdentityAndRuleRuns : Migration
{
    public const string MigrationId = "20261228000014_OperationsAutomationIdentityAndRuleRuns";

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""

            CREATE TABLE IF NOT EXISTS automation_identity_designations (
                organization_id TEXT PRIMARY KEY,
                service_identity_id TEXT NOT NULL,
                designated_by_user_id TEXT NULL,
                designated_at TEXT NOT NULL,
                updated_at TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS rule_event_cursors (
                organization_id TEXT PRIMARY KEY,
                last_sequence INTEGER NOT NULL DEFAULT 0,
                updated_at TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS rule_runs (
                rule_run_id TEXT PRIMARY KEY,
                organization_id TEXT NOT NULL,
                rule_id TEXT NOT NULL,
                rule_version INTEGER NOT NULL CHECK (rule_version > 0),
                trigger_id TEXT NULL,
                event_id TEXT NULL,
                event_sequence INTEGER NULL,
                trigger_or_event_key TEXT NOT NULL,
                state_read_at TEXT NOT NULL,
                status TEXT NOT NULL CHECK (
                    status IN ('pending', 'running', 'succeeded', 'not_matched', 'failed')),
                outcome TEXT NULL,
                action_results_json TEXT NOT NULL DEFAULT '[]',
                attempt_count INTEGER NOT NULL DEFAULT 0,
                failure_code TEXT NULL,
                automation_identity_id TEXT NOT NULL,
                claim_owner TEXT NULL,
                lease_token TEXT NULL,
                lease_expires_at TEXT NULL,
                exception_work_item_id TEXT NULL,
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                UNIQUE (organization_id, rule_id, rule_version, trigger_or_event_key)
            );
            CREATE INDEX IF NOT EXISTS rule_runs_org_created
                ON rule_runs (organization_id, created_at DESC, rule_run_id);
            CREATE INDEX IF NOT EXISTS rule_runs_status_lease
                ON rule_runs (status, lease_expires_at);

            CREATE TABLE IF NOT EXISTS rule_run_actions (
                rule_run_action_id TEXT PRIMARY KEY,
                organization_id TEXT NOT NULL,
                rule_run_id TEXT NOT NULL,
                action_index INTEGER NOT NULL CHECK (action_index >= 0),
                action_kind TEXT NOT NULL,
                status TEXT NOT NULL CHECK (
                    status IN ('succeeded', 'denied', 'failed')),
                target_type TEXT NULL,
                target_id TEXT NULL,
                result_code TEXT NULL,
                result_json TEXT NOT NULL DEFAULT '{}',
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                UNIQUE (rule_run_id, action_index)
            );
            CREATE INDEX IF NOT EXISTS rule_run_actions_run
                ON rule_run_actions (organization_id, rule_run_id, action_index);
            INSERT OR IGNORE INTO schema_migrations (version, name, applied_at)
            VALUES (9, 'operations_automation_identity_and_rule_runs', '2026-12-28T00:00:00.0000000+00:00');

            """);
    }
}
