using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using StoryForge.Data;

namespace StoryForge.Organization.Data;

internal sealed class OrganizationTemplateRepository : IOrganizationTemplateRepository
{
    private readonly OrganizationDbContext _context;
    private readonly TrustedDataScopeSource _trustedScopes;

    public OrganizationTemplateRepository(
        OrganizationDbContext context,
        TrustedDataScopeSource? trustedScopes = null)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
        _trustedScopes = trustedScopes ?? OrganizationModuleDatabase.CreateHostTrustedScopeSource();
    }

    public async Task<OrganizationTemplateRecord> CreateTemplateAsync(
        OrganizationTemplateRecord record,
        CancellationToken cancellationToken)
    {
        RequireOwnerWriteScope(record.OwnerOrganizationId);
        var entity = new OrganizationTemplateEntity
        {
            TemplateId = record.TemplateId,
            OwnerOrganizationId = record.OwnerOrganizationId,
            Key = record.Key,
            Name = record.Name,
            Description = record.Description,
            Visibility = record.Visibility,
            Status = record.Status,
            LatestPublishedVersionNo = record.LatestPublishedVersionNo,
            CreatedAt = record.CreatedAt,
            UpdatedAt = record.UpdatedAt,
            RowVersion = record.RowVersion,
        };
        _context.Set<OrganizationTemplateEntity>().Add(entity);
        await SaveAsync(
                cancellationToken,
                "A template with this key already exists for the owner.",
                OrganizationTemplateErrorCodes.AlreadyExists)
            .ConfigureAwait(false);
        return ToRecord(entity);
    }

    public async Task<OrganizationTemplateRecord?> GetTemplateAsync(
        string templateId,
        CancellationToken cancellationToken)
    {
        var entity = await _context.Set<OrganizationTemplateEntity>()
            .AsNoTracking()
            .SingleOrDefaultAsync(item => item.TemplateId == templateId, cancellationToken)
            .ConfigureAwait(false);
        if (entity is null)
        {
            return null;
        }

        RequireReadScope(entity.OwnerOrganizationId);
        return ToRecord(entity);
    }

    public async Task<IReadOnlyList<OrganizationTemplateRecord>> ListTemplatesAsync(
        string? ownerOrganizationId,
        bool includePlatform,
        CancellationToken cancellationToken)
    {
        IQueryable<OrganizationTemplateEntity> query =
            _context.Set<OrganizationTemplateEntity>().AsNoTracking();
        if (ownerOrganizationId is not null)
        {
            RequireOrganizationScope(ownerOrganizationId);
            query = query.Where(item =>
                item.OwnerOrganizationId == ownerOrganizationId
                || (includePlatform
                    && item.OwnerOrganizationId == null
                    && item.Visibility == OrganizationTemplateVisibilities.Platform));
        }
        else
        {
            RequireTrustedOrOrganizationScope();
            if (!includePlatform)
            {
                query = query.Where(item =>
                    item.Visibility == OrganizationTemplateVisibilities.Platform);
            }
        }

        return await query
            .OrderBy(item => item.Name)
            .ThenBy(item => item.TemplateId)
            .Select(item => ToRecord(item))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<OrganizationTemplateRecord?> UpdateTemplateStatusAsync(
        string templateId,
        string status,
        DateTimeOffset updatedAt,
        int expectedRowVersion,
        CancellationToken cancellationToken)
    {
        var entity = await _context.Set<OrganizationTemplateEntity>()
            .SingleOrDefaultAsync(item => item.TemplateId == templateId, cancellationToken)
            .ConfigureAwait(false);
        if (entity is null)
        {
            return null;
        }

        RequireOwnerWriteScope(entity.OwnerOrganizationId);
        RequireVersion(entity.RowVersion, expectedRowVersion, "template");
        entity.Status = status;
        entity.UpdatedAt = updatedAt;
        entity.RowVersion = checked(expectedRowVersion + 1);
        await SaveAsync(cancellationToken).ConfigureAwait(false);
        return ToRecord(entity);
    }

    public async Task UpdateTemplateLatestVersionAsync(
        string templateId,
        int versionNo,
        DateTimeOffset updatedAt,
        CancellationToken cancellationToken)
    {
        var entity = await _context.Set<OrganizationTemplateEntity>()
            .SingleOrDefaultAsync(item => item.TemplateId == templateId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new OrganizationNotFoundException(
                $"Template '{templateId}' was not found.",
                OrganizationTemplateErrorCodes.NotFound);
        RequireOwnerWriteScope(entity.OwnerOrganizationId);
        entity.LatestPublishedVersionNo = Math.Max(entity.LatestPublishedVersionNo, versionNo);
        entity.UpdatedAt = updatedAt;
        entity.RowVersion = checked(entity.RowVersion + 1);
        await SaveAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<OrganizationTemplateVersionRecord> CreateVersionAsync(
        OrganizationTemplateVersionRecord record,
        CancellationToken cancellationToken)
    {
        var template = await _context.Set<OrganizationTemplateEntity>()
            .AsNoTracking()
            .SingleOrDefaultAsync(
                item => item.TemplateId == record.TemplateId,
                cancellationToken)
            .ConfigureAwait(false)
            ?? throw new OrganizationNotFoundException(
                $"Template '{record.TemplateId}' was not found.",
                OrganizationTemplateErrorCodes.NotFound);
        RequireOwnerWriteScope(template.OwnerOrganizationId);
        var entity = new OrganizationTemplateVersionEntity
        {
            TemplateVersionId = record.TemplateVersionId,
            TemplateId = record.TemplateId,
            VersionNo = record.VersionNo,
            Status = record.Status,
            Changelog = record.Changelog,
            ContentHash = record.ContentHash,
            PublishedAt = record.PublishedAt,
            PublishedByPrincipalId = record.PublishedByPrincipalId,
            CreatedAt = record.CreatedAt,
            RowVersion = record.RowVersion,
        };
        _context.Set<OrganizationTemplateVersionEntity>().Add(entity);
        await SaveAsync(
                cancellationToken,
                "A template version with this number already exists.",
                OrganizationTemplateErrorCodes.AlreadyExists)
            .ConfigureAwait(false);
        return ToRecord(entity);
    }

    public async Task<OrganizationTemplateVersionRecord?> GetVersionAsync(
        string templateVersionId,
        CancellationToken cancellationToken)
    {
        var entity = await _context.Set<OrganizationTemplateVersionEntity>()
            .AsNoTracking()
            .SingleOrDefaultAsync(
                item => item.TemplateVersionId == templateVersionId,
                cancellationToken)
            .ConfigureAwait(false);
        if (entity is null)
        {
            return null;
        }

        await RequireVersionReadScopeAsync(entity.TemplateId, cancellationToken).ConfigureAwait(false);
        return ToRecord(entity);
    }

    public async Task<IReadOnlyList<OrganizationTemplateVersionRecord>> ListVersionsAsync(
        string templateId,
        CancellationToken cancellationToken)
    {
        var template = await _context.Set<OrganizationTemplateEntity>()
            .AsNoTracking()
            .SingleOrDefaultAsync(item => item.TemplateId == templateId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new OrganizationNotFoundException(
                $"Template '{templateId}' was not found.",
                OrganizationTemplateErrorCodes.NotFound);
        RequireReadScope(template.OwnerOrganizationId);
        return await _context.Set<OrganizationTemplateVersionEntity>()
            .AsNoTracking()
            .Where(item => item.TemplateId == templateId)
            .OrderBy(item => item.VersionNo)
            .Select(item => ToRecord(item))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<OrganizationTemplateVersionRecord?> PublishVersionAsync(
        string templateVersionId,
        string contentHash,
        DateTimeOffset publishedAt,
        string principalId,
        int expectedRowVersion,
        CancellationToken cancellationToken)
    {
        var entity = await _context.Set<OrganizationTemplateVersionEntity>()
            .SingleOrDefaultAsync(
                item => item.TemplateVersionId == templateVersionId,
                cancellationToken)
            .ConfigureAwait(false);
        if (entity is null)
        {
            return null;
        }

        await RequireVersionWriteScopeAsync(entity.TemplateId, cancellationToken).ConfigureAwait(false);
        RequireVersion(entity.RowVersion, expectedRowVersion, "template version");
        if (entity.Status != OrganizationTemplateVersionStatuses.Draft)
        {
            throw new OrganizationConflictException(
                "Only a draft template version can be published.",
                OrganizationTemplateErrorCodes.VersionNotDraft);
        }

        entity.Status = OrganizationTemplateVersionStatuses.Published;
        entity.ContentHash = contentHash;
        entity.PublishedAt = publishedAt;
        entity.PublishedByPrincipalId = principalId;
        entity.RowVersion = checked(expectedRowVersion + 1);
        await SaveAsync(cancellationToken).ConfigureAwait(false);
        return ToRecord(entity);
    }

    public async Task<OrganizationTemplateVersionRecord?> DeleteDraftVersionAsync(
        string templateVersionId,
        int expectedRowVersion,
        CancellationToken cancellationToken)
    {
        var entity = await _context.Set<OrganizationTemplateVersionEntity>()
            .SingleOrDefaultAsync(
                item => item.TemplateVersionId == templateVersionId,
                cancellationToken)
            .ConfigureAwait(false);
        if (entity is null)
        {
            return null;
        }

        await RequireVersionWriteScopeAsync(entity.TemplateId, cancellationToken).ConfigureAwait(false);
        RequireVersion(entity.RowVersion, expectedRowVersion, "template version");
        if (entity.Status != OrganizationTemplateVersionStatuses.Draft)
        {
            throw new OrganizationConflictException(
                "Only a draft template version can be deleted.",
                OrganizationTemplateErrorCodes.VersionImmutable);
        }

        var record = ToRecord(entity);
        await DeleteContentRowsAsync(templateVersionId, cancellationToken).ConfigureAwait(false);
        _context.Set<OrganizationTemplateVersionEntity>().Remove(entity);
        await SaveAsync(cancellationToken).ConfigureAwait(false);
        return record;
    }

    public async Task<OrganizationTemplateContent> GetContentAsync(
        string templateVersionId,
        CancellationToken cancellationToken)
    {
        var version = await _context.Set<OrganizationTemplateVersionEntity>()
            .AsNoTracking()
            .SingleOrDefaultAsync(
                item => item.TemplateVersionId == templateVersionId,
                cancellationToken)
            .ConfigureAwait(false)
            ?? throw new OrganizationNotFoundException(
                $"Template version '{templateVersionId}' was not found.",
                OrganizationTemplateErrorCodes.NotFound);
        await RequireVersionReadScopeAsync(version.TemplateId, cancellationToken).ConfigureAwait(false);

        var units = await _context.Set<TemplateUnitDefinitionEntity>()
            .AsNoTracking()
            .Where(item => item.TemplateVersionId == templateVersionId)
            .OrderBy(item => item.SortOrder)
            .ThenBy(item => item.ElementKey)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var unitKeyById = units.ToDictionary(item => item.TemplateUnitDefId, item => item.ElementKey);
        var jobs = await _context.Set<TemplateJobDefinitionEntity>()
            .AsNoTracking()
            .Where(item => item.TemplateVersionId == templateVersionId)
            .OrderBy(item => item.ElementKey)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var jobKeyById = jobs.ToDictionary(item => item.TemplateJobDefId, item => item.ElementKey);
        var duties = await _context.Set<TemplateJobDefinitionDutyEntity>()
            .AsNoTracking()
            .Where(item => item.TemplateVersionId == templateVersionId)
            .OrderBy(item => item.TemplateJobDefId)
            .ThenBy(item => item.SortOrder)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var dutiesByJob = duties
            .GroupBy(item => item.TemplateJobDefId, StringComparer.Ordinal)
            .ToDictionary(
                group => group.Key,
                group => group
                    .Select(item => new TemplateJobDuty(item.SortOrder, item.Description))
                    .ToArray(),
                StringComparer.Ordinal);
        var positions = await _context.Set<TemplatePositionDefinitionEntity>()
            .AsNoTracking()
            .Where(item => item.TemplateVersionId == templateVersionId)
            .OrderBy(item => item.ElementKey)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var positionKeyById = positions.ToDictionary(
            item => item.TemplatePositionDefId,
            item => item.ElementKey);
        var roles = await _context.Set<TemplateRoleDefinitionEntity>()
            .AsNoTracking()
            .Where(item => item.TemplateVersionId == templateVersionId)
            .OrderBy(item => item.ElementKey)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var roleKeyById = roles.ToDictionary(item => item.TemplateRoleDefId, item => item.ElementKey);
        var authorities = await _context.Set<TemplateRoleAuthorityEntity>()
            .AsNoTracking()
            .Where(item => item.TemplateVersionId == templateVersionId)
            .OrderBy(item => item.TemplateRoleDefId)
            .ThenBy(item => item.AuthorityCode)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var authoritiesByRole = authorities
            .GroupBy(item => item.TemplateRoleDefId, StringComparer.Ordinal)
            .ToDictionary(
                group => group.Key,
                group => group
                    .Select(item => new TemplateRoleAuthority(item.AuthorityCode, item.ConstraintJson))
                    .ToArray(),
                StringComparer.Ordinal);
        var responsibilities = await _context.Set<TemplateResponsibilityDefinitionEntity>()
            .AsNoTracking()
            .Where(item => item.TemplateVersionId == templateVersionId)
            .OrderBy(item => item.ElementKey)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var responsibilityKeyById = responsibilities.ToDictionary(
            item => item.TemplateResponsibilityDefId,
            item => item.ElementKey);

        var unitLinks = await _context.Set<TemplateUnitResponsibilityEntity>()
            .AsNoTracking()
            .Where(item => item.TemplateVersionId == templateVersionId)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var positionLinks = await _context.Set<TemplatePositionResponsibilityEntity>()
            .AsNoTracking()
            .Where(item => item.TemplateVersionId == templateVersionId)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var roleLinks = await _context.Set<TemplateRoleResponsibilityEntity>()
            .AsNoTracking()
            .Where(item => item.TemplateVersionId == templateVersionId)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var requirements = await _context.Set<TemplateWorkforceRequirementEntity>()
            .AsNoTracking()
            .Where(item => item.TemplateVersionId == templateVersionId)
            .OrderBy(item => item.RequirementId)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var policies = await _context.Set<TemplatePolicyAssociationEntity>()
            .AsNoTracking()
            .Where(item => item.TemplateVersionId == templateVersionId)
            .OrderBy(item => item.AssociationId)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var workflows = await _context.Set<TemplateWorkflowAssociationEntity>()
            .AsNoTracking()
            .Where(item => item.TemplateVersionId == templateVersionId)
            .OrderBy(item => item.AssociationId)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var schedules = await _context.Set<TemplateScheduleExpectationEntity>()
            .AsNoTracking()
            .Where(item => item.TemplateVersionId == templateVersionId)
            .OrderBy(item => item.ExpectationId)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return new OrganizationTemplateContent(
            units.Select(item => new TemplateUnitDefinition(
                    item.ElementKey,
                    item.ParentTemplateUnitDefId is null
                        ? null
                        : unitKeyById.GetValueOrDefault(item.ParentTemplateUnitDefId),
                    item.Name,
                    item.UnitType,
                    item.SortOrder,
                    item.IsRequired))
                .ToArray(),
            jobs.Select(item => new TemplateJobDefinition(
                    item.ElementKey,
                    item.Title,
                    item.Level,
                    item.Summary,
                    item.Qualifications,
                    dutiesByJob.GetValueOrDefault(item.TemplateJobDefId) ?? []))
                .ToArray(),
            positions.Select(item => new TemplatePositionDefinition(
                    item.ElementKey,
                    unitKeyById.GetValueOrDefault(item.TemplateUnitDefId) ?? string.Empty,
                    jobKeyById.GetValueOrDefault(item.TemplateJobDefId) ?? string.Empty,
                    item.TitleOverride,
                    item.Headcount,
                    item.ReportsToTemplatePositionDefId is null
                        ? null
                        : positionKeyById.GetValueOrDefault(
                            item.ReportsToTemplatePositionDefId),
                    item.IsRequired))
                .ToArray(),
            roles.Select(item => new TemplateRoleDefinition(
                    item.ElementKey,
                    item.Name,
                    item.ScopeKind,
                    item.Description,
                    authoritiesByRole.GetValueOrDefault(item.TemplateRoleDefId) ?? []))
                .ToArray(),
            responsibilities.Select(item => new TemplateResponsibilityDefinition(
                    item.ElementKey,
                    item.Title,
                    item.Description,
                    item.Category))
                .ToArray(),
            unitLinks
                .Where(item => unitKeyById.ContainsKey(item.TemplateUnitDefId)
                    && responsibilityKeyById.ContainsKey(item.TemplateResponsibilityDefId))
                .Select(item => new TemplateUnitResponsibilityLink(
                    unitKeyById[item.TemplateUnitDefId],
                    responsibilityKeyById[item.TemplateResponsibilityDefId]))
                .ToArray(),
            positionLinks
                .Where(item => positionKeyById.ContainsKey(item.TemplatePositionDefId)
                    && responsibilityKeyById.ContainsKey(item.TemplateResponsibilityDefId))
                .Select(item => new TemplatePositionResponsibilityLink(
                    positionKeyById[item.TemplatePositionDefId],
                    responsibilityKeyById[item.TemplateResponsibilityDefId]))
                .ToArray(),
            roleLinks
                .Where(item => roleKeyById.ContainsKey(item.TemplateRoleDefId)
                    && responsibilityKeyById.ContainsKey(item.TemplateResponsibilityDefId))
                .Select(item => new TemplateRoleResponsibilityLink(
                    roleKeyById[item.TemplateRoleDefId],
                    responsibilityKeyById[item.TemplateResponsibilityDefId]))
                .ToArray(),
            requirements
                .Where(item => positionKeyById.ContainsKey(item.TargetTemplatePositionDefId))
                .Select(item => new TemplateWorkforceRequirement(
                    item.RequirementId,
                    positionKeyById[item.TargetTemplatePositionDefId],
                    item.HolderKind,
                    item.MinCount,
                    item.MaxCount,
                    item.CapabilityOrQualification))
                .ToArray(),
            policies.Select(item => new TemplatePolicyAssociation(
                    item.PolicyKey,
                    item.TargetTemplateUnitDefId is null
                        ? null
                        : unitKeyById.GetValueOrDefault(item.TargetTemplateUnitDefId),
                    item.TargetTemplateRoleDefId is null
                        ? null
                        : roleKeyById.GetValueOrDefault(item.TargetTemplateRoleDefId)))
                .ToArray(),
            workflows.Select(item => new TemplateWorkflowAssociation(
                    item.WorkflowPackageKey,
                    item.TargetTemplateUnitDefId is null
                        ? null
                        : unitKeyById.GetValueOrDefault(item.TargetTemplateUnitDefId),
                    item.TargetTemplatePositionDefId is null
                        ? null
                        : positionKeyById.GetValueOrDefault(item.TargetTemplatePositionDefId),
                    item.TargetTemplateRoleDefId is null
                        ? null
                        : roleKeyById.GetValueOrDefault(item.TargetTemplateRoleDefId)))
                .ToArray(),
            schedules.Select(item => new TemplateScheduleExpectation(
                    item.ScheduleKind,
                    item.Cadence,
                    item.Description,
                    item.ReportingExpectation,
                    item.TargetTemplateUnitDefId is null
                        ? null
                        : unitKeyById.GetValueOrDefault(item.TargetTemplateUnitDefId),
                    item.TargetTemplatePositionDefId is null
                        ? null
                        : positionKeyById.GetValueOrDefault(item.TargetTemplatePositionDefId),
                    item.TargetTemplateRoleDefId is null
                        ? null
                        : roleKeyById.GetValueOrDefault(item.TargetTemplateRoleDefId)))
                .ToArray());
    }

    public async Task ReplaceDraftContentAsync(
        string templateVersionId,
        OrganizationTemplateContent content,
        CancellationToken cancellationToken)
    {
        var version = await _context.Set<OrganizationTemplateVersionEntity>()
            .SingleOrDefaultAsync(
                item => item.TemplateVersionId == templateVersionId,
                cancellationToken)
            .ConfigureAwait(false)
            ?? throw new OrganizationNotFoundException(
                $"Template version '{templateVersionId}' was not found.",
                OrganizationTemplateErrorCodes.NotFound);
        await RequireVersionWriteScopeAsync(version.TemplateId, cancellationToken).ConfigureAwait(false);
        if (version.Status != OrganizationTemplateVersionStatuses.Draft)
        {
            throw new OrganizationConflictException(
                "Published template versions are immutable.",
                OrganizationTemplateErrorCodes.VersionImmutable);
        }

        var normalized = OrganizationTemplateRules.Normalize(content);
        var ownsTransaction = _context.Database.CurrentTransaction is null;
        IDbContextTransaction? transaction = null;
        if (ownsTransaction)
        {
            transaction = await _context.Database
                .BeginTransactionAsync(cancellationToken)
                .ConfigureAwait(false);
            await _context.Database
                .ExecuteSqlRawAsync("PRAGMA defer_foreign_keys = ON;", cancellationToken)
                .ConfigureAwait(false);
        }

        try
        {
            await DeleteContentRowsAsync(templateVersionId, cancellationToken).ConfigureAwait(false);

            var unitIds = normalized.Units.ToDictionary(
                item => item.ElementKey,
                _ => NewEntityId("tud"),
                StringComparer.Ordinal);
            var orderedUnits = OrderUnitsByDepth(normalized.Units);
            foreach (var unit in orderedUnits)
            {
                _context.Set<TemplateUnitDefinitionEntity>().Add(new TemplateUnitDefinitionEntity
                {
                    TemplateUnitDefId = unitIds[unit.ElementKey],
                    TemplateVersionId = templateVersionId,
                    ParentTemplateUnitDefId = unit.ParentElementKey is null
                        ? null
                        : unitIds[unit.ParentElementKey],
                    ElementKey = unit.ElementKey,
                    Name = unit.Name,
                    UnitType = unit.UnitType,
                    SortOrder = unit.SortOrder,
                    IsRequired = unit.IsRequired,
                });
                await _context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            }

            var jobIds = normalized.Jobs.ToDictionary(
                item => item.ElementKey,
                _ => NewEntityId("tjd"),
                StringComparer.Ordinal);
            foreach (var job in normalized.Jobs)
            {
                _context.Set<TemplateJobDefinitionEntity>().Add(new TemplateJobDefinitionEntity
                {
                    TemplateJobDefId = jobIds[job.ElementKey],
                    TemplateVersionId = templateVersionId,
                    ElementKey = job.ElementKey,
                    Title = job.Title,
                    Level = job.Level,
                    Summary = job.Summary,
                    Qualifications = job.Qualifications,
                });
            }

            var responsibilityIds = normalized.Responsibilities.ToDictionary(
                item => item.ElementKey,
                _ => NewEntityId("trd"),
                StringComparer.Ordinal);
            foreach (var responsibility in normalized.Responsibilities)
            {
                _context.Set<TemplateResponsibilityDefinitionEntity>().Add(
                    new TemplateResponsibilityDefinitionEntity
                    {
                        TemplateResponsibilityDefId = responsibilityIds[responsibility.ElementKey],
                        TemplateVersionId = templateVersionId,
                        ElementKey = responsibility.ElementKey,
                        Title = responsibility.Title,
                        Description = responsibility.Description,
                        Category = responsibility.Category,
                    });
            }

            await _context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

            foreach (var job in normalized.Jobs)
            {
                foreach (var duty in job.Duties)
                {
                    _context.Set<TemplateJobDefinitionDutyEntity>().Add(
                        new TemplateJobDefinitionDutyEntity
                        {
                            TemplateJobDefId = jobIds[job.ElementKey],
                            TemplateVersionId = templateVersionId,
                            SortOrder = duty.SortOrder,
                            Description = duty.Description,
                        });
                }
            }

            await _context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

            var roleIds = normalized.Roles.ToDictionary(
                item => item.ElementKey,
                _ => NewEntityId("troled"),
                StringComparer.Ordinal);
            foreach (var role in normalized.Roles)
            {
                _context.Set<TemplateRoleDefinitionEntity>().Add(new TemplateRoleDefinitionEntity
                {
                    TemplateRoleDefId = roleIds[role.ElementKey],
                    TemplateVersionId = templateVersionId,
                    ElementKey = role.ElementKey,
                    Name = role.Name,
                    ScopeKind = role.ScopeKind,
                    Description = role.Description,
                });
            }

            await _context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

            foreach (var role in normalized.Roles)
            {
                foreach (var authority in role.Authorities)
                {
                    _context.Set<TemplateRoleAuthorityEntity>().Add(new TemplateRoleAuthorityEntity
                    {
                        TemplateRoleDefId = roleIds[role.ElementKey],
                        TemplateVersionId = templateVersionId,
                        AuthorityCode = authority.AuthorityCode,
                        ConstraintJson = authority.ConstraintJson,
                    });
                }
            }

            await _context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

            var positionIds = normalized.Positions.ToDictionary(
                item => item.ElementKey,
                _ => NewEntityId("tpd"),
                StringComparer.Ordinal);
            var orderedPositions = OrderPositionsByReporting(normalized.Positions);
            foreach (var position in orderedPositions)
            {
                _context.Set<TemplatePositionDefinitionEntity>().Add(
                    new TemplatePositionDefinitionEntity
                    {
                        TemplatePositionDefId = positionIds[position.ElementKey],
                        TemplateVersionId = templateVersionId,
                        TemplateUnitDefId = unitIds[position.UnitElementKey],
                        TemplateJobDefId = jobIds[position.JobElementKey],
                        ElementKey = position.ElementKey,
                        TitleOverride = position.TitleOverride,
                        Headcount = position.Headcount,
                        ReportsToTemplatePositionDefId = position.ReportsToElementKey is null
                            ? null
                            : positionIds[position.ReportsToElementKey],
                        IsRequired = position.IsRequired,
                    });
                await _context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            }

            foreach (var link in normalized.UnitResponsibilities)
            {
                _context.Set<TemplateUnitResponsibilityEntity>().Add(
                    new TemplateUnitResponsibilityEntity
                    {
                        TemplateVersionId = templateVersionId,
                        TemplateUnitDefId = unitIds[link.UnitElementKey],
                        TemplateResponsibilityDefId =
                            responsibilityIds[link.ResponsibilityElementKey],
                    });
            }

            foreach (var link in normalized.PositionResponsibilities)
            {
                _context.Set<TemplatePositionResponsibilityEntity>().Add(
                    new TemplatePositionResponsibilityEntity
                    {
                        TemplateVersionId = templateVersionId,
                        TemplatePositionDefId = positionIds[link.PositionElementKey],
                        TemplateResponsibilityDefId =
                            responsibilityIds[link.ResponsibilityElementKey],
                    });
            }

            foreach (var link in normalized.RoleResponsibilities)
            {
                _context.Set<TemplateRoleResponsibilityEntity>().Add(
                    new TemplateRoleResponsibilityEntity
                    {
                        TemplateVersionId = templateVersionId,
                        TemplateRoleDefId = roleIds[link.RoleElementKey],
                        TemplateResponsibilityDefId =
                            responsibilityIds[link.ResponsibilityElementKey],
                    });
            }

            foreach (var requirement in normalized.WorkforceRequirements)
            {
                _context.Set<TemplateWorkforceRequirementEntity>().Add(
                    new TemplateWorkforceRequirementEntity
                    {
                        RequirementId = requirement.RequirementId,
                        TemplateVersionId = templateVersionId,
                        TargetTemplatePositionDefId = positionIds[requirement.PositionElementKey],
                        HolderKind = requirement.HolderKind,
                        MinCount = requirement.MinCount,
                        MaxCount = requirement.MaxCount,
                        CapabilityOrQualification = requirement.CapabilityOrQualification,
                    });
            }

            foreach (var association in normalized.PolicyAssociations)
            {
                _context.Set<TemplatePolicyAssociationEntity>().Add(
                    new TemplatePolicyAssociationEntity
                    {
                        AssociationId = NewEntityId("tpa"),
                        TemplateVersionId = templateVersionId,
                        PolicyKey = association.PolicyKey,
                        TargetTemplateUnitDefId = association.UnitElementKey is null
                            ? null
                            : unitIds[association.UnitElementKey],
                        TargetTemplateRoleDefId = association.RoleElementKey is null
                            ? null
                            : roleIds[association.RoleElementKey],
                    });
            }

            foreach (var association in normalized.WorkflowAssociations)
            {
                _context.Set<TemplateWorkflowAssociationEntity>().Add(
                    new TemplateWorkflowAssociationEntity
                    {
                        AssociationId = NewEntityId("twa"),
                        TemplateVersionId = templateVersionId,
                        WorkflowPackageKey = association.WorkflowPackageKey,
                        TargetTemplateUnitDefId = association.UnitElementKey is null
                            ? null
                            : unitIds[association.UnitElementKey],
                        TargetTemplatePositionDefId = association.PositionElementKey is null
                            ? null
                            : positionIds[association.PositionElementKey],
                        TargetTemplateRoleDefId = association.RoleElementKey is null
                            ? null
                            : roleIds[association.RoleElementKey],
                    });
            }

            foreach (var expectation in normalized.ScheduleExpectations)
            {
                _context.Set<TemplateScheduleExpectationEntity>().Add(
                    new TemplateScheduleExpectationEntity
                    {
                        ExpectationId = NewEntityId("tse"),
                        TemplateVersionId = templateVersionId,
                        TargetTemplateUnitDefId = expectation.UnitElementKey is null
                            ? null
                            : unitIds[expectation.UnitElementKey],
                        TargetTemplatePositionDefId = expectation.PositionElementKey is null
                            ? null
                            : positionIds[expectation.PositionElementKey],
                        TargetTemplateRoleDefId = expectation.RoleElementKey is null
                            ? null
                            : roleIds[expectation.RoleElementKey],
                        ScheduleKind = expectation.ScheduleKind,
                        Cadence = expectation.Cadence,
                        Description = expectation.Description,
                        ReportingExpectation = expectation.ReportingExpectation,
                    });
            }

            await _context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            if (transaction is not null)
            {
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        catch
        {
            if (transaction is not null)
            {
                await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            }

            _context.ChangeTracker.Clear();
            throw;
        }
        finally
        {
            if (transaction is not null)
            {
                await transaction.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    public async Task<OrganizationTemplateAdoptionRecord> CreateAdoptionAsync(
        OrganizationTemplateAdoptionRecord record,
        CancellationToken cancellationToken)
    {
        RequireOrganizationScope(record.OrganizationId);
        var entity = new OrganizationTemplateAdoptionEntity
        {
            AdoptionId = record.AdoptionId,
            OrganizationId = record.OrganizationId,
            TemplateVersionId = record.TemplateVersionId,
            TemplateId = record.TemplateId,
            AdoptedAt = record.AdoptedAt,
            AdoptedByPrincipalId = record.AdoptedByPrincipalId,
            Status = record.Status,
            RowVersion = record.RowVersion,
        };
        _context.Set<OrganizationTemplateAdoptionEntity>().Add(entity);
        await SaveAsync(
                cancellationToken,
                "An active adoption for this template already exists.",
                OrganizationTemplateErrorCodes.DuplicateAdoption)
            .ConfigureAwait(false);
        return ToRecord(entity);
    }

    public async Task<OrganizationTemplateAdoptionRecord?> GetAdoptionAsync(
        string organizationId,
        string adoptionId,
        CancellationToken cancellationToken)
    {
        RequireOrganizationScope(organizationId);
        var entity = await _context.Set<OrganizationTemplateAdoptionEntity>()
            .AsNoTracking()
            .SingleOrDefaultAsync(
                item => item.OrganizationId == organizationId && item.AdoptionId == adoptionId,
                cancellationToken)
            .ConfigureAwait(false);
        return entity is null ? null : ToRecord(entity);
    }

    public async Task<IReadOnlyList<OrganizationTemplateAdoptionRecord>> ListAdoptionsAsync(
        string organizationId,
        CancellationToken cancellationToken)
    {
        RequireOrganizationScope(organizationId);
        return await _context.Set<OrganizationTemplateAdoptionEntity>()
            .AsNoTracking()
            .Where(item => item.OrganizationId == organizationId)
            .OrderByDescending(item => item.AdoptedAt)
            .ThenBy(item => item.AdoptionId)
            .Select(item => ToRecord(item))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<OrganizationTemplateAdoptionRecord?> WithdrawAdoptionAsync(
        string organizationId,
        string adoptionId,
        int expectedRowVersion,
        DateTimeOffset updatedAt,
        CancellationToken cancellationToken)
    {
        RequireOrganizationScope(organizationId);
        var entity = await _context.Set<OrganizationTemplateAdoptionEntity>()
            .SingleOrDefaultAsync(
                item => item.OrganizationId == organizationId && item.AdoptionId == adoptionId,
                cancellationToken)
            .ConfigureAwait(false);
        if (entity is null)
        {
            return null;
        }

        RequireVersion(entity.RowVersion, expectedRowVersion, "template adoption");
        entity.Status = OrganizationTemplateAdoptionStatuses.Withdrawn;
        entity.RowVersion = checked(expectedRowVersion + 1);
        await SaveAsync(cancellationToken).ConfigureAwait(false);
        return ToRecord(entity);
    }

    public async Task<OrganizationTemplateAdoptionRecord?> SupersedeAdoptionAsync(
        string organizationId,
        string adoptionId,
        DateTimeOffset updatedAt,
        CancellationToken cancellationToken)
    {
        RequireOrganizationScope(organizationId);
        var entity = await _context.Set<OrganizationTemplateAdoptionEntity>()
            .SingleOrDefaultAsync(
                item => item.OrganizationId == organizationId
                    && item.AdoptionId == adoptionId
                    && item.Status == OrganizationTemplateAdoptionStatuses.Active,
                cancellationToken)
            .ConfigureAwait(false);
        if (entity is null)
        {
            return null;
        }

        entity.Status = OrganizationTemplateAdoptionStatuses.Superseded;
        entity.RowVersion = checked(entity.RowVersion + 1);
        await SaveAsync(cancellationToken).ConfigureAwait(false);
        return ToRecord(entity);
    }

    public async Task<TemplateInstantiationRecord> CreateInstantiationAsync(
        TemplateInstantiationRecord record,
        CancellationToken cancellationToken)
    {
        RequireOrganizationScope(record.OrganizationId);
        var entity = new TemplateInstantiationEntity
        {
            InstantiationId = record.InstantiationId,
            OrganizationId = record.OrganizationId,
            AdoptionId = record.AdoptionId,
            TemplateVersionId = record.TemplateVersionId,
            Mode = record.Mode,
            StartedAt = record.StartedAt,
            CompletedAt = record.CompletedAt,
            Status = record.Status,
            SummaryJson = record.SummaryJson,
            ActorPrincipalId = record.ActorPrincipalId,
        };
        _context.Set<TemplateInstantiationEntity>().Add(entity);
        await SaveAsync(cancellationToken).ConfigureAwait(false);
        return ToRecord(entity);
    }

    public async Task<TemplateInstantiationRecord?> GetInstantiationAsync(
        string organizationId,
        string instantiationId,
        CancellationToken cancellationToken)
    {
        RequireOrganizationScope(organizationId);
        var entity = await _context.Set<TemplateInstantiationEntity>()
            .AsNoTracking()
            .SingleOrDefaultAsync(
                item => item.OrganizationId == organizationId
                    && item.InstantiationId == instantiationId,
                cancellationToken)
            .ConfigureAwait(false);
        return entity is null ? null : ToRecord(entity);
    }

    public async Task<IReadOnlyList<TemplateInstantiationRecord>> ListInstantiationsAsync(
        string organizationId,
        string? templateVersionId,
        CancellationToken cancellationToken)
    {
        RequireOrganizationScope(organizationId);
        var query = _context.Set<TemplateInstantiationEntity>()
            .AsNoTracking()
            .Where(item => item.OrganizationId == organizationId);
        if (templateVersionId is not null)
        {
            query = query.Where(item => item.TemplateVersionId == templateVersionId);
        }

        return await query
            .OrderByDescending(item => item.StartedAt)
            .ThenBy(item => item.InstantiationId)
            .Select(item => ToRecord(item))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<TemplateInstantiationRecord?> UpdateInstantiationAsync(
        string organizationId,
        string instantiationId,
        string status,
        DateTimeOffset? completedAt,
        string? summaryJson,
        CancellationToken cancellationToken)
    {
        RequireOrganizationScope(organizationId);
        var entity = await _context.Set<TemplateInstantiationEntity>()
            .SingleOrDefaultAsync(
                item => item.OrganizationId == organizationId
                    && item.InstantiationId == instantiationId,
                cancellationToken)
            .ConfigureAwait(false);
        if (entity is null)
        {
            return null;
        }

        entity.Status = status;
        entity.CompletedAt = completedAt;
        entity.SummaryJson = summaryJson;
        await SaveAsync(cancellationToken).ConfigureAwait(false);
        return ToRecord(entity);
    }

    public Task<bool> HasAppliedInstantiationAsync(
        string organizationId,
        string templateVersionId,
        CancellationToken cancellationToken)
    {
        RequireOrganizationScope(organizationId);
        return _context.Set<TemplateInstantiationEntity>()
            .AsNoTracking()
            .AnyAsync(
                item => item.OrganizationId == organizationId
                    && item.TemplateVersionId == templateVersionId
                    && item.Status == OrganizationTemplateInstantiationStatuses.Applied,
                cancellationToken);
    }

    public async Task<TemplateUpdateProposalRecord> CreateProposalAsync(
        TemplateUpdateProposalRecord record,
        CancellationToken cancellationToken)
    {
        RequireOrganizationScope(record.OrganizationId);
        var entity = new TemplateUpdateProposalEntity
        {
            ProposalId = record.ProposalId,
            OrganizationId = record.OrganizationId,
            AdoptionId = record.AdoptionId,
            FromVersionId = record.FromVersionId,
            ToVersionId = record.ToVersionId,
            Status = record.Status,
            DiffSummaryJson = record.DiffSummaryJson,
            CreatedByPrincipalId = record.CreatedByPrincipalId,
            ApprovedByPrincipalId = record.ApprovedByPrincipalId,
            CreatedAt = record.CreatedAt,
            DecidedAt = record.DecidedAt,
            RowVersion = record.RowVersion,
        };
        _context.Set<TemplateUpdateProposalEntity>().Add(entity);
        await SaveAsync(cancellationToken).ConfigureAwait(false);
        return ToRecord(entity);
    }

    public async Task<TemplateUpdateProposalRecord?> GetProposalAsync(
        string organizationId,
        string proposalId,
        CancellationToken cancellationToken)
    {
        RequireOrganizationScope(organizationId);
        var entity = await _context.Set<TemplateUpdateProposalEntity>()
            .AsNoTracking()
            .SingleOrDefaultAsync(
                item => item.OrganizationId == organizationId && item.ProposalId == proposalId,
                cancellationToken)
            .ConfigureAwait(false);
        return entity is null ? null : ToRecord(entity);
    }

    public async Task<IReadOnlyList<TemplateUpdateProposalRecord>> ListProposalsAsync(
        string organizationId,
        CancellationToken cancellationToken)
    {
        RequireOrganizationScope(organizationId);
        return await _context.Set<TemplateUpdateProposalEntity>()
            .AsNoTracking()
            .Where(item => item.OrganizationId == organizationId)
            .OrderByDescending(item => item.CreatedAt)
            .ThenBy(item => item.ProposalId)
            .Select(item => ToRecord(item))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<TemplateUpdateProposalRecord?> UpdateProposalAsync(
        string organizationId,
        string proposalId,
        string status,
        string? diffSummaryJson,
        string? approvedByPrincipalId,
        DateTimeOffset? decidedAt,
        int expectedRowVersion,
        CancellationToken cancellationToken)
    {
        RequireOrganizationScope(organizationId);
        var entity = await _context.Set<TemplateUpdateProposalEntity>()
            .SingleOrDefaultAsync(
                item => item.OrganizationId == organizationId && item.ProposalId == proposalId,
                cancellationToken)
            .ConfigureAwait(false);
        if (entity is null)
        {
            return null;
        }

        RequireVersion(entity.RowVersion, expectedRowVersion, "template update proposal");
        entity.Status = status;
        entity.DiffSummaryJson = diffSummaryJson ?? entity.DiffSummaryJson;
        entity.ApprovedByPrincipalId = approvedByPrincipalId ?? entity.ApprovedByPrincipalId;
        entity.DecidedAt = decidedAt ?? entity.DecidedAt;
        entity.RowVersion = checked(expectedRowVersion + 1);
        await SaveAsync(cancellationToken).ConfigureAwait(false);
        return ToRecord(entity);
    }

    private async Task DeleteContentRowsAsync(
        string templateVersionId,
        CancellationToken cancellationToken)
    {
        await _context.Set<TemplateUnitResponsibilityEntity>()
            .Where(item => item.TemplateVersionId == templateVersionId)
            .ExecuteDeleteAsync(cancellationToken)
            .ConfigureAwait(false);
        await _context.Set<TemplatePositionResponsibilityEntity>()
            .Where(item => item.TemplateVersionId == templateVersionId)
            .ExecuteDeleteAsync(cancellationToken)
            .ConfigureAwait(false);
        await _context.Set<TemplateRoleResponsibilityEntity>()
            .Where(item => item.TemplateVersionId == templateVersionId)
            .ExecuteDeleteAsync(cancellationToken)
            .ConfigureAwait(false);
        await _context.Set<TemplateRoleAuthorityEntity>()
            .Where(item => item.TemplateVersionId == templateVersionId)
            .ExecuteDeleteAsync(cancellationToken)
            .ConfigureAwait(false);
        await _context.Set<TemplateWorkforceRequirementEntity>()
            .Where(item => item.TemplateVersionId == templateVersionId)
            .ExecuteDeleteAsync(cancellationToken)
            .ConfigureAwait(false);
        await _context.Set<TemplatePolicyAssociationEntity>()
            .Where(item => item.TemplateVersionId == templateVersionId)
            .ExecuteDeleteAsync(cancellationToken)
            .ConfigureAwait(false);
        await _context.Set<TemplateWorkflowAssociationEntity>()
            .Where(item => item.TemplateVersionId == templateVersionId)
            .ExecuteDeleteAsync(cancellationToken)
            .ConfigureAwait(false);
        await _context.Set<TemplateScheduleExpectationEntity>()
            .Where(item => item.TemplateVersionId == templateVersionId)
            .ExecuteDeleteAsync(cancellationToken)
            .ConfigureAwait(false);
        await _context.Set<TemplateJobDefinitionDutyEntity>()
            .Where(item => item.TemplateVersionId == templateVersionId)
            .ExecuteDeleteAsync(cancellationToken)
            .ConfigureAwait(false);
        await _context.Set<TemplatePositionDefinitionEntity>()
            .Where(item => item.TemplateVersionId == templateVersionId)
            .ExecuteDeleteAsync(cancellationToken)
            .ConfigureAwait(false);
        await _context.Set<TemplateRoleDefinitionEntity>()
            .Where(item => item.TemplateVersionId == templateVersionId)
            .ExecuteDeleteAsync(cancellationToken)
            .ConfigureAwait(false);
        await _context.Set<TemplateResponsibilityDefinitionEntity>()
            .Where(item => item.TemplateVersionId == templateVersionId)
            .ExecuteDeleteAsync(cancellationToken)
            .ConfigureAwait(false);
        await _context.Set<TemplateJobDefinitionEntity>()
            .Where(item => item.TemplateVersionId == templateVersionId)
            .ExecuteDeleteAsync(cancellationToken)
            .ConfigureAwait(false);
        await _context.Set<TemplateUnitDefinitionEntity>()
            .Where(item => item.TemplateVersionId == templateVersionId)
            .ExecuteDeleteAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    private static IEnumerable<TemplateUnitDefinition> OrderUnitsByDepth(
        IReadOnlyList<TemplateUnitDefinition> units)
    {
        var byKey = units.ToDictionary(item => item.ElementKey, StringComparer.Ordinal);
        int Depth(TemplateUnitDefinition unit)
        {
            var depth = 0;
            var current = unit;
            var guard = new HashSet<string>(StringComparer.Ordinal);
            while (current.ParentElementKey is not null
                && guard.Add(current.ElementKey)
                && byKey.TryGetValue(current.ParentElementKey, out var parent))
            {
                depth++;
                current = parent;
            }

            return depth;
        }

        return units
            .OrderBy(Depth)
            .ThenBy(item => item.SortOrder)
            .ThenBy(item => item.ElementKey, StringComparer.Ordinal);
    }

    private static IEnumerable<TemplatePositionDefinition> OrderPositionsByReporting(
        IReadOnlyList<TemplatePositionDefinition> positions)
    {
        var byKey = positions.ToDictionary(item => item.ElementKey, StringComparer.Ordinal);
        int Depth(TemplatePositionDefinition position)
        {
            var depth = 0;
            var current = position;
            var guard = new HashSet<string>(StringComparer.Ordinal);
            while (current.ReportsToElementKey is not null
                && guard.Add(current.ElementKey)
                && byKey.TryGetValue(current.ReportsToElementKey, out var manager))
            {
                depth++;
                current = manager;
            }

            return depth;
        }

        return positions
            .OrderBy(Depth)
            .ThenBy(item => item.ElementKey, StringComparer.Ordinal);
    }

    private async Task RequireVersionReadScopeAsync(
        string templateId,
        CancellationToken cancellationToken)
    {
        var owner = await _context.Set<OrganizationTemplateEntity>()
            .AsNoTracking()
            .Where(item => item.TemplateId == templateId)
            .Select(item => item.OwnerOrganizationId)
            .SingleOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        RequireReadScope(owner);
    }

    private async Task RequireVersionWriteScopeAsync(
        string templateId,
        CancellationToken cancellationToken)
    {
        var template = await _context.Set<OrganizationTemplateEntity>()
            .AsNoTracking()
            .SingleOrDefaultAsync(item => item.TemplateId == templateId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new OrganizationNotFoundException(
                $"Template '{templateId}' was not found.",
                OrganizationTemplateErrorCodes.NotFound);
        RequireOwnerWriteScope(template.OwnerOrganizationId);
    }

    private void RequireReadScope(string? ownerOrganizationId)
    {
        var scope = _context.ActiveScope;
        DataScopeGuard.ValidateScope(scope);
        if (ownerOrganizationId is null || scope!.IsTrusted)
        {
            scope!.EnsureOrganizationAccessible();
            return;
        }

        DataScopeGuard.ValidateOrganizationScope(scope, ownerOrganizationId);
    }

    private void RequireOwnerWriteScope(string? ownerOrganizationId)
    {
        var scope = _context.ActiveScope;
        DataScopeGuard.ValidateScope(scope);
        if (ownerOrganizationId is null)
        {
            if (!scope!.IsTrusted)
            {
                throw new DataScopeException(
                    "Platform templates require a host trusted scope.");
            }

            return;
        }

        DataScopeGuard.ValidateOrganizationScope(scope, ownerOrganizationId);
    }

    private void RequireTrustedOrOrganizationScope()
    {
        var scope = _context.ActiveScope;
        DataScopeGuard.ValidateScope(scope);
        scope!.EnsureOrganizationAccessible();
    }

    private void RequireOrganizationScope(string organizationId) =>
        DataScopeGuard.ValidateOrganizationScope(_context.ActiveScope, organizationId);

    private static void RequireVersion(int actual, int expected, string entity)
    {
        if (actual != expected)
        {
            throw new OrganizationConflictException(
                $"The {entity} changed since it was read.",
                OrganizationErrorCodes.RowVersionConflict);
        }
    }

    private void UseTrustedScope(string name, string? organizationId = null) =>
        _context.UseScope(_trustedScopes.CreateScope(name, organizationId));

    private async Task SaveAsync(
        CancellationToken cancellationToken,
        string? uniqueMessage = null,
        string uniqueCode = OrganizationErrorCodes.Conflict)
    {
        try
        {
            await _context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            _context.ChangeTracker.Clear();
            throw;
        }
        catch (DbUpdateConcurrencyException)
        {
            _context.ChangeTracker.Clear();
            throw new OrganizationConflictException(
                "The record changed since it was read.",
                OrganizationErrorCodes.RowVersionConflict);
        }
        catch (DbUpdateException exception) when (IsConstraintViolation(exception))
        {
            _context.ChangeTracker.Clear();
            if (exception.InnerException is SqliteException sqlite
                && sqlite.Message.Contains("UNIQUE", StringComparison.OrdinalIgnoreCase))
            {
                throw new OrganizationConflictException(
                    uniqueMessage ?? "The record conflicts with an existing record.",
                    uniqueCode);
            }

            throw new OrganizationValidationException(
                "The template record violates a schema constraint.",
                OrganizationTemplateErrorCodes.ValidationFailed);
        }
    }

    private static bool IsConstraintViolation(DbUpdateException exception) =>
        exception.InnerException is SqliteException { SqliteErrorCode: 19 };

    private static string NewEntityId(string prefix) =>
        prefix + "_" + Guid.NewGuid().ToString("N");

    private static OrganizationTemplateRecord ToRecord(OrganizationTemplateEntity entity) =>
        new(
            entity.TemplateId,
            entity.OwnerOrganizationId,
            entity.Key,
            entity.Name,
            entity.Description,
            entity.Visibility,
            entity.Status,
            entity.LatestPublishedVersionNo,
            entity.CreatedAt,
            entity.UpdatedAt,
            entity.RowVersion);

    private static OrganizationTemplateVersionRecord ToRecord(
        OrganizationTemplateVersionEntity entity) =>
        new(
            entity.TemplateVersionId,
            entity.TemplateId,
            entity.VersionNo,
            entity.Status,
            entity.Changelog,
            entity.ContentHash,
            entity.PublishedAt,
            entity.PublishedByPrincipalId,
            entity.CreatedAt,
            entity.RowVersion);

    private static OrganizationTemplateAdoptionRecord ToRecord(
        OrganizationTemplateAdoptionEntity entity) =>
        new(
            entity.AdoptionId,
            entity.OrganizationId,
            entity.TemplateVersionId,
            entity.TemplateId,
            entity.AdoptedAt,
            entity.AdoptedByPrincipalId,
            entity.Status,
            entity.RowVersion);

    private static TemplateInstantiationRecord ToRecord(TemplateInstantiationEntity entity) =>
        new(
            entity.InstantiationId,
            entity.OrganizationId,
            entity.AdoptionId,
            entity.TemplateVersionId,
            entity.Mode,
            entity.StartedAt,
            entity.CompletedAt,
            entity.Status,
            entity.SummaryJson,
            entity.ActorPrincipalId);

    private static TemplateUpdateProposalRecord ToRecord(TemplateUpdateProposalEntity entity) =>
        new(
            entity.ProposalId,
            entity.OrganizationId,
            entity.AdoptionId,
            entity.FromVersionId,
            entity.ToVersionId,
            entity.Status,
            entity.DiffSummaryJson,
            entity.CreatedByPrincipalId,
            entity.ApprovedByPrincipalId,
            entity.CreatedAt,
            entity.DecidedAt,
            entity.RowVersion);
}
