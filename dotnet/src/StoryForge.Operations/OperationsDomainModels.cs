using System.Text.Json;
namespace StoryForge.Operations;

public sealed record CalendarReservationOverlayRecord(
    ReservationRecord Reservation,
    string? ResourceName);

public sealed record CalendarTriggerOverlayRecord(
    RuleTriggerRecord Trigger,
    string RuleName);

public sealed record IntegrationActionUnknownResult(
    IntegrationActionRecord Action,
    IntegrationActionExceptionRecord Exception);

public sealed record OperationsExportData(
    IReadOnlyList<string> Columns,
    IReadOnlyList<Dictionary<string, object?>> Rows,
    bool Truncated);

public sealed record OperationsPhase7Counts(
    int DueToday,
    int OverdueWorkItems,
    int OpenWorkItems,
    int AtRiskCommitments,
    int BreachedCommitments,
    int WaitingDecisions,
    int FailedRuleRuns,
    int FailedIntegrationActions,
    int ReservationConflicts,
    int UnclaimedQueueWork,
    int FailedLinkedRuns);

public sealed record OperationsAgingRowRecord(
    string Bucket,
    int OpenWorkItems,
    int OverdueWorkItems);

public sealed record OperationsQueueSummaryRecord(
    string QueueId,
    string Name,
    int OpenWorkItems,
    int OverdueWorkItems,
    int WaitingDecisions);

public sealed record OperationsPhase7Metrics(
    OperationsPhase7Counts Counts,
    IReadOnlyList<OperationsAgingRowRecord> Aging,
    IReadOnlyList<OperationsQueueSummaryRecord> ByQueue);

public sealed record RelatedOperationRecord(
    string OperationId,
    string Title,
    string State,
    string Relation,
    string LinkId);

public sealed record ReportOutboxRecord(
    string OrganizationId,
    string OutboxId,
    string RuleRunId,
    string RuleId,
    int RuleVersion,
    int ActionIndex,
    string RequestKey,
    string? ProjectId,
    string ReportKey,
    int DefinitionVersion,
    string TemplateKey,
    int TemplateVersion,
    string Format,
    string? ParametersJson,
    string? TimeZone,
    string? Locale,
    DateTimeOffset TriggeredAt,
    string AuthorityUserId,
    string Status,
    int Attempts,
    string? LeaseOwner,
    DateTimeOffset? LeaseExpiresAt,
    DateTimeOffset NextAttemptAt,
    string? LastErrorCode,
    string? GenerationId,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? DispatchedAt);

public sealed record ReportOutboxFailure(ReportOutboxRecord Record, bool Final);

public sealed record RuleRunActionRequest(
    int Index,
    string Kind,
    JsonElement Target,
    JsonElement Fields,
    JsonElement Inputs);

public sealed record RuleRunActionBatchResult(
    bool Succeeded,
    string? FailureCode,
    string? FailedActionKind,
    string? FailedOperationId,
    IReadOnlyList<RuleRunActionOutcomeRecord> Outcomes);

public static class RuleRunStatuses
{
    public const string Pending = "pending";
    public const string Running = "running";
    public const string Succeeded = "succeeded";
    public const string NotMatched = "not_matched";
    public const string Failed = "failed";

    public static bool IsValid(string? value) =>
        value is Pending or Running or Succeeded or NotMatched or Failed;
}

public sealed record AutomationIdentityDesignationRecord(
    string OrganizationId,
    string ServiceIdentityId,
    string? DesignatedByUserId,
    DateTimeOffset DesignatedAt,
    DateTimeOffset UpdatedAt);

public sealed record RuleRunActionRecord(
    string RuleRunActionId,
    string RuleRunId,
    int ActionIndex,
    string ActionKind,
    string Status,
    string? TargetType,
    string? TargetId,
    string? ResultCode,
    string ResultJson,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public sealed record RuleRunRecord(
    string RuleRunId,
    string OrganizationId,
    string RuleId,
    int RuleVersion,
    string? TriggerId,
    string? EventId,
    long? EventSequence,
    string TriggerOrEventKey,
    DateTimeOffset StateReadAt,
    string Status,
    string? Outcome,
    string ActionResultsJson,
    int AttemptCount,
    string? FailureCode,
    string AutomationIdentityId,
    string? ClaimOwner,
    string? LeaseToken,
    DateTimeOffset? LeaseExpiresAt,
    string? ExceptionWorkItemId,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    IReadOnlyList<RuleRunActionRecord> Actions);

public sealed record RuleRunActionOutcomeRecord(
    int Index,
    string ActionKind,
    string Status,
    string? TargetType = null,
    string? TargetId = null,
    string? ResultCode = null,
    string ResultJson = "{}");

public sealed record RuleNotificationEmitResult(string? EventId, bool Created);

public static class OperationsOutboxStatuses
{
    public const string Pending = "pending";
    public const string Dispatching = "dispatching";
    public const string Dispatched = "dispatched";
    public const string Failed = "failed";

    public static bool IsValid(string? value) =>
        value is Pending or Dispatching or Dispatched or Failed;
}

public sealed record OutboxRunRequestInput(
    string? ProjectId,
    string? WorkflowId,
    string? WorkflowVersion,
    string InputsJson,
    string? Provider,
    string? Model,
    string? ConnectionsJson,
    string? RequestKey,
    string ActorType,
    string? ActorId,
    string ActorName,
    string? ActorUserId,
    string? ActorServiceIdentityId,
    string? ActorAgentId,
    IReadOnlyList<string>? ActorScopes);

public sealed record OutboxRunRequestRecord(
    string OrganizationId,
    string OutboxId,
    string SourceType,
    string SourceId,
    string? OperationId,
    string? WorkItemId,
    string ProjectId,
    string WorkflowId,
    string WorkflowVersion,
    string InputsJson,
    string? Provider,
    string? Model,
    string? ConnectionsJson,
    string RequestKey,
    string ActorType,
    string? ActorId,
    string ActorName,
    string? ActorUserId,
    string? ActorServiceIdentityId,
    string? ActorAgentId,
    string ActorScopesJson,
    string Status,
    int Attempts,
    string? LeaseOwner,
    DateTimeOffset? LeaseExpiresAt,
    DateTimeOffset NextAttemptAt,
    string? LastError,
    string? RunId,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? DispatchedAt);

public sealed record OutboxRunRequestCreateResult(
    OutboxRunRequestRecord Request,
    bool Created,
    string? WorkItemEventId,
    string? TimelineId);

public sealed record OutboxDispatchCompletion(
    OutboxRunRequestRecord Request,
    IReadOnlyList<OperationLinkRecord> Links);

public sealed record OutboxDispatchFailure(
    OutboxRunRequestRecord Request,
    bool Final);

public sealed record ObservedRunStateRecord(
    string OrganizationId,
    string RunId,
    string? ProjectId,
    string? Status,
    string? WaitingStepId,
    long LastSequence,
    DateTimeOffset ObservedAt);

public sealed record RunObservationResult(
    bool Created,
    ObservedRunStateRecord? State);

public sealed record LinkedRunStateRecord(
    string LinkId,
    string? OperationId,
    string SourceType,
    string SourceId,
    string RunId,
    string Relation,
    string? ProjectId,
    string? Status,
    string? WaitingStepId,
    long LastSequence,
    DateTimeOffset? ObservedAt);

public sealed record RunLinkReconciliationRecord(
    string OrganizationId,
    string RunId,
    long LastSequence);

public static class SavedViewTypes
{
    public static readonly IReadOnlyList<string> All =
    [
        "today",
        "overdue",
        "work_items",
        "queues",
        "operations",
        "commitments",
        "resources",
        "reservations",
        "events",
    ];

    public static bool IsValid(string? value) =>
        value is not null && All.Contains(value, StringComparer.Ordinal);
}

public sealed record SavedViewRecord(
    string ViewId,
    string OrganizationId,
    string OwnerUserId,
    string Name,
    string ViewType,
    JsonElement Filters,
    JsonElement Display,
    bool Shared,
    int Version,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public sealed record SavedViewWriteInput(
    string? Name,
    string? ViewType,
    JsonElement? Filters,
    JsonElement? Display,
    bool? Shared);

public sealed record RelativeReferenceResolution(
    DateTimeOffset? Instant,
    string SubjectType,
    string SubjectId,
    string? OperationId);

public sealed record TriggerRuntimeSettingsInput(
    string? CatchUpPolicy,
    int? CatchUpLimit,
    int? RetryMaxAttempts,
    int? RetryBaseSeconds);

public sealed record TriggerFireRecord(
    string TriggerFireId,
    string OrganizationId,
    string TriggerId,
    string ScheduledFor,
    string Status,
    string? RuleRunId,
    string? LeaseToken,
    string? FailureCode,
    string? Outcome,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public sealed record ClaimedTimeTriggerRecord(
    RuleRunRecord Run,
    RuleTriggerRecord Trigger);

public sealed record OperationTimelinePageRecord(
    IReadOnlyList<OperationTimelineEntryRecord> Items,
    string? NextCursor);

public sealed record WorkItemDecisionInboxRecord(
    WorkItemDecisionRecord Decision,
    string WorkItemTitle,
    string WorkItemStatus);

public sealed record WorkItemFilter(
    string? QueueId = null,
    string? AssigneeType = null,
    string? AssigneeId = null,
    string? Status = null,
    string? OperationId = null,
    DateTimeOffset? DueBefore = null,
    DateTimeOffset? DueAfter = null,
    int Limit = 100,
    int Offset = 0);

public sealed record OperationsMigrationRecord(
    int Version,
    string Name,
    DateTimeOffset AppliedAt);

public sealed record OperationsIdempotencyRecord(
    string OrganizationId,
    string IdempotencyKey,
    string RequestFingerprint,
    int ResponseStatus,
    string? ResponseContentType,
    string? ResponseLocation,
    string? ResponseBody,
    string? ResourceId,
    DateTimeOffset CreatedAt);