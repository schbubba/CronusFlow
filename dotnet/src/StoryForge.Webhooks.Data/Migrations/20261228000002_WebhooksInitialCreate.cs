using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace StoryForge.Webhooks.Data.Migrations;

[DbContext(typeof(WebhooksDbContext))]
[Migration("20261228000002_WebhooksInitialCreate")]
public sealed class InitialCreate : Migration
{
    public const string MigrationId = "20261228000002_WebhooksInitialCreate";

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            CREATE TABLE IF NOT EXISTS schema_migrations (
                version INTEGER PRIMARY KEY,
                name TEXT NOT NULL,
                applied_at TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS webhook_subscriptions (
                organization_id TEXT NOT NULL,
                subscription_id TEXT NOT NULL,
                name TEXT NOT NULL CHECK (length(name) BETWEEN 1 AND 120),
                project_id TEXT NULL,
                target_url TEXT NOT NULL CHECK (length(target_url) BETWEEN 1 AND 1024),
                event_types_json TEXT NOT NULL CHECK (length(event_types_json) > 2),
                schema_version INTEGER NOT NULL CHECK (schema_version = 1),
                secret_reference TEXT NOT NULL CHECK (
                    secret_reference LIKE 'vault://webhooks/subscriptions/%'),
                status TEXT NOT NULL CHECK (status IN ('active', 'disabled', 'deleted')),
                version INTEGER NOT NULL CHECK (version > 0),
                secret_updated_at TEXT NULL,
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                deleted_at TEXT NULL,
                PRIMARY KEY (organization_id, subscription_id),
                CHECK (
                    (status = 'deleted' AND deleted_at IS NOT NULL)
                    OR (status <> 'deleted' AND deleted_at IS NULL)
                )
            );
            CREATE UNIQUE INDEX IF NOT EXISTS webhook_subscriptions_org_name
                ON webhook_subscriptions (organization_id, name COLLATE NOCASE)
                WHERE status <> 'deleted';
            CREATE INDEX IF NOT EXISTS webhook_subscriptions_org_status
                ON webhook_subscriptions (organization_id, status, created_at, subscription_id);

            CREATE TABLE IF NOT EXISTS webhook_inbound_endpoints (
                organization_id TEXT NOT NULL,
                endpoint_id TEXT NOT NULL,
                name TEXT NOT NULL CHECK (length(name) BETWEEN 1 AND 120),
                project_id TEXT NOT NULL,
                workflow_id TEXT NOT NULL,
                workflow_version TEXT NOT NULL CHECK (
                    length(workflow_version) BETWEEN 1 AND 64),
                service_identity_id TEXT NOT NULL,
                input_mapping_json TEXT NOT NULL CHECK (length(input_mapping_json) > 0),
                secret_reference TEXT NOT NULL CHECK (
                    secret_reference LIKE 'vault://webhooks/inbound/%'),
                status TEXT NOT NULL CHECK (status IN ('active', 'disabled', 'deleted')),
                max_body_bytes INTEGER NOT NULL CHECK (
                    max_body_bytes BETWEEN 256 AND 1048576),
                rate_limit_per_minute INTEGER NOT NULL CHECK (
                    rate_limit_per_minute BETWEEN 1 AND 600),
                replay_window_seconds INTEGER NOT NULL CHECK (
                    replay_window_seconds BETWEEN 30 AND 86400),
                version INTEGER NOT NULL CHECK (version > 0),
                secret_updated_at TEXT NULL,
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                deleted_at TEXT NULL,
                PRIMARY KEY (organization_id, endpoint_id),
                CHECK (
                    (status = 'deleted' AND deleted_at IS NOT NULL)
                    OR (status <> 'deleted' AND deleted_at IS NULL)
                )
            );
            CREATE UNIQUE INDEX IF NOT EXISTS webhook_inbound_endpoints_org_name
                ON webhook_inbound_endpoints (organization_id, name COLLATE NOCASE)
                WHERE status <> 'deleted';
            CREATE INDEX IF NOT EXISTS webhook_inbound_endpoints_org_status
                ON webhook_inbound_endpoints (organization_id, status, created_at, endpoint_id);

            CREATE TABLE IF NOT EXISTS webhook_idempotency_keys (
                organization_id TEXT NOT NULL,
                idempotency_key TEXT NOT NULL,
                request_fingerprint TEXT NOT NULL,
                response_status INTEGER NOT NULL CHECK (
                    response_status BETWEEN 100 AND 599),
                response_content_type TEXT NOT NULL,
                response_location TEXT NULL,
                response_body TEXT NULL,
                resource_id TEXT NULL,
                created_at TEXT NOT NULL,
                PRIMARY KEY (organization_id, idempotency_key)
            );
            CREATE INDEX IF NOT EXISTS webhook_idempotency_keys_created
                ON webhook_idempotency_keys (organization_id, created_at, idempotency_key);

            INSERT OR IGNORE INTO schema_migrations (version, name, applied_at)
            VALUES (1, 'webhooks_foundation', strftime('%Y-%m-%dT%H:%M:%fZ', 'now'));
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("StoryForge EF Core migrations are forward-only.");

    protected override void BuildTargetModel(ModelBuilder modelBuilder)
    {
        // Runtime migrations execute the reviewed SQL above. The context model
        // is defined by WebhooksDbContext configurations.
    }
}
