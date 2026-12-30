using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace StoryForge.Workforce.Data.Migrations;

[DbContext(typeof(WorkforceDbContext))]
[Migration("20261230000002_WorkforceTemplateProvenance")]
public sealed class WorkforceTemplateProvenance : Migration
{
    public const string MigrationId = "20261230000002_WorkforceTemplateProvenance";

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(
            """
            ALTER TABLE job_definitions ADD COLUMN source_template_version_id TEXT NULL CHECK (
                source_template_version_id IS NULL
                OR length(source_template_version_id) BETWEEN 1 AND 128);
            ALTER TABLE job_definitions ADD COLUMN source_template_element_key TEXT NULL CHECK (
                source_template_element_key IS NULL
                OR length(source_template_element_key) BETWEEN 1 AND 128);
            ALTER TABLE job_definition_versions ADD COLUMN source_template_version_id TEXT NULL CHECK (
                source_template_version_id IS NULL
                OR length(source_template_version_id) BETWEEN 1 AND 128);
            ALTER TABLE job_definition_versions ADD COLUMN source_template_element_key TEXT NULL CHECK (
                source_template_element_key IS NULL
                OR length(source_template_element_key) BETWEEN 1 AND 128);
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(
            """
            ALTER TABLE job_definitions DROP COLUMN source_template_element_key;
            ALTER TABLE job_definitions DROP COLUMN source_template_version_id;
            ALTER TABLE job_definition_versions DROP COLUMN source_template_element_key;
            ALTER TABLE job_definition_versions DROP COLUMN source_template_version_id;
            """);
    }
}
