using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace StoryForge.Organization.Data.Migrations;

[DbContext(typeof(OrganizationDbContext))]
[Migration("20261229000002_OrganizationSyncOutbox")]
public sealed class OrganizationSyncOutbox : Migration
{
    public const string MigrationId = "20261229000002_OrganizationSyncOutbox";

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            CREATE TABLE IF NOT EXISTS organization_sync_outbox (
                sequence INTEGER PRIMARY KEY AUTOINCREMENT,
                outbox_id TEXT NOT NULL UNIQUE CHECK (
                    length(outbox_id) BETWEEN 1 AND 128),
                organization_id TEXT NOT NULL CHECK (
                    length(organization_id) BETWEEN 1 AND 128),
                direction TEXT NOT NULL CHECK (
                    direction IN ('security_to_organization', 'organization_to_security')),
                event_type TEXT NOT NULL CHECK (
                    (direction = 'security_to_organization'
                        AND event_type IN ('profile', 'status', 'deleted'))
                    OR (direction = 'organization_to_security'
                        AND event_type = 'profile')),
                state TEXT NOT NULL DEFAULT 'pending' CHECK (
                    state IN ('pending', 'processed')),
                attempts INTEGER NOT NULL DEFAULT 0 CHECK (attempts >= 0),
                last_error TEXT NULL CHECK (
                    last_error IS NULL OR length(last_error) BETWEEN 1 AND 500),
                occurred_at TEXT NOT NULL,
                created_at TEXT NOT NULL,
                processed_at TEXT NULL
            );

            CREATE INDEX IF NOT EXISTS organization_sync_outbox_pending
                ON organization_sync_outbox (state, sequence);
            CREATE INDEX IF NOT EXISTS organization_sync_outbox_org
                ON organization_sync_outbox (organization_id, state);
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
