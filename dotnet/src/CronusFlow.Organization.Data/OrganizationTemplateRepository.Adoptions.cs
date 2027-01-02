using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using CronusFlow.Data;

namespace CronusFlow.Organization.Data;

internal sealed partial class OrganizationTemplateRepository
{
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
        CancellationToken cancellationToken,
        string? adoptionId = null)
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
        if (adoptionId is not null)
        {
            entity.AdoptionId = adoptionId;
        }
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

}
