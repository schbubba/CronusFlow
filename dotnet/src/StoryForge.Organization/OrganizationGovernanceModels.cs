namespace StoryForge.Organization;

public static class ResponsibilityCategories
{
    public const string Operational = "operational";
    public const string Managerial = "managerial";
    public const string Financial = "financial";
    public const string Compliance = "compliance";
    public const string People = "people";
    public const string Technical = "technical";
    public const string Other = "other";

    public static readonly IReadOnlyList<string> All =
    [
        Operational, Managerial, Financial, Compliance, People, Technical, Other,
    ];

    public static bool IsValid(string? value) =>
        value is Operational or Managerial or Financial or Compliance or People
            or Technical or Other;
}

public static class GovernanceStatuses
{
    public const string Active = "active";
    public const string Archived = "archived";

    public static readonly IReadOnlyList<string> All = [Active, Archived];

    public static bool IsValid(string? value) => value is Active or Archived;
}

public static class GovernanceScopeKinds
{
    public const string Organization = "organization";
    public const string Unit = "unit";

    public static readonly IReadOnlyList<string> All = [Organization, Unit];

    public static bool IsValid(string? value) => value is Organization or Unit;
}

public static class GovernanceHolderKinds
{
    public const string Human = "human";
    public const string Agent = "agent";

    public static readonly IReadOnlyList<string> All = [Human, Agent];

    public static bool IsValid(string? value) => value is Human or Agent;
}

public static class RoleAssignmentStatuses
{
    public const string Active = "active";
    public const string Ended = "ended";
    public const string Superseded = "superseded";

    public static readonly IReadOnlyList<string> All = [Active, Ended, Superseded];

    public static bool IsValid(string? value) => value is Active or Ended or Superseded;
}

public static class ResponsibilityTargetKinds
{
    public const string OrgRole = "org_role";
    public const string Unit = "unit";
    public const string Position = "position";
    public const string HumanMember = "human_member";
    public const string Agent = "agent";

    public static readonly IReadOnlyList<string> All =
        [OrgRole, Unit, Position, HumanMember, Agent];

    public static bool IsValid(string? value) =>
        value is OrgRole or Unit or Position or HumanMember or Agent;
}

public static class ResponsibilityAssignmentStatuses
{
    public const string Active = "active";
    public const string Ended = "ended";

    public static readonly IReadOnlyList<string> All = [Active, Ended];

    public static bool IsValid(string? value) => value is Active or Ended;
}

public static class ResponsibilitySources
{
    public const string Direct = "direct";
    public const string Template = "template";

    public static readonly IReadOnlyList<string> All = [Direct, Template];

    public static bool IsValid(string? value) => value is Direct or Template;
}

public static class GovernanceErrorCodes
{
    public const string ValidationFailed = "organization.governance.validation_failed";
    public const string NotFound = "organization.governance.not_found";
    public const string AlreadyExists = "organization.governance.already_exists";
    public const string Archived = "organization.governance.archived";
    public const string RoleAssignmentDuplicate = "organization.governance.role_assignment_duplicate";
    public const string UnitNotFound = "organization.governance.unit_not_found";
    public const string UnitArchived = "organization.governance.unit_archived";
    public const string HolderNotFound = "organization.governance.holder_not_found";
    public const string ScopeNotAllowed = "organization.governance.scope_not_allowed";
}

public static class GovernanceEventTypes
{
    public const string ResponsibilityCreated = "organization.responsibility.created";
    public const string ResponsibilityArchived = "organization.responsibility.archived";
    public const string RoleCreated = "organization.role.created";
    public const string RoleArchived = "organization.role.archived";
    public const string AuthorityCreated = "organization.authority.created";
    public const string AuthorityArchived = "organization.authority.archived";
    public const string RoleAuthorityChanged = "organization.role.authority_changed";
    public const string RoleResponsibilityChanged = "organization.role.responsibility_changed";
    public const string RoleAssignmentCreated = "organization.role_assignment.created";
    public const string RoleAssignmentEnded = "organization.role_assignment.ended";
    public const string ResponsibilityAssignmentCreated =
        "organization.responsibility_assignment.created";
    public const string ResponsibilityAssignmentEnded =
        "organization.responsibility_assignment.ended";
}

public static class GovernanceDecisionReasonCodes
{
    public const string Allowed = "allowed";
    public const string InvalidRequest = "invalid_request";
    public const string AuthorityNotFound = "authority_not_found";
    public const string AuthorityInactive = "authority_inactive";
    public const string ActorNotAssigned = "actor_not_assigned";
    public const string RequiresHuman = "requires_human";
    public const string ScopeNotCovered = "scope_not_covered";
    public const string UnitNotFound = "unit_not_found";
}

public sealed record ResponsibilityDefinitionRecord(
    string ResponsibilityId,
    string OrganizationId,
    string Code,
    string Title,
    string? Description,
    string Category,
    string Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    int RowVersion,
    string? SourceTemplateVersionId = null,
    string? SourceTemplateElementKey = null);

public sealed record ResponsibilityDefinitionCreate(
    string OrganizationId,
    string Code,
    string Title,
    string? Description,
    string Category,
    string ActorPrincipalId,
    string? SourceTemplateVersionId = null,
    string? SourceTemplateElementKey = null);

public sealed record OrganizationalRoleRecord(
    string OrgRoleId,
    string OrganizationId,
    string Code,
    string Name,
    string? Description,
    string ScopeKind,
    string Status,
    string? SourceTemplateVersionId,
    string? SourceTemplateElementKey,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    int RowVersion);

public sealed record OrganizationalRoleCreate(
    string OrganizationId,
    string Code,
    string Name,
    string? Description,
    string ScopeKind,
    string? SourceTemplateVersionId,
    string? SourceTemplateElementKey,
    string ActorPrincipalId);

public sealed record ApprovalAuthorityRecord(
    string AuthorityId,
    string OrganizationId,
    string AuthorityCode,
    string Title,
    string? Description,
    string ActionScope,
    bool RequiresHuman,
    bool IncludeAncestorUnitScopes,
    string Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    int RowVersion);

public sealed record ApprovalAuthorityCreate(
    string OrganizationId,
    string AuthorityCode,
    string Title,
    string? Description,
    string ActionScope,
    bool RequiresHuman,
    bool IncludeAncestorUnitScopes,
    string ActorPrincipalId);

public sealed record GovernanceDefinitionArchive(
    string OrganizationId,
    string EntityId,
    int ExpectedRowVersion,
    string ActorPrincipalId);

public sealed record RoleAuthorityRecord(
    string OrgRoleId,
    string AuthorityId,
    string OrganizationId,
    string? ConstraintJson,
    DateTimeOffset CreatedAt);

public sealed record RoleAuthorityBinding(
    string AuthorityId,
    string? ConstraintJson);

public sealed record OrganizationalRoleAuthoritiesReplace(
    string OrganizationId,
    string OrgRoleId,
    IReadOnlyList<RoleAuthorityBinding> Authorities,
    string ActorPrincipalId);

public sealed record RoleResponsibilityRecord(
    string OrgRoleId,
    string ResponsibilityId,
    string OrganizationId,
    DateTimeOffset CreatedAt);

public sealed record OrganizationalRoleResponsibilitiesReplace(
    string OrganizationId,
    string OrgRoleId,
    IReadOnlyList<string> ResponsibilityIds,
    string ActorPrincipalId);

public sealed record OrganizationalRoleAssignmentRecord(
    string AssignmentId,
    string OrganizationId,
    string OrgRoleId,
    string HolderKind,
    string? HumanMemberId,
    string? AgentId,
    string ScopeKind,
    string? ScopeUnitId,
    DateOnly EffectiveFrom,
    DateOnly? EffectiveTo,
    string Status,
    string AssignedByPrincipalId,
    string? Notes,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    int RowVersion);

public sealed record OrganizationalRoleAssignmentCreate(
    string OrganizationId,
    string OrgRoleId,
    string HolderKind,
    string? HumanMemberId,
    string? AgentId,
    string ScopeKind,
    string? ScopeUnitId,
    DateOnly EffectiveFrom,
    DateOnly? EffectiveTo,
    string ActorPrincipalId,
    string? Notes = null);

public sealed record OrganizationalRoleAssignmentEnd(
    string OrganizationId,
    string AssignmentId,
    DateOnly EffectiveTo,
    int ExpectedRowVersion,
    string ActorPrincipalId,
    string? Reason = null);

public sealed record ResponsibilityAssignmentRecord(
    string AssignmentId,
    string OrganizationId,
    string ResponsibilityId,
    string TargetKind,
    string? OrgRoleId,
    string? ScopeUnitId,
    string? PositionId,
    string? HumanMemberId,
    string? AgentId,
    DateOnly EffectiveFrom,
    DateOnly? EffectiveTo,
    string Status,
    string Source,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    int RowVersion);

public sealed record ResponsibilityAssignmentCreate(
    string OrganizationId,
    string ResponsibilityId,
    string TargetKind,
    string? OrgRoleId,
    string? ScopeUnitId,
    string? PositionId,
    string? HumanMemberId,
    string? AgentId,
    DateOnly EffectiveFrom,
    DateOnly? EffectiveTo,
    string Source,
    string ActorPrincipalId);

public sealed record ResponsibilityAssignmentEnd(
    string OrganizationId,
    string AssignmentId,
    DateOnly EffectiveTo,
    int ExpectedRowVersion,
    string ActorPrincipalId);

public sealed record AuthorityCheckRequest(
    string OrganizationId,
    string ActorKind,
    string ActorId,
    string AuthorityCode,
    string TargetKind,
    string? TargetUnitId,
    string? ConstraintsJson,
    string ActorPrincipalId,
    DateOnly? AsOfDate = null);

public sealed record GovernanceAuthorityDecision(
    bool Allowed,
    string ReasonCode,
    string OrganizationId,
    string AuthorityCode,
    string? AuthorityId,
    string ActorKind,
    string ActorId,
    string TargetKind,
    string? TargetUnitId,
    string? MatchedAssignmentId,
    string? MatchedOrgRoleId,
    string? ConstraintJson,
    string? ConstraintsJson,
    DateTimeOffset CheckedAt,
    IReadOnlyList<string> DecisionTrace);

public sealed record OrganizationGovernanceDomainEvent(
    string EventType,
    string OrganizationId,
    string EntityType,
    string EntityId,
    string Action,
    DateTimeOffset OccurredAt,
    string ActorPrincipalId,
    string? Reason = null);

public sealed record OrganizationGovernanceChangeResult<T>(
    T Record,
    OrganizationGovernanceDomainEvent Event);

/// <summary>
/// Host-provided lookup for logical workforce holders and positions referenced
/// by organization governance in another module database.
/// </summary>
public interface IOrganizationWorkforceDirectory
{
    Task<bool> MemberExistsAsync(
        string organizationId,
        string memberId,
        CancellationToken cancellationToken);

    Task<bool> AgentExistsAsync(
        string organizationId,
        string agentId,
        CancellationToken cancellationToken);

    Task<bool> PositionExistsAsync(
        string organizationId,
        string positionId,
        CancellationToken cancellationToken);
}

public interface IOrganizationGovernanceRepository
{
    Task<ResponsibilityDefinitionRecord> CreateResponsibilityAsync(
        ResponsibilityDefinitionRecord record,
        CancellationToken cancellationToken);

    Task<ResponsibilityDefinitionRecord?> GetResponsibilityAsync(
        string organizationId,
        string responsibilityId,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<ResponsibilityDefinitionRecord>> ListResponsibilitiesAsync(
        string organizationId,
        bool includeArchived,
        CancellationToken cancellationToken);

    Task<ResponsibilityDefinitionRecord?> ArchiveResponsibilityAsync(
        string organizationId,
        string responsibilityId,
        int expectedRowVersion,
        DateTimeOffset updatedAt,
        CancellationToken cancellationToken);

    Task<OrganizationalRoleRecord> CreateRoleAsync(
        OrganizationalRoleRecord record,
        CancellationToken cancellationToken);

    Task<OrganizationalRoleRecord?> GetRoleAsync(
        string organizationId,
        string orgRoleId,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<OrganizationalRoleRecord>> ListRolesAsync(
        string organizationId,
        bool includeArchived,
        CancellationToken cancellationToken);

    Task<OrganizationalRoleRecord?> ArchiveRoleAsync(
        string organizationId,
        string orgRoleId,
        int expectedRowVersion,
        DateTimeOffset updatedAt,
        CancellationToken cancellationToken);

    Task<ApprovalAuthorityRecord> CreateAuthorityAsync(
        ApprovalAuthorityRecord record,
        CancellationToken cancellationToken);

    Task<ApprovalAuthorityRecord?> GetAuthorityAsync(
        string organizationId,
        string authorityId,
        CancellationToken cancellationToken);

    Task<ApprovalAuthorityRecord?> GetAuthorityByCodeAsync(
        string organizationId,
        string authorityCode,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<ApprovalAuthorityRecord>> ListAuthoritiesAsync(
        string organizationId,
        bool includeArchived,
        CancellationToken cancellationToken);

    Task<ApprovalAuthorityRecord?> ArchiveAuthorityAsync(
        string organizationId,
        string authorityId,
        int expectedRowVersion,
        DateTimeOffset updatedAt,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<RoleAuthorityRecord>> ReplaceRoleAuthoritiesAsync(
        string organizationId,
        string orgRoleId,
        IReadOnlyList<RoleAuthorityRecord> records,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<RoleAuthorityRecord>> ListRoleAuthoritiesAsync(
        string organizationId,
        string orgRoleId,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<RoleResponsibilityRecord>> ReplaceRoleResponsibilitiesAsync(
        string organizationId,
        string orgRoleId,
        IReadOnlyList<RoleResponsibilityRecord> records,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<RoleResponsibilityRecord>> ListRoleResponsibilitiesAsync(
        string organizationId,
        string orgRoleId,
        CancellationToken cancellationToken);

    Task<OrganizationalRoleAssignmentRecord> CreateRoleAssignmentAsync(
        OrganizationalRoleAssignmentRecord record,
        CancellationToken cancellationToken);

    Task<OrganizationalRoleAssignmentRecord?> GetRoleAssignmentAsync(
        string organizationId,
        string assignmentId,
        CancellationToken cancellationToken);

    Task<OrganizationalRoleAssignmentRecord?> EndRoleAssignmentAsync(
        string organizationId,
        string assignmentId,
        DateOnly effectiveTo,
        int expectedRowVersion,
        DateTimeOffset updatedAt,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<OrganizationalRoleAssignmentRecord>> ListRoleAssignmentsAsync(
        string organizationId,
        string? orgRoleId,
        string? holderKind,
        string? holderId,
        bool includeEnded,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<OrganizationalRoleAssignmentRecord>> ListEffectiveRoleAssignmentsAsync(
        string organizationId,
        string holderKind,
        string holderId,
        DateOnly date,
        CancellationToken cancellationToken);

    Task<bool> HasActiveRoleAssignmentAsync(
        string organizationId,
        string orgRoleId,
        string holderKind,
        string? humanMemberId,
        string? agentId,
        string scopeKind,
        string? scopeUnitId,
        CancellationToken cancellationToken);

    Task<ResponsibilityAssignmentRecord> CreateResponsibilityAssignmentAsync(
        ResponsibilityAssignmentRecord record,
        CancellationToken cancellationToken);

    Task<ResponsibilityAssignmentRecord?> GetResponsibilityAssignmentAsync(
        string organizationId,
        string assignmentId,
        CancellationToken cancellationToken);

    Task<ResponsibilityAssignmentRecord?> EndResponsibilityAssignmentAsync(
        string organizationId,
        string assignmentId,
        DateOnly effectiveTo,
        int expectedRowVersion,
        DateTimeOffset updatedAt,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<ResponsibilityAssignmentRecord>> ListResponsibilityAssignmentsAsync(
        string organizationId,
        string? targetKind,
        string? targetId,
        bool includeEnded,
        CancellationToken cancellationToken);

    Task<string?> GetUnitStatusAsync(
        string organizationId,
        string unitId,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<string>?> GetUnitAncestorIdsAsync(
        string organizationId,
        string unitId,
        CancellationToken cancellationToken);
}

public interface IOrganizationGovernanceService
{
    Task<OrganizationGovernanceChangeResult<ResponsibilityDefinitionRecord>>
        CreateResponsibilityAsync(
            ResponsibilityDefinitionCreate create,
            CancellationToken cancellationToken);

    Task<OrganizationGovernanceChangeResult<ResponsibilityDefinitionRecord>>
        ArchiveResponsibilityAsync(
            GovernanceDefinitionArchive archive,
            CancellationToken cancellationToken);

    Task<ResponsibilityDefinitionRecord?> GetResponsibilityAsync(
        string organizationId,
        string responsibilityId,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<ResponsibilityDefinitionRecord>> ListResponsibilitiesAsync(
        string organizationId,
        bool includeArchived,
        CancellationToken cancellationToken);

    Task<OrganizationGovernanceChangeResult<OrganizationalRoleRecord>>
        CreateRoleAsync(
            OrganizationalRoleCreate create,
            CancellationToken cancellationToken);

    Task<OrganizationGovernanceChangeResult<OrganizationalRoleRecord>>
        ArchiveRoleAsync(
            GovernanceDefinitionArchive archive,
            CancellationToken cancellationToken);

    Task<OrganizationalRoleRecord?> GetRoleAsync(
        string organizationId,
        string orgRoleId,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<OrganizationalRoleRecord>> ListRolesAsync(
        string organizationId,
        bool includeArchived,
        CancellationToken cancellationToken);

    Task<OrganizationGovernanceChangeResult<ApprovalAuthorityRecord>>
        CreateAuthorityAsync(
            ApprovalAuthorityCreate create,
            CancellationToken cancellationToken);

    Task<OrganizationGovernanceChangeResult<ApprovalAuthorityRecord>>
        ArchiveAuthorityAsync(
            GovernanceDefinitionArchive archive,
            CancellationToken cancellationToken);

    Task<ApprovalAuthorityRecord?> GetAuthorityAsync(
        string organizationId,
        string authorityId,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<ApprovalAuthorityRecord>> ListAuthoritiesAsync(
        string organizationId,
        bool includeArchived,
        CancellationToken cancellationToken);

    Task<OrganizationGovernanceChangeResult<IReadOnlyList<RoleAuthorityRecord>>>
        ReplaceRoleAuthoritiesAsync(
            OrganizationalRoleAuthoritiesReplace replace,
            CancellationToken cancellationToken);

    Task<IReadOnlyList<RoleAuthorityRecord>> ListRoleAuthoritiesAsync(
        string organizationId,
        string orgRoleId,
        CancellationToken cancellationToken);

    Task<OrganizationGovernanceChangeResult<IReadOnlyList<RoleResponsibilityRecord>>>
        ReplaceRoleResponsibilitiesAsync(
            OrganizationalRoleResponsibilitiesReplace replace,
            CancellationToken cancellationToken);

    Task<IReadOnlyList<RoleResponsibilityRecord>> ListRoleResponsibilitiesAsync(
        string organizationId,
        string orgRoleId,
        CancellationToken cancellationToken);

    Task<OrganizationGovernanceChangeResult<OrganizationalRoleAssignmentRecord>>
        CreateRoleAssignmentAsync(
            OrganizationalRoleAssignmentCreate create,
            CancellationToken cancellationToken);

    Task<OrganizationGovernanceChangeResult<OrganizationalRoleAssignmentRecord>>
        EndRoleAssignmentAsync(
            OrganizationalRoleAssignmentEnd end,
            CancellationToken cancellationToken);

    Task<OrganizationalRoleAssignmentRecord?> GetRoleAssignmentAsync(
        string organizationId,
        string assignmentId,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<OrganizationalRoleAssignmentRecord>> ListRoleAssignmentsAsync(
        string organizationId,
        string? orgRoleId,
        string? holderKind,
        string? holderId,
        bool includeEnded,
        CancellationToken cancellationToken);

    Task<OrganizationGovernanceChangeResult<ResponsibilityAssignmentRecord>>
        CreateResponsibilityAssignmentAsync(
            ResponsibilityAssignmentCreate create,
            CancellationToken cancellationToken);

    Task<OrganizationGovernanceChangeResult<ResponsibilityAssignmentRecord>>
        EndResponsibilityAssignmentAsync(
            ResponsibilityAssignmentEnd end,
            CancellationToken cancellationToken);

    Task<ResponsibilityAssignmentRecord?> GetResponsibilityAssignmentAsync(
        string organizationId,
        string assignmentId,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<ResponsibilityAssignmentRecord>> ListResponsibilityAssignmentsAsync(
        string organizationId,
        string? targetKind,
        string? targetId,
        bool includeEnded,
        CancellationToken cancellationToken);

    Task<GovernanceAuthorityDecision> CheckAuthorityAsync(
        AuthorityCheckRequest request,
        CancellationToken cancellationToken);
}
