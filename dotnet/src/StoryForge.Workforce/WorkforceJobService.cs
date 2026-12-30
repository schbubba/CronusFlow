namespace StoryForge.Workforce;

public sealed class WorkforceJobService : IWorkforceJobService
{
    private readonly IWorkforceJobRepository _repository;
    private readonly TimeProvider _clock;

    public WorkforceJobService(
        IWorkforceJobRepository repository,
        TimeProvider? clock = null)
    {
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        _clock = clock ?? TimeProvider.System;
    }

    public async Task<WorkforceChangeResult<JobDefinitionRecord>> CreateDefinitionAsync(
        JobDefinitionCreate create,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(create);
        var organizationId = WorkforceRules.RequireOrganizationId(create.OrganizationId);
        var code = WorkforceRules.RequireCode(create.Code);
        var family = WorkforceRules.NormalizeText(
            create.JobFamily,
            "jobFamily",
            WorkforceLimits.MaxNameLength);
        var actor = WorkforceRules.RequirePrincipalId(create.ActorPrincipalId);
        var sourceTemplateVersionId = string.IsNullOrWhiteSpace(create.SourceTemplateVersionId)
            ? null
            : WorkforceRules.RequireId(
                create.SourceTemplateVersionId.Trim(),
                "sourceTemplateVersionId");
        var sourceTemplateElementKey = WorkforceRules.NormalizeText(
            create.SourceTemplateElementKey,
            "sourceTemplateElementKey",
            WorkforceLimits.MaxKeyLength);
        if (await _repository
                .GetJobDefinitionByCodeAsync(organizationId, code, cancellationToken)
                .ConfigureAwait(false) is not null)
        {
            throw new WorkforceConflictException(
                $"Job definition code '{code}' already exists.",
                WorkforceErrorCodes.AlreadyExists);
        }

        var now = _clock.GetUtcNow();
        var record = await _repository
            .CreateJobDefinitionAsync(
                new JobDefinitionRecord(
                    WorkforceRules.NewJobDefinitionId(),
                    organizationId,
                    code,
                    family,
                    JobDefinitionStatuses.Active,
                    now,
                    now,
                    1,
                    sourceTemplateVersionId,
                    sourceTemplateElementKey),
                cancellationToken)
            .ConfigureAwait(false);
        return new WorkforceChangeResult<JobDefinitionRecord>(
            record,
            new WorkforceDomainEvent(
                "workforce.job_definition.created",
                organizationId,
                "job_definition",
                record.JobDefinitionId,
                "create_definition",
                now,
                actor));
    }

    public async Task<WorkforceChangeResult<JobDefinitionRecord>> ArchiveDefinitionAsync(
        JobDefinitionStatusChange change,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(change);
        var organizationId = WorkforceRules.RequireOrganizationId(change.OrganizationId);
        var definitionId = WorkforceRules.RequireId(change.JobDefinitionId, "jobDefinitionId");
        var actor = WorkforceRules.RequirePrincipalId(change.ActorPrincipalId);
        var expected = WorkforceRules.RequireRowVersion(change.ExpectedRowVersion);
        var existing = await _repository
            .GetJobDefinitionAsync(organizationId, definitionId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new WorkforceNotFoundException($"Job definition '{definitionId}' was not found.");
        if (existing.Status == JobDefinitionStatuses.Archived)
        {
            throw new WorkforceConflictException(
                "The job definition is already archived.",
                WorkforceErrorCodes.JobArchived);
        }

        var now = _clock.GetUtcNow();
        var updated = await _repository
            .ArchiveJobDefinitionAsync(
                organizationId,
                definitionId,
                expected,
                now,
                cancellationToken)
            .ConfigureAwait(false)
            ?? throw new WorkforceNotFoundException($"Job definition '{definitionId}' was not found.");
        return new WorkforceChangeResult<JobDefinitionRecord>(
            updated,
            new WorkforceDomainEvent(
                "workforce.job_definition.archived",
                organizationId,
                "job_definition",
                updated.JobDefinitionId,
                "archive",
                now,
                actor));
    }

    public async Task<WorkforceChangeResult<JobVersionDetail>> CreateVersionAsync(
        JobVersionCreate create,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(create);
        var organizationId = WorkforceRules.RequireOrganizationId(create.OrganizationId);
        var definitionId = WorkforceRules.RequireId(create.JobDefinitionId, "jobDefinitionId");
        var versionNo = WorkforceRules.RequirePositive(create.VersionNo, "versionNo");
        var title = WorkforceRules.RequireText(create.Title, "title", WorkforceLimits.MaxNameLength);
        var level = WorkforceRules.NormalizeText(create.Level, "level", WorkforceLimits.MaxNameLength);
        var summary = WorkforceRules.NormalizeText(create.Summary, "summary", WorkforceLimits.MaxDescriptionLength);
        var qualifications = WorkforceRules.NormalizeText(
            create.Qualifications,
            "qualifications",
            WorkforceLimits.MaxDescriptionLength);
        var effectiveFrom = WorkforceRules.RequireDate(create.EffectiveFrom, "effectiveFrom");
        var effectiveTo = create.EffectiveTo is { } e ? WorkforceRules.RequireDate(e, "effectiveTo") : (DateOnly?)null;
        WorkforceRules.RequireDateRange(
            effectiveFrom,
            effectiveTo,
            WorkforceErrorCodes.ValidationFailed,
            inclusive: false);
        var duties = NormalizeDuties(create.Duties);
        var actor = WorkforceRules.RequirePrincipalId(create.ActorPrincipalId);
        var sourceTemplateVersionId = string.IsNullOrWhiteSpace(create.SourceTemplateVersionId)
            ? null
            : WorkforceRules.RequireId(
                create.SourceTemplateVersionId.Trim(),
                "sourceTemplateVersionId");
        var sourceTemplateElementKey = WorkforceRules.NormalizeText(
            create.SourceTemplateElementKey,
            "sourceTemplateElementKey",
            WorkforceLimits.MaxKeyLength);
        var definition = await _repository
            .GetJobDefinitionAsync(organizationId, definitionId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new WorkforceNotFoundException($"Job definition '{definitionId}' was not found.");
        if (definition.Status == JobDefinitionStatuses.Archived)
        {
            throw new WorkforceConflictException(
                "New versions cannot be added to an archived job definition.",
                WorkforceErrorCodes.JobArchived);
        }

        var existingVersions = await _repository
            .ListVersionsAsync(organizationId, definitionId, cancellationToken)
            .ConfigureAwait(false);
        if (existingVersions.Any(item => item.Version.VersionNo == versionNo))
        {
            throw new WorkforceConflictException(
                $"Job version {versionNo} already exists for this definition.",
                WorkforceErrorCodes.AlreadyExists);
        }

        var now = _clock.GetUtcNow();
        var versionId = WorkforceRules.NewJobVersionId();
        var detail = await _repository
            .CreateVersionAsync(
                new JobDefinitionVersionRecord(
                    versionId,
                    organizationId,
                    definitionId,
                    versionNo,
                    title,
                    level,
                    summary,
                    qualifications,
                    effectiveFrom,
                    effectiveTo,
                    JobVersionStatuses.Draft,
                    now,
                    now,
                    1,
                    sourceTemplateVersionId,
                    sourceTemplateElementKey),
                duties.Select((description, index) =>
                        new JobDefinitionDutyRecord(
                            WorkforceRules.NewDutyId(),
                            organizationId,
                            versionId,
                            description,
                            index))
                    .ToArray(),
                cancellationToken)
            .ConfigureAwait(false);
        return new WorkforceChangeResult<JobVersionDetail>(
            detail,
            new WorkforceDomainEvent(
                "workforce.job_version.created",
                organizationId,
                "job_definition_version",
                detail.Version.JobVersionId,
                "create_version",
                now,
                actor));
    }

    public async Task<WorkforceChangeResult<JobVersionDetail>> UpdateDraftVersionAsync(
        JobVersionUpdateDraft update,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(update);
        var organizationId = WorkforceRules.RequireOrganizationId(update.OrganizationId);
        var versionId = WorkforceRules.RequireId(update.JobVersionId, "jobVersionId");
        var title = WorkforceRules.RequireText(update.Title, "title", WorkforceLimits.MaxNameLength);
        var level = WorkforceRules.NormalizeText(update.Level, "level", WorkforceLimits.MaxNameLength);
        var summary = WorkforceRules.NormalizeText(update.Summary, "summary", WorkforceLimits.MaxDescriptionLength);
        var qualifications = WorkforceRules.NormalizeText(
            update.Qualifications,
            "qualifications",
            WorkforceLimits.MaxDescriptionLength);
        var effectiveFrom = WorkforceRules.RequireDate(update.EffectiveFrom, "effectiveFrom");
        var effectiveTo = update.EffectiveTo is { } e ? WorkforceRules.RequireDate(e, "effectiveTo") : (DateOnly?)null;
        WorkforceRules.RequireDateRange(
            effectiveFrom,
            effectiveTo,
            WorkforceErrorCodes.ValidationFailed,
            inclusive: false);
        var duties = NormalizeDuties(update.Duties);
        var actor = WorkforceRules.RequirePrincipalId(update.ActorPrincipalId);
        var expected = WorkforceRules.RequireRowVersion(update.ExpectedRowVersion);
        var existing = await _repository
            .GetVersionAsync(organizationId, versionId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new WorkforceNotFoundException($"Job version '{versionId}' was not found.");
        if (existing.Version.Status != JobVersionStatuses.Draft)
        {
            throw new WorkforceConflictException(
                "A published job version is immutable.",
                WorkforceErrorCodes.JobPublishedImmutable);
        }

        var now = _clock.GetUtcNow();
        var detail = await _repository
            .UpdateDraftVersionAsync(
                existing.Version with
                {
                    Title = title,
                    Level = level,
                    Summary = summary,
                    Qualifications = qualifications,
                    EffectiveFrom = effectiveFrom,
                    EffectiveTo = effectiveTo,
                    UpdatedAt = now,
                    RowVersion = checked(expected + 1),
                },
                duties.Select((description, index) =>
                        new JobDefinitionDutyRecord(
                            WorkforceRules.NewDutyId(),
                            organizationId,
                            versionId,
                            description,
                            index))
                    .ToArray(),
                expected,
                cancellationToken)
            .ConfigureAwait(false)
            ?? throw new WorkforceNotFoundException($"Job version '{versionId}' was not found.");
        return new WorkforceChangeResult<JobVersionDetail>(
            detail,
            new WorkforceDomainEvent(
                "workforce.job_version.updated",
                organizationId,
                "job_definition_version",
                detail.Version.JobVersionId,
                "update_draft",
                now,
                actor));
    }

    public async Task<WorkforceChangeResult<JobVersionDetail>> PublishVersionAsync(
        JobVersionPublish publish,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(publish);
        var organizationId = WorkforceRules.RequireOrganizationId(publish.OrganizationId);
        var versionId = WorkforceRules.RequireId(publish.JobVersionId, "jobVersionId");
        var actor = WorkforceRules.RequirePrincipalId(publish.ActorPrincipalId);
        var expected = WorkforceRules.RequireRowVersion(publish.ExpectedRowVersion);
        var existing = await _repository
            .GetVersionAsync(organizationId, versionId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new WorkforceNotFoundException($"Job version '{versionId}' was not found.");
        if (existing.Version.Status != JobVersionStatuses.Draft)
        {
            throw new WorkforceConflictException(
                "Only a draft job version can be published.",
                WorkforceErrorCodes.JobPublishedImmutable);
        }

        var definition = await _repository
            .GetJobDefinitionAsync(
                organizationId,
                existing.Version.JobDefinitionId,
                cancellationToken)
            .ConfigureAwait(false)
            ?? throw new WorkforceNotFoundException(
                $"Job definition '{existing.Version.JobDefinitionId}' was not found.");
        if (definition.Status == JobDefinitionStatuses.Archived)
        {
            throw new WorkforceConflictException(
                "A job version cannot be published for an archived job definition.",
                WorkforceErrorCodes.JobArchived);
        }

        var now = _clock.GetUtcNow();
        JobVersionDetail detail;
        try
        {
            detail = await _repository
                .PublishVersionAsync(
                    organizationId,
                    versionId,
                    expected,
                    now,
                    cancellationToken)
                .ConfigureAwait(false)
                ?? throw new WorkforceNotFoundException($"Job version '{versionId}' was not found.");
        }
        catch (WorkforceConflictException exception) when (
            exception.Code == WorkforceErrorCodes.JobVersionOverlap)
        {
            throw;
        }

        return new WorkforceChangeResult<JobVersionDetail>(
            detail,
            new WorkforceDomainEvent(
                "workforce.job_version.published",
                organizationId,
                "job_definition_version",
                detail.Version.JobVersionId,
                "publish",
                now,
                actor));
    }

    public async Task<WorkforceChangeResult<JobVersionDetail>> EndVersionAsync(
        JobVersionEnd end,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(end);
        var organizationId = WorkforceRules.RequireOrganizationId(end.OrganizationId);
        var versionId = WorkforceRules.RequireId(end.JobVersionId, "jobVersionId");
        var effectiveTo = WorkforceRules.RequireDate(end.EffectiveTo, "effectiveTo");
        var actor = WorkforceRules.RequirePrincipalId(end.ActorPrincipalId);
        var expected = WorkforceRules.RequireRowVersion(end.ExpectedRowVersion);
        var existing = await _repository
            .GetVersionAsync(organizationId, versionId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new WorkforceNotFoundException($"Job version '{versionId}' was not found.");
        if (existing.Version.Status != JobVersionStatuses.Active)
        {
            throw new WorkforceConflictException(
                "Only an active job version can be ended.",
                WorkforceErrorCodes.JobPublishedImmutable);
        }

        if (effectiveTo < existing.Version.EffectiveFrom)
        {
            throw new WorkforceValidationException(
                "effectiveTo must not be earlier than effectiveFrom.");
        }

        var now = _clock.GetUtcNow();
        var detail = await _repository
            .EndVersionAsync(
                organizationId,
                versionId,
                effectiveTo,
                expected,
                now,
                cancellationToken)
            .ConfigureAwait(false)
            ?? throw new WorkforceNotFoundException($"Job version '{versionId}' was not found.");
        return new WorkforceChangeResult<JobVersionDetail>(
            detail,
            new WorkforceDomainEvent(
                "workforce.job_version.ended",
                organizationId,
                "job_definition_version",
                detail.Version.JobVersionId,
                "end_version",
                now,
                actor));
    }

    public Task<JobDefinitionRecord?> GetDefinitionAsync(
        string organizationId,
        string jobDefinitionId,
        CancellationToken cancellationToken) =>
        _repository.GetJobDefinitionAsync(
            WorkforceRules.RequireOrganizationId(organizationId),
            WorkforceRules.RequireId(jobDefinitionId, "jobDefinitionId"),
            cancellationToken);

    public Task<IReadOnlyList<JobDefinitionRecord>> ListDefinitionsAsync(
        string organizationId,
        bool includeArchived,
        CancellationToken cancellationToken) =>
        _repository.ListJobDefinitionsAsync(
            WorkforceRules.RequireOrganizationId(organizationId),
            includeArchived,
            cancellationToken);

    public Task<JobVersionDetail?> GetVersionAsync(
        string organizationId,
        string jobVersionId,
        CancellationToken cancellationToken) =>
        _repository.GetVersionAsync(
            WorkforceRules.RequireOrganizationId(organizationId),
            WorkforceRules.RequireId(jobVersionId, "jobVersionId"),
            cancellationToken);

    public Task<IReadOnlyList<JobVersionDetail>> ListVersionsAsync(
        string organizationId,
        string jobDefinitionId,
        CancellationToken cancellationToken) =>
        _repository.ListVersionsAsync(
            WorkforceRules.RequireOrganizationId(organizationId),
            WorkforceRules.RequireId(jobDefinitionId, "jobDefinitionId"),
            cancellationToken);

    public Task<JobVersionDetail?> GetVersionAtDateAsync(
        string organizationId,
        string jobDefinitionId,
        DateOnly date,
        CancellationToken cancellationToken) =>
        _repository.GetVersionAtDateAsync(
            WorkforceRules.RequireOrganizationId(organizationId),
            WorkforceRules.RequireId(jobDefinitionId, "jobDefinitionId"),
            WorkforceRules.RequireDate(date, "date"),
            cancellationToken);

    private static IReadOnlyList<string> NormalizeDuties(IReadOnlyList<string>? duties)
    {
        if (duties is null || duties.Count == 0)
        {
            return [];
        }

        if (duties.Count > WorkforceLimits.MaxDuties)
        {
            throw new WorkforceValidationException(
                $"At most {WorkforceLimits.MaxDuties} duties are allowed.");
        }

        return duties
            .Select((duty, index) => WorkforceRules.RequireText(
                duty,
                $"duties[{index}]",
                WorkforceLimits.MaxDutyLength))
            .ToArray();
    }
}
