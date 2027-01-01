using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace CronusFlow.Organization.Data;

internal static class OrganizationTemplateModel
{
    internal static void Configure(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<OrganizationTemplateEntity>();
        modelBuilder.Entity<OrganizationTemplateVersionEntity>();
        modelBuilder.Entity<TemplateUnitDefinitionEntity>();
        modelBuilder.Entity<TemplateJobDefinitionEntity>();
        modelBuilder.Entity<TemplateJobDefinitionDutyEntity>()
            .HasKey(item => new { item.TemplateJobDefId, item.SortOrder });
        modelBuilder.Entity<TemplatePositionDefinitionEntity>();
        modelBuilder.Entity<TemplateRoleDefinitionEntity>();
        modelBuilder.Entity<TemplateRoleAuthorityEntity>()
            .HasKey(item => new { item.TemplateRoleDefId, item.AuthorityCode });
        modelBuilder.Entity<TemplateResponsibilityDefinitionEntity>();
        modelBuilder.Entity<TemplateUnitResponsibilityEntity>()
            .HasKey(item => new { item.TemplateUnitDefId, item.TemplateResponsibilityDefId });
        modelBuilder.Entity<TemplatePositionResponsibilityEntity>()
            .HasKey(item => new { item.TemplatePositionDefId, item.TemplateResponsibilityDefId });
        modelBuilder.Entity<TemplateRoleResponsibilityEntity>()
            .HasKey(item => new { item.TemplateRoleDefId, item.TemplateResponsibilityDefId });
        modelBuilder.Entity<TemplateWorkforceRequirementEntity>()
            .HasKey(item => new { item.TemplateVersionId, item.RequirementId });
        modelBuilder.Entity<TemplatePolicyAssociationEntity>();
        modelBuilder.Entity<TemplateWorkflowAssociationEntity>();
        modelBuilder.Entity<TemplateScheduleExpectationEntity>();
        modelBuilder.Entity<OrganizationTemplateAdoptionEntity>();
        modelBuilder.Entity<TemplateInstantiationEntity>();
        modelBuilder.Entity<TemplateUpdateProposalEntity>();
    }
}

[Table("organization_templates")]
internal sealed class OrganizationTemplateEntity
{
    [Key]
    [Column("template_id")]
    public string TemplateId { get; set; } = string.Empty;

    [Column("owner_organization_id")]
    public string? OwnerOrganizationId { get; set; }

    [Column("key")]
    public string Key { get; set; } = string.Empty;

    [Column("name")]
    public string Name { get; set; } = string.Empty;

    [Column("description")]
    public string? Description { get; set; }

    [Column("visibility")]
    public string Visibility { get; set; } = string.Empty;

    [Column("status")]
    public string Status { get; set; } = string.Empty;

    [Column("latest_published_version_no")]
    public int LatestPublishedVersionNo { get; set; }

    [Column("created_at")]
    public DateTimeOffset CreatedAt { get; set; }

    [Column("updated_at")]
    public DateTimeOffset UpdatedAt { get; set; }

    [Column("row_version")]
    public int RowVersion { get; set; }
}

[Table("organization_template_versions")]
internal sealed class OrganizationTemplateVersionEntity
{
    [Key]
    [Column("template_version_id")]
    public string TemplateVersionId { get; set; } = string.Empty;

    [Column("template_id")]
    public string TemplateId { get; set; } = string.Empty;

    [Column("version_no")]
    public int VersionNo { get; set; }

    [Column("status")]
    public string Status { get; set; } = string.Empty;

    [Column("changelog")]
    public string? Changelog { get; set; }

    [Column("content_hash")]
    public string? ContentHash { get; set; }

    [Column("published_at")]
    public DateTimeOffset? PublishedAt { get; set; }

    [Column("published_by_principal_id")]
    public string? PublishedByPrincipalId { get; set; }

    [Column("created_at")]
    public DateTimeOffset CreatedAt { get; set; }

    [Column("row_version")]
    public int RowVersion { get; set; }
}

[Table("template_unit_definitions")]
internal sealed class TemplateUnitDefinitionEntity
{
    [Key]
    [Column("template_unit_def_id")]
    public string TemplateUnitDefId { get; set; } = string.Empty;

    [Column("template_version_id")]
    public string TemplateVersionId { get; set; } = string.Empty;

    [Column("parent_template_unit_def_id")]
    public string? ParentTemplateUnitDefId { get; set; }

    [Column("element_key")]
    public string ElementKey { get; set; } = string.Empty;

    [Column("name")]
    public string Name { get; set; } = string.Empty;

    [Column("unit_type")]
    public string UnitType { get; set; } = string.Empty;

    [Column("sort_order")]
    public int SortOrder { get; set; }

    [Column("is_required")]
    public bool IsRequired { get; set; }
}

[Table("template_job_definitions")]
internal sealed class TemplateJobDefinitionEntity
{
    [Key]
    [Column("template_job_def_id")]
    public string TemplateJobDefId { get; set; } = string.Empty;

    [Column("template_version_id")]
    public string TemplateVersionId { get; set; } = string.Empty;

    [Column("element_key")]
    public string ElementKey { get; set; } = string.Empty;

    [Column("title")]
    public string Title { get; set; } = string.Empty;

    [Column("level")]
    public string? Level { get; set; }

    [Column("summary")]
    public string? Summary { get; set; }

    [Column("qualifications")]
    public string? Qualifications { get; set; }
}

[Table("template_job_definition_duties")]
internal sealed class TemplateJobDefinitionDutyEntity
{
    [Column("template_job_def_id")]
    public string TemplateJobDefId { get; set; } = string.Empty;

    [Column("template_version_id")]
    public string TemplateVersionId { get; set; } = string.Empty;

    [Column("sort_order")]
    public int SortOrder { get; set; }

    [Column("description")]
    public string Description { get; set; } = string.Empty;
}

[Table("template_position_definitions")]
internal sealed class TemplatePositionDefinitionEntity
{
    [Key]
    [Column("template_position_def_id")]
    public string TemplatePositionDefId { get; set; } = string.Empty;

    [Column("template_version_id")]
    public string TemplateVersionId { get; set; } = string.Empty;

    [Column("template_unit_def_id")]
    public string TemplateUnitDefId { get; set; } = string.Empty;

    [Column("template_job_def_id")]
    public string TemplateJobDefId { get; set; } = string.Empty;

    [Column("element_key")]
    public string ElementKey { get; set; } = string.Empty;

    [Column("title_override")]
    public string? TitleOverride { get; set; }

    [Column("headcount")]
    public int Headcount { get; set; }

    [Column("reports_to_template_position_def_id")]
    public string? ReportsToTemplatePositionDefId { get; set; }

    [Column("is_required")]
    public bool IsRequired { get; set; }
}

[Table("template_role_definitions")]
internal sealed class TemplateRoleDefinitionEntity
{
    [Key]
    [Column("template_role_def_id")]
    public string TemplateRoleDefId { get; set; } = string.Empty;

    [Column("template_version_id")]
    public string TemplateVersionId { get; set; } = string.Empty;

    [Column("element_key")]
    public string ElementKey { get; set; } = string.Empty;

    [Column("name")]
    public string Name { get; set; } = string.Empty;

    [Column("scope_kind")]
    public string ScopeKind { get; set; } = string.Empty;

    [Column("description")]
    public string? Description { get; set; }
}

[Table("template_role_authorities")]
internal sealed class TemplateRoleAuthorityEntity
{
    [Column("template_role_def_id")]
    public string TemplateRoleDefId { get; set; } = string.Empty;

    [Column("template_version_id")]
    public string TemplateVersionId { get; set; } = string.Empty;

    [Column("authority_code")]
    public string AuthorityCode { get; set; } = string.Empty;

    [Column("constraint_json")]
    public string? ConstraintJson { get; set; }
}

[Table("template_responsibility_definitions")]
internal sealed class TemplateResponsibilityDefinitionEntity
{
    [Key]
    [Column("template_responsibility_def_id")]
    public string TemplateResponsibilityDefId { get; set; } = string.Empty;

    [Column("template_version_id")]
    public string TemplateVersionId { get; set; } = string.Empty;

    [Column("element_key")]
    public string ElementKey { get; set; } = string.Empty;

    [Column("title")]
    public string Title { get; set; } = string.Empty;

    [Column("description")]
    public string? Description { get; set; }

    [Column("category")]
    public string Category { get; set; } = string.Empty;
}

[Table("template_unit_responsibilities")]
internal sealed class TemplateUnitResponsibilityEntity
{
    [Column("template_version_id")]
    public string TemplateVersionId { get; set; } = string.Empty;

    [Column("template_unit_def_id")]
    public string TemplateUnitDefId { get; set; } = string.Empty;

    [Column("template_responsibility_def_id")]
    public string TemplateResponsibilityDefId { get; set; } = string.Empty;
}

[Table("template_position_responsibilities")]
internal sealed class TemplatePositionResponsibilityEntity
{
    [Column("template_version_id")]
    public string TemplateVersionId { get; set; } = string.Empty;

    [Column("template_position_def_id")]
    public string TemplatePositionDefId { get; set; } = string.Empty;

    [Column("template_responsibility_def_id")]
    public string TemplateResponsibilityDefId { get; set; } = string.Empty;
}

[Table("template_role_responsibilities")]
internal sealed class TemplateRoleResponsibilityEntity
{
    [Column("template_version_id")]
    public string TemplateVersionId { get; set; } = string.Empty;

    [Column("template_role_def_id")]
    public string TemplateRoleDefId { get; set; } = string.Empty;

    [Column("template_responsibility_def_id")]
    public string TemplateResponsibilityDefId { get; set; } = string.Empty;
}

[Table("template_workforce_requirements")]
internal sealed class TemplateWorkforceRequirementEntity
{
    [Column("requirement_id")]
    public string RequirementId { get; set; } = string.Empty;

    [Column("template_version_id")]
    public string TemplateVersionId { get; set; } = string.Empty;

    [Column("target_template_position_def_id")]
    public string TargetTemplatePositionDefId { get; set; } = string.Empty;

    [Column("holder_kind")]
    public string HolderKind { get; set; } = string.Empty;

    [Column("min_count")]
    public int MinCount { get; set; }

    [Column("max_count")]
    public int? MaxCount { get; set; }

    [Column("capability_or_qualification")]
    public string? CapabilityOrQualification { get; set; }
}

[Table("template_policy_associations")]
internal sealed class TemplatePolicyAssociationEntity
{
    [Key]
    [Column("association_id")]
    public string AssociationId { get; set; } = string.Empty;

    [Column("template_version_id")]
    public string TemplateVersionId { get; set; } = string.Empty;

    [Column("policy_key")]
    public string PolicyKey { get; set; } = string.Empty;

    [Column("target_template_unit_def_id")]
    public string? TargetTemplateUnitDefId { get; set; }

    [Column("target_template_role_def_id")]
    public string? TargetTemplateRoleDefId { get; set; }
}

[Table("template_workflow_associations")]
internal sealed class TemplateWorkflowAssociationEntity
{
    [Key]
    [Column("association_id")]
    public string AssociationId { get; set; } = string.Empty;

    [Column("template_version_id")]
    public string TemplateVersionId { get; set; } = string.Empty;

    [Column("workflow_package_key")]
    public string WorkflowPackageKey { get; set; } = string.Empty;

    [Column("target_template_unit_def_id")]
    public string? TargetTemplateUnitDefId { get; set; }

    [Column("target_template_position_def_id")]
    public string? TargetTemplatePositionDefId { get; set; }

    [Column("target_template_role_def_id")]
    public string? TargetTemplateRoleDefId { get; set; }
}

[Table("template_schedule_expectations")]
internal sealed class TemplateScheduleExpectationEntity
{
    [Key]
    [Column("expectation_id")]
    public string ExpectationId { get; set; } = string.Empty;

    [Column("template_version_id")]
    public string TemplateVersionId { get; set; } = string.Empty;

    [Column("target_template_unit_def_id")]
    public string? TargetTemplateUnitDefId { get; set; }

    [Column("target_template_position_def_id")]
    public string? TargetTemplatePositionDefId { get; set; }

    [Column("target_template_role_def_id")]
    public string? TargetTemplateRoleDefId { get; set; }

    [Column("schedule_kind")]
    public string ScheduleKind { get; set; } = string.Empty;

    [Column("cadence")]
    public string Cadence { get; set; } = string.Empty;

    [Column("description")]
    public string? Description { get; set; }

    [Column("reporting_expectation")]
    public string? ReportingExpectation { get; set; }
}

[Table("organization_template_adoptions")]
internal sealed class OrganizationTemplateAdoptionEntity
{
    [Key]
    [Column("adoption_id")]
    public string AdoptionId { get; set; } = string.Empty;

    [Column("organization_id")]
    public string OrganizationId { get; set; } = string.Empty;

    [Column("template_version_id")]
    public string TemplateVersionId { get; set; } = string.Empty;

    [Column("template_id")]
    public string TemplateId { get; set; } = string.Empty;

    [Column("adopted_at")]
    public DateTimeOffset AdoptedAt { get; set; }

    [Column("adopted_by_principal_id")]
    public string AdoptedByPrincipalId { get; set; } = string.Empty;

    [Column("status")]
    public string Status { get; set; } = string.Empty;

    [Column("row_version")]
    public int RowVersion { get; set; }
}

[Table("template_instantiations")]
internal sealed class TemplateInstantiationEntity
{
    [Key]
    [Column("instantiation_id")]
    public string InstantiationId { get; set; } = string.Empty;

    [Column("organization_id")]
    public string OrganizationId { get; set; } = string.Empty;

    [Column("adoption_id")]
    public string? AdoptionId { get; set; }

    [Column("template_version_id")]
    public string TemplateVersionId { get; set; } = string.Empty;

    [Column("mode")]
    public string Mode { get; set; } = string.Empty;

    [Column("started_at")]
    public DateTimeOffset StartedAt { get; set; }

    [Column("completed_at")]
    public DateTimeOffset? CompletedAt { get; set; }

    [Column("status")]
    public string Status { get; set; } = string.Empty;

    [Column("summary_json")]
    public string? SummaryJson { get; set; }

    [Column("actor_principal_id")]
    public string ActorPrincipalId { get; set; } = string.Empty;
}

[Table("template_update_proposals")]
internal sealed class TemplateUpdateProposalEntity
{
    [Key]
    [Column("proposal_id")]
    public string ProposalId { get; set; } = string.Empty;

    [Column("organization_id")]
    public string OrganizationId { get; set; } = string.Empty;

    [Column("adoption_id")]
    public string AdoptionId { get; set; } = string.Empty;

    [Column("from_version_id")]
    public string FromVersionId { get; set; } = string.Empty;

    [Column("to_version_id")]
    public string ToVersionId { get; set; } = string.Empty;

    [Column("status")]
    public string Status { get; set; } = string.Empty;

    [Column("diff_summary_json")]
    public string? DiffSummaryJson { get; set; }

    [Column("created_by_principal_id")]
    public string CreatedByPrincipalId { get; set; } = string.Empty;

    [Column("approved_by_principal_id")]
    public string? ApprovedByPrincipalId { get; set; }

    [Column("created_at")]
    public DateTimeOffset CreatedAt { get; set; }

    [Column("decided_at")]
    public DateTimeOffset? DecidedAt { get; set; }

    [Column("row_version")]
    public int RowVersion { get; set; }
}
