namespace StoryForge.Workforce;

public static class PositionAssignmentTypes
{
    public const string Primary = "primary";
    public const string Temporary = "temporary";
    public const string Acting = "acting";
    public const string Concurrent = "concurrent";
    public const string Deputy = "deputy";

    public static readonly IReadOnlyList<string> All =
        [Primary, Temporary, Acting, Concurrent, Deputy];

    public static bool IsValid(string? value) =>
        value is Primary or Temporary or Acting or Concurrent or Deputy;

    public static bool FillsVacancy(string? value) =>
        value is Primary or Acting or Temporary;
}

public static class PositionAssignmentStatuses
{
    public const string Planned = "planned";
    public const string Active = "active";
    public const string Ended = "ended";
    public const string Cancelled = "cancelled";

    public static readonly IReadOnlyList<string> All =
        [Planned, Active, Ended, Cancelled];

    public static bool IsValid(string? value) =>
        value is Planned or Active or Ended or Cancelled;

    public static bool Covers(string? value) =>
        value is Planned or Active;
}

public static class PositionAssignmentSources
{
    public const string Direct = "direct";
    public const string Template = "template";

    public static readonly IReadOnlyList<string> All = [Direct, Template];

    public static bool IsValid(string? value) => value is Direct or Template;
}

public static class ReportingHolderKinds
{
    public const string Human = "human";
    public const string Agent = "agent";

    public static readonly IReadOnlyList<string> All = [Human, Agent];

    public static bool IsValid(string? value) => value is Human or Agent;
}

public static class ReportingManagerKinds
{
    public const string Human = "human";
    public const string Agent = "agent";
    public const string Position = "position";

    public static readonly IReadOnlyList<string> All = [Human, Agent, Position];

    public static bool IsValid(string? value) => value is Human or Agent or Position;
}

public static class ReportingLineRelationshipTypes
{
    public const string Administrative = "administrative";
    public const string Functional = "functional";
    public const string Dotted = "dotted";

    public static readonly IReadOnlyList<string> All =
        [Administrative, Functional, Dotted];

    public static bool IsValid(string? value) =>
        value is Administrative or Functional or Dotted;
}

public sealed record PositionAssignmentRecord(
    string AssignmentId,
    string OrganizationId,
    string PositionId,
    string HolderKind,
    string? HumanMemberId,
    string? AgentId,
    string AssignmentType,
    DateOnly StartDate,
    DateOnly? EndDate,
    string Status,
    string Source,
    string AssignedByPrincipalId,
    string? Notes,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    int RowVersion);

public sealed record PositionAssignmentCreate(
    string OrganizationId,
    string PositionId,
    string HolderKind,
    string? HumanMemberId,
    string? AgentId,
    string AssignmentType,
    DateOnly StartDate,
    DateOnly? EndDate,
    string? Source,
    string AssignedByPrincipalId,
    string? Notes = null,
    string? Status = null);

public sealed record PositionAssignmentEnd(
    string OrganizationId,
    string AssignmentId,
    DateOnly EndDate,
    int ExpectedRowVersion,
    string ActorPrincipalId);

public sealed record PositionAssignmentStatusChange(
    string OrganizationId,
    string AssignmentId,
    int ExpectedRowVersion,
    string ActorPrincipalId,
    string? Reason = null);

public sealed record PositionVacancyRecord(
    string PositionId,
    string OrganizationId,
    string UnitId,
    DateOnly AsOfDate,
    int Headcount,
    int CoveringCount,
    bool Vacant);

public sealed record MemberReportingLineRecord(
    string ReportingLineId,
    string OrganizationId,
    string ReportsKind,
    string? ReportsHumanMemberId,
    string? ReportsAgentId,
    string ManagerKind,
    string? ManagerHumanMemberId,
    string? ManagerAgentId,
    string? ManagerPositionId,
    string RelationshipType,
    DateOnly EffectiveFrom,
    DateOnly? EffectiveTo,
    string? Notes,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    int RowVersion);

public sealed record MemberReportingLineCreate(
    string OrganizationId,
    string ReportsKind,
    string? ReportsHumanMemberId,
    string? ReportsAgentId,
    string ManagerKind,
    string? ManagerHumanMemberId,
    string? ManagerAgentId,
    string? ManagerPositionId,
    string RelationshipType,
    DateOnly EffectiveFrom,
    DateOnly? EffectiveTo,
    string? Notes,
    string ActorPrincipalId);

public sealed record MemberReportingLineEnd(
    string OrganizationId,
    string ReportingLineId,
    DateOnly EffectiveTo,
    int ExpectedRowVersion,
    string ActorPrincipalId);

public sealed record ReportingResolutionRecord(
    string OrganizationId,
    string ReportsKind,
    string? ReportsHumanMemberId,
    string? ReportsAgentId,
    DateOnly AsOfDate,
    string Source,
    string RelationshipType,
    string ManagerKind,
    string? ManagerHumanMemberId,
    string? ManagerAgentId,
    string? ManagerPositionId,
    string? PositionId,
    string? ReportingLineId);

public interface IWorkforceAssignmentRepository
{
    Task<PositionAssignmentRecord> CreateAssignmentAsync(
        PositionAssignmentRecord record,
        CancellationToken cancellationToken);

    Task<PositionAssignmentRecord?> GetAssignmentAsync(
        string organizationId,
        string assignmentId,
        CancellationToken cancellationToken);

    Task<PositionAssignmentRecord?> EndAssignmentAsync(
        string organizationId,
        string assignmentId,
        DateOnly endDate,
        int expectedRowVersion,
        DateTimeOffset updatedAt,
        CancellationToken cancellationToken);

    Task<PositionAssignmentRecord?> UpdateAssignmentStatusAsync(
        string organizationId,
        string assignmentId,
        string status,
        int expectedRowVersion,
        DateTimeOffset updatedAt,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<PositionAssignmentRecord>> ListAssignmentsAsync(
        string organizationId,
        string? positionId,
        bool includeEnded,
        CancellationToken cancellationToken);

    Task<int> CountOverlappingPrimaryAssignmentsAsync(
        string organizationId,
        string positionId,
        DateOnly startDate,
        DateOnly? endDate,
        string? excludeAssignmentId,
        CancellationToken cancellationToken);

    Task<PositionVacancyRecord?> GetVacancyAsync(
        string organizationId,
        string positionId,
        DateOnly date,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<PositionVacancyRecord>> ListVacanciesAsync(
        string organizationId,
        DateOnly date,
        CancellationToken cancellationToken);
}

public interface IWorkforceReportingRepository
{
    Task<MemberReportingLineRecord> CreateReportingLineAsync(
        MemberReportingLineRecord record,
        CancellationToken cancellationToken);

    Task<MemberReportingLineRecord?> GetReportingLineAsync(
        string organizationId,
        string reportingLineId,
        CancellationToken cancellationToken);

    Task<MemberReportingLineRecord?> EndReportingLineAsync(
        string organizationId,
        string reportingLineId,
        DateOnly effectiveTo,
        int expectedRowVersion,
        DateTimeOffset updatedAt,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<MemberReportingLineRecord>> ListReportingLinesAsync(
        string organizationId,
        string? reportsKind,
        string? holderId,
        bool includeEnded,
        CancellationToken cancellationToken);

    Task<bool> HasOverlappingAdministrativeLineAsync(
        string organizationId,
        string reportsKind,
        string? reportsHumanMemberId,
        string? reportsAgentId,
        DateOnly effectiveFrom,
        DateOnly? effectiveTo,
        CancellationToken cancellationToken);

    Task<MemberReportingLineRecord?> FindExplicitAdministrativeLineAsync(
        string organizationId,
        string reportsKind,
        string? reportsHumanMemberId,
        string? reportsAgentId,
        DateOnly date,
        CancellationToken cancellationToken);

    Task<PositionAssignmentRecord?> FindPrimaryPositionAssignmentAsync(
        string organizationId,
        string holderKind,
        string? humanMemberId,
        string? agentId,
        DateOnly date,
        CancellationToken cancellationToken);

    Task<PositionReportingRelationshipRecord?> FindAdministrativeReportingAsync(
        string organizationId,
        string positionId,
        DateOnly date,
        CancellationToken cancellationToken);
}

public interface IWorkforcePositionAssignmentService
{
    Task<WorkforceChangeResult<PositionAssignmentRecord>> CreateAssignmentAsync(
        PositionAssignmentCreate create,
        CancellationToken cancellationToken);

    Task<WorkforceChangeResult<PositionAssignmentRecord>> EndAssignmentAsync(
        PositionAssignmentEnd end,
        CancellationToken cancellationToken);

    Task<WorkforceChangeResult<PositionAssignmentRecord>> ActivateAssignmentAsync(
        PositionAssignmentStatusChange change,
        CancellationToken cancellationToken);

    Task<WorkforceChangeResult<PositionAssignmentRecord>> CancelAssignmentAsync(
        PositionAssignmentStatusChange change,
        CancellationToken cancellationToken);

    Task<PositionAssignmentRecord?> GetAssignmentAsync(
        string organizationId,
        string assignmentId,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<PositionAssignmentRecord>> ListAssignmentsAsync(
        string organizationId,
        string? positionId,
        bool includeEnded,
        CancellationToken cancellationToken);

    Task<PositionVacancyRecord?> GetVacancyAsync(
        string organizationId,
        string positionId,
        DateOnly date,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<PositionVacancyRecord>> ListVacanciesAsync(
        string organizationId,
        DateOnly date,
        CancellationToken cancellationToken);
}

public interface IWorkforceMemberReportingService
{
    Task<WorkforceChangeResult<MemberReportingLineRecord>> CreateReportingLineAsync(
        MemberReportingLineCreate create,
        CancellationToken cancellationToken);

    Task<WorkforceChangeResult<MemberReportingLineRecord>> EndReportingLineAsync(
        MemberReportingLineEnd end,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<MemberReportingLineRecord>> ListReportingLinesAsync(
        string organizationId,
        string? reportsKind,
        string? holderId,
        bool includeEnded,
        CancellationToken cancellationToken);

    Task<ReportingResolutionRecord?> ResolveEffectiveReportingAsync(
        string organizationId,
        string reportsKind,
        string? humanMemberId,
        string? agentId,
        DateOnly date,
        CancellationToken cancellationToken);
}
