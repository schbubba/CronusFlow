using Microsoft.EntityFrameworkCore;

namespace CronusFlow.Workforce.Data;

public sealed partial class WorkforceDbContext
{
    partial void ConfigureSchema(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);

        modelBuilder.Entity<AgentAssignmentEntity>(entity =>
        {
            entity.Property(e => e.RowVersion).HasDefaultValueSql("1");
            entity.ToTable("agent_assignments", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_agent_assignments_1", "length(agent_assignment_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_agent_assignments_2", "length(organization_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_agent_assignments_3", "length(agent_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_agent_assignments_4", "target_kind IN ('position', 'unit', 'project', 'workflow')");
                tableBuilder.HasCheckConstraint("ck_agent_assignments_5", "length(target_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_agent_assignments_6", "status IN ('active', 'ended', 'cancelled')");
                tableBuilder.HasCheckConstraint("ck_agent_assignments_7", "length(assigned_by) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_agent_assignments_8", "row_version > 0");
                tableBuilder.HasCheckConstraint("ck_agent_assignments_9", "effective_to IS NULL OR effective_to >= effective_from");
                tableBuilder.HasCheckConstraint("ck_agent_assignments_10", "updated_at >= created_at");
            });
            entity.HasAlternateKey(e => new { e.OrganizationId, e.AgentAssignmentId });
            entity.HasOne<WorkforceAgentEntity>().WithMany().HasForeignKey(e => new { e.OrganizationId, e.AgentId }).HasPrincipalKey(p => new { p.OrganizationId, p.AgentId }).OnDelete(DeleteBehavior.NoAction);
            entity.HasIndex(e => new { e.OrganizationId, e.AgentId, e.Status }).HasDatabaseName("agent_assignments_agent_status");
        });

        modelBuilder.Entity<AgentCapabilityEntity>(entity =>
        {
            entity.ToTable("agent_capabilities", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_agent_capabilities_1", "length(capability_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_agent_capabilities_2", "length(organization_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_agent_capabilities_3", "length(agent_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_agent_capabilities_4", "length(trim(capability_code)) BETWEEN 1 AND 100");
            });
            entity.HasAlternateKey(e => new { e.OrganizationId, e.AgentId, e.CapabilityCode });
            entity.HasOne<WorkforceAgentEntity>().WithMany().HasForeignKey(e => new { e.OrganizationId, e.AgentId }).HasPrincipalKey(p => new { p.OrganizationId, p.AgentId }).OnDelete(DeleteBehavior.NoAction);
            entity.HasIndex(e => new { e.OrganizationId, e.AgentId }).HasDatabaseName("agent_capabilities_agent");
        });

        modelBuilder.Entity<AgentDefinitionEntity>(entity =>
        {
            entity.Property(e => e.RowVersion).HasDefaultValueSql("1");
            entity.ToTable("agent_definitions", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_agent_definitions_1", "length(definition_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_agent_definitions_2", "length(organization_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_agent_definitions_3", "length(trim(definition_key)) BETWEEN 1 AND 100");
                tableBuilder.HasCheckConstraint("ck_agent_definitions_4", "length(trim(name)) BETWEEN 1 AND 200");
                tableBuilder.HasCheckConstraint("ck_agent_definitions_5", "length(trim(purpose)) BETWEEN 1 AND 1000");
                tableBuilder.HasCheckConstraint("ck_agent_definitions_6", "length(trim(definition_version)) BETWEEN 1 AND 40");
                tableBuilder.HasCheckConstraint("ck_agent_definitions_7", "status IN ('draft', 'published', 'deprecated')");
                tableBuilder.HasCheckConstraint("ck_agent_definitions_8", "row_version > 0");
                tableBuilder.HasCheckConstraint("ck_agent_definitions_9", "updated_at >= created_at");
            });
            entity.HasAlternateKey(e => new { e.OrganizationId, e.DefinitionId });
            entity.HasAlternateKey(e => new { e.OrganizationId, e.Key, e.DefinitionVersion });
            entity.HasIndex(e => new { e.OrganizationId, e.Key }).HasDatabaseName("agent_definitions_key");
        });

        modelBuilder.Entity<AgentLifecycleEventEntity>(entity =>
        {
            entity.ToTable("agent_lifecycle_events", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_agent_lifecycle_events_1", "length(event_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_agent_lifecycle_events_2", "length(organization_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_agent_lifecycle_events_3", "length(agent_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_agent_lifecycle_events_4", "event_type IN ('provisioned', 'activated', 'suspended', 'resumed', 'retired', 'replaced', 'configuration_changed', 'capability_changed')");
                tableBuilder.HasCheckConstraint("ck_agent_lifecycle_events_5", "reason IS NULL OR length(reason) BETWEEN 1 AND 500");
                tableBuilder.HasCheckConstraint("ck_agent_lifecycle_events_6", "length(actor_principal_id) BETWEEN 1 AND 128");
            });
            entity.HasOne<WorkforceAgentEntity>().WithMany().HasForeignKey(e => new { e.OrganizationId, e.AgentId }).HasPrincipalKey(p => new { p.OrganizationId, p.AgentId }).OnDelete(DeleteBehavior.NoAction);
            entity.HasIndex(e => new { e.OrganizationId, e.AgentId, e.OccurredAt }).HasDatabaseName("agent_lifecycle_events_agent");
        });

        modelBuilder.Entity<AgentServiceBindingEntity>(entity =>
        {
            entity.ToTable("agent_service_bindings", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_agent_service_bindings_1", "length(binding_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_agent_service_bindings_2", "length(organization_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_agent_service_bindings_3", "length(agent_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_agent_service_bindings_4", "length(service_identity_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_agent_service_bindings_5", "binding_role IN ('execution', 'reporting', 'other')");
                tableBuilder.HasCheckConstraint("ck_agent_service_bindings_6", "length(bound_by) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_agent_service_bindings_7", "unbound_at IS NULL OR unbound_at >= bound_at");
            });
            entity.HasOne<WorkforceAgentEntity>().WithMany().HasForeignKey(e => new { e.OrganizationId, e.AgentId }).HasPrincipalKey(p => new { p.OrganizationId, p.AgentId }).OnDelete(DeleteBehavior.NoAction);
            entity.HasIndex(e => new { e.OrganizationId, e.AgentId, e.BindingRole }).HasDatabaseName("agent_service_bindings_active_role").IsUnique().HasFilter("unbound_at IS NULL");
            entity.HasIndex(e => e.ServiceIdentityId).HasDatabaseName("agent_service_bindings_active_service").IsUnique().HasFilter("unbound_at IS NULL");
            entity.HasIndex(e => new { e.OrganizationId, e.AgentId }).HasDatabaseName("agent_service_bindings_agent");
        });

        modelBuilder.Entity<HumanMemberEntity>(entity =>
        {
            entity.Property(e => e.RowVersion).HasDefaultValueSql("1");
            entity.ToTable("human_members", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_human_members_1", "length(member_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_human_members_2", "length(organization_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_human_members_3", "user_id IS NULL OR length(user_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_human_members_4", "length(trim(given_name)) BETWEEN 1 AND 200");
                tableBuilder.HasCheckConstraint("ck_human_members_5", "family_name IS NULL OR length(family_name) BETWEEN 1 AND 200");
                tableBuilder.HasCheckConstraint("ck_human_members_6", "length(trim(display_name)) BETWEEN 1 AND 200");
                tableBuilder.HasCheckConstraint("ck_human_members_7", "status IN ('pending', 'active', 'on_leave', 'ended')");
                tableBuilder.HasCheckConstraint("ck_human_members_8", "primary_engagement_type IS NULL OR primary_engagement_type IN ('employee', 'contractor', 'intern', 'volunteer', 'consultant', 'other')");
                tableBuilder.HasCheckConstraint("ck_human_members_9", "row_version > 0");
                tableBuilder.HasCheckConstraint("ck_human_members_10", "employment_end_date IS NULL OR employment_start_date IS NULL OR employment_end_date >= employment_start_date");
                tableBuilder.HasCheckConstraint("ck_human_members_11", "updated_at >= created_at");
            });
            entity.HasAlternateKey(e => new { e.OrganizationId, e.MemberId });
            entity.HasIndex(e => new { e.OrganizationId, e.UserId }).HasDatabaseName("human_members_active_user").IsUnique().HasFilter("user_id IS NOT NULL AND status <> 'ended'");
            entity.HasIndex(e => new { e.OrganizationId, e.Status }).HasDatabaseName("human_members_org_status");
        });

        modelBuilder.Entity<JobDefinitionDutyEntity>(entity =>
        {
            entity.ToTable("job_definition_duties", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_job_definition_duties_1", "length(duty_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_job_definition_duties_2", "length(organization_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_job_definition_duties_3", "length(job_version_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_job_definition_duties_4", "length(trim(description)) BETWEEN 1 AND 1000");
                tableBuilder.HasCheckConstraint("ck_job_definition_duties_5", "sort_order >= 0");
            });
            entity.HasAlternateKey(e => new { e.JobVersionId, e.SortOrder });
            entity.HasOne<JobDefinitionVersionEntity>().WithMany().HasForeignKey(e => new { e.OrganizationId, e.JobVersionId }).HasPrincipalKey(p => new { p.OrganizationId, p.JobVersionId }).OnDelete(DeleteBehavior.NoAction);
        });

        modelBuilder.Entity<JobDefinitionVersionEntity>(entity =>
        {
            entity.Property(e => e.RowVersion).HasDefaultValueSql("1");
            entity.ToTable("job_definition_versions", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_job_definition_versions_1", "length(job_version_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_job_definition_versions_2", "length(organization_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_job_definition_versions_3", "length(job_definition_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_job_definition_versions_4", "version_no > 0");
                tableBuilder.HasCheckConstraint("ck_job_definition_versions_5", "length(trim(title)) BETWEEN 1 AND 200");
                tableBuilder.HasCheckConstraint("ck_job_definition_versions_6", "level IS NULL OR length(level) BETWEEN 1 AND 200");
                tableBuilder.HasCheckConstraint("ck_job_definition_versions_7", "summary IS NULL OR length(summary) BETWEEN 1 AND 1000");
                tableBuilder.HasCheckConstraint("ck_job_definition_versions_8", "qualifications IS NULL OR length(qualifications) BETWEEN 1 AND 1000");
                tableBuilder.HasCheckConstraint("ck_job_definition_versions_9", "status IN ('draft', 'active', 'retired')");
                tableBuilder.HasCheckConstraint("ck_job_definition_versions_10", "row_version > 0");
                tableBuilder.HasCheckConstraint("ck_job_definition_versions_11", "source_template_version_id IS NULL OR length(source_template_version_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_job_definition_versions_12", "source_template_element_key IS NULL OR length(source_template_element_key) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_job_definition_versions_13", "effective_to IS NULL OR effective_to >= effective_from");
                tableBuilder.HasCheckConstraint("ck_job_definition_versions_14", "updated_at >= created_at");
            });
            entity.HasAlternateKey(e => new { e.OrganizationId, e.JobVersionId });
            entity.HasAlternateKey(e => new { e.JobDefinitionId, e.VersionNo });
            entity.HasOne<JobDefinitionEntity>().WithMany().HasForeignKey(e => new { e.OrganizationId, e.JobDefinitionId }).HasPrincipalKey(p => new { p.OrganizationId, p.JobDefinitionId }).OnDelete(DeleteBehavior.NoAction);
            entity.HasIndex(e => new { e.OrganizationId, e.JobDefinitionId, e.EffectiveFrom }).HasDatabaseName("job_definition_versions_definition");
            entity.HasIndex(e => new { e.OrganizationId, e.JobDefinitionId }).HasDatabaseName("job_definition_versions_open_active").IsUnique().HasFilter("status = 'active' AND effective_to IS NULL");
        });

        modelBuilder.Entity<JobDefinitionEntity>(entity =>
        {
            entity.Property(e => e.RowVersion).HasDefaultValueSql("1");
            entity.ToTable("job_definitions", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_job_definitions_1", "length(job_definition_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_job_definitions_2", "length(organization_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_job_definitions_3", "length(trim(code)) BETWEEN 1 AND 64");
                tableBuilder.HasCheckConstraint("ck_job_definitions_4", "job_family IS NULL OR length(job_family) BETWEEN 1 AND 200");
                tableBuilder.HasCheckConstraint("ck_job_definitions_5", "status IN ('active', 'archived')");
                tableBuilder.HasCheckConstraint("ck_job_definitions_6", "row_version > 0");
                tableBuilder.HasCheckConstraint("ck_job_definitions_7", "source_template_version_id IS NULL OR length(source_template_version_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_job_definitions_8", "source_template_element_key IS NULL OR length(source_template_element_key) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_job_definitions_9", "updated_at >= created_at");
            });
            entity.HasAlternateKey(e => new { e.OrganizationId, e.JobDefinitionId });
            entity.HasAlternateKey(e => new { e.OrganizationId, e.Code });
        });

        modelBuilder.Entity<MemberContactPointEntity>(entity =>
        {
            entity.Property(e => e.IsPrimary).HasDefaultValueSql("0");
            entity.ToTable("member_contact_points", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_member_contact_points_1", "length(contact_point_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_member_contact_points_2", "length(organization_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_member_contact_points_3", "length(member_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_member_contact_points_4", "kind IN ('work_email', 'work_phone', 'mobile', 'address', 'other')");
                tableBuilder.HasCheckConstraint("ck_member_contact_points_5", "length(trim(value)) BETWEEN 1 AND 320");
                tableBuilder.HasCheckConstraint("ck_member_contact_points_6", "is_primary IN (0, 1)");
                tableBuilder.HasCheckConstraint("ck_member_contact_points_7", "updated_at >= created_at");
            });
            entity.HasOne<HumanMemberEntity>().WithMany().HasForeignKey(e => new { e.OrganizationId, e.MemberId }).HasPrincipalKey(p => new { p.OrganizationId, p.MemberId }).OnDelete(DeleteBehavior.NoAction);
            entity.HasIndex(e => new { e.OrganizationId, e.MemberId }).HasDatabaseName("member_contact_points_member");
            entity.HasIndex(e => new { e.OrganizationId, e.MemberId, e.Kind }).HasDatabaseName("member_contact_points_primary").IsUnique().HasFilter("is_primary = 1");
        });

        modelBuilder.Entity<MemberEngagementEntity>(entity =>
        {
            entity.Property(e => e.RowVersion).HasDefaultValueSql("1");
            entity.ToTable("member_engagements", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_member_engagements_1", "length(engagement_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_member_engagements_2", "length(organization_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_member_engagements_3", "length(member_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_member_engagements_4", "engagement_type IN ('employee', 'contractor', 'intern', 'volunteer', 'consultant', 'other')");
                tableBuilder.HasCheckConstraint("ck_member_engagements_5", "status IN ('future', 'active', 'ended', 'cancelled')");
                tableBuilder.HasCheckConstraint("ck_member_engagements_6", "job_title_text IS NULL OR length(job_title_text) BETWEEN 1 AND 200");
                tableBuilder.HasCheckConstraint("ck_member_engagements_7", "reason_for_ending IS NULL OR length(reason_for_ending) BETWEEN 1 AND 500");
                tableBuilder.HasCheckConstraint("ck_member_engagements_8", "row_version > 0");
                tableBuilder.HasCheckConstraint("ck_member_engagements_9", "end_date IS NULL OR end_date >= start_date");
                tableBuilder.HasCheckConstraint("ck_member_engagements_10", "updated_at >= created_at");
            });
            entity.HasAlternateKey(e => new { e.OrganizationId, e.EngagementId });
            entity.HasOne<HumanMemberEntity>().WithMany().HasForeignKey(e => new { e.OrganizationId, e.MemberId }).HasPrincipalKey(p => new { p.OrganizationId, p.MemberId }).OnDelete(DeleteBehavior.NoAction);
            entity.HasIndex(e => new { e.OrganizationId, e.MemberId, e.StartDate, e.EndDate }).HasDatabaseName("member_engagements_member_dates");
            entity.HasIndex(e => new { e.OrganizationId, e.MemberId, e.Status }).HasDatabaseName("member_engagements_member_status");
        });

        modelBuilder.Entity<MemberReportingLineEntity>(entity =>
        {
            entity.Property(e => e.RowVersion).HasDefaultValueSql("1");
            entity.ToTable("member_reporting_lines", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_member_reporting_lines_1", "length(reporting_line_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_member_reporting_lines_2", "length(organization_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_member_reporting_lines_3", "reports_kind IN ('human', 'agent')");
                tableBuilder.HasCheckConstraint("ck_member_reporting_lines_4", "reports_human_member_id IS NULL OR length(reports_human_member_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_member_reporting_lines_5", "reports_agent_id IS NULL OR length(reports_agent_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_member_reporting_lines_6", "manager_kind IN ('human', 'agent', 'position')");
                tableBuilder.HasCheckConstraint("ck_member_reporting_lines_7", "manager_human_member_id IS NULL OR length(manager_human_member_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_member_reporting_lines_8", "manager_agent_id IS NULL OR length(manager_agent_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_member_reporting_lines_9", "manager_position_id IS NULL OR length(manager_position_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_member_reporting_lines_10", "relationship_type IN ('administrative', 'functional', 'dotted')");
                tableBuilder.HasCheckConstraint("ck_member_reporting_lines_11", "notes IS NULL OR length(notes) BETWEEN 1 AND 500");
                tableBuilder.HasCheckConstraint("ck_member_reporting_lines_12", "row_version > 0");
                tableBuilder.HasCheckConstraint("ck_member_reporting_lines_13", "(reports_kind = 'human' AND reports_human_member_id IS NOT NULL AND reports_agent_id IS NULL) OR (reports_kind = 'agent' AND reports_agent_id IS NOT NULL AND reports_human_member_id IS NULL)");
                tableBuilder.HasCheckConstraint("ck_member_reporting_lines_14", "(manager_kind = 'human' AND manager_human_member_id IS NOT NULL AND manager_agent_id IS NULL AND manager_position_id IS NULL) OR (manager_kind = 'agent' AND manager_agent_id IS NOT NULL AND manager_human_member_id IS NULL AND manager_position_id IS NULL) OR (manager_kind = 'position' AND manager_position_id IS NOT NULL AND manager_human_member_id IS NULL AND manager_agent_id IS NULL)");
                tableBuilder.HasCheckConstraint("ck_member_reporting_lines_15", "NOT (reports_kind = 'human' AND manager_kind = 'human' AND reports_human_member_id = manager_human_member_id)");
                tableBuilder.HasCheckConstraint("ck_member_reporting_lines_16", "NOT (reports_kind = 'agent' AND manager_kind = 'agent' AND reports_agent_id = manager_agent_id)");
                tableBuilder.HasCheckConstraint("ck_member_reporting_lines_17", "effective_to IS NULL OR effective_to > effective_from");
                tableBuilder.HasCheckConstraint("ck_member_reporting_lines_18", "updated_at >= created_at");
            });
            entity.HasAlternateKey(e => new { e.OrganizationId, e.ReportingLineId });
            entity.HasIndex(e => new { e.OrganizationId, e.ReportsAgentId }).HasDatabaseName("member_reporting_lines_open_admin_agent").IsUnique().HasFilter("reports_kind = 'agent'\n        AND relationship_type = 'administrative'\n        AND effective_to IS NULL");
            entity.HasIndex(e => new { e.OrganizationId, e.ReportsHumanMemberId }).HasDatabaseName("member_reporting_lines_open_admin_human").IsUnique().HasFilter("reports_kind = 'human'\n        AND relationship_type = 'administrative'\n        AND effective_to IS NULL");
            entity.HasIndex(e => new { e.OrganizationId, e.ReportsAgentId }).HasDatabaseName("member_reporting_lines_reports_agent");
            entity.HasIndex(e => new { e.OrganizationId, e.ReportsHumanMemberId }).HasDatabaseName("member_reporting_lines_reports_human");
        });

        modelBuilder.Entity<PositionAssignmentEntity>(entity =>
        {
            entity.Property(e => e.RowVersion).HasDefaultValueSql("1");
            entity.ToTable("position_assignments", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_position_assignments_1", "length(assignment_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_position_assignments_2", "length(organization_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_position_assignments_3", "length(position_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_position_assignments_4", "holder_kind IN ('human', 'agent')");
                tableBuilder.HasCheckConstraint("ck_position_assignments_5", "human_member_id IS NULL OR length(human_member_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_position_assignments_6", "agent_id IS NULL OR length(agent_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_position_assignments_7", "assignment_type IN ('primary', 'temporary', 'acting', 'concurrent', 'deputy')");
                tableBuilder.HasCheckConstraint("ck_position_assignments_8", "status IN ('planned', 'active', 'ended', 'cancelled')");
                tableBuilder.HasCheckConstraint("ck_position_assignments_9", "source IN ('direct', 'template')");
                tableBuilder.HasCheckConstraint("ck_position_assignments_10", "length(assigned_by_principal_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_position_assignments_11", "notes IS NULL OR length(notes) BETWEEN 1 AND 500");
                tableBuilder.HasCheckConstraint("ck_position_assignments_12", "row_version > 0");
                tableBuilder.HasCheckConstraint("ck_position_assignments_13", "(holder_kind = 'human' AND human_member_id IS NOT NULL AND agent_id IS NULL) OR (holder_kind = 'agent' AND agent_id IS NOT NULL AND human_member_id IS NULL)");
                tableBuilder.HasCheckConstraint("ck_position_assignments_14", "end_date IS NULL OR end_date >= start_date");
                tableBuilder.HasCheckConstraint("ck_position_assignments_15", "updated_at >= created_at");
            });
            entity.HasAlternateKey(e => new { e.OrganizationId, e.AssignmentId });
            entity.HasOne<PositionEntity>().WithMany().HasForeignKey(e => new { e.OrganizationId, e.PositionId }).HasPrincipalKey(p => new { p.OrganizationId, p.PositionId }).OnDelete(DeleteBehavior.NoAction);
            entity.HasIndex(e => new { e.OrganizationId, e.AgentId }).HasDatabaseName("position_assignments_agent");
            entity.HasIndex(e => new { e.OrganizationId, e.HumanMemberId }).HasDatabaseName("position_assignments_human");
            entity.HasIndex(e => new { e.OrganizationId, e.PositionId, e.Status }).HasDatabaseName("position_assignments_position_status");
            entity.HasIndex(e => new { e.OrganizationId, e.AssignmentType, e.Status }).HasDatabaseName("position_assignments_type_status");
        });

        modelBuilder.Entity<PositionReportingRelationshipEntity>(entity =>
        {
            entity.Property(e => e.RowVersion).HasDefaultValueSql("1");
            entity.ToTable("position_reporting_relationships", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_position_reporting_relationships_1", "length(position_reporting_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_position_reporting_relationships_2", "length(organization_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_position_reporting_relationships_3", "length(position_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_position_reporting_relationships_4", "length(reports_to_position_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_position_reporting_relationships_5", "relationship_type IN ('administrative', 'functional', 'dotted')");
                tableBuilder.HasCheckConstraint("ck_position_reporting_relationships_6", "row_version > 0");
                tableBuilder.HasCheckConstraint("ck_position_reporting_relationships_7", "position_id <> reports_to_position_id");
                tableBuilder.HasCheckConstraint("ck_position_reporting_relationships_8", "effective_to IS NULL OR effective_to > effective_from");
            });
            entity.HasAlternateKey(e => new { e.OrganizationId, e.PositionReportingId });
            entity.HasOne<PositionEntity>().WithMany().HasForeignKey(e => new { e.OrganizationId, e.PositionId }).HasPrincipalKey(p => new { p.OrganizationId, p.PositionId }).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<PositionEntity>().WithMany().HasForeignKey(e => new { e.OrganizationId, e.ReportsToPositionId }).HasPrincipalKey(p => new { p.OrganizationId, p.PositionId }).OnDelete(DeleteBehavior.NoAction);
            entity.HasIndex(e => new { e.OrganizationId, e.PositionId }).HasDatabaseName("position_reporting_relationships_open_admin").IsUnique().HasFilter("relationship_type = 'administrative' AND effective_to IS NULL");
            entity.HasIndex(e => new { e.OrganizationId, e.PositionId }).HasDatabaseName("position_reporting_relationships_position");
        });

        modelBuilder.Entity<PositionResponsibilityEntity>(entity =>
        {
            entity.ToTable("position_responsibilities", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_position_responsibilities_1", "length(position_responsibility_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_position_responsibilities_2", "length(organization_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_position_responsibilities_3", "length(position_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_position_responsibilities_4", "length(responsibility_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_position_responsibilities_5", "weight IS NULL OR weight >= 0");
                tableBuilder.HasCheckConstraint("ck_position_responsibilities_6", "effective_to IS NULL OR effective_to > effective_from");
            });
            entity.HasAlternateKey(e => new { e.OrganizationId, e.PositionResponsibilityId });
            entity.HasOne<PositionEntity>().WithMany().HasForeignKey(e => new { e.OrganizationId, e.PositionId }).HasPrincipalKey(p => new { p.OrganizationId, p.PositionId }).OnDelete(DeleteBehavior.NoAction);
            entity.HasIndex(e => new { e.PositionId, e.ResponsibilityId }).HasDatabaseName("position_responsibilities_open").IsUnique().HasFilter("effective_to IS NULL");
            entity.HasIndex(e => new { e.OrganizationId, e.ResponsibilityId }).HasDatabaseName("position_responsibilities_responsibility");
        });

        modelBuilder.Entity<PositionEntity>(entity =>
        {
            entity.Property(e => e.RowVersion).HasDefaultValueSql("1");
            entity.ToTable("positions", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_positions_1", "length(position_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_positions_2", "length(organization_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_positions_3", "length(unit_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_positions_4", "length(job_definition_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_positions_5", "length(job_version_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_positions_6", "length(trim(code)) BETWEEN 1 AND 64");
                tableBuilder.HasCheckConstraint("ck_positions_7", "title_override IS NULL OR length(title_override) BETWEEN 1 AND 200");
                tableBuilder.HasCheckConstraint("ck_positions_8", "level_override IS NULL OR length(level_override) BETWEEN 1 AND 200");
                tableBuilder.HasCheckConstraint("ck_positions_9", "headcount >= 1");
                tableBuilder.HasCheckConstraint("ck_positions_10", "engagement_types_allowed IS NULL OR length(engagement_types_allowed) BETWEEN 1 AND 200");
                tableBuilder.HasCheckConstraint("ck_positions_11", "status IN ('approved', 'active', 'frozen', 'closed')");
                tableBuilder.HasCheckConstraint("ck_positions_12", "supersedes_position_id IS NULL OR length(supersedes_position_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_positions_13", "source_template_version_id IS NULL OR length(source_template_version_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_positions_14", "source_template_element_key IS NULL OR length(source_template_element_key) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_positions_15", "row_version > 0");
                tableBuilder.HasCheckConstraint("ck_positions_16", "supersedes_position_id IS NULL OR supersedes_position_id <> position_id");
                tableBuilder.HasCheckConstraint("ck_positions_17", "effective_to IS NULL OR effective_to > effective_from");
                tableBuilder.HasCheckConstraint("ck_positions_18", "updated_at >= created_at");
            });
            entity.HasAlternateKey(e => new { e.OrganizationId, e.PositionId });
            entity.HasOne<JobDefinitionEntity>().WithMany().HasForeignKey(e => new { e.OrganizationId, e.JobDefinitionId }).HasPrincipalKey(p => new { p.OrganizationId, p.JobDefinitionId }).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<JobDefinitionVersionEntity>().WithMany().HasForeignKey(e => new { e.OrganizationId, e.JobVersionId }).HasPrincipalKey(p => new { p.OrganizationId, p.JobVersionId }).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<PositionEntity>().WithMany().HasForeignKey(e => new { e.OrganizationId, e.SupersedesPositionId }).HasPrincipalKey(p => new { p.OrganizationId, p.PositionId }).OnDelete(DeleteBehavior.NoAction);
            entity.HasIndex(e => new { e.OrganizationId, e.Code }).HasDatabaseName("positions_open_code").IsUnique().HasFilter("status IN ('approved', 'active', 'frozen')");
            entity.HasIndex(e => new { e.OrganizationId, e.Status }).HasDatabaseName("positions_status");
            entity.HasIndex(e => new { e.OrganizationId, e.SupersedesPositionId }).HasDatabaseName("positions_supersedes");
            entity.HasIndex(e => new { e.OrganizationId, e.UnitId }).HasDatabaseName("positions_unit");
        });

        modelBuilder.Entity<WorkforceAgentEntity>(entity =>
        {
            entity.Property(e => e.ConfigurationRevision).HasDefaultValueSql("1");
            entity.Property(e => e.RowVersion).HasDefaultValueSql("1");
            entity.ToTable("workforce_agents", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_workforce_agents_1", "length(agent_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_workforce_agents_2", "length(organization_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_workforce_agents_3", "length(definition_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_workforce_agents_4", "length(trim(display_name)) BETWEEN 1 AND 200");
                tableBuilder.HasCheckConstraint("ck_workforce_agents_5", "lifecycle IN ('provisioned', 'active', 'suspended', 'retired')");
                tableBuilder.HasCheckConstraint("ck_workforce_agents_6", "configuration_revision > 0");
                tableBuilder.HasCheckConstraint("ck_workforce_agents_7", "operational_status IN ('available', 'busy', 'degraded', 'offline', 'disabled')");
                tableBuilder.HasCheckConstraint("ck_workforce_agents_8", "suspended_reason IS NULL OR length(suspended_reason) BETWEEN 1 AND 500");
                tableBuilder.HasCheckConstraint("ck_workforce_agents_9", "row_version > 0");
                tableBuilder.HasCheckConstraint("ck_workforce_agents_10", "superseded_by_agent_id IS NULL OR superseded_by_agent_id <> agent_id");
                tableBuilder.HasCheckConstraint("ck_workforce_agents_11", "updated_at >= created_at");
            });
            entity.HasAlternateKey(e => new { e.OrganizationId, e.AgentId });
            entity.HasOne<AgentDefinitionEntity>().WithMany().HasForeignKey(e => new { e.OrganizationId, e.DefinitionId }).HasPrincipalKey(p => new { p.OrganizationId, p.DefinitionId }).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<WorkforceAgentEntity>().WithMany().HasForeignKey(e => new { e.OrganizationId, e.SupersededByAgentId }).HasPrincipalKey(p => new { p.OrganizationId, p.AgentId }).OnDelete(DeleteBehavior.NoAction);
            entity.HasIndex(e => new { e.OrganizationId, e.DefinitionId }).HasDatabaseName("workforce_agents_definition");
            entity.HasIndex(e => new { e.OrganizationId, e.Lifecycle }).HasDatabaseName("workforce_agents_lifecycle");
        });

        modelBuilder.Entity<BridgeRecordEntity>(entity =>
        {
            entity.ToTable("workforce_bridge_records", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_workforce_bridge_records_1", "length(record_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_workforce_bridge_records_2", "length(organization_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_workforce_bridge_records_3", "entity_type IN ('human_member', 'workforce_agent', 'agent_definition', 'agent_service_binding')");
                tableBuilder.HasCheckConstraint("ck_workforce_bridge_records_4", "length(entity_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_workforce_bridge_records_5", "source_kind IN ('security_user', 'security_agent', 'security_service_identity', 'legacy_import')");
                tableBuilder.HasCheckConstraint("ck_workforce_bridge_records_6", "length(source_id) BETWEEN 1 AND 128");
            });
            entity.HasAlternateKey(e => new { e.EntityType, e.EntityId });
            entity.HasAlternateKey(e => new { e.EntityType, e.SourceKind, e.SourceId });
            entity.HasIndex(e => new { e.OrganizationId, e.EntityType }).HasDatabaseName("workforce_bridge_records_org");
            entity.HasIndex(e => e.RunId).HasDatabaseName("workforce_bridge_records_run");
        });

        modelBuilder.Entity<BridgeRunEntity>(entity =>
        {
            entity.Property(e => e.SummaryJson).HasDefaultValueSql("'{}'");
            entity.ToTable("workforce_bridge_runs", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_workforce_bridge_runs_1", "length(run_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_workforce_bridge_runs_2", "length(organization_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_workforce_bridge_runs_3", "mode IN ('preview', 'apply', 'revert')");
                tableBuilder.HasCheckConstraint("ck_workforce_bridge_runs_4", "status IN ('completed', 'failed')");
                tableBuilder.HasCheckConstraint("ck_workforce_bridge_runs_5", "length(actor_principal_id) BETWEEN 1 AND 128");
            });
        });
    }

    internal static readonly string[] SqliteSchemaExtensions =
    [
        "CREATE TRIGGER agent_lifecycle_events_no_delete\n    BEFORE DELETE ON agent_lifecycle_events\n    BEGIN\n        SELECT RAISE(ABORT, 'agent_lifecycle_events is append-only');\n    END",
        "CREATE TRIGGER agent_lifecycle_events_no_update\n    BEFORE UPDATE ON agent_lifecycle_events\n    BEGIN\n        SELECT RAISE(ABORT, 'agent_lifecycle_events is append-only');\n    END",
    ];
}
