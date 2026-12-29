using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace StoryForge.Reporting.Data.Migrations;

[DbContext(typeof(ReportingDbContext))]
[Migration("20261228000036_ReportingGenerationRequests")]
public sealed class ReportingGenerationRequests : Migration
{
    public const string MigrationId = "20261228000036_ReportingGenerationRequests";

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
                    ALTER TABLE report_generation_jobs
                ADD COLUMN row_version INTEGER NOT NULL DEFAULT 0;
            CREATE TABLE IF NOT EXISTS report_generation_requests (
                organization_id TEXT NOT NULL,
                generation_id TEXT NOT NULL,
                initiator_type TEXT NOT NULL,
                initiator_id TEXT NOT NULL,
                initiator_name TEXT NOT NULL,
                initiator_organization_id TEXT NULL,
                parameters_json TEXT NOT NULL,
                as_of TEXT NOT NULL,
                time_zone TEXT NOT NULL,
                locale TEXT NOT NULL,
                request_kind TEXT NOT NULL
                    CHECK (request_kind IN ('generate', 'refresh', 'regenerate')),
                previous_generation_id TEXT NULL,
                created_at TEXT NOT NULL,
                PRIMARY KEY (organization_id, generation_id)
            );
            CREATE INDEX IF NOT EXISTS report_generation_requests_previous
                ON report_generation_requests (
                    organization_id, previous_generation_id);

            INSERT OR IGNORE INTO schema_migrations (version, name, applied_at)
            VALUES (3, 'reporting_generation_requests', '2026-12-28T00:00:00.0000000+00:00');

            """);
    }
}
