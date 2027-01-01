using Microsoft.EntityFrameworkCore;

namespace CronusFlow.Operations.Data;

public sealed partial class OperationsDbContext
{
    partial void ConfigureSchema(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);

        modelBuilder.Entity<AutomationIdentityDesignationEntity>(entity =>
        {
        });

        modelBuilder.Entity<BusinessEventDuplicateEntity>(entity =>
        {
            entity.Property(e => e.DuplicateCount).HasDefaultValueSql("0");
        });

        modelBuilder.Entity<BusinessEventMaintenanceEntity>(entity =>
        {
            entity.ToTable("business_event_maintenance", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_business_event_maintenance_1", "singleton = 1");
            });
        });

        modelBuilder.Entity<BusinessEventEntity>(entity =>
        {
            entity.ToTable("business_events", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_business_events_1", "source IN ('internal', 'run', 'integration', 'user', 'system')");
            });
            entity.HasAlternateKey(e => e.EventId);
            entity.HasAlternateKey(e => new { e.OrganizationId, e.EventKey });
            entity.HasIndex(e => new { e.OrganizationId, e.OccurredAt, e.Sequence }).HasDatabaseName("business_events_org_occurred");
            entity.HasIndex(e => new { e.OrganizationId, e.Sequence }).HasDatabaseName("business_events_org_sequence");
            entity.HasIndex(e => new { e.OrganizationId, e.Source, e.Sequence }).HasDatabaseName("business_events_org_source_sequence");
            entity.HasIndex(e => new { e.OrganizationId, e.SubjectType, e.SubjectId, e.Sequence }).HasDatabaseName("business_events_org_subject_sequence");
            entity.HasIndex(e => new { e.OrganizationId, e.EventType, e.Sequence }).HasDatabaseName("business_events_org_type_sequence");
        });

        modelBuilder.Entity<CalendarEntity>(entity =>
        {
            entity.Property(e => e.ClosuresJson).HasDefaultValueSql("'[]'");
            entity.Property(e => e.DateOverridesJson).HasDefaultValueSql("'[]'");
            entity.Property(e => e.DatedExceptionsJson).HasDefaultValueSql("'[]'");
            entity.ToTable("calendars", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_calendars_1", "version > 0");
            });
        });

        modelBuilder.Entity<CommitmentBreachEntity>(entity =>
        {
            entity.HasIndex(e => new { e.OrganizationId, e.BreachedAt, e.CommitmentId }).HasDatabaseName("commitment_breaches_org");
        });

        modelBuilder.Entity<CommitmentRiskPolicyEntity>(entity =>
        {
            entity.ToTable("commitment_risk_policies", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_commitment_risk_policies_1", "at_risk_lead_seconds BETWEEN 0 AND 2592000");
                tableBuilder.HasCheckConstraint("ck_commitment_risk_policies_2", "require_incomplete_work IN (0, 1)");
            });
        });

        modelBuilder.Entity<CommitmentEntity>(entity =>
        {
            entity.Property(e => e.DeadlineKind).HasDefaultValueSql("'fixed'");
            entity.ToTable("commitments", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_commitments_1", "deadline_kind IN ('fixed', 'business_days', 'business_hours')");
                tableBuilder.HasCheckConstraint("ck_commitments_2", "deadline_amount IS NULL OR deadline_amount > 0");
            });
            entity.HasIndex(e => new { e.OrganizationId, e.CalendarId }).HasDatabaseName("commitments_org_calendar");
            entity.HasIndex(e => new { e.OrganizationId, e.DueAt, e.State }).HasDatabaseName("commitments_org_due");
            entity.HasIndex(e => new { e.OrganizationId, e.OperationId, e.CreatedAt, e.CommitmentId }).HasDatabaseName("commitments_org_operation");
            entity.HasIndex(e => new { e.OrganizationId, e.State, e.DueAt }).HasDatabaseName("commitments_org_state");
        });

        modelBuilder.Entity<IntegrationActionExceptionEntity>(entity =>
        {
            entity.ToTable("integration_action_exceptions", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_integration_action_exceptions_1", "status IN ('open', 'resolved')");
            });
            entity.HasAlternateKey(e => new { e.OrganizationId, e.ActionId });
            entity.HasIndex(e => new { e.OrganizationId, e.Status, e.CreatedAt }).HasDatabaseName("integration_exceptions_org_status");
        });

        modelBuilder.Entity<IntegrationActionOutboxEntity>(entity =>
        {
            entity.Property(e => e.Attempts).HasDefaultValueSql("0");
            entity.ToTable("integration_action_outbox", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_integration_action_outbox_1", "operation IN ('notification.deliver', 'webhook.post')");
                tableBuilder.HasCheckConstraint("ck_integration_action_outbox_2", "status IN ('pending', 'dispatching', 'succeeded', 'failed', 'unknown')");
                tableBuilder.HasCheckConstraint("ck_integration_action_outbox_3", "timeout_seconds BETWEEN 1 AND 60");
            });
            entity.HasAlternateKey(e => new { e.OrganizationId, e.ConnectionId, e.IdempotencyKey });
            entity.HasIndex(e => new { e.OrganizationId, e.Status, e.NextAttemptAt, e.CreatedAt }).HasDatabaseName("integration_actions_org_status");
        });

        modelBuilder.Entity<IntegrationConnectionGrantEntity>(entity =>
        {
            entity.ToTable("integration_connection_grants", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_integration_connection_grants_1", "grantee_type IN ('endpoint', 'rule')");
                tableBuilder.HasCheckConstraint("ck_integration_connection_grants_2", "status IN ('active', 'revoked')");
                tableBuilder.HasCheckConstraint("ck_integration_connection_grants_3", "version > 0");
            });
            entity.HasAlternateKey(e => new { e.OrganizationId, e.ConnectionId, e.GranteeType, e.GranteeId });
            entity.HasIndex(e => new { e.OrganizationId, e.ConnectionId, e.Status }).HasDatabaseName("integration_grants_org_connection");
        });

        modelBuilder.Entity<IntegrationConnectionEntity>(entity =>
        {
            entity.ToTable("integration_connections", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_integration_connections_1", "status IN ('active', 'disabled')");
                tableBuilder.HasCheckConstraint("ck_integration_connections_2", "version > 0");
            });
            entity.HasIndex(e => new { e.OrganizationId, e.Name }).IsUnique().HasDatabaseName("integration_connections_org_name");
            entity.HasIndex(e => new { e.OrganizationId, e.Status, e.ConnectionId }).HasDatabaseName("integration_connections_org_status");
        });

        modelBuilder.Entity<IntegrationInboundEndpointEntity>(entity =>
        {
            entity.ToTable("integration_inbound_endpoints", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_integration_inbound_endpoints_1", "status IN ('active', 'disabled')");
                tableBuilder.HasCheckConstraint("ck_integration_inbound_endpoints_2", "max_body_bytes BETWEEN 256 AND 1048576");
                tableBuilder.HasCheckConstraint("ck_integration_inbound_endpoints_3", "rate_limit_per_minute BETWEEN 1 AND 600");
                tableBuilder.HasCheckConstraint("ck_integration_inbound_endpoints_4", "replay_window_seconds BETWEEN 30 AND 86400");
                tableBuilder.HasCheckConstraint("ck_integration_inbound_endpoints_5", "version > 0");
            });
            entity.HasIndex(e => new { e.OrganizationId, e.Name }).IsUnique().HasDatabaseName("integration_endpoints_org_name");
            entity.HasIndex(e => new { e.OrganizationId, e.ConnectionId, e.Status }).HasDatabaseName("integration_endpoints_org_connection");
        });

        modelBuilder.Entity<IntegrationInboundReceiptEntity>(entity =>
        {
            entity.ToTable("integration_inbound_receipts", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_integration_inbound_receipts_1", "status IN ('accepted', 'rejected', 'duplicate')");
            });
            entity.HasIndex(e => new { e.OrganizationId, e.EndpointId, e.DedupeKey }).HasDatabaseName("integration_receipts_dedupe").IsUnique().HasFilter("dedupe_key IS NOT NULL");
            entity.HasIndex(e => new { e.OrganizationId, e.EndpointId, e.ReceivedAt }).HasDatabaseName("integration_receipts_org_endpoint_time");
        });

        modelBuilder.Entity<OperationLinkEntity>(entity =>
        {
            entity.HasIndex(e => new { e.OrganizationId, e.OperationId, e.CreatedAt, e.LinkId }).HasDatabaseName("operation_links_org_operation");
            entity.HasIndex(e => new { e.OrganizationId, e.SourceType, e.SourceId, e.CreatedAt, e.LinkId }).HasDatabaseName("operation_links_org_source");
        });

        modelBuilder.Entity<OperationRunInboxEntity>(entity =>
        {
            entity.ToTable("operation_run_inbox", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_operation_run_inbox_1", "run_sequence > 0");
            });
            entity.HasAlternateKey(e => e.InboxId);
            entity.HasIndex(e => new { e.OrganizationId, e.RunId, e.RunSequence }).HasDatabaseName("operation_run_inbox_run");
        });

        modelBuilder.Entity<OperationRunStateEntity>(entity =>
        {
            entity.Property(e => e.LastSequence).HasDefaultValueSql("0");
            entity.ToTable("operation_run_states", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_operation_run_states_1", "last_sequence >= 0");
            });
            entity.HasIndex(e => new { e.OrganizationId, e.Status, e.ObservedAt }).HasDatabaseName("operation_run_states_org_status");
        });

        modelBuilder.Entity<OperationTimelineEntity>(entity =>
        {
            entity.HasAlternateKey(e => e.TimelineId);
            entity.HasIndex(e => new { e.OrganizationId, e.OperationId, e.Sequence }).HasDatabaseName("operation_timeline_org_operation");
            entity.HasIndex(e => new { e.OrganizationId, e.OperationId, e.Sequence }).HasDatabaseName("operation_timeline_org_operation_sequence");
            entity.HasIndex(e => new { e.OrganizationId, e.Sequence }).HasDatabaseName("operation_timeline_org_sequence").IsDescending(false, true);
        });

        modelBuilder.Entity<OperationTypeVersionEntity>(entity =>
        {
            entity.ToTable("operation_type_versions", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_operation_type_versions_1", "version > 0");
                tableBuilder.HasCheckConstraint("ck_operation_type_versions_2", "state IN ('draft', 'published', 'disabled')");
            });
            entity.HasIndex(e => new { e.OrganizationId, e.State, e.TypeKey, e.Version }).HasDatabaseName("operation_type_versions_org_state");
        });

        modelBuilder.Entity<OperationEntity>(entity =>
        {
            entity.HasIndex(e => new { e.OrganizationId, e.State, e.OperationTypeKey }).HasDatabaseName("operations_org_state");
            entity.HasIndex(e => new { e.OrganizationId, e.UpdatedAt, e.OperationId }).HasDatabaseName("operations_org_updated").IsDescending(false, true, false);
        });

        modelBuilder.Entity<OperationsIdempotencyKeyEntity>(entity =>
        {
            entity.HasIndex(e => e.CreatedAt).HasDatabaseName("operations_idempotency_keys_created_at");
        });

        modelBuilder.Entity<OperationsOutboxEntity>(entity =>
        {
            entity.Property(e => e.Attempts).HasDefaultValueSql("0");
            entity.ToTable("operations_outbox", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_operations_outbox_1", "source_type IN ('work_item', 'operation')");
                tableBuilder.HasCheckConstraint("ck_operations_outbox_2", "status IN ( 'pending', 'dispatching', 'dispatched', 'failed')");
                tableBuilder.HasCheckConstraint("ck_operations_outbox_3", "attempts >= 0");
            });
            entity.HasAlternateKey(e => new { e.OrganizationId, e.RequestKey });
            entity.HasIndex(e => new { e.Status, e.NextAttemptAt, e.CreatedAt }).HasDatabaseName("operations_outbox_due");
            entity.HasIndex(e => new { e.OrganizationId, e.OperationId, e.CreatedAt, e.OutboxId }).HasDatabaseName("operations_outbox_operation");
            entity.HasIndex(e => new { e.OrganizationId, e.RunId }).HasDatabaseName("operations_outbox_run");
            entity.HasIndex(e => new { e.OrganizationId, e.SourceType, e.SourceId, e.CreatedAt, e.OutboxId }).HasDatabaseName("operations_outbox_source");
        });

        modelBuilder.Entity<OperationsReportOutboxEntity>(entity =>
        {
            entity.Property(e => e.Attempts).HasDefaultValueSql("0");
            entity.ToTable("operations_report_outbox", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_operations_report_outbox_1", "rule_version > 0");
                tableBuilder.HasCheckConstraint("ck_operations_report_outbox_2", "action_index >= 0");
                tableBuilder.HasCheckConstraint("ck_operations_report_outbox_3", "definition_version > 0");
                tableBuilder.HasCheckConstraint("ck_operations_report_outbox_4", "template_version > 0");
                tableBuilder.HasCheckConstraint("ck_operations_report_outbox_5", "format IN ('xlsx', 'docx', 'pdf')");
                tableBuilder.HasCheckConstraint("ck_operations_report_outbox_6", "status IN ('pending', 'dispatching', 'dispatched', 'failed')");
                tableBuilder.HasCheckConstraint("ck_operations_report_outbox_7", "attempts >= 0");
                tableBuilder.HasCheckConstraint("ck_operations_report_outbox_8", "(status IN ('pending', 'dispatching') AND parameters_json IS NOT NULL) OR (status IN ('dispatched', 'failed') AND parameters_json IS NULL)");
            });
            entity.HasAlternateKey(e => new { e.OrganizationId, e.RequestKey });
            entity.HasIndex(e => new { e.Status, e.NextAttemptAt, e.CreatedAt }).HasDatabaseName("operations_report_outbox_due");
            entity.HasIndex(e => new { e.OrganizationId, e.RuleRunId, e.ActionIndex }).HasDatabaseName("operations_report_outbox_rule_run");
        });

        modelBuilder.Entity<OperationsSavedViewEntity>(entity =>
        {
            entity.ToTable("operations_saved_views", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_operations_saved_views_1", "view_type IN ('today', 'overdue', 'work_items', 'queues', 'operations', 'commitments', 'resources', 'reservations', 'events')");
                tableBuilder.HasCheckConstraint("ck_operations_saved_views_2", "shared IN (0, 1)");
                tableBuilder.HasCheckConstraint("ck_operations_saved_views_3", "version > 0");
            });
            entity.HasIndex(e => new { e.OrganizationId, e.OwnerUserId, e.UpdatedAt }).HasDatabaseName("operations_saved_views_org_owner").IsDescending(false, false, true);
            entity.HasIndex(e => new { e.OrganizationId, e.ViewType, e.Shared, e.UpdatedAt }).HasDatabaseName("operations_saved_views_org_type").IsDescending(false, false, false, true);
        });

        modelBuilder.Entity<OrganizationTimeZoneEntity>(entity =>
        {
        });

        modelBuilder.Entity<PartyEntity>(entity =>
        {
            entity.ToTable("parties", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_parties_1", "kind IN ('person', 'organization')");
            });
            entity.HasIndex(e => new { e.OrganizationId, e.DisplayName, e.PartyId }).HasDatabaseName("parties_org_name");
        });

        modelBuilder.Entity<QueueMemberEntity>(entity =>
        {
        });

        modelBuilder.Entity<QueueEntity>(entity =>
        {
            entity.ToTable("queues", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_queues_1", "status IN ('active', 'disabled')");
            });
            entity.HasIndex(e => new { e.OrganizationId, e.Status, e.Name, e.QueueId }).HasDatabaseName("queues_org_status");
        });

        modelBuilder.Entity<RecordIndexEntity>(entity =>
        {
            entity.HasIndex(e => new { e.OrganizationId, e.FieldName, e.ValueText, e.RecordId }).HasDatabaseName("record_index_org_field");
        });

        modelBuilder.Entity<RecordRelationEntity>(entity =>
        {
            entity.HasIndex(e => new { e.OrganizationId, e.TargetType, e.TargetId }).HasDatabaseName("record_relations_org_target");
        });

        modelBuilder.Entity<RecordTypeVersionEntity>(entity =>
        {
            entity.ToTable("record_type_versions", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_record_type_versions_1", "version > 0");
                tableBuilder.HasCheckConstraint("ck_record_type_versions_2", "state IN ('draft', 'published', 'disabled')");
            });
            entity.HasIndex(e => new { e.OrganizationId, e.State, e.TypeKey, e.Version }).HasDatabaseName("record_type_versions_org_state");
        });

        modelBuilder.Entity<RecordEntity>(entity =>
        {
            entity.HasIndex(e => new { e.OrganizationId, e.OperationId, e.UpdatedAt, e.RecordId }).HasDatabaseName("records_org_operation").IsDescending(false, false, true, false);
            entity.HasIndex(e => new { e.OrganizationId, e.RecordTypeKey, e.RecordTypeVersion }).HasDatabaseName("records_org_type");
        });

        modelBuilder.Entity<ReservationSetEntity>(entity =>
        {
            entity.ToTable("reservation_sets", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_reservation_sets_1", "status IN ('held', 'confirmed', 'cancelled', 'fulfilled', 'no_show', 'expired')");
                tableBuilder.HasCheckConstraint("ck_reservation_sets_2", "version > 0");
            });
            entity.HasIndex(e => new { e.OrganizationId, e.CommitmentId }).HasDatabaseName("reservation_sets_org_commitment");
            entity.HasIndex(e => new { e.OrganizationId, e.Status, e.HoldExpiresAt }).HasDatabaseName("reservation_sets_org_hold_expiry");
            entity.HasIndex(e => new { e.OrganizationId, e.OperationId }).HasDatabaseName("reservation_sets_org_operation");
            entity.HasIndex(e => new { e.OrganizationId, e.Status, e.UpdatedAt }).HasDatabaseName("reservation_sets_org_status").IsDescending(false, false, true);
            entity.HasIndex(e => new { e.OrganizationId, e.UpdatedAt, e.ReservationSetId }).HasDatabaseName("reservation_sets_org_updated").IsDescending(false, true, false);
            entity.HasIndex(e => new { e.OrganizationId, e.WorkItemId }).HasDatabaseName("reservation_sets_org_work_item");
        });

        modelBuilder.Entity<ReservationEntity>(entity =>
        {
            entity.ToTable("reservations", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_reservations_1", "quantity > 0");
                tableBuilder.HasCheckConstraint("ck_reservations_2", "status IN ('held', 'confirmed', 'cancelled', 'fulfilled', 'no_show', 'expired')");
                tableBuilder.HasCheckConstraint("ck_reservations_3", "version > 0");
                tableBuilder.HasCheckConstraint("ck_reservations_4", "setup_buffer_seconds BETWEEN 0 AND 86400");
                tableBuilder.HasCheckConstraint("ck_reservations_5", "teardown_buffer_seconds BETWEEN 0 AND 86400");
                tableBuilder.HasCheckConstraint("ck_reservations_6", "min_gap_seconds BETWEEN 0 AND 604800");
            });
            entity.HasAlternateKey(e => new { e.OrganizationId, e.ReservationSetId, e.ResourceId });
            entity.HasIndex(e => new { e.OrganizationId, e.ResourceId, e.ReservationId }).HasDatabaseName("reservations_org_resource");
            entity.HasIndex(e => new { e.OrganizationId, e.ResourceId, e.Status, e.BlockedStartAt, e.BlockedEndAt }).HasDatabaseName("reservations_org_resource_blocked");
            entity.HasIndex(e => new { e.OrganizationId, e.ResourceId, e.Status, e.StartAt, e.EndAt }).HasDatabaseName("reservations_org_resource_status_interval");
            entity.HasIndex(e => new { e.OrganizationId, e.ReservationSetId, e.ReservationId }).HasDatabaseName("reservations_org_set");
        });

        modelBuilder.Entity<ResourceTypeEntity>(entity =>
        {
            entity.ToTable("resource_types", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_resource_types_1", "capacity_shape IN ('calendar_time', 'quantity', 'external_slot')");
                tableBuilder.HasCheckConstraint("ck_resource_types_2", "max_capacity BETWEEN 1 AND 1000000");
                tableBuilder.HasCheckConstraint("ck_resource_types_3", "default_capacity BETWEEN 1 AND max_capacity");
                tableBuilder.HasCheckConstraint("ck_resource_types_4", "allow_same_operation_overlap IN (0, 1)");
                tableBuilder.HasCheckConstraint("ck_resource_types_5", "default_setup_buffer_seconds BETWEEN 0 AND 86400");
                tableBuilder.HasCheckConstraint("ck_resource_types_6", "default_teardown_buffer_seconds BETWEEN 0 AND 86400");
                tableBuilder.HasCheckConstraint("ck_resource_types_7", "default_min_gap_seconds BETWEEN 0 AND 604800");
                tableBuilder.HasCheckConstraint("ck_resource_types_8", "version > 0");
            });
            entity.HasAlternateKey(e => new { e.OrganizationId, e.TypeKey });
        });

        modelBuilder.Entity<ResourceEntity>(entity =>
        {
            entity.ToTable("resources", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_resources_1", "status IN ('active', 'disabled')");
                tableBuilder.HasCheckConstraint("ck_resources_2", "capacity BETWEEN 0 AND 1000000");
                tableBuilder.HasCheckConstraint("ck_resources_3", "setup_buffer_seconds BETWEEN 0 AND 86400");
                tableBuilder.HasCheckConstraint("ck_resources_4", "teardown_buffer_seconds BETWEEN 0 AND 86400");
                tableBuilder.HasCheckConstraint("ck_resources_5", "min_gap_seconds BETWEEN 0 AND 604800");
                tableBuilder.HasCheckConstraint("ck_resources_6", "allow_same_operation_overlap IN (0, 1)");
                tableBuilder.HasCheckConstraint("ck_resources_7", "version > 0");
            });
            entity.HasIndex(e => new { e.OrganizationId, e.CalendarId }).HasDatabaseName("resources_org_calendar");
            entity.HasIndex(e => new { e.OrganizationId, e.Status, e.ResourceId }).HasDatabaseName("resources_org_status");
            entity.HasIndex(e => new { e.OrganizationId, e.ResourceTypeId, e.ResourceId }).HasDatabaseName("resources_org_type");
        });

        modelBuilder.Entity<RuleEventCursorEntity>(entity =>
        {
            entity.Property(e => e.LastSequence).HasDefaultValueSql("0");
        });

        modelBuilder.Entity<RuleRunActionEntity>(entity =>
        {
            entity.Property(e => e.ResultJson).HasDefaultValueSql("'{}'");
            entity.ToTable("rule_run_actions", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_rule_run_actions_1", "action_index >= 0");
                tableBuilder.HasCheckConstraint("ck_rule_run_actions_2", "status IN ('succeeded', 'denied', 'failed')");
            });
            entity.HasAlternateKey(e => new { e.RuleRunId, e.ActionIndex });
            entity.HasIndex(e => new { e.OrganizationId, e.RuleRunId, e.ActionIndex }).HasDatabaseName("rule_run_actions_run");
        });

        modelBuilder.Entity<RuleRunEntity>(entity =>
        {
            entity.Property(e => e.ActionResultsJson).HasDefaultValueSql("'[]'");
            entity.Property(e => e.AttemptCount).HasDefaultValueSql("0");
            entity.ToTable("rule_runs", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_rule_runs_1", "rule_version > 0");
                tableBuilder.HasCheckConstraint("ck_rule_runs_2", "status IN ('pending', 'running', 'succeeded', 'not_matched', 'failed')");
            });
            entity.HasAlternateKey(e => new { e.OrganizationId, e.RuleId, e.RuleVersion, e.TriggerOrEventKey });
            entity.HasIndex(e => new { e.OrganizationId, e.CreatedAt, e.RuleRunId }).HasDatabaseName("rule_runs_org_created").IsDescending(false, true, false);
            entity.HasIndex(e => new { e.Status, e.LeaseExpiresAt }).HasDatabaseName("rule_runs_status_lease");
        });

        modelBuilder.Entity<RuleVersionEntity>(entity =>
        {
            entity.ToTable("rule_versions", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_rule_versions_1", "version > 0");
            });
        });

        modelBuilder.Entity<RuleEntity>(entity =>
        {
            entity.ToTable("rules", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_rules_1", "status IN ('enabled', 'disabled')");
                tableBuilder.HasCheckConstraint("ck_rules_2", "current_version > 0");
            });
            entity.HasIndex(e => new { e.OrganizationId, e.UpdatedAt, e.RuleId }).HasDatabaseName("rules_org_updated").IsDescending(false, true, false);
        });

        modelBuilder.Entity<TeamMemberEntity>(entity =>
        {
        });

        modelBuilder.Entity<TeamEntity>(entity =>
        {
            entity.ToTable("teams", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_teams_1", "status IN ('active', 'disabled')");
            });
            entity.HasIndex(e => new { e.OrganizationId, e.Status, e.Name, e.TeamId }).HasDatabaseName("teams_org_status");
        });

        modelBuilder.Entity<TriggerFireEntity>(entity =>
        {
            entity.ToTable("trigger_fires", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_trigger_fires_1", "status IN ('claimed', 'succeeded', 'not_matched', 'failed', 'skipped')");
            });
            entity.HasAlternateKey(e => new { e.TriggerId, e.ScheduledFor });
            entity.HasIndex(e => new { e.OrganizationId, e.TriggerId, e.ScheduledFor }).HasDatabaseName("trigger_fires_org");
        });

        modelBuilder.Entity<TriggerEntity>(entity =>
        {
            entity.Property(e => e.AttemptCount).HasDefaultValueSql("0");
            entity.Property(e => e.CatchUpLimit).HasDefaultValueSql("5");
            entity.Property(e => e.CatchUpPolicy).HasDefaultValueSql("'latest'");
            entity.Property(e => e.CatchUpRemaining).HasDefaultValueSql("0");
            entity.Property(e => e.Enabled).HasDefaultValueSql("0");
            entity.Property(e => e.LastSkippedCount).HasDefaultValueSql("0");
            entity.Property(e => e.RetryBaseSeconds).HasDefaultValueSql("5");
            entity.Property(e => e.RetryMaxAttempts).HasDefaultValueSql("3");
            entity.Property(e => e.Status).HasDefaultValueSql("'scheduled'");
            entity.ToTable("triggers", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_triggers_1", "rule_version > 0");
                tableBuilder.HasCheckConstraint("ck_triggers_2", "kind IN ('event', 'time')");
                tableBuilder.HasCheckConstraint("ck_triggers_3", "enabled IN (0, 1)");
                tableBuilder.HasCheckConstraint("ck_triggers_4", "status IN ( 'scheduled', 'due', 'running', 'succeeded', 'failed', 'disabled', 'cancelled')");
                tableBuilder.HasCheckConstraint("ck_triggers_5", "catch_up_policy IN ('latest', 'skip', 'all')");
                tableBuilder.HasCheckConstraint("ck_triggers_6", "catch_up_limit BETWEEN 1 AND 100");
                tableBuilder.HasCheckConstraint("ck_triggers_7", "retry_max_attempts BETWEEN 1 AND 10");
                tableBuilder.HasCheckConstraint("ck_triggers_8", "retry_base_seconds BETWEEN 1 AND 300");
            });
            entity.HasAlternateKey(e => new { e.OrganizationId, e.RuleId, e.RuleVersion });
            entity.HasIndex(e => new { e.Kind, e.Enabled, e.NextDueAt, e.OrganizationId }).HasDatabaseName("triggers_due");
            entity.HasIndex(e => new { e.Kind, e.Status, e.LeaseExpiresAt }).HasDatabaseName("triggers_lease");
            entity.HasIndex(e => new { e.OrganizationId, e.Enabled, e.TriggerId }).HasDatabaseName("triggers_org_enabled");
            entity.HasIndex(e => new { e.OrganizationId, e.RuleId, e.RuleVersion }).HasDatabaseName("triggers_org_rule");
        });

        modelBuilder.Entity<WorkItemDecisionEntity>(entity =>
        {
            entity.ToTable("work_item_decisions", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_work_item_decisions_1", "status IN ('open', 'recorded')");
                tableBuilder.HasCheckConstraint("ck_work_item_decisions_2", "outcome IS NULL OR outcome IN ('approved', 'rejected', 'change_requested')");
                tableBuilder.HasCheckConstraint("ck_work_item_decisions_3", "(status = 'open' AND outcome IS NULL) OR (status = 'recorded' AND outcome IS NOT NULL)");
            });
            entity.HasIndex(e => new { e.OrganizationId, e.WorkItemId }).HasDatabaseName("work_item_decisions_one_open").IsUnique().HasFilter("status = 'open'");
            entity.HasIndex(e => new { e.OrganizationId, e.WorkItemId, e.CreatedAt, e.DecisionId }).HasDatabaseName("work_item_decisions_org_item");
            entity.HasIndex(e => new { e.OrganizationId, e.Status, e.DueAt }).HasDatabaseName("work_item_decisions_org_status_due");
        });

        modelBuilder.Entity<WorkItemDependencyEntity>(entity =>
        {
            entity.ToTable("work_item_dependencies", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_work_item_dependencies_1", "work_item_id <> depends_on_work_item_id");
            });
            entity.HasIndex(e => new { e.OrganizationId, e.DependsOnWorkItemId }).HasDatabaseName("work_item_dependencies_org_target");
        });

        modelBuilder.Entity<WorkItemEventEntity>(entity =>
        {
            entity.HasAlternateKey(e => e.EventId);
            entity.HasIndex(e => new { e.OrganizationId, e.WorkItemId, e.Sequence }).HasDatabaseName("work_item_events_org_item");
        });

        modelBuilder.Entity<WorkItemEntity>(entity =>
        {
            entity.ToTable("work_items", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_work_items_1", "status IN ( 'open', 'assigned', 'in_progress', 'blocked', 'waiting_for_decision', 'done', 'cancelled')");
                tableBuilder.HasCheckConstraint("ck_work_items_2", "assignee_type IS NULL OR assignee_type IN ('person', 'team', 'queue')");
                tableBuilder.HasCheckConstraint("ck_work_items_3", "version > 0");
                tableBuilder.HasCheckConstraint("ck_work_items_4", "(assignee_type IS NULL AND assignee_id IS NULL) OR (assignee_type IS NOT NULL AND assignee_id IS NOT NULL)");
            });
            entity.HasIndex(e => new { e.OrganizationId, e.AssigneeType, e.AssigneeId, e.Status }).HasDatabaseName("work_items_org_assignee");
            entity.HasIndex(e => new { e.OrganizationId, e.DueAt, e.Status }).HasDatabaseName("work_items_org_due");
            entity.HasIndex(e => new { e.OrganizationId, e.OperationId, e.Status }).HasDatabaseName("work_items_org_operation");
            entity.HasIndex(e => new { e.OrganizationId, e.QueueId, e.Status, e.UpdatedAt }).HasDatabaseName("work_items_org_queue").IsDescending(false, false, false, true);
            entity.HasIndex(e => new { e.OrganizationId, e.Status, e.DueAt }).HasDatabaseName("work_items_org_status");
            entity.HasIndex(e => new { e.OrganizationId, e.UpdatedAt, e.WorkItemId }).HasDatabaseName("work_items_org_updated").IsDescending(false, true, false);
        });
    }

    internal static readonly string[] SqliteSchemaExtensions =
    [
        "CREATE INDEX calendars_org_name\n    ON calendars (organization_id, name COLLATE NOCASE, calendar_id)",
        "CREATE UNIQUE INDEX operation_links_unique_target\n    ON operation_links (\n        organization_id, source_type, source_id,\n        target_type, target_id, relation,\n        COALESCE(target_version, 0))",
        "CREATE INDEX resource_types_org_name\n    ON resource_types (organization_id, name COLLATE NOCASE, resource_type_id)",
        "CREATE INDEX resources_org_name\n    ON resources (organization_id, name COLLATE NOCASE, resource_id)",
        "CREATE TRIGGER business_events_append_only\nBEFORE DELETE ON business_events\nWHEN NOT EXISTS (\n    SELECT 1 FROM business_event_maintenance WHERE singleton = 1)\nBEGIN\n    SELECT RAISE(ABORT, 'business event log is append-only');\nEND",
        "CREATE TRIGGER business_events_immutable\nBEFORE UPDATE ON business_events\nBEGIN\n    SELECT RAISE(ABORT, 'business event is immutable');\nEND",
        "CREATE TRIGGER operation_type_versions_published_immutable\nBEFORE UPDATE OF label, description, schema_json ON operation_type_versions\nWHEN OLD.published_at IS NOT NULL\nBEGIN\n    SELECT RAISE(ABORT, 'published operation type version is immutable');\nEND",
        "CREATE TRIGGER record_type_versions_published_immutable\nBEFORE UPDATE OF label, description, schema_json ON record_type_versions\nWHEN OLD.published_at IS NOT NULL\nBEGIN\n    SELECT RAISE(ABORT, 'published record type version is immutable');\nEND",
        "CREATE TRIGGER rule_versions_append_only\nBEFORE DELETE ON rule_versions\nWHEN NOT EXISTS (\n    SELECT 1 FROM business_event_maintenance WHERE singleton = 1)\nBEGIN\n    SELECT RAISE(ABORT, 'rule version is immutable');\nEND",
        "CREATE TRIGGER rule_versions_immutable\nBEFORE UPDATE ON rule_versions\nBEGIN\n    SELECT RAISE(ABORT, 'rule version is immutable');\nEND",
        "CREATE TRIGGER work_item_decisions_recorded_immutable\nBEFORE UPDATE ON work_item_decisions\nWHEN OLD.status = 'recorded'\nBEGIN\n    SELECT RAISE(ABORT, 'recorded decision is immutable');\nEND",
    ];
}
