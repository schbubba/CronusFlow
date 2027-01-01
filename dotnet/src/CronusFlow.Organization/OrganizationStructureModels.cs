namespace CronusFlow.Organization;

public static class OrganizationUnitTypes
{
    public const string Division = "division";
    public const string Department = "department";
    public const string Team = "team";
    public const string Branch = "branch";
    public const string BusinessUnit = "business_unit";
    public const string Office = "office";
    public const string Other = "other";

    public static readonly IReadOnlyList<string> All =
    [
        Division, Department, Team, Branch, BusinessUnit, Office, Other,
    ];

    public static bool IsValid(string? value) =>
        value is Division or Department or Team or Branch or BusinessUnit
            or Office or Other;
}

public static class OrganizationUnitStatuses
{
    public const string Active = "active";
    public const string Archived = "archived";

    public static readonly IReadOnlyList<string> All = [Active, Archived];

    public static bool IsValid(string? value) => value is Active or Archived;
}

public static class OrganizationRelationshipTypes
{
    public const string CorporateParent = "corporate_parent";
    public const string Affiliate = "affiliate";
    public const string Partner = "partner";
    public const string Supplier = "supplier";
    public const string Customer = "customer";
    public const string Other = "other";

    public static readonly IReadOnlyList<string> All =
    [
        CorporateParent, Affiliate, Partner, Supplier, Customer, Other,
    ];

    public static bool IsValid(string? value) =>
        value is CorporateParent or Affiliate or Partner or Supplier
            or Customer or Other;
}

public static class OrganizationRelationshipStatuses
{
    public const string Active = "active";
    public const string Ended = "ended";

    public static readonly IReadOnlyList<string> All = [Active, Ended];

    public static bool IsValid(string? value) => value is Active or Ended;
}

public static class OrganizationStructureLimits
{
    public const int MaxIdLength = 128;
    public const int MaxNameLength = 200;
    public const int MaxCodeLength = 40;
    public const int MaxDescriptionLength = 1000;
    public const int MaxChangeReasonLength = 500;
    public const int MaxNotesLength = 500;
    public const int MaxPrincipalIdLength = 128;
    public const int MaxTemplateKeyLength = 128;
    public const int MaxDepth = 20;
    public const int MaxDepthEdges = MaxDepth - 1;
}

public static class OrganizationStructureErrorCodes
{
    public const string UnitNotFound = "organization.unit_not_found";
    public const string UnitAlreadyExists = "organization.unit_already_exists";
    public const string UnitParentNotFound = "organization.unit_parent_not_found";
    public const string UnitCycle = "organization.unit_cycle";
    public const string UnitDepthExceeded = "organization.unit_depth_exceeded";
    public const string UnitHasChildren = "organization.unit_has_children";
    public const string UnitHasOpenPositions = "organization.unit_has_open_positions";
    public const string UnitArchived = "organization.unit_archived";
    public const string UnitEffectiveDate = "organization.unit_effective_date";
    public const string RelationshipNotFound = "organization.relationship_not_found";
    public const string RelationshipTargetNotFound =
        "organization.relationship_target_not_found";
    public const string RelationshipAlreadyExists =
        "organization.relationship_already_exists";
    public const string RelationshipEnded = "organization.relationship_ended";
    public const string RelationshipSelf = "organization.relationship_self";
    public const string RelationshipEffectiveDate =
        "organization.relationship_effective_date";
}

public sealed class OrganizationNotFoundException : OrganizationException
{
    public OrganizationNotFoundException(
        string message,
        string code = OrganizationStructureErrorCodes.UnitNotFound)
        : base(404, code, message)
    {
    }
}

public static class OrganizationStructureEventTypes
{
    public const string UnitCreated = "organization.unit.created";
    public const string UnitUpdated = "organization.unit.updated";
    public const string UnitRenamed = "organization.unit.renamed";
    public const string UnitMoved = "organization.unit.moved";
    public const string UnitArchived = "organization.unit.archived";
    public const string RelationshipAdded = "organization.relationship.added";
    public const string RelationshipEnded = "organization.relationship.ended";
}

public sealed record OrganizationUnitRecord(
    string UnitId,
    string OrganizationId,
    string? ParentUnitId,
    string UnitType,
    string Name,
    string? Code,
    string? Description,
    string Status,
    DateOnly EffectiveFrom,
    DateOnly? EffectiveTo,
    string? SourceTemplateVersionId,
    string? SourceTemplateElementKey,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    int RowVersion);

public sealed record OrganizationUnitHistoryRecord(
    string HistoryId,
    string OrganizationId,
    string UnitId,
    DateOnly ValidFrom,
    DateOnly? ValidTo,
    string? ParentUnitId,
    string UnitType,
    string Name,
    string? Code,
    string Status,
    string? ChangeReason,
    string ChangedByPrincipalId,
    DateTimeOffset RecordedAt);

public sealed record OrganizationUnitTreeNode(
    OrganizationUnitRecord Unit,
    IReadOnlyList<OrganizationUnitTreeNode> Children);

public sealed record OrganizationRelationshipRecord(
    string RelationshipId,
    string SourceOrganizationId,
    string TargetOrganizationId,
    string RelationshipType,
    DateOnly EffectiveFrom,
    DateOnly? EffectiveTo,
    string Status,
    string? Notes,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    int RowVersion);

public sealed record OrganizationUnitCreate(
    string OrganizationId,
    string? ParentUnitId,
    string UnitType,
    string Name,
    string? Code,
    string? Description,
    DateOnly EffectiveFrom,
    string ChangedByPrincipalId,
    string? ChangeReason = null,
    string? SourceTemplateVersionId = null,
    string? SourceTemplateElementKey = null);

public sealed record OrganizationUnitUpdate(
    string OrganizationId,
    string UnitId,
    string UnitType,
    string Name,
    string? Code,
    string? Description,
    DateOnly EffectiveFrom,
    string ChangedByPrincipalId,
    int ExpectedRowVersion,
    string? ChangeReason = null);

public sealed record OrganizationUnitMove(
    string OrganizationId,
    string UnitId,
    string? NewParentUnitId,
    DateOnly EffectiveFrom,
    string ChangedByPrincipalId,
    int ExpectedRowVersion,
    string? ChangeReason = null);

public sealed record OrganizationUnitArchive(
    string OrganizationId,
    string UnitId,
    DateOnly EffectiveFrom,
    string ChangedByPrincipalId,
    int ExpectedRowVersion,
    string? ChangeReason = null);

public sealed record OrganizationRelationshipCreate(
    string OrganizationId,
    string TargetOrganizationId,
    string RelationshipType,
    DateOnly EffectiveFrom,
    DateOnly? EffectiveTo,
    string ChangedByPrincipalId,
    string? Notes = null);

public sealed record OrganizationRelationshipEnd(
    string OrganizationId,
    string RelationshipId,
    DateOnly EffectiveTo,
    int ExpectedRowVersion,
    string ChangedByPrincipalId);

public sealed record OrganizationStructureDomainEvent(
    string EventType,
    string OrganizationId,
    string EntityType,
    string EntityId,
    string Action,
    DateTimeOffset OccurredAt,
    string ChangedByPrincipalId,
    string? PreviousParentUnitId = null,
    string? ParentUnitId = null,
    string? PreviousName = null,
    string? Name = null,
    DateOnly? EffectiveFrom = null,
    DateOnly? EffectiveTo = null,
    string? TargetOrganizationId = null,
    string? RelationshipType = null,
    string? Code = null,
    string? ChangeReason = null);

public sealed record OrganizationUnitChangeResult(
    OrganizationUnitRecord Unit,
    OrganizationStructureDomainEvent Event);

public sealed record OrganizationRelationshipChangeResult(
    OrganizationRelationshipRecord Relationship,
    OrganizationStructureDomainEvent Event);

public sealed record OrganizationUnitArchivePreCheckResult(
    bool Allowed,
    string? Reason = null,
    int OpenPositionCount = 0)
{
    public static OrganizationUnitArchivePreCheckResult Allow { get; } =
        new(true);

    public static OrganizationUnitArchivePreCheckResult Blocked(
        string reason,
        int openPositionCount = 0) =>
        new(false, reason, openPositionCount);
}

/// <summary>
/// Host-provided pre-check for open positions or other workforce references.
/// The Organization module itself never calls Workforce.
/// </summary>
public interface IOrganizationUnitArchivePreCheck
{
    Task<OrganizationUnitArchivePreCheckResult> CheckAsync(
        string organizationId,
        string unitId,
        CancellationToken cancellationToken);
}

public sealed class AllowAllOrganizationUnitArchivePreCheck
    : IOrganizationUnitArchivePreCheck
{
    public Task<OrganizationUnitArchivePreCheckResult> CheckAsync(
        string organizationId,
        string unitId,
        CancellationToken cancellationToken) =>
        Task.FromResult(OrganizationUnitArchivePreCheckResult.Allow);
}

public interface IOrganizationUnitRepository
{
    Task<OrganizationUnitRecord> CreateUnitAsync(
        OrganizationUnitCreate create,
        DateTimeOffset now,
        CancellationToken cancellationToken);

    Task<OrganizationUnitRecord?> UpdateUnitAsync(
        OrganizationUnitUpdate update,
        DateTimeOffset now,
        CancellationToken cancellationToken);

    Task<OrganizationUnitRecord?> MoveUnitAsync(
        OrganizationUnitMove move,
        DateTimeOffset now,
        CancellationToken cancellationToken);

    Task<OrganizationUnitRecord?> ArchiveUnitAsync(
        OrganizationUnitArchive archive,
        DateTimeOffset now,
        CancellationToken cancellationToken);

    Task<OrganizationUnitRecord?> GetUnitAsync(
        string organizationId,
        string unitId,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<OrganizationUnitRecord>> ListUnitsAsync(
        string organizationId,
        bool includeArchived,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<OrganizationUnitRecord>> GetSubtreeAsync(
        string organizationId,
        string unitId,
        bool includeArchived,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<OrganizationUnitRecord>> GetAncestorsAsync(
        string organizationId,
        string unitId,
        bool includeSelf,
        CancellationToken cancellationToken);

    Task<OrganizationUnitRecord?> GetUnitAtDateAsync(
        string organizationId,
        string unitId,
        DateOnly date,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<OrganizationUnitRecord>> ListUnitsAtDateAsync(
        string organizationId,
        DateOnly date,
        bool includeArchived,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<OrganizationUnitHistoryRecord>> GetHistoryAsync(
        string organizationId,
        string unitId,
        CancellationToken cancellationToken);
}

public interface IOrganizationRelationshipRepository
{
    Task<OrganizationRelationshipRecord> CreateRelationshipAsync(
        OrganizationRelationshipCreate create,
        DateTimeOffset now,
        CancellationToken cancellationToken);

    Task<OrganizationRelationshipRecord?> EndRelationshipAsync(
        OrganizationRelationshipEnd end,
        DateTimeOffset now,
        CancellationToken cancellationToken);

    Task<OrganizationRelationshipRecord?> GetRelationshipAsync(
        string organizationId,
        string relationshipId,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<OrganizationRelationshipRecord>> ListRelationshipsAsync(
        string organizationId,
        CancellationToken cancellationToken);
}

public interface IOrganizationUnitService
{
    Task<OrganizationUnitChangeResult> CreateAsync(
        OrganizationUnitCreate create,
        CancellationToken cancellationToken);

    Task<OrganizationUnitChangeResult> UpdateAsync(
        OrganizationUnitUpdate update,
        CancellationToken cancellationToken);

    Task<OrganizationUnitChangeResult> MoveAsync(
        OrganizationUnitMove move,
        CancellationToken cancellationToken);

    Task<OrganizationUnitChangeResult> ArchiveAsync(
        OrganizationUnitArchive archive,
        CancellationToken cancellationToken);

    Task<OrganizationUnitRecord?> GetAsync(
        string organizationId,
        string unitId,
        CancellationToken cancellationToken);

    Task<OrganizationUnitRecord?> GetAtDateAsync(
        string organizationId,
        string unitId,
        DateOnly date,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<OrganizationUnitRecord>> ListAsync(
        string organizationId,
        bool includeArchived,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<OrganizationUnitTreeNode>> GetTreeAsync(
        string organizationId,
        bool includeArchived,
        DateOnly? asOf,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<OrganizationUnitRecord>> GetSubtreeAsync(
        string organizationId,
        string unitId,
        bool includeArchived,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<OrganizationUnitRecord>> GetAncestorsAsync(
        string organizationId,
        string unitId,
        bool includeSelf,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<OrganizationUnitHistoryRecord>> GetHistoryAsync(
        string organizationId,
        string unitId,
        CancellationToken cancellationToken);
}

public interface IOrganizationRelationshipService
{
    Task<OrganizationRelationshipChangeResult> CreateAsync(
        OrganizationRelationshipCreate create,
        CancellationToken cancellationToken);

    Task<OrganizationRelationshipChangeResult> EndAsync(
        OrganizationRelationshipEnd end,
        CancellationToken cancellationToken);

    Task<OrganizationRelationshipRecord?> GetAsync(
        string organizationId,
        string relationshipId,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<OrganizationRelationshipRecord>> ListAsync(
        string organizationId,
        CancellationToken cancellationToken);
}

/// <summary>Host-owned transaction boundary used to make audit writes atomic with mutations.</summary>
public interface IOrganizationStructureTransactionRunner
{
    Task<T> RunAsync<T>(
        Func<CancellationToken, Task<T>> command,
        Func<T, CancellationToken, Task> afterChange,
        CancellationToken cancellationToken);
}
