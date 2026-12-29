using Microsoft.EntityFrameworkCore;
using StoryForge.Data;

namespace StoryForge.Operations.Data;

public sealed class OperationsDbContext : StoryForgeModuleDbContext
{
    public OperationsDbContext(DbContextOptions options)
        : base(options)
    {
    }

    internal DbSet<AutomationIdentityDesignationEntity> AutomationIdentityDesignations => Set<AutomationIdentityDesignationEntity>();
    internal DbSet<BusinessEventDuplicateEntity> BusinessEventDuplicates => Set<BusinessEventDuplicateEntity>();
    internal DbSet<BusinessEventMaintenanceEntity> BusinessEventMaintenances => Set<BusinessEventMaintenanceEntity>();
    internal DbSet<BusinessEventEntity> BusinessEvents => Set<BusinessEventEntity>();
    internal DbSet<CalendarEntity> Calendars => Set<CalendarEntity>();
    internal DbSet<CommitmentBreachEntity> CommitmentBreaches => Set<CommitmentBreachEntity>();
    internal DbSet<CommitmentRiskPolicyEntity> CommitmentRiskPolicies => Set<CommitmentRiskPolicyEntity>();
    internal DbSet<CommitmentEntity> Commitments => Set<CommitmentEntity>();
    internal DbSet<IntegrationActionExceptionEntity> IntegrationActionExceptions => Set<IntegrationActionExceptionEntity>();
    internal DbSet<IntegrationActionOutboxEntity> IntegrationActionOutboxes => Set<IntegrationActionOutboxEntity>();
    internal DbSet<IntegrationConnectionGrantEntity> IntegrationConnectionGrants => Set<IntegrationConnectionGrantEntity>();
    internal DbSet<IntegrationConnectionEntity> IntegrationConnections => Set<IntegrationConnectionEntity>();
    internal DbSet<IntegrationInboundEndpointEntity> IntegrationInboundEndpoints => Set<IntegrationInboundEndpointEntity>();
    internal DbSet<IntegrationInboundReceiptEntity> IntegrationInboundReceipts => Set<IntegrationInboundReceiptEntity>();
    internal DbSet<OperationLinkEntity> OperationLinks => Set<OperationLinkEntity>();
    internal DbSet<OperationRunInboxEntity> OperationRunInboxes => Set<OperationRunInboxEntity>();
    internal DbSet<OperationRunStateEntity> OperationRunStates => Set<OperationRunStateEntity>();
    internal DbSet<OperationTimelineEntity> OperationTimelines => Set<OperationTimelineEntity>();
    internal DbSet<OperationTypeVersionEntity> OperationTypeVersions => Set<OperationTypeVersionEntity>();
    internal DbSet<OperationEntity> Operations => Set<OperationEntity>();
    internal DbSet<OperationsIdempotencyKeyEntity> OperationsIdempotencyKeys => Set<OperationsIdempotencyKeyEntity>();
    internal DbSet<OperationsOutboxEntity> OperationsOutboxes => Set<OperationsOutboxEntity>();
    internal DbSet<OperationsReportOutboxEntity> OperationsReportOutboxes => Set<OperationsReportOutboxEntity>();
    internal DbSet<OperationsSavedViewEntity> OperationsSavedViews => Set<OperationsSavedViewEntity>();
    internal DbSet<OrganizationTimeZoneEntity> OrganizationTimeZones => Set<OrganizationTimeZoneEntity>();
    internal DbSet<PartyEntity> Parties => Set<PartyEntity>();
    internal DbSet<QueueMemberEntity> QueueMembers => Set<QueueMemberEntity>();
    internal DbSet<QueueEntity> Queues => Set<QueueEntity>();
    internal DbSet<RecordIndexEntity> RecordIndexes => Set<RecordIndexEntity>();
    internal DbSet<RecordRelationEntity> RecordRelations => Set<RecordRelationEntity>();
    internal DbSet<RecordTypeVersionEntity> RecordTypeVersions => Set<RecordTypeVersionEntity>();
    internal DbSet<RecordEntity> Records => Set<RecordEntity>();
    internal DbSet<ReservationSetEntity> ReservationSets => Set<ReservationSetEntity>();
    internal DbSet<ReservationEntity> Reservations => Set<ReservationEntity>();
    internal DbSet<ResourceTypeEntity> ResourceTypes => Set<ResourceTypeEntity>();
    internal DbSet<ResourceEntity> Resources => Set<ResourceEntity>();
    internal DbSet<RuleEventCursorEntity> RuleEventCursors => Set<RuleEventCursorEntity>();
    internal DbSet<RuleRunActionEntity> RuleRunActions => Set<RuleRunActionEntity>();
    internal DbSet<RuleRunEntity> RuleRuns => Set<RuleRunEntity>();
    internal DbSet<RuleVersionEntity> RuleVersions => Set<RuleVersionEntity>();
    internal DbSet<RuleEntity> Rules => Set<RuleEntity>();
    internal DbSet<OperationsMigrationEntity> Migrations => Set<OperationsMigrationEntity>();
    internal DbSet<TeamMemberEntity> TeamMembers => Set<TeamMemberEntity>();
    internal DbSet<TeamEntity> Teams => Set<TeamEntity>();
    internal DbSet<TriggerFireEntity> TriggerFires => Set<TriggerFireEntity>();
    internal DbSet<TriggerEntity> Triggers => Set<TriggerEntity>();
    internal DbSet<WorkItemDecisionEntity> WorkItemDecisions => Set<WorkItemDecisionEntity>();
    internal DbSet<WorkItemDependencyEntity> WorkItemDependencies => Set<WorkItemDependencyEntity>();
    internal DbSet<WorkItemEventEntity> WorkItemEvents => Set<WorkItemEventEntity>();
    internal DbSet<WorkItemEntity> WorkItems => Set<WorkItemEntity>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);

        modelBuilder.Entity<AutomationIdentityDesignationEntity>(entity =>
        {
            entity.ToTable("automation_identity_designations");
            entity.HasKey(item => item.OrganizationId);
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id").IsRequired().ValueGeneratedNever();
            entity.Property(item => item.ServiceIdentityId).HasColumnName("service_identity_id").IsRequired();
            entity.Property(item => item.DesignatedByUserId).HasColumnName("designated_by_user_id");
            entity.Property(item => item.DesignatedAt).HasColumnName("designated_at").IsRequired();
            entity.Property(item => item.UpdatedAt).HasColumnName("updated_at").IsRequired();
        });

        modelBuilder.Entity<BusinessEventDuplicateEntity>(entity =>
        {
            entity.ToTable("business_event_duplicates");
            entity.HasKey(item => new { item.OrganizationId, item.EventKey });
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id").IsRequired().ValueGeneratedNever();
            entity.Property(item => item.EventKey).HasColumnName("event_key").IsRequired().ValueGeneratedNever();
            entity.Property(item => item.EventType).HasColumnName("event_type").IsRequired();
            entity.Property(item => item.DuplicateCount).HasColumnName("duplicate_count").IsRequired();
            entity.Property(item => item.FirstDuplicateAt).HasColumnName("first_duplicate_at").IsRequired();
            entity.Property(item => item.LastDuplicateAt).HasColumnName("last_duplicate_at").IsRequired();
        });

        modelBuilder.Entity<BusinessEventMaintenanceEntity>(entity =>
        {
            entity.ToTable("business_event_maintenance");
            entity.HasKey(item => item.Singleton);
            entity.Property(item => item.Singleton).HasColumnName("singleton").ValueGeneratedNever();
        });

        modelBuilder.Entity<BusinessEventEntity>(entity =>
        {
            entity.ToTable("business_events");
            entity.HasKey(item => item.Sequence);
            entity.Property(item => item.Sequence).HasColumnName("sequence").ValueGeneratedOnAdd();
            entity.Property(item => item.EventId).HasColumnName("event_id").IsRequired();
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id").IsRequired();
            entity.Property(item => item.EventType).HasColumnName("event_type").IsRequired();
            entity.Property(item => item.SubjectType).HasColumnName("subject_type").IsRequired();
            entity.Property(item => item.SubjectId).HasColumnName("subject_id").IsRequired();
            entity.Property(item => item.Source).HasColumnName("source").IsRequired();
            entity.Property(item => item.CorrelationId).HasColumnName("correlation_id");
            entity.Property(item => item.EventKey).HasColumnName("event_key").IsRequired();
            entity.Property(item => item.PayloadJson).HasColumnName("payload_json").IsRequired();
            entity.Property(item => item.OccurredAt).HasColumnName("occurred_at").IsRequired();
            entity.Property(item => item.CreatedAt).HasColumnName("created_at").IsRequired();
        });

        modelBuilder.Entity<CalendarEntity>(entity =>
        {
            entity.ToTable("calendars");
            entity.HasKey(item => item.CalendarId);
            entity.Property(item => item.CalendarId).HasColumnName("calendar_id").ValueGeneratedNever();
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id").IsRequired();
            entity.Property(item => item.Name).HasColumnName("name").IsRequired();
            entity.Property(item => item.Description).HasColumnName("description");
            entity.Property(item => item.TimeZone).HasColumnName("time_zone").IsRequired();
            entity.Property(item => item.WeeklyWindowsJson).HasColumnName("weekly_windows_json").IsRequired();
            entity.Property(item => item.DateOverridesJson).HasColumnName("date_overrides_json").IsRequired();
            entity.Property(item => item.DatedExceptionsJson).HasColumnName("dated_exceptions_json").IsRequired();
            entity.Property(item => item.ClosuresJson).HasColumnName("closures_json").IsRequired();
            entity.Property(item => item.Version).HasColumnName("version").IsRequired().IsConcurrencyToken();
            entity.Property(item => item.CreatedAt).HasColumnName("created_at").IsRequired();
            entity.Property(item => item.UpdatedAt).HasColumnName("updated_at").IsRequired();
        });

        modelBuilder.Entity<CommitmentBreachEntity>(entity =>
        {
            entity.ToTable("commitment_breaches");
            entity.HasKey(item => item.CommitmentId);
            entity.Property(item => item.CommitmentId).HasColumnName("commitment_id").ValueGeneratedNever();
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id").IsRequired();
            entity.Property(item => item.OperationId).HasColumnName("operation_id").IsRequired();
            entity.Property(item => item.DueAt).HasColumnName("due_at").IsRequired();
            entity.Property(item => item.BreachedAt).HasColumnName("breached_at").IsRequired();
            entity.Property(item => item.ReasonCode).HasColumnName("reason_code").IsRequired();
            entity.Property(item => item.ConditionKey).HasColumnName("condition_key").IsRequired();
            entity.Property(item => item.CreatedAt).HasColumnName("created_at").IsRequired();
        });

        modelBuilder.Entity<CommitmentRiskPolicyEntity>(entity =>
        {
            entity.ToTable("commitment_risk_policies");
            entity.HasKey(item => new { item.OrganizationId, item.OperationTypeKey });
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id").IsRequired().ValueGeneratedNever();
            entity.Property(item => item.OperationTypeKey).HasColumnName("operation_type_key").IsRequired().ValueGeneratedNever();
            entity.Property(item => item.AtRiskLeadSeconds).HasColumnName("at_risk_lead_seconds").IsRequired();
            entity.Property(item => item.RequireIncompleteWork).HasColumnName("require_incomplete_work").IsRequired();
            entity.Property(item => item.UpdatedAt).HasColumnName("updated_at").IsRequired();
        });

        modelBuilder.Entity<CommitmentEntity>(entity =>
        {
            entity.ToTable("commitments");
            entity.HasKey(item => item.CommitmentId);
            entity.Property(item => item.CommitmentId).HasColumnName("commitment_id").ValueGeneratedNever();
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id").IsRequired();
            entity.Property(item => item.OperationId).HasColumnName("operation_id").IsRequired();
            entity.Property(item => item.Kind).HasColumnName("kind").IsRequired();
            entity.Property(item => item.Title).HasColumnName("title");
            entity.Property(item => item.DueAt).HasColumnName("due_at");
            entity.Property(item => item.ServiceWindowStart).HasColumnName("service_window_start");
            entity.Property(item => item.ServiceWindowEnd).HasColumnName("service_window_end");
            entity.Property(item => item.TimeZone).HasColumnName("time_zone").IsRequired();
            entity.Property(item => item.ResponsiblePartyId).HasColumnName("responsible_party_id");
            entity.Property(item => item.State).HasColumnName("state").IsRequired();
            entity.Property(item => item.CreatedAt).HasColumnName("created_at").IsRequired();
            entity.Property(item => item.UpdatedAt).HasColumnName("updated_at").IsRequired();
            entity.Property(item => item.FulfilledAt).HasColumnName("fulfilled_at");
            entity.Property(item => item.CancelledAt).HasColumnName("cancelled_at");
            entity.Property(item => item.CancellationReasonCode).HasColumnName("cancellation_reason_code");
            entity.Property(item => item.CalendarId).HasColumnName("calendar_id");
            entity.Property(item => item.DeadlineKind).HasColumnName("deadline_kind").IsRequired();
            entity.Property(item => item.DeadlineAmount).HasColumnName("deadline_amount");
            entity.Property(item => item.DeadlineAnchorAt).HasColumnName("deadline_anchor_at");
        });

        modelBuilder.Entity<IntegrationActionExceptionEntity>(entity =>
        {
            entity.ToTable("integration_action_exceptions");
            entity.HasKey(item => new { item.OrganizationId, item.ExceptionId });
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id").IsRequired().ValueGeneratedNever();
            entity.Property(item => item.ExceptionId).HasColumnName("exception_id").IsRequired().ValueGeneratedNever();
            entity.Property(item => item.ActionId).HasColumnName("action_id").IsRequired();
            entity.Property(item => item.ConnectionId).HasColumnName("connection_id").IsRequired();
            entity.Property(item => item.WorkItemId).HasColumnName("work_item_id").IsRequired();
            entity.Property(item => item.Status).HasColumnName("status").IsRequired();
            entity.Property(item => item.ReasonCode).HasColumnName("reason_code").IsRequired();
            entity.Property(item => item.Detail).HasColumnName("detail").IsRequired();
            entity.Property(item => item.ResolutionNote).HasColumnName("resolution_note");
            entity.Property(item => item.CreatedAt).HasColumnName("created_at").IsRequired();
            entity.Property(item => item.UpdatedAt).HasColumnName("updated_at").IsRequired();
            entity.Property(item => item.ResolvedAt).HasColumnName("resolved_at");
        });

        modelBuilder.Entity<IntegrationActionOutboxEntity>(entity =>
        {
            entity.ToTable("integration_action_outbox");
            entity.HasKey(item => new { item.OrganizationId, item.ActionId });
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id").IsRequired().ValueGeneratedNever();
            entity.Property(item => item.ActionId).HasColumnName("action_id").IsRequired().ValueGeneratedNever();
            entity.Property(item => item.ConnectionId).HasColumnName("connection_id").IsRequired();
            entity.Property(item => item.Operation).HasColumnName("operation").IsRequired();
            entity.Property(item => item.RuleId).HasColumnName("rule_id");
            entity.Property(item => item.SourceEventId).HasColumnName("source_event_id");
            entity.Property(item => item.SourceType).HasColumnName("source_type").IsRequired();
            entity.Property(item => item.SourceId).HasColumnName("source_id").IsRequired();
            entity.Property(item => item.TargetJson).HasColumnName("target_json").IsRequired();
            entity.Property(item => item.RequestJson).HasColumnName("request_json").IsRequired();
            entity.Property(item => item.IdempotencyKey).HasColumnName("idempotency_key").IsRequired();
            entity.Property(item => item.Status).HasColumnName("status").IsRequired();
            entity.Property(item => item.Attempts).HasColumnName("attempts").IsRequired();
            entity.Property(item => item.TimeoutSeconds).HasColumnName("timeout_seconds").IsRequired();
            entity.Property(item => item.LeaseOwner).HasColumnName("lease_owner");
            entity.Property(item => item.LeaseExpiresAt).HasColumnName("lease_expires_at");
            entity.Property(item => item.NextAttemptAt).HasColumnName("next_attempt_at");
            entity.Property(item => item.LastErrorCode).HasColumnName("last_error_code");
            entity.Property(item => item.LastError).HasColumnName("last_error");
            entity.Property(item => item.ExternalId).HasColumnName("external_id");
            entity.Property(item => item.ExternalFreshnessAt).HasColumnName("external_freshness_at");
            entity.Property(item => item.ResponseJson).HasColumnName("response_json");
            entity.Property(item => item.ExceptionWorkItemId).HasColumnName("exception_work_item_id");
            entity.Property(item => item.CreatedAt).HasColumnName("created_at").IsRequired();
            entity.Property(item => item.UpdatedAt).HasColumnName("updated_at").IsRequired();
            entity.Property(item => item.CompletedAt).HasColumnName("completed_at");
        });

        modelBuilder.Entity<IntegrationConnectionGrantEntity>(entity =>
        {
            entity.ToTable("integration_connection_grants");
            entity.HasKey(item => new { item.OrganizationId, item.GrantId });
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id").IsRequired().ValueGeneratedNever();
            entity.Property(item => item.GrantId).HasColumnName("grant_id").IsRequired().ValueGeneratedNever();
            entity.Property(item => item.ConnectionId).HasColumnName("connection_id").IsRequired();
            entity.Property(item => item.GranteeType).HasColumnName("grantee_type").IsRequired();
            entity.Property(item => item.GranteeId).HasColumnName("grantee_id").IsRequired();
            entity.Property(item => item.OperationsJson).HasColumnName("operations_json").IsRequired();
            entity.Property(item => item.Status).HasColumnName("status").IsRequired();
            entity.Property(item => item.Version).HasColumnName("version").IsRequired().IsConcurrencyToken();
            entity.Property(item => item.CreatedAt).HasColumnName("created_at").IsRequired();
            entity.Property(item => item.UpdatedAt).HasColumnName("updated_at").IsRequired();
        });

        modelBuilder.Entity<IntegrationConnectionEntity>(entity =>
        {
            entity.ToTable("integration_connections");
            entity.HasKey(item => new { item.OrganizationId, item.ConnectionId });
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id").IsRequired().ValueGeneratedNever();
            entity.Property(item => item.ConnectionId).HasColumnName("connection_id").IsRequired().ValueGeneratedNever();
            entity.Property(item => item.Name).HasColumnName("name").IsRequired();
            entity.Property(item => item.AdapterKind).HasColumnName("adapter_kind").IsRequired();
            entity.Property(item => item.Status).HasColumnName("status").IsRequired();
            entity.Property(item => item.SecretReference).HasColumnName("secret_reference").IsRequired();
            entity.Property(item => item.ConfigJson).HasColumnName("config_json").IsRequired();
            entity.Property(item => item.Version).HasColumnName("version").IsRequired().IsConcurrencyToken();
            entity.Property(item => item.CreatedAt).HasColumnName("created_at").IsRequired();
            entity.Property(item => item.UpdatedAt).HasColumnName("updated_at").IsRequired();
        });

        modelBuilder.Entity<IntegrationInboundEndpointEntity>(entity =>
        {
            entity.ToTable("integration_inbound_endpoints");
            entity.HasKey(item => new { item.OrganizationId, item.EndpointId });
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id").IsRequired().ValueGeneratedNever();
            entity.Property(item => item.EndpointId).HasColumnName("endpoint_id").IsRequired().ValueGeneratedNever();
            entity.Property(item => item.ConnectionId).HasColumnName("connection_id").IsRequired();
            entity.Property(item => item.Name).HasColumnName("name").IsRequired();
            entity.Property(item => item.MappingType).HasColumnName("mapping_type").IsRequired();
            entity.Property(item => item.MappingConfigJson).HasColumnName("mapping_config_json").IsRequired();
            entity.Property(item => item.Status).HasColumnName("status").IsRequired();
            entity.Property(item => item.MaxBodyBytes).HasColumnName("max_body_bytes").IsRequired();
            entity.Property(item => item.RateLimitPerMinute).HasColumnName("rate_limit_per_minute").IsRequired();
            entity.Property(item => item.ReplayWindowSeconds).HasColumnName("replay_window_seconds").IsRequired();
            entity.Property(item => item.Version).HasColumnName("version").IsRequired().IsConcurrencyToken();
            entity.Property(item => item.CreatedAt).HasColumnName("created_at").IsRequired();
            entity.Property(item => item.UpdatedAt).HasColumnName("updated_at").IsRequired();
        });

        modelBuilder.Entity<IntegrationInboundReceiptEntity>(entity =>
        {
            entity.ToTable("integration_inbound_receipts");
            entity.HasKey(item => new { item.OrganizationId, item.ReceiptId });
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id").IsRequired().ValueGeneratedNever();
            entity.Property(item => item.ReceiptId).HasColumnName("receipt_id").IsRequired().ValueGeneratedNever();
            entity.Property(item => item.EndpointId).HasColumnName("endpoint_id").IsRequired();
            entity.Property(item => item.ConnectionId).HasColumnName("connection_id").IsRequired();
            entity.Property(item => item.ProviderEventId).HasColumnName("provider_event_id");
            entity.Property(item => item.Status).HasColumnName("status").IsRequired();
            entity.Property(item => item.ReasonCode).HasColumnName("reason_code");
            entity.Property(item => item.DedupeKey).HasColumnName("dedupe_key");
            entity.Property(item => item.PayloadHash).HasColumnName("payload_hash");
            entity.Property(item => item.PayloadBytes).HasColumnName("payload_bytes").IsRequired();
            entity.Property(item => item.ReceivedAt).HasColumnName("received_at").IsRequired();
        });

        modelBuilder.Entity<OperationLinkEntity>(entity =>
        {
            entity.ToTable("operation_links");
            entity.HasKey(item => new { item.OrganizationId, item.LinkId });
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id").IsRequired().ValueGeneratedNever();
            entity.Property(item => item.LinkId).HasColumnName("link_id").IsRequired().ValueGeneratedNever();
            entity.Property(item => item.OperationId).HasColumnName("operation_id");
            entity.Property(item => item.SourceType).HasColumnName("source_type").IsRequired();
            entity.Property(item => item.SourceId).HasColumnName("source_id").IsRequired();
            entity.Property(item => item.TargetType).HasColumnName("target_type").IsRequired();
            entity.Property(item => item.TargetId).HasColumnName("target_id").IsRequired();
            entity.Property(item => item.TargetVersion).HasColumnName("target_version");
            entity.Property(item => item.Relation).HasColumnName("relation").IsRequired();
            entity.Property(item => item.CreatedByUserId).HasColumnName("created_by_user_id");
            entity.Property(item => item.CreatedAt).HasColumnName("created_at").IsRequired();
        });

        modelBuilder.Entity<OperationRunInboxEntity>(entity =>
        {
            entity.ToTable("operation_run_inbox");
            entity.HasKey(item => new { item.OrganizationId, item.RunId, item.RunSequence });
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id").IsRequired().ValueGeneratedNever();
            entity.Property(item => item.RunId).HasColumnName("run_id").IsRequired().ValueGeneratedNever();
            entity.Property(item => item.RunSequence).HasColumnName("run_sequence").IsRequired().ValueGeneratedNever();
            entity.Property(item => item.InboxId).HasColumnName("inbox_id").IsRequired();
            entity.Property(item => item.ProjectId).HasColumnName("project_id");
            entity.Property(item => item.EventType).HasColumnName("event_type").IsRequired();
            entity.Property(item => item.Status).HasColumnName("status");
            entity.Property(item => item.WaitingStepId).HasColumnName("waiting_step_id");
            entity.Property(item => item.OccurredAt).HasColumnName("occurred_at").IsRequired();
            entity.Property(item => item.ObservedAt).HasColumnName("observed_at").IsRequired();
        });

        modelBuilder.Entity<OperationRunStateEntity>(entity =>
        {
            entity.ToTable("operation_run_states");
            entity.HasKey(item => new { item.OrganizationId, item.RunId });
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id").IsRequired().ValueGeneratedNever();
            entity.Property(item => item.RunId).HasColumnName("run_id").IsRequired().ValueGeneratedNever();
            entity.Property(item => item.ProjectId).HasColumnName("project_id");
            entity.Property(item => item.Status).HasColumnName("status");
            entity.Property(item => item.WaitingStepId).HasColumnName("waiting_step_id");
            entity.Property(item => item.LastSequence).HasColumnName("last_sequence").IsRequired();
            entity.Property(item => item.ObservedAt).HasColumnName("observed_at").IsRequired();
        });

        modelBuilder.Entity<OperationTimelineEntity>(entity =>
        {
            entity.ToTable("operation_timeline");
            entity.HasKey(item => item.Sequence);
            entity.Property(item => item.Sequence).HasColumnName("sequence").ValueGeneratedOnAdd();
            entity.Property(item => item.TimelineId).HasColumnName("timeline_id").IsRequired();
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id").IsRequired();
            entity.Property(item => item.OperationId).HasColumnName("operation_id");
            entity.Property(item => item.EntityType).HasColumnName("entity_type").IsRequired();
            entity.Property(item => item.EntityId).HasColumnName("entity_id").IsRequired();
            entity.Property(item => item.EventType).HasColumnName("event_type").IsRequired();
            entity.Property(item => item.ActorType).HasColumnName("actor_type").IsRequired();
            entity.Property(item => item.ActorId).HasColumnName("actor_id");
            entity.Property(item => item.SummaryCode).HasColumnName("summary_code").IsRequired();
            entity.Property(item => item.MetadataJson).HasColumnName("metadata_json").IsRequired();
            entity.Property(item => item.OccurredAt).HasColumnName("occurred_at").IsRequired();
        });

        modelBuilder.Entity<OperationTypeVersionEntity>(entity =>
        {
            entity.ToTable("operation_type_versions");
            entity.HasKey(item => new { item.OrganizationId, item.TypeKey, item.Version });
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id").IsRequired().ValueGeneratedNever();
            entity.Property(item => item.TypeKey).HasColumnName("type_key").IsRequired().ValueGeneratedNever();
            entity.Property(item => item.Version).HasColumnName("version").IsRequired().ValueGeneratedNever().IsConcurrencyToken();
            entity.Property(item => item.Label).HasColumnName("label").IsRequired();
            entity.Property(item => item.Description).HasColumnName("description");
            entity.Property(item => item.SchemaJson).HasColumnName("schema_json").IsRequired();
            entity.Property(item => item.State).HasColumnName("state").IsRequired();
            entity.Property(item => item.CreatedAt).HasColumnName("created_at").IsRequired();
            entity.Property(item => item.UpdatedAt).HasColumnName("updated_at").IsRequired();
            entity.Property(item => item.PublishedAt).HasColumnName("published_at");
            entity.Property(item => item.DisabledAt).HasColumnName("disabled_at");
        });

        modelBuilder.Entity<OperationEntity>(entity =>
        {
            entity.ToTable("operations");
            entity.HasKey(item => item.OperationId);
            entity.Property(item => item.OperationId).HasColumnName("operation_id").ValueGeneratedNever();
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id").IsRequired();
            entity.Property(item => item.OperationTypeKey).HasColumnName("operation_type_key").IsRequired();
            entity.Property(item => item.OperationTypeVersion).HasColumnName("operation_type_version").IsRequired();
            entity.Property(item => item.Title).HasColumnName("title").IsRequired();
            entity.Property(item => item.Description).HasColumnName("description");
            entity.Property(item => item.State).HasColumnName("state").IsRequired();
            entity.Property(item => item.Priority).HasColumnName("priority").IsRequired();
            entity.Property(item => item.CoordinatorUserId).HasColumnName("coordinator_user_id");
            entity.Property(item => item.PartyId).HasColumnName("party_id");
            entity.Property(item => item.FieldsJson).HasColumnName("fields_json").IsRequired();
            entity.Property(item => item.OutcomeCode).HasColumnName("outcome_code");
            entity.Property(item => item.CancellationReasonCode).HasColumnName("cancellation_reason_code");
            entity.Property(item => item.CreatedAt).HasColumnName("created_at").IsRequired();
            entity.Property(item => item.UpdatedAt).HasColumnName("updated_at").IsRequired();
            entity.Property(item => item.ClosedAt).HasColumnName("closed_at");
            entity.Property(item => item.CancelledAt).HasColumnName("cancelled_at");
        });

        modelBuilder.Entity<OperationsIdempotencyKeyEntity>(entity =>
        {
            entity.ToTable("operations_idempotency_keys");
            entity.HasKey(item => new { item.OrganizationId, item.IdempotencyKey });
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id").IsRequired().ValueGeneratedNever();
            entity.Property(item => item.IdempotencyKey).HasColumnName("idempotency_key").IsRequired().ValueGeneratedNever();
            entity.Property(item => item.RequestFingerprint).HasColumnName("request_fingerprint").IsRequired();
            entity.Property(item => item.ResponseStatus).HasColumnName("response_status").IsRequired();
            entity.Property(item => item.ResponseContentType).HasColumnName("response_content_type");
            entity.Property(item => item.ResponseLocation).HasColumnName("response_location");
            entity.Property(item => item.ResponseBody).HasColumnName("response_body");
            entity.Property(item => item.ResourceId).HasColumnName("resource_id");
            entity.Property(item => item.CreatedAt).HasColumnName("created_at").IsRequired();
        });

        modelBuilder.Entity<OperationsOutboxEntity>(entity =>
        {
            entity.ToTable("operations_outbox");
            entity.HasKey(item => new { item.OrganizationId, item.OutboxId });
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id").IsRequired().ValueGeneratedNever();
            entity.Property(item => item.OutboxId).HasColumnName("outbox_id").IsRequired().ValueGeneratedNever();
            entity.Property(item => item.SourceType).HasColumnName("source_type").IsRequired();
            entity.Property(item => item.SourceId).HasColumnName("source_id").IsRequired();
            entity.Property(item => item.OperationId).HasColumnName("operation_id");
            entity.Property(item => item.WorkItemId).HasColumnName("work_item_id");
            entity.Property(item => item.ProjectId).HasColumnName("project_id").IsRequired();
            entity.Property(item => item.WorkflowId).HasColumnName("workflow_id").IsRequired();
            entity.Property(item => item.WorkflowVersion).HasColumnName("workflow_version").IsRequired();
            entity.Property(item => item.InputsJson).HasColumnName("inputs_json").IsRequired();
            entity.Property(item => item.Provider).HasColumnName("provider");
            entity.Property(item => item.Model).HasColumnName("model");
            entity.Property(item => item.ConnectionsJson).HasColumnName("connections_json");
            entity.Property(item => item.RequestKey).HasColumnName("request_key").IsRequired();
            entity.Property(item => item.ActorType).HasColumnName("actor_type").IsRequired();
            entity.Property(item => item.ActorId).HasColumnName("actor_id");
            entity.Property(item => item.ActorName).HasColumnName("actor_name").IsRequired();
            entity.Property(item => item.ActorUserId).HasColumnName("actor_user_id");
            entity.Property(item => item.ActorServiceIdentityId).HasColumnName("actor_service_identity_id");
            entity.Property(item => item.ActorAgentId).HasColumnName("actor_agent_id");
            entity.Property(item => item.ActorScopesJson).HasColumnName("actor_scopes_json").IsRequired();
            entity.Property(item => item.Status).HasColumnName("status").IsRequired();
            entity.Property(item => item.Attempts).HasColumnName("attempts").IsRequired();
            entity.Property(item => item.LeaseOwner).HasColumnName("lease_owner");
            entity.Property(item => item.LeaseExpiresAt).HasColumnName("lease_expires_at");
            entity.Property(item => item.NextAttemptAt).HasColumnName("next_attempt_at").IsRequired();
            entity.Property(item => item.LastError).HasColumnName("last_error");
            entity.Property(item => item.RunId).HasColumnName("run_id");
            entity.Property(item => item.CreatedAt).HasColumnName("created_at").IsRequired();
            entity.Property(item => item.UpdatedAt).HasColumnName("updated_at").IsRequired();
            entity.Property(item => item.DispatchedAt).HasColumnName("dispatched_at");
        });

        modelBuilder.Entity<OperationsReportOutboxEntity>(entity =>
        {
            entity.ToTable("operations_report_outbox");
            entity.HasKey(item => new { item.OrganizationId, item.OutboxId });
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id").IsRequired().ValueGeneratedNever();
            entity.Property(item => item.OutboxId).HasColumnName("outbox_id").IsRequired().ValueGeneratedNever();
            entity.Property(item => item.RuleRunId).HasColumnName("rule_run_id").IsRequired();
            entity.Property(item => item.RuleId).HasColumnName("rule_id").IsRequired();
            entity.Property(item => item.RuleVersion).HasColumnName("rule_version").IsRequired();
            entity.Property(item => item.ActionIndex).HasColumnName("action_index").IsRequired();
            entity.Property(item => item.RequestKey).HasColumnName("request_key").IsRequired();
            entity.Property(item => item.ProjectId).HasColumnName("project_id");
            entity.Property(item => item.ReportKey).HasColumnName("report_key").IsRequired();
            entity.Property(item => item.DefinitionVersion).HasColumnName("definition_version").IsRequired();
            entity.Property(item => item.TemplateKey).HasColumnName("template_key").IsRequired();
            entity.Property(item => item.TemplateVersion).HasColumnName("template_version").IsRequired();
            entity.Property(item => item.Format).HasColumnName("format").IsRequired();
            entity.Property(item => item.ParametersJson).HasColumnName("parameters_json");
            entity.Property(item => item.TimeZone).HasColumnName("time_zone");
            entity.Property(item => item.Locale).HasColumnName("locale");
            entity.Property(item => item.TriggeredAt).HasColumnName("triggered_at").IsRequired();
            entity.Property(item => item.AuthorityUserId).HasColumnName("authority_user_id").IsRequired();
            entity.Property(item => item.Status).HasColumnName("status").IsRequired();
            entity.Property(item => item.Attempts).HasColumnName("attempts").IsRequired();
            entity.Property(item => item.LeaseOwner).HasColumnName("lease_owner");
            entity.Property(item => item.LeaseExpiresAt).HasColumnName("lease_expires_at");
            entity.Property(item => item.NextAttemptAt).HasColumnName("next_attempt_at").IsRequired();
            entity.Property(item => item.LastErrorCode).HasColumnName("last_error_code");
            entity.Property(item => item.GenerationId).HasColumnName("generation_id");
            entity.Property(item => item.CreatedAt).HasColumnName("created_at").IsRequired();
            entity.Property(item => item.UpdatedAt).HasColumnName("updated_at").IsRequired();
            entity.Property(item => item.DispatchedAt).HasColumnName("dispatched_at");
        });

        modelBuilder.Entity<OperationsSavedViewEntity>(entity =>
        {
            entity.ToTable("operations_saved_views");
            entity.HasKey(item => new { item.OrganizationId, item.ViewId });
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id").IsRequired().ValueGeneratedNever();
            entity.Property(item => item.ViewId).HasColumnName("view_id").IsRequired().ValueGeneratedNever();
            entity.Property(item => item.OwnerUserId).HasColumnName("owner_user_id").IsRequired();
            entity.Property(item => item.Name).HasColumnName("name").IsRequired();
            entity.Property(item => item.ViewType).HasColumnName("view_type").IsRequired();
            entity.Property(item => item.FiltersJson).HasColumnName("filters_json").IsRequired();
            entity.Property(item => item.DisplayJson).HasColumnName("display_json").IsRequired();
            entity.Property(item => item.Shared).HasColumnName("shared").IsRequired();
            entity.Property(item => item.Version).HasColumnName("version").IsRequired().IsConcurrencyToken();
            entity.Property(item => item.CreatedAt).HasColumnName("created_at").IsRequired();
            entity.Property(item => item.UpdatedAt).HasColumnName("updated_at").IsRequired();
        });

        modelBuilder.Entity<OrganizationTimeZoneEntity>(entity =>
        {
            entity.ToTable("organization_time_zones");
            entity.HasKey(item => item.OrganizationId);
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id").IsRequired().ValueGeneratedNever();
            entity.Property(item => item.TimeZone).HasColumnName("time_zone").IsRequired();
            entity.Property(item => item.UpdatedAt).HasColumnName("updated_at").IsRequired();
            entity.Property(item => item.UpdatedByUserId).HasColumnName("updated_by_user_id");
        });

        modelBuilder.Entity<PartyEntity>(entity =>
        {
            entity.ToTable("parties");
            entity.HasKey(item => item.PartyId);
            entity.Property(item => item.PartyId).HasColumnName("party_id").ValueGeneratedNever();
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id").IsRequired();
            entity.Property(item => item.DisplayName).HasColumnName("display_name").IsRequired();
            entity.Property(item => item.Kind).HasColumnName("kind").IsRequired();
            entity.Property(item => item.ContactReference).HasColumnName("contact_reference");
            entity.Property(item => item.LinkedRecordId).HasColumnName("linked_record_id");
            entity.Property(item => item.CreatedAt).HasColumnName("created_at").IsRequired();
            entity.Property(item => item.UpdatedAt).HasColumnName("updated_at").IsRequired();
        });

        modelBuilder.Entity<QueueMemberEntity>(entity =>
        {
            entity.ToTable("queue_members");
            entity.HasKey(item => new { item.OrganizationId, item.QueueId, item.UserId });
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id").IsRequired().ValueGeneratedNever();
            entity.Property(item => item.QueueId).HasColumnName("queue_id").IsRequired().ValueGeneratedNever();
            entity.Property(item => item.UserId).HasColumnName("user_id").IsRequired().ValueGeneratedNever();
            entity.Property(item => item.CreatedAt).HasColumnName("created_at").IsRequired();
        });

        modelBuilder.Entity<QueueEntity>(entity =>
        {
            entity.ToTable("queues");
            entity.HasKey(item => item.QueueId);
            entity.Property(item => item.QueueId).HasColumnName("queue_id").ValueGeneratedNever();
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id").IsRequired();
            entity.Property(item => item.Name).HasColumnName("name").IsRequired();
            entity.Property(item => item.Description).HasColumnName("description");
            entity.Property(item => item.Status).HasColumnName("status").IsRequired();
            entity.Property(item => item.CreatedAt).HasColumnName("created_at").IsRequired();
            entity.Property(item => item.UpdatedAt).HasColumnName("updated_at").IsRequired();
            entity.Property(item => item.DisabledAt).HasColumnName("disabled_at");
        });

        modelBuilder.Entity<RecordIndexEntity>(entity =>
        {
            entity.ToTable("record_index");
            entity.HasKey(item => new { item.OrganizationId, item.RecordId, item.FieldName });
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id").IsRequired().ValueGeneratedNever();
            entity.Property(item => item.RecordId).HasColumnName("record_id").IsRequired().ValueGeneratedNever();
            entity.Property(item => item.FieldName).HasColumnName("field_name").IsRequired().ValueGeneratedNever();
            entity.Property(item => item.ValueText).HasColumnName("value_text").IsRequired();
        });

        modelBuilder.Entity<RecordRelationEntity>(entity =>
        {
            entity.ToTable("record_relations");
            entity.HasKey(item => new { item.OrganizationId, item.RecordId, item.RelationName, item.TargetType, item.TargetId });
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id").IsRequired().ValueGeneratedNever();
            entity.Property(item => item.RecordId).HasColumnName("record_id").IsRequired().ValueGeneratedNever();
            entity.Property(item => item.RelationName).HasColumnName("relation_name").IsRequired().ValueGeneratedNever();
            entity.Property(item => item.TargetType).HasColumnName("target_type").IsRequired().ValueGeneratedNever();
            entity.Property(item => item.TargetId).HasColumnName("target_id").IsRequired().ValueGeneratedNever();
            entity.Property(item => item.TargetTypeKey).HasColumnName("target_type_key");
            entity.Property(item => item.CreatedAt).HasColumnName("created_at").IsRequired();
        });

        modelBuilder.Entity<RecordTypeVersionEntity>(entity =>
        {
            entity.ToTable("record_type_versions");
            entity.HasKey(item => new { item.OrganizationId, item.TypeKey, item.Version });
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id").IsRequired().ValueGeneratedNever();
            entity.Property(item => item.TypeKey).HasColumnName("type_key").IsRequired().ValueGeneratedNever();
            entity.Property(item => item.Version).HasColumnName("version").IsRequired().ValueGeneratedNever().IsConcurrencyToken();
            entity.Property(item => item.Label).HasColumnName("label").IsRequired();
            entity.Property(item => item.Description).HasColumnName("description");
            entity.Property(item => item.SchemaJson).HasColumnName("schema_json").IsRequired();
            entity.Property(item => item.State).HasColumnName("state").IsRequired();
            entity.Property(item => item.CreatedAt).HasColumnName("created_at").IsRequired();
            entity.Property(item => item.UpdatedAt).HasColumnName("updated_at").IsRequired();
            entity.Property(item => item.PublishedAt).HasColumnName("published_at");
            entity.Property(item => item.DisabledAt).HasColumnName("disabled_at");
        });

        modelBuilder.Entity<RecordEntity>(entity =>
        {
            entity.ToTable("records");
            entity.HasKey(item => item.RecordId);
            entity.Property(item => item.RecordId).HasColumnName("record_id").ValueGeneratedNever();
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id").IsRequired();
            entity.Property(item => item.RecordTypeKey).HasColumnName("record_type_key").IsRequired();
            entity.Property(item => item.RecordTypeVersion).HasColumnName("record_type_version").IsRequired();
            entity.Property(item => item.OperationId).HasColumnName("operation_id").IsRequired();
            entity.Property(item => item.State).HasColumnName("state").IsRequired();
            entity.Property(item => item.FieldsJson).HasColumnName("fields_json").IsRequired();
            entity.Property(item => item.OwnerUserId).HasColumnName("owner_user_id");
            entity.Property(item => item.CreatedAt).HasColumnName("created_at").IsRequired();
            entity.Property(item => item.UpdatedAt).HasColumnName("updated_at").IsRequired();
        });

        modelBuilder.Entity<ReservationSetEntity>(entity =>
        {
            entity.ToTable("reservation_sets");
            entity.HasKey(item => item.ReservationSetId);
            entity.Property(item => item.ReservationSetId).HasColumnName("reservation_set_id").ValueGeneratedNever();
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id").IsRequired();
            entity.Property(item => item.Status).HasColumnName("status").IsRequired();
            entity.Property(item => item.Version).HasColumnName("version").IsRequired().IsConcurrencyToken();
            entity.Property(item => item.OperationId).HasColumnName("operation_id");
            entity.Property(item => item.CommitmentId).HasColumnName("commitment_id");
            entity.Property(item => item.WorkItemId).HasColumnName("work_item_id");
            entity.Property(item => item.HoldExpiresAt).HasColumnName("hold_expires_at");
            entity.Property(item => item.CreatedAt).HasColumnName("created_at").IsRequired();
            entity.Property(item => item.UpdatedAt).HasColumnName("updated_at").IsRequired();
            entity.Property(item => item.CancelledAt).HasColumnName("cancelled_at");
            entity.Property(item => item.FulfilledAt).HasColumnName("fulfilled_at");
            entity.Property(item => item.NoShowAt).HasColumnName("no_show_at");
        });

        modelBuilder.Entity<ReservationEntity>(entity =>
        {
            entity.ToTable("reservations");
            entity.HasKey(item => item.ReservationId);
            entity.Property(item => item.ReservationId).HasColumnName("reservation_id").ValueGeneratedNever();
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id").IsRequired();
            entity.Property(item => item.ReservationSetId).HasColumnName("reservation_set_id").IsRequired();
            entity.Property(item => item.ResourceId).HasColumnName("resource_id").IsRequired();
            entity.Property(item => item.ResourceTypeId).HasColumnName("resource_type_id").IsRequired();
            entity.Property(item => item.OperationId).HasColumnName("operation_id");
            entity.Property(item => item.CommitmentId).HasColumnName("commitment_id");
            entity.Property(item => item.WorkItemId).HasColumnName("work_item_id");
            entity.Property(item => item.Quantity).HasColumnName("quantity").IsRequired();
            entity.Property(item => item.StartAt).HasColumnName("start_at").IsRequired();
            entity.Property(item => item.EndAt).HasColumnName("end_at").IsRequired();
            entity.Property(item => item.BlockedStartAt).HasColumnName("blocked_start_at").IsRequired();
            entity.Property(item => item.BlockedEndAt).HasColumnName("blocked_end_at").IsRequired();
            entity.Property(item => item.Status).HasColumnName("status").IsRequired();
            entity.Property(item => item.Version).HasColumnName("version").IsRequired().IsConcurrencyToken();
            entity.Property(item => item.HoldExpiresAt).HasColumnName("hold_expires_at");
            entity.Property(item => item.SetupBufferSeconds).HasColumnName("setup_buffer_seconds").IsRequired();
            entity.Property(item => item.TeardownBufferSeconds).HasColumnName("teardown_buffer_seconds").IsRequired();
            entity.Property(item => item.MinGapSeconds).HasColumnName("min_gap_seconds").IsRequired();
            entity.Property(item => item.CreatedAt).HasColumnName("created_at").IsRequired();
            entity.Property(item => item.UpdatedAt).HasColumnName("updated_at").IsRequired();
        });

        modelBuilder.Entity<ResourceTypeEntity>(entity =>
        {
            entity.ToTable("resource_types");
            entity.HasKey(item => item.ResourceTypeId);
            entity.Property(item => item.ResourceTypeId).HasColumnName("resource_type_id").ValueGeneratedNever();
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id").IsRequired();
            entity.Property(item => item.TypeKey).HasColumnName("type_key").IsRequired();
            entity.Property(item => item.Name).HasColumnName("name").IsRequired();
            entity.Property(item => item.Description).HasColumnName("description");
            entity.Property(item => item.CapacityShape).HasColumnName("capacity_shape").IsRequired();
            entity.Property(item => item.MaxCapacity).HasColumnName("max_capacity").IsRequired();
            entity.Property(item => item.DefaultCapacity).HasColumnName("default_capacity").IsRequired();
            entity.Property(item => item.AllowSameOperationOverlap).HasColumnName("allow_same_operation_overlap").IsRequired();
            entity.Property(item => item.DefaultSetupBufferSeconds).HasColumnName("default_setup_buffer_seconds").IsRequired();
            entity.Property(item => item.DefaultTeardownBufferSeconds).HasColumnName("default_teardown_buffer_seconds").IsRequired();
            entity.Property(item => item.DefaultMinGapSeconds).HasColumnName("default_min_gap_seconds").IsRequired();
            entity.Property(item => item.Version).HasColumnName("version").IsRequired().IsConcurrencyToken();
            entity.Property(item => item.CreatedAt).HasColumnName("created_at").IsRequired();
            entity.Property(item => item.UpdatedAt).HasColumnName("updated_at").IsRequired();
        });

        modelBuilder.Entity<ResourceEntity>(entity =>
        {
            entity.ToTable("resources");
            entity.HasKey(item => item.ResourceId);
            entity.Property(item => item.ResourceId).HasColumnName("resource_id").ValueGeneratedNever();
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id").IsRequired();
            entity.Property(item => item.ResourceTypeId).HasColumnName("resource_type_id").IsRequired();
            entity.Property(item => item.Name).HasColumnName("name").IsRequired();
            entity.Property(item => item.Description).HasColumnName("description");
            entity.Property(item => item.Status).HasColumnName("status").IsRequired();
            entity.Property(item => item.TimeZone).HasColumnName("time_zone").IsRequired();
            entity.Property(item => item.CalendarId).HasColumnName("calendar_id");
            entity.Property(item => item.ReferenceType).HasColumnName("reference_type");
            entity.Property(item => item.ReferenceId).HasColumnName("reference_id");
            entity.Property(item => item.Capacity).HasColumnName("capacity").IsRequired();
            entity.Property(item => item.Location).HasColumnName("location");
            entity.Property(item => item.WeeklyWindowsJson).HasColumnName("weekly_windows_json").IsRequired();
            entity.Property(item => item.ExceptionsJson).HasColumnName("exceptions_json").IsRequired();
            entity.Property(item => item.SetupBufferSeconds).HasColumnName("setup_buffer_seconds").IsRequired();
            entity.Property(item => item.TeardownBufferSeconds).HasColumnName("teardown_buffer_seconds").IsRequired();
            entity.Property(item => item.MinGapSeconds).HasColumnName("min_gap_seconds").IsRequired();
            entity.Property(item => item.AllowSameOperationOverlap).HasColumnName("allow_same_operation_overlap").IsRequired();
            entity.Property(item => item.Version).HasColumnName("version").IsRequired().IsConcurrencyToken();
            entity.Property(item => item.CreatedAt).HasColumnName("created_at").IsRequired();
            entity.Property(item => item.UpdatedAt).HasColumnName("updated_at").IsRequired();
        });

        modelBuilder.Entity<RuleEventCursorEntity>(entity =>
        {
            entity.ToTable("rule_event_cursors");
            entity.HasKey(item => item.OrganizationId);
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id").IsRequired().ValueGeneratedNever();
            entity.Property(item => item.LastSequence).HasColumnName("last_sequence").IsRequired();
            entity.Property(item => item.UpdatedAt).HasColumnName("updated_at").IsRequired();
        });

        modelBuilder.Entity<RuleRunActionEntity>(entity =>
        {
            entity.ToTable("rule_run_actions");
            entity.HasKey(item => item.RuleRunActionId);
            entity.Property(item => item.RuleRunActionId).HasColumnName("rule_run_action_id").ValueGeneratedNever();
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id").IsRequired();
            entity.Property(item => item.RuleRunId).HasColumnName("rule_run_id").IsRequired();
            entity.Property(item => item.ActionIndex).HasColumnName("action_index").IsRequired();
            entity.Property(item => item.ActionKind).HasColumnName("action_kind").IsRequired();
            entity.Property(item => item.Status).HasColumnName("status").IsRequired();
            entity.Property(item => item.TargetType).HasColumnName("target_type");
            entity.Property(item => item.TargetId).HasColumnName("target_id");
            entity.Property(item => item.ResultCode).HasColumnName("result_code");
            entity.Property(item => item.ResultJson).HasColumnName("result_json").IsRequired();
            entity.Property(item => item.CreatedAt).HasColumnName("created_at").IsRequired();
            entity.Property(item => item.UpdatedAt).HasColumnName("updated_at").IsRequired();
        });

        modelBuilder.Entity<RuleRunEntity>(entity =>
        {
            entity.ToTable("rule_runs");
            entity.HasKey(item => item.RuleRunId);
            entity.Property(item => item.RuleRunId).HasColumnName("rule_run_id").ValueGeneratedNever();
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id").IsRequired();
            entity.Property(item => item.RuleId).HasColumnName("rule_id").IsRequired();
            entity.Property(item => item.RuleVersion).HasColumnName("rule_version").IsRequired();
            entity.Property(item => item.TriggerId).HasColumnName("trigger_id");
            entity.Property(item => item.EventId).HasColumnName("event_id");
            entity.Property(item => item.EventSequence).HasColumnName("event_sequence");
            entity.Property(item => item.TriggerOrEventKey).HasColumnName("trigger_or_event_key").IsRequired();
            entity.Property(item => item.StateReadAt).HasColumnName("state_read_at").IsRequired();
            entity.Property(item => item.Status).HasColumnName("status").IsRequired();
            entity.Property(item => item.Outcome).HasColumnName("outcome");
            entity.Property(item => item.ActionResultsJson).HasColumnName("action_results_json").IsRequired();
            entity.Property(item => item.AttemptCount).HasColumnName("attempt_count").IsRequired();
            entity.Property(item => item.FailureCode).HasColumnName("failure_code");
            entity.Property(item => item.AutomationIdentityId).HasColumnName("automation_identity_id").IsRequired();
            entity.Property(item => item.ClaimOwner).HasColumnName("claim_owner");
            entity.Property(item => item.LeaseToken).HasColumnName("lease_token");
            entity.Property(item => item.LeaseExpiresAt).HasColumnName("lease_expires_at");
            entity.Property(item => item.ExceptionWorkItemId).HasColumnName("exception_work_item_id");
            entity.Property(item => item.CreatedAt).HasColumnName("created_at").IsRequired();
            entity.Property(item => item.UpdatedAt).HasColumnName("updated_at").IsRequired();
        });

        modelBuilder.Entity<RuleVersionEntity>(entity =>
        {
            entity.ToTable("rule_versions");
            entity.HasKey(item => new { item.OrganizationId, item.RuleId, item.Version });
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id").IsRequired().ValueGeneratedNever();
            entity.Property(item => item.RuleId).HasColumnName("rule_id").IsRequired().ValueGeneratedNever();
            entity.Property(item => item.Version).HasColumnName("version").IsRequired().ValueGeneratedNever().IsConcurrencyToken();
            entity.Property(item => item.Name).HasColumnName("name").IsRequired();
            entity.Property(item => item.Description).HasColumnName("description");
            entity.Property(item => item.TriggerJson).HasColumnName("trigger_json").IsRequired();
            entity.Property(item => item.ConditionsJson).HasColumnName("conditions_json").IsRequired();
            entity.Property(item => item.ActionsJson).HasColumnName("actions_json").IsRequired();
            entity.Property(item => item.AutomationIdentityId).HasColumnName("automation_identity_id").IsRequired();
            entity.Property(item => item.CatalogueVersion).HasColumnName("catalogue_version").IsRequired();
            entity.Property(item => item.CreatedAt).HasColumnName("created_at").IsRequired();
            entity.Property(item => item.ReportingAuthorityUserId).HasColumnName("reporting_authority_user_id");
        });

        modelBuilder.Entity<RuleEntity>(entity =>
        {
            entity.ToTable("rules");
            entity.HasKey(item => item.RuleId);
            entity.Property(item => item.RuleId).HasColumnName("rule_id").ValueGeneratedNever();
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id").IsRequired();
            entity.Property(item => item.OwnerUserId).HasColumnName("owner_user_id");
            entity.Property(item => item.Name).HasColumnName("name").IsRequired();
            entity.Property(item => item.Description).HasColumnName("description");
            entity.Property(item => item.Status).HasColumnName("status").IsRequired();
            entity.Property(item => item.CurrentVersion).HasColumnName("current_version").IsRequired();
            entity.Property(item => item.CreatedAt).HasColumnName("created_at").IsRequired();
            entity.Property(item => item.UpdatedAt).HasColumnName("updated_at").IsRequired();
        });

        modelBuilder.Entity<OperationsMigrationEntity>(entity =>
        {
            entity.ToTable("schema_migrations");
            entity.HasKey(item => item.Version);
            entity.Property(item => item.Version).HasColumnName("version").IsRequired().ValueGeneratedNever();
            entity.Property(item => item.Name).HasColumnName("name").IsRequired();
            entity.Property(item => item.AppliedAt).HasColumnName("applied_at").HasUtcTimestampConversion().IsRequired();
        });

        modelBuilder.Entity<TeamMemberEntity>(entity =>
        {
            entity.ToTable("team_members");
            entity.HasKey(item => new { item.OrganizationId, item.TeamId, item.UserId });
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id").IsRequired().ValueGeneratedNever();
            entity.Property(item => item.TeamId).HasColumnName("team_id").IsRequired().ValueGeneratedNever();
            entity.Property(item => item.UserId).HasColumnName("user_id").IsRequired().ValueGeneratedNever();
            entity.Property(item => item.CreatedAt).HasColumnName("created_at").IsRequired();
        });

        modelBuilder.Entity<TeamEntity>(entity =>
        {
            entity.ToTable("teams");
            entity.HasKey(item => item.TeamId);
            entity.Property(item => item.TeamId).HasColumnName("team_id").ValueGeneratedNever();
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id").IsRequired();
            entity.Property(item => item.Name).HasColumnName("name").IsRequired();
            entity.Property(item => item.Description).HasColumnName("description");
            entity.Property(item => item.Status).HasColumnName("status").IsRequired();
            entity.Property(item => item.CreatedAt).HasColumnName("created_at").IsRequired();
            entity.Property(item => item.UpdatedAt).HasColumnName("updated_at").IsRequired();
            entity.Property(item => item.DisabledAt).HasColumnName("disabled_at");
        });

        modelBuilder.Entity<TriggerFireEntity>(entity =>
        {
            entity.ToTable("trigger_fires");
            entity.HasKey(item => item.TriggerFireId);
            entity.Property(item => item.TriggerFireId).HasColumnName("trigger_fire_id").ValueGeneratedNever();
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id").IsRequired();
            entity.Property(item => item.TriggerId).HasColumnName("trigger_id").IsRequired();
            entity.Property(item => item.ScheduledFor).HasColumnName("scheduled_for").IsRequired();
            entity.Property(item => item.Status).HasColumnName("status").IsRequired();
            entity.Property(item => item.RuleRunId).HasColumnName("rule_run_id");
            entity.Property(item => item.LeaseToken).HasColumnName("lease_token");
            entity.Property(item => item.FailureCode).HasColumnName("failure_code");
            entity.Property(item => item.Outcome).HasColumnName("outcome");
            entity.Property(item => item.CreatedAt).HasColumnName("created_at").IsRequired();
            entity.Property(item => item.UpdatedAt).HasColumnName("updated_at").IsRequired();
        });

        modelBuilder.Entity<TriggerEntity>(entity =>
        {
            entity.ToTable("triggers");
            entity.HasKey(item => item.TriggerId);
            entity.Property(item => item.TriggerId).HasColumnName("trigger_id").ValueGeneratedNever();
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id").IsRequired();
            entity.Property(item => item.RuleId).HasColumnName("rule_id").IsRequired();
            entity.Property(item => item.RuleVersion).HasColumnName("rule_version").IsRequired();
            entity.Property(item => item.Kind).HasColumnName("kind").IsRequired();
            entity.Property(item => item.Enabled).HasColumnName("enabled").IsRequired();
            entity.Property(item => item.CreatedAt).HasColumnName("created_at").IsRequired();
            entity.Property(item => item.UpdatedAt).HasColumnName("updated_at").IsRequired();
            entity.Property(item => item.NextDueAt).HasColumnName("next_due_at");
            entity.Property(item => item.LastFiredAt).HasColumnName("last_fired_at");
            entity.Property(item => item.Status).HasColumnName("status").IsRequired();
            entity.Property(item => item.CatchUpPolicy).HasColumnName("catch_up_policy").IsRequired();
            entity.Property(item => item.CatchUpLimit).HasColumnName("catch_up_limit").IsRequired();
            entity.Property(item => item.RetryMaxAttempts).HasColumnName("retry_max_attempts").IsRequired();
            entity.Property(item => item.RetryBaseSeconds).HasColumnName("retry_base_seconds").IsRequired();
            entity.Property(item => item.ClaimedBy).HasColumnName("claimed_by");
            entity.Property(item => item.ClaimedAt).HasColumnName("claimed_at");
            entity.Property(item => item.ClaimedScheduledFor).HasColumnName("claimed_scheduled_for");
            entity.Property(item => item.LeaseToken).HasColumnName("lease_token");
            entity.Property(item => item.LeaseExpiresAt).HasColumnName("lease_expires_at");
            entity.Property(item => item.AttemptCount).HasColumnName("attempt_count").IsRequired();
            entity.Property(item => item.FailureCode).HasColumnName("failure_code");
            entity.Property(item => item.LastOutcome).HasColumnName("last_outcome");
            entity.Property(item => item.ScheduledReferenceAt).HasColumnName("scheduled_reference_at");
            entity.Property(item => item.LastSkippedCount).HasColumnName("last_skipped_count").IsRequired();
            entity.Property(item => item.LastSkippedFirstFor).HasColumnName("last_skipped_first_for");
            entity.Property(item => item.LastSkippedLastFor).HasColumnName("last_skipped_last_for");
            entity.Property(item => item.CatchUpRemaining).HasColumnName("catch_up_remaining").IsRequired();
        });

        modelBuilder.Entity<WorkItemDecisionEntity>(entity =>
        {
            entity.ToTable("work_item_decisions");
            entity.HasKey(item => item.DecisionId);
            entity.Property(item => item.DecisionId).HasColumnName("decision_id").ValueGeneratedNever();
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id").IsRequired();
            entity.Property(item => item.WorkItemId).HasColumnName("work_item_id").IsRequired();
            entity.Property(item => item.OperationId).HasColumnName("operation_id");
            entity.Property(item => item.Prompt).HasColumnName("prompt").IsRequired();
            entity.Property(item => item.DueAt).HasColumnName("due_at");
            entity.Property(item => item.Status).HasColumnName("status").IsRequired();
            entity.Property(item => item.Outcome).HasColumnName("outcome");
            entity.Property(item => item.Note).HasColumnName("note");
            entity.Property(item => item.DeciderUserId).HasColumnName("decider_user_id");
            entity.Property(item => item.CreatedByUserId).HasColumnName("created_by_user_id");
            entity.Property(item => item.CreatedAt).HasColumnName("created_at").IsRequired();
            entity.Property(item => item.UpdatedAt).HasColumnName("updated_at").IsRequired();
            entity.Property(item => item.DecidedAt).HasColumnName("decided_at");
        });

        modelBuilder.Entity<WorkItemDependencyEntity>(entity =>
        {
            entity.ToTable("work_item_dependencies");
            entity.HasKey(item => new { item.OrganizationId, item.WorkItemId, item.DependsOnWorkItemId });
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id").IsRequired().ValueGeneratedNever();
            entity.Property(item => item.WorkItemId).HasColumnName("work_item_id").IsRequired().ValueGeneratedNever();
            entity.Property(item => item.DependsOnWorkItemId).HasColumnName("depends_on_work_item_id").IsRequired().ValueGeneratedNever();
            entity.Property(item => item.CreatedByUserId).HasColumnName("created_by_user_id");
            entity.Property(item => item.CreatedAt).HasColumnName("created_at").IsRequired();
        });

        modelBuilder.Entity<WorkItemEventEntity>(entity =>
        {
            entity.ToTable("work_item_events");
            entity.HasKey(item => item.Sequence);
            entity.Property(item => item.Sequence).HasColumnName("sequence").ValueGeneratedOnAdd();
            entity.Property(item => item.EventId).HasColumnName("event_id").IsRequired();
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id").IsRequired();
            entity.Property(item => item.WorkItemId).HasColumnName("work_item_id").IsRequired();
            entity.Property(item => item.OperationId).HasColumnName("operation_id");
            entity.Property(item => item.EventType).HasColumnName("event_type").IsRequired();
            entity.Property(item => item.ActorType).HasColumnName("actor_type").IsRequired();
            entity.Property(item => item.ActorId).HasColumnName("actor_id");
            entity.Property(item => item.SummaryCode).HasColumnName("summary_code").IsRequired();
            entity.Property(item => item.MetadataJson).HasColumnName("metadata_json").IsRequired();
            entity.Property(item => item.OccurredAt).HasColumnName("occurred_at").IsRequired();
        });

        modelBuilder.Entity<WorkItemEntity>(entity =>
        {
            entity.ToTable("work_items");
            entity.HasKey(item => item.WorkItemId);
            entity.Property(item => item.WorkItemId).HasColumnName("work_item_id").ValueGeneratedNever();
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id").IsRequired();
            entity.Property(item => item.OperationId).HasColumnName("operation_id");
            entity.Property(item => item.QueueId).HasColumnName("queue_id");
            entity.Property(item => item.Kind).HasColumnName("kind").IsRequired();
            entity.Property(item => item.Title).HasColumnName("title").IsRequired();
            entity.Property(item => item.Description).HasColumnName("description");
            entity.Property(item => item.Status).HasColumnName("status").IsRequired();
            entity.Property(item => item.Priority).HasColumnName("priority").IsRequired();
            entity.Property(item => item.AssigneeType).HasColumnName("assignee_type");
            entity.Property(item => item.AssigneeId).HasColumnName("assignee_id");
            entity.Property(item => item.DueAt).HasColumnName("due_at");
            entity.Property(item => item.CompletionCriteriaJson).HasColumnName("completion_criteria_json").IsRequired();
            entity.Property(item => item.BlockedReasonCode).HasColumnName("blocked_reason_code");
            entity.Property(item => item.CancellationReasonCode).HasColumnName("cancellation_reason_code");
            entity.Property(item => item.Version).HasColumnName("version").IsRequired().IsConcurrencyToken();
            entity.Property(item => item.CreatedAt).HasColumnName("created_at").IsRequired();
            entity.Property(item => item.UpdatedAt).HasColumnName("updated_at").IsRequired();
            entity.Property(item => item.CompletedAt).HasColumnName("completed_at");
            entity.Property(item => item.CancelledAt).HasColumnName("cancelled_at");
        });

        StoryForgeQueryFilters.ApplyOrganizationScope<AutomationIdentityDesignationEntity>(modelBuilder, this, entity => entity.OrganizationId);
        StoryForgeQueryFilters.ApplyOrganizationScope<BusinessEventDuplicateEntity>(modelBuilder, this, entity => entity.OrganizationId);
        StoryForgeQueryFilters.ApplyOrganizationScope<BusinessEventEntity>(modelBuilder, this, entity => entity.OrganizationId);
        StoryForgeQueryFilters.ApplyOrganizationScope<CalendarEntity>(modelBuilder, this, entity => entity.OrganizationId);
        StoryForgeQueryFilters.ApplyOrganizationScope<CommitmentBreachEntity>(modelBuilder, this, entity => entity.OrganizationId);
        StoryForgeQueryFilters.ApplyOrganizationScope<CommitmentRiskPolicyEntity>(modelBuilder, this, entity => entity.OrganizationId);
        StoryForgeQueryFilters.ApplyOrganizationScope<CommitmentEntity>(modelBuilder, this, entity => entity.OrganizationId);
        StoryForgeQueryFilters.ApplyOrganizationScope<IntegrationActionExceptionEntity>(modelBuilder, this, entity => entity.OrganizationId);
        StoryForgeQueryFilters.ApplyOrganizationScope<IntegrationActionOutboxEntity>(modelBuilder, this, entity => entity.OrganizationId);
        StoryForgeQueryFilters.ApplyOrganizationScope<IntegrationConnectionGrantEntity>(modelBuilder, this, entity => entity.OrganizationId);
        StoryForgeQueryFilters.ApplyOrganizationScope<IntegrationConnectionEntity>(modelBuilder, this, entity => entity.OrganizationId);
        StoryForgeQueryFilters.ApplyOrganizationScope<IntegrationInboundEndpointEntity>(modelBuilder, this, entity => entity.OrganizationId);
        StoryForgeQueryFilters.ApplyOrganizationScope<IntegrationInboundReceiptEntity>(modelBuilder, this, entity => entity.OrganizationId);
        StoryForgeQueryFilters.ApplyOrganizationScope<OperationLinkEntity>(modelBuilder, this, entity => entity.OrganizationId);
        StoryForgeQueryFilters.ApplyOrganizationScope<OperationRunInboxEntity>(modelBuilder, this, entity => entity.OrganizationId, entity => entity.ProjectId);
        StoryForgeQueryFilters.ApplyOrganizationScope<OperationRunStateEntity>(modelBuilder, this, entity => entity.OrganizationId, entity => entity.ProjectId);
        StoryForgeQueryFilters.ApplyOrganizationScope<OperationTimelineEntity>(modelBuilder, this, entity => entity.OrganizationId);
        StoryForgeQueryFilters.ApplyOrganizationScope<OperationTypeVersionEntity>(modelBuilder, this, entity => entity.OrganizationId);
        StoryForgeQueryFilters.ApplyOrganizationScope<OperationEntity>(modelBuilder, this, entity => entity.OrganizationId);
        StoryForgeQueryFilters.ApplyOrganizationScope<OperationsIdempotencyKeyEntity>(modelBuilder, this, entity => entity.OrganizationId);
        StoryForgeQueryFilters.ApplyOrganizationScope<OperationsOutboxEntity>(modelBuilder, this, entity => entity.OrganizationId, entity => entity.ProjectId);
        StoryForgeQueryFilters.ApplyOrganizationScope<OperationsReportOutboxEntity>(modelBuilder, this, entity => entity.OrganizationId, entity => entity.ProjectId);
        StoryForgeQueryFilters.ApplyOrganizationScope<OperationsSavedViewEntity>(modelBuilder, this, entity => entity.OrganizationId);
        StoryForgeQueryFilters.ApplyOrganizationScope<OrganizationTimeZoneEntity>(modelBuilder, this, entity => entity.OrganizationId);
        StoryForgeQueryFilters.ApplyOrganizationScope<PartyEntity>(modelBuilder, this, entity => entity.OrganizationId);
        StoryForgeQueryFilters.ApplyOrganizationScope<QueueMemberEntity>(modelBuilder, this, entity => entity.OrganizationId);
        StoryForgeQueryFilters.ApplyOrganizationScope<QueueEntity>(modelBuilder, this, entity => entity.OrganizationId);
        StoryForgeQueryFilters.ApplyOrganizationScope<RecordIndexEntity>(modelBuilder, this, entity => entity.OrganizationId);
        StoryForgeQueryFilters.ApplyOrganizationScope<RecordRelationEntity>(modelBuilder, this, entity => entity.OrganizationId);
        StoryForgeQueryFilters.ApplyOrganizationScope<RecordTypeVersionEntity>(modelBuilder, this, entity => entity.OrganizationId);
        StoryForgeQueryFilters.ApplyOrganizationScope<RecordEntity>(modelBuilder, this, entity => entity.OrganizationId);
        StoryForgeQueryFilters.ApplyOrganizationScope<ReservationSetEntity>(modelBuilder, this, entity => entity.OrganizationId);
        StoryForgeQueryFilters.ApplyOrganizationScope<ReservationEntity>(modelBuilder, this, entity => entity.OrganizationId);
        StoryForgeQueryFilters.ApplyOrganizationScope<ResourceTypeEntity>(modelBuilder, this, entity => entity.OrganizationId);
        StoryForgeQueryFilters.ApplyOrganizationScope<ResourceEntity>(modelBuilder, this, entity => entity.OrganizationId);
        StoryForgeQueryFilters.ApplyOrganizationScope<RuleEventCursorEntity>(modelBuilder, this, entity => entity.OrganizationId);
        StoryForgeQueryFilters.ApplyOrganizationScope<RuleRunActionEntity>(modelBuilder, this, entity => entity.OrganizationId);
        StoryForgeQueryFilters.ApplyOrganizationScope<RuleRunEntity>(modelBuilder, this, entity => entity.OrganizationId);
        StoryForgeQueryFilters.ApplyOrganizationScope<RuleVersionEntity>(modelBuilder, this, entity => entity.OrganizationId);
        StoryForgeQueryFilters.ApplyOrganizationScope<RuleEntity>(modelBuilder, this, entity => entity.OrganizationId);
        StoryForgeQueryFilters.ApplyOrganizationScope<TeamMemberEntity>(modelBuilder, this, entity => entity.OrganizationId);
        StoryForgeQueryFilters.ApplyOrganizationScope<TeamEntity>(modelBuilder, this, entity => entity.OrganizationId);
        StoryForgeQueryFilters.ApplyOrganizationScope<TriggerFireEntity>(modelBuilder, this, entity => entity.OrganizationId);
        StoryForgeQueryFilters.ApplyOrganizationScope<TriggerEntity>(modelBuilder, this, entity => entity.OrganizationId);
        StoryForgeQueryFilters.ApplyOrganizationScope<WorkItemDecisionEntity>(modelBuilder, this, entity => entity.OrganizationId);
        StoryForgeQueryFilters.ApplyOrganizationScope<WorkItemDependencyEntity>(modelBuilder, this, entity => entity.OrganizationId);
        StoryForgeQueryFilters.ApplyOrganizationScope<WorkItemEventEntity>(modelBuilder, this, entity => entity.OrganizationId);
        StoryForgeQueryFilters.ApplyOrganizationScope<WorkItemEntity>(modelBuilder, this, entity => entity.OrganizationId);

        base.OnModelCreating(modelBuilder);
    }
}
