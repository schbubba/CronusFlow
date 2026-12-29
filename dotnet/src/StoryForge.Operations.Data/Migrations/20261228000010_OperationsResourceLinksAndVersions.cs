using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace StoryForge.Operations.Data.Migrations;

[DbContext(typeof(OperationsDbContext))]
[Migration("20261228000010_OperationsResourceLinksAndVersions")]
public sealed class OperationsResourceLinksAndVersions : Migration
{
    public const string MigrationId = "20261228000010_OperationsResourceLinksAndVersions";

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""

            CREATE TABLE operation_links_next (
                organization_id TEXT NOT NULL,
                link_id TEXT NOT NULL,
                operation_id TEXT NULL,
                source_type TEXT NOT NULL,
                source_id TEXT NOT NULL,
                target_type TEXT NOT NULL,
                target_id TEXT NOT NULL,
                target_version INTEGER NULL,
                relation TEXT NOT NULL,
                created_by_user_id TEXT NULL,
                created_at TEXT NOT NULL,
                PRIMARY KEY (organization_id, link_id)
            );
            INSERT INTO operation_links_next (
                organization_id, link_id, operation_id, source_type, source_id,
                target_type, target_id, target_version, relation,
                created_by_user_id, created_at)
            SELECT organization_id, link_id, operation_id, source_type, source_id,
                   target_type, target_id, NULL, relation,
                   created_by_user_id, created_at
            FROM operation_links;
            DROP TABLE operation_links;
            ALTER TABLE operation_links_next RENAME TO operation_links;
            CREATE INDEX IF NOT EXISTS operation_links_org_operation
                ON operation_links (organization_id, operation_id, created_at, link_id);
            CREATE INDEX IF NOT EXISTS operation_links_org_source
                ON operation_links (
                    organization_id, source_type, source_id, created_at, link_id);
            CREATE UNIQUE INDEX IF NOT EXISTS operation_links_unique_target
                ON operation_links (
                    organization_id, source_type, source_id,
                    target_type, target_id, relation,
                    COALESCE(target_version, 0));
            INSERT OR IGNORE INTO schema_migrations (version, name, applied_at)
            VALUES (5, 'operations_resource_links_and_versions', '2026-12-28T00:00:00.0000000+00:00');

            """);
    }
}
