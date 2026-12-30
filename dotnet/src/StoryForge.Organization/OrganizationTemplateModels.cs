namespace StoryForge.Organization;

public static class OrganizationTemplateVisibilities
{
    public const string Private = "private";
    public const string Platform = "platform";
    public const string SharedFuture = "shared_future";

    public static readonly IReadOnlyList<string> All =
        [Private, Platform, SharedFuture];

    public static bool IsValid(string? value) =>
        value is Private or Platform or SharedFuture;
}

public static class OrganizationTemplateStatuses
{
    public const string Active = "active";
    public const string Deprecated = "deprecated";

    public static readonly IReadOnlyList<string> All = [Active, Deprecated];

    public static bool IsValid(string? value) => value is Active or Deprecated;
}

public static class OrganizationTemplateVersionStatuses
{
    public const string Draft = "draft";
    public const string Published = "published";
    public const string Deprecated = "deprecated";

    public static readonly IReadOnlyList<string> All =
        [Draft, Published, Deprecated];

    public static bool IsValid(string? value) =>
        value is Draft or Published or Deprecated;
}

public static class OrganizationTemplateAdoptionStatuses
{
    public const string Active = "active";
    public const string Superseded = "superseded";
    public const string Withdrawn = "withdrawn";

    public static readonly IReadOnlyList<string> All =
        [Active, Superseded, Withdrawn];

    public static bool IsValid(string? value) =>
        value is Active or Superseded or Withdrawn;
}

public static class OrganizationTemplateInstantiationModes
{
    public const string Initial = "initial";
    public const string UpdateProposal = "update_proposal";

    public static readonly IReadOnlyList<string> All = [Initial, UpdateProposal];

    public static bool IsValid(string? value) =>
        value is Initial or UpdateProposal;
}

public static class OrganizationTemplateInstantiationStatuses
{
    public const string Previewed = "previewed";
    public const string Applied = "applied";
    public const string Failed = "failed";
    public const string Rejected = "rejected";

    public static readonly IReadOnlyList<string> All =
        [Previewed, Applied, Failed, Rejected];

    public static bool IsValid(string? value) =>
        value is Previewed or Applied or Failed or Rejected;
}

public static class OrganizationTemplateProposalStatuses
{
    public const string Draft = "draft";
    public const string Previewed = "previewed";
    public const string Approved = "approved";
    public const string Applied = "applied";
    public const string Rejected = "rejected";
    public const string Stale = "stale";

    public static readonly IReadOnlyList<string> All =
        [Draft, Previewed, Approved, Applied, Rejected, Stale];

    public static bool IsValid(string? value) =>
        value is Draft or Previewed or Approved or Applied or Rejected or Stale;
}

public static class OrganizationTemplateLimits
{
    public const int MaxIdLength = 128;
    public const int MaxElementKeyLength = 64;
    public const int MaxNameLength = 200;
    public const int MaxDescriptionLength = 2000;
    public const int MaxTextLength = 1000;
    public const int MaxChangelogLength = 2000;
    public const int MaxScheduleLength = 100;
    public const int MaxContentHashLength = 64;
    public const int MaxDiffSummaryLength = 20000;
}

public static class OrganizationTemplateErrorCodes
{
    public const string ValidationFailed = "organization.template.validation_failed";
    public const string NotFound = "organization.template.not_found";
    public const string AlreadyExists = "organization.template.already_exists";
    public const string VersionImmutable = "organization.template.version_immutable";
    public const string VersionNotDraft = "organization.template.version_not_draft";
    public const string VersionNotPublished =
        "organization.template.version_not_published";
    public const string DuplicateAdoption = "organization.template.adoption_duplicate";
    public const string InstantiationConflict =
        "organization.template.instantiation_conflict";
    public const string ProposalInvalid = "organization.template.proposal_invalid";
    public const string ProposalStale = "organization.template.proposal_stale";
}

public static class OrganizationTemplateEventTypes
{
    public const string TemplateCreated = "organization.template.created";
    public const string TemplateDeprecated = "organization.template.deprecated";
    public const string VersionCreated = "organization.template.version_created";
    public const string VersionPublished = "organization.template.version_published";
    public const string VersionDeleted = "organization.template.version_deleted";
    public const string InstantiationPreviewed =
        "organization.template.instantiation_previewed";
    public const string InstantiationApplied =
        "organization.template.instantiation_applied";
    public const string InstantiationFailed =
        "organization.template.instantiation_failed";
    public const string AdoptionCreated = "organization.template.adoption_created";
    public const string AdoptionWithdrawn = "organization.template.adoption_withdrawn";
    public const string ProposalCreated = "organization.template.proposal_created";
    public const string ProposalPreviewed = "organization.template.proposal_previewed";
    public const string ProposalApproved = "organization.template.proposal_approved";
    public const string ProposalApplied = "organization.template.proposal_applied";
    public const string ProposalStale = "organization.template.proposal_stale";
}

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
