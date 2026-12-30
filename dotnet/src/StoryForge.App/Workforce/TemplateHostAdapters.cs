using StoryForge.App.Web.Workflows;
using StoryForge.Data;
using StoryForge.Organization;
using StoryForge.Organization.Data;
using StoryForge.Workforce;

namespace StoryForge.App.Workforce;

/// <summary>Host adapter that lets template instantiation provision real workforce records.</summary>
internal sealed class WorkforceTemplateTarget : IOrganizationTemplateWorkforceTarget
{
    private readonly IWorkforceJobService _jobs;
    private readonly IWorkforcePositionService _positions;

    public WorkforceTemplateTarget(
        IWorkforceJobService jobs,
        IWorkforcePositionService positions)
    {
        _jobs = jobs ?? throw new ArgumentNullException(nameof(jobs));
        _positions = positions ?? throw new ArgumentNullException(nameof(positions));
    }

    public async Task<IReadOnlyList<TemplateProvisionedRecord>> ListProvisionedAsync(
        string organizationId,
        string? templateVersionId,
        CancellationToken cancellationToken)
    {
        var records = new List<TemplateProvisionedRecord>();
        var positions = await _positions
            .ListPositionsAsync(organizationId, true, null, null, cancellationToken)
            .ConfigureAwait(false);
        records.AddRange(positions
            .Where(item => item.SourceTemplateVersionId is not null
                && (templateVersionId is null
                    || string.Equals(
                        item.SourceTemplateVersionId,
                        templateVersionId,
                        StringComparison.Ordinal)))
            .Select(item => new TemplateProvisionedRecord(
                item.Status == PositionStatuses.Closed ? "position_closed" : "position",
                item.SourceTemplateElementKey ?? item.Code,
                item.PositionId)));
        var definitions = await _jobs
            .ListDefinitionsAsync(organizationId, true, cancellationToken)
            .ConfigureAwait(false);
        foreach (var definition in definitions)
        {
            if (definition.Status == JobDefinitionStatuses.Archived)
            {
                continue;
            }

            var elementKey = definition.SourceTemplateElementKey ?? definition.Code;
            var versions = await _jobs
                .ListVersionsAsync(organizationId, definition.JobDefinitionId, cancellationToken)
                .ConfigureAwait(false);
            var version = templateVersionId is null
                ? versions
                    .Where(item => item.Version.Status == JobVersionStatuses.Active)
                    .OrderByDescending(item => item.Version.EffectiveFrom)
                    .ThenByDescending(item => item.Version.VersionNo)
                    .FirstOrDefault()
                : versions
                    .Where(item => string.Equals(
                            item.Version.SourceTemplateVersionId,
                            templateVersionId,
                            StringComparison.Ordinal)
                        && item.Version.Status != JobVersionStatuses.Draft)
                    .OrderByDescending(item => item.Version.EffectiveFrom)
                    .ThenByDescending(item => item.Version.VersionNo)
                    .FirstOrDefault();
            if (templateVersionId is not null
                && version is null)
            {
                // Legacy template-provisioned jobs have no provenance. They are
                // still discoverable for update proposals by their code, but are
                // not treated as already provisioned for a newer template version.
                continue;
            }

            version ??= versions
                .Where(item => item.Version.Status != JobVersionStatuses.Draft)
                .OrderByDescending(item => item.Version.EffectiveFrom)
                .ThenByDescending(item => item.Version.VersionNo)
                .FirstOrDefault();
            records.Add(new TemplateProvisionedRecord(
                "job_definition",
                elementKey,
                definition.JobDefinitionId,
                version?.Version.JobVersionId));
            if (version is not null)
            {
                records.Add(new TemplateProvisionedRecord(
                    "job_version",
                    elementKey,
                    version.Version.JobVersionId,
                    definition.JobDefinitionId));
            }
        }

        return records;
    }

    public async Task<IReadOnlyList<string>> ListJobDefinitionCodesAsync(
        string organizationId,
        CancellationToken cancellationToken)
    {
        var definitions = await _jobs
            .ListDefinitionsAsync(organizationId, true, cancellationToken)
            .ConfigureAwait(false);
        return definitions.Select(item => item.Code).ToArray();
    }

    public async Task<IReadOnlyList<string>> ListOpenPositionCodesAsync(
        string organizationId,
        CancellationToken cancellationToken)
    {
        var positions = await _positions
            .ListPositionsAsync(organizationId, false, null, null, cancellationToken)
            .ConfigureAwait(false);
        return positions.Select(item => item.Code).ToArray();
    }

    public async Task<TemplateJobProvisionResult> CreateJobAsync(
        string organizationId,
        string templateVersionId,
        TemplateJobProvisionRequest request,
        string actorPrincipalId,
        CancellationToken cancellationToken)
    {
        var definition = await _jobs
            .CreateDefinitionAsync(
                new JobDefinitionCreate(
                    organizationId,
                    request.Code,
                    null,
                    actorPrincipalId,
                    templateVersionId,
                    request.ElementKey),
                cancellationToken)
            .ConfigureAwait(false);
        try
        {
            var version = await _jobs
                .CreateVersionAsync(
                    new JobVersionCreate(
                        organizationId,
                        definition.Record.JobDefinitionId,
                        1,
                        request.Title,
                        request.Level,
                        request.Summary,
                        request.Qualifications,
                        request.EffectiveFrom,
                        null,
                        request.Duties,
                        actorPrincipalId,
                        templateVersionId,
                        request.ElementKey),
                    cancellationToken)
                .ConfigureAwait(false);
            await _jobs
                .PublishVersionAsync(
                    new JobVersionPublish(
                        organizationId,
                        version.Record.Version.JobVersionId,
                        version.Record.Version.RowVersion,
                        actorPrincipalId),
                    cancellationToken)
                .ConfigureAwait(false);
            return new TemplateJobProvisionResult(
                request.ElementKey,
                definition.Record.JobDefinitionId,
                version.Record.Version.JobVersionId);
        }
        catch
        {
            try
            {
                await _jobs
                    .ArchiveDefinitionAsync(
                        new JobDefinitionStatusChange(
                            organizationId,
                            definition.Record.JobDefinitionId,
                            definition.Record.RowVersion,
                            actorPrincipalId),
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

    public async Task<TemplateJobProvisionResult> CreateJobVersionAsync(
        string organizationId,
        string templateVersionId,
        string jobDefinitionId,
        TemplateJobProvisionRequest request,
        string actorPrincipalId,
        CancellationToken cancellationToken)
    {
        var versions = await _jobs
            .ListVersionsAsync(organizationId, jobDefinitionId, cancellationToken)
            .ConfigureAwait(false);
        var nextVersionNo = versions.Count == 0
            ? 1
            : versions.Max(item => item.Version.VersionNo) + 1;
        var latestPublished = versions
            .Where(item => item.Version.Status != JobVersionStatuses.Draft)
            .OrderByDescending(item => item.Version.EffectiveFrom)
            .ThenByDescending(item => item.Version.VersionNo)
            .FirstOrDefault();
        var effectiveFrom = request.EffectiveFrom;
        if (latestPublished is not null
            && effectiveFrom <= latestPublished.Version.EffectiveFrom)
        {
            effectiveFrom = latestPublished.Version.EffectiveFrom.AddDays(1);
        }

        var existingTemplateVersion = versions
            .Where(item => string.Equals(
                    item.Version.SourceTemplateVersionId,
                    templateVersionId,
                    StringComparison.Ordinal)
                && string.Equals(
                    item.Version.SourceTemplateElementKey,
                    request.ElementKey,
                    StringComparison.Ordinal))
            .OrderByDescending(item => item.Version.VersionNo)
            .FirstOrDefault();
        if (existingTemplateVersion is not null)
        {
            if (existingTemplateVersion.Version.Status != JobVersionStatuses.Draft)
            {
                return new TemplateJobProvisionResult(
                    request.ElementKey,
                    jobDefinitionId,
                    existingTemplateVersion.Version.JobVersionId);
            }

            await _jobs
                .PublishVersionAsync(
                    new JobVersionPublish(
                        organizationId,
                        existingTemplateVersion.Version.JobVersionId,
                        existingTemplateVersion.Version.RowVersion,
                        actorPrincipalId),
                    cancellationToken)
                .ConfigureAwait(false);
            return new TemplateJobProvisionResult(
                request.ElementKey,
                jobDefinitionId,
                existingTemplateVersion.Version.JobVersionId);
        }

        var created = await _jobs
            .CreateVersionAsync(
                new JobVersionCreate(
                    organizationId,
                    jobDefinitionId,
                    nextVersionNo,
                    request.Title,
                    request.Level,
                    request.Summary,
                    request.Qualifications,
                    effectiveFrom,
                    null,
                    request.Duties,
                    actorPrincipalId,
                    templateVersionId,
                    request.ElementKey),
                cancellationToken)
            .ConfigureAwait(false);
        await _jobs
            .PublishVersionAsync(
                new JobVersionPublish(
                    organizationId,
                    created.Record.Version.JobVersionId,
                    created.Record.Version.RowVersion,
                    actorPrincipalId),
                cancellationToken)
            .ConfigureAwait(false);
        return new TemplateJobProvisionResult(
            request.ElementKey,
            jobDefinitionId,
            created.Record.Version.JobVersionId);
    }

    public async Task<TemplatePositionProvisionResult> CreatePositionAsync(
        string organizationId,
        string templateVersionId,
        TemplatePositionProvisionRequest request,
        string actorPrincipalId,
        CancellationToken cancellationToken)
    {
        var created = await _positions
            .CreatePositionAsync(
                new PositionCreate(
                    organizationId,
                    request.UnitId,
                    request.JobDefinitionId,
                    request.JobVersionId,
                    request.Code,
                    request.TitleOverride,
                    null,
                    request.Headcount,
                    null,
                    PositionStatuses.Active,
                    request.EffectiveFrom,
                    null,
                    templateVersionId,
                    request.ElementKey,
                    actorPrincipalId),
                cancellationToken)
            .ConfigureAwait(false);
        return new TemplatePositionProvisionResult(
            request.ElementKey,
            created.Record.PositionId);
    }

    public async Task<TemplatePositionProvisionResult> UpdatePositionAsync(
        string organizationId,
        string templateVersionId,
        string elementKey,
        string positionId,
        string unitId,
        string jobDefinitionId,
        string jobVersionId,
        string? titleOverride,
        int headcount,
        DateOnly effectiveFrom,
        string actorPrincipalId,
        CancellationToken cancellationToken)
    {
        var existing = await _positions
            .GetPositionAsync(organizationId, positionId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new WorkforceNotFoundException(
                $"Position '{positionId}' was not found.");
        if (effectiveFrom <= existing.EffectiveFrom)
        {
            effectiveFrom = existing.EffectiveFrom.AddDays(1);
        }

        var versioned = await _positions
            .VersionPositionAsync(
                new PositionVersion(
                    organizationId,
                    positionId,
                    unitId,
                    jobVersionId,
                    effectiveFrom,
                    existing.RowVersion,
                    actorPrincipalId,
                    "Template update proposal",
                    jobDefinitionId,
                    UpdateDetails: true,
                    NewTitleOverride: titleOverride,
                    NewHeadcount: headcount,
                    SourceTemplateVersionId: templateVersionId,
                    SourceTemplateElementKey: elementKey),
                cancellationToken)
            .ConfigureAwait(false);
        return new TemplatePositionProvisionResult(
            elementKey,
            versioned.Record.PositionId);
    }

    public async Task AddPositionReportingAsync(
        string organizationId,
        string positionId,
        string reportsToPositionId,
        string relationshipType,
        DateOnly effectiveFrom,
        string actorPrincipalId,
        CancellationToken cancellationToken)
    {
        var existing = await _positions
            .ListReportingRelationshipsAsync(organizationId, positionId, cancellationToken)
            .ConfigureAwait(false);
        if (existing.Any(item =>
                item.EffectiveTo is null
                && string.Equals(
                    item.RelationshipType,
                    relationshipType,
                    StringComparison.Ordinal)
                && string.Equals(
                    item.ReportsToPositionId,
                    reportsToPositionId,
                    StringComparison.Ordinal)))
        {
            return;
        }

        foreach (var relationship in existing.Where(item =>
                     item.EffectiveTo is null
                     && string.Equals(
                         item.RelationshipType,
                         relationshipType,
                         StringComparison.Ordinal)).ToArray())
        {
            var effectiveTo = relationship.EffectiveFrom >= effectiveFrom
                ? relationship.EffectiveFrom.AddDays(1)
                : effectiveFrom;
            await _positions
                .EndReportingRelationshipAsync(
                    new PositionReportingEnd(
                        organizationId,
                        relationship.PositionReportingId,
                        effectiveTo,
                        relationship.RowVersion,
                        actorPrincipalId),
                    cancellationToken)
                .ConfigureAwait(false);
        }

        await _positions
            .AddReportingRelationshipAsync(
                new PositionReportingCreate(
                    organizationId,
                    positionId,
                    reportsToPositionId,
                    relationshipType,
                    effectiveFrom,
                    null,
                    actorPrincipalId),
                cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task CompensateAsync(
        string organizationId,
        IReadOnlyList<TemplateProvisionedRecord> created,
        string actorPrincipalId,
        CancellationToken cancellationToken)
    {
        Exception? firstError = null;
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        foreach (var record in created.Reverse())
        {
            try
            {
                if (record.Kind == "position")
                {
                    var position = await _positions
                        .GetPositionAsync(
                            organizationId,
                            record.RecordId,
                            cancellationToken)
                        .ConfigureAwait(false);
                    if (position is null || position.Status == PositionStatuses.Closed)
                    {
                        continue;
                    }

                    var closeDate = today > position.EffectiveFrom
                        ? today
                        : position.EffectiveFrom.AddDays(1);
                    await _positions
                        .ClosePositionAsync(
                            new PositionClose(
                                organizationId,
                                position.PositionId,
                                closeDate,
                                position.RowVersion,
                                actorPrincipalId,
                                "Template instantiation compensation"),
                            cancellationToken)
                        .ConfigureAwait(false);
                }
                else if (record.Kind == "job_version")
                {
                    var version = await _jobs
                        .GetVersionAsync(organizationId, record.RecordId, cancellationToken)
                        .ConfigureAwait(false);
                    if (version is null
                        || version.Version.Status != JobVersionStatuses.Active)
                    {
                        continue;
                    }

                    var endDate = today >= version.Version.EffectiveFrom
                        ? today
                        : version.Version.EffectiveFrom;
                    await _jobs
                        .EndVersionAsync(
                            new JobVersionEnd(
                                organizationId,
                                record.RecordId,
                                endDate,
                                version.Version.RowVersion,
                                actorPrincipalId),
                            cancellationToken)
                        .ConfigureAwait(false);
                }
                else if (record.Kind == "job_definition")
                {
                    var definition = await _jobs
                        .GetDefinitionAsync(
                            organizationId,
                            record.RecordId,
                            cancellationToken)
                        .ConfigureAwait(false);
                    if (definition is null
                        || definition.Status == JobDefinitionStatuses.Archived)
                    {
                        continue;
                    }

                    await _jobs
                        .ArchiveDefinitionAsync(
                            new JobDefinitionStatusChange(
                                organizationId,
                                definition.JobDefinitionId,
                                definition.RowVersion,
                                actorPrincipalId),
                            cancellationToken)
                        .ConfigureAwait(false);
                }
            }
            catch (Exception exception) when (
                exception is WorkforceException or OrganizationException)
            {
                firstError ??= exception;
            }
        }

        if (firstError is not null)
        {
            throw firstError;
        }
    }
}

/// <summary>Host adapter that resolves workflow package keys and authority codes.</summary>
internal sealed class OrganizationTemplateReferenceDirectory
    : IOrganizationTemplateReferenceDirectory
{
    private readonly IOrganizationGovernanceService _governance;
    private readonly OrganizationDbContext _organizationDb;
    private readonly string _workflowsDirectory;
    private readonly string? _dataDirectory;

    public OrganizationTemplateReferenceDirectory(
        IOrganizationGovernanceService governance,
        OrganizationDbContext organizationDb,
        string workflowsDirectory,
        string? dataDirectory)
    {
        _governance = governance ?? throw new ArgumentNullException(nameof(governance));
        _organizationDb = organizationDb
            ?? throw new ArgumentNullException(nameof(organizationDb));
        _workflowsDirectory = workflowsDirectory
            ?? throw new ArgumentNullException(nameof(workflowsDirectory));
        _dataDirectory = dataDirectory;
    }

    public Task<bool> WorkflowPackageExistsAsync(
        string? organizationId,
        string workflowPackageKey,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(workflowPackageKey))
        {
            return Task.FromResult(false);
        }

        var catalog = new WorkflowCatalog(_workflowsDirectory, _dataDirectory);
        var discovery = catalog.Discover(
            string.IsNullOrWhiteSpace(organizationId) ? "platform" : organizationId);
        return Task.FromResult(discovery.Packages.Any(item =>
            string.Equals(
                item.Package.Id,
                workflowPackageKey.Trim(),
                StringComparison.OrdinalIgnoreCase)));
    }

    public async Task<bool> AuthorityCodeExistsAsync(
        string? organizationId,
        string authorityCode,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(organizationId))
        {
            // Platform templates have no target organization yet; the code is
            // resolved again against the adopting organization at preview.
            return true;
        }

        if (string.IsNullOrWhiteSpace(authorityCode))
        {
            return false;
        }

        _organizationDb.UseScope(DataScope.ForOrganization(organizationId));
        var authorities = await _governance
            .ListAuthoritiesAsync(organizationId, false, cancellationToken)
            .ConfigureAwait(false);
        return authorities.Any(item => string.Equals(
            item.AuthorityCode,
            authorityCode.Trim(),
            StringComparison.OrdinalIgnoreCase));
    }
}
