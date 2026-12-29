using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace StoryForge.Reporting.Data.Migrations;

[DbContext(typeof(ReportingDbContext))]
[Migration("20261228000035_ReportingBrandingAndProjectOverrides")]
public sealed class ReportingBrandingAndProjectOverrides : Migration
{
    public const string MigrationId = "20261228000035_ReportingBrandingAndProjectOverrides";

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
                    CREATE TABLE IF NOT EXISTS report_branding (
                organization_id TEXT PRIMARY KEY,
                branding_json TEXT NOT NULL,
                updated_at TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS report_project_template_overrides (
                organization_id TEXT NOT NULL,
                project_id TEXT NOT NULL,
                template_key TEXT NOT NULL,
                template_version INTEGER NOT NULL CHECK (template_version > 0),
                updated_at TEXT NOT NULL,
                PRIMARY KEY (organization_id, project_id)
            );

            INSERT OR IGNORE INTO schema_migrations (version, name, applied_at)
            VALUES (2, 'reporting_branding_and_project_overrides', '2026-12-28T00:00:00.0000000+00:00');

            """);
    }
}
