namespace CronusFlow.Organization;

public sealed class OrganizationTemplateService : IOrganizationTemplateService
{
    private readonly IOrganizationTemplateRepository _repository;
    private readonly IOrganizationTemplateReferenceDirectory? _referenceDirectory;
    private readonly TimeProvider _clock;

    public OrganizationTemplateService(
        IOrganizationTemplateRepository repository,
        IOrganizationTemplateReferenceDirectory? referenceDirectory = null,
        TimeProvider? clock = null)
    {
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        _referenceDirectory = referenceDirectory;
        _clock = clock ?? TimeProvider.System;
    }

    public async Task<OrganizationTemplateRecord> CreateTemplateAsync(
        OrganizationTemplateCreate create,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(create);
        var ownerOrganizationId = create.OwnerOrganizationId is null
            ? null
            : OrganizationRules.RequireOrganizationId(create.OwnerOrganizationId);
        var key = OrganizationTemplateRules.RequireText(
            create.Key,
            "key",
            128);
        if (create.Visibility == OrganizationTemplateVisibilities.Platform
            && ownerOrganizationId is not null)
        {
            throw new OrganizationTemplateValidationException(
                [new("visibility", "A platform template cannot have an owner organization.")]);
        }

        if (create.Visibility != OrganizationTemplateVisibilities.Platform
            && ownerOrganizationId is null)
        {
            throw new OrganizationTemplateValidationException(
                [new("ownerOrganizationId", "A non-platform template requires an owner organization.")]);
        }

        var visibility = OrganizationTemplateRules.RequireOneOf(
            create.Visibility,
            "visibility",
            OrganizationTemplateVisibilities.IsValid);
        var name = OrganizationTemplateRules.RequireText(create.Name, "name", 200);
        var description = OrganizationTemplateRules.NormalizeText(
            create.Description,
            "description",
            2000);
        _ = OrganizationTemplateRules.RequirePrincipalId(create.ActorPrincipalId);
        var now = _clock.GetUtcNow();
        return await _repository
            .CreateTemplateAsync(
                new OrganizationTemplateRecord(
                    OrganizationTemplateRules.NewTemplateId(),
                    ownerOrganizationId,
                    key,
                    name,
                    description,
                    visibility,
                    OrganizationTemplateStatuses.Active,
                    0,
                    now,
                    now,
                    1),
                cancellationToken)
            .ConfigureAwait(false);
    }

    public Task<OrganizationTemplateRecord?> GetTemplateAsync(
        string templateId,
        CancellationToken cancellationToken) =>
        _repository.GetTemplateAsync(
            OrganizationTemplateRules.RequireId(templateId, "templateId"),
            cancellationToken);

    public Task<IReadOnlyList<OrganizationTemplateRecord>> ListTemplatesAsync(
        string? ownerOrganizationId,
        bool includePlatform,
        CancellationToken cancellationToken) =>
        _repository.ListTemplatesAsync(
            ownerOrganizationId is null
                ? null
                : OrganizationRules.RequireOrganizationId(ownerOrganizationId),
            includePlatform,
            cancellationToken);

    public async Task<OrganizationTemplateVersionRecord> CreateVersionAsync(
        OrganizationTemplateCreateVersion create,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(create);
        var templateId = OrganizationTemplateRules.RequireId(create.TemplateId, "templateId");
        _ = OrganizationTemplateRules.RequirePrincipalId(create.ActorPrincipalId);
        var template = await _repository
            .GetTemplateAsync(templateId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new OrganizationNotFoundException(
                $"Template '{templateId}' was not found.",
                OrganizationTemplateErrorCodes.NotFound);
        if (template.Status != OrganizationTemplateStatuses.Active)
        {
            throw new OrganizationConflictException(
                "A deprecated template cannot receive new versions.",
                OrganizationTemplateErrorCodes.VersionNotDraft);
        }

        var versions = await _repository
            .ListVersionsAsync(templateId, cancellationToken)
            .ConfigureAwait(false);
        var nextVersionNo = versions.Count == 0 ? 1 : versions.Max(item => item.VersionNo) + 1;
        var now = _clock.GetUtcNow();
        return await _repository
            .CreateVersionAsync(
                new OrganizationTemplateVersionRecord(
                    OrganizationTemplateRules.NewVersionId(),
                    templateId,
                    nextVersionNo,
                    OrganizationTemplateVersionStatuses.Draft,
                    OrganizationTemplateRules.NormalizeText(create.Changelog, "changelog", 2000),
                    null,
                    null,
                    null,
                    now,
                    1),
                cancellationToken)
            .ConfigureAwait(false);
    }

    public Task<IReadOnlyList<OrganizationTemplateVersionRecord>> ListVersionsAsync(
        string templateId,
        CancellationToken cancellationToken) =>
        _repository.ListVersionsAsync(
            OrganizationTemplateRules.RequireId(templateId, "templateId"),
            cancellationToken);

    public Task<OrganizationTemplateVersionRecord?> GetVersionAsync(
        string templateVersionId,
        CancellationToken cancellationToken) =>
        _repository.GetVersionAsync(
            OrganizationTemplateRules.RequireId(templateVersionId, "templateVersionId"),
            cancellationToken);

    public Task<OrganizationTemplateContent> GetContentAsync(
        string templateVersionId,
        CancellationToken cancellationToken) =>
        _repository.GetContentAsync(
            OrganizationTemplateRules.RequireId(templateVersionId, "templateVersionId"),
            cancellationToken);

    public async Task<OrganizationTemplateVersionRecord> UpdateDraftContentAsync(
        OrganizationTemplateDraftUpdate update,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(update);
        var versionId = OrganizationTemplateRules.RequireId(
            update.TemplateVersionId,
            "templateVersionId");
        _ = OrganizationTemplateRules.RequirePrincipalId(update.ActorPrincipalId);
        ArgumentNullException.ThrowIfNull(update.Content);
        var version = await _repository
            .GetVersionAsync(versionId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new OrganizationNotFoundException(
                $"Template version '{versionId}' was not found.",
                OrganizationTemplateErrorCodes.NotFound);
        if (version.Status != OrganizationTemplateVersionStatuses.Draft)
        {
            throw new OrganizationConflictException(
                "Published template versions are immutable.",
                OrganizationTemplateErrorCodes.VersionImmutable);
        }

        await _repository
            .ReplaceDraftContentAsync(versionId, update.Content, cancellationToken)
            .ConfigureAwait(false);
        return version;
    }

    public async Task<OrganizationTemplateValidationResult> ValidateVersionAsync(
        string templateVersionId,
        string? targetOrganizationId,
        CancellationToken cancellationToken)
    {
        var versionId = OrganizationTemplateRules.RequireId(
            templateVersionId,
            "templateVersionId");
        var target = targetOrganizationId is null
            ? null
            : OrganizationRules.RequireOrganizationId(targetOrganizationId);
        var version = await _repository
            .GetVersionAsync(versionId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new OrganizationNotFoundException(
                $"Template version '{versionId}' was not found.",
                OrganizationTemplateErrorCodes.NotFound);
        var template = await _repository
            .GetTemplateAsync(version.TemplateId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new OrganizationNotFoundException(
                $"Template '{version.TemplateId}' was not found.",
                OrganizationTemplateErrorCodes.NotFound);
        var content = await _repository
            .GetContentAsync(versionId, cancellationToken)
            .ConfigureAwait(false);
        var errors = new List<OrganizationTemplateValidationError>();
        errors.AddRange(OrganizationTemplateRules.ValidateContent(content));
        errors.AddRange(
            await OrganizationTemplateRules
                .ValidateReferencesAsync(
                    OrganizationTemplateRules.Normalize(content),
                    new OrganizationTemplateReferenceContext(
                        template.OwnerOrganizationId,
                        target),
                    _referenceDirectory,
                    cancellationToken)
                .ConfigureAwait(false));

        var hash = OrganizationTemplateRules.ComputeContentHash(content);
        return new OrganizationTemplateValidationResult(errors.Count == 0, hash, errors);
    }

    public async Task<OrganizationTemplateVersionRecord> PublishVersionAsync(
        OrganizationTemplatePublish publish,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(publish);
        var versionId = OrganizationTemplateRules.RequireId(
            publish.TemplateVersionId,
            "templateVersionId");
        var actor = OrganizationTemplateRules.RequirePrincipalId(publish.ActorPrincipalId);
        var version = await _repository
            .GetVersionAsync(versionId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new OrganizationNotFoundException(
                $"Template version '{versionId}' was not found.",
                OrganizationTemplateErrorCodes.NotFound);
        if (version.Status != OrganizationTemplateVersionStatuses.Draft)
        {
            throw new OrganizationConflictException(
                "Only a draft template version can be published.",
                OrganizationTemplateErrorCodes.VersionNotDraft);
        }

        var template = await _repository
            .GetTemplateAsync(version.TemplateId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new OrganizationNotFoundException(
                $"Template '{version.TemplateId}' was not found.",
                OrganizationTemplateErrorCodes.NotFound);
        var content = await _repository
            .GetContentAsync(versionId, cancellationToken)
            .ConfigureAwait(false);
        var errors = new List<OrganizationTemplateValidationError>();
        errors.AddRange(OrganizationTemplateRules.ValidateContent(content));
        errors.AddRange(
            await OrganizationTemplateRules
                .ValidateReferencesAsync(
                    OrganizationTemplateRules.Normalize(content),
                    new OrganizationTemplateReferenceContext(
                        template.OwnerOrganizationId,
                        null),
                    _referenceDirectory,
                    cancellationToken)
                .ConfigureAwait(false));

        if (errors.Count > 0)
        {
            throw new OrganizationTemplateValidationException(errors);
        }

        var hash = OrganizationTemplateRules.ComputeContentHash(content);
        var now = _clock.GetUtcNow();
        var published = await _repository
            .PublishVersionAsync(versionId, hash, now, actor, version.RowVersion, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new OrganizationNotFoundException(
                $"Template version '{versionId}' was not found.",
                OrganizationTemplateErrorCodes.NotFound);
        await _repository
            .UpdateTemplateLatestVersionAsync(
                version.TemplateId,
                version.VersionNo,
                now,
                cancellationToken)
            .ConfigureAwait(false);
        return published;
    }

    public async Task<OrganizationTemplateVersionRecord> CreateDraftFromPublishedAsync(
        OrganizationTemplateDraftFromPublished create,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(create);
        var sourceVersionId = OrganizationTemplateRules.RequireId(
            create.TemplateVersionId,
            "templateVersionId");
        _ = OrganizationTemplateRules.RequirePrincipalId(create.ActorPrincipalId);
        var source = await _repository
            .GetVersionAsync(sourceVersionId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new OrganizationNotFoundException(
                $"Template version '{sourceVersionId}' was not found.",
                OrganizationTemplateErrorCodes.NotFound);
        if (source.Status == OrganizationTemplateVersionStatuses.Draft)
        {
            throw new OrganizationConflictException(
                "A new draft starts from a published template version.",
                OrganizationTemplateErrorCodes.VersionNotPublished);
        }

        var versions = await _repository
            .ListVersionsAsync(source.TemplateId, cancellationToken)
            .ConfigureAwait(false);
        var nextVersionNo = versions.Max(item => item.VersionNo) + 1;
        var now = _clock.GetUtcNow();
        var draft = await _repository
            .CreateVersionAsync(
                new OrganizationTemplateVersionRecord(
                    OrganizationTemplateRules.NewVersionId(),
                    source.TemplateId,
                    nextVersionNo,
                    OrganizationTemplateVersionStatuses.Draft,
                    OrganizationTemplateRules.NormalizeText(create.Changelog, "changelog", 2000),
                    null,
                    null,
                    null,
                    now,
                    1),
                cancellationToken)
            .ConfigureAwait(false);
        try
        {
            var content = await _repository
                .GetContentAsync(sourceVersionId, cancellationToken)
                .ConfigureAwait(false);
            await _repository
                .ReplaceDraftContentAsync(draft.TemplateVersionId, content, cancellationToken)
                .ConfigureAwait(false);
            return draft;
        }
        catch
        {
            try
            {
                await _repository
                    .DeleteDraftVersionAsync(draft.TemplateVersionId, 1, CancellationToken.None)
                    .ConfigureAwait(false);
            }
            catch
            {
                // Preserve the original failure.
            }

            throw;
        }
    }

    public async Task DeleteDraftVersionAsync(
        OrganizationTemplateVersionDelete delete,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(delete);
        var versionId = OrganizationTemplateRules.RequireId(
            delete.TemplateVersionId,
            "templateVersionId");
        _ = OrganizationTemplateRules.RequirePrincipalId(delete.ActorPrincipalId);
        var expected = OrganizationTemplateRules.RequireRowVersion(delete.ExpectedRowVersion);
        var deleted = await _repository
            .DeleteDraftVersionAsync(versionId, expected, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new OrganizationNotFoundException(
                $"Template version '{versionId}' was not found.",
                OrganizationTemplateErrorCodes.NotFound);
        _ = deleted;
    }

    public async Task<OrganizationTemplateRecord> DeprecateTemplateAsync(
        OrganizationTemplateDeprecate deprecate,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(deprecate);
        var templateId = OrganizationTemplateRules.RequireId(
            deprecate.TemplateId,
            "templateId");
        _ = OrganizationTemplateRules.RequirePrincipalId(deprecate.ActorPrincipalId);
        var expected = OrganizationTemplateRules.RequireRowVersion(
            deprecate.ExpectedRowVersion);
        var template = await _repository
            .GetTemplateAsync(templateId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new OrganizationNotFoundException(
                $"Template '{templateId}' was not found.",
                OrganizationTemplateErrorCodes.NotFound);
        if (template.Status == OrganizationTemplateStatuses.Deprecated)
        {
            throw new OrganizationConflictException(
                "The template is already deprecated.",
                OrganizationTemplateErrorCodes.NotFound);
        }

        var now = _clock.GetUtcNow();
        return await _repository
            .UpdateTemplateStatusAsync(
                templateId,
                OrganizationTemplateStatuses.Deprecated,
                now,
                expected,
                cancellationToken)
            .ConfigureAwait(false)
            ?? throw new OrganizationNotFoundException(
                $"Template '{templateId}' was not found.",
                OrganizationTemplateErrorCodes.NotFound);
    }

    public async Task<OrganizationTemplateExportDocument> ExportVersionAsync(
        string templateVersionId,
        CancellationToken cancellationToken)
    {
        var versionId = OrganizationTemplateRules.RequireId(
            templateVersionId,
            "templateVersionId");
        var version = await _repository
            .GetVersionAsync(versionId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new OrganizationNotFoundException(
                $"Template version '{versionId}' was not found.",
                OrganizationTemplateErrorCodes.NotFound);
        if (version.Status == OrganizationTemplateVersionStatuses.Draft
            || version.ContentHash is null)
        {
            throw new OrganizationConflictException(
                "Only a published template version can be exported.",
                OrganizationTemplateErrorCodes.VersionNotPublished);
        }

        var template = await _repository
            .GetTemplateAsync(version.TemplateId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new OrganizationNotFoundException(
                $"Template '{version.TemplateId}' was not found.",
                OrganizationTemplateErrorCodes.NotFound);
        var content = await _repository
            .GetContentAsync(versionId, cancellationToken)
            .ConfigureAwait(false);
        var hash = OrganizationTemplateRules.ComputeContentHash(content);
        if (!string.Equals(hash, version.ContentHash, StringComparison.Ordinal))
        {
            throw new OrganizationConflictException(
                "The published template content hash does not match its content.",
                OrganizationTemplateErrorCodes.VersionImmutable);
        }

        return new OrganizationTemplateExportDocument(
            "organization-template/v1",
            template.TemplateId,
            template.OwnerOrganizationId,
            template.Key,
            template.Name,
            template.Description,
            template.Visibility,
            version.VersionNo,
            version.Changelog,
            hash,
            content);
    }

    public async Task<OrganizationTemplateVersionRecord> ImportVersionAsync(
        OrganizationTemplateImport import,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(import);
        var templateId = OrganizationTemplateRules.RequireId(import.TemplateId, "templateId");
        var ownerOrganizationId = import.OwnerOrganizationId is null
            ? null
            : OrganizationRules.RequireOrganizationId(import.OwnerOrganizationId);
        var key = OrganizationTemplateRules.RequireText(import.Key, "key", 128);
        var name = OrganizationTemplateRules.RequireText(import.Name, "name", 200);
        var description = OrganizationTemplateRules.NormalizeText(
            import.Description,
            "description",
            2000);
        var visibility = OrganizationTemplateRules.RequireOneOf(
            import.Visibility,
            "visibility",
            OrganizationTemplateVisibilities.IsValid);
        if (visibility == OrganizationTemplateVisibilities.Platform
            && ownerOrganizationId is not null)
        {
            throw new OrganizationTemplateValidationException(
                [new("visibility", "A platform template cannot have an owner organization.")]);
        }

        if (visibility != OrganizationTemplateVisibilities.Platform
            && ownerOrganizationId is null)
        {
            throw new OrganizationTemplateValidationException(
                [new("ownerOrganizationId", "A non-platform template requires an owner organization.")]);
        }

        if (import.VersionNo <= 0)
        {
            throw new OrganizationTemplateValidationException(
                [new("versionNo", "versionNo must be positive.")]);
        }

        var changelog = OrganizationTemplateRules.NormalizeText(
            import.Changelog,
            "changelog",
            2000);
        _ = OrganizationTemplateRules.RequirePrincipalId(import.ActorPrincipalId);
        ArgumentNullException.ThrowIfNull(import.Content);
        var normalized = OrganizationTemplateRules.Normalize(import.Content);
        var errors = OrganizationTemplateRules.ValidateContent(normalized).ToList();
        var hash = OrganizationTemplateRules.ComputeContentHash(normalized);
        if (!string.Equals(hash, import.ContentHash, StringComparison.OrdinalIgnoreCase))
        {
            errors.Add(new(
                "contentHash",
                "The exported template content hash does not match the content."));
        }

        errors.AddRange(
            await OrganizationTemplateRules
                .ValidateReferencesAsync(
                    normalized,
                    new OrganizationTemplateReferenceContext(ownerOrganizationId, null),
                    _referenceDirectory,
                    cancellationToken)
                .ConfigureAwait(false));
        if (errors.Count > 0)
        {
            throw new OrganizationTemplateValidationException(errors);
        }

        var existing = await _repository
            .GetTemplateAsync(templateId, cancellationToken)
            .ConfigureAwait(false);
        if (existing is null)
        {
            var now = _clock.GetUtcNow();
            existing = await _repository
                .CreateTemplateAsync(
                    new OrganizationTemplateRecord(
                        templateId,
                        ownerOrganizationId,
                        key,
                        name,
                        description,
                        visibility,
                        OrganizationTemplateStatuses.Active,
                        0,
                        now,
                        now,
                        1),
                    cancellationToken)
                .ConfigureAwait(false);
        }
        else if (!string.Equals(existing.Key, key, StringComparison.Ordinal)
            || !string.Equals(
                existing.OwnerOrganizationId,
                ownerOrganizationId,
                StringComparison.Ordinal))
        {
            throw new OrganizationConflictException(
                "The imported template id conflicts with a different template.",
                OrganizationTemplateErrorCodes.AlreadyExists);
        }

        var versions = await _repository
            .ListVersionsAsync(templateId, cancellationToken)
            .ConfigureAwait(false);
        if (versions.Any(item => item.VersionNo == import.VersionNo))
        {
            throw new OrganizationConflictException(
                "A template version with this number already exists.",
                OrganizationTemplateErrorCodes.AlreadyExists);
        }

        var createdAt = _clock.GetUtcNow();
        var draft = await _repository
            .CreateVersionAsync(
                new OrganizationTemplateVersionRecord(
                    OrganizationTemplateRules.NewVersionId(),
                    templateId,
                    import.VersionNo,
                    OrganizationTemplateVersionStatuses.Draft,
                    changelog,
                    null,
                    null,
                    null,
                    createdAt,
                    1),
                cancellationToken)
            .ConfigureAwait(false);
        try
        {
            await _repository
                .ReplaceDraftContentAsync(draft.TemplateVersionId, normalized, cancellationToken)
                .ConfigureAwait(false);
            var published = await _repository
                .PublishVersionAsync(
                    draft.TemplateVersionId,
                    hash,
                    createdAt,
                    import.ActorPrincipalId,
                    draft.RowVersion,
                    cancellationToken)
                .ConfigureAwait(false)
                ?? throw new OrganizationNotFoundException(
                    $"Template version '{draft.TemplateVersionId}' was not found.",
                    OrganizationTemplateErrorCodes.NotFound);
            await _repository
                .UpdateTemplateLatestVersionAsync(
                    templateId,
                    import.VersionNo,
                    createdAt,
                    cancellationToken)
                .ConfigureAwait(false);
            return published;
        }
        catch
        {
            try
            {
                await _repository
                    .DeleteDraftVersionAsync(
                        draft.TemplateVersionId,
                        draft.RowVersion,
                        CancellationToken.None)
                    .ConfigureAwait(false);
            }
            catch
            {
                // Preserve the original failure.
            }

            throw;
        }
    }
}
