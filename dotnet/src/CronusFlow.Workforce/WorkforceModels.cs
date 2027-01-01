namespace CronusFlow.Workforce;

public static class WorkforceMemberStatuses
{
    public const string Pending = "pending";
    public const string Active = "active";
    public const string OnLeave = "on_leave";
    public const string Ended = "ended";

    public static readonly IReadOnlyList<string> All =
        [Pending, Active, OnLeave, Ended];

    public static bool IsValid(string? value) =>
        value is Pending or Active or OnLeave or Ended;
}

public static class EngagementTypes
{
    public const string Employee = "employee";
    public const string Contractor = "contractor";
    public const string Intern = "intern";
    public const string Volunteer = "volunteer";
    public const string Consultant = "consultant";
    public const string Other = "other";

    public static readonly IReadOnlyList<string> All =
        [Employee, Contractor, Intern, Volunteer, Consultant, Other];

    public static bool IsValid(string? value) =>
        value is Employee or Contractor or Intern or Volunteer or Consultant or Other;
}

public static class EngagementStatuses
{
    public const string Future = "future";
    public const string Active = "active";
    public const string Ended = "ended";
    public const string Cancelled = "cancelled";

    public static readonly IReadOnlyList<string> All =
        [Future, Active, Ended, Cancelled];

    public static bool IsValid(string? value) =>
        value is Future or Active or Ended or Cancelled;
}

public static class ContactPointKinds
{
    public const string WorkEmail = "work_email";
    public const string WorkPhone = "work_phone";
    public const string Mobile = "mobile";
    public const string Address = "address";
    public const string Other = "other";

    public static readonly IReadOnlyList<string> All =
        [WorkEmail, WorkPhone, Mobile, Address, Other];

    public static bool IsValid(string? value) =>
        value is WorkEmail or WorkPhone or Mobile or Address or Other;
}

public static class AgentDefinitionStatuses
{
    public const string Draft = "draft";
    public const string Published = "published";
    public const string Deprecated = "deprecated";

    public static readonly IReadOnlyList<string> All = [Draft, Published, Deprecated];

    public static bool IsValid(string? value) =>
        value is Draft or Published or Deprecated;
}

public static class AgentLifecycles
{
    public const string Provisioned = "provisioned";
    public const string Active = "active";
    public const string Suspended = "suspended";
    public const string Retired = "retired";

    public static readonly IReadOnlyList<string> All =
        [Provisioned, Active, Suspended, Retired];

    public static bool IsValid(string? value) =>
        value is Provisioned or Active or Suspended or Retired;
}

public static class AgentOperationalStatuses
{
    public const string Available = "available";
    public const string Busy = "busy";
    public const string Degraded = "degraded";
    public const string Offline = "offline";
    public const string Disabled = "disabled";

    public static readonly IReadOnlyList<string> All =
        [Available, Busy, Degraded, Offline, Disabled];

    public static bool IsValid(string? value) =>
        value is Available or Busy or Degraded or Offline or Disabled;
}

public static class AgentBindingRoles
{
    public const string Execution = "execution";
    public const string Reporting = "reporting";
    public const string Other = "other";

    public static readonly IReadOnlyList<string> All = [Execution, Reporting, Other];

    public static bool IsValid(string? value) =>
        value is Execution or Reporting or Other;
}

public static class AgentLifecycleEventTypes
{
    public const string Provisioned = "provisioned";
    public const string Activated = "activated";
    public const string Suspended = "suspended";
    public const string Resumed = "resumed";
    public const string Retired = "retired";
    public const string Replaced = "replaced";
    public const string ConfigurationChanged = "configuration_changed";
    public const string CapabilityChanged = "capability_changed";

    public static readonly IReadOnlyList<string> All =
    [
        Provisioned, Activated, Suspended, Resumed, Retired, Replaced,
        ConfigurationChanged, CapabilityChanged,
    ];

    public static bool IsValid(string? value) =>
        value is Provisioned or Activated or Suspended or Resumed or Retired
            or Replaced or ConfigurationChanged or CapabilityChanged;
}

public static class AgentAssignmentTargetKinds
{
    public const string Position = "position";
    public const string Unit = "unit";
    public const string Project = "project";
    public const string Workflow = "workflow";

    public static readonly IReadOnlyList<string> All =
        [Position, Unit, Project, Workflow];

    public static bool IsValid(string? value) =>
        value is Position or Unit or Project or Workflow;
}

public static class AgentAssignmentStatuses
{
    public const string Active = "active";
    public const string Ended = "ended";
    public const string Cancelled = "cancelled";

    public static readonly IReadOnlyList<string> All = [Active, Ended, Cancelled];

    public static bool IsValid(string? value) =>
        value is Active or Ended or Cancelled;
}

public static class JobDefinitionStatuses
{
    public const string Active = "active";
    public const string Archived = "archived";

    public static readonly IReadOnlyList<string> All = [Active, Archived];

    public static bool IsValid(string? value) => value is Active or Archived;
}

public static class JobVersionStatuses
{
    public const string Draft = "draft";
    public const string Active = "active";
    public const string Retired = "retired";

    public static readonly IReadOnlyList<string> All = [Draft, Active, Retired];

    public static bool IsValid(string? value) =>
        value is Draft or Active or Retired;
}

public static class WorkforceLimits
{
    public const int MaxIdLength = 128;
    public const int MaxNameLength = 200;
    public const int MaxCodeLength = 64;
    public const int MaxTextLength = 320;
    public const int MaxDescriptionLength = 1000;
    public const int MaxReasonLength = 500;
    public const int MaxPrincipalIdLength = 128;
    public const int MaxKeyLength = 100;
    public const int MaxDefinitionVersionLength = 40;
    public const int MaxCapabilityCodeLength = 100;
    public const int MaxDutyLength = 1000;
    public const int MaxDuties = 100;
}

public static class WorkforceErrorCodes
{
    public const string ValidationFailed = "workforce.validation_failed";
    public const string NotFound = "workforce.not_found";
    public const string Conflict = "workforce.conflict";
    public const string AlreadyExists = "workforce.already_exists";
    public const string RowVersionConflict = "workforce.row_version_conflict";
    public const string ActiveUserLinkExists = "workforce.active_user_link_exists";
    public const string EngagementOverlap = "workforce.engagement_overlap";
    public const string EngagementDate = "workforce.engagement_date";
    public const string MemberEnded = "workforce.member_ended";
    public const string AgentRetired = "workforce.agent_retired";
    public const string AgentState = "workforce.agent_state";
    public const string ServiceIdentityBound = "workforce.service_identity_bound";
    public const string CapabilityInvalid = "workforce.capability_invalid";
    public const string JobPublishedImmutable = "workforce.job_published_immutable";
    public const string JobVersionOverlap = "workforce.job_version_overlap";
    public const string JobArchived = "workforce.job_archived";
    public const string BridgeRunNotFound = "workforce.bridge_run_not_found";
    public const string PositionCodeExists = "workforce.position_code_exists";
    public const string PositionUnitInvalid = "workforce.position_unit_invalid";
    public const string PositionJobInvalid = "workforce.position_job_invalid";
    public const string PositionClosed = "workforce.position_closed";
    public const string PositionCycle = "workforce.position_reporting_cycle";
    public const string PositionReportingSelf = "workforce.position_reporting_self";
    public const string PositionReportingCurrentExists = "workforce.position_reporting_current_exists";
    public const string PositionResponsibilityOverlap = "workforce.position_responsibility_overlap";
    public const string AssignmentHeadcount = "workforce.assignment_headcount";
    public const string AssignmentHolderInvalid = "workforce.assignment_holder_invalid";
    public const string AssignmentDate = "workforce.assignment_date";
    public const string AssignmentStatus = "workforce.assignment_status";
    public const string ReportingSelf = "workforce.reporting_self";
    public const string ReportingActiveExists = "workforce.reporting_active_exists";
}

public class WorkforceException : Exception
{
    public WorkforceException(int statusCode, string code, string message)
        : base(message)
    {
        StatusCode = statusCode;
        Code = code;
    }

    public int StatusCode { get; }

    public string Code { get; }
}

public sealed class WorkforceValidationException : WorkforceException
{
    public WorkforceValidationException(
        string message,
        string code = WorkforceErrorCodes.ValidationFailed)
        : base(400, code, message)
    {
    }
}

public sealed class WorkforceNotFoundException : WorkforceException
{
    public WorkforceNotFoundException(
        string message,
        string code = WorkforceErrorCodes.NotFound)
        : base(404, code, message)
    {
    }
}

public sealed class WorkforceConflictException : WorkforceException
{
    public WorkforceConflictException(
        string message,
        string code = WorkforceErrorCodes.Conflict)
        : base(409, code, message)
    {
    }
}

public sealed record WorkforceDomainEvent(
    string EventType,
    string OrganizationId,
    string EntityType,
    string EntityId,
    string Action,
    DateTimeOffset OccurredAt,
    string ActorPrincipalId,
    string? Reason = null,
    string? Source = null,
    DateOnly? EffectiveFrom = null,
    DateOnly? EffectiveTo = null,
    string? RelatedEntityId = null);

public sealed record WorkforceChangeResult<T>(
    T Record,
    WorkforceDomainEvent Event);

public interface IWorkforceAuditSink
{
    Task RecordAsync(WorkforceDomainEvent domainEvent, CancellationToken cancellationToken);
}

public sealed record HumanMemberRecord(
    string MemberId,
    string OrganizationId,
    string? UserId,
    string GivenName,
    string? FamilyName,
    string DisplayName,
    string Status,
    string? PrimaryEngagementType,
    DateOnly? EmploymentStartDate,
    DateOnly? EmploymentEndDate,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    int RowVersion);

public sealed record MemberEngagementRecord(
    string EngagementId,
    string OrganizationId,
    string MemberId,
    string EngagementType,
    string Status,
    DateOnly StartDate,
    DateOnly? EndDate,
    string? JobTitleText,
    string? ReasonForEnding,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    int RowVersion);

public sealed record MemberContactPointRecord(
    string ContactPointId,
    string OrganizationId,
    string MemberId,
    string Kind,
    string Value,
    bool IsPrimary,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public sealed record HumanMemberCreate(
    string OrganizationId,
    string GivenName,
    string? FamilyName,
    string? DisplayName,
    string? PrimaryEngagementType,
    DateOnly? EmploymentStartDate,
    DateOnly? EmploymentEndDate,
    string? UserId,
    string ActorPrincipalId);

public sealed record HumanMemberUpdate(
    string OrganizationId,
    string MemberId,
    string GivenName,
    string? FamilyName,
    string? DisplayName,
    string Status,
    string? PrimaryEngagementType,
    DateOnly? EmploymentStartDate,
    DateOnly? EmploymentEndDate,
    int ExpectedRowVersion,
    string ActorPrincipalId);

public sealed record HumanMemberEnd(
    string OrganizationId,
    string MemberId,
    DateOnly EndDate,
    string? Reason,
    int ExpectedRowVersion,
    string ActorPrincipalId);

public sealed record HumanMemberLinkUser(
    string OrganizationId,
    string MemberId,
    string? UserId,
    int ExpectedRowVersion,
    string ActorPrincipalId);

public sealed record MemberEngagementCreate(
    string OrganizationId,
    string MemberId,
    string EngagementType,
    DateOnly StartDate,
    DateOnly? EndDate,
    string? JobTitleText,
    string ActorPrincipalId);

public sealed record MemberEngagementEnd(
    string OrganizationId,
    string EngagementId,
    DateOnly EndDate,
    string? ReasonForEnding,
    int ExpectedRowVersion,
    string ActorPrincipalId);

public sealed record MemberContactPointCreate(
    string OrganizationId,
    string MemberId,
    string Kind,
    string Value,
    bool IsPrimary,
    string ActorPrincipalId);

public sealed record AgentDefinitionRecord(
    string DefinitionId,
    string OrganizationId,
    string Key,
    string Name,
    string Purpose,
    string DefinitionVersion,
    string Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    int RowVersion);

public sealed record AgentDefinitionCreate(
    string OrganizationId,
    string Key,
    string Name,
    string Purpose,
    string DefinitionVersion,
    string ActorPrincipalId);

public sealed record AgentDefinitionStatusChange(
    string OrganizationId,
    string DefinitionId,
    int ExpectedRowVersion,
    string ActorPrincipalId);

public sealed record WorkforceAgentRecord(
    string AgentId,
    string OrganizationId,
    string DefinitionId,
    string DisplayName,
    string Lifecycle,
    int ConfigurationRevision,
    string OperationalStatus,
    string? SuspendedReason,
    DateOnly? EffectiveFrom,
    DateTimeOffset? RetiredAt,
    string? SupersededByAgentId,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    int RowVersion);

public sealed record AgentProvision(
    string OrganizationId,
    string DefinitionId,
    string DisplayName,
    DateOnly? EffectiveFrom,
    string? AgentId,
    string ActorPrincipalId);

public sealed record AgentStateChange(
    string OrganizationId,
    string AgentId,
    int ExpectedRowVersion,
    string ActorPrincipalId,
    string? Reason = null);

public sealed record AgentReplace(
    string OrganizationId,
    string AgentId,
    string SuccessorAgentId,
    int ExpectedRowVersion,
    string ActorPrincipalId,
    string? Reason = null);

public sealed record AgentCapabilityRecord(
    string CapabilityId,
    string OrganizationId,
    string AgentId,
    string CapabilityCode,
    DateTimeOffset CreatedAt);

public sealed record AgentCapabilityChange(
    string OrganizationId,
    string AgentId,
    string CapabilityCode,
    string ActorPrincipalId);

public sealed record AgentServiceBindingRecord(
    string BindingId,
    string OrganizationId,
    string AgentId,
    string ServiceIdentityId,
    string BindingRole,
    DateTimeOffset BoundAt,
    DateTimeOffset? UnboundAt,
    string BoundBy);

public sealed record AgentBindServiceIdentity(
    string OrganizationId,
    string AgentId,
    string ServiceIdentityId,
    string BindingRole,
    string ActorPrincipalId);

public sealed record AgentUnbindServiceIdentity(
    string OrganizationId,
    string BindingId,
    string ActorPrincipalId);

public sealed record AgentLifecycleEventRecord(
    string EventId,
    string OrganizationId,
    string AgentId,
    string EventType,
    string? Reason,
    string ActorPrincipalId,
    DateTimeOffset OccurredAt);

public sealed record AgentAssignmentRecord(
    string AgentAssignmentId,
    string OrganizationId,
    string AgentId,
    string TargetKind,
    string TargetId,
    DateOnly EffectiveFrom,
    DateOnly? EffectiveTo,
    string Status,
    string AssignedBy,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    int RowVersion);

public sealed record AgentAssignmentCreate(
    string OrganizationId,
    string AgentId,
    string TargetKind,
    string TargetId,
    DateOnly EffectiveFrom,
    DateOnly? EffectiveTo,
    string ActorPrincipalId);

public sealed record AgentAssignmentEnd(
    string OrganizationId,
    string AgentAssignmentId,
    DateOnly EffectiveTo,
    int ExpectedRowVersion,
    string ActorPrincipalId);

public sealed record JobDefinitionRecord(
    string JobDefinitionId,
    string OrganizationId,
    string Code,
    string? JobFamily,
    string Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    int RowVersion,
    string? SourceTemplateVersionId = null,
    string? SourceTemplateElementKey = null);

public sealed record JobDefinitionCreate(
    string OrganizationId,
    string Code,
    string? JobFamily,
    string ActorPrincipalId,
    string? SourceTemplateVersionId = null,
    string? SourceTemplateElementKey = null);

public sealed record JobDefinitionStatusChange(
    string OrganizationId,
    string JobDefinitionId,
    int ExpectedRowVersion,
    string ActorPrincipalId);

public sealed record JobDefinitionVersionRecord(
    string JobVersionId,
    string OrganizationId,
    string JobDefinitionId,
    int VersionNo,
    string Title,
    string? Level,
    string? Summary,
    string? Qualifications,
    DateOnly EffectiveFrom,
    DateOnly? EffectiveTo,
    string Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    int RowVersion,
    string? SourceTemplateVersionId = null,
    string? SourceTemplateElementKey = null);

public sealed record JobDefinitionDutyRecord(
    string DutyId,
    string OrganizationId,
    string JobVersionId,
    string Description,
    int SortOrder);

public sealed record JobVersionDetail(
    JobDefinitionVersionRecord Version,
    IReadOnlyList<JobDefinitionDutyRecord> Duties);

public sealed record JobVersionCreate(
    string OrganizationId,
    string JobDefinitionId,
    int VersionNo,
    string Title,
    string? Level,
    string? Summary,
    string? Qualifications,
    DateOnly EffectiveFrom,
    DateOnly? EffectiveTo,
    IReadOnlyList<string> Duties,
    string ActorPrincipalId,
    string? SourceTemplateVersionId = null,
    string? SourceTemplateElementKey = null);

public sealed record JobVersionUpdateDraft(
    string OrganizationId,
    string JobVersionId,
    string Title,
    string? Level,
    string? Summary,
    string? Qualifications,
    DateOnly EffectiveFrom,
    DateOnly? EffectiveTo,
    IReadOnlyList<string> Duties,
    int ExpectedRowVersion,
    string ActorPrincipalId);

public sealed record JobVersionPublish(
    string OrganizationId,
    string JobVersionId,
    int ExpectedRowVersion,
    string ActorPrincipalId);

public sealed record JobVersionEnd(
    string OrganizationId,
    string JobVersionId,
    DateOnly EffectiveTo,
    int ExpectedRowVersion,
    string ActorPrincipalId);

public sealed record BridgeProvenanceRecord(
    string RecordId,
    string RunId,
    string OrganizationId,
    string EntityType,
    string EntityId,
    string SourceKind,
    string SourceId,
    DateTimeOffset CreatedAt);

public sealed record BridgeRunRecord(
    string RunId,
    string OrganizationId,
    string Mode,
    string Status,
    string ActorPrincipalId,
    DateTimeOffset StartedAt,
    DateTimeOffset? CompletedAt,
    string SummaryJson);

public interface IWorkforceMemberRepository
{
    Task<HumanMemberRecord> CreateMemberAsync(
        HumanMemberRecord record,
        CancellationToken cancellationToken);

    Task<HumanMemberRecord?> UpdateMemberAsync(
        HumanMemberRecord record,
        int expectedRowVersion,
        CancellationToken cancellationToken);

    Task<HumanMemberRecord?> EndMemberAsync(
        HumanMemberRecord record,
        DateOnly endDate,
        string? reason,
        int expectedRowVersion,
        DateTimeOffset updatedAt,
        CancellationToken cancellationToken);

    Task<HumanMemberRecord?> GetMemberAsync(
        string organizationId,
        string memberId,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<HumanMemberRecord>> ListMembersAsync(
        string organizationId,
        bool includeEnded,
        CancellationToken cancellationToken);

    Task<bool> HasActiveMemberForUserAsync(
        string organizationId,
        string userId,
        string? excludeMemberId,
        CancellationToken cancellationToken);

    Task<MemberEngagementRecord> CreateEngagementAsync(
        MemberEngagementRecord record,
        CancellationToken cancellationToken);

    Task<MemberEngagementRecord?> EndEngagementAsync(
        string organizationId,
        string engagementId,
        DateOnly endDate,
        string? reasonForEnding,
        int expectedRowVersion,
        DateTimeOffset now,
        CancellationToken cancellationToken);

    Task<MemberEngagementRecord?> GetEngagementAsync(
        string organizationId,
        string engagementId,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<MemberEngagementRecord>> ListEngagementsAsync(
        string organizationId,
        string memberId,
        CancellationToken cancellationToken);

    Task<bool> HasOverlappingEngagementAsync(
        string organizationId,
        string memberId,
        DateOnly startDate,
        DateOnly? endDate,
        string? excludeEngagementId,
        CancellationToken cancellationToken);

    Task<MemberContactPointRecord> AddContactPointAsync(
        MemberContactPointRecord record,
        bool clearOtherPrimaries,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<MemberContactPointRecord>> ListContactPointsAsync(
        string organizationId,
        string memberId,
        CancellationToken cancellationToken);

    Task<int> PurgeAllDataAsync(CancellationToken cancellationToken);

    Task AddBridgeRunAsync(
        BridgeRunRecord run,
        CancellationToken cancellationToken);

    Task UpdateBridgeRunAsync(
        string runId,
        string status,
        DateTimeOffset completedAt,
        string summaryJson,
        CancellationToken cancellationToken);

    Task<BridgeRunRecord?> GetBridgeRunAsync(
        string runId,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<BridgeProvenanceRecord>> ListBridgeRecordsAsync(
        string organizationId,
        string? runId,
        CancellationToken cancellationToken);

    Task AddBridgeRecordAsync(
        BridgeProvenanceRecord record,
        CancellationToken cancellationToken);

    Task RemoveBridgeRecordAsync(
        string recordId,
        CancellationToken cancellationToken);

    Task<bool> DeleteUnreferencedBridgedEntityAsync(
        string entityType,
        string organizationId,
        string entityId,
        CancellationToken cancellationToken);
}

public interface IWorkforceAgentRepository
{
    Task<AgentDefinitionRecord> CreateDefinitionAsync(
        AgentDefinitionRecord record,
        CancellationToken cancellationToken);

    Task<AgentDefinitionRecord?> GetDefinitionAsync(
        string organizationId,
        string definitionId,
        CancellationToken cancellationToken);

    Task<AgentDefinitionRecord?> GetDefinitionByKeyAsync(
        string organizationId,
        string key,
        string definitionVersion,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<AgentDefinitionRecord>> ListDefinitionsAsync(
        string organizationId,
        CancellationToken cancellationToken);

    Task<AgentDefinitionRecord?> UpdateDefinitionStatusAsync(
        string organizationId,
        string definitionId,
        string status,
        int expectedRowVersion,
        DateTimeOffset updatedAt,
        CancellationToken cancellationToken);

    Task<WorkforceAgentRecord> CreateAgentAsync(
        WorkforceAgentRecord record,
        AgentLifecycleEventRecord? lifecycleEvent,
        CancellationToken cancellationToken);

    Task<WorkforceAgentRecord?> GetAgentAsync(
        string organizationId,
        string agentId,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<WorkforceAgentRecord>> ListAgentsAsync(
        string organizationId,
        CancellationToken cancellationToken);

    Task<WorkforceAgentRecord?> UpdateAgentStateAsync(
        string organizationId,
        string agentId,
        string lifecycle,
        string operationalStatus,
        string? suspendedReason,
        DateOnly? effectiveFrom,
        DateTimeOffset? retiredAt,
        string? supersededByAgentId,
        int expectedRowVersion,
        DateTimeOffset updatedAt,
        AgentLifecycleEventRecord? lifecycleEvent,
        CancellationToken cancellationToken);

    Task<WorkforceAgentRecord?> UpdateConfigurationRevisionAsync(
        string organizationId,
        string agentId,
        int expectedRowVersion,
        DateTimeOffset updatedAt,
        CancellationToken cancellationToken);

    Task<bool> HasCapabilityAsync(
        string organizationId,
        string agentId,
        string capabilityCode,
        CancellationToken cancellationToken);

    Task<AgentCapabilityRecord> AddCapabilityAsync(
        AgentCapabilityRecord record,
        AgentLifecycleEventRecord? lifecycleEvent,
        CancellationToken cancellationToken);

    Task<bool> RemoveCapabilityAsync(
        string organizationId,
        string agentId,
        string capabilityCode,
        AgentLifecycleEventRecord? lifecycleEvent,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<AgentCapabilityRecord>> ListCapabilitiesAsync(
        string organizationId,
        string agentId,
        CancellationToken cancellationToken);

    Task<AgentServiceBindingRecord> BindServiceIdentityAsync(
        AgentServiceBindingRecord binding,
        DateTimeOffset now,
        CancellationToken cancellationToken);

    Task<AgentServiceBindingRecord?> UnbindServiceIdentityAsync(
        string organizationId,
        string bindingId,
        DateTimeOffset now,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<AgentServiceBindingRecord>> ListBindingsAsync(
        string organizationId,
        string agentId,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<AgentLifecycleEventRecord>> ListLifecycleEventsAsync(
        string organizationId,
        string agentId,
        CancellationToken cancellationToken);

    Task<AgentAssignmentRecord> CreateAssignmentAsync(
        AgentAssignmentRecord record,
        CancellationToken cancellationToken);

    Task<AgentAssignmentRecord?> EndAssignmentAsync(
        string organizationId,
        string assignmentId,
        DateOnly effectiveTo,
        int expectedRowVersion,
        DateTimeOffset updatedAt,
        CancellationToken cancellationToken);

    Task<AgentAssignmentRecord?> GetAssignmentAsync(
        string organizationId,
        string assignmentId,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<AgentAssignmentRecord>> ListAssignmentsAsync(
        string organizationId,
        string agentId,
        CancellationToken cancellationToken);
}

public interface IWorkforceJobRepository
{
    Task<JobDefinitionRecord> CreateJobDefinitionAsync(
        JobDefinitionRecord record,
        CancellationToken cancellationToken);

    Task<JobDefinitionRecord?> GetJobDefinitionAsync(
        string organizationId,
        string jobDefinitionId,
        CancellationToken cancellationToken);

    Task<JobDefinitionRecord?> GetJobDefinitionByCodeAsync(
        string organizationId,
        string code,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<JobDefinitionRecord>> ListJobDefinitionsAsync(
        string organizationId,
        bool includeArchived,
        CancellationToken cancellationToken);

    Task<JobDefinitionRecord?> ArchiveJobDefinitionAsync(
        string organizationId,
        string jobDefinitionId,
        int expectedRowVersion,
        DateTimeOffset updatedAt,
        CancellationToken cancellationToken);

    Task<JobVersionDetail> CreateVersionAsync(
        JobDefinitionVersionRecord version,
        IReadOnlyList<JobDefinitionDutyRecord> duties,
        CancellationToken cancellationToken);

    Task<JobVersionDetail?> GetVersionAsync(
        string organizationId,
        string jobVersionId,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<JobVersionDetail>> ListVersionsAsync(
        string organizationId,
        string jobDefinitionId,
        CancellationToken cancellationToken);

    Task<JobVersionDetail?> UpdateDraftVersionAsync(
        JobDefinitionVersionRecord version,
        IReadOnlyList<JobDefinitionDutyRecord> duties,
        int expectedRowVersion,
        CancellationToken cancellationToken);

    Task<JobVersionDetail?> PublishVersionAsync(
        string organizationId,
        string jobVersionId,
        int expectedRowVersion,
        DateTimeOffset updatedAt,
        CancellationToken cancellationToken);

    Task<JobVersionDetail?> EndVersionAsync(
        string organizationId,
        string jobVersionId,
        DateOnly effectiveTo,
        int expectedRowVersion,
        DateTimeOffset updatedAt,
        CancellationToken cancellationToken);

    Task<JobVersionDetail?> GetVersionAtDateAsync(
        string organizationId,
        string jobDefinitionId,
        DateOnly date,
        CancellationToken cancellationToken);
}

public interface IWorkforceMemberService
{
    Task<WorkforceChangeResult<HumanMemberRecord>> CreateMemberAsync(
        HumanMemberCreate create,
        CancellationToken cancellationToken);

    Task<WorkforceChangeResult<HumanMemberRecord>> UpdateMemberAsync(
        HumanMemberUpdate update,
        CancellationToken cancellationToken);

    Task<WorkforceChangeResult<HumanMemberRecord>> EndMemberAsync(
        HumanMemberEnd end,
        CancellationToken cancellationToken);

    Task<WorkforceChangeResult<HumanMemberRecord>> LinkUserAsync(
        HumanMemberLinkUser link,
        CancellationToken cancellationToken);

    Task<HumanMemberRecord?> GetMemberAsync(
        string organizationId,
        string memberId,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<HumanMemberRecord>> ListMembersAsync(
        string organizationId,
        bool includeEnded,
        CancellationToken cancellationToken);

    Task<WorkforceChangeResult<MemberEngagementRecord>> AddEngagementAsync(
        MemberEngagementCreate create,
        CancellationToken cancellationToken);

    Task<WorkforceChangeResult<MemberEngagementRecord>> EndEngagementAsync(
        MemberEngagementEnd end,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<MemberEngagementRecord>> ListEngagementsAsync(
        string organizationId,
        string memberId,
        CancellationToken cancellationToken);

    Task<WorkforceChangeResult<MemberContactPointRecord>> AddContactPointAsync(
        MemberContactPointCreate create,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<MemberContactPointRecord>> ListContactPointsAsync(
        string organizationId,
        string memberId,
        CancellationToken cancellationToken);
}

public interface IWorkforceAgentService
{
    Task<WorkforceChangeResult<AgentDefinitionRecord>> CreateDefinitionAsync(
        AgentDefinitionCreate create,
        CancellationToken cancellationToken);

    Task<WorkforceChangeResult<AgentDefinitionRecord>> PublishDefinitionAsync(
        AgentDefinitionStatusChange change,
        CancellationToken cancellationToken);

    Task<WorkforceChangeResult<AgentDefinitionRecord>> DeprecateDefinitionAsync(
        AgentDefinitionStatusChange change,
        CancellationToken cancellationToken);

    Task<AgentDefinitionRecord?> GetDefinitionAsync(
        string organizationId,
        string definitionId,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<AgentDefinitionRecord>> ListDefinitionsAsync(
        string organizationId,
        CancellationToken cancellationToken);

    Task<WorkforceChangeResult<WorkforceAgentRecord>> ProvisionAgentAsync(
        AgentProvision provision,
        CancellationToken cancellationToken);

    Task<WorkforceChangeResult<WorkforceAgentRecord>> ActivateAgentAsync(
        AgentStateChange change,
        CancellationToken cancellationToken);

    Task<WorkforceChangeResult<WorkforceAgentRecord>> SuspendAgentAsync(
        AgentStateChange change,
        CancellationToken cancellationToken);

    Task<WorkforceChangeResult<WorkforceAgentRecord>> ResumeAgentAsync(
        AgentStateChange change,
        CancellationToken cancellationToken);

    Task<WorkforceChangeResult<WorkforceAgentRecord>> RetireAgentAsync(
        AgentStateChange change,
        CancellationToken cancellationToken);

    Task<WorkforceChangeResult<WorkforceAgentRecord>> ReplaceAgentAsync(
        AgentReplace replace,
        CancellationToken cancellationToken);

    Task<WorkforceChangeResult<WorkforceAgentRecord>> UpdateConfigurationAsync(
        AgentStateChange change,
        CancellationToken cancellationToken);

    Task<WorkforceAgentRecord?> GetAgentAsync(
        string organizationId,
        string agentId,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<WorkforceAgentRecord>> ListAgentsAsync(
        string organizationId,
        CancellationToken cancellationToken);

    Task<WorkforceChangeResult<AgentCapabilityRecord>> AddCapabilityAsync(
        AgentCapabilityChange change,
        CancellationToken cancellationToken);

    Task<bool> RemoveCapabilityAsync(
        AgentCapabilityChange change,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<AgentCapabilityRecord>> ListCapabilitiesAsync(
        string organizationId,
        string agentId,
        CancellationToken cancellationToken);

    Task<WorkforceChangeResult<AgentServiceBindingRecord>> BindServiceIdentityAsync(
        AgentBindServiceIdentity bind,
        CancellationToken cancellationToken);

    Task<WorkforceChangeResult<AgentServiceBindingRecord>> UnbindServiceIdentityAsync(
        AgentUnbindServiceIdentity unbind,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<AgentServiceBindingRecord>> ListBindingsAsync(
        string organizationId,
        string agentId,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<AgentLifecycleEventRecord>> ListLifecycleEventsAsync(
        string organizationId,
        string agentId,
        CancellationToken cancellationToken);

    Task<WorkforceChangeResult<AgentAssignmentRecord>> AssignAgentAsync(
        AgentAssignmentCreate create,
        CancellationToken cancellationToken);

    Task<WorkforceChangeResult<AgentAssignmentRecord>> EndAssignmentAsync(
        AgentAssignmentEnd end,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<AgentAssignmentRecord>> ListAssignmentsAsync(
        string organizationId,
        string agentId,
        CancellationToken cancellationToken);
}

public interface IWorkforceJobService
{
    Task<WorkforceChangeResult<JobDefinitionRecord>> CreateDefinitionAsync(
        JobDefinitionCreate create,
        CancellationToken cancellationToken);

    Task<WorkforceChangeResult<JobDefinitionRecord>> ArchiveDefinitionAsync(
        JobDefinitionStatusChange change,
        CancellationToken cancellationToken);

    Task<JobDefinitionRecord?> GetDefinitionAsync(
        string organizationId,
        string jobDefinitionId,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<JobDefinitionRecord>> ListDefinitionsAsync(
        string organizationId,
        bool includeArchived,
        CancellationToken cancellationToken);

    Task<WorkforceChangeResult<JobVersionDetail>> CreateVersionAsync(
        JobVersionCreate create,
        CancellationToken cancellationToken);

    Task<WorkforceChangeResult<JobVersionDetail>> UpdateDraftVersionAsync(
        JobVersionUpdateDraft update,
        CancellationToken cancellationToken);

    Task<WorkforceChangeResult<JobVersionDetail>> PublishVersionAsync(
        JobVersionPublish publish,
        CancellationToken cancellationToken);

    Task<WorkforceChangeResult<JobVersionDetail>> EndVersionAsync(
        JobVersionEnd end,
        CancellationToken cancellationToken);

    Task<JobVersionDetail?> GetVersionAsync(
        string organizationId,
        string jobVersionId,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<JobVersionDetail>> ListVersionsAsync(
        string organizationId,
        string jobDefinitionId,
        CancellationToken cancellationToken);

    Task<JobVersionDetail?> GetVersionAtDateAsync(
        string organizationId,
        string jobDefinitionId,
        DateOnly date,
        CancellationToken cancellationToken);
}
