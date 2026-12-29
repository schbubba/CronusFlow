using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace StoryForge.Reporting.Data.Migrations;

[DbContext(typeof(ReportingDbContext))]
[Migration("20261228000037_ReportingGenerationAuditOutbox")]
public sealed class ReportingGenerationAuditOutbox : Migration
{
    public const string MigrationId = "20261228000037_ReportingGenerationAuditOutbox";

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
                    CREATE TABLE IF NOT EXISTS report_generation_audit_outbox (
                organization_id TEXT NOT NULL,
                event_id TEXT NOT NULL,
                generation_id TEXT NOT NULL,
                event_type TEXT NOT NULL,
                action TEXT NOT NULL,
                outcome TEXT NOT NULL,
                metadata_json TEXT NOT NULL,
                occurred_at TEXT NOT NULL,
                created_at TEXT NOT NULL,
                PRIMARY KEY (organization_id, event_id)
            );
            CREATE INDEX IF NOT EXISTS report_generation_audit_outbox_pending
                ON report_generation_audit_outbox (
                    created_at, organization_id, event_id);

            INSERT OR IGNORE INTO schema_migrations (version, name, applied_at)
            VALUES (4, 'reporting_generation_audit_outbox', '2026-12-28T00:00:00.0000000+00:00');

            """);
    }
}
