namespace StoryForge.Reporting;

public sealed record ReportingMigrationRecord(int Version, string Name, DateTimeOffset AppliedAt);

public sealed record ReportDefinitionVersionRecord(
    ReportDefinition Definition,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? PublishedAt,
    DateTimeOffset? ArchivedAt);

public sealed record ReportTemplateVersionRecord(
    ReportTemplate Template,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? PublishedAt,
    DateTimeOffset? ArchivedAt);

/// <summary>The bounded job state names used by the Reporting worker.</summary>
public static class ReportingGenerationJobStates
{
    public const string Queued = "queued";
    public const string Running = "running";
    public const string Completed = "completed";
    public const string Failed = "failed";
    public const string Cancelled = "cancelled";

    public static bool IsValid(string? value) =>
        value is Queued or Running or Completed or Failed or Cancelled;

    public static bool IsTerminal(string? value) =>
        value is Completed or Failed or Cancelled;
}

/// <summary>Bounded retry, lease and retention defaults for generation jobs.</summary>
public static class ReportingJobPolicies
{
    public const int DefaultMaxAttempts = 3;
    public const int MaxAttempts = 5;
    public const int DefaultLeaseSeconds = 120;
    public const int MaxLeaseSeconds = 3600;
    public const int MaxRetryDelaySeconds = 3600;
}

public sealed record ReportGenerationJobRequest(
    string OrganizationId,
    string? ProjectId,
    string ReportKey,
    int DefinitionVersion,
    string TemplateKey,
    int TemplateVersion,
    string Format,
    string IdempotencyKey,
    string RequestFingerprint,
    int MaxAttempts = ReportingJobPolicies.DefaultMaxAttempts);

public sealed record ReportGenerationJobRecord(
    string GenerationId,
    string OrganizationId,
    string? ProjectId,
    string ReportKey,
    int DefinitionVersion,
    string TemplateKey,
    int TemplateVersion,
    string Format,
    string IdempotencyKey,
    string RequestFingerprint,
    string ReviewPolicy,
    string State,
    int Attempts,
    int MaxAttempts,
    string? LeaseOwner,
    DateTimeOffset? LeaseExpiresAt,
    DateTimeOffset? NextAttemptAt,
    string? ErrorCode,
    bool CancellationRequested,
    string? RendererId,
    string? RendererVersion,
    string? OutputArtifactId,
    int? OutputArtifactVersion,
    string? OutputSha256,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? StartedAt,
    DateTimeOffset? CompletedAt,
    DateTimeOffset? TerminalAt,
    DateTimeOffset? SnapshotExpiresAt,
    bool SnapshotExpired,
    long RowVersion = 0);

/// <summary>Caller identity and inputs frozen with a durable generation job.</summary>
public sealed record ReportGenerationRequestInput(
    string InitiatorType,
    string InitiatorId,
    string InitiatorName,
    string? InitiatorOrganizationId,
    IReadOnlyDictionary<string, string?>? Parameters,
    DateTimeOffset AsOf,
    string TimeZone,
    string Locale,
    string RequestKind = ReportGenerationRequestKinds.Generate,
    string? PreviousGenerationId = null);

public static class ReportGenerationRequestKinds
{
    public const string Generate = "generate";
    public const string Refresh = "refresh";
    public const string Regenerate = "regenerate";

    public static bool IsValid(string? value) =>
        value is Generate or Refresh or Regenerate;
}

public sealed record ReportGenerationRequestRecord(
    string OrganizationId,
    string GenerationId,
    string InitiatorType,
    string InitiatorId,
    string InitiatorName,
    string? InitiatorOrganizationId,
    IReadOnlyDictionary<string, string?> Parameters,
    DateTimeOffset AsOf,
    string TimeZone,
    string Locale,
    string RequestKind,
    string? PreviousGenerationId);

public sealed record ReportGenerationCreateResult(
    ReportGenerationJobRecord Job,
    bool Created);

/// <summary>One reporting generation audit event to store beside a job transition.</summary>
public sealed record ReportGenerationAuditRequest(
    string EventType,
    string Action,
    string Outcome,
    IReadOnlyDictionary<string, object?> Metadata);

/// <summary>One pending crash-durable reporting generation audit event.</summary>
public sealed record ReportGenerationAuditOutboxRecord(
    string OrganizationId,
    string EventId,
    string GenerationId,
    string EventType,
    string Action,
    string Outcome,
    string MetadataJson,
    DateTimeOffset OccurredAt,
    DateTimeOffset CreatedAt);

public sealed record ReportSnapshotRecord(
    string SnapshotId,
    string OrganizationId,
    string GenerationId,
    string Sha256,
    long ByteLength,
    string HighestSensitivity,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ExpiresAt,
    DateTimeOffset? DeletedAt,
    bool Expired);

public sealed record ReportSnapshotContentRecord(
    ReportSnapshotRecord Metadata,
    byte[] Content);

public sealed record ReportSnapshotCleanupResult(int ExpiredSnapshots);

/// <summary>Closed cancellation reason codes accepted by reporting cancellation.</summary>
public static class ReportTriggerCancellationReasons
{
    public const string UserRequest = "user_request";
    public const string AuthorityChanged = "authority_changed";
    public const string DuplicateTrigger = "duplicate_trigger";
    public const string WorkflowCancelled = "workflow_cancelled";
    public const string OperatorMaintenance = "operator_maintenance";

    public static bool IsValid(string? value) =>
        value is UserRequest or AuthorityChanged or DuplicateTrigger
            or WorkflowCancelled or OperatorMaintenance;
}

public static class ReportTriggerKinds
{
    public const string OperationsRule = "operations_rule";
    public const string WorkflowStep = "workflow_step";

    public static bool IsValid(string? value) =>
        value is OperationsRule or WorkflowStep;
}

public static class ReportTriggerSourceTypes
{
    public const string OperationsRule = "operations_rule";
    public const string WorkflowRun = "workflow_run";

    public static bool IsValid(string? value) =>
        value is OperationsRule or WorkflowRun;
}

public sealed record ReportTriggerRequest(
    string OrganizationId,
    string TriggerKey,
    string TriggerKind,
    string SourceType,
    string SourceId,
    string? SourceVersion,
    int? SourceActionIndex,
    string? ProjectId,
    string AuthorityUserId,
    string AuthorityOrganizationId,
    DateTimeOffset TriggeredAt);

public sealed record ReportTriggerRecord(
    string OrganizationId,
    string TriggerRecordId,
    string TriggerKey,
    string TriggerKind,
    string SourceType,
    string SourceId,
    string? SourceVersion,
    int? SourceActionIndex,
    string GenerationId,
    string? ProjectId,
    string ScopeKind,
    string ReportKey,
    int DefinitionVersion,
    string TemplateKey,
    int TemplateVersion,
    string Format,
    string AuthorityUserId,
    string AuthorityOrganizationId,
    DateTimeOffset TriggeredAt,
    string RequestFingerprint,
    DateTimeOffset CreatedAt);

public sealed record ReportTriggerCreateResult(
    ReportGenerationJobRecord Job,
    ReportTriggerRecord Trigger,
    bool Created);

public sealed record ReportTriggerRejectionAudit(
    string OrganizationId,
    string TriggerKey,
    string TriggerKind,
    string SourceType,
    string SourceId,
    string ScopeKind,
    string ErrorCode,
    string? ProjectId = null,
    string? ReportKey = null,
    string? SourceVersion = null,
    string? AuthorityUserId = null);

/// <summary>Pending reporting audit event that has no generation id.</summary>
public sealed record ReportOperationAuditOutboxRecord(
    string OrganizationId,
    string EventId,
    string TargetType,
    string TargetId,
    string EventType,
    string Action,
    string Outcome,
    string MetadataJson,
    DateTimeOffset OccurredAt,
    DateTimeOffset CreatedAt);

public sealed record ReportSourceReferenceInput(
    string SourceType,
    string SourceId,
    string? SourceVersion = null,
    string? SourceHash = null,
    string? BindingId = null);

public sealed record ReportSourceReferenceRecord(
    string ReferenceId,
    string OrganizationId,
    string GenerationId,
    string SourceType,
    string SourceId,
    string? SourceVersion,
    string? SourceHash,
    string? BindingId,
    DateTimeOffset CreatedAt);
