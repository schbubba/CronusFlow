using Microsoft.EntityFrameworkCore;
using CronusFlow.Data;

namespace CronusFlow.Operations.Data;

public sealed partial class OperationsDbContext
{
    private void ConfigureRulesTeamsTriggersWorkItemsAndFilters(ModelBuilder modelBuilder)
    {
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

        CronusFlowQueryFilters.ApplyOrganizationScope<AutomationIdentityDesignationEntity>(modelBuilder, this, entity => entity.OrganizationId);
        CronusFlowQueryFilters.ApplyOrganizationScope<BusinessEventDuplicateEntity>(modelBuilder, this, entity => entity.OrganizationId);
        CronusFlowQueryFilters.ApplyOrganizationScope<BusinessEventEntity>(modelBuilder, this, entity => entity.OrganizationId);
        CronusFlowQueryFilters.ApplyOrganizationScope<CalendarEntity>(modelBuilder, this, entity => entity.OrganizationId);
        CronusFlowQueryFilters.ApplyOrganizationScope<CommitmentBreachEntity>(modelBuilder, this, entity => entity.OrganizationId);
        CronusFlowQueryFilters.ApplyOrganizationScope<CommitmentRiskPolicyEntity>(modelBuilder, this, entity => entity.OrganizationId);
        CronusFlowQueryFilters.ApplyOrganizationScope<CommitmentEntity>(modelBuilder, this, entity => entity.OrganizationId);
        CronusFlowQueryFilters.ApplyOrganizationScope<IntegrationActionExceptionEntity>(modelBuilder, this, entity => entity.OrganizationId);
        CronusFlowQueryFilters.ApplyOrganizationScope<IntegrationActionOutboxEntity>(modelBuilder, this, entity => entity.OrganizationId);
        CronusFlowQueryFilters.ApplyOrganizationScope<IntegrationConnectionGrantEntity>(modelBuilder, this, entity => entity.OrganizationId);
        CronusFlowQueryFilters.ApplyOrganizationScope<IntegrationConnectionEntity>(modelBuilder, this, entity => entity.OrganizationId);
        CronusFlowQueryFilters.ApplyOrganizationScope<IntegrationInboundEndpointEntity>(modelBuilder, this, entity => entity.OrganizationId);
        CronusFlowQueryFilters.ApplyOrganizationScope<IntegrationInboundReceiptEntity>(modelBuilder, this, entity => entity.OrganizationId);
        CronusFlowQueryFilters.ApplyOrganizationScope<OperationLinkEntity>(modelBuilder, this, entity => entity.OrganizationId);
        CronusFlowQueryFilters.ApplyOrganizationScope<OperationRunInboxEntity>(modelBuilder, this, entity => entity.OrganizationId, entity => entity.ProjectId);
        CronusFlowQueryFilters.ApplyOrganizationScope<OperationRunStateEntity>(modelBuilder, this, entity => entity.OrganizationId, entity => entity.ProjectId);
        CronusFlowQueryFilters.ApplyOrganizationScope<OperationTimelineEntity>(modelBuilder, this, entity => entity.OrganizationId);
        CronusFlowQueryFilters.ApplyOrganizationScope<OperationTypeVersionEntity>(modelBuilder, this, entity => entity.OrganizationId);
        CronusFlowQueryFilters.ApplyOrganizationScope<OperationEntity>(modelBuilder, this, entity => entity.OrganizationId);
        CronusFlowQueryFilters.ApplyOrganizationScope<OperationsIdempotencyKeyEntity>(modelBuilder, this, entity => entity.OrganizationId);
        CronusFlowQueryFilters.ApplyOrganizationScope<OperationsOutboxEntity>(modelBuilder, this, entity => entity.OrganizationId, entity => entity.ProjectId);
        CronusFlowQueryFilters.ApplyOrganizationScope<OperationsReportOutboxEntity>(modelBuilder, this, entity => entity.OrganizationId, entity => entity.ProjectId);
        CronusFlowQueryFilters.ApplyOrganizationScope<OperationsSavedViewEntity>(modelBuilder, this, entity => entity.OrganizationId);
        CronusFlowQueryFilters.ApplyOrganizationScope<OrganizationTimeZoneEntity>(modelBuilder, this, entity => entity.OrganizationId);
        CronusFlowQueryFilters.ApplyOrganizationScope<PartyEntity>(modelBuilder, this, entity => entity.OrganizationId);
        CronusFlowQueryFilters.ApplyOrganizationScope<QueueMemberEntity>(modelBuilder, this, entity => entity.OrganizationId);
        CronusFlowQueryFilters.ApplyOrganizationScope<QueueEntity>(modelBuilder, this, entity => entity.OrganizationId);
        CronusFlowQueryFilters.ApplyOrganizationScope<RecordIndexEntity>(modelBuilder, this, entity => entity.OrganizationId);
        CronusFlowQueryFilters.ApplyOrganizationScope<RecordRelationEntity>(modelBuilder, this, entity => entity.OrganizationId);
        CronusFlowQueryFilters.ApplyOrganizationScope<RecordTypeVersionEntity>(modelBuilder, this, entity => entity.OrganizationId);
        CronusFlowQueryFilters.ApplyOrganizationScope<RecordEntity>(modelBuilder, this, entity => entity.OrganizationId);
        CronusFlowQueryFilters.ApplyOrganizationScope<ReservationSetEntity>(modelBuilder, this, entity => entity.OrganizationId);
        CronusFlowQueryFilters.ApplyOrganizationScope<ReservationEntity>(modelBuilder, this, entity => entity.OrganizationId);
        CronusFlowQueryFilters.ApplyOrganizationScope<ResourceTypeEntity>(modelBuilder, this, entity => entity.OrganizationId);
        CronusFlowQueryFilters.ApplyOrganizationScope<ResourceEntity>(modelBuilder, this, entity => entity.OrganizationId);
        CronusFlowQueryFilters.ApplyOrganizationScope<RuleEventCursorEntity>(modelBuilder, this, entity => entity.OrganizationId);
        CronusFlowQueryFilters.ApplyOrganizationScope<RuleRunActionEntity>(modelBuilder, this, entity => entity.OrganizationId);
        CronusFlowQueryFilters.ApplyOrganizationScope<RuleRunEntity>(modelBuilder, this, entity => entity.OrganizationId);
        CronusFlowQueryFilters.ApplyOrganizationScope<RuleVersionEntity>(modelBuilder, this, entity => entity.OrganizationId);
        CronusFlowQueryFilters.ApplyOrganizationScope<RuleEntity>(modelBuilder, this, entity => entity.OrganizationId);
        CronusFlowQueryFilters.ApplyOrganizationScope<TeamMemberEntity>(modelBuilder, this, entity => entity.OrganizationId);
        CronusFlowQueryFilters.ApplyOrganizationScope<TeamEntity>(modelBuilder, this, entity => entity.OrganizationId);
        CronusFlowQueryFilters.ApplyOrganizationScope<TriggerFireEntity>(modelBuilder, this, entity => entity.OrganizationId);
        CronusFlowQueryFilters.ApplyOrganizationScope<TriggerEntity>(modelBuilder, this, entity => entity.OrganizationId);
        CronusFlowQueryFilters.ApplyOrganizationScope<WorkItemDecisionEntity>(modelBuilder, this, entity => entity.OrganizationId);
        CronusFlowQueryFilters.ApplyOrganizationScope<WorkItemDependencyEntity>(modelBuilder, this, entity => entity.OrganizationId);
        CronusFlowQueryFilters.ApplyOrganizationScope<WorkItemEventEntity>(modelBuilder, this, entity => entity.OrganizationId);
        CronusFlowQueryFilters.ApplyOrganizationScope<WorkItemEntity>(modelBuilder, this, entity => entity.OrganizationId);
    }
}
