namespace StoryForge.Webhooks;

public sealed partial class WebhookStore
{
    private static Migration[] AdditionalMigrations() =>
    [
        new(
            2,
            "webhooks_delivery_history",
            """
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
            """),
        new(
            3,
            "webhooks_inbound_receipts_triggers",
            """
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
            """),
    ];

    private static readonly Migration[] Migrations =
    [
        new(
            1,
            "webhooks_foundation",
            """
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
            """),
        .. AdditionalMigrations(),
    ];
}
