using System.Collections.Concurrent;
using StoryForge.Data;
using StoryForge.Reporting.Audit;
using StoryForge.Reporting.Data;

namespace StoryForge.Reporting;

/// <summary>
/// EF Core-backed compatibility facade for Reporting callers. The module
/// contracts stay in StoryForge.Reporting; this assembly owns the context,
/// migrations and repositories.
/// </summary>
public sealed class ReportingStore : IReportingStore
{
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> Gates =
        new(StringComparer.OrdinalIgnoreCase);

    private readonly SemaphoreSlim _gate;
    private readonly ReportLimits _limits;

    public ReportingStore(string databasePath, ReportLimits? limits = null)
        : this(databasePath, limits, ensureMigrated: true)
    {
    }

    public ReportingStore(string databasePath, ReportLimits? limits, bool ensureMigrated)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        _limits = ValidateLimits(limits ?? ReportLimits.Default);
        DatabasePath = Path.GetFullPath(databasePath);
        Directory.CreateDirectory(Path.GetDirectoryName(DatabasePath)!);
        _gate = Gates.GetOrAdd(DatabasePath, _ => new SemaphoreSlim(1, 1));
        if (ensureMigrated)
        {
            Initialize();
        }
    }

    public string DatabasePath { get; }
    public int SchemaVersion => ReportingModuleDatabase.LegacySchemaVersion;
    public ReportLimits Limits => _limits;

    public void Initialize()
    {
        _gate.Wait();
        try
        {
            var coordinator = new StoryForgeMigrationCoordinator(
                new StoryForgeDataOptions(
                    StoryForgeDataProvider.Sqlite,
                    Path.GetDirectoryName(DatabasePath)!));
            coordinator.MigrateAsync(
                    [ReportingModuleDatabase.CreateDescriptor()],
                    CancellationToken.None)
                .GetAwaiter()
                .GetResult();
            if (!OperatingSystem.IsWindows() && File.Exists(DatabasePath))
            {
                File.SetUnixFileMode(DatabasePath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public IReadOnlyList<ReportingMigrationRecord> AppliedMigrations() =>
        AllOrgs("recovery", repository => repository.AppliedMigrationsAsync(CancellationToken.None));

    private static ReportLimits ValidateLimits(ReportLimits limits)
    {
        if (limits.MaxSnapshotBytes <= 0
            || limits.MaxSnapshotBytes > ReportingLimits.MaxSnapshotBytes)
        {
            throw new ArgumentOutOfRangeException(
                nameof(limits),
                "MaxSnapshotBytes must be between 1 and the approved 16 MB cap.");
        }

        if (limits.SnapshotRetentionDays <= 0
            || limits.SnapshotRetentionDays > ReportingLimits.SnapshotRetentionDays)
        {
            throw new ArgumentOutOfRangeException(
                nameof(limits),
                "SnapshotRetentionDays must be between 1 and the approved 30 day cap.");
        }

        return limits;
    }

    private static string? Timestamp(DateTimeOffset? value) =>
        value?.ToUniversalTime().ToString("O", System.Globalization.CultureInfo.InvariantCulture);

    private ReportingDbContext CreateContext(string? organizationId, string trustedPurpose)
    {
        var context = ReportingModuleDatabase.CreateDbContext(DatabasePath);
        if (organizationId is null)
        {
            context.UseScope(ReportingModuleDatabase.CreateHostTrustedScopeSource()
                .CreateScope(trustedPurpose));
        }
        else
        {
            context.UseScope(DataScope.ForOrganization(organizationId));
        }

        return context;
    }

    private T Org<T>(string organizationId, Func<ReportingRepository, Task<T>> action)
    {
        ReportingRepository.RequireOrganization(organizationId);
        _gate.Wait();
        try
        {
            using var context = CreateContext(organizationId, "background-worker");
            var repository = new ReportingRepository(context, _limits);
            return action(repository).GetAwaiter().GetResult();
        }
        finally
        {
            _gate.Release();
        }
    }

    private T AllOrgs<T>(
        string trustedPurpose,
        Func<ReportingRepository, Task<T>> action)
    {
        _gate.Wait();
        try
        {
            using var context = CreateContext(null, trustedPurpose);
            var repository = new ReportingRepository(context, _limits);
            return action(repository).GetAwaiter().GetResult();
        }
        finally
        {
            _gate.Release();
        }
    }

    public ReportDefinitionVersionRecord CreateDefinitionDraft(ReportDefinition definition, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(definition);
        return Org(definition.OrganizationId,
            repository => repository.CreateDefinitionDraftAsync(definition, now));
    }

    public ReportDefinitionVersionRecord? UpdateDefinitionDraft(ReportDefinition definition, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(definition);
        return Org(definition.OrganizationId,
            repository => repository.UpdateDefinitionDraftAsync(definition, now));
    }

    public ReportDefinitionVersionRecord? PublishDefinitionVersion(
        string organizationId, string reportKey, int version, DateTimeOffset now) =>
        Org(organizationId, repository => repository.PublishDefinitionVersionAsync(
            organizationId, reportKey, version, now));

    public ReportDefinitionVersionRecord? ArchiveDefinitionVersion(
        string organizationId, string reportKey, int version, DateTimeOffset now) =>
        Org(organizationId, repository => repository.ArchiveDefinitionVersionAsync(
            organizationId, reportKey, version, now));

    public ReportDefinitionVersionRecord? GetDefinitionVersion(
        string organizationId, string reportKey, int version) =>
        Org(organizationId, repository => repository.GetDefinitionVersionAsync(
            organizationId, reportKey, version));

    public IReadOnlyList<ReportDefinitionVersionRecord> ListDefinitionVersions(
        string organizationId, string? reportKey = null) =>
        Org(organizationId, repository => repository.ListDefinitionVersionsAsync(
            organizationId, reportKey));

    public ReportTemplateVersionRecord CreateTemplateDraft(ReportTemplate template, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(template);
        return Org(template.OrganizationId,
            repository => repository.CreateTemplateDraftAsync(template, now));
    }

    public ReportTemplateVersionRecord? UpdateTemplateDraft(ReportTemplate template, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(template);
        return Org(template.OrganizationId,
            repository => repository.UpdateTemplateDraftAsync(template, now));
    }

    public ReportTemplateVersionRecord? PublishTemplateVersion(
        string organizationId, string templateKey, int version, DateTimeOffset now) =>
        Org(organizationId, repository => repository.PublishTemplateVersionAsync(
            organizationId, templateKey, version, now));

    public ReportTemplateVersionRecord? ArchiveTemplateVersion(
        string organizationId, string templateKey, int version, DateTimeOffset now) =>
        Org(organizationId, repository => repository.ArchiveTemplateVersionAsync(
            organizationId, templateKey, version, now));

    public ReportTemplateVersionRecord? GetTemplateVersion(
        string organizationId, string templateKey, int version) =>
        Org(organizationId, repository => repository.GetTemplateVersionAsync(
            organizationId, templateKey, version));

    public IReadOnlyList<ReportTemplateVersionRecord> ListTemplateVersions(
        string organizationId, string? templateKey = null) =>
        Org(organizationId, repository => repository.ListTemplateVersionsAsync(
            organizationId, templateKey));

    public ReportGenerationCreateResult CreateGenerationJob(
        ReportGenerationJobRequest request, DateTimeOffset now) =>
        CreateGenerationJob(request, null, now);

    public ReportGenerationCreateResult CreateGenerationJob(
        ReportGenerationJobRequest request,
        ReportGenerationRequestInput? requestInput,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(request);
        return Org(request.OrganizationId, repository =>
            repository.CreateGenerationJobAsync(request, requestInput, now));
    }

    public ReportGenerationJobRecord? GetGenerationJob(string organizationId, string generationId) =>
        Org(organizationId, repository => repository.GetGenerationJobAsync(organizationId, generationId));

    public IReadOnlyList<ReportGenerationJobRecord> ListGenerationJobs(
        string organizationId, int limit = 50) =>
        Org(organizationId, repository => repository.ListGenerationJobsAsync(organizationId, limit));

    public ReportGenerationJobRecord? ClaimGenerationJob(
        string organizationId, string leaseOwner, DateTimeOffset now, TimeSpan leaseDuration) =>
        Org(organizationId, repository =>
            repository.ClaimGenerationJobAsync(organizationId, leaseOwner, now, leaseDuration));

    public int RecoverExpiredGenerationLeases(string organizationId, DateTimeOffset now) =>
        Org(organizationId, repository => repository.RecoverExpiredGenerationLeasesAsync(
            organizationId, now));

    public IReadOnlyList<ReportGenerationJobRecord> RecoverExpiredGenerationJobs(
        string organizationId, DateTimeOffset now) =>
        Org(organizationId, repository => repository.RecoverExpiredGenerationJobsAsync(
            organizationId, now));

    public bool RenewGenerationLease(
        string organizationId,
        string generationId,
        string leaseOwner,
        DateTimeOffset now,
        TimeSpan leaseDuration) =>
        Org(organizationId, repository => repository.RenewGenerationLeaseAsync(
            organizationId, generationId, leaseOwner, now, leaseDuration));

    public ReportGenerationJobRecord? CompleteGenerationJob(
        string organizationId,
        string generationId,
        string leaseOwner,
        DateTimeOffset now,
        string? rendererId = null,
        string? rendererVersion = null,
        string? outputArtifactId = null,
        int? outputArtifactVersion = null,
        string? outputSha256 = null,
        ReportGenerationAuditRequest? audit = null) =>
        Org(organizationId, repository => repository.CompleteGenerationJobAsync(
            organizationId, generationId, leaseOwner, now, rendererId, rendererVersion,
            outputArtifactId, outputArtifactVersion, outputSha256, audit));

    public ReportGenerationJobRecord? FailGenerationJob(
        string organizationId,
        string generationId,
        string leaseOwner,
        DateTimeOffset now,
        string errorCode,
        bool retryable,
        TimeSpan? retryDelay = null) =>
        Org(organizationId, repository => repository.FailGenerationJobAsync(
            organizationId, generationId, leaseOwner, now, errorCode, retryable, retryDelay));

    public ReportGenerationJobRecord? RequestGenerationCancellation(
        string organizationId, string generationId, DateTimeOffset now) =>
        Org(organizationId, repository => repository.RequestGenerationCancellationAsync(
            organizationId, generationId, now));

    public ReportGenerationJobRecord? AcknowledgeGenerationCancellation(
        string organizationId, string generationId, string leaseOwner, DateTimeOffset now) =>
        Org(organizationId, repository => repository.AcknowledgeGenerationCancellationAsync(
            organizationId, generationId, leaseOwner, now));

    public ReportGenerationRequestRecord? GetGenerationRequest(string organizationId, string generationId) =>
        Org(organizationId, repository => repository.GetGenerationRequestAsync(
            organizationId, generationId));

    public IReadOnlyList<ReportGenerationJobRecord> ListGenerationJobsForProject(
        string organizationId, string projectId, int limit = 50) =>
        Org(organizationId, repository => repository.ListGenerationJobsForProjectAsync(
            organizationId, projectId, limit));

    public IReadOnlyList<ReportGenerationJobRecord> ListOrganizationGenerationJobs(
        string organizationId, int limit = 50) =>
        Org(organizationId, repository => repository.ListOrganizationGenerationJobsAsync(
            organizationId, limit));

    public IReadOnlyList<string> ListGenerationOrganizationsWithRunnableJobs(DateTimeOffset now) =>
        AllOrgs("background-worker", repository =>
            repository.ListGenerationOrganizationsWithRunnableJobsAsync(now));

    public ReportSnapshotRecord SaveSnapshot(
        string organizationId,
        string generationId,
        byte[] canonicalUtf8Json,
        string highestSensitivity,
        DateTimeOffset now) =>
        Org(organizationId, repository => repository.SaveSnapshotAsync(
            organizationId, generationId, canonicalUtf8Json, highestSensitivity, now));

    public ReportSnapshotRecord? GetSnapshotMetadata(string organizationId, string generationId) =>
        Org(organizationId, repository => repository.GetSnapshotMetadataAsync(
            organizationId, generationId));

    public ReportSnapshotContentRecord? GetSnapshotContent(
        string organizationId, string generationId, DateTimeOffset now) =>
        Org(organizationId, repository => repository.GetSnapshotContentAsync(
            organizationId, generationId, now));

    public ReportSnapshotCleanupResult CleanupExpiredSnapshots(DateTimeOffset now) =>
        AllOrgs("background-worker", repository => repository.CleanupExpiredSnapshotsAsync(now));

    public ReportSourceReferenceRecord AddSourceReference(
        string organizationId,
        string generationId,
        ReportSourceReferenceInput input,
        DateTimeOffset now) =>
        Org(organizationId, repository => repository.AddSourceReferenceAsync(
            organizationId, generationId, input, now));

    public IReadOnlyList<ReportSourceReferenceRecord> ListSourceReferences(
        string organizationId, string generationId) =>
        Org(organizationId, repository => repository.ListSourceReferencesAsync(
            organizationId, generationId));

    public ReportBrandingRecord? GetBranding(string organizationId) =>
        Org(organizationId, repository => repository.GetBrandingAsync(organizationId));

    public ReportBrandingRecord SetBranding(ReportBranding branding, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(branding);
        return Org(branding.OrganizationId, repository => repository.SetBrandingAsync(branding, now));
    }

    public ReportProjectTemplateOverrideRecord? GetProjectTemplateOverride(
        string organizationId, string projectId) =>
        Org(organizationId, repository => repository.GetProjectTemplateOverrideAsync(
            organizationId, projectId));

    public ReportProjectTemplateOverrideRecord SetProjectTemplateOverride(
        string organizationId, string projectId, string templateKey, int templateVersion, DateTimeOffset now) =>
        Org(organizationId, repository => repository.SetProjectTemplateOverrideAsync(
            organizationId, projectId, templateKey, templateVersion, now));

    public bool ClearProjectTemplateOverride(string organizationId, string projectId) =>
        Org(organizationId, repository => repository.ClearProjectTemplateOverrideAsync(
            organizationId, projectId));

    public IReadOnlyList<ReportGenerationAuditOutboxRecord> ListPendingGenerationAudits(int limit = 100) =>
        AllOrgs("recovery", repository => repository.ListPendingGenerationAuditsAsync(limit));

    public bool DeleteGenerationAudit(string organizationId, string eventId) =>
        Org(organizationId, repository => repository.DeleteGenerationAuditAsync(
            organizationId, eventId));

    public ReportTriggerCreateResult CreateTriggeredGeneration(
        ReportTriggerRequest trigger,
        ReportGenerationRequestInput requestInput,
        ReportGenerationJobRequest job,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(trigger);
        return Org(trigger.OrganizationId, repository => repository.CreateTriggeredGenerationAsync(
            trigger, requestInput, job, now));
    }

    public ReportTriggerRecord? GetTrigger(string organizationId, string triggerRecordId) =>
        Org(organizationId, repository => repository.GetTriggerAsync(organizationId, triggerRecordId));

    public ReportTriggerRecord? GetTriggerByKey(string organizationId, string triggerKey) =>
        Org(organizationId, repository => repository.GetTriggerByKeyAsync(organizationId, triggerKey));

    public IReadOnlyList<ReportTriggerRecord> ListTriggers(
        string organizationId,
        string? projectId = null,
        string? reportKey = null,
        string? triggerKind = null,
        int limit = 50) =>
        Org(organizationId, repository => repository.ListTriggersAsync(
            organizationId, projectId, reportKey, triggerKind, limit));

    public IReadOnlyList<ReportTriggerRecord> ListTriggersForProject(
        string organizationId, string projectId, int limit = 50) =>
        Org(organizationId, repository => repository.ListTriggersForProjectAsync(
            organizationId, projectId, limit));

    public IReadOnlyList<ReportTriggerRecord> ListTriggersForGeneration(
        string organizationId, string generationId) =>
        Org(organizationId, repository => repository.ListTriggersForGenerationAsync(
            organizationId, generationId));

    public string RecordRejectedTriggerAudit(ReportTriggerRejectionAudit rejection, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(rejection);
        return Org(rejection.OrganizationId, repository =>
            repository.RecordRejectedTriggerAuditAsync(rejection, now));
    }

    public IReadOnlyList<ReportOperationAuditOutboxRecord> ListPendingOperationAudits(int limit = 100) =>
        AllOrgs("recovery", repository => repository.ListPendingOperationAuditsAsync(limit));

    public bool DeleteOperationAudit(string organizationId, string eventId) =>
        Org(organizationId, repository => repository.DeleteOperationAuditAsync(
            organizationId, eventId));

    public DateTimeOffset? GetLastCleanupAt() =>
        AllOrgs("recovery", repository => repository.GetLastCleanupAtAsync());

    public int PurgeAllData() =>
        AllOrgs("organization-purge", repository => repository.PurgeAllDataAsync());
}
