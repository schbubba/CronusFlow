using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace StoryForge.Webhooks.Data.Migrations;

[DbContext(typeof(WebhooksDbContext))]
[Migration("20261228000003_WebhooksDeliveryHistory")]
public sealed class DeliveryHistory : Migration
{
    public const string MigrationId = "20261228000003_WebhooksDeliveryHistory";

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            CREATE TABLE IF NOT EXISTS webhook_events (
                event_id TEXT NOT NULL PRIMARY KEY,
                organization_id TEXT NOT NULL,
                project_id TEXT NULL,
                event_type TEXT NOT NULL,
                schema_version INTEGER NOT NULL CHECK (schema_version = 1),
                event_key TEXT NOT NULL UNIQUE CHECK (
                    length(event_key) BETWEEN 1 AND 256),
                subject_type TEXT NOT NULL,
                subject_id TEXT NOT NULL,
                payload_json TEXT NOT NULL CHECK (
                    length(payload_json) > 0 AND length(payload_json) <= 16384),
                occurred_at TEXT NOT NULL,
                captured_at TEXT NOT NULL,
                expires_at TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS webhook_events_org_captured
                ON webhook_events (organization_id, captured_at, event_id);
            CREATE INDEX IF NOT EXISTS webhook_events_org_type
                ON webhook_events (organization_id, event_type, occurred_at);
            CREATE INDEX IF NOT EXISTS webhook_events_expires
                ON webhook_events (expires_at);

            CREATE TABLE IF NOT EXISTS webhook_deliveries (
                delivery_id TEXT NOT NULL PRIMARY KEY,
                organization_id TEXT NOT NULL,
                subscription_id TEXT NOT NULL,
                event_id TEXT NOT NULL,
                idempotency_key TEXT NOT NULL CHECK (
                    length(idempotency_key) BETWEEN 1 AND 128),
                status TEXT NOT NULL CHECK (
                    status IN ('pending', 'dispatching', 'succeeded', 'failed', 'unknown')),
                attempts INTEGER NOT NULL CHECK (attempts >= 0),
                timeout_seconds INTEGER NOT NULL CHECK (
                    timeout_seconds BETWEEN 1 AND 60),
                lease_owner TEXT NULL,
                lease_expires_at TEXT NULL,
                next_attempt_at TEXT NOT NULL,
                last_error_code TEXT NULL,
                last_error TEXT NULL,
                response_status INTEGER NULL CHECK (
                    response_status BETWEEN 100 AND 599),
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                completed_at TEXT NULL,
                expires_at TEXT NOT NULL,
                UNIQUE (subscription_id, event_id),
                UNIQUE (organization_id, idempotency_key),
                CHECK (
                    (status = 'dispatching' AND lease_owner IS NOT NULL AND lease_expires_at IS NOT NULL)
                    OR (status <> 'dispatching' AND lease_owner IS NULL AND lease_expires_at IS NULL)
                )
            );
            CREATE INDEX IF NOT EXISTS webhook_deliveries_due
                ON webhook_deliveries (status, next_attempt_at, lease_expires_at);
            CREATE INDEX IF NOT EXISTS webhook_deliveries_org_created
                ON webhook_deliveries (organization_id, created_at, delivery_id);
            CREATE INDEX IF NOT EXISTS webhook_deliveries_subscription
                ON webhook_deliveries (organization_id, subscription_id, created_at);
            CREATE INDEX IF NOT EXISTS webhook_deliveries_event
                ON webhook_deliveries (event_id);
            CREATE INDEX IF NOT EXISTS webhook_deliveries_expires
                ON webhook_deliveries (expires_at);

            CREATE TABLE IF NOT EXISTS webhook_delivery_exceptions (
                exception_id TEXT NOT NULL PRIMARY KEY,
                organization_id TEXT NOT NULL,
                delivery_id TEXT NOT NULL UNIQUE,
                subscription_id TEXT NOT NULL,
                status TEXT NOT NULL CHECK (status IN ('open', 'resolved')),
                reason_code TEXT NOT NULL,
                detail TEXT NOT NULL,
                resolution_note TEXT NULL,
                created_at TEXT NOT NULL,
                resolved_at TEXT NULL,
                updated_at TEXT NOT NULL,
                CHECK (
                    (status = 'resolved' AND resolved_at IS NOT NULL
                        AND resolution_note IS NOT NULL AND length(resolution_note) > 0)
                    OR (status = 'open' AND resolved_at IS NULL AND resolution_note IS NULL)
                )
            );
            CREATE INDEX IF NOT EXISTS webhook_delivery_exceptions_org_status
                ON webhook_delivery_exceptions (organization_id, status, created_at, exception_id);
            CREATE INDEX IF NOT EXISTS webhook_delivery_exceptions_resolved
                ON webhook_delivery_exceptions (resolved_at);

            CREATE TABLE IF NOT EXISTS webhook_event_cursors (
                organization_id TEXT NOT NULL,
                source TEXT NOT NULL CHECK (length(source) BETWEEN 1 AND 64),
                last_sequence INTEGER NOT NULL CHECK (last_sequence >= 0),
                updated_at TEXT NOT NULL,
                PRIMARY KEY (organization_id, source)
            );

            INSERT OR IGNORE INTO schema_migrations (version, name, applied_at)
            VALUES (2, 'webhooks_delivery_history', strftime('%Y-%m-%dT%H:%M:%fZ', 'now'));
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
