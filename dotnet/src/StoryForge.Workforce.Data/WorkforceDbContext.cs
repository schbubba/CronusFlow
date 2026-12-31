using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using StoryForge.Data;

namespace StoryForge.Workforce.Data;

public sealed partial class WorkforceDbContext : StoryForgeModuleDbContext
{
    private static readonly ValueConverter<DateOnly, string> DateConverter = new(
        value => value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        value => DateOnly.ParseExact(
            value,
            "yyyy-MM-dd",
            CultureInfo.InvariantCulture,
            DateTimeStyles.None));

    private static readonly ValueConverter<DateOnly?, string?> NullableDateConverter = new(
        value => value.HasValue
            ? value.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            : null,
        value => string.IsNullOrEmpty(value)
            ? null
            : DateOnly.ParseExact(
                value,
                "yyyy-MM-dd",
                CultureInfo.InvariantCulture,
                DateTimeStyles.None));

    public WorkforceDbContext(DbContextOptions options)
        : base(options)
    {
    }

    internal DbSet<HumanMemberEntity> Members => Set<HumanMemberEntity>();

    internal DbSet<MemberEngagementEntity> Engagements => Set<MemberEngagementEntity>();

    internal DbSet<MemberContactPointEntity> ContactPoints => Set<MemberContactPointEntity>();

    internal DbSet<AgentDefinitionEntity> AgentDefinitions => Set<AgentDefinitionEntity>();

    internal DbSet<WorkforceAgentEntity> Agents => Set<WorkforceAgentEntity>();

    internal DbSet<AgentCapabilityEntity> Capabilities => Set<AgentCapabilityEntity>();

    internal DbSet<AgentServiceBindingEntity> Bindings => Set<AgentServiceBindingEntity>();

    internal DbSet<AgentLifecycleEventEntity> LifecycleEvents => Set<AgentLifecycleEventEntity>();

    internal DbSet<AgentAssignmentEntity> Assignments => Set<AgentAssignmentEntity>();

    internal DbSet<JobDefinitionEntity> JobDefinitions => Set<JobDefinitionEntity>();

    internal DbSet<JobDefinitionVersionEntity> JobVersions => Set<JobDefinitionVersionEntity>();

    internal DbSet<JobDefinitionDutyEntity> JobDuties => Set<JobDefinitionDutyEntity>();

    internal DbSet<BridgeRunEntity> BridgeRuns => Set<BridgeRunEntity>();

    internal DbSet<BridgeRecordEntity> BridgeRecords => Set<BridgeRecordEntity>();

    internal DbSet<PositionEntity> Positions => Set<PositionEntity>();

    internal DbSet<PositionResponsibilityEntity> PositionResponsibilities =>
        Set<PositionResponsibilityEntity>();

    internal DbSet<PositionReportingRelationshipEntity> PositionReporting =>
        Set<PositionReportingRelationshipEntity>();

    internal DbSet<PositionAssignmentEntity> PositionAssignments =>
        Set<PositionAssignmentEntity>();

    internal DbSet<MemberReportingLineEntity> MemberReportingLines =>
        Set<MemberReportingLineEntity>();

    partial void ConfigureSchema(ModelBuilder modelBuilder);

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        ConfigureSchema(modelBuilder);

        modelBuilder.Entity<HumanMemberEntity>(entity =>
        {
            entity.ToTable("human_members");
            entity.HasKey(item => item.MemberId);
            entity.Property(item => item.MemberId).HasColumnName("member_id").IsRequired();
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id").IsRequired();
            entity.Property(item => item.UserId).HasColumnName("user_id");
            entity.Property(item => item.GivenName).HasColumnName("given_name").IsRequired();
            entity.Property(item => item.FamilyName).HasColumnName("family_name");
            entity.Property(item => item.DisplayName).HasColumnName("display_name").IsRequired();
            entity.Property(item => item.Status).HasColumnName("status").IsRequired();
            entity.Property(item => item.PrimaryEngagementType).HasColumnName("primary_engagement_type");
            entity.Property(item => item.EmploymentStartDate)
                .HasColumnName("employment_start_date")
                .HasConversion(NullableDateConverter);
            entity.Property(item => item.EmploymentEndDate)
                .HasColumnName("employment_end_date")
                .HasConversion(NullableDateConverter);
            entity.Property(item => item.CreatedAt)
                .HasColumnName("created_at")
                .HasUtcTimestampConversion()
                .IsRequired();
            entity.Property(item => item.UpdatedAt)
                .HasColumnName("updated_at")
                .HasUtcTimestampConversion()
                .IsRequired();
            entity.Property(item => item.RowVersion)
                .HasColumnName("row_version")
                .IsConcurrencyToken()
                .ValueGeneratedNever();
        });

        modelBuilder.Entity<MemberEngagementEntity>(entity =>
        {
            entity.ToTable("member_engagements");
            entity.HasKey(item => item.EngagementId);
            entity.Property(item => item.EngagementId).HasColumnName("engagement_id").IsRequired();
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id").IsRequired();
            entity.Property(item => item.MemberId).HasColumnName("member_id").IsRequired();
            entity.Property(item => item.EngagementType).HasColumnName("engagement_type").IsRequired();
            entity.Property(item => item.Status).HasColumnName("status").IsRequired();
            entity.Property(item => item.StartDate)
                .HasColumnName("start_date")
                .HasConversion(DateConverter)
                .IsRequired();
            entity.Property(item => item.EndDate)
                .HasColumnName("end_date")
                .HasConversion(NullableDateConverter);
            entity.Property(item => item.JobTitleText).HasColumnName("job_title_text");
            entity.Property(item => item.ReasonForEnding).HasColumnName("reason_for_ending");
            entity.Property(item => item.CreatedAt)
                .HasColumnName("created_at")
                .HasUtcTimestampConversion()
                .IsRequired();
            entity.Property(item => item.UpdatedAt)
                .HasColumnName("updated_at")
                .HasUtcTimestampConversion()
                .IsRequired();
            entity.Property(item => item.RowVersion)
                .HasColumnName("row_version")
                .IsConcurrencyToken()
                .ValueGeneratedNever();
        });

        modelBuilder.Entity<MemberContactPointEntity>(entity =>
        {
            entity.ToTable("member_contact_points");
            entity.HasKey(item => item.ContactPointId);
            entity.Property(item => item.ContactPointId).HasColumnName("contact_point_id").IsRequired();
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id").IsRequired();
            entity.Property(item => item.MemberId).HasColumnName("member_id").IsRequired();
            entity.Property(item => item.Kind).HasColumnName("kind").IsRequired();
            entity.Property(item => item.Value).HasColumnName("value").IsRequired();
            entity.Property(item => item.IsPrimary).HasColumnName("is_primary").IsRequired();
            entity.Property(item => item.CreatedAt)
                .HasColumnName("created_at")
                .HasUtcTimestampConversion()
                .IsRequired();
            entity.Property(item => item.UpdatedAt)
                .HasColumnName("updated_at")
                .HasUtcTimestampConversion()
                .IsRequired();
        });

        modelBuilder.Entity<AgentDefinitionEntity>(entity =>
        {
            entity.ToTable("agent_definitions");
            entity.HasKey(item => item.DefinitionId);
            entity.Property(item => item.DefinitionId).HasColumnName("definition_id").IsRequired();
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id").IsRequired();
            entity.Property(item => item.Key).HasColumnName("definition_key").IsRequired();
            entity.Property(item => item.Name).HasColumnName("name").IsRequired();
            entity.Property(item => item.Purpose).HasColumnName("purpose");
            entity.Property(item => item.DefinitionVersion).HasColumnName("definition_version").IsRequired();
            entity.Property(item => item.Status).HasColumnName("status").IsRequired();
            entity.Property(item => item.CreatedAt)
                .HasColumnName("created_at")
                .HasUtcTimestampConversion()
                .IsRequired();
            entity.Property(item => item.UpdatedAt)
                .HasColumnName("updated_at")
                .HasUtcTimestampConversion()
                .IsRequired();
            entity.Property(item => item.RowVersion)
                .HasColumnName("row_version")
                .IsConcurrencyToken()
                .ValueGeneratedNever();
        });

        modelBuilder.Entity<WorkforceAgentEntity>(entity =>
        {
            entity.ToTable("workforce_agents");
            entity.HasKey(item => item.AgentId);
            entity.Property(item => item.AgentId).HasColumnName("agent_id").IsRequired();
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id").IsRequired();
            entity.Property(item => item.DefinitionId).HasColumnName("definition_id").IsRequired();
            entity.Property(item => item.DisplayName).HasColumnName("display_name").IsRequired();
            entity.Property(item => item.Lifecycle).HasColumnName("lifecycle").IsRequired();
            entity.Property(item => item.ConfigurationRevision).HasColumnName("configuration_revision").IsRequired();
            entity.Property(item => item.OperationalStatus).HasColumnName("operational_status").IsRequired();
            entity.Property(item => item.SuspendedReason).HasColumnName("suspended_reason");
            entity.Property(item => item.EffectiveFrom)
                .HasColumnName("effective_from")
                .HasConversion(NullableDateConverter);
            entity.Property(item => item.RetiredAt)
                .HasColumnName("retired_at")
                .HasUtcTimestampConversion();
            entity.Property(item => item.SupersededByAgentId).HasColumnName("superseded_by_agent_id");
            entity.Property(item => item.CreatedAt)
                .HasColumnName("created_at")
                .HasUtcTimestampConversion()
                .IsRequired();
            entity.Property(item => item.UpdatedAt)
                .HasColumnName("updated_at")
                .HasUtcTimestampConversion()
                .IsRequired();
            entity.Property(item => item.RowVersion)
                .HasColumnName("row_version")
                .IsConcurrencyToken()
                .ValueGeneratedNever();
        });

        modelBuilder.Entity<AgentCapabilityEntity>(entity =>
        {
            entity.ToTable("agent_capabilities");
            entity.HasKey(item => item.CapabilityId);
            entity.Property(item => item.CapabilityId).HasColumnName("capability_id").IsRequired();
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id").IsRequired();
            entity.Property(item => item.AgentId).HasColumnName("agent_id").IsRequired();
            entity.Property(item => item.CapabilityCode).HasColumnName("capability_code").IsRequired();
            entity.Property(item => item.CreatedAt)
                .HasColumnName("created_at")
                .HasUtcTimestampConversion()
                .IsRequired();
        });

        modelBuilder.Entity<AgentServiceBindingEntity>(entity =>
        {
            entity.ToTable("agent_service_bindings");
            entity.HasKey(item => item.BindingId);
            entity.Property(item => item.BindingId).HasColumnName("binding_id").IsRequired();
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id").IsRequired();
            entity.Property(item => item.AgentId).HasColumnName("agent_id").IsRequired();
            entity.Property(item => item.ServiceIdentityId).HasColumnName("service_identity_id").IsRequired();
            entity.Property(item => item.BindingRole).HasColumnName("binding_role").IsRequired();
            entity.Property(item => item.BoundAt)
                .HasColumnName("bound_at")
                .HasUtcTimestampConversion()
                .IsRequired();
            entity.Property(item => item.UnboundAt)
                .HasColumnName("unbound_at")
                .HasUtcTimestampConversion();
            entity.Property(item => item.BoundBy).HasColumnName("bound_by").IsRequired();
        });

        modelBuilder.Entity<AgentLifecycleEventEntity>(entity =>
        {
            entity.ToTable("agent_lifecycle_events");
            entity.HasKey(item => item.EventId);
            entity.Property(item => item.EventId).HasColumnName("event_id").IsRequired();
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id").IsRequired();
            entity.Property(item => item.AgentId).HasColumnName("agent_id").IsRequired();
            entity.Property(item => item.EventType).HasColumnName("event_type").IsRequired();
            entity.Property(item => item.Reason).HasColumnName("reason");
            entity.Property(item => item.ActorPrincipalId).HasColumnName("actor_principal_id").IsRequired();
            entity.Property(item => item.OccurredAt)
                .HasColumnName("occurred_at")
                .HasUtcTimestampConversion()
                .IsRequired();
        });

        modelBuilder.Entity<AgentAssignmentEntity>(entity =>
        {
            entity.ToTable("agent_assignments");
            entity.HasKey(item => item.AgentAssignmentId);
            entity.Property(item => item.AgentAssignmentId).HasColumnName("agent_assignment_id").IsRequired();
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id").IsRequired();
            entity.Property(item => item.AgentId).HasColumnName("agent_id").IsRequired();
            entity.Property(item => item.TargetKind).HasColumnName("target_kind").IsRequired();
            entity.Property(item => item.TargetId).HasColumnName("target_id").IsRequired();
            entity.Property(item => item.EffectiveFrom)
                .HasColumnName("effective_from")
                .HasConversion(DateConverter)
                .IsRequired();
            entity.Property(item => item.EffectiveTo)
                .HasColumnName("effective_to")
                .HasConversion(NullableDateConverter);
            entity.Property(item => item.Status).HasColumnName("status").IsRequired();
            entity.Property(item => item.AssignedBy).HasColumnName("assigned_by").IsRequired();
            entity.Property(item => item.CreatedAt)
                .HasColumnName("created_at")
                .HasUtcTimestampConversion()
                .IsRequired();
            entity.Property(item => item.UpdatedAt)
                .HasColumnName("updated_at")
                .HasUtcTimestampConversion()
                .IsRequired();
            entity.Property(item => item.RowVersion)
                .HasColumnName("row_version")
                .IsConcurrencyToken()
                .ValueGeneratedNever();
        });

        modelBuilder.Entity<JobDefinitionEntity>(entity =>
        {
            entity.ToTable("job_definitions");
            entity.HasKey(item => item.JobDefinitionId);
            entity.Property(item => item.JobDefinitionId).HasColumnName("job_definition_id").IsRequired();
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id").IsRequired();
            entity.Property(item => item.Code).HasColumnName("code").IsRequired();
            entity.Property(item => item.JobFamily).HasColumnName("job_family");
            entity.Property(item => item.Status).HasColumnName("status").IsRequired();
            entity.Property(item => item.SourceTemplateVersionId)
                .HasColumnName("source_template_version_id");
            entity.Property(item => item.SourceTemplateElementKey)
                .HasColumnName("source_template_element_key");
            entity.Property(item => item.CreatedAt)
                .HasColumnName("created_at")
                .HasUtcTimestampConversion()
                .IsRequired();
            entity.Property(item => item.UpdatedAt)
                .HasColumnName("updated_at")
                .HasUtcTimestampConversion()
                .IsRequired();
            entity.Property(item => item.RowVersion)
                .HasColumnName("row_version")
                .IsConcurrencyToken()
                .ValueGeneratedNever();
        });

        modelBuilder.Entity<JobDefinitionVersionEntity>(entity =>
        {
            entity.ToTable("job_definition_versions");
            entity.HasKey(item => item.JobVersionId);
            entity.Property(item => item.JobVersionId).HasColumnName("job_version_id").IsRequired();
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id").IsRequired();
            entity.Property(item => item.JobDefinitionId).HasColumnName("job_definition_id").IsRequired();
            entity.Property(item => item.VersionNo).HasColumnName("version_no").IsRequired();
            entity.Property(item => item.Title).HasColumnName("title").IsRequired();
            entity.Property(item => item.Level).HasColumnName("level");
            entity.Property(item => item.Summary).HasColumnName("summary");
            entity.Property(item => item.Qualifications).HasColumnName("qualifications");
            entity.Property(item => item.EffectiveFrom)
                .HasColumnName("effective_from")
                .HasConversion(DateConverter)
                .IsRequired();
            entity.Property(item => item.EffectiveTo)
                .HasColumnName("effective_to")
                .HasConversion(NullableDateConverter);
            entity.Property(item => item.Status).HasColumnName("status").IsRequired();
            entity.Property(item => item.SourceTemplateVersionId)
                .HasColumnName("source_template_version_id");
            entity.Property(item => item.SourceTemplateElementKey)
                .HasColumnName("source_template_element_key");
            entity.Property(item => item.CreatedAt)
                .HasColumnName("created_at")
                .HasUtcTimestampConversion()
                .IsRequired();
            entity.Property(item => item.UpdatedAt)
                .HasColumnName("updated_at")
                .HasUtcTimestampConversion()
                .IsRequired();
            entity.Property(item => item.RowVersion)
                .HasColumnName("row_version")
                .IsConcurrencyToken()
                .ValueGeneratedNever();
        });

        modelBuilder.Entity<JobDefinitionDutyEntity>(entity =>
        {
            entity.ToTable("job_definition_duties");
            entity.HasKey(item => item.DutyId);
            entity.Property(item => item.DutyId).HasColumnName("duty_id").IsRequired();
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id").IsRequired();
            entity.Property(item => item.JobVersionId).HasColumnName("job_version_id").IsRequired();
            entity.Property(item => item.Description).HasColumnName("description").IsRequired();
            entity.Property(item => item.SortOrder).HasColumnName("sort_order").IsRequired();
        });

        modelBuilder.Entity<BridgeRunEntity>(entity =>
        {
            entity.ToTable("workforce_bridge_runs");
            entity.HasKey(item => item.RunId);
            entity.Property(item => item.RunId).HasColumnName("run_id").IsRequired();
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id").IsRequired();
            entity.Property(item => item.Mode).HasColumnName("mode").IsRequired();
            entity.Property(item => item.Status).HasColumnName("status").IsRequired();
            entity.Property(item => item.ActorPrincipalId).HasColumnName("actor_principal_id").IsRequired();
            entity.Property(item => item.StartedAt)
                .HasColumnName("started_at")
                .HasUtcTimestampConversion()
                .IsRequired();
            entity.Property(item => item.CompletedAt)
                .HasColumnName("completed_at")
                .HasUtcTimestampConversion();
            entity.Property(item => item.SummaryJson).HasColumnName("summary_json").IsRequired();
        });

        modelBuilder.Entity<BridgeRecordEntity>(entity =>
        {
            entity.ToTable("workforce_bridge_records");
            entity.HasKey(item => item.RecordId);
            entity.Property(item => item.RecordId).HasColumnName("record_id").IsRequired();
            entity.Property(item => item.RunId).HasColumnName("run_id").IsRequired();
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id").IsRequired();
            entity.Property(item => item.EntityType).HasColumnName("entity_type").IsRequired();
            entity.Property(item => item.EntityId).HasColumnName("entity_id").IsRequired();
            entity.Property(item => item.SourceKind).HasColumnName("source_kind").IsRequired();
            entity.Property(item => item.SourceId).HasColumnName("source_id").IsRequired();
            entity.Property(item => item.CreatedAt)
                .HasColumnName("created_at")
                .HasUtcTimestampConversion()
                .IsRequired();
        });

        modelBuilder.Entity<PositionEntity>(entity =>
        {
            entity.ToTable("positions");
            entity.HasKey(item => item.PositionId);
            entity.Property(item => item.PositionId).HasColumnName("position_id").IsRequired();
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id").IsRequired();
            entity.Property(item => item.UnitId).HasColumnName("unit_id").IsRequired();
            entity.Property(item => item.JobDefinitionId).HasColumnName("job_definition_id").IsRequired();
            entity.Property(item => item.JobVersionId).HasColumnName("job_version_id").IsRequired();
            entity.Property(item => item.Code).HasColumnName("code").IsRequired();
            entity.Property(item => item.TitleOverride).HasColumnName("title_override");
            entity.Property(item => item.LevelOverride).HasColumnName("level_override");
            entity.Property(item => item.Headcount).HasColumnName("headcount").IsRequired();
            entity.Property(item => item.EngagementTypesAllowed).HasColumnName("engagement_types_allowed");
            entity.Property(item => item.Status).HasColumnName("status").IsRequired();
            entity.Property(item => item.EffectiveFrom)
                .HasColumnName("effective_from")
                .HasConversion(DateConverter)
                .IsRequired();
            entity.Property(item => item.EffectiveTo)
                .HasColumnName("effective_to")
                .HasConversion(NullableDateConverter);
            entity.Property(item => item.ClosedAt)
                .HasColumnName("closed_at")
                .HasUtcTimestampConversion();
            entity.Property(item => item.SupersedesPositionId).HasColumnName("supersedes_position_id");
            entity.Property(item => item.SourceTemplateVersionId).HasColumnName("source_template_version_id");
            entity.Property(item => item.SourceTemplateElementKey).HasColumnName("source_template_element_key");
            entity.Property(item => item.CreatedAt)
                .HasColumnName("created_at")
                .HasUtcTimestampConversion()
                .IsRequired();
            entity.Property(item => item.UpdatedAt)
                .HasColumnName("updated_at")
                .HasUtcTimestampConversion()
                .IsRequired();
            entity.Property(item => item.RowVersion)
                .HasColumnName("row_version")
                .IsConcurrencyToken()
                .ValueGeneratedNever();
        });

        modelBuilder.Entity<PositionResponsibilityEntity>(entity =>
        {
            entity.ToTable("position_responsibilities");
            entity.HasKey(item => item.PositionResponsibilityId);
            entity.Property(item => item.PositionResponsibilityId).HasColumnName("position_responsibility_id").IsRequired();
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id").IsRequired();
            entity.Property(item => item.PositionId).HasColumnName("position_id").IsRequired();
            entity.Property(item => item.ResponsibilityId).HasColumnName("responsibility_id").IsRequired();
            entity.Property(item => item.Weight).HasColumnName("weight");
            entity.Property(item => item.EffectiveFrom)
                .HasColumnName("effective_from")
                .HasConversion(DateConverter)
                .IsRequired();
            entity.Property(item => item.EffectiveTo)
                .HasColumnName("effective_to")
                .HasConversion(NullableDateConverter);
            entity.Property(item => item.CreatedAt)
                .HasColumnName("created_at")
                .HasUtcTimestampConversion()
                .IsRequired();
        });

        modelBuilder.Entity<PositionReportingRelationshipEntity>(entity =>
        {
            entity.ToTable("position_reporting_relationships");
            entity.HasKey(item => item.PositionReportingId);
            entity.Property(item => item.PositionReportingId).HasColumnName("position_reporting_id").IsRequired();
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id").IsRequired();
            entity.Property(item => item.PositionId).HasColumnName("position_id").IsRequired();
            entity.Property(item => item.ReportsToPositionId).HasColumnName("reports_to_position_id").IsRequired();
            entity.Property(item => item.RelationshipType).HasColumnName("relationship_type").IsRequired();
            entity.Property(item => item.EffectiveFrom)
                .HasColumnName("effective_from")
                .HasConversion(DateConverter)
                .IsRequired();
            entity.Property(item => item.EffectiveTo)
                .HasColumnName("effective_to")
                .HasConversion(NullableDateConverter);
            entity.Property(item => item.CreatedAt)
                .HasColumnName("created_at")
                .HasUtcTimestampConversion()
                .IsRequired();
            entity.Property(item => item.RowVersion)
                .HasColumnName("row_version")
                .IsConcurrencyToken()
                .ValueGeneratedNever();
        });

        modelBuilder.Entity<PositionAssignmentEntity>(entity =>
        {
            entity.ToTable("position_assignments");
            entity.HasKey(item => item.AssignmentId);
            entity.Property(item => item.AssignmentId).HasColumnName("assignment_id").IsRequired();
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id").IsRequired();
            entity.Property(item => item.PositionId).HasColumnName("position_id").IsRequired();
            entity.Property(item => item.HolderKind).HasColumnName("holder_kind").IsRequired();
            entity.Property(item => item.HumanMemberId).HasColumnName("human_member_id");
            entity.Property(item => item.AgentId).HasColumnName("agent_id");
            entity.Property(item => item.AssignmentType).HasColumnName("assignment_type").IsRequired();
            entity.Property(item => item.StartDate)
                .HasColumnName("start_date")
                .HasConversion(DateConverter)
                .IsRequired();
            entity.Property(item => item.EndDate)
                .HasColumnName("end_date")
                .HasConversion(NullableDateConverter);
            entity.Property(item => item.Status).HasColumnName("status").IsRequired();
            entity.Property(item => item.Source).HasColumnName("source").IsRequired();
            entity.Property(item => item.AssignedByPrincipalId).HasColumnName("assigned_by_principal_id").IsRequired();
            entity.Property(item => item.Notes).HasColumnName("notes");
            entity.Property(item => item.CreatedAt)
                .HasColumnName("created_at")
                .HasUtcTimestampConversion()
                .IsRequired();
            entity.Property(item => item.UpdatedAt)
                .HasColumnName("updated_at")
                .HasUtcTimestampConversion()
                .IsRequired();
            entity.Property(item => item.RowVersion)
                .HasColumnName("row_version")
                .IsConcurrencyToken()
                .ValueGeneratedNever();
        });

        modelBuilder.Entity<MemberReportingLineEntity>(entity =>
        {
            entity.ToTable("member_reporting_lines");
            entity.HasKey(item => item.ReportingLineId);
            entity.Property(item => item.ReportingLineId).HasColumnName("reporting_line_id").IsRequired();
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id").IsRequired();
            entity.Property(item => item.ReportsKind).HasColumnName("reports_kind").IsRequired();
            entity.Property(item => item.ReportsHumanMemberId).HasColumnName("reports_human_member_id");
            entity.Property(item => item.ReportsAgentId).HasColumnName("reports_agent_id");
            entity.Property(item => item.ManagerKind).HasColumnName("manager_kind").IsRequired();
            entity.Property(item => item.ManagerHumanMemberId).HasColumnName("manager_human_member_id");
            entity.Property(item => item.ManagerAgentId).HasColumnName("manager_agent_id");
            entity.Property(item => item.ManagerPositionId).HasColumnName("manager_position_id");
            entity.Property(item => item.RelationshipType).HasColumnName("relationship_type").IsRequired();
            entity.Property(item => item.EffectiveFrom)
                .HasColumnName("effective_from")
                .HasConversion(DateConverter)
                .IsRequired();
            entity.Property(item => item.EffectiveTo)
                .HasColumnName("effective_to")
                .HasConversion(NullableDateConverter);
            entity.Property(item => item.Notes).HasColumnName("notes");
            entity.Property(item => item.CreatedAt)
                .HasColumnName("created_at")
                .HasUtcTimestampConversion()
                .IsRequired();
            entity.Property(item => item.UpdatedAt)
                .HasColumnName("updated_at")
                .HasUtcTimestampConversion()
                .IsRequired();
            entity.Property(item => item.RowVersion)
                .HasColumnName("row_version")
                .IsConcurrencyToken()
                .ValueGeneratedNever();
        });

        StoryForgeQueryFilters.ApplyOrganizationScope<HumanMemberEntity>(
            modelBuilder, this, entity => entity.OrganizationId);
        StoryForgeQueryFilters.ApplyOrganizationScope<MemberEngagementEntity>(
            modelBuilder, this, entity => entity.OrganizationId);
        StoryForgeQueryFilters.ApplyOrganizationScope<MemberContactPointEntity>(
            modelBuilder, this, entity => entity.OrganizationId);
        StoryForgeQueryFilters.ApplyOrganizationScope<AgentDefinitionEntity>(
            modelBuilder, this, entity => entity.OrganizationId);
        StoryForgeQueryFilters.ApplyOrganizationScope<WorkforceAgentEntity>(
            modelBuilder, this, entity => entity.OrganizationId);
        StoryForgeQueryFilters.ApplyOrganizationScope<AgentCapabilityEntity>(
            modelBuilder, this, entity => entity.OrganizationId);
        StoryForgeQueryFilters.ApplyOrganizationScope<AgentServiceBindingEntity>(
            modelBuilder, this, entity => entity.OrganizationId);
        StoryForgeQueryFilters.ApplyOrganizationScope<AgentLifecycleEventEntity>(
            modelBuilder, this, entity => entity.OrganizationId);
        StoryForgeQueryFilters.ApplyOrganizationScope<AgentAssignmentEntity>(
            modelBuilder, this, entity => entity.OrganizationId);
        StoryForgeQueryFilters.ApplyOrganizationScope<JobDefinitionEntity>(
            modelBuilder, this, entity => entity.OrganizationId);
        StoryForgeQueryFilters.ApplyOrganizationScope<JobDefinitionVersionEntity>(
            modelBuilder, this, entity => entity.OrganizationId);
        StoryForgeQueryFilters.ApplyOrganizationScope<JobDefinitionDutyEntity>(
            modelBuilder, this, entity => entity.OrganizationId);
        StoryForgeQueryFilters.ApplyOrganizationScope<PositionEntity>(
            modelBuilder, this, entity => entity.OrganizationId);
        StoryForgeQueryFilters.ApplyOrganizationScope<PositionResponsibilityEntity>(
            modelBuilder, this, entity => entity.OrganizationId);
        StoryForgeQueryFilters.ApplyOrganizationScope<PositionReportingRelationshipEntity>(
            modelBuilder, this, entity => entity.OrganizationId);
        StoryForgeQueryFilters.ApplyOrganizationScope<PositionAssignmentEntity>(
            modelBuilder, this, entity => entity.OrganizationId);
        StoryForgeQueryFilters.ApplyOrganizationScope<MemberReportingLineEntity>(
            modelBuilder, this, entity => entity.OrganizationId);

        base.OnModelCreating(modelBuilder);
    }
}

internal sealed class HumanMemberEntity : IOrganizationScopedEntity
{
    public string MemberId { get; set; } = string.Empty;
    public string OrganizationId { get; set; } = string.Empty;
    public string? UserId { get; set; }
    public string GivenName { get; set; } = string.Empty;
    public string? FamilyName { get; set; }
    public string DisplayName { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public string? PrimaryEngagementType { get; set; }
    public DateOnly? EmploymentStartDate { get; set; }
    public DateOnly? EmploymentEndDate { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public int RowVersion { get; set; }
}

internal sealed class MemberEngagementEntity : IOrganizationScopedEntity
{
    public string EngagementId { get; set; } = string.Empty;
    public string OrganizationId { get; set; } = string.Empty;
    public string MemberId { get; set; } = string.Empty;
    public string EngagementType { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public DateOnly StartDate { get; set; }
    public DateOnly? EndDate { get; set; }
    public string? JobTitleText { get; set; }
    public string? ReasonForEnding { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public int RowVersion { get; set; }
}

internal sealed class MemberContactPointEntity : IOrganizationScopedEntity
{
    public string ContactPointId { get; set; } = string.Empty;
    public string OrganizationId { get; set; } = string.Empty;
    public string MemberId { get; set; } = string.Empty;
    public string Kind { get; set; } = string.Empty;
    public string Value { get; set; } = string.Empty;
    public bool IsPrimary { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

internal sealed class AgentDefinitionEntity : IOrganizationScopedEntity
{
    public string DefinitionId { get; set; } = string.Empty;
    public string OrganizationId { get; set; } = string.Empty;
    public string Key { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Purpose { get; set; } = string.Empty;
    public string DefinitionVersion { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public int RowVersion { get; set; }
}

internal sealed class WorkforceAgentEntity : IOrganizationScopedEntity
{
    public string AgentId { get; set; } = string.Empty;
    public string OrganizationId { get; set; } = string.Empty;
    public string DefinitionId { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string Lifecycle { get; set; } = string.Empty;
    public int ConfigurationRevision { get; set; }
    public string OperationalStatus { get; set; } = string.Empty;
    public string? SuspendedReason { get; set; }
    public DateOnly? EffectiveFrom { get; set; }
    public DateTimeOffset? RetiredAt { get; set; }
    public string? SupersededByAgentId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public int RowVersion { get; set; }
}

internal sealed class AgentCapabilityEntity : IOrganizationScopedEntity
{
    public string CapabilityId { get; set; } = string.Empty;
    public string OrganizationId { get; set; } = string.Empty;
    public string AgentId { get; set; } = string.Empty;
    public string CapabilityCode { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; }
}

internal sealed class AgentServiceBindingEntity : IOrganizationScopedEntity
{
    public string BindingId { get; set; } = string.Empty;
    public string OrganizationId { get; set; } = string.Empty;
    public string AgentId { get; set; } = string.Empty;
    public string ServiceIdentityId { get; set; } = string.Empty;
    public string BindingRole { get; set; } = string.Empty;
    public DateTimeOffset BoundAt { get; set; }
    public DateTimeOffset? UnboundAt { get; set; }
    public string BoundBy { get; set; } = string.Empty;
}

internal sealed class AgentLifecycleEventEntity : IOrganizationScopedEntity
{
    public string EventId { get; set; } = string.Empty;
    public string OrganizationId { get; set; } = string.Empty;
    public string AgentId { get; set; } = string.Empty;
    public string EventType { get; set; } = string.Empty;
    public string? Reason { get; set; }
    public string ActorPrincipalId { get; set; } = string.Empty;
    public DateTimeOffset OccurredAt { get; set; }
}

internal sealed class AgentAssignmentEntity : IOrganizationScopedEntity
{
    public string AgentAssignmentId { get; set; } = string.Empty;
    public string OrganizationId { get; set; } = string.Empty;
    public string AgentId { get; set; } = string.Empty;
    public string TargetKind { get; set; } = string.Empty;
    public string TargetId { get; set; } = string.Empty;
    public DateOnly EffectiveFrom { get; set; }
    public DateOnly? EffectiveTo { get; set; }
    public string Status { get; set; } = string.Empty;
    public string AssignedBy { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public int RowVersion { get; set; }
}

internal sealed class JobDefinitionEntity : IOrganizationScopedEntity
{
    public string JobDefinitionId { get; set; } = string.Empty;
    public string OrganizationId { get; set; } = string.Empty;
    public string Code { get; set; } = string.Empty;
    public string? JobFamily { get; set; }
    public string Status { get; set; } = string.Empty;
    public string? SourceTemplateVersionId { get; set; }
    public string? SourceTemplateElementKey { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public int RowVersion { get; set; }
}

internal sealed class JobDefinitionVersionEntity : IOrganizationScopedEntity
{
    public string JobVersionId { get; set; } = string.Empty;
    public string OrganizationId { get; set; } = string.Empty;
    public string JobDefinitionId { get; set; } = string.Empty;
    public int VersionNo { get; set; }
    public string Title { get; set; } = string.Empty;
    public string? Level { get; set; }
    public string? Summary { get; set; }
    public string? Qualifications { get; set; }
    public DateOnly EffectiveFrom { get; set; }
    public DateOnly? EffectiveTo { get; set; }
    public string Status { get; set; } = string.Empty;
    public string? SourceTemplateVersionId { get; set; }
    public string? SourceTemplateElementKey { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public int RowVersion { get; set; }
}

internal sealed class JobDefinitionDutyEntity : IOrganizationScopedEntity
{
    public string DutyId { get; set; } = string.Empty;
    public string OrganizationId { get; set; } = string.Empty;
    public string JobVersionId { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public int SortOrder { get; set; }
}

internal sealed class BridgeRunEntity : IOrganizationScopedEntity
{
    public string RunId { get; set; } = string.Empty;
    public string OrganizationId { get; set; } = string.Empty;
    public string Mode { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public string ActorPrincipalId { get; set; } = string.Empty;
    public DateTimeOffset StartedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    public string SummaryJson { get; set; } = "{}";
}

internal sealed class BridgeRecordEntity : IOrganizationScopedEntity
{
    public string RecordId { get; set; } = string.Empty;
    public string RunId { get; set; } = string.Empty;
    public string OrganizationId { get; set; } = string.Empty;
    public string EntityType { get; set; } = string.Empty;
    public string EntityId { get; set; } = string.Empty;
    public string SourceKind { get; set; } = string.Empty;
    public string SourceId { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; }
}

internal sealed class PositionEntity : IOrganizationScopedEntity
{
    public string PositionId { get; set; } = string.Empty;
    public string OrganizationId { get; set; } = string.Empty;
    public string UnitId { get; set; } = string.Empty;
    public string JobDefinitionId { get; set; } = string.Empty;
    public string JobVersionId { get; set; } = string.Empty;
    public string Code { get; set; } = string.Empty;
    public string? TitleOverride { get; set; }
    public string? LevelOverride { get; set; }
    public int Headcount { get; set; }
    public string? EngagementTypesAllowed { get; set; }
    public string Status { get; set; } = string.Empty;
    public DateOnly EffectiveFrom { get; set; }
    public DateOnly? EffectiveTo { get; set; }
    public DateTimeOffset? ClosedAt { get; set; }
    public string? SupersedesPositionId { get; set; }
    public string? SourceTemplateVersionId { get; set; }
    public string? SourceTemplateElementKey { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public int RowVersion { get; set; }
}

internal sealed class PositionResponsibilityEntity : IOrganizationScopedEntity
{
    public string PositionResponsibilityId { get; set; } = string.Empty;
    public string OrganizationId { get; set; } = string.Empty;
    public string PositionId { get; set; } = string.Empty;
    public string ResponsibilityId { get; set; } = string.Empty;
    public int? Weight { get; set; }
    public DateOnly EffectiveFrom { get; set; }
    public DateOnly? EffectiveTo { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

internal sealed class PositionReportingRelationshipEntity : IOrganizationScopedEntity
{
    public string PositionReportingId { get; set; } = string.Empty;
    public string OrganizationId { get; set; } = string.Empty;
    public string PositionId { get; set; } = string.Empty;
    public string ReportsToPositionId { get; set; } = string.Empty;
    public string RelationshipType { get; set; } = string.Empty;
    public DateOnly EffectiveFrom { get; set; }
    public DateOnly? EffectiveTo { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public int RowVersion { get; set; }
}

internal sealed class PositionAssignmentEntity : IOrganizationScopedEntity
{
    public string AssignmentId { get; set; } = string.Empty;
    public string OrganizationId { get; set; } = string.Empty;
    public string PositionId { get; set; } = string.Empty;
    public string HolderKind { get; set; } = string.Empty;
    public string? HumanMemberId { get; set; }
    public string? AgentId { get; set; }
    public string AssignmentType { get; set; } = string.Empty;
    public DateOnly StartDate { get; set; }
    public DateOnly? EndDate { get; set; }
    public string Status { get; set; } = string.Empty;
    public string Source { get; set; } = string.Empty;
    public string AssignedByPrincipalId { get; set; } = string.Empty;
    public string? Notes { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public int RowVersion { get; set; }
}

internal sealed class MemberReportingLineEntity : IOrganizationScopedEntity
{
    public string ReportingLineId { get; set; } = string.Empty;
    public string OrganizationId { get; set; } = string.Empty;
    public string ReportsKind { get; set; } = string.Empty;
    public string? ReportsHumanMemberId { get; set; }
    public string? ReportsAgentId { get; set; }
    public string ManagerKind { get; set; } = string.Empty;
    public string? ManagerHumanMemberId { get; set; }
    public string? ManagerAgentId { get; set; }
    public string? ManagerPositionId { get; set; }
    public string RelationshipType { get; set; } = string.Empty;
    public DateOnly EffectiveFrom { get; set; }
    public DateOnly? EffectiveTo { get; set; }
    public string? Notes { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public int RowVersion { get; set; }
}
