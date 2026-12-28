using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace StoryForge.Webhooks.Data.Migrations;

[DbContext(typeof(WebhooksDbContext))]
[Migration("20261228000004_WebhooksInboundReceiptsTriggers")]
public sealed class InboundReceiptsTriggers : Migration
{
    public const string MigrationId = "20261228000004_WebhooksInboundReceiptsTriggers";

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            CREATE UNIQUE INDEX IF NOT EXISTS webhook_inbound_endpoints_endpoint_unique
                ON webhook_inbound_endpoints (endpoint_id);

            CREATE TABLE IF NOT EXISTS webhook_inbound_receipts (
                receipt_id TEXT NOT NULL PRIMARY KEY,
                organization_id TEXT NOT NULL,
                endpoint_id TEXT NOT NULL,
                event_id TEXT NULL,
                status TEXT NOT NULL CHECK (
                    status IN ('accepted', 'duplicate', 'rejected')),
                reason_code TEXT NULL CHECK (
                    reason_code IS NULL
                    OR (length(reason_code) BETWEEN 1 AND 64
                        AND reason_code NOT GLOB '*[^a-zA-Z0-9_.:-]*')),
                payload_hash TEXT NULL CHECK (
                    payload_hash IS NULL OR length(payload_hash) = 64),
                payload_bytes INTEGER NULL CHECK (
                    payload_bytes IS NULL OR payload_bytes >= 0),
                trigger_id TEXT NULL,
                received_at TEXT NOT NULL,
                expires_at TEXT NOT NULL,
                CHECK (
                    status = 'rejected'
                    OR (event_id IS NOT NULL
                        AND payload_hash IS NOT NULL
                        AND payload_bytes IS NOT NULL)),
                CHECK (status <> 'accepted' OR trigger_id IS NOT NULL)
            );
            CREATE UNIQUE INDEX IF NOT EXISTS webhook_inbound_receipts_accepted_event
                ON webhook_inbound_receipts (organization_id, endpoint_id, event_id)
                WHERE status = 'accepted';
            CREATE INDEX IF NOT EXISTS webhook_inbound_receipts_org_received
                ON webhook_inbound_receipts (organization_id, received_at, receipt_id);
            CREATE INDEX IF NOT EXISTS webhook_inbound_receipts_endpoint_received
                ON webhook_inbound_receipts (organization_id, endpoint_id, received_at);
            CREATE INDEX IF NOT EXISTS webhook_inbound_receipts_triggers
                ON webhook_inbound_receipts (organization_id, trigger_id);
            CREATE INDEX IF NOT EXISTS webhook_inbound_receipts_expires
                ON webhook_inbound_receipts (expires_at);

            CREATE TABLE IF NOT EXISTS webhook_inbound_triggers (
                trigger_id TEXT NOT NULL PRIMARY KEY,
                organization_id TEXT NOT NULL,
                endpoint_id TEXT NOT NULL,
                receipt_id TEXT NOT NULL UNIQUE,
                event_id TEXT NOT NULL,
                request_key TEXT NOT NULL CHECK (
                    length(request_key) BETWEEN 1 AND 128),
                project_id TEXT NOT NULL,
                workflow_id TEXT NOT NULL,
                workflow_version TEXT NOT NULL CHECK (
                    length(workflow_version) BETWEEN 1 AND 64),
                service_identity_id TEXT NOT NULL,
                mapped_inputs_json TEXT NOT NULL CHECK (
                    length(mapped_inputs_json) > 0
                    AND length(mapped_inputs_json) <= 16384),
                status TEXT NOT NULL CHECK (
                    status IN ('pending', 'dispatching', 'succeeded', 'failed')),
                attempts INTEGER NOT NULL CHECK (attempts >= 0),
                lease_owner TEXT NULL,
                lease_expires_at TEXT NULL,
                next_attempt_at TEXT NOT NULL,
                last_error_code TEXT NULL,
                last_error TEXT NULL,
                run_id TEXT NULL,
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                completed_at TEXT NULL,
                expires_at TEXT NOT NULL,
                UNIQUE (organization_id, endpoint_id, event_id),
                UNIQUE (organization_id, request_key),
                CHECK (
                    (status = 'dispatching'
                        AND lease_owner IS NOT NULL
                        AND lease_expires_at IS NOT NULL)
                    OR (status <> 'dispatching'
                        AND lease_owner IS NULL
                        AND lease_expires_at IS NULL))
            );
            CREATE INDEX IF NOT EXISTS webhook_inbound_triggers_due
                ON webhook_inbound_triggers (status, next_attempt_at, lease_expires_at);
            CREATE INDEX IF NOT EXISTS webhook_inbound_triggers_org_created
                ON webhook_inbound_triggers (organization_id, created_at, trigger_id);
            CREATE INDEX IF NOT EXISTS webhook_inbound_triggers_endpoint
                ON webhook_inbound_triggers (organization_id, endpoint_id, created_at);
            CREATE INDEX IF NOT EXISTS webhook_inbound_triggers_expires
                ON webhook_inbound_triggers (expires_at);

            INSERT OR IGNORE INTO schema_migrations (version, name, applied_at)
            VALUES (3, 'webhooks_inbound_receipts_triggers', strftime('%Y-%m-%dT%H:%M:%fZ', 'now'));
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
