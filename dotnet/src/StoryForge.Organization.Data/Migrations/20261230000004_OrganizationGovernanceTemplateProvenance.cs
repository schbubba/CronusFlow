using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace StoryForge.Organization.Data.Migrations;

[DbContext(typeof(OrganizationDbContext))]
[Migration("20261230000004_OrganizationGovernanceTemplateProvenance")]
public sealed class OrganizationGovernanceTemplateProvenance : Migration
{
    public const string MigrationId = "20261230000004_OrganizationGovernanceTemplateProvenance";

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(
            """
            ALTER TABLE responsibility_definitions ADD COLUMN source_template_version_id TEXT NULL CHECK (
                source_template_version_id IS NULL
                OR length(source_template_version_id) BETWEEN 1 AND 128);
            ALTER TABLE responsibility_definitions ADD COLUMN source_template_element_key TEXT NULL CHECK (
                source_template_element_key IS NULL
                OR length(source_template_element_key) BETWEEN 1 AND 128);
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(
            """
            ALTER TABLE responsibility_definitions DROP COLUMN source_template_element_key;
            ALTER TABLE responsibility_definitions DROP COLUMN source_template_version_id;
            """);
    }
}
