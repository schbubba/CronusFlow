namespace StoryForge.Reporting.Audit;

/// <summary>Safe metadata keys approved for one reporting audit event.</summary>
public sealed record ReportingAuditEventDefinition(
    string EventType,
    IReadOnlyList<string> RequiredKeys,
    IReadOnlyList<string> OptionalKeys,
    IReadOnlyList<string> ArrayKeys)
{
    public bool Allows(string key) =>
        RequiredKeys.Contains(key, StringComparer.Ordinal)
        || OptionalKeys.Contains(key, StringComparer.Ordinal);
}

/// <summary>
/// Approved mandatory reporting audit event names and safe metadata keys from
/// the reporting design. Values are identifiers, versions, counts, hashes,
/// booleans or approved codes. Document bytes, row values, parameters, prompts,
/// paths and secrets are never approved.
/// </summary>
public static class ReportingAuditEvents
{
    public const string Category = "reporting";

    public const string DefinitionPublished = "report.definition.published";
    public const string TemplatePublished = "report.template.published";
    public const string DefinitionArchived = "report.definition.archived";
    public const string TemplateArchived = "report.template.archived";
    public const string GenerationRequested = "report.generation.requested";
    public const string Generated = "report.generated";
    public const string GenerationFailed = "report.generation.failed";
    public const string GenerationCancelled = "report.generation.cancelled";
    public const string DocumentRead = "report.document.read";
    public const string DocumentDownloaded = "report.document.downloaded";
    public const string TriggerRejected = "report.trigger.rejected";
    public const string CleanupCompleted = "report.cleanup.completed";

    public static readonly IReadOnlyList<string> All =
    [
        DefinitionPublished,
        TemplatePublished,
        DefinitionArchived,
        TemplateArchived,
        GenerationRequested,
        Generated,
        GenerationFailed,
        GenerationCancelled,
        DocumentRead,
        DocumentDownloaded,
        TriggerRejected,
        CleanupCompleted,
    ];

    public static readonly IReadOnlyDictionary<string, ReportingAuditEventDefinition> Definitions =
        BuildDefinitions();

    private static IReadOnlyDictionary<string, ReportingAuditEventDefinition> BuildDefinitions()
    {
        var definitions = new[]
        {
            new ReportingAuditEventDefinition(
                DefinitionPublished,
                ["reportKey", "version", "changedFields", "outcome"],
                ["projectId"],
                ["changedFields"]),
            new ReportingAuditEventDefinition(
                TemplatePublished,
                ["templateKey", "version", "changedFields", "outcome"],
                ["projectId"],
                ["changedFields"]),
            new ReportingAuditEventDefinition(
                DefinitionArchived,
                ["reportKey", "version", "outcome"],
                ["projectId"],
                []),
            new ReportingAuditEventDefinition(
                TemplateArchived,
                ["templateKey", "version", "outcome"],
                ["projectId"],
                []),
            new ReportingAuditEventDefinition(
                GenerationRequested,
                [
                    "generationId",
                    "reportKey",
                    "reportVersion",
                    "templateKey",
                    "templateVersion",
                    "format",
                    "scopeKind",
                ],
                [
                    "projectId", "snapshotHash", "sourceRefs", "idempotencyKey",
                    "triggerId", "triggerKey", "triggerKind", "sourceType",
                    "sourceId", "sourceVersion", "authorityUserId",
                ],
                ["sourceRefs"]),
            new ReportingAuditEventDefinition(
                Generated,
                [
                    "generationId",
                    "reportKey",
                    "reportVersion",
                    "templateKey",
                    "templateVersion",
                    "format",
                    "rendererId",
                    "rendererVersion",
                    "scopeKind",
                    "snapshotHash",
                    "outputHash",
                    "rowCount",
                    "byteCount",
                    "truncated",
                ],
                [
                    "projectId", "sourceRefs", "warningCodes", "artifactId",
                    "artifactVersion", "triggerId", "triggerKey", "triggerKind",
                ],
                ["sourceRefs", "warningCodes"]),
            new ReportingAuditEventDefinition(
                GenerationFailed,
                [
                    "generationId",
                    "reportKey",
                    "reportVersion",
                    "templateKey",
                    "templateVersion",
                    "format",
                    "scopeKind",
                    "errorCode",
                ],
                [
                    "projectId", "snapshotHash", "rendererId", "rendererVersion",
                    "triggerId", "triggerKey", "triggerKind",
                ],
                []),
            new ReportingAuditEventDefinition(
                GenerationCancelled,
                ["generationId", "reportKey", "reportVersion", "scopeKind", "outcome"],
                [
                    "projectId", "format", "templateKey", "templateVersion",
                    "reasonCode", "triggerId", "triggerKey", "triggerKind",
                    "cancelledByUserId",
                ],
                []),
            new ReportingAuditEventDefinition(
                DocumentRead,
                [
                    "artifactId",
                    "artifactVersion",
                    "reportKey",
                    "reportVersion",
                    "scopeKind",
                    "byteCount",
                ],
                ["projectId", "format", "templateVersion", "generationId"],
                []),
            new ReportingAuditEventDefinition(
                DocumentDownloaded,
                [
                    "artifactId",
                    "artifactVersion",
                    "reportKey",
                    "reportVersion",
                    "scopeKind",
                    "byteCount",
                ],
                ["projectId", "format", "templateVersion", "generationId"],
                []),
            new ReportingAuditEventDefinition(
                TriggerRejected,
                [
                    "triggerKind", "triggerKey", "sourceType", "sourceId",
                    "scopeKind", "errorCode", "outcome",
                ],
                [
                    "projectId", "reportKey", "sourceVersion", "authorityUserId",
                ],
                []),
            new ReportingAuditEventDefinition(
                CleanupCompleted,
                ["expiredSnapshots", "cutoffAt", "outcome"],
                [],
                []),
        };

        return definitions.ToDictionary(
            definition => definition.EventType,
            StringComparer.Ordinal);
    }
}
