using Microsoft.EntityFrameworkCore;
using StoryForge.Data;

namespace StoryForge.Webhooks.Data;

public sealed class WebhooksDbContext : StoryForgeModuleDbContext
{
    public WebhooksDbContext(DbContextOptions options)
        : base(options)
    {
    }

    internal DbSet<WebhookSubscriptionEntity> Subscriptions => Set<WebhookSubscriptionEntity>();
    internal DbSet<WebhookInboundEndpointEntity> InboundEndpoints => Set<WebhookInboundEndpointEntity>();
    internal DbSet<WebhookIdempotencyEntity> IdempotencyKeys => Set<WebhookIdempotencyEntity>();
    internal DbSet<WebhookEventEntity> Events => Set<WebhookEventEntity>();
    internal DbSet<WebhookDeliveryEntity> Deliveries => Set<WebhookDeliveryEntity>();
    internal DbSet<WebhookDeliveryExceptionEntity> DeliveryExceptions => Set<WebhookDeliveryExceptionEntity>();
    internal DbSet<WebhookEventCursorEntity> EventCursors => Set<WebhookEventCursorEntity>();
    internal DbSet<WebhookInboundReceiptEntity> InboundReceipts => Set<WebhookInboundReceiptEntity>();
    internal DbSet<WebhookInboundTriggerEntity> InboundTriggers => Set<WebhookInboundTriggerEntity>();
    internal DbSet<WebhookMigrationEntity> Migrations => Set<WebhookMigrationEntity>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);

        modelBuilder.Entity<WebhookSubscriptionEntity>(entity =>
        {
            entity.ToTable("webhook_subscriptions");
            entity.HasKey(item => new { item.OrganizationId, item.SubscriptionId });
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id").IsRequired();
            entity.Property(item => item.SubscriptionId).HasColumnName("subscription_id").IsRequired();
            entity.Property(item => item.Name).HasColumnName("name").IsRequired();
            entity.Property(item => item.ProjectId).HasColumnName("project_id");
            entity.Property(item => item.TargetUrl).HasColumnName("target_url").IsRequired();
            entity.Property(item => item.EventTypesJson).HasColumnName("event_types_json").IsRequired();
            entity.Property(item => item.SchemaVersion).HasColumnName("schema_version").ValueGeneratedNever();
            entity.Property(item => item.SecretReference).HasColumnName("secret_reference").IsRequired();
            entity.Property(item => item.Status).HasColumnName("status").IsRequired();
            entity.Property(item => item.Version)
                .HasColumnName("version")
                .IsConcurrencyToken()
                .ValueGeneratedNever();
            entity.Property(item => item.SecretUpdatedAt)
                .HasColumnName("secret_updated_at")
                .HasUtcTimestampConversion();
            entity.Property(item => item.CreatedAt)
                .HasColumnName("created_at")
                .HasUtcTimestampConversion()
                .IsRequired();
            entity.Property(item => item.UpdatedAt)
                .HasColumnName("updated_at")
                .HasUtcTimestampConversion()
                .IsRequired();
            entity.Property(item => item.DeletedAt)
                .HasColumnName("deleted_at")
                .HasUtcTimestampConversion();
        });

        modelBuilder.Entity<WebhookInboundEndpointEntity>(entity =>
        {
            entity.ToTable("webhook_inbound_endpoints");
            entity.HasKey(item => new { item.OrganizationId, item.EndpointId });
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id").IsRequired();
            entity.Property(item => item.EndpointId).HasColumnName("endpoint_id").IsRequired();
            entity.Property(item => item.Name).HasColumnName("name").IsRequired();
            entity.Property(item => item.ProjectId).HasColumnName("project_id").IsRequired();
            entity.Property(item => item.WorkflowId).HasColumnName("workflow_id").IsRequired();
            entity.Property(item => item.WorkflowVersion).HasColumnName("workflow_version").IsRequired();
            entity.Property(item => item.ServiceIdentityId).HasColumnName("service_identity_id").IsRequired();
            entity.Property(item => item.InputMappingJson).HasColumnName("input_mapping_json").IsRequired();
            entity.Property(item => item.SecretReference).HasColumnName("secret_reference").IsRequired();
            entity.Property(item => item.Status).HasColumnName("status").IsRequired();
            entity.Property(item => item.MaxBodyBytes).HasColumnName("max_body_bytes").ValueGeneratedNever();
            entity.Property(item => item.RateLimitPerMinute).HasColumnName("rate_limit_per_minute").ValueGeneratedNever();
            entity.Property(item => item.ReplayWindowSeconds).HasColumnName("replay_window_seconds").ValueGeneratedNever();
            entity.Property(item => item.Version)
                .HasColumnName("version")
                .IsConcurrencyToken()
                .ValueGeneratedNever();
            entity.Property(item => item.SecretUpdatedAt)
                .HasColumnName("secret_updated_at")
                .HasUtcTimestampConversion();
            entity.Property(item => item.CreatedAt).HasColumnName("created_at").HasUtcTimestampConversion().IsRequired();
            entity.Property(item => item.UpdatedAt).HasColumnName("updated_at").HasUtcTimestampConversion().IsRequired();
            entity.Property(item => item.DeletedAt).HasColumnName("deleted_at").HasUtcTimestampConversion();
        });

        modelBuilder.Entity<WebhookIdempotencyEntity>(entity =>
        {
            entity.ToTable("webhook_idempotency_keys");
            entity.HasKey(item => new { item.OrganizationId, item.IdempotencyKey });
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id").IsRequired();
            entity.Property(item => item.IdempotencyKey).HasColumnName("idempotency_key").IsRequired();
            entity.Property(item => item.RequestFingerprint).HasColumnName("request_fingerprint").IsRequired();
            entity.Property(item => item.ResponseStatus).HasColumnName("response_status").ValueGeneratedNever();
            entity.Property(item => item.ResponseContentType).HasColumnName("response_content_type").IsRequired();
            entity.Property(item => item.ResponseLocation).HasColumnName("response_location");
            entity.Property(item => item.ResponseBody).HasColumnName("response_body");
            entity.Property(item => item.ResourceId).HasColumnName("resource_id");
            entity.Property(item => item.CreatedAt).HasColumnName("created_at").HasUtcTimestampConversion().IsRequired();
        });

        modelBuilder.Entity<WebhookEventEntity>(entity =>
        {
            entity.ToTable("webhook_events");
            entity.HasKey(item => item.EventId);
            entity.Property(item => item.EventId).HasColumnName("event_id").IsRequired();
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id").IsRequired();
            entity.Property(item => item.ProjectId).HasColumnName("project_id");
            entity.Property(item => item.EventType).HasColumnName("event_type").IsRequired();
            entity.Property(item => item.SchemaVersion).HasColumnName("schema_version").ValueGeneratedNever();
            entity.Property(item => item.EventKey).HasColumnName("event_key").IsRequired();
            entity.Property(item => item.SubjectType).HasColumnName("subject_type").IsRequired();
            entity.Property(item => item.SubjectId).HasColumnName("subject_id").IsRequired();
            entity.Property(item => item.PayloadJson).HasColumnName("payload_json").IsRequired();
            entity.Property(item => item.OccurredAt).HasColumnName("occurred_at").HasUtcTimestampConversion().IsRequired();
            entity.Property(item => item.CapturedAt).HasColumnName("captured_at").HasUtcTimestampConversion().IsRequired();
            entity.Property(item => item.ExpiresAt).HasColumnName("expires_at").HasUtcTimestampConversion().IsRequired();
        });

        modelBuilder.Entity<WebhookDeliveryEntity>(entity =>
        {
            entity.ToTable("webhook_deliveries");
            entity.HasKey(item => item.DeliveryId);
            entity.Property(item => item.DeliveryId).HasColumnName("delivery_id").IsRequired();
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id").IsRequired();
            entity.Property(item => item.SubscriptionId).HasColumnName("subscription_id").IsRequired();
            entity.Property(item => item.EventId).HasColumnName("event_id").IsRequired();
            entity.Property(item => item.IdempotencyKey).HasColumnName("idempotency_key").IsRequired();
            entity.Property(item => item.Status).HasColumnName("status").IsRequired();
            entity.Property(item => item.Attempts).HasColumnName("attempts").ValueGeneratedNever();
            entity.Property(item => item.TimeoutSeconds).HasColumnName("timeout_seconds").ValueGeneratedNever();
            entity.Property(item => item.LeaseOwner).HasColumnName("lease_owner");
            entity.Property(item => item.LeaseExpiresAt).HasColumnName("lease_expires_at").HasUtcTimestampConversion();
            entity.Property(item => item.NextAttemptAt).HasColumnName("next_attempt_at").HasUtcTimestampConversion().IsRequired();
            entity.Property(item => item.LastErrorCode).HasColumnName("last_error_code");
            entity.Property(item => item.LastError).HasColumnName("last_error");
            entity.Property(item => item.ResponseStatus).HasColumnName("response_status").ValueGeneratedNever();
            entity.Property(item => item.CreatedAt).HasColumnName("created_at").HasUtcTimestampConversion().IsRequired();
            entity.Property(item => item.UpdatedAt).HasColumnName("updated_at").HasUtcTimestampConversion().IsRequired();
            entity.Property(item => item.CompletedAt).HasColumnName("completed_at").HasUtcTimestampConversion();
            entity.Property(item => item.ExpiresAt).HasColumnName("expires_at").HasUtcTimestampConversion().IsRequired();
        });

        modelBuilder.Entity<WebhookDeliveryExceptionEntity>(entity =>
        {
            entity.ToTable("webhook_delivery_exceptions");
            entity.HasKey(item => item.ExceptionId);
            entity.Property(item => item.ExceptionId).HasColumnName("exception_id").IsRequired();
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id").IsRequired();
            entity.Property(item => item.DeliveryId).HasColumnName("delivery_id").IsRequired();
            entity.Property(item => item.SubscriptionId).HasColumnName("subscription_id").IsRequired();
            entity.Property(item => item.Status).HasColumnName("status").IsRequired();
            entity.Property(item => item.ReasonCode).HasColumnName("reason_code").IsRequired();
            entity.Property(item => item.Detail).HasColumnName("detail").IsRequired();
            entity.Property(item => item.ResolutionNote).HasColumnName("resolution_note");
            entity.Property(item => item.CreatedAt).HasColumnName("created_at").HasUtcTimestampConversion().IsRequired();
            entity.Property(item => item.ResolvedAt).HasColumnName("resolved_at").HasUtcTimestampConversion();
            entity.Property(item => item.UpdatedAt).HasColumnName("updated_at").HasUtcTimestampConversion().IsRequired();
        });

        modelBuilder.Entity<WebhookEventCursorEntity>(entity =>
        {
            entity.ToTable("webhook_event_cursors");
            entity.HasKey(item => new { item.OrganizationId, item.Source });
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id").IsRequired();
            entity.Property(item => item.Source).HasColumnName("source").IsRequired();
            entity.Property(item => item.LastSequence).HasColumnName("last_sequence").ValueGeneratedNever();
            entity.Property(item => item.UpdatedAt).HasColumnName("updated_at").HasUtcTimestampConversion().IsRequired();
        });

        modelBuilder.Entity<WebhookInboundReceiptEntity>(entity =>
        {
            entity.ToTable("webhook_inbound_receipts");
            entity.HasKey(item => item.ReceiptId);
            entity.Property(item => item.ReceiptId).HasColumnName("receipt_id").IsRequired();
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id").IsRequired();
            entity.Property(item => item.EndpointId).HasColumnName("endpoint_id").IsRequired();
            entity.Property(item => item.EventId).HasColumnName("event_id");
            entity.Property(item => item.Status).HasColumnName("status").IsRequired();
            entity.Property(item => item.ReasonCode).HasColumnName("reason_code");
            entity.Property(item => item.PayloadHash).HasColumnName("payload_hash");
            entity.Property(item => item.PayloadBytes).HasColumnName("payload_bytes").ValueGeneratedNever();
            entity.Property(item => item.TriggerId).HasColumnName("trigger_id");
            entity.Property(item => item.ReceivedAt).HasColumnName("received_at").HasUtcTimestampConversion().IsRequired();
            entity.Property(item => item.ExpiresAt).HasColumnName("expires_at").HasUtcTimestampConversion().IsRequired();
        });

        modelBuilder.Entity<WebhookInboundTriggerEntity>(entity =>
        {
            entity.ToTable("webhook_inbound_triggers");
            entity.HasKey(item => item.TriggerId);
            entity.Property(item => item.TriggerId).HasColumnName("trigger_id").IsRequired();
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id").IsRequired();
            entity.Property(item => item.EndpointId).HasColumnName("endpoint_id").IsRequired();
            entity.Property(item => item.ReceiptId).HasColumnName("receipt_id").IsRequired();
            entity.Property(item => item.EventId).HasColumnName("event_id").IsRequired();
            entity.Property(item => item.RequestKey).HasColumnName("request_key").IsRequired();
            entity.Property(item => item.ProjectId).HasColumnName("project_id").IsRequired();
            entity.Property(item => item.WorkflowId).HasColumnName("workflow_id").IsRequired();
            entity.Property(item => item.WorkflowVersion).HasColumnName("workflow_version").IsRequired();
            entity.Property(item => item.ServiceIdentityId).HasColumnName("service_identity_id").IsRequired();
            entity.Property(item => item.MappedInputsJson).HasColumnName("mapped_inputs_json").IsRequired();
            entity.Property(item => item.Status).HasColumnName("status").IsRequired();
            entity.Property(item => item.Attempts).HasColumnName("attempts").ValueGeneratedNever();
            entity.Property(item => item.LeaseOwner).HasColumnName("lease_owner");
            entity.Property(item => item.LeaseExpiresAt).HasColumnName("lease_expires_at").HasUtcTimestampConversion();
            entity.Property(item => item.NextAttemptAt).HasColumnName("next_attempt_at").HasUtcTimestampConversion().IsRequired();
            entity.Property(item => item.LastErrorCode).HasColumnName("last_error_code");
            entity.Property(item => item.LastError).HasColumnName("last_error");
            entity.Property(item => item.RunId).HasColumnName("run_id");
            entity.Property(item => item.CreatedAt).HasColumnName("created_at").HasUtcTimestampConversion().IsRequired();
            entity.Property(item => item.UpdatedAt).HasColumnName("updated_at").HasUtcTimestampConversion().IsRequired();
            entity.Property(item => item.CompletedAt).HasColumnName("completed_at").HasUtcTimestampConversion();
            entity.Property(item => item.ExpiresAt).HasColumnName("expires_at").HasUtcTimestampConversion().IsRequired();
        });

        modelBuilder.Entity<WebhookMigrationEntity>(entity =>
        {
            entity.ToTable("schema_migrations");
            entity.HasKey(item => item.Version);
            entity.Property(item => item.Version).HasColumnName("version").ValueGeneratedNever();
            entity.Property(item => item.Name).HasColumnName("name").IsRequired();
            entity.Property(item => item.AppliedAt).HasColumnName("applied_at").HasUtcTimestampConversion().IsRequired();
        });

        StoryForgeQueryFilters.ApplyOrganizationScope<WebhookSubscriptionEntity>(
            modelBuilder, this, entity => entity.OrganizationId);
        StoryForgeQueryFilters.ApplyOrganizationScope<WebhookIdempotencyEntity>(
            modelBuilder, this, entity => entity.OrganizationId);
        StoryForgeQueryFilters.ApplyOrganizationScope<WebhookEventEntity>(
            modelBuilder, this, entity => entity.OrganizationId);
        StoryForgeQueryFilters.ApplyOrganizationScope<WebhookDeliveryEntity>(
            modelBuilder, this, entity => entity.OrganizationId);
        StoryForgeQueryFilters.ApplyOrganizationScope<WebhookDeliveryExceptionEntity>(
            modelBuilder, this, entity => entity.OrganizationId);
        StoryForgeQueryFilters.ApplyOrganizationScope<WebhookEventCursorEntity>(
            modelBuilder, this, entity => entity.OrganizationId);
        StoryForgeQueryFilters.ApplyOrganizationScope<WebhookInboundEndpointEntity>(
            modelBuilder, this, entity => entity.OrganizationId);
        StoryForgeQueryFilters.ApplyOrganizationScope<WebhookInboundReceiptEntity>(
            modelBuilder, this, entity => entity.OrganizationId);
        StoryForgeQueryFilters.ApplyOrganizationScope<WebhookInboundTriggerEntity>(
            modelBuilder, this, entity => entity.OrganizationId);

        base.OnModelCreating(modelBuilder);
    }
}

internal sealed class WebhookSubscriptionEntity : IOrganizationScopedEntity
{
    public string OrganizationId { get; set; } = string.Empty;
    public string SubscriptionId { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string? ProjectId { get; set; }
    public string TargetUrl { get; set; } = string.Empty;
    public string EventTypesJson { get; set; } = "[]";
    public int SchemaVersion { get; set; }
    public string SecretReference { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public int Version { get; set; }
    public DateTimeOffset? SecretUpdatedAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public DateTimeOffset? DeletedAt { get; set; }
}

internal sealed class WebhookInboundEndpointEntity : IOrganizationScopedEntity
{
    public string OrganizationId { get; set; } = string.Empty;
    public string EndpointId { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string ProjectId { get; set; } = string.Empty;
    public string WorkflowId { get; set; } = string.Empty;
    public string WorkflowVersion { get; set; } = string.Empty;
    public string ServiceIdentityId { get; set; } = string.Empty;
    public string InputMappingJson { get; set; } = string.Empty;
    public string SecretReference { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public int MaxBodyBytes { get; set; }
    public int RateLimitPerMinute { get; set; }
    public int ReplayWindowSeconds { get; set; }
    public int Version { get; set; }
    public DateTimeOffset? SecretUpdatedAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public DateTimeOffset? DeletedAt { get; set; }
}

internal sealed class WebhookIdempotencyEntity : IOrganizationScopedEntity
{
    public string OrganizationId { get; set; } = string.Empty;
    public string IdempotencyKey { get; set; } = string.Empty;
    public string RequestFingerprint { get; set; } = string.Empty;
    public int ResponseStatus { get; set; }
    public string ResponseContentType { get; set; } = string.Empty;
    public string? ResponseLocation { get; set; }
    public string? ResponseBody { get; set; }
    public string? ResourceId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

internal sealed class WebhookEventEntity : IOrganizationScopedEntity
{
    public string EventId { get; set; } = string.Empty;
    public string OrganizationId { get; set; } = string.Empty;
    public string? ProjectId { get; set; }
    public string EventType { get; set; } = string.Empty;
    public int SchemaVersion { get; set; }
    public string EventKey { get; set; } = string.Empty;
    public string SubjectType { get; set; } = string.Empty;
    public string SubjectId { get; set; } = string.Empty;
    public string PayloadJson { get; set; } = string.Empty;
    public DateTimeOffset OccurredAt { get; set; }
    public DateTimeOffset CapturedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
}

internal sealed class WebhookDeliveryEntity : IOrganizationScopedEntity
{
    public string DeliveryId { get; set; } = string.Empty;
    public string OrganizationId { get; set; } = string.Empty;
    public string SubscriptionId { get; set; } = string.Empty;
    public string EventId { get; set; } = string.Empty;
    public string IdempotencyKey { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public int Attempts { get; set; }
    public int TimeoutSeconds { get; set; }
    public string? LeaseOwner { get; set; }
    public DateTimeOffset? LeaseExpiresAt { get; set; }
    public DateTimeOffset NextAttemptAt { get; set; }
    public string? LastErrorCode { get; set; }
    public string? LastError { get; set; }
    public int? ResponseStatus { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
}

internal sealed class WebhookDeliveryExceptionEntity : IOrganizationScopedEntity
{
    public string ExceptionId { get; set; } = string.Empty;
    public string OrganizationId { get; set; } = string.Empty;
    public string DeliveryId { get; set; } = string.Empty;
    public string SubscriptionId { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public string ReasonCode { get; set; } = string.Empty;
    public string Detail { get; set; } = string.Empty;
    public string? ResolutionNote { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? ResolvedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

internal sealed class WebhookEventCursorEntity : IOrganizationScopedEntity
{
    public string OrganizationId { get; set; } = string.Empty;
    public string Source { get; set; } = string.Empty;
    public long LastSequence { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

internal sealed class WebhookInboundReceiptEntity : IOrganizationScopedEntity
{
    public string ReceiptId { get; set; } = string.Empty;
    public string OrganizationId { get; set; } = string.Empty;
    public string EndpointId { get; set; } = string.Empty;
    public string? EventId { get; set; }
    public string Status { get; set; } = string.Empty;
    public string? ReasonCode { get; set; }
    public string? PayloadHash { get; set; }
    public int? PayloadBytes { get; set; }
    public string? TriggerId { get; set; }
    public DateTimeOffset ReceivedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
}

internal sealed class WebhookInboundTriggerEntity : IOrganizationScopedEntity
{
    public string TriggerId { get; set; } = string.Empty;
    public string OrganizationId { get; set; } = string.Empty;
    public string EndpointId { get; set; } = string.Empty;
    public string ReceiptId { get; set; } = string.Empty;
    public string EventId { get; set; } = string.Empty;
    public string RequestKey { get; set; } = string.Empty;
    public string ProjectId { get; set; } = string.Empty;
    public string WorkflowId { get; set; } = string.Empty;
    public string WorkflowVersion { get; set; } = string.Empty;
    public string ServiceIdentityId { get; set; } = string.Empty;
    public string MappedInputsJson { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public int Attempts { get; set; }
    public string? LeaseOwner { get; set; }
    public DateTimeOffset? LeaseExpiresAt { get; set; }
    public DateTimeOffset NextAttemptAt { get; set; }
    public string? LastErrorCode { get; set; }
    public string? LastError { get; set; }
    public string? RunId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
}

internal sealed class WebhookMigrationEntity
{
    public int Version { get; set; }
    public string Name { get; set; } = string.Empty;
    public DateTimeOffset AppliedAt { get; set; }
}
