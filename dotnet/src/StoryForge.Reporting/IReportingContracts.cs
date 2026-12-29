namespace StoryForge.Reporting;

/// <summary>
/// Synchronous compatibility contract for existing host and CLI callers.
/// New code can use the module repositories and transaction port from
/// StoryForge.Reporting.Data. No EF Core or provider type appears here.
/// </summary>
public interface IReportingStore
{
    string DatabasePath { get; }
    int SchemaVersion { get; }
    ReportLimits Limits { get; }
    void Initialize();
    IReadOnlyList<ReportingMigrationRecord> AppliedMigrations();

    ReportDefinitionVersionRecord CreateDefinitionDraft(ReportDefinition definition, DateTimeOffset now);
    ReportDefinitionVersionRecord? UpdateDefinitionDraft(ReportDefinition definition, DateTimeOffset now);
    ReportDefinitionVersionRecord? PublishDefinitionVersion(string organizationId, string reportKey, int version, DateTimeOffset now);
    ReportDefinitionVersionRecord? ArchiveDefinitionVersion(string organizationId, string reportKey, int version, DateTimeOffset now);
    ReportDefinitionVersionRecord? GetDefinitionVersion(string organizationId, string reportKey, int version);
    IReadOnlyList<ReportDefinitionVersionRecord> ListDefinitionVersions(string organizationId, string? reportKey = null);

    ReportTemplateVersionRecord CreateTemplateDraft(ReportTemplate template, DateTimeOffset now);
    ReportTemplateVersionRecord? UpdateTemplateDraft(ReportTemplate template, DateTimeOffset now);
    ReportTemplateVersionRecord? PublishTemplateVersion(string organizationId, string templateKey, int version, DateTimeOffset now);
    ReportTemplateVersionRecord? ArchiveTemplateVersion(string organizationId, string templateKey, int version, DateTimeOffset now);
    ReportTemplateVersionRecord? GetTemplateVersion(string organizationId, string templateKey, int version);
    IReadOnlyList<ReportTemplateVersionRecord> ListTemplateVersions(string organizationId, string? templateKey = null);

    ReportGenerationCreateResult CreateGenerationJob(ReportGenerationJobRequest request, DateTimeOffset now);
    ReportGenerationCreateResult CreateGenerationJob(ReportGenerationJobRequest request, ReportGenerationRequestInput? requestInput, DateTimeOffset now);
    ReportGenerationJobRecord? GetGenerationJob(string organizationId, string generationId);
    IReadOnlyList<ReportGenerationJobRecord> ListGenerationJobs(string organizationId, int limit = 50);
    ReportGenerationJobRecord? ClaimGenerationJob(string organizationId, string leaseOwner, DateTimeOffset now, TimeSpan leaseDuration);
    int RecoverExpiredGenerationLeases(string organizationId, DateTimeOffset now);
    IReadOnlyList<ReportGenerationJobRecord> RecoverExpiredGenerationJobs(string organizationId, DateTimeOffset now);
    bool RenewGenerationLease(string organizationId, string generationId, string leaseOwner, DateTimeOffset now, TimeSpan leaseDuration);
    ReportGenerationJobRecord? CompleteGenerationJob(string organizationId, string generationId, string leaseOwner, DateTimeOffset now, string? rendererId = null, string? rendererVersion = null, string? outputArtifactId = null, int? outputArtifactVersion = null, string? outputSha256 = null, ReportGenerationAuditRequest? audit = null);
    ReportGenerationJobRecord? FailGenerationJob(string organizationId, string generationId, string leaseOwner, DateTimeOffset now, string errorCode, bool retryable, TimeSpan? retryDelay = null);
    ReportGenerationJobRecord? RequestGenerationCancellation(string organizationId, string generationId, DateTimeOffset now);
    ReportGenerationJobRecord? AcknowledgeGenerationCancellation(string organizationId, string generationId, string leaseOwner, DateTimeOffset now);
    ReportGenerationRequestRecord? GetGenerationRequest(string organizationId, string generationId);
    IReadOnlyList<ReportGenerationJobRecord> ListGenerationJobsForProject(string organizationId, string projectId, int limit = 50);
    IReadOnlyList<ReportGenerationJobRecord> ListOrganizationGenerationJobs(string organizationId, int limit = 50);
    IReadOnlyList<string> ListGenerationOrganizationsWithRunnableJobs(DateTimeOffset now);

    ReportSnapshotRecord SaveSnapshot(string organizationId, string generationId, byte[] canonicalUtf8Json, string highestSensitivity, DateTimeOffset now);
    ReportSnapshotRecord? GetSnapshotMetadata(string organizationId, string generationId);
    ReportSnapshotContentRecord? GetSnapshotContent(string organizationId, string generationId, DateTimeOffset now);
    ReportSnapshotCleanupResult CleanupExpiredSnapshots(DateTimeOffset now);
    ReportSourceReferenceRecord AddSourceReference(string organizationId, string generationId, ReportSourceReferenceInput input, DateTimeOffset now);
    IReadOnlyList<ReportSourceReferenceRecord> ListSourceReferences(string organizationId, string generationId);

    ReportBrandingRecord? GetBranding(string organizationId);
    ReportBrandingRecord SetBranding(ReportBranding branding, DateTimeOffset now);
    ReportProjectTemplateOverrideRecord? GetProjectTemplateOverride(string organizationId, string projectId);
    ReportProjectTemplateOverrideRecord SetProjectTemplateOverride(string organizationId, string projectId, string templateKey, int templateVersion, DateTimeOffset now);
    bool ClearProjectTemplateOverride(string organizationId, string projectId);

    IReadOnlyList<ReportGenerationAuditOutboxRecord> ListPendingGenerationAudits(int limit = 100);
    bool DeleteGenerationAudit(string organizationId, string eventId);

    ReportTriggerCreateResult CreateTriggeredGeneration(ReportTriggerRequest trigger, ReportGenerationRequestInput requestInput, ReportGenerationJobRequest job, DateTimeOffset now);
    ReportTriggerRecord? GetTrigger(string organizationId, string triggerRecordId);
    ReportTriggerRecord? GetTriggerByKey(string organizationId, string triggerKey);
    IReadOnlyList<ReportTriggerRecord> ListTriggers(string organizationId, string? projectId = null, string? reportKey = null, string? triggerKind = null, int limit = 50);
    IReadOnlyList<ReportTriggerRecord> ListTriggersForProject(string organizationId, string projectId, int limit = 50);
    IReadOnlyList<ReportTriggerRecord> ListTriggersForGeneration(string organizationId, string generationId);
    string RecordRejectedTriggerAudit(ReportTriggerRejectionAudit rejection, DateTimeOffset now);
    IReadOnlyList<ReportOperationAuditOutboxRecord> ListPendingOperationAudits(int limit = 100);
    bool DeleteOperationAudit(string organizationId, string eventId);
    DateTimeOffset? GetLastCleanupAt();
    int PurgeAllData();
}

/// <summary>Aggregate repository contract for immutable report and template versions.</summary>
public interface IReportingDefinitionsRepository
{
    Task<ReportDefinitionVersionRecord> CreateDefinitionDraftAsync(ReportDefinition definition, DateTimeOffset now, CancellationToken cancellationToken = default);
    Task<ReportDefinitionVersionRecord?> UpdateDefinitionDraftAsync(ReportDefinition definition, DateTimeOffset now, CancellationToken cancellationToken = default);
    Task<ReportDefinitionVersionRecord?> PublishDefinitionVersionAsync(string organizationId, string reportKey, int version, DateTimeOffset now, CancellationToken cancellationToken = default);
    Task<ReportDefinitionVersionRecord?> ArchiveDefinitionVersionAsync(string organizationId, string reportKey, int version, DateTimeOffset now, CancellationToken cancellationToken = default);
    Task<ReportDefinitionVersionRecord?> GetDefinitionVersionAsync(string organizationId, string reportKey, int version, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<ReportDefinitionVersionRecord>> ListDefinitionVersionsAsync(string organizationId, string? reportKey = null, CancellationToken cancellationToken = default);
    Task<ReportTemplateVersionRecord> CreateTemplateDraftAsync(ReportTemplate template, DateTimeOffset now, CancellationToken cancellationToken = default);
    Task<ReportTemplateVersionRecord?> UpdateTemplateDraftAsync(ReportTemplate template, DateTimeOffset now, CancellationToken cancellationToken = default);
    Task<ReportTemplateVersionRecord?> PublishTemplateVersionAsync(string organizationId, string templateKey, int version, DateTimeOffset now, CancellationToken cancellationToken = default);
    Task<ReportTemplateVersionRecord?> ArchiveTemplateVersionAsync(string organizationId, string templateKey, int version, DateTimeOffset now, CancellationToken cancellationToken = default);
    Task<ReportTemplateVersionRecord?> GetTemplateVersionAsync(string organizationId, string templateKey, int version, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<ReportTemplateVersionRecord>> ListTemplateVersionsAsync(string organizationId, string? templateKey = null, CancellationToken cancellationToken = default);
}

/// <summary>Aggregate repository contract for generation jobs, leases and transitions.</summary>
public interface IReportingGenerationRepository
{
    Task<ReportGenerationCreateResult> CreateGenerationJobAsync(ReportGenerationJobRequest request, ReportGenerationRequestInput? requestInput, DateTimeOffset now, CancellationToken cancellationToken = default);
    Task<ReportGenerationJobRecord?> GetGenerationJobAsync(string organizationId, string generationId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<ReportGenerationJobRecord>> ListGenerationJobsAsync(string organizationId, int limit = 50, CancellationToken cancellationToken = default);
    Task<ReportGenerationJobRecord?> ClaimGenerationJobAsync(string organizationId, string leaseOwner, DateTimeOffset now, TimeSpan leaseDuration, CancellationToken cancellationToken = default);
    Task<bool> RenewGenerationLeaseAsync(string organizationId, string generationId, string leaseOwner, DateTimeOffset now, TimeSpan leaseDuration, CancellationToken cancellationToken = default);
    Task<ReportGenerationJobRecord?> CompleteGenerationJobAsync(string organizationId, string generationId, string leaseOwner, DateTimeOffset now, string? rendererId = null, string? rendererVersion = null, string? outputArtifactId = null, int? outputArtifactVersion = null, string? outputSha256 = null, ReportGenerationAuditRequest? audit = null, CancellationToken cancellationToken = default);
    Task<ReportGenerationJobRecord?> FailGenerationJobAsync(string organizationId, string generationId, string leaseOwner, DateTimeOffset now, string errorCode, bool retryable, TimeSpan? retryDelay = null, CancellationToken cancellationToken = default);
    Task<ReportGenerationJobRecord?> RequestGenerationCancellationAsync(string organizationId, string generationId, DateTimeOffset now, CancellationToken cancellationToken = default);
    Task<ReportGenerationJobRecord?> AcknowledgeGenerationCancellationAsync(string organizationId, string generationId, string leaseOwner, DateTimeOffset now, CancellationToken cancellationToken = default);
}

/// <summary>Named read-query contract for bounded Reporting lists and views.</summary>
public interface IReportingReadQueries
{
    Task<ReportGenerationJobRecord?> GetGenerationJobAsync(string organizationId, string generationId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<ReportGenerationJobRecord>> ListGenerationJobsAsync(string organizationId, int limit = 50, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<ReportGenerationJobRecord>> ListGenerationJobsForProjectAsync(string organizationId, string projectId, int limit = 50, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<ReportGenerationJobRecord>> ListOrganizationGenerationJobsAsync(string organizationId, int limit = 50, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<string>> ListGenerationOrganizationsWithRunnableJobsAsync(DateTimeOffset now, CancellationToken cancellationToken = default);
    Task<ReportGenerationRequestRecord?> GetGenerationRequestAsync(string organizationId, string generationId, CancellationToken cancellationToken = default);
    Task<ReportSnapshotRecord?> GetSnapshotMetadataAsync(string organizationId, string generationId, CancellationToken cancellationToken = default);
    Task<ReportSnapshotContentRecord?> GetSnapshotContentAsync(string organizationId, string generationId, DateTimeOffset now, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<ReportTriggerRecord>> ListTriggersAsync(string organizationId, string? projectId = null, string? reportKey = null, string? triggerKind = null, int limit = 50, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<ReportTriggerRecord>> ListTriggersForProjectAsync(string organizationId, string projectId, int limit = 50, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<ReportTriggerRecord>> ListTriggersForGenerationAsync(string organizationId, string generationId, CancellationToken cancellationToken = default);
}

/// <summary>Module-owned transaction port. One context and one transaction per call.</summary>
public interface IReportingTransactionRunner
{
    Task<T> ExecuteAsync<T>(
        string organizationId,
        Func<IReportingTransaction, CancellationToken, Task<T>> operation,
        CancellationToken cancellationToken = default);
}

/// <summary>Repository set bound to the active Reporting transaction.</summary>
public interface IReportingTransaction
{
    IReportingDefinitionsRepository Definitions { get; }
    IReportingGenerationRepository Generations { get; }
    IReportingReadQueries Reads { get; }
}
