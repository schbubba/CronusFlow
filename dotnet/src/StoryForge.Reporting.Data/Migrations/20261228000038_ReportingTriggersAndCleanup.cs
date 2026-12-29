using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace StoryForge.Reporting.Data.Migrations;

[DbContext(typeof(ReportingDbContext))]
[Migration("20261228000038_ReportingTriggersAndCleanup")]
public sealed class ReportingTriggersAndCleanup : Migration
{
    public const string MigrationId = "20261228000038_ReportingTriggersAndCleanup";

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
                    CREATE TABLE IF NOT EXISTS report_generation_triggers (
                organization_id TEXT NOT NULL,
                trigger_record_id TEXT NOT NULL,
                trigger_key TEXT NOT NULL,
                trigger_kind TEXT NOT NULL
                    CHECK (trigger_kind IN ('operations_rule', 'workflow_step')),
                source_type TEXT NOT NULL
                    CHECK (source_type IN ('operations_rule', 'workflow_run')),
                source_id TEXT NOT NULL,
                source_version TEXT NULL,
                source_action_index INTEGER NULL,
                generation_id TEXT NOT NULL,
                project_id TEXT NULL,
                scope_kind TEXT NOT NULL
                    CHECK (scope_kind IN ('organization', 'project')),
                report_key TEXT NOT NULL,
                definition_version INTEGER NOT NULL CHECK (definition_version > 0),
                template_key TEXT NOT NULL,
                template_version INTEGER NOT NULL CHECK (template_version > 0),
                format TEXT NOT NULL CHECK (format IN ('xlsx', 'docx', 'pdf')),
                authority_user_id TEXT NOT NULL,
                authority_organization_id TEXT NOT NULL,
                triggered_at TEXT NOT NULL,
                request_fingerprint TEXT NOT NULL,
                created_at TEXT NOT NULL,
                PRIMARY KEY (organization_id, trigger_record_id),
                UNIQUE (organization_id, trigger_key),
                UNIQUE (organization_id, generation_id)
            );
            CREATE INDEX IF NOT EXISTS report_generation_triggers_source
                ON report_generation_triggers (
                    organization_id, source_type, source_id, created_at, trigger_record_id);
            CREATE INDEX IF NOT EXISTS report_generation_triggers_report
                ON report_generation_triggers (
                    organization_id, report_key, created_at DESC, trigger_record_id);
            CREATE INDEX IF NOT EXISTS report_generation_triggers_project
                ON report_generation_triggers (
                    organization_id, project_id, created_at DESC, trigger_record_id);

            CREATE TABLE IF NOT EXISTS report_trigger_rejected_audit_outbox (
                organization_id TEXT NOT NULL,
                event_id TEXT NOT NULL,
                target_type TEXT NOT NULL,
                target_id TEXT NOT NULL,
                event_type TEXT NOT NULL,
                action TEXT NOT NULL,
                outcome TEXT NOT NULL,
                metadata_json TEXT NOT NULL,
                occurred_at TEXT NOT NULL,
                created_at TEXT NOT NULL,
                PRIMARY KEY (organization_id, event_id)
            );
            CREATE INDEX IF NOT EXISTS report_trigger_rejected_audit_pending
                ON report_trigger_rejected_audit_outbox (
                    created_at, organization_id, event_id);

            CREATE TABLE IF NOT EXISTS reporting_cleanup_state (
                id INTEGER PRIMARY KEY CHECK (id = 1),
                last_cleanup_at TEXT NOT NULL
            );

            INSERT OR IGNORE INTO schema_migrations (version, name, applied_at)
            VALUES (5, 'reporting_triggers_and_cleanup', '2026-12-28T00:00:00.0000000+00:00');

            """);
    }
}
