using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using CronusFlow.Data;

namespace CronusFlow.Organization.Data;

internal sealed partial class OrganizationTemplateRepository
{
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
        }

        try
        {
            await DeleteContentRowsAsync(templateVersionId, cancellationToken).ConfigureAwait(false);

            var unitIds = normalized.Units.ToDictionary(
                item => item.ElementKey,
                _ => NewEntityId("tud"),
                StringComparer.Ordinal);
            var unitEntities = new List<(TemplateUnitDefinition Unit, TemplateUnitDefinitionEntity Entity)>();
            foreach (var unit in normalized.Units)
            {
                var entity = new TemplateUnitDefinitionEntity
                {
                    TemplateUnitDefId = unitIds[unit.ElementKey],
                    TemplateVersionId = templateVersionId,
                    ParentTemplateUnitDefId = null,
                    ElementKey = unit.ElementKey,
                    Name = unit.Name,
                    UnitType = unit.UnitType,
                    SortOrder = unit.SortOrder,
                    IsRequired = unit.IsRequired,
                };
                _context.Set<TemplateUnitDefinitionEntity>().Add(entity);
                unitEntities.Add((unit, entity));
            }

            await _context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            foreach (var (unit, entity) in unitEntities)
            {
                entity.ParentTemplateUnitDefId = unit.ParentElementKey is null
                    ? null
                    : unitIds[unit.ParentElementKey];
            }

            await _context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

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
            var positionEntities = new List<
                (TemplatePositionDefinition Position, TemplatePositionDefinitionEntity Entity)>();
            foreach (var position in normalized.Positions)
            {
                var entity = new TemplatePositionDefinitionEntity
                {
                    TemplatePositionDefId = positionIds[position.ElementKey],
                    TemplateVersionId = templateVersionId,
                    TemplateUnitDefId = unitIds[position.UnitElementKey],
                    TemplateJobDefId = jobIds[position.JobElementKey],
                    ElementKey = position.ElementKey,
                    TitleOverride = position.TitleOverride,
                    Headcount = position.Headcount,
                    ReportsToTemplatePositionDefId = null,
                    IsRequired = position.IsRequired,
                };
                _context.Set<TemplatePositionDefinitionEntity>().Add(entity);
                positionEntities.Add((position, entity));
            }

            await _context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            foreach (var (position, entity) in positionEntities)
            {
                entity.ReportsToTemplatePositionDefId = position.ReportsToElementKey is null
                    ? null
                    : positionIds[position.ReportsToElementKey];
            }

            await _context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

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

}
