using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace StoryForge.Calendar.Data.Migrations;

[DbContext(typeof(CalendarDbContext))]
[Migration("20261228000022_CalendarFeedsAndConnections")]
public sealed class CalendarFeedsAndConnections : Migration
{
    public const string MigrationId = "20261228000022_CalendarFeedsAndConnections";

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""

            CREATE TABLE IF NOT EXISTS platform_feeds (
                feed_id TEXT PRIMARY KEY,
                organization_id TEXT NOT NULL,
                calendar_id TEXT NOT NULL,
                scope TEXT NOT NULL CHECK (scope IN ('personal', 'organization', 'project')),
                publisher_user_id TEXT NOT NULL,
                field_selection_json TEXT NOT NULL,
                token_selector TEXT NOT NULL,
                token_hash TEXT NOT NULL,
                token_version INTEGER NOT NULL CHECK (token_version > 0),
                status TEXT NOT NULL CHECK (status IN ('active', 'revoked')),
                created_at TEXT NOT NULL,
                rotated_at TEXT NULL,
                revoked_at TEXT NULL,
                updated_at TEXT NOT NULL,
                version INTEGER NOT NULL CHECK (version > 0),
                CHECK (
                    (status = 'revoked' AND revoked_at IS NOT NULL)
                    OR (status = 'active' AND revoked_at IS NULL)
                )
            );
            CREATE UNIQUE INDEX IF NOT EXISTS platform_feeds_token_selector
                ON platform_feeds (token_selector);
            CREATE INDEX IF NOT EXISTS platform_feeds_org_calendar_status
                ON platform_feeds (organization_id, calendar_id, status, feed_id);
            CREATE INDEX IF NOT EXISTS platform_feeds_revoked_retention
                ON platform_feeds (status, revoked_at, organization_id, feed_id);

            CREATE TABLE IF NOT EXISTS platform_connections (
                connection_id TEXT PRIMARY KEY,
                organization_id TEXT NOT NULL,
                owner_user_id TEXT NOT NULL,
                owner_type TEXT NOT NULL CHECK (owner_type IN ('user', 'organization')),
                provider TEXT NOT NULL CHECK (provider = 'google'),
                status TEXT NOT NULL CHECK (
                    status IN ('connected', 'needs_reauth', 'disabled', 'revoked')),
                secret_reference TEXT NULL CHECK (
                    secret_reference IS NULL OR secret_reference LIKE 'vault://%'),
                granted_scopes_json TEXT NOT NULL DEFAULT '[]',
                account_label TEXT NULL,
                version INTEGER NOT NULL CHECK (version > 0),
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                revoked_at TEXT NULL,
                CHECK (
                    (status IN ('connected', 'needs_reauth') AND secret_reference IS NOT NULL)
                    OR (status IN ('disabled', 'revoked') AND secret_reference IS NULL)
                ),
                CHECK (
                    (status = 'revoked' AND revoked_at IS NOT NULL)
                    OR (status <> 'revoked' AND revoked_at IS NULL)
                )
            );
            CREATE INDEX IF NOT EXISTS platform_connections_org_status
                ON platform_connections (organization_id, status, connection_id);

            CREATE TABLE IF NOT EXISTS platform_sync_bindings (
                binding_id TEXT PRIMARY KEY,
                organization_id TEXT NOT NULL,
                connection_id TEXT NOT NULL,
                calendar_id TEXT NOT NULL,
                direction TEXT NOT NULL CHECK (direction IN ('outbound', 'two_way')),
                status TEXT NOT NULL CHECK (status IN ('active', 'paused', 'disabled')),
                external_calendar_id TEXT NOT NULL,
                sync_token TEXT NULL,
                channel_metadata_json TEXT NULL,
                last_success_at TEXT NULL,
                last_error_code TEXT NULL,
                version INTEGER NOT NULL CHECK (version > 0),
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL
            );
            CREATE UNIQUE INDEX IF NOT EXISTS platform_sync_bindings_connection_calendar
                ON platform_sync_bindings (connection_id, calendar_id);
            CREATE INDEX IF NOT EXISTS platform_sync_bindings_org_calendar
                ON platform_sync_bindings (organization_id, calendar_id, status, binding_id);
            CREATE INDEX IF NOT EXISTS platform_sync_bindings_org_connection
                ON platform_sync_bindings (organization_id, connection_id, status, binding_id);
            
            INSERT OR IGNORE INTO schema_migrations (version, name, applied_at)
            VALUES (2, 'calendar_feeds_and_connections', '2026-12-28T00:00:00.0000000+00:00');

            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("StoryForge EF Core migrations are forward-only.");

    protected override void BuildTargetModel(ModelBuilder modelBuilder)
    {
        // Runtime migrations execute the reviewed SQL above. The context model
        // is defined by CalendarDbContext configurations.
    }
}
