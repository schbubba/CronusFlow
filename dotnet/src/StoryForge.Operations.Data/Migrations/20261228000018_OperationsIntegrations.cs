using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace StoryForge.Operations.Data.Migrations;

[DbContext(typeof(OperationsDbContext))]
[Migration("20261228000018_OperationsIntegrations")]
public sealed class OperationsIntegrations : Migration
{
    public const string MigrationId = "20261228000018_OperationsIntegrations";

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""

            CREATE TABLE IF NOT EXISTS integration_connections (
                organization_id TEXT NOT NULL,
                connection_id TEXT NOT NULL,
                name TEXT NOT NULL,
                adapter_kind TEXT NOT NULL,
                status TEXT NOT NULL CHECK (status IN ('active', 'disabled')),
                secret_reference TEXT NOT NULL,
                config_json TEXT NOT NULL,
                version INTEGER NOT NULL CHECK (version > 0),
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                PRIMARY KEY (organization_id, connection_id),
                UNIQUE (organization_id, name)
            );
            CREATE INDEX IF NOT EXISTS integration_connections_org_status
                ON integration_connections (organization_id, status, connection_id);

            CREATE TABLE IF NOT EXISTS integration_connection_grants (
                organization_id TEXT NOT NULL,
                grant_id TEXT NOT NULL,
                connection_id TEXT NOT NULL,
                grantee_type TEXT NOT NULL CHECK (grantee_type IN ('endpoint', 'rule')),
                grantee_id TEXT NOT NULL,
                operations_json TEXT NOT NULL,
                status TEXT NOT NULL CHECK (status IN ('active', 'revoked')),
                version INTEGER NOT NULL CHECK (version > 0),
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                PRIMARY KEY (organization_id, grant_id),
                UNIQUE (organization_id, connection_id, grantee_type, grantee_id)
            );
            CREATE INDEX IF NOT EXISTS integration_grants_org_connection
                ON integration_connection_grants (organization_id, connection_id, status);

            CREATE TABLE IF NOT EXISTS integration_inbound_endpoints (
                organization_id TEXT NOT NULL,
                endpoint_id TEXT NOT NULL,
                connection_id TEXT NOT NULL,
                name TEXT NOT NULL,
                mapping_type TEXT NOT NULL,
                mapping_config_json TEXT NOT NULL,
                status TEXT NOT NULL CHECK (status IN ('active', 'disabled')),
                max_body_bytes INTEGER NOT NULL CHECK (max_body_bytes BETWEEN 256 AND 1048576),
                rate_limit_per_minute INTEGER NOT NULL CHECK (rate_limit_per_minute BETWEEN 1 AND 600),
                replay_window_seconds INTEGER NOT NULL CHECK (replay_window_seconds BETWEEN 30 AND 86400),
                version INTEGER NOT NULL CHECK (version > 0),
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                PRIMARY KEY (organization_id, endpoint_id),
                UNIQUE (organization_id, name)
            );
            CREATE INDEX IF NOT EXISTS integration_endpoints_org_connection
                ON integration_inbound_endpoints (organization_id, connection_id, status);

            CREATE TABLE IF NOT EXISTS integration_inbound_receipts (
                organization_id TEXT NOT NULL,
                receipt_id TEXT NOT NULL,
                endpoint_id TEXT NOT NULL,
                connection_id TEXT NOT NULL,
                provider_event_id TEXT NULL,
                status TEXT NOT NULL CHECK (status IN ('accepted', 'rejected', 'duplicate')),
                reason_code TEXT NULL,
                dedupe_key TEXT NULL,
                payload_hash TEXT NULL,
                payload_bytes INTEGER NOT NULL,
                received_at TEXT NOT NULL,
                PRIMARY KEY (organization_id, receipt_id)
            );
            CREATE INDEX IF NOT EXISTS integration_receipts_org_endpoint_time
                ON integration_inbound_receipts (organization_id, endpoint_id, received_at);
            CREATE UNIQUE INDEX IF NOT EXISTS integration_receipts_dedupe
                ON integration_inbound_receipts (organization_id, endpoint_id, dedupe_key)
                WHERE dedupe_key IS NOT NULL;

            CREATE TABLE IF NOT EXISTS integration_action_outbox (
                organization_id TEXT NOT NULL,
                action_id TEXT NOT NULL,
                connection_id TEXT NOT NULL,
                operation TEXT NOT NULL CHECK (operation IN ('notification.deliver', 'webhook.post')),
                rule_id TEXT NULL,
                source_event_id TEXT NULL,
                source_type TEXT NOT NULL,
                source_id TEXT NOT NULL,
                target_json TEXT NOT NULL,
                request_json TEXT NOT NULL,
                idempotency_key TEXT NOT NULL,
                status TEXT NOT NULL CHECK (
                    status IN ('pending', 'dispatching', 'succeeded', 'failed', 'unknown')),
                attempts INTEGER NOT NULL DEFAULT 0,
                timeout_seconds INTEGER NOT NULL CHECK (timeout_seconds BETWEEN 1 AND 60),
                lease_owner TEXT NULL,
                lease_expires_at TEXT NULL,
                next_attempt_at TEXT NULL,
                last_error_code TEXT NULL,
                last_error TEXT NULL,
                external_id TEXT NULL,
                external_freshness_at TEXT NULL,
                response_json TEXT NULL,
                exception_work_item_id TEXT NULL,
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                completed_at TEXT NULL,
                PRIMARY KEY (organization_id, action_id),
                UNIQUE (organization_id, connection_id, idempotency_key)
            );
            CREATE INDEX IF NOT EXISTS integration_actions_org_status
                ON integration_action_outbox (organization_id, status, next_attempt_at, created_at);

            CREATE TABLE IF NOT EXISTS integration_action_exceptions (
                organization_id TEXT NOT NULL,
                exception_id TEXT NOT NULL,
                action_id TEXT NOT NULL,
                connection_id TEXT NOT NULL,
                work_item_id TEXT NOT NULL,
                status TEXT NOT NULL CHECK (status IN ('open', 'resolved')),
                reason_code TEXT NOT NULL,
                detail TEXT NOT NULL,
                resolution_note TEXT NULL,
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                resolved_at TEXT NULL,
                PRIMARY KEY (organization_id, exception_id),
                UNIQUE (organization_id, action_id)
            );
            CREATE INDEX IF NOT EXISTS integration_exceptions_org_status
                ON integration_action_exceptions (organization_id, status, created_at);
            INSERT OR IGNORE INTO schema_migrations (version, name, applied_at)
            VALUES (13, 'operations_integrations', '2026-12-28T00:00:00.0000000+00:00');

            """);
    }
}
