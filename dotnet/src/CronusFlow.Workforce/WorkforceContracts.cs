namespace CronusFlow.Workforce;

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
