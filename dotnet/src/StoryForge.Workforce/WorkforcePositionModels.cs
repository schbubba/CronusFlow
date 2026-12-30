namespace StoryForge.Workforce;

public static class PositionStatuses
{
    public const string Approved = "approved";
    public const string Active = "active";
    public const string Frozen = "frozen";
    public const string Closed = "closed";

    public static readonly IReadOnlyList<string> All =
        [Approved, Active, Frozen, Closed];

    public static bool IsValid(string? value) =>
        value is Approved or Active or Frozen or Closed;

    public static bool IsOpen(string? value) => value != Closed;
}

public static class PositionReportingRelationshipTypes
{
    public const string Administrative = "administrative";
    public const string Functional = "functional";
    public const string Dotted = "dotted";

    public static readonly IReadOnlyList<string> All =
        [Administrative, Functional, Dotted];

    public static bool IsValid(string? value) =>
        value is Administrative or Functional or Dotted;
}

public sealed record PositionRecord(
    string PositionId,
    string OrganizationId,
    string UnitId,
    string JobDefinitionId,
    string JobVersionId,
    string Code,
    string? TitleOverride,
    string? LevelOverride,
    int Headcount,
    string? EngagementTypesAllowed,
    string Status,
    DateOnly EffectiveFrom,
    DateOnly? EffectiveTo,
    DateTimeOffset? ClosedAt,
    string? SupersedesPositionId,
    string? SourceTemplateVersionId,
    string? SourceTemplateElementKey,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    int RowVersion);

public sealed record PositionResponsibilityRecord(
    string PositionResponsibilityId,
    string OrganizationId,
    string PositionId,
    string ResponsibilityId,
    int? Weight,
    DateOnly EffectiveFrom,
    DateOnly? EffectiveTo,
    DateTimeOffset CreatedAt);

public sealed record PositionReportingRelationshipRecord(
    string PositionReportingId,
    string OrganizationId,
    string PositionId,
    string ReportsToPositionId,
    string RelationshipType,
    DateOnly EffectiveFrom,
    DateOnly? EffectiveTo,
    DateTimeOffset CreatedAt,
    int RowVersion);

public sealed record PositionCreate(
    string OrganizationId,
    string UnitId,
    string JobDefinitionId,
    string JobVersionId,
    string Code,
    string? TitleOverride,
    string? LevelOverride,
    int Headcount,
    string? EngagementTypesAllowed,
    string Status,
    DateOnly EffectiveFrom,
    DateOnly? EffectiveTo,
    string? SourceTemplateVersionId,
    string? SourceTemplateElementKey,
    string ActorPrincipalId);

public sealed record PositionVersion(
    string OrganizationId,
    string PositionId,
    string NewUnitId,
    string NewJobVersionId,
    DateOnly EffectiveFrom,
    int ExpectedRowVersion,
    string ActorPrincipalId,
    string? Reason = null,
    string? NewJobDefinitionId = null,
    bool UpdateDetails = false,
    string? NewTitleOverride = null,
    int? NewHeadcount = null,
    string? SourceTemplateVersionId = null,
    string? SourceTemplateElementKey = null);

public sealed record PositionClose(
    string OrganizationId,
    string PositionId,
    DateOnly EffectiveTo,
    int ExpectedRowVersion,
    string ActorPrincipalId,
    string? Reason = null);

public sealed record PositionResponsibilityCreate(
    string OrganizationId,
    string PositionId,
    string ResponsibilityId,
    int? Weight,
    DateOnly EffectiveFrom,
    DateOnly? EffectiveTo,
    string ActorPrincipalId);

public sealed record PositionResponsibilityEnd(
    string OrganizationId,
    string PositionResponsibilityId,
    DateOnly EffectiveTo,
    string ActorPrincipalId);

public sealed record PositionReportingCreate(
    string OrganizationId,
    string PositionId,
    string ReportsToPositionId,
    string RelationshipType,
    DateOnly EffectiveFrom,
    DateOnly? EffectiveTo,
    string ActorPrincipalId);

public sealed record PositionReportingEnd(
    string OrganizationId,
    string PositionReportingId,
    DateOnly EffectiveTo,
    int ExpectedRowVersion,
    string ActorPrincipalId);

public sealed record WorkforceUnitLookup(
    string UnitId,
    string OrganizationId,
    string Status);

/// <summary>Host-provided lookup of organization units for cross-module validation.</summary>
public interface IWorkforceUnitDirectory
{
    Task<WorkforceUnitLookup?> GetUnitAsync(
        string organizationId,
        string unitId,
        CancellationToken cancellationToken);
}

public interface IWorkforcePositionRepository
{
    Task<PositionRecord> CreatePositionAsync(
        PositionRecord record,
        CancellationToken cancellationToken);

    Task<PositionRecord?> GetPositionAsync(
        string organizationId,
        string positionId,
        CancellationToken cancellationToken);

    Task<PositionRecord?> FindOpenPositionByCodeAsync(
        string organizationId,
        string code,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<PositionRecord>> ListPositionsAsync(
        string organizationId,
        bool includeClosed,
        string? unitId,
        DateOnly? asOf,
        CancellationToken cancellationToken);

    Task<PositionRecord> VersionPositionAsync(
        PositionRecord closedRecord,
        PositionRecord successor,
        int expectedRowVersion,
        CancellationToken cancellationToken);

    Task<PositionRecord?> ClosePositionAsync(
        PositionRecord position,
        int expectedRowVersion,
        CancellationToken cancellationToken);

    Task<int> CountOpenPositionsInUnitAsync(
        string organizationId,
        string unitId,
        CancellationToken cancellationToken);

    Task<PositionResponsibilityRecord> CreateResponsibilityAsync(
        PositionResponsibilityRecord record,
        CancellationToken cancellationToken);

    Task<PositionResponsibilityRecord?> GetResponsibilityAsync(
        string organizationId,
        string positionResponsibilityId,
        CancellationToken cancellationToken);

    Task<PositionResponsibilityRecord?> EndResponsibilityAsync(
        string organizationId,
        string positionResponsibilityId,
        DateOnly effectiveTo,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<PositionResponsibilityRecord>> ListResponsibilitiesAsync(
        string organizationId,
        string positionId,
        CancellationToken cancellationToken);

    Task<bool> HasOverlappingResponsibilityAsync(
        string organizationId,
        string positionId,
        string responsibilityId,
        DateOnly effectiveFrom,
        DateOnly? effectiveTo,
        CancellationToken cancellationToken);

    Task<PositionReportingRelationshipRecord> CreateReportingRelationshipAsync(
        PositionReportingRelationshipRecord record,
        CancellationToken cancellationToken);

    Task<PositionReportingRelationshipRecord?> GetReportingRelationshipAsync(
        string organizationId,
        string positionReportingId,
        CancellationToken cancellationToken);

    Task<PositionReportingRelationshipRecord?> EndReportingRelationshipAsync(
        string organizationId,
        string positionReportingId,
        DateOnly effectiveTo,
        int expectedRowVersion,
        DateTimeOffset updatedAt,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<PositionReportingRelationshipRecord>> ListReportingRelationshipsAsync(
        string organizationId,
        string positionId,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<PositionReportingRelationshipRecord>> ListReportingRelationshipsAtDateAsync(
        string organizationId,
        DateOnly date,
        CancellationToken cancellationToken);

    Task<bool> HasOpenAdministrativeReportingAsync(
        string organizationId,
        string positionId,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<PositionReportingRelationshipRecord>>
        ListAdministrativeReportingRelationshipsAsync(
            string organizationId,
            CancellationToken cancellationToken);
}

public interface IWorkforcePositionService
{
    Task<WorkforceChangeResult<PositionRecord>> CreatePositionAsync(
        PositionCreate create,
        CancellationToken cancellationToken);

    Task<WorkforceChangeResult<PositionRecord>> VersionPositionAsync(
        PositionVersion version,
        CancellationToken cancellationToken);

    Task<WorkforceChangeResult<PositionRecord>> ClosePositionAsync(
        PositionClose close,
        CancellationToken cancellationToken);

    Task<PositionRecord?> GetPositionAsync(
        string organizationId,
        string positionId,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<PositionRecord>> ListPositionsAsync(
        string organizationId,
        bool includeClosed,
        string? unitId,
        DateOnly? asOf,
        CancellationToken cancellationToken);

    Task<WorkforceChangeResult<PositionResponsibilityRecord>> AddResponsibilityAsync(
        PositionResponsibilityCreate create,
        CancellationToken cancellationToken);

    Task<WorkforceChangeResult<PositionResponsibilityRecord>> EndResponsibilityAsync(
        PositionResponsibilityEnd end,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<PositionResponsibilityRecord>> ListResponsibilitiesAsync(
        string organizationId,
        string positionId,
        CancellationToken cancellationToken);

    Task<WorkforceChangeResult<PositionReportingRelationshipRecord>> AddReportingRelationshipAsync(
        PositionReportingCreate create,
        CancellationToken cancellationToken);

    Task<WorkforceChangeResult<PositionReportingRelationshipRecord>> EndReportingRelationshipAsync(
        PositionReportingEnd end,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<PositionReportingRelationshipRecord>> ListReportingRelationshipsAsync(
        string organizationId,
        string positionId,
        CancellationToken cancellationToken);
}
