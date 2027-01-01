using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using CronusFlow.Data;

namespace CronusFlow.Organization.Data;

public sealed partial class OrganizationDbContext : CronusFlowModuleDbContext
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

    public OrganizationDbContext(DbContextOptions options)
        : base(options)
    {
    }

    internal DbSet<OrganizationEntity> Organizations => Set<OrganizationEntity>();

    internal DbSet<OrganizationSyncOutboxEntity> SyncOutbox => Set<OrganizationSyncOutboxEntity>();

    internal DbSet<OrganizationUnitEntity> Units => Set<OrganizationUnitEntity>();

    internal DbSet<OrganizationUnitClosureEntity> UnitClosure =>
        Set<OrganizationUnitClosureEntity>();

    internal DbSet<OrganizationUnitHistoryEntity> UnitHistory =>
        Set<OrganizationUnitHistoryEntity>();

    internal DbSet<OrganizationRelationshipEntity> Relationships =>
        Set<OrganizationRelationshipEntity>();

    internal DbSet<ResponsibilityDefinitionEntity> Responsibilities =>
        Set<ResponsibilityDefinitionEntity>();

    internal DbSet<OrganizationalRoleEntity> Roles =>
        Set<OrganizationalRoleEntity>();

    internal DbSet<ApprovalAuthorityEntity> Authorities =>
        Set<ApprovalAuthorityEntity>();

    internal DbSet<OrganizationalRoleAuthorityEntity> RoleAuthorities =>
        Set<OrganizationalRoleAuthorityEntity>();

    internal DbSet<OrganizationalRoleResponsibilityEntity> RoleResponsibilities =>
        Set<OrganizationalRoleResponsibilityEntity>();

    internal DbSet<OrganizationalRoleAssignmentEntity> RoleAssignments =>
        Set<OrganizationalRoleAssignmentEntity>();

    internal DbSet<ResponsibilityAssignmentEntity> ResponsibilityAssignments =>
        Set<ResponsibilityAssignmentEntity>();

    partial void ConfigureSchema(ModelBuilder modelBuilder);

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        ConfigureSchema(modelBuilder);

        modelBuilder.Entity<OrganizationEntity>(entity =>
        {
            entity.ToTable("organizations");
            entity.HasKey(item => item.OrganizationId);
            entity.Property(item => item.OrganizationId)
                .HasColumnName("organization_id")
                .IsRequired();
            entity.Property(item => item.DisplayName)
                .HasColumnName("display_name")
                .IsRequired();
            entity.Property(item => item.LegalName).HasColumnName("legal_name");
            entity.Property(item => item.Description).HasColumnName("description");
            entity.Property(item => item.OrganizationKind).HasColumnName("organization_kind");
            entity.Property(item => item.Status)
                .HasColumnName("status")
                .IsRequired();
            entity.Property(item => item.TimeZone).HasColumnName("timezone");
            entity.Property(item => item.DefaultLocale).HasColumnName("default_locale");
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

        modelBuilder.Entity<OrganizationSyncOutboxEntity>(entity =>
        {
            entity.ToTable("organization_sync_outbox");
            entity.HasKey(item => item.Sequence);
            entity.Property(item => item.Sequence)
                .HasColumnName("sequence")
                .ValueGeneratedOnAdd();
            entity.Property(item => item.OutboxId)
                .HasColumnName("outbox_id")
                .IsRequired();
            entity.HasIndex(item => item.OutboxId).IsUnique();
            entity.Property(item => item.OrganizationId)
                .HasColumnName("organization_id")
                .IsRequired();
            entity.Property(item => item.Direction)
                .HasColumnName("direction")
                .IsRequired();
            entity.Property(item => item.EventType)
                .HasColumnName("event_type")
                .IsRequired();
            entity.Property(item => item.State)
                .HasColumnName("state")
                .IsRequired();
            entity.Property(item => item.Attempts)
                .HasColumnName("attempts")
                .IsRequired();
            entity.Property(item => item.LastError).HasColumnName("last_error");
            entity.Property(item => item.OccurredAt)
                .HasColumnName("occurred_at")
                .HasUtcTimestampConversion()
                .IsRequired();
            entity.Property(item => item.CreatedAt)
                .HasColumnName("created_at")
                .HasUtcTimestampConversion()
                .IsRequired();
            entity.Property(item => item.ProcessedAt)
                .HasColumnName("processed_at")
                .HasUtcTimestampConversion();
        });

        modelBuilder.Entity<OrganizationUnitEntity>(entity =>
        {
            entity.ToTable("organization_units");
            entity.HasKey(item => item.UnitId);
            entity.Property(item => item.UnitId)
                .HasColumnName("unit_id")
                .IsRequired();
            entity.Property(item => item.OrganizationId)
                .HasColumnName("organization_id")
                .IsRequired();
            entity.Property(item => item.ParentUnitId).HasColumnName("parent_unit_id");
            entity.Property(item => item.UnitType)
                .HasColumnName("unit_type")
                .IsRequired();
            entity.Property(item => item.Name)
                .HasColumnName("name")
                .IsRequired();
            entity.Property(item => item.NameNormalized)
                .HasColumnName("name_normalized")
                .IsRequired();
            entity.Property(item => item.Code).HasColumnName("code");
            entity.Property(item => item.Description).HasColumnName("description");
            entity.Property(item => item.Status)
                .HasColumnName("status")
                .IsRequired();
            entity.Property(item => item.EffectiveFrom)
                .HasColumnName("effective_from")
                .HasConversion(DateConverter)
                .IsRequired();
            entity.Property(item => item.EffectiveTo)
                .HasColumnName("effective_to")
                .HasConversion(NullableDateConverter);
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

        modelBuilder.Entity<OrganizationUnitClosureEntity>(entity =>
        {
            entity.ToTable("organization_unit_closure");
            entity.HasKey(item => new { item.AncestorUnitId, item.DescendantUnitId });
            entity.Property(item => item.OrganizationId)
                .HasColumnName("organization_id")
                .IsRequired();
            entity.Property(item => item.AncestorUnitId)
                .HasColumnName("ancestor_unit_id")
                .IsRequired();
            entity.Property(item => item.DescendantUnitId)
                .HasColumnName("descendant_unit_id")
                .IsRequired();
            entity.Property(item => item.Depth)
                .HasColumnName("depth")
                .IsRequired();
        });

        modelBuilder.Entity<OrganizationUnitHistoryEntity>(entity =>
        {
            entity.ToTable("organization_unit_history");
            entity.HasKey(item => item.HistoryId);
            entity.Property(item => item.HistoryId)
                .HasColumnName("history_id")
                .IsRequired();
            entity.Property(item => item.OrganizationId)
                .HasColumnName("organization_id")
                .IsRequired();
            entity.Property(item => item.UnitId)
                .HasColumnName("unit_id")
                .IsRequired();
            entity.Property(item => item.ValidFrom)
                .HasColumnName("valid_from")
                .HasConversion(DateConverter)
                .IsRequired();
            entity.Property(item => item.ValidTo)
                .HasColumnName("valid_to")
                .HasConversion(NullableDateConverter);
            entity.Property(item => item.ParentUnitId)
                .HasColumnName("parent_unit_id");
            entity.Property(item => item.UnitType)
                .HasColumnName("unit_type")
                .IsRequired();
            entity.Property(item => item.Name)
                .HasColumnName("name")
                .IsRequired();
            entity.Property(item => item.Code).HasColumnName("code");
            entity.Property(item => item.Status)
                .HasColumnName("status")
                .IsRequired();
            entity.Property(item => item.ChangeReason)
                .HasColumnName("change_reason");
            entity.Property(item => item.ChangedByPrincipalId)
                .HasColumnName("changed_by_principal_id")
                .IsRequired();
            entity.Property(item => item.RecordedAt)
                .HasColumnName("recorded_at")
                .HasUtcTimestampConversion()
                .IsRequired();
        });

        modelBuilder.Entity<OrganizationRelationshipEntity>(entity =>
        {
            entity.ToTable("organization_relationships");
            entity.HasKey(item => item.RelationshipId);
            entity.Property(item => item.RelationshipId)
                .HasColumnName("relationship_id")
                .IsRequired();
            entity.Property(item => item.OrganizationId)
                .HasColumnName("source_organization_id")
                .IsRequired();
            entity.Property(item => item.TargetOrganizationId)
                .HasColumnName("target_organization_id")
                .IsRequired();
            entity.Property(item => item.RelationshipType)
                .HasColumnName("relationship_type")
                .IsRequired();
            entity.Property(item => item.EffectiveFrom)
                .HasColumnName("effective_from")
                .HasConversion(DateConverter)
                .IsRequired();
            entity.Property(item => item.EffectiveTo)
                .HasColumnName("effective_to")
                .HasConversion(NullableDateConverter);
            entity.Property(item => item.Status)
                .HasColumnName("status")
                .IsRequired();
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

        CronusFlowQueryFilters.ApplyOrganizationScope<OrganizationEntity>(
            modelBuilder,
            this,
            entity => entity.OrganizationId);
        CronusFlowQueryFilters.ApplyOrganizationScope<OrganizationSyncOutboxEntity>(
            modelBuilder,
            this,
            entity => entity.OrganizationId);
        CronusFlowQueryFilters.ApplyOrganizationScope<OrganizationUnitEntity>(
            modelBuilder,
            this,
            entity => entity.OrganizationId);
        CronusFlowQueryFilters.ApplyOrganizationScope<OrganizationUnitClosureEntity>(
            modelBuilder,
            this,
            entity => entity.OrganizationId);
        CronusFlowQueryFilters.ApplyOrganizationScope<OrganizationUnitHistoryEntity>(
            modelBuilder,
            this,
            entity => entity.OrganizationId);
        modelBuilder.Entity<ResponsibilityDefinitionEntity>(entity =>
        {
            entity.ToTable("responsibility_definitions");
            entity.HasKey(item => item.ResponsibilityId);
            entity.Property(item => item.ResponsibilityId)
                .HasColumnName("responsibility_id").IsRequired();
            entity.Property(item => item.OrganizationId)
                .HasColumnName("organization_id").IsRequired();
            entity.Property(item => item.Code).HasColumnName("code").IsRequired();
            entity.Property(item => item.Title).HasColumnName("title").IsRequired();
            entity.Property(item => item.Description).HasColumnName("description");
            entity.Property(item => item.Category).HasColumnName("category").IsRequired();
            entity.Property(item => item.Status).HasColumnName("status").IsRequired();
            entity.Property(item => item.SourceTemplateVersionId)
                .HasColumnName("source_template_version_id");
            entity.Property(item => item.SourceTemplateElementKey)
                .HasColumnName("source_template_element_key");
            entity.Property(item => item.CreatedAt)
                .HasColumnName("created_at").HasUtcTimestampConversion().IsRequired();
            entity.Property(item => item.UpdatedAt)
                .HasColumnName("updated_at").HasUtcTimestampConversion().IsRequired();
            entity.Property(item => item.RowVersion)
                .HasColumnName("row_version").IsConcurrencyToken().ValueGeneratedNever();
        });

        modelBuilder.Entity<OrganizationalRoleEntity>(entity =>
        {
            entity.ToTable("organizational_roles");
            entity.HasKey(item => item.OrgRoleId);
            entity.Property(item => item.OrgRoleId)
                .HasColumnName("org_role_id").IsRequired();
            entity.Property(item => item.OrganizationId)
                .HasColumnName("organization_id").IsRequired();
            entity.Property(item => item.Code).HasColumnName("code").IsRequired();
            entity.Property(item => item.Name).HasColumnName("name").IsRequired();
            entity.Property(item => item.Description).HasColumnName("description");
            entity.Property(item => item.ScopeKind).HasColumnName("scope_kind").IsRequired();
            entity.Property(item => item.Status).HasColumnName("status").IsRequired();
            entity.Property(item => item.SourceTemplateVersionId)
                .HasColumnName("source_template_version_id");
            entity.Property(item => item.SourceTemplateElementKey)
                .HasColumnName("source_template_element_key");
            entity.Property(item => item.CreatedAt)
                .HasColumnName("created_at").HasUtcTimestampConversion().IsRequired();
            entity.Property(item => item.UpdatedAt)
                .HasColumnName("updated_at").HasUtcTimestampConversion().IsRequired();
            entity.Property(item => item.RowVersion)
                .HasColumnName("row_version").IsConcurrencyToken().ValueGeneratedNever();
        });

        modelBuilder.Entity<ApprovalAuthorityEntity>(entity =>
        {
            entity.ToTable("approval_authorities");
            entity.HasKey(item => item.AuthorityId);
            entity.Property(item => item.AuthorityId)
                .HasColumnName("authority_id").IsRequired();
            entity.Property(item => item.OrganizationId)
                .HasColumnName("organization_id").IsRequired();
            entity.Property(item => item.AuthorityCode)
                .HasColumnName("authority_code").IsRequired();
            entity.Property(item => item.Title).HasColumnName("title").IsRequired();
            entity.Property(item => item.Description).HasColumnName("description");
            entity.Property(item => item.ActionScope)
                .HasColumnName("action_scope").IsRequired();
            entity.Property(item => item.RequiresHuman)
                .HasColumnName("requires_human").IsRequired();
            entity.Property(item => item.IncludeAncestorUnitScopes)
                .HasColumnName("include_ancestor_unit_scopes").IsRequired();
            entity.Property(item => item.Status).HasColumnName("status").IsRequired();
            entity.Property(item => item.CreatedAt)
                .HasColumnName("created_at").HasUtcTimestampConversion().IsRequired();
            entity.Property(item => item.UpdatedAt)
                .HasColumnName("updated_at").HasUtcTimestampConversion().IsRequired();
            entity.Property(item => item.RowVersion)
                .HasColumnName("row_version").IsConcurrencyToken().ValueGeneratedNever();
        });

        modelBuilder.Entity<OrganizationalRoleAuthorityEntity>(entity =>
        {
            entity.ToTable("organizational_role_authorities");
            entity.HasKey(item => new { item.OrgRoleId, item.AuthorityId });
            entity.Property(item => item.OrgRoleId)
                .HasColumnName("org_role_id").IsRequired();
            entity.Property(item => item.AuthorityId)
                .HasColumnName("authority_id").IsRequired();
            entity.Property(item => item.OrganizationId)
                .HasColumnName("organization_id").IsRequired();
            entity.Property(item => item.ConstraintJson).HasColumnName("constraint_json");
            entity.Property(item => item.CreatedAt)
                .HasColumnName("created_at").HasUtcTimestampConversion().IsRequired();
        });

        modelBuilder.Entity<OrganizationalRoleResponsibilityEntity>(entity =>
        {
            entity.ToTable("organizational_role_responsibilities");
            entity.HasKey(item => new { item.OrgRoleId, item.ResponsibilityId });
            entity.Property(item => item.OrgRoleId)
                .HasColumnName("org_role_id").IsRequired();
            entity.Property(item => item.ResponsibilityId)
                .HasColumnName("responsibility_id").IsRequired();
            entity.Property(item => item.OrganizationId)
                .HasColumnName("organization_id").IsRequired();
            entity.Property(item => item.CreatedAt)
                .HasColumnName("created_at").HasUtcTimestampConversion().IsRequired();
        });

        modelBuilder.Entity<OrganizationalRoleAssignmentEntity>(entity =>
        {
            entity.ToTable("organizational_role_assignments");
            entity.HasKey(item => item.AssignmentId);
            entity.Property(item => item.AssignmentId)
                .HasColumnName("assignment_id").IsRequired();
            entity.Property(item => item.OrganizationId)
                .HasColumnName("organization_id").IsRequired();
            entity.Property(item => item.OrgRoleId)
                .HasColumnName("org_role_id").IsRequired();
            entity.Property(item => item.HolderKind)
                .HasColumnName("holder_kind").IsRequired();
            entity.Property(item => item.HumanMemberId).HasColumnName("human_member_id");
            entity.Property(item => item.AgentId).HasColumnName("agent_id");
            entity.Property(item => item.ScopeKind)
                .HasColumnName("scope_kind").IsRequired();
            entity.Property(item => item.ScopeUnitId).HasColumnName("scope_unit_id");
            entity.Property(item => item.EffectiveFrom)
                .HasColumnName("effective_from").HasConversion(DateConverter).IsRequired();
            entity.Property(item => item.EffectiveTo)
                .HasColumnName("effective_to").HasConversion(NullableDateConverter);
            entity.Property(item => item.Status).HasColumnName("status").IsRequired();
            entity.Property(item => item.AssignedByPrincipalId)
                .HasColumnName("assigned_by_principal_id").IsRequired();
            entity.Property(item => item.Notes).HasColumnName("notes");
            entity.Property(item => item.CreatedAt)
                .HasColumnName("created_at").HasUtcTimestampConversion().IsRequired();
            entity.Property(item => item.UpdatedAt)
                .HasColumnName("updated_at").HasUtcTimestampConversion().IsRequired();
            entity.Property(item => item.RowVersion)
                .HasColumnName("row_version").IsConcurrencyToken().ValueGeneratedNever();
        });

        modelBuilder.Entity<ResponsibilityAssignmentEntity>(entity =>
        {
            entity.ToTable("responsibility_assignments");
            entity.HasKey(item => item.AssignmentId);
            entity.Property(item => item.AssignmentId)
                .HasColumnName("assignment_id").IsRequired();
            entity.Property(item => item.OrganizationId)
                .HasColumnName("organization_id").IsRequired();
            entity.Property(item => item.ResponsibilityId)
                .HasColumnName("responsibility_id").IsRequired();
            entity.Property(item => item.TargetKind)
                .HasColumnName("target_kind").IsRequired();
            entity.Property(item => item.OrgRoleId).HasColumnName("org_role_id");
            entity.Property(item => item.ScopeUnitId).HasColumnName("scope_unit_id");
            entity.Property(item => item.PositionId).HasColumnName("position_id");
            entity.Property(item => item.HumanMemberId).HasColumnName("human_member_id");
            entity.Property(item => item.AgentId).HasColumnName("agent_id");
            entity.Property(item => item.EffectiveFrom)
                .HasColumnName("effective_from").HasConversion(DateConverter).IsRequired();
            entity.Property(item => item.EffectiveTo)
                .HasColumnName("effective_to").HasConversion(NullableDateConverter);
            entity.Property(item => item.Status).HasColumnName("status").IsRequired();
            entity.Property(item => item.Source).HasColumnName("source").IsRequired();
            entity.Property(item => item.CreatedAt)
                .HasColumnName("created_at").HasUtcTimestampConversion().IsRequired();
            entity.Property(item => item.UpdatedAt)
                .HasColumnName("updated_at").HasUtcTimestampConversion().IsRequired();
            entity.Property(item => item.RowVersion)
                .HasColumnName("row_version").IsConcurrencyToken().ValueGeneratedNever();
        });

        CronusFlowQueryFilters.ApplyOrganizationScope<OrganizationRelationshipEntity>(
            modelBuilder,
            this,
            entity => entity.OrganizationId);
        CronusFlowQueryFilters.ApplyOrganizationScope<ResponsibilityDefinitionEntity>(
            modelBuilder, this, entity => entity.OrganizationId);
        CronusFlowQueryFilters.ApplyOrganizationScope<OrganizationalRoleEntity>(
            modelBuilder, this, entity => entity.OrganizationId);
        CronusFlowQueryFilters.ApplyOrganizationScope<ApprovalAuthorityEntity>(
            modelBuilder, this, entity => entity.OrganizationId);
        CronusFlowQueryFilters.ApplyOrganizationScope<OrganizationalRoleAuthorityEntity>(
            modelBuilder, this, entity => entity.OrganizationId);
        CronusFlowQueryFilters.ApplyOrganizationScope<OrganizationalRoleResponsibilityEntity>(
            modelBuilder, this, entity => entity.OrganizationId);
        CronusFlowQueryFilters.ApplyOrganizationScope<OrganizationalRoleAssignmentEntity>(
            modelBuilder, this, entity => entity.OrganizationId);
        CronusFlowQueryFilters.ApplyOrganizationScope<ResponsibilityAssignmentEntity>(
            modelBuilder, this, entity => entity.OrganizationId);

        OrganizationTemplateModel.Configure(modelBuilder);

        base.OnModelCreating(modelBuilder);
    }
}

internal sealed class OrganizationSyncOutboxEntity : IOrganizationScopedEntity
{
    public long Sequence { get; set; }
    public string OutboxId { get; set; } = string.Empty;
    public string OrganizationId { get; set; } = string.Empty;
    public string Direction { get; set; } = string.Empty;
    public string EventType { get; set; } = string.Empty;
    public string State { get; set; } = string.Empty;
    public int Attempts { get; set; }
    public string? LastError { get; set; }
    public DateTimeOffset OccurredAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? ProcessedAt { get; set; }
}

internal sealed class OrganizationEntity : IOrganizationScopedEntity
{
    public string OrganizationId { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string? LegalName { get; set; }
    public string? Description { get; set; }
    public string? OrganizationKind { get; set; }
    public string Status { get; set; } = string.Empty;
    public string? TimeZone { get; set; }
    public string? DefaultLocale { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public int RowVersion { get; set; }
}

internal sealed class OrganizationUnitEntity : IOrganizationScopedEntity
{
    public string UnitId { get; set; } = string.Empty;
    public string OrganizationId { get; set; } = string.Empty;
    public string? ParentUnitId { get; set; }
    public string UnitType { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string NameNormalized { get; set; } = string.Empty;
    public string? Code { get; set; }
    public string? Description { get; set; }
    public string Status { get; set; } = string.Empty;
    public DateOnly EffectiveFrom { get; set; }
    public DateOnly? EffectiveTo { get; set; }
    public string? SourceTemplateVersionId { get; set; }
    public string? SourceTemplateElementKey { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public int RowVersion { get; set; }
}

internal sealed class OrganizationUnitClosureEntity : IOrganizationScopedEntity
{
    public string OrganizationId { get; set; } = string.Empty;
    public string AncestorUnitId { get; set; } = string.Empty;
    public string DescendantUnitId { get; set; } = string.Empty;
    public int Depth { get; set; }
}

internal sealed class OrganizationUnitHistoryEntity : IOrganizationScopedEntity
{
    public string HistoryId { get; set; } = string.Empty;
    public string OrganizationId { get; set; } = string.Empty;
    public string UnitId { get; set; } = string.Empty;
    public DateOnly ValidFrom { get; set; }
    public DateOnly? ValidTo { get; set; }
    public string? ParentUnitId { get; set; }
    public string UnitType { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string? Code { get; set; }
    public string Status { get; set; } = string.Empty;
    public string? ChangeReason { get; set; }
    public string ChangedByPrincipalId { get; set; } = string.Empty;
    public DateTimeOffset RecordedAt { get; set; }
}

internal sealed class OrganizationRelationshipEntity : IOrganizationScopedEntity
{
    public string RelationshipId { get; set; } = string.Empty;
    public string OrganizationId { get; set; } = string.Empty;
    public string TargetOrganizationId { get; set; } = string.Empty;
    public string RelationshipType { get; set; } = string.Empty;
    public DateOnly EffectiveFrom { get; set; }
    public DateOnly? EffectiveTo { get; set; }
    public string Status { get; set; } = string.Empty;
    public string? Notes { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public int RowVersion { get; set; }
}

internal sealed class ResponsibilityDefinitionEntity : IOrganizationScopedEntity
{
    public string ResponsibilityId { get; set; } = string.Empty;
    public string OrganizationId { get; set; } = string.Empty;
    public string Code { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string? Description { get; set; }
    public string Category { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public string? SourceTemplateVersionId { get; set; }
    public string? SourceTemplateElementKey { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public int RowVersion { get; set; }
}

internal sealed class OrganizationalRoleEntity : IOrganizationScopedEntity
{
    public string OrgRoleId { get; set; } = string.Empty;
    public string OrganizationId { get; set; } = string.Empty;
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public string ScopeKind { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public string? SourceTemplateVersionId { get; set; }
    public string? SourceTemplateElementKey { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public int RowVersion { get; set; }
}

internal sealed class ApprovalAuthorityEntity : IOrganizationScopedEntity
{
    public string AuthorityId { get; set; } = string.Empty;
    public string OrganizationId { get; set; } = string.Empty;
    public string AuthorityCode { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string? Description { get; set; }
    public string ActionScope { get; set; } = string.Empty;
    public bool RequiresHuman { get; set; }
    public bool IncludeAncestorUnitScopes { get; set; }
    public string Status { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public int RowVersion { get; set; }
}

internal sealed class OrganizationalRoleAuthorityEntity : IOrganizationScopedEntity
{
    public string OrgRoleId { get; set; } = string.Empty;
    public string AuthorityId { get; set; } = string.Empty;
    public string OrganizationId { get; set; } = string.Empty;
    public string? ConstraintJson { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

internal sealed class OrganizationalRoleResponsibilityEntity : IOrganizationScopedEntity
{
    public string OrgRoleId { get; set; } = string.Empty;
    public string ResponsibilityId { get; set; } = string.Empty;
    public string OrganizationId { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; }
}

internal sealed class OrganizationalRoleAssignmentEntity : IOrganizationScopedEntity
{
    public string AssignmentId { get; set; } = string.Empty;
    public string OrganizationId { get; set; } = string.Empty;
    public string OrgRoleId { get; set; } = string.Empty;
    public string HolderKind { get; set; } = string.Empty;
    public string? HumanMemberId { get; set; }
    public string? AgentId { get; set; }
    public string ScopeKind { get; set; } = string.Empty;
    public string? ScopeUnitId { get; set; }
    public DateOnly EffectiveFrom { get; set; }
    public DateOnly? EffectiveTo { get; set; }
    public string Status { get; set; } = string.Empty;
    public string AssignedByPrincipalId { get; set; } = string.Empty;
    public string? Notes { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public int RowVersion { get; set; }
}

internal sealed class ResponsibilityAssignmentEntity : IOrganizationScopedEntity
{
    public string AssignmentId { get; set; } = string.Empty;
    public string OrganizationId { get; set; } = string.Empty;
    public string ResponsibilityId { get; set; } = string.Empty;
    public string TargetKind { get; set; } = string.Empty;
    public string? OrgRoleId { get; set; }
    public string? ScopeUnitId { get; set; }
    public string? PositionId { get; set; }
    public string? HumanMemberId { get; set; }
    public string? AgentId { get; set; }
    public DateOnly EffectiveFrom { get; set; }
    public DateOnly? EffectiveTo { get; set; }
    public string Status { get; set; } = string.Empty;
    public string Source { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public int RowVersion { get; set; }
}
