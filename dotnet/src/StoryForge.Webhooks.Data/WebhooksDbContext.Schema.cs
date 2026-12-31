using Microsoft.EntityFrameworkCore;

namespace StoryForge.Webhooks.Data;

public sealed partial class WebhooksDbContext
{
    partial void ConfigureSchema(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);

        modelBuilder.Entity<WebhookDeliveryEntity>(entity =>
        {
            entity.ToTable("webhook_deliveries", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_webhook_deliveries_1", "length(idempotency_key) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_webhook_deliveries_2", "status IN ('pending', 'dispatching', 'succeeded', 'failed', 'unknown')");
                tableBuilder.HasCheckConstraint("ck_webhook_deliveries_3", "attempts >= 0");
                tableBuilder.HasCheckConstraint("ck_webhook_deliveries_4", "timeout_seconds BETWEEN 1 AND 60");
                tableBuilder.HasCheckConstraint("ck_webhook_deliveries_5", "response_status BETWEEN 100 AND 599");
                tableBuilder.HasCheckConstraint("ck_webhook_deliveries_6", "(status = 'dispatching' AND lease_owner IS NOT NULL AND lease_expires_at IS NOT NULL) OR (status <> 'dispatching' AND lease_owner IS NULL AND lease_expires_at IS NULL)");
            });
            entity.HasAlternateKey(e => new { e.SubscriptionId, e.EventId });
            entity.HasAlternateKey(e => new { e.OrganizationId, e.IdempotencyKey });
            entity.HasIndex(e => new { e.Status, e.NextAttemptAt, e.LeaseExpiresAt }).HasDatabaseName("webhook_deliveries_due");
            entity.HasIndex(e => e.EventId).HasDatabaseName("webhook_deliveries_event");
            entity.HasIndex(e => e.ExpiresAt).HasDatabaseName("webhook_deliveries_expires");
            entity.HasIndex(e => new { e.OrganizationId, e.CreatedAt, e.DeliveryId }).HasDatabaseName("webhook_deliveries_org_created");
            entity.HasIndex(e => new { e.OrganizationId, e.SubscriptionId, e.CreatedAt }).HasDatabaseName("webhook_deliveries_subscription");
        });

        modelBuilder.Entity<WebhookDeliveryExceptionEntity>(entity =>
        {
            entity.ToTable("webhook_delivery_exceptions", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_webhook_delivery_exceptions_1", "status IN ('open', 'resolved')");
                tableBuilder.HasCheckConstraint("ck_webhook_delivery_exceptions_2", "(status = 'resolved' AND resolved_at IS NOT NULL AND resolution_note IS NOT NULL AND length(resolution_note) > 0) OR (status = 'open' AND resolved_at IS NULL AND resolution_note IS NULL)");
            });
            entity.HasAlternateKey(e => e.DeliveryId);
            entity.HasIndex(e => new { e.OrganizationId, e.Status, e.CreatedAt, e.ExceptionId }).HasDatabaseName("webhook_delivery_exceptions_org_status");
            entity.HasIndex(e => e.ResolvedAt).HasDatabaseName("webhook_delivery_exceptions_resolved");
        });

        modelBuilder.Entity<WebhookEventCursorEntity>(entity =>
        {
            entity.ToTable("webhook_event_cursors", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_webhook_event_cursors_1", "length(source) BETWEEN 1 AND 64");
                tableBuilder.HasCheckConstraint("ck_webhook_event_cursors_2", "last_sequence >= 0");
            });
        });

        modelBuilder.Entity<WebhookEventEntity>(entity =>
        {
            entity.ToTable("webhook_events", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_webhook_events_1", "schema_version = 1");
                tableBuilder.HasCheckConstraint("ck_webhook_events_2", "length(event_key) BETWEEN 1 AND 256");
                tableBuilder.HasCheckConstraint("ck_webhook_events_3", "length(payload_json) > 0 AND length(payload_json) <= 16384");
            });
            entity.HasAlternateKey(e => e.EventKey);
            entity.HasIndex(e => e.ExpiresAt).HasDatabaseName("webhook_events_expires");
            entity.HasIndex(e => new { e.OrganizationId, e.CapturedAt, e.EventId }).HasDatabaseName("webhook_events_org_captured");
            entity.HasIndex(e => new { e.OrganizationId, e.EventType, e.OccurredAt }).HasDatabaseName("webhook_events_org_type");
        });

        modelBuilder.Entity<WebhookIdempotencyEntity>(entity =>
        {
            entity.ToTable("webhook_idempotency_keys", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_webhook_idempotency_keys_1", "response_status BETWEEN 100 AND 599");
            });
            entity.HasIndex(e => new { e.OrganizationId, e.CreatedAt, e.IdempotencyKey }).HasDatabaseName("webhook_idempotency_keys_created");
        });

        modelBuilder.Entity<WebhookInboundEndpointEntity>(entity =>
        {
            entity.ToTable("webhook_inbound_endpoints", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_webhook_inbound_endpoints_1", "length(name) BETWEEN 1 AND 120");
                tableBuilder.HasCheckConstraint("ck_webhook_inbound_endpoints_2", "length(workflow_version) BETWEEN 1 AND 64");
                tableBuilder.HasCheckConstraint("ck_webhook_inbound_endpoints_3", "length(input_mapping_json) > 0");
                tableBuilder.HasCheckConstraint("ck_webhook_inbound_endpoints_4", "secret_reference LIKE 'vault://webhooks/inbound/%'");
                tableBuilder.HasCheckConstraint("ck_webhook_inbound_endpoints_5", "status IN ('active', 'disabled', 'deleted')");
                tableBuilder.HasCheckConstraint("ck_webhook_inbound_endpoints_6", "max_body_bytes BETWEEN 256 AND 1048576");
                tableBuilder.HasCheckConstraint("ck_webhook_inbound_endpoints_7", "rate_limit_per_minute BETWEEN 1 AND 600");
                tableBuilder.HasCheckConstraint("ck_webhook_inbound_endpoints_8", "replay_window_seconds BETWEEN 30 AND 86400");
                tableBuilder.HasCheckConstraint("ck_webhook_inbound_endpoints_9", "version > 0");
                tableBuilder.HasCheckConstraint("ck_webhook_inbound_endpoints_10", "(status = 'deleted' AND deleted_at IS NOT NULL) OR (status <> 'deleted' AND deleted_at IS NULL)");
            });
            entity.HasIndex(e => e.EndpointId).HasDatabaseName("webhook_inbound_endpoints_endpoint_unique").IsUnique();
            entity.HasIndex(e => new { e.OrganizationId, e.Status, e.CreatedAt, e.EndpointId }).HasDatabaseName("webhook_inbound_endpoints_org_status");
        });

        modelBuilder.Entity<WebhookInboundReceiptEntity>(entity =>
        {
            entity.ToTable("webhook_inbound_receipts", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_webhook_inbound_receipts_1", "status IN ('accepted', 'duplicate', 'rejected')");
                tableBuilder.HasCheckConstraint("ck_webhook_inbound_receipts_2", "reason_code IS NULL OR (length(reason_code) BETWEEN 1 AND 64 AND reason_code NOT GLOB '*[^a-zA-Z0-9_.:-]*')");
                tableBuilder.HasCheckConstraint("ck_webhook_inbound_receipts_3", "payload_hash IS NULL OR length(payload_hash) = 64");
                tableBuilder.HasCheckConstraint("ck_webhook_inbound_receipts_4", "payload_bytes IS NULL OR payload_bytes >= 0");
                tableBuilder.HasCheckConstraint("ck_webhook_inbound_receipts_5", "status = 'rejected' OR (event_id IS NOT NULL AND payload_hash IS NOT NULL AND payload_bytes IS NOT NULL)");
                tableBuilder.HasCheckConstraint("ck_webhook_inbound_receipts_6", "status <> 'accepted' OR trigger_id IS NOT NULL");
            });
            entity.HasIndex(e => new { e.OrganizationId, e.EndpointId, e.EventId }).HasDatabaseName("webhook_inbound_receipts_accepted_event").IsUnique().HasFilter("status = 'accepted'");
            entity.HasIndex(e => new { e.OrganizationId, e.EndpointId, e.ReceivedAt }).HasDatabaseName("webhook_inbound_receipts_endpoint_received");
            entity.HasIndex(e => e.ExpiresAt).HasDatabaseName("webhook_inbound_receipts_expires");
            entity.HasIndex(e => new { e.OrganizationId, e.ReceivedAt, e.ReceiptId }).HasDatabaseName("webhook_inbound_receipts_org_received");
            entity.HasIndex(e => new { e.OrganizationId, e.TriggerId }).HasDatabaseName("webhook_inbound_receipts_triggers");
        });

        modelBuilder.Entity<WebhookInboundTriggerEntity>(entity =>
        {
            entity.ToTable("webhook_inbound_triggers", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_webhook_inbound_triggers_1", "length(request_key) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_webhook_inbound_triggers_2", "length(workflow_version) BETWEEN 1 AND 64");
                tableBuilder.HasCheckConstraint("ck_webhook_inbound_triggers_3", "length(mapped_inputs_json) > 0 AND length(mapped_inputs_json) <= 16384");
                tableBuilder.HasCheckConstraint("ck_webhook_inbound_triggers_4", "status IN ('pending', 'dispatching', 'succeeded', 'failed')");
                tableBuilder.HasCheckConstraint("ck_webhook_inbound_triggers_5", "attempts >= 0");
                tableBuilder.HasCheckConstraint("ck_webhook_inbound_triggers_6", "(status = 'dispatching' AND lease_owner IS NOT NULL AND lease_expires_at IS NOT NULL) OR (status <> 'dispatching' AND lease_owner IS NULL AND lease_expires_at IS NULL)");
            });
            entity.HasAlternateKey(e => e.ReceiptId);
            entity.HasAlternateKey(e => new { e.OrganizationId, e.EndpointId, e.EventId });
            entity.HasAlternateKey(e => new { e.OrganizationId, e.RequestKey });
            entity.HasIndex(e => new { e.Status, e.NextAttemptAt, e.LeaseExpiresAt }).HasDatabaseName("webhook_inbound_triggers_due");
            entity.HasIndex(e => new { e.OrganizationId, e.EndpointId, e.CreatedAt }).HasDatabaseName("webhook_inbound_triggers_endpoint");
            entity.HasIndex(e => e.ExpiresAt).HasDatabaseName("webhook_inbound_triggers_expires");
            entity.HasIndex(e => new { e.OrganizationId, e.CreatedAt, e.TriggerId }).HasDatabaseName("webhook_inbound_triggers_org_created");
        });

        modelBuilder.Entity<WebhookSubscriptionEntity>(entity =>
        {
            entity.ToTable("webhook_subscriptions", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_webhook_subscriptions_1", "length(name) BETWEEN 1 AND 120");
                tableBuilder.HasCheckConstraint("ck_webhook_subscriptions_2", "length(target_url) BETWEEN 1 AND 1024");
                tableBuilder.HasCheckConstraint("ck_webhook_subscriptions_3", "length(event_types_json) > 2");
                tableBuilder.HasCheckConstraint("ck_webhook_subscriptions_4", "schema_version = 1");
                tableBuilder.HasCheckConstraint("ck_webhook_subscriptions_5", "secret_reference LIKE 'vault://webhooks/subscriptions/%'");
                tableBuilder.HasCheckConstraint("ck_webhook_subscriptions_6", "status IN ('active', 'disabled', 'deleted')");
                tableBuilder.HasCheckConstraint("ck_webhook_subscriptions_7", "version > 0");
                tableBuilder.HasCheckConstraint("ck_webhook_subscriptions_8", "(status = 'deleted' AND deleted_at IS NOT NULL) OR (status <> 'deleted' AND deleted_at IS NULL)");
            });
            entity.HasIndex(e => new { e.OrganizationId, e.Status, e.CreatedAt, e.SubscriptionId }).HasDatabaseName("webhook_subscriptions_org_status");
        });
    }

    internal static readonly string[] SqliteSchemaExtensions =
    [
        "CREATE UNIQUE INDEX webhook_inbound_endpoints_org_name\n    ON webhook_inbound_endpoints (organization_id, name COLLATE NOCASE)\n    WHERE status <> 'deleted'",
        "CREATE UNIQUE INDEX webhook_subscriptions_org_name\n    ON webhook_subscriptions (organization_id, name COLLATE NOCASE)\n    WHERE status <> 'deleted'",
    ];
}
