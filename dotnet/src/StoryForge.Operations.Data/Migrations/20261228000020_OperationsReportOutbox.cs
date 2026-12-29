using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace StoryForge.Operations.Data.Migrations;

[DbContext(typeof(OperationsDbContext))]
[Migration("20261228000020_OperationsReportOutbox")]
public sealed class OperationsReportOutbox : Migration
{
    public const string MigrationId = "20261228000020_OperationsReportOutbox";

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""

            ALTER TABLE rule_versions
                ADD COLUMN reporting_authority_user_id TEXT NULL;

            CREATE TABLE IF NOT EXISTS operations_report_outbox (
                organization_id TEXT NOT NULL,
                outbox_id TEXT NOT NULL,
                rule_run_id TEXT NOT NULL,
                rule_id TEXT NOT NULL,
                rule_version INTEGER NOT NULL CHECK (rule_version > 0),
                action_index INTEGER NOT NULL CHECK (action_index >= 0),
                request_key TEXT NOT NULL,
                project_id TEXT NULL,
                report_key TEXT NOT NULL,
                definition_version INTEGER NOT NULL CHECK (definition_version > 0),
                template_key TEXT NOT NULL,
                template_version INTEGER NOT NULL CHECK (template_version > 0),
                format TEXT NOT NULL CHECK (format IN ('xlsx', 'docx', 'pdf')),
                parameters_json TEXT NULL,
                time_zone TEXT NULL,
                locale TEXT NULL,
                triggered_at TEXT NOT NULL,
                authority_user_id TEXT NOT NULL,
                status TEXT NOT NULL CHECK (
                    status IN ('pending', 'dispatching', 'dispatched', 'failed')),
                attempts INTEGER NOT NULL DEFAULT 0 CHECK (attempts >= 0),
                lease_owner TEXT NULL,
                lease_expires_at TEXT NULL,
                next_attempt_at TEXT NOT NULL,
                last_error_code TEXT NULL,
                generation_id TEXT NULL,
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                dispatched_at TEXT NULL,
                PRIMARY KEY (organization_id, outbox_id),
                UNIQUE (organization_id, request_key),
                CHECK (
                    (status IN ('pending', 'dispatching')
                     AND parameters_json IS NOT NULL)
                    OR (status IN ('dispatched', 'failed')
                     AND parameters_json IS NULL)
                )
            );
            CREATE INDEX IF NOT EXISTS operations_report_outbox_due
                ON operations_report_outbox (status, next_attempt_at, created_at);
            CREATE INDEX IF NOT EXISTS operations_report_outbox_rule_run
                ON operations_report_outbox (organization_id, rule_run_id, action_index);
            INSERT OR IGNORE INTO schema_migrations (version, name, applied_at)
            VALUES (15, 'operations_report_outbox', '2026-12-28T00:00:00.0000000+00:00');

            """);
    }
}
