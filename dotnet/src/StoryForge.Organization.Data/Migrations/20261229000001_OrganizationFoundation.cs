using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace StoryForge.Organization.Data.Migrations;

[DbContext(typeof(OrganizationDbContext))]
[Migration("20261229000001_OrganizationFoundation")]
public sealed class OrganizationFoundation : Migration
{
    public const string MigrationId = "20261229000001_OrganizationFoundation";

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            CREATE TABLE IF NOT EXISTS organizations (
                organization_id TEXT NOT NULL CHECK (
                    length(organization_id) BETWEEN 1 AND 128),
                display_name TEXT NOT NULL CHECK (
                    length(trim(display_name)) BETWEEN 1 AND 200),
                legal_name TEXT NULL CHECK (
                    legal_name IS NULL OR length(legal_name) BETWEEN 1 AND 300),
                description TEXT NULL CHECK (
                    description IS NULL OR length(description) BETWEEN 1 AND 2000),
                organization_kind TEXT NULL CHECK (
                    organization_kind IS NULL OR organization_kind IN (
                        'company', 'department_of_group', 'nonprofit', 'sole_trader', 'other')),
                status TEXT NOT NULL CHECK (
                    status IN ('active', 'disabled', 'removed')),
                timezone TEXT NULL CHECK (
                    timezone IS NULL OR length(timezone) BETWEEN 1 AND 64),
                default_locale TEXT NULL CHECK (
                    default_locale IS NULL OR length(default_locale) BETWEEN 2 AND 16),
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                row_version INTEGER NOT NULL DEFAULT 1 CHECK (row_version > 0),
                CONSTRAINT pk_organizations PRIMARY KEY (organization_id),
                CHECK (updated_at >= created_at)
            );

            CREATE INDEX IF NOT EXISTS organizations_status
                ON organizations (status);
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("StoryForge EF Core migrations are forward-only.");

    protected override void BuildTargetModel(ModelBuilder modelBuilder)
    {
        // Runtime migrations execute the reviewed SQL above. The context model
        // is defined by OrganizationDbContext configurations.
    }
}
