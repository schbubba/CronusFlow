namespace CronusFlow.Organization;

public sealed record OrganizationTemplateValidationError(
    string Field,
    string Message,
    string? ElementKey = null);

public sealed class OrganizationTemplateValidationException : OrganizationException
{
    public OrganizationTemplateValidationException(
        IReadOnlyList<OrganizationTemplateValidationError> errors,
        string message = "The organization template content is invalid.")
        : base(400, OrganizationTemplateErrorCodes.ValidationFailed, message)
    {
        Errors = errors ?? [];
    }

    public IReadOnlyList<OrganizationTemplateValidationError> Errors { get; }
}

public sealed record OrganizationTemplateRecord(
    string TemplateId,
    string? OwnerOrganizationId,
    string Key,
    string Name,
    string? Description,
    string Visibility,
    string Status,
    int LatestPublishedVersionNo,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    int RowVersion);

public sealed record OrganizationTemplateCreate(
    string? OwnerOrganizationId,
    string Key,
    string Name,
    string? Description,
    string Visibility,
    string ActorPrincipalId);

public sealed record OrganizationTemplateVersionRecord(
    string TemplateVersionId,
    string TemplateId,
    int VersionNo,
    string Status,
    string? Changelog,
    string? ContentHash,
    DateTimeOffset? PublishedAt,
    string? PublishedByPrincipalId,
    DateTimeOffset CreatedAt,
    int RowVersion);

public sealed record OrganizationTemplateCreateVersion(
    string TemplateId,
    string? Changelog,
    string ActorPrincipalId);

public sealed record OrganizationTemplateDraftFromPublished(
    string TemplateVersionId,
    string? Changelog,
    string ActorPrincipalId);

public sealed record OrganizationTemplateDraftUpdate(
    string TemplateVersionId,
    OrganizationTemplateContent Content,
    string ActorPrincipalId);

public sealed record OrganizationTemplatePublish(
    string TemplateVersionId,
    string ActorPrincipalId);

public sealed record OrganizationTemplateVersionDelete(
    string TemplateVersionId,
    int ExpectedRowVersion,
    string ActorPrincipalId);

public sealed record OrganizationTemplateDeprecate(
    string TemplateId,
    int ExpectedRowVersion,
    string ActorPrincipalId);

public sealed record OrganizationTemplateReferenceContext(
    string? OwnerOrganizationId,
    string? TargetOrganizationId);

public sealed record OrganizationTemplateValidationResult(
    bool Valid,
    string ContentHash,
    IReadOnlyList<OrganizationTemplateValidationError> Errors);

public sealed record OrganizationTemplateExportDocument(
    string FormatVersion,
    string TemplateId,
    string? OwnerOrganizationId,
    string Key,
    string Name,
    string? Description,
    string Visibility,
    int VersionNo,
    string? Changelog,
    string ContentHash,
    OrganizationTemplateContent Content);

public sealed record OrganizationTemplateImport(
    string? OwnerOrganizationId,
    string TemplateId,
    string Key,
    string Name,
    string? Description,
    string Visibility,
    int VersionNo,
    string? Changelog,
    string ContentHash,
    OrganizationTemplateContent Content,
    string ActorPrincipalId);

public sealed record TemplateJobDuty(int SortOrder, string Description);

public sealed record TemplateUnitDefinition(
    string ElementKey,
    string? ParentElementKey,
    string Name,
    string UnitType,
    int SortOrder,
    bool IsRequired);

public sealed record TemplateJobDefinition(
    string ElementKey,
    string Title,
    string? Level,
    string? Summary,
    string? Qualifications,
    IReadOnlyList<TemplateJobDuty> Duties);

public sealed record TemplatePositionDefinition(
    string ElementKey,
    string UnitElementKey,
    string JobElementKey,
    string? TitleOverride,
    int Headcount,
    string? ReportsToElementKey,
    bool IsRequired);

public sealed record TemplateRoleAuthority(
    string AuthorityCode,
    string? ConstraintJson);

public sealed record TemplateRoleDefinition(
    string ElementKey,
    string Name,
    string ScopeKind,
    string? Description,
    IReadOnlyList<TemplateRoleAuthority> Authorities);

public sealed record TemplateResponsibilityDefinition(
    string ElementKey,
    string Title,
    string? Description,
    string Category);

public sealed record TemplateUnitResponsibilityLink(
    string UnitElementKey,
    string ResponsibilityElementKey);

public sealed record TemplatePositionResponsibilityLink(
    string PositionElementKey,
    string ResponsibilityElementKey);

public sealed record TemplateRoleResponsibilityLink(
    string RoleElementKey,
    string ResponsibilityElementKey);

public sealed record TemplateWorkforceRequirement(
    string RequirementId,
    string PositionElementKey,
    string HolderKind,
    int MinCount,
    int? MaxCount,
    string? CapabilityOrQualification);

public sealed record TemplatePolicyAssociation(
    string PolicyKey,
    string? UnitElementKey,
    string? RoleElementKey);

public sealed record TemplateWorkflowAssociation(
    string WorkflowPackageKey,
    string? UnitElementKey,
    string? PositionElementKey,
    string? RoleElementKey);

public sealed record TemplateScheduleExpectation(
    string ScheduleKind,
    string Cadence,
    string? Description,
    string? ReportingExpectation,
    string? UnitElementKey,
    string? PositionElementKey,
    string? RoleElementKey);

public sealed record OrganizationTemplateContent(
    IReadOnlyList<TemplateUnitDefinition> Units,
    IReadOnlyList<TemplateJobDefinition> Jobs,
    IReadOnlyList<TemplatePositionDefinition> Positions,
    IReadOnlyList<TemplateRoleDefinition> Roles,
    IReadOnlyList<TemplateResponsibilityDefinition> Responsibilities,
    IReadOnlyList<TemplateUnitResponsibilityLink> UnitResponsibilities,
    IReadOnlyList<TemplatePositionResponsibilityLink> PositionResponsibilities,
    IReadOnlyList<TemplateRoleResponsibilityLink> RoleResponsibilities,
    IReadOnlyList<TemplateWorkforceRequirement> WorkforceRequirements,
    IReadOnlyList<TemplatePolicyAssociation> PolicyAssociations,
    IReadOnlyList<TemplateWorkflowAssociation> WorkflowAssociations,
    IReadOnlyList<TemplateScheduleExpectation> ScheduleExpectations)
{
    public static OrganizationTemplateContent Empty { get; } = new(
        [], [], [], [], [], [], [], [], [], [], [], []);
}

public sealed record OrganizationTemplateAdoptionRecord(
    string AdoptionId,
    string OrganizationId,
    string TemplateVersionId,
    string TemplateId,
    DateTimeOffset AdoptedAt,
    string AdoptedByPrincipalId,
    string Status,
    int RowVersion);

public sealed record TemplateAdoptionCreate(
    string OrganizationId,
    string TemplateVersionId,
    string ActorPrincipalId);

public sealed record TemplateAdoptionWithdraw(
    string OrganizationId,
    string AdoptionId,
    int ExpectedRowVersion,
    string ActorPrincipalId);

public sealed record TemplateInstantiationRecord(
    string InstantiationId,
    string OrganizationId,
    string? AdoptionId,
    string TemplateVersionId,
    string Mode,
    DateTimeOffset StartedAt,
    DateTimeOffset? CompletedAt,
    string Status,
    string? SummaryJson,
    string ActorPrincipalId);

public sealed record TemplateInstantiationRequest(
    string OrganizationId,
    string TemplateVersionId,
    string? AdoptionId,
    string Mode,
    DateOnly EffectiveFrom,
    string ActorPrincipalId);

public sealed record TemplateInstantiationConflict(
    string Kind,
    string ElementKey,
    string Message);

public sealed record TemplateInstantiationPlanItem(
    string Kind,
    string ElementKey,
    string Action,
    string? ExistingRecordId,
    string? Message);

public sealed record TemplateInstantiationPreview(
    string InstantiationId,
    string OrganizationId,
    string TemplateVersionId,
    string Mode,
    IReadOnlyList<TemplateInstantiationPlanItem> Planned,
    IReadOnlyList<TemplateInstantiationConflict> Conflicts)
{
    public bool CanApply => Conflicts.Count == 0;
}

public sealed record TemplateCreatedRecord(
    string Kind,
    string ElementKey,
    string RecordId);

public sealed record TemplateStaffingNeed(
    string RequirementId,
    string PositionElementKey,
    string HolderKind,
    int MinCount,
    int? MaxCount,
    string? CapabilityOrQualification);

public sealed record TemplateInstantiationResult(
    TemplateInstantiationRecord Instantiation,
    IReadOnlyList<TemplateCreatedRecord> Created,
    IReadOnlyList<TemplateStaffingNeed> StaffingNeeds);

public sealed record TemplateProvisionedRecord(
    string Kind,
    string ElementKey,
    string RecordId,
    string? RelatedRecordId = null);

public sealed record TemplateJobProvisionRequest(
    string ElementKey,
    string Code,
    string Title,
    string? Level,
    string? Summary,
    string? Qualifications,
    IReadOnlyList<string> Duties,
    DateOnly EffectiveFrom);

public sealed record TemplatePositionProvisionRequest(
    string ElementKey,
    string Code,
    string? TitleOverride,
    int Headcount,
    string UnitId,
    string JobDefinitionId,
    string JobVersionId,
    DateOnly EffectiveFrom);

public sealed record TemplateJobProvisionResult(
    string ElementKey,
    string JobDefinitionId,
    string JobVersionId);

public sealed record TemplatePositionProvisionResult(
    string ElementKey,
    string PositionId);

/// <summary>
/// Host-provided workforce target used by template instantiation so the
/// Organization module never references Workforce directly.
/// </summary>
public interface IOrganizationTemplateWorkforceTarget
{
    Task<IReadOnlyList<TemplateProvisionedRecord>> ListProvisionedAsync(
        string organizationId,
        string? templateVersionId,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<string>> ListJobDefinitionCodesAsync(
        string organizationId,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<string>> ListOpenPositionCodesAsync(
        string organizationId,
        CancellationToken cancellationToken);

    Task<TemplateJobProvisionResult> CreateJobAsync(
        string organizationId,
        string templateVersionId,
        TemplateJobProvisionRequest request,
        string actorPrincipalId,
        CancellationToken cancellationToken);

    Task<TemplateJobProvisionResult> CreateJobVersionAsync(
        string organizationId,
        string templateVersionId,
        string jobDefinitionId,
        TemplateJobProvisionRequest request,
        string actorPrincipalId,
        CancellationToken cancellationToken);

    Task<TemplatePositionProvisionResult> CreatePositionAsync(
        string organizationId,
        string templateVersionId,
        TemplatePositionProvisionRequest request,
        string actorPrincipalId,
        CancellationToken cancellationToken);

    Task<TemplatePositionProvisionResult> UpdatePositionAsync(
        string organizationId,
        string templateVersionId,
        string elementKey,
        string positionId,
        string unitId,
        string jobDefinitionId,
        string jobVersionId,
        string? titleOverride,
        int headcount,
        DateOnly effectiveFrom,
        string actorPrincipalId,
        CancellationToken cancellationToken);

    Task AddPositionReportingAsync(
        string organizationId,
        string positionId,
        string reportsToPositionId,
        string relationshipType,
        DateOnly effectiveFrom,
        string actorPrincipalId,
        CancellationToken cancellationToken);

    Task CompensateAsync(
        string organizationId,
        IReadOnlyList<TemplateProvisionedRecord> created,
        string actorPrincipalId,
        CancellationToken cancellationToken);
}

/// <summary>
/// Host-provided catalog check for workflow package keys and authority codes.
/// </summary>
public interface IOrganizationTemplateReferenceDirectory
{
    Task<bool> WorkflowPackageExistsAsync(
        string? organizationId,
        string workflowPackageKey,
        CancellationToken cancellationToken);

    Task<bool> AuthorityCodeExistsAsync(
        string? organizationId,
        string authorityCode,
        CancellationToken cancellationToken);
}

public sealed record TemplateUpdateProposalRecord(
    string ProposalId,
    string OrganizationId,
    string AdoptionId,
    string FromVersionId,
    string ToVersionId,
    string Status,
    string? DiffSummaryJson,
    string CreatedByPrincipalId,
    string? ApprovedByPrincipalId,
    DateTimeOffset CreatedAt,
    DateTimeOffset? DecidedAt,
    int RowVersion);

public sealed record TemplateUpdateProposalCreate(
    string OrganizationId,
    string AdoptionId,
    string ToVersionId,
    string ActorPrincipalId);

public sealed record TemplateUpdateProposalDecision(
    string OrganizationId,
    string ProposalId,
    int ExpectedRowVersion,
    string ActorPrincipalId);

public sealed record TemplateDiffEntry(
    string Kind,
    string ElementKey,
    string Change,
    string Field,
    string? Before,
    string? After);

public sealed record TemplateUpdateProposalPreview(
    TemplateUpdateProposalRecord Proposal,
    IReadOnlyList<TemplateDiffEntry> Diff);

public sealed record TemplateUpdateProposalApplyResult(
    TemplateUpdateProposalRecord Proposal,
    TemplateInstantiationResult Instantiation,
    IReadOnlyList<TemplateDiffEntry> AppliedDiff);

public interface IOrganizationTemplateRepository
{
    Task<OrganizationTemplateRecord> CreateTemplateAsync(
        OrganizationTemplateRecord record,
        CancellationToken cancellationToken);

    Task<OrganizationTemplateRecord?> GetTemplateAsync(
        string templateId,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<OrganizationTemplateRecord>> ListTemplatesAsync(
        string? ownerOrganizationId,
        bool includePlatform,
        CancellationToken cancellationToken);

    Task<OrganizationTemplateRecord?> UpdateTemplateStatusAsync(
        string templateId,
        string status,
        DateTimeOffset updatedAt,
        int expectedRowVersion,
        CancellationToken cancellationToken);

    Task UpdateTemplateLatestVersionAsync(
        string templateId,
        int versionNo,
        DateTimeOffset updatedAt,
        CancellationToken cancellationToken);

    Task<OrganizationTemplateVersionRecord> CreateVersionAsync(
        OrganizationTemplateVersionRecord record,
        CancellationToken cancellationToken);

    Task<OrganizationTemplateVersionRecord?> GetVersionAsync(
        string templateVersionId,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<OrganizationTemplateVersionRecord>> ListVersionsAsync(
        string templateId,
        CancellationToken cancellationToken);

    Task<OrganizationTemplateVersionRecord?> PublishVersionAsync(
        string templateVersionId,
        string contentHash,
        DateTimeOffset publishedAt,
        string principalId,
        int expectedRowVersion,
        CancellationToken cancellationToken);

    Task<OrganizationTemplateVersionRecord?> DeleteDraftVersionAsync(
        string templateVersionId,
        int expectedRowVersion,
        CancellationToken cancellationToken);

    Task<OrganizationTemplateContent> GetContentAsync(
        string templateVersionId,
        CancellationToken cancellationToken);

    Task ReplaceDraftContentAsync(
        string templateVersionId,
        OrganizationTemplateContent content,
        CancellationToken cancellationToken);

    Task<OrganizationTemplateAdoptionRecord> CreateAdoptionAsync(
        OrganizationTemplateAdoptionRecord record,
        CancellationToken cancellationToken);

    Task<OrganizationTemplateAdoptionRecord?> GetAdoptionAsync(
        string organizationId,
        string adoptionId,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<OrganizationTemplateAdoptionRecord>> ListAdoptionsAsync(
        string organizationId,
        CancellationToken cancellationToken);

    Task<OrganizationTemplateAdoptionRecord?> WithdrawAdoptionAsync(
        string organizationId,
        string adoptionId,
        int expectedRowVersion,
        DateTimeOffset updatedAt,
        CancellationToken cancellationToken);

    Task<OrganizationTemplateAdoptionRecord?> SupersedeAdoptionAsync(
        string organizationId,
        string adoptionId,
        DateTimeOffset updatedAt,
        CancellationToken cancellationToken);

    Task<TemplateInstantiationRecord> CreateInstantiationAsync(
        TemplateInstantiationRecord record,
        CancellationToken cancellationToken);

    Task<TemplateInstantiationRecord?> GetInstantiationAsync(
        string organizationId,
        string instantiationId,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<TemplateInstantiationRecord>> ListInstantiationsAsync(
        string organizationId,
        string? templateVersionId,
        CancellationToken cancellationToken);

    Task<TemplateInstantiationRecord?> UpdateInstantiationAsync(
        string organizationId,
        string instantiationId,
        string status,
        DateTimeOffset? completedAt,
        string? summaryJson,
        CancellationToken cancellationToken,
        string? adoptionId = null);

    Task<bool> HasAppliedInstantiationAsync(
        string organizationId,
        string templateVersionId,
        CancellationToken cancellationToken);

    Task<TemplateUpdateProposalRecord> CreateProposalAsync(
        TemplateUpdateProposalRecord record,
        CancellationToken cancellationToken);

    Task<TemplateUpdateProposalRecord?> GetProposalAsync(
        string organizationId,
        string proposalId,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<TemplateUpdateProposalRecord>> ListProposalsAsync(
        string organizationId,
        CancellationToken cancellationToken);

    Task<TemplateUpdateProposalRecord?> UpdateProposalAsync(
        string organizationId,
        string proposalId,
        string status,
        string? diffSummaryJson,
        string? approvedByPrincipalId,
        DateTimeOffset? decidedAt,
        int expectedRowVersion,
        CancellationToken cancellationToken);
}

public interface IOrganizationTemplateService
{
    Task<OrganizationTemplateRecord> CreateTemplateAsync(
        OrganizationTemplateCreate create,
        CancellationToken cancellationToken);

    Task<OrganizationTemplateRecord?> GetTemplateAsync(
        string templateId,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<OrganizationTemplateRecord>> ListTemplatesAsync(
        string? ownerOrganizationId,
        bool includePlatform,
        CancellationToken cancellationToken);

    Task<OrganizationTemplateVersionRecord> CreateVersionAsync(
        OrganizationTemplateCreateVersion create,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<OrganizationTemplateVersionRecord>> ListVersionsAsync(
        string templateId,
        CancellationToken cancellationToken);

    Task<OrganizationTemplateVersionRecord?> GetVersionAsync(
        string templateVersionId,
        CancellationToken cancellationToken);

    Task<OrganizationTemplateContent> GetContentAsync(
        string templateVersionId,
        CancellationToken cancellationToken);

    Task<OrganizationTemplateVersionRecord> UpdateDraftContentAsync(
        OrganizationTemplateDraftUpdate update,
        CancellationToken cancellationToken);

    Task<OrganizationTemplateValidationResult> ValidateVersionAsync(
        string templateVersionId,
        string? targetOrganizationId,
        CancellationToken cancellationToken);

    Task<OrganizationTemplateVersionRecord> PublishVersionAsync(
        OrganizationTemplatePublish publish,
        CancellationToken cancellationToken);

    Task<OrganizationTemplateVersionRecord> CreateDraftFromPublishedAsync(
        OrganizationTemplateDraftFromPublished create,
        CancellationToken cancellationToken);

    Task DeleteDraftVersionAsync(
        OrganizationTemplateVersionDelete delete,
        CancellationToken cancellationToken);

    Task<OrganizationTemplateRecord> DeprecateTemplateAsync(
        OrganizationTemplateDeprecate deprecate,
        CancellationToken cancellationToken);

    Task<OrganizationTemplateExportDocument> ExportVersionAsync(
        string templateVersionId,
        CancellationToken cancellationToken);

    Task<OrganizationTemplateVersionRecord> ImportVersionAsync(
        OrganizationTemplateImport import,
        CancellationToken cancellationToken);
}

public interface IOrganizationTemplateInstantiationService
{
    Task<TemplateInstantiationPreview> PreviewAsync(
        TemplateInstantiationRequest request,
        CancellationToken cancellationToken);

    Task<TemplateInstantiationResult> ApplyAsync(
        TemplateInstantiationRequest request,
        CancellationToken cancellationToken);
}

public interface IOrganizationTemplateAdoptionService
{
    Task<OrganizationTemplateAdoptionRecord> AdoptAsync(
        TemplateAdoptionCreate create,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<OrganizationTemplateAdoptionRecord>> ListAdoptionsAsync(
        string organizationId,
        CancellationToken cancellationToken);

    Task<OrganizationTemplateAdoptionRecord> WithdrawAdoptionAsync(
        TemplateAdoptionWithdraw withdraw,
        CancellationToken cancellationToken);

    Task<TemplateUpdateProposalRecord> CreateProposalAsync(
        TemplateUpdateProposalCreate create,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<TemplateUpdateProposalRecord>> ListProposalsAsync(
        string organizationId,
        CancellationToken cancellationToken);

    Task<TemplateUpdateProposalRecord?> GetProposalAsync(
        string organizationId,
        string proposalId,
        CancellationToken cancellationToken);

    Task<TemplateUpdateProposalPreview> PreviewProposalAsync(
        string organizationId,
        string proposalId,
        CancellationToken cancellationToken);

    Task<TemplateUpdateProposalRecord> ApproveProposalAsync(
        TemplateUpdateProposalDecision decision,
        CancellationToken cancellationToken);

    Task<TemplateUpdateProposalApplyResult> ApplyProposalAsync(
        TemplateUpdateProposalDecision decision,
        CancellationToken cancellationToken);
}
