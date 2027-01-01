namespace CronusFlow.App.Web.Reporting;

/// <summary>Request body for a new report generation job.</summary>
public sealed record ReportGenerationRequestDto(
    string ReportKey,
    int DefinitionVersion,
    string TemplateKey,
    int TemplateVersion,
    string Format,
    IReadOnlyDictionary<string, string?>? Parameters = null,
    DateTimeOffset? AsOf = null,
    string? TimeZone = null,
    string? Locale = null);

/// <summary>Optional body for a refresh request.</summary>
public sealed record ReportGenerationRefreshRequestDto(
    DateTimeOffset? AsOf = null,
    string? TimeZone = null,
    string? Locale = null);

/// <summary>Request body for a non-persistent, redacted report data preview.</summary>
public sealed record ReportPreviewRequestDto(
    string ReportKey,
    int DefinitionVersion,
    string TemplateKey,
    int TemplateVersion,
    IReadOnlyDictionary<string, string?>? Parameters = null,
    DateTimeOffset? AsOf = null,
    string? TimeZone = null,
    string? Locale = null);

/// <summary>One column in a preview sample, with its redaction state.</summary>
public sealed record ReportPreviewColumnDto(
    string Name,
    string Label,
    string ValueType,
    string Sensitivity,
    bool Redacted);

/// <summary>Bounded sample of one definition binding for preview display.</summary>
public sealed record ReportPreviewDatasetDto(
    string BindingId,
    string ProviderId,
    string Label,
    int TotalRowCount,
    int ReturnedRowCount,
    bool Truncated,
    int PreviewLimit,
    IReadOnlyList<ReportPreviewColumnDto> Columns,
    IReadOnlyList<IReadOnlyList<string?>> Rows);

/// <summary>Redacted preview of the data allowed by a published definition.</summary>
public sealed record ReportPreviewResponseDto(
    string ReportKey,
    int DefinitionVersion,
    string TemplateKey,
    int TemplateVersion,
    string ScopeKind,
    string? ProjectId,
    DateTimeOffset AsOf,
    string TimeZone,
    string Locale,
    string Sensitivity,
    IReadOnlyList<ReportPreviewDatasetDto> Datasets,
    IReadOnlyList<string> Warnings);

/// <summary>One typed provenance reference for a generation.</summary>
public sealed record ReportSourceReferenceDto(
    string SourceType,
    string SourceId,
    string? SourceVersion,
    string? SourceHash,
    string? BindingId,
    DateTimeOffset CreatedAt);

/// <summary>Generation status and provenance without stored bytes or parameters.</summary>
public sealed record ReportGenerationDto(
    string GenerationId,
    string OrganizationId,
    string? ProjectId,
    string ReportKey,
    int DefinitionVersion,
    string TemplateKey,
    int TemplateVersion,
    string Format,
    string ReviewPolicy,
    string State,
    int Attempts,
    int MaxAttempts,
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
    string RequestKind,
    string? PreviousGenerationId,
    string? OutputContentUrl = null,
    IReadOnlyList<ReportSourceReferenceDto>? Sources = null,
    ReportGenerationTriggerSummaryDto? Trigger = null);

/// <summary>Safe trigger provenance joined onto a generation.</summary>
public sealed record ReportGenerationTriggerSummaryDto(
    string TriggerRecordId,
    string TriggerKey,
    string TriggerKind,
    string SourceType,
    string SourceId,
    string? SourceVersion,
    int? SourceActionIndex,
    string? ProjectId,
    string AuthorityUserId,
    string? AuthorityDisplayName,
    DateTimeOffset TriggeredAt,
    string? SourceLink);

/// <summary>
/// Safe report trigger status with its generation summary and local output
/// availability. It never includes request parameters, payloads or bytes.
/// </summary>
public sealed record ReportTriggerDto(
    string TriggerRecordId,
    string OrganizationId,
    string? ProjectId,
    string ScopeKind,
    string TriggerKey,
    string TriggerKind,
    string SourceType,
    string SourceId,
    string? SourceVersion,
    int? SourceActionIndex,
    string? SourceLink,
    string AuthorityUserId,
    string? AuthorityDisplayName,
    DateTimeOffset TriggeredAt,
    string ReportKey,
    int DefinitionVersion,
    string TemplateKey,
    int TemplateVersion,
    string Format,
    string GenerationId,
    string State,
    int Attempts,
    int MaxAttempts,
    string? ErrorCode,
    bool CancellationRequested,
    DateTimeOffset? SnapshotExpiresAt,
    bool SnapshotExpired,
    string? OutputArtifactId,
    int? OutputArtifactVersion,
    string? OutputSha256,
    bool OutputAvailable,
    string? OutputContentUrl,
    DateTimeOffset GenerationCreatedAt,
    DateTimeOffset? GenerationCompletedAt,
    DateTimeOffset CreatedAt);

public sealed record ReportGenerationCreateOutcome(
    ReportGenerationDto Job,
    bool Created);

public sealed record ReportGenerationCancelOutcome(
    ReportGenerationDto Job,
    bool Changed,
    string ReasonCode = "user_request");

public sealed record ReportGenerationDownload(
    ReportGenerationDto Job,
    byte[] Bytes,
    string MediaType,
    string FileName);
