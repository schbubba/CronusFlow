using StoryForge.Data;

namespace StoryForge.Operations.Data;

internal sealed class AutomationIdentityDesignationEntity : IOrganizationScopedEntity
{
    public string OrganizationId { get; set; } = string.Empty;
    public string ServiceIdentityId { get; set; } = string.Empty;
    public string? DesignatedByUserId { get; set; }
    public string DesignatedAt { get; set; } = string.Empty;
    public string UpdatedAt { get; set; } = string.Empty;
}

internal sealed class BusinessEventDuplicateEntity : IOrganizationScopedEntity
{
    public string OrganizationId { get; set; } = string.Empty;
    public string EventKey { get; set; } = string.Empty;
    public string EventType { get; set; } = string.Empty;
    public int DuplicateCount { get; set; }
    public string FirstDuplicateAt { get; set; } = string.Empty;
    public string LastDuplicateAt { get; set; } = string.Empty;
}

internal sealed class BusinessEventMaintenanceEntity
{
    public int? Singleton { get; set; }
}

internal sealed class BusinessEventEntity : IOrganizationScopedEntity
{
    public long? Sequence { get; set; }
    public string EventId { get; set; } = string.Empty;
    public string OrganizationId { get; set; } = string.Empty;
    public string EventType { get; set; } = string.Empty;
    public string SubjectType { get; set; } = string.Empty;
    public string SubjectId { get; set; } = string.Empty;
    public string Source { get; set; } = string.Empty;
    public string? CorrelationId { get; set; }
    public string EventKey { get; set; } = string.Empty;
    public string PayloadJson { get; set; } = string.Empty;
    public string OccurredAt { get; set; } = string.Empty;
    public string CreatedAt { get; set; } = string.Empty;
}

internal sealed class CalendarEntity : IOrganizationScopedEntity
{
    public string? CalendarId { get; set; }
    public string OrganizationId { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public string TimeZone { get; set; } = string.Empty;
    public string WeeklyWindowsJson { get; set; } = string.Empty;
    public string DateOverridesJson { get; set; } = string.Empty;
    public string DatedExceptionsJson { get; set; } = string.Empty;
    public string ClosuresJson { get; set; } = string.Empty;
    public int Version { get; set; }
    public string CreatedAt { get; set; } = string.Empty;
    public string UpdatedAt { get; set; } = string.Empty;
}

internal sealed class CommitmentBreachEntity : IOrganizationScopedEntity
{
    public string? CommitmentId { get; set; }
    public string OrganizationId { get; set; } = string.Empty;
    public string OperationId { get; set; } = string.Empty;
    public string DueAt { get; set; } = string.Empty;
    public string BreachedAt { get; set; } = string.Empty;
    public string ReasonCode { get; set; } = string.Empty;
    public string ConditionKey { get; set; } = string.Empty;
    public string CreatedAt { get; set; } = string.Empty;
}

internal sealed class CommitmentRiskPolicyEntity : IOrganizationScopedEntity
{
    public string OrganizationId { get; set; } = string.Empty;
    public string OperationTypeKey { get; set; } = string.Empty;
    public int AtRiskLeadSeconds { get; set; }
    public int RequireIncompleteWork { get; set; }
    public string UpdatedAt { get; set; } = string.Empty;
}

internal sealed class CommitmentEntity : IOrganizationScopedEntity
{
    public string? CommitmentId { get; set; }
    public string OrganizationId { get; set; } = string.Empty;
    public string OperationId { get; set; } = string.Empty;
    public string Kind { get; set; } = string.Empty;
    public string? Title { get; set; }
    public string? DueAt { get; set; }
    public string? ServiceWindowStart { get; set; }
    public string? ServiceWindowEnd { get; set; }
    public string TimeZone { get; set; } = string.Empty;
    public string? ResponsiblePartyId { get; set; }
    public string State { get; set; } = string.Empty;
    public string CreatedAt { get; set; } = string.Empty;
    public string UpdatedAt { get; set; } = string.Empty;
    public string? FulfilledAt { get; set; }
    public string? CancelledAt { get; set; }
    public string? CancellationReasonCode { get; set; }
    public string? CalendarId { get; set; }
    public string DeadlineKind { get; set; } = string.Empty;
    public int? DeadlineAmount { get; set; }
    public string? DeadlineAnchorAt { get; set; }
}

internal sealed class IntegrationActionExceptionEntity : IOrganizationScopedEntity
{
    public string OrganizationId { get; set; } = string.Empty;
    public string ExceptionId { get; set; } = string.Empty;
    public string ActionId { get; set; } = string.Empty;
    public string ConnectionId { get; set; } = string.Empty;
    public string WorkItemId { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public string ReasonCode { get; set; } = string.Empty;
    public string Detail { get; set; } = string.Empty;
    public string? ResolutionNote { get; set; }
    public string CreatedAt { get; set; } = string.Empty;
    public string UpdatedAt { get; set; } = string.Empty;
    public string? ResolvedAt { get; set; }
}

internal sealed class IntegrationActionOutboxEntity : IOrganizationScopedEntity
{
    public string OrganizationId { get; set; } = string.Empty;
    public string ActionId { get; set; } = string.Empty;
    public string ConnectionId { get; set; } = string.Empty;
    public string Operation { get; set; } = string.Empty;
    public string? RuleId { get; set; }
    public string? SourceEventId { get; set; }
    public string SourceType { get; set; } = string.Empty;
    public string SourceId { get; set; } = string.Empty;
    public string TargetJson { get; set; } = string.Empty;
    public string RequestJson { get; set; } = string.Empty;
    public string IdempotencyKey { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public int Attempts { get; set; }
    public int TimeoutSeconds { get; set; }
    public string? LeaseOwner { get; set; }
    public string? LeaseExpiresAt { get; set; }
    public string? NextAttemptAt { get; set; }
    public string? LastErrorCode { get; set; }
    public string? LastError { get; set; }
    public string? ExternalId { get; set; }
    public string? ExternalFreshnessAt { get; set; }
    public string? ResponseJson { get; set; }
    public string? ExceptionWorkItemId { get; set; }
    public string CreatedAt { get; set; } = string.Empty;
    public string UpdatedAt { get; set; } = string.Empty;
    public string? CompletedAt { get; set; }
}

internal sealed class IntegrationConnectionGrantEntity : IOrganizationScopedEntity
{
    public string OrganizationId { get; set; } = string.Empty;
    public string GrantId { get; set; } = string.Empty;
    public string ConnectionId { get; set; } = string.Empty;
    public string GranteeType { get; set; } = string.Empty;
    public string GranteeId { get; set; } = string.Empty;
    public string OperationsJson { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public int Version { get; set; }
    public string CreatedAt { get; set; } = string.Empty;
    public string UpdatedAt { get; set; } = string.Empty;
}

internal sealed class IntegrationConnectionEntity : IOrganizationScopedEntity
{
    public string OrganizationId { get; set; } = string.Empty;
    public string ConnectionId { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string AdapterKind { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public string SecretReference { get; set; } = string.Empty;
    public string ConfigJson { get; set; } = string.Empty;
    public int Version { get; set; }
    public string CreatedAt { get; set; } = string.Empty;
    public string UpdatedAt { get; set; } = string.Empty;
}

internal sealed class IntegrationInboundEndpointEntity : IOrganizationScopedEntity
{
    public string OrganizationId { get; set; } = string.Empty;
    public string EndpointId { get; set; } = string.Empty;
    public string ConnectionId { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string MappingType { get; set; } = string.Empty;
    public string MappingConfigJson { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public int MaxBodyBytes { get; set; }
    public int RateLimitPerMinute { get; set; }
    public int ReplayWindowSeconds { get; set; }
    public int Version { get; set; }
    public string CreatedAt { get; set; } = string.Empty;
    public string UpdatedAt { get; set; } = string.Empty;
}

internal sealed class IntegrationInboundReceiptEntity : IOrganizationScopedEntity
{
    public string OrganizationId { get; set; } = string.Empty;
    public string ReceiptId { get; set; } = string.Empty;
    public string EndpointId { get; set; } = string.Empty;
    public string ConnectionId { get; set; } = string.Empty;
    public string? ProviderEventId { get; set; }
    public string Status { get; set; } = string.Empty;
    public string? ReasonCode { get; set; }
    public string? DedupeKey { get; set; }
    public string? PayloadHash { get; set; }
    public long PayloadBytes { get; set; }
    public string ReceivedAt { get; set; } = string.Empty;
}

internal sealed class OperationLinkEntity : IOrganizationScopedEntity
{
    public string OrganizationId { get; set; } = string.Empty;
    public string LinkId { get; set; } = string.Empty;
    public string? OperationId { get; set; }
    public string SourceType { get; set; } = string.Empty;
    public string SourceId { get; set; } = string.Empty;
    public string TargetType { get; set; } = string.Empty;
    public string TargetId { get; set; } = string.Empty;
    public int? TargetVersion { get; set; }
    public string Relation { get; set; } = string.Empty;
    public string? CreatedByUserId { get; set; }
    public string CreatedAt { get; set; } = string.Empty;
}

internal sealed class OperationRunInboxEntity : IOrganizationScopedEntity, IProjectScopedEntity
{
    public string OrganizationId { get; set; } = string.Empty;
    public string RunId { get; set; } = string.Empty;
    public long RunSequence { get; set; }
    public string InboxId { get; set; } = string.Empty;
    public string? ProjectId { get; set; }
    public string EventType { get; set; } = string.Empty;
    public string? Status { get; set; }
    public string? WaitingStepId { get; set; }
    public string OccurredAt { get; set; } = string.Empty;
    public string ObservedAt { get; set; } = string.Empty;
}

internal sealed class OperationRunStateEntity : IOrganizationScopedEntity, IProjectScopedEntity
{
    public string OrganizationId { get; set; } = string.Empty;
    public string RunId { get; set; } = string.Empty;
    public string? ProjectId { get; set; }
    public string? Status { get; set; }
    public string? WaitingStepId { get; set; }
    public long LastSequence { get; set; }
    public string ObservedAt { get; set; } = string.Empty;
}

internal sealed class OperationTimelineEntity : IOrganizationScopedEntity
{
    public long? Sequence { get; set; }
    public string TimelineId { get; set; } = string.Empty;
    public string OrganizationId { get; set; } = string.Empty;
    public string? OperationId { get; set; }
    public string EntityType { get; set; } = string.Empty;
    public string EntityId { get; set; } = string.Empty;
    public string EventType { get; set; } = string.Empty;
    public string ActorType { get; set; } = string.Empty;
    public string? ActorId { get; set; }
    public string SummaryCode { get; set; } = string.Empty;
    public string MetadataJson { get; set; } = string.Empty;
    public string OccurredAt { get; set; } = string.Empty;
}

internal sealed class OperationTypeVersionEntity : IOrganizationScopedEntity
{
    public string OrganizationId { get; set; } = string.Empty;
    public string TypeKey { get; set; } = string.Empty;
    public int Version { get; set; }
    public string Label { get; set; } = string.Empty;
    public string? Description { get; set; }
    public string SchemaJson { get; set; } = string.Empty;
    public string State { get; set; } = string.Empty;
    public string CreatedAt { get; set; } = string.Empty;
    public string UpdatedAt { get; set; } = string.Empty;
    public string? PublishedAt { get; set; }
    public string? DisabledAt { get; set; }
}

internal sealed class OperationEntity : IOrganizationScopedEntity
{
    public string? OperationId { get; set; }
    public string OrganizationId { get; set; } = string.Empty;
    public string OperationTypeKey { get; set; } = string.Empty;
    public int OperationTypeVersion { get; set; }
    public string Title { get; set; } = string.Empty;
    public string? Description { get; set; }
    public string State { get; set; } = string.Empty;
    public string Priority { get; set; } = string.Empty;
    public string? CoordinatorUserId { get; set; }
    public string? PartyId { get; set; }
    public string FieldsJson { get; set; } = string.Empty;
    public string? OutcomeCode { get; set; }
    public string? CancellationReasonCode { get; set; }
    public string CreatedAt { get; set; } = string.Empty;
    public string UpdatedAt { get; set; } = string.Empty;
    public string? ClosedAt { get; set; }
    public string? CancelledAt { get; set; }
}

internal sealed class OperationsIdempotencyKeyEntity : IOrganizationScopedEntity
{
    public string OrganizationId { get; set; } = string.Empty;
    public string IdempotencyKey { get; set; } = string.Empty;
    public string RequestFingerprint { get; set; } = string.Empty;
    public int ResponseStatus { get; set; }
    public string? ResponseContentType { get; set; }
    public string? ResponseLocation { get; set; }
    public string? ResponseBody { get; set; }
    public string? ResourceId { get; set; }
    public string CreatedAt { get; set; } = string.Empty;
}

internal sealed class OperationsOutboxEntity : IOrganizationScopedEntity, IProjectScopedEntity
{
    public string OrganizationId { get; set; } = string.Empty;
    public string OutboxId { get; set; } = string.Empty;
    public string SourceType { get; set; } = string.Empty;
    public string SourceId { get; set; } = string.Empty;
    public string? OperationId { get; set; }
    public string? WorkItemId { get; set; }
    public string ProjectId { get; set; } = string.Empty;
    public string WorkflowId { get; set; } = string.Empty;
    public string WorkflowVersion { get; set; } = string.Empty;
    public string InputsJson { get; set; } = string.Empty;
    public string? Provider { get; set; }
    public string? Model { get; set; }
    public string? ConnectionsJson { get; set; }
    public string RequestKey { get; set; } = string.Empty;
    public string ActorType { get; set; } = string.Empty;
    public string? ActorId { get; set; }
    public string ActorName { get; set; } = string.Empty;
    public string? ActorUserId { get; set; }
    public string? ActorServiceIdentityId { get; set; }
    public string? ActorAgentId { get; set; }
    public string ActorScopesJson { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public int Attempts { get; set; }
    public string? LeaseOwner { get; set; }
    public string? LeaseExpiresAt { get; set; }
    public string NextAttemptAt { get; set; } = string.Empty;
    public string? LastError { get; set; }
    public string? RunId { get; set; }
    public string CreatedAt { get; set; } = string.Empty;
    public string UpdatedAt { get; set; } = string.Empty;
    public string? DispatchedAt { get; set; }
}

internal sealed class OperationsReportOutboxEntity : IOrganizationScopedEntity, IProjectScopedEntity
{
    public string OrganizationId { get; set; } = string.Empty;
    public string OutboxId { get; set; } = string.Empty;
    public string RuleRunId { get; set; } = string.Empty;
    public string RuleId { get; set; } = string.Empty;
    public int RuleVersion { get; set; }
    public int ActionIndex { get; set; }
    public string RequestKey { get; set; } = string.Empty;
    public string? ProjectId { get; set; }
    public string ReportKey { get; set; } = string.Empty;
    public int DefinitionVersion { get; set; }
    public string TemplateKey { get; set; } = string.Empty;
    public int TemplateVersion { get; set; }
    public string Format { get; set; } = string.Empty;
    public string? ParametersJson { get; set; }
    public string? TimeZone { get; set; }
    public string? Locale { get; set; }
    public string TriggeredAt { get; set; } = string.Empty;
    public string AuthorityUserId { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public int Attempts { get; set; }
    public string? LeaseOwner { get; set; }
    public string? LeaseExpiresAt { get; set; }
    public string NextAttemptAt { get; set; } = string.Empty;
    public string? LastErrorCode { get; set; }
    public string? GenerationId { get; set; }
    public string CreatedAt { get; set; } = string.Empty;
    public string UpdatedAt { get; set; } = string.Empty;
    public string? DispatchedAt { get; set; }
}

internal sealed class OperationsSavedViewEntity : IOrganizationScopedEntity
{
    public string OrganizationId { get; set; } = string.Empty;
    public string ViewId { get; set; } = string.Empty;
    public string OwnerUserId { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string ViewType { get; set; } = string.Empty;
    public string FiltersJson { get; set; } = string.Empty;
    public string DisplayJson { get; set; } = string.Empty;
    public int Shared { get; set; }
    public int Version { get; set; }
    public string CreatedAt { get; set; } = string.Empty;
    public string UpdatedAt { get; set; } = string.Empty;
}

internal sealed class OrganizationTimeZoneEntity : IOrganizationScopedEntity
{
    public string OrganizationId { get; set; } = string.Empty;
    public string TimeZone { get; set; } = string.Empty;
    public string UpdatedAt { get; set; } = string.Empty;
    public string? UpdatedByUserId { get; set; }
}

internal sealed class PartyEntity : IOrganizationScopedEntity
{
    public string? PartyId { get; set; }
    public string OrganizationId { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string Kind { get; set; } = string.Empty;
    public string? ContactReference { get; set; }
    public string? LinkedRecordId { get; set; }
    public string CreatedAt { get; set; } = string.Empty;
    public string UpdatedAt { get; set; } = string.Empty;
}

internal sealed class QueueMemberEntity : IOrganizationScopedEntity
{
    public string OrganizationId { get; set; } = string.Empty;
    public string QueueId { get; set; } = string.Empty;
    public string UserId { get; set; } = string.Empty;
    public string CreatedAt { get; set; } = string.Empty;
}

internal sealed class QueueEntity : IOrganizationScopedEntity
{
    public string? QueueId { get; set; }
    public string OrganizationId { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public string Status { get; set; } = string.Empty;
    public string CreatedAt { get; set; } = string.Empty;
    public string UpdatedAt { get; set; } = string.Empty;
    public string? DisabledAt { get; set; }
}

internal sealed class RecordIndexEntity : IOrganizationScopedEntity
{
    public string OrganizationId { get; set; } = string.Empty;
    public string RecordId { get; set; } = string.Empty;
    public string FieldName { get; set; } = string.Empty;
    public string ValueText { get; set; } = string.Empty;
}

internal sealed class RecordRelationEntity : IOrganizationScopedEntity
{
    public string OrganizationId { get; set; } = string.Empty;
    public string RecordId { get; set; } = string.Empty;
    public string RelationName { get; set; } = string.Empty;
    public string TargetType { get; set; } = string.Empty;
    public string TargetId { get; set; } = string.Empty;
    public string? TargetTypeKey { get; set; }
    public string CreatedAt { get; set; } = string.Empty;
}

internal sealed class RecordTypeVersionEntity : IOrganizationScopedEntity
{
    public string OrganizationId { get; set; } = string.Empty;
    public string TypeKey { get; set; } = string.Empty;
    public int Version { get; set; }
    public string Label { get; set; } = string.Empty;
    public string? Description { get; set; }
    public string SchemaJson { get; set; } = string.Empty;
    public string State { get; set; } = string.Empty;
    public string CreatedAt { get; set; } = string.Empty;
    public string UpdatedAt { get; set; } = string.Empty;
    public string? PublishedAt { get; set; }
    public string? DisabledAt { get; set; }
}

internal sealed class RecordEntity : IOrganizationScopedEntity
{
    public string? RecordId { get; set; }
    public string OrganizationId { get; set; } = string.Empty;
    public string RecordTypeKey { get; set; } = string.Empty;
    public int RecordTypeVersion { get; set; }
    public string OperationId { get; set; } = string.Empty;
    public string State { get; set; } = string.Empty;
    public string FieldsJson { get; set; } = string.Empty;
    public string? OwnerUserId { get; set; }
    public string CreatedAt { get; set; } = string.Empty;
    public string UpdatedAt { get; set; } = string.Empty;
}

internal sealed class ReservationSetEntity : IOrganizationScopedEntity
{
    public string? ReservationSetId { get; set; }
    public string OrganizationId { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public int Version { get; set; }
    public string? OperationId { get; set; }
    public string? CommitmentId { get; set; }
    public string? WorkItemId { get; set; }
    public string? HoldExpiresAt { get; set; }
    public string CreatedAt { get; set; } = string.Empty;
    public string UpdatedAt { get; set; } = string.Empty;
    public string? CancelledAt { get; set; }
    public string? FulfilledAt { get; set; }
    public string? NoShowAt { get; set; }
}

internal sealed class ReservationEntity : IOrganizationScopedEntity
{
    public string? ReservationId { get; set; }
    public string OrganizationId { get; set; } = string.Empty;
    public string ReservationSetId { get; set; } = string.Empty;
    public string ResourceId { get; set; } = string.Empty;
    public string ResourceTypeId { get; set; } = string.Empty;
    public string? OperationId { get; set; }
    public string? CommitmentId { get; set; }
    public string? WorkItemId { get; set; }
    public int Quantity { get; set; }
    public string StartAt { get; set; } = string.Empty;
    public string EndAt { get; set; } = string.Empty;
    public string BlockedStartAt { get; set; } = string.Empty;
    public string BlockedEndAt { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public int Version { get; set; }
    public string? HoldExpiresAt { get; set; }
    public int SetupBufferSeconds { get; set; }
    public int TeardownBufferSeconds { get; set; }
    public int MinGapSeconds { get; set; }
    public string CreatedAt { get; set; } = string.Empty;
    public string UpdatedAt { get; set; } = string.Empty;
}

internal sealed class ResourceTypeEntity : IOrganizationScopedEntity
{
    public string? ResourceTypeId { get; set; }
    public string OrganizationId { get; set; } = string.Empty;
    public string TypeKey { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public string CapacityShape { get; set; } = string.Empty;
    public int MaxCapacity { get; set; }
    public int DefaultCapacity { get; set; }
    public int AllowSameOperationOverlap { get; set; }
    public int DefaultSetupBufferSeconds { get; set; }
    public int DefaultTeardownBufferSeconds { get; set; }
    public int DefaultMinGapSeconds { get; set; }
    public int Version { get; set; }
    public string CreatedAt { get; set; } = string.Empty;
    public string UpdatedAt { get; set; } = string.Empty;
}

internal sealed class ResourceEntity : IOrganizationScopedEntity
{
    public string? ResourceId { get; set; }
    public string OrganizationId { get; set; } = string.Empty;
    public string ResourceTypeId { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public string Status { get; set; } = string.Empty;
    public string TimeZone { get; set; } = string.Empty;
    public string? CalendarId { get; set; }
    public string? ReferenceType { get; set; }
    public string? ReferenceId { get; set; }
    public int Capacity { get; set; }
    public string? Location { get; set; }
    public string WeeklyWindowsJson { get; set; } = string.Empty;
    public string ExceptionsJson { get; set; } = string.Empty;
    public int SetupBufferSeconds { get; set; }
    public int TeardownBufferSeconds { get; set; }
    public int MinGapSeconds { get; set; }
    public int AllowSameOperationOverlap { get; set; }
    public int Version { get; set; }
    public string CreatedAt { get; set; } = string.Empty;
    public string UpdatedAt { get; set; } = string.Empty;
}

internal sealed class RuleEventCursorEntity : IOrganizationScopedEntity
{
    public string OrganizationId { get; set; } = string.Empty;
    public long LastSequence { get; set; }
    public string UpdatedAt { get; set; } = string.Empty;
}

internal sealed class RuleRunActionEntity : IOrganizationScopedEntity
{
    public string? RuleRunActionId { get; set; }
    public string OrganizationId { get; set; } = string.Empty;
    public string RuleRunId { get; set; } = string.Empty;
    public int ActionIndex { get; set; }
    public string ActionKind { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public string? TargetType { get; set; }
    public string? TargetId { get; set; }
    public string? ResultCode { get; set; }
    public string ResultJson { get; set; } = string.Empty;
    public string CreatedAt { get; set; } = string.Empty;
    public string UpdatedAt { get; set; } = string.Empty;
}

internal sealed class RuleRunEntity : IOrganizationScopedEntity
{
    public string? RuleRunId { get; set; }
    public string OrganizationId { get; set; } = string.Empty;
    public string RuleId { get; set; } = string.Empty;
    public int RuleVersion { get; set; }
    public string? TriggerId { get; set; }
    public string? EventId { get; set; }
    public long? EventSequence { get; set; }
    public string TriggerOrEventKey { get; set; } = string.Empty;
    public string StateReadAt { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public string? Outcome { get; set; }
    public string ActionResultsJson { get; set; } = string.Empty;
    public int AttemptCount { get; set; }
    public string? FailureCode { get; set; }
    public string AutomationIdentityId { get; set; } = string.Empty;
    public string? ClaimOwner { get; set; }
    public string? LeaseToken { get; set; }
    public string? LeaseExpiresAt { get; set; }
    public string? ExceptionWorkItemId { get; set; }
    public string CreatedAt { get; set; } = string.Empty;
    public string UpdatedAt { get; set; } = string.Empty;
}

internal sealed class RuleVersionEntity : IOrganizationScopedEntity
{
    public string OrganizationId { get; set; } = string.Empty;
    public string RuleId { get; set; } = string.Empty;
    public int Version { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public string TriggerJson { get; set; } = string.Empty;
    public string ConditionsJson { get; set; } = string.Empty;
    public string ActionsJson { get; set; } = string.Empty;
    public string AutomationIdentityId { get; set; } = string.Empty;
    public string CatalogueVersion { get; set; } = string.Empty;
    public string CreatedAt { get; set; } = string.Empty;
    public string? ReportingAuthorityUserId { get; set; }
}

internal sealed class RuleEntity : IOrganizationScopedEntity
{
    public string? RuleId { get; set; }
    public string OrganizationId { get; set; } = string.Empty;
    public string? OwnerUserId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public string Status { get; set; } = string.Empty;
    public int CurrentVersion { get; set; }
    public string CreatedAt { get; set; } = string.Empty;
    public string UpdatedAt { get; set; } = string.Empty;
}

internal sealed class OperationsMigrationEntity
{
    public int Version { get; set; }
    public string Name { get; set; } = string.Empty;
    public DateTimeOffset AppliedAt { get; set; }
}

internal sealed class TeamMemberEntity : IOrganizationScopedEntity
{
    public string OrganizationId { get; set; } = string.Empty;
    public string TeamId { get; set; } = string.Empty;
    public string UserId { get; set; } = string.Empty;
    public string CreatedAt { get; set; } = string.Empty;
}

internal sealed class TeamEntity : IOrganizationScopedEntity
{
    public string? TeamId { get; set; }
    public string OrganizationId { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public string Status { get; set; } = string.Empty;
    public string CreatedAt { get; set; } = string.Empty;
    public string UpdatedAt { get; set; } = string.Empty;
    public string? DisabledAt { get; set; }
}

internal sealed class TriggerFireEntity : IOrganizationScopedEntity
{
    public string? TriggerFireId { get; set; }
    public string OrganizationId { get; set; } = string.Empty;
    public string TriggerId { get; set; } = string.Empty;
    public string ScheduledFor { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public string? RuleRunId { get; set; }
    public string? LeaseToken { get; set; }
    public string? FailureCode { get; set; }
    public string? Outcome { get; set; }
    public string CreatedAt { get; set; } = string.Empty;
    public string UpdatedAt { get; set; } = string.Empty;
}

internal sealed class TriggerEntity : IOrganizationScopedEntity
{
    public string? TriggerId { get; set; }
    public string OrganizationId { get; set; } = string.Empty;
    public string RuleId { get; set; } = string.Empty;
    public int RuleVersion { get; set; }
    public string Kind { get; set; } = string.Empty;
    public int Enabled { get; set; }
    public string CreatedAt { get; set; } = string.Empty;
    public string UpdatedAt { get; set; } = string.Empty;
    public string? NextDueAt { get; set; }
    public string? LastFiredAt { get; set; }
    public string Status { get; set; } = string.Empty;
    public string CatchUpPolicy { get; set; } = string.Empty;
    public int CatchUpLimit { get; set; }
    public int RetryMaxAttempts { get; set; }
    public int RetryBaseSeconds { get; set; }
    public string? ClaimedBy { get; set; }
    public string? ClaimedAt { get; set; }
    public string? ClaimedScheduledFor { get; set; }
    public string? LeaseToken { get; set; }
    public string? LeaseExpiresAt { get; set; }
    public int AttemptCount { get; set; }
    public string? FailureCode { get; set; }
    public string? LastOutcome { get; set; }
    public string? ScheduledReferenceAt { get; set; }
    public int LastSkippedCount { get; set; }
    public string? LastSkippedFirstFor { get; set; }
    public string? LastSkippedLastFor { get; set; }
    public int CatchUpRemaining { get; set; }
}

internal sealed class WorkItemDecisionEntity : IOrganizationScopedEntity
{
    public string? DecisionId { get; set; }
    public string OrganizationId { get; set; } = string.Empty;
    public string WorkItemId { get; set; } = string.Empty;
    public string? OperationId { get; set; }
    public string Prompt { get; set; } = string.Empty;
    public string? DueAt { get; set; }
    public string Status { get; set; } = string.Empty;
    public string? Outcome { get; set; }
    public string? Note { get; set; }
    public string? DeciderUserId { get; set; }
    public string? CreatedByUserId { get; set; }
    public string CreatedAt { get; set; } = string.Empty;
    public string UpdatedAt { get; set; } = string.Empty;
    public string? DecidedAt { get; set; }
}

internal sealed class WorkItemDependencyEntity : IOrganizationScopedEntity
{
    public string OrganizationId { get; set; } = string.Empty;
    public string WorkItemId { get; set; } = string.Empty;
    public string DependsOnWorkItemId { get; set; } = string.Empty;
    public string? CreatedByUserId { get; set; }
    public string CreatedAt { get; set; } = string.Empty;
}

internal sealed class WorkItemEventEntity : IOrganizationScopedEntity
{
    public long? Sequence { get; set; }
    public string EventId { get; set; } = string.Empty;
    public string OrganizationId { get; set; } = string.Empty;
    public string WorkItemId { get; set; } = string.Empty;
    public string? OperationId { get; set; }
    public string EventType { get; set; } = string.Empty;
    public string ActorType { get; set; } = string.Empty;
    public string? ActorId { get; set; }
    public string SummaryCode { get; set; } = string.Empty;
    public string MetadataJson { get; set; } = string.Empty;
    public string OccurredAt { get; set; } = string.Empty;
}

internal sealed class WorkItemEntity : IOrganizationScopedEntity
{
    public string? WorkItemId { get; set; }
    public string OrganizationId { get; set; } = string.Empty;
    public string? OperationId { get; set; }
    public string? QueueId { get; set; }
    public string Kind { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string? Description { get; set; }
    public string Status { get; set; } = string.Empty;
    public string Priority { get; set; } = string.Empty;
    public string? AssigneeType { get; set; }
    public string? AssigneeId { get; set; }
    public string? DueAt { get; set; }
    public string CompletionCriteriaJson { get; set; } = string.Empty;
    public string? BlockedReasonCode { get; set; }
    public string? CancellationReasonCode { get; set; }
    public int Version { get; set; }
    public string CreatedAt { get; set; } = string.Empty;
    public string UpdatedAt { get; set; } = string.Empty;
    public string? CompletedAt { get; set; }
    public string? CancelledAt { get; set; }
}
