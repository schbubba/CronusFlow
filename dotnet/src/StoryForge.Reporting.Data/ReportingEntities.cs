using StoryForge.Data;

namespace StoryForge.Reporting.Data;

internal sealed class ReportDefinitionEntity : IOrganizationScopedEntity
{
    public string OrganizationId { get; set; } = string.Empty;
    public string ReportKey { get; set; } = string.Empty;
    public string CreatedAt { get; set; } = string.Empty;
    public string UpdatedAt { get; set; } = string.Empty;
    public string? ArchivedAt { get; set; }
}

internal sealed class ReportDefinitionVersionEntity : IOrganizationScopedEntity
{
    public string OrganizationId { get; set; } = string.Empty;
    public string ReportKey { get; set; } = string.Empty;
    public int Version { get; set; }
    public string Status { get; set; } = string.Empty;
    public string DefinitionJson { get; set; } = string.Empty;
    public string CreatedAt { get; set; } = string.Empty;
    public string UpdatedAt { get; set; } = string.Empty;
    public string? PublishedAt { get; set; }
    public string? ArchivedAt { get; set; }
}

internal sealed class ReportTemplateEntity : IOrganizationScopedEntity
{
    public string OrganizationId { get; set; } = string.Empty;
    public string TemplateKey { get; set; } = string.Empty;
    public string CreatedAt { get; set; } = string.Empty;
    public string UpdatedAt { get; set; } = string.Empty;
    public string? ArchivedAt { get; set; }
}

internal sealed class ReportTemplateVersionEntity : IOrganizationScopedEntity
{
    public string OrganizationId { get; set; } = string.Empty;
    public string TemplateKey { get; set; } = string.Empty;
    public int Version { get; set; }
    public string Status { get; set; } = string.Empty;
    public string TemplateJson { get; set; } = string.Empty;
    public string CreatedAt { get; set; } = string.Empty;
    public string UpdatedAt { get; set; } = string.Empty;
    public string? PublishedAt { get; set; }
    public string? ArchivedAt { get; set; }
}

internal sealed class ReportGenerationJobEntity : IOrganizationScopedEntity
{
    public string OrganizationId { get; set; } = string.Empty;
    public string GenerationId { get; set; } = string.Empty;
    public string? ProjectId { get; set; }
    public string ReportKey { get; set; } = string.Empty;
    public int DefinitionVersion { get; set; }
    public string TemplateKey { get; set; } = string.Empty;
    public int TemplateVersion { get; set; }
    public string Format { get; set; } = string.Empty;
    public string IdempotencyKey { get; set; } = string.Empty;
    public string RequestFingerprint { get; set; } = string.Empty;
    public string ReviewPolicy { get; set; } = string.Empty;
    public string State { get; set; } = string.Empty;
    public int Attempts { get; set; }
    public int MaxAttempts { get; set; }
    public string? LeaseOwner { get; set; }
    public string? LeaseExpiresAt { get; set; }
    public string? NextAttemptAt { get; set; }
    public string? ErrorCode { get; set; }
    public int CancellationRequested { get; set; }
    public string? RendererId { get; set; }
    public string? RendererVersion { get; set; }
    public string? OutputArtifactId { get; set; }
    public int? OutputArtifactVersion { get; set; }
    public string? OutputSha256 { get; set; }
    public string CreatedAt { get; set; } = string.Empty;
    public string UpdatedAt { get; set; } = string.Empty;
    public string? StartedAt { get; set; }
    public string? CompletedAt { get; set; }
    public string? TerminalAt { get; set; }
    public string? SnapshotExpiresAt { get; set; }
    public int SnapshotExpired { get; set; }
    public long RowVersion { get; set; }
}

internal sealed class ReportSnapshotEntity : IOrganizationScopedEntity
{
    public string OrganizationId { get; set; } = string.Empty;
    public string GenerationId { get; set; } = string.Empty;
    public string SnapshotId { get; set; } = string.Empty;
    public byte[] SnapshotBytes { get; set; } = [];
    public long ByteLength { get; set; }
    public string Sha256 { get; set; } = string.Empty;
    public string HighestSensitivity { get; set; } = string.Empty;
    public string CreatedAt { get; set; } = string.Empty;
    public string? ExpiresAt { get; set; }
    public string? DeletedAt { get; set; }
    public int Expired { get; set; }
}

internal sealed class ReportSourceReferenceEntity : IOrganizationScopedEntity
{
    public string OrganizationId { get; set; } = string.Empty;
    public string ReferenceId { get; set; } = string.Empty;
    public string GenerationId { get; set; } = string.Empty;
    public string SourceType { get; set; } = string.Empty;
    public string SourceId { get; set; } = string.Empty;
    public string? SourceVersion { get; set; }
    public string? SourceHash { get; set; }
    public string? BindingId { get; set; }
    public string CreatedAt { get; set; } = string.Empty;
}

internal sealed class ReportBrandingEntity : IOrganizationScopedEntity
{
    public string OrganizationId { get; set; } = string.Empty;
    public string BrandingJson { get; set; } = string.Empty;
    public string UpdatedAt { get; set; } = string.Empty;
}

internal sealed class ReportProjectTemplateOverrideEntity : IOrganizationScopedEntity
{
    public string OrganizationId { get; set; } = string.Empty;
    public string ProjectId { get; set; } = string.Empty;
    public string TemplateKey { get; set; } = string.Empty;
    public int TemplateVersion { get; set; }
    public string UpdatedAt { get; set; } = string.Empty;
}

internal sealed class ReportGenerationRequestEntity : IOrganizationScopedEntity
{
    public string OrganizationId { get; set; } = string.Empty;
    public string GenerationId { get; set; } = string.Empty;
    public string InitiatorType { get; set; } = string.Empty;
    public string InitiatorId { get; set; } = string.Empty;
    public string InitiatorName { get; set; } = string.Empty;
    public string? InitiatorOrganizationId { get; set; }
    public string ParametersJson { get; set; } = string.Empty;
    public string AsOf { get; set; } = string.Empty;
    public string TimeZone { get; set; } = string.Empty;
    public string Locale { get; set; } = string.Empty;
    public string RequestKind { get; set; } = string.Empty;
    public string? PreviousGenerationId { get; set; }
    public string CreatedAt { get; set; } = string.Empty;
}

internal sealed class ReportGenerationAuditOutboxEntity : IOrganizationScopedEntity
{
    public string OrganizationId { get; set; } = string.Empty;
    public string EventId { get; set; } = string.Empty;
    public string GenerationId { get; set; } = string.Empty;
    public string EventType { get; set; } = string.Empty;
    public string Action { get; set; } = string.Empty;
    public string Outcome { get; set; } = string.Empty;
    public string MetadataJson { get; set; } = string.Empty;
    public string OccurredAt { get; set; } = string.Empty;
    public string CreatedAt { get; set; } = string.Empty;
}

internal sealed class ReportGenerationTriggerEntity : IOrganizationScopedEntity
{
    public string OrganizationId { get; set; } = string.Empty;
    public string TriggerRecordId { get; set; } = string.Empty;
    public string TriggerKey { get; set; } = string.Empty;
    public string TriggerKind { get; set; } = string.Empty;
    public string SourceType { get; set; } = string.Empty;
    public string SourceId { get; set; } = string.Empty;
    public string? SourceVersion { get; set; }
    public int? SourceActionIndex { get; set; }
    public string GenerationId { get; set; } = string.Empty;
    public string? ProjectId { get; set; }
    public string ScopeKind { get; set; } = string.Empty;
    public string ReportKey { get; set; } = string.Empty;
    public int DefinitionVersion { get; set; }
    public string TemplateKey { get; set; } = string.Empty;
    public int TemplateVersion { get; set; }
    public string Format { get; set; } = string.Empty;
    public string AuthorityUserId { get; set; } = string.Empty;
    public string AuthorityOrganizationId { get; set; } = string.Empty;
    public string TriggeredAt { get; set; } = string.Empty;
    public string RequestFingerprint { get; set; } = string.Empty;
    public string CreatedAt { get; set; } = string.Empty;
}

internal sealed class ReportTriggerRejectedAuditOutboxEntity : IOrganizationScopedEntity
{
    public string OrganizationId { get; set; } = string.Empty;
    public string EventId { get; set; } = string.Empty;
    public string TargetType { get; set; } = string.Empty;
    public string TargetId { get; set; } = string.Empty;
    public string EventType { get; set; } = string.Empty;
    public string Action { get; set; } = string.Empty;
    public string Outcome { get; set; } = string.Empty;
    public string MetadataJson { get; set; } = string.Empty;
    public string OccurredAt { get; set; } = string.Empty;
    public string CreatedAt { get; set; } = string.Empty;
}

internal sealed class ReportingCleanupStateEntity
{
    public int Id { get; set; }
    public string LastCleanupAt { get; set; } = string.Empty;
}

internal sealed class ReportingMigrationEntity
{
    public int Version { get; set; }
    public string Name { get; set; } = string.Empty;
    public string AppliedAt { get; set; } = string.Empty;
}
