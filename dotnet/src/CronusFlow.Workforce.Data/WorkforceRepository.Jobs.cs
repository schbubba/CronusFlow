using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using CronusFlow.Data;

namespace CronusFlow.Workforce.Data;

internal sealed partial class WorkforceRepository
{
    // ---- Jobs ------------------------------------------------------------

    public async Task<JobDefinitionRecord> CreateJobDefinitionAsync(
        JobDefinitionRecord record,
        CancellationToken cancellationToken)
    {
        UseOrg(record.OrganizationId);
        var entity = new JobDefinitionEntity
        {
            JobDefinitionId = record.JobDefinitionId,
            OrganizationId = record.OrganizationId,
            Code = record.Code,
            JobFamily = record.JobFamily,
            Status = record.Status,
            SourceTemplateVersionId = record.SourceTemplateVersionId,
            SourceTemplateElementKey = record.SourceTemplateElementKey,
            CreatedAt = record.CreatedAt,
            UpdatedAt = record.UpdatedAt,
            RowVersion = record.RowVersion,
        };
        _context.JobDefinitions.Add(entity);
        await SaveAsync(
                cancellationToken,
                "A job definition with this code already exists.",
                WorkforceErrorCodes.AlreadyExists)
            .ConfigureAwait(false);
        return ToRecord(entity);
    }

    public async Task<JobDefinitionRecord?> GetJobDefinitionAsync(
        string organizationId,
        string jobDefinitionId,
        CancellationToken cancellationToken)
    {
        UseOrg(organizationId);
        var entity = await _context.JobDefinitions
            .AsNoTracking()
            .SingleOrDefaultAsync(
                item => item.OrganizationId == organizationId
                    && item.JobDefinitionId == jobDefinitionId,
                cancellationToken)
            .ConfigureAwait(false);
        return entity is null ? null : ToRecord(entity);
    }

    public async Task<JobDefinitionRecord?> GetJobDefinitionByCodeAsync(
        string organizationId,
        string code,
        CancellationToken cancellationToken)
    {
        UseOrg(organizationId);
        var entity = await _context.JobDefinitions
            .AsNoTracking()
            .SingleOrDefaultAsync(
                item => item.OrganizationId == organizationId && item.Code == code,
                cancellationToken)
            .ConfigureAwait(false);
        return entity is null ? null : ToRecord(entity);
    }

    public async Task<IReadOnlyList<JobDefinitionRecord>> ListJobDefinitionsAsync(
        string organizationId,
        bool includeArchived,
        CancellationToken cancellationToken)
    {
        UseOrg(organizationId);
        var query = _context.JobDefinitions
            .AsNoTracking()
            .Where(item => item.OrganizationId == organizationId);
        if (!includeArchived)
        {
            query = query.Where(item => item.Status != JobDefinitionStatuses.Archived);
        }

        return await query
            .OrderBy(item => item.Code)
            .Select(item => ToRecord(item))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<JobDefinitionRecord?> ArchiveJobDefinitionAsync(
        string organizationId,
        string jobDefinitionId,
        int expectedRowVersion,
        DateTimeOffset updatedAt,
        CancellationToken cancellationToken)
    {
        UseOrg(organizationId);
        var entity = await _context.JobDefinitions
            .SingleOrDefaultAsync(
                item => item.OrganizationId == organizationId
                    && item.JobDefinitionId == jobDefinitionId,
                cancellationToken)
            .ConfigureAwait(false);
        if (entity is null)
        {
            return null;
        }

        RequireVersion(entity.RowVersion, expectedRowVersion, "job definition");
        entity.Status = JobDefinitionStatuses.Archived;
        entity.UpdatedAt = updatedAt;
        entity.RowVersion = expectedRowVersion + 1;
        await SaveAsync(cancellationToken).ConfigureAwait(false);
        return ToRecord(entity);
    }

    public async Task<JobVersionDetail> CreateVersionAsync(
        JobDefinitionVersionRecord version,
        IReadOnlyList<JobDefinitionDutyRecord> duties,
        CancellationToken cancellationToken)
    {
        UseOrg(version.OrganizationId);
        var entity = new JobDefinitionVersionEntity
        {
            JobVersionId = version.JobVersionId,
            OrganizationId = version.OrganizationId,
            JobDefinitionId = version.JobDefinitionId,
            VersionNo = version.VersionNo,
            Title = version.Title,
            Level = version.Level,
            Summary = version.Summary,
            Qualifications = version.Qualifications,
            EffectiveFrom = version.EffectiveFrom,
            EffectiveTo = version.EffectiveTo,
            Status = version.Status,
            SourceTemplateVersionId = version.SourceTemplateVersionId,
            SourceTemplateElementKey = version.SourceTemplateElementKey,
            CreatedAt = version.CreatedAt,
            UpdatedAt = version.UpdatedAt,
            RowVersion = version.RowVersion,
        };
        _context.JobVersions.Add(entity);
        var dutyEntities = duties.Select(ToEntity).ToArray();
        await using var transaction = await DatabaseTransactionScope.BeginAsync(_context, cancellationToken).ConfigureAwait(false);
        await SaveAsync(
                cancellationToken,
                "A job version with this number already exists.",
                WorkforceErrorCodes.AlreadyExists)
            .ConfigureAwait(false);
        _context.JobDuties.AddRange(dutyEntities);
        await SaveAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new JobVersionDetail(
            ToRecord(entity),
            dutyEntities
                .OrderBy(item => item.SortOrder)
                .Select(ToRecord)
                .ToArray());
    }

    public async Task<JobVersionDetail?> GetVersionAsync(
        string organizationId,
        string jobVersionId,
        CancellationToken cancellationToken)
    {
        UseOrg(organizationId);
        var entity = await _context.JobVersions
            .AsNoTracking()
            .SingleOrDefaultAsync(
                item => item.OrganizationId == organizationId
                    && item.JobVersionId == jobVersionId,
                cancellationToken)
            .ConfigureAwait(false);
        if (entity is null)
        {
            return null;
        }

        return await LoadDetailAsync(entity, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<JobVersionDetail>> ListVersionsAsync(
        string organizationId,
        string jobDefinitionId,
        CancellationToken cancellationToken)
    {
        UseOrg(organizationId);
        var versions = await _context.JobVersions
            .AsNoTracking()
            .Where(item => item.OrganizationId == organizationId
                && item.JobDefinitionId == jobDefinitionId)
            .OrderBy(item => item.VersionNo)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var result = new List<JobVersionDetail>(versions.Count);
        foreach (var version in versions)
        {
            result.Add(await LoadDetailAsync(version, cancellationToken).ConfigureAwait(false));
        }

        return result;
    }

    public async Task<JobVersionDetail?> UpdateDraftVersionAsync(
        JobDefinitionVersionRecord version,
        IReadOnlyList<JobDefinitionDutyRecord> duties,
        int expectedRowVersion,
        CancellationToken cancellationToken)
    {
        UseOrg(version.OrganizationId);
        var entity = await _context.JobVersions
            .SingleOrDefaultAsync(
                item => item.OrganizationId == version.OrganizationId
                    && item.JobVersionId == version.JobVersionId,
                cancellationToken)
            .ConfigureAwait(false);
        if (entity is null)
        {
            return null;
        }

        RequireVersion(entity.RowVersion, expectedRowVersion, "job version");
        if (entity.Status != JobVersionStatuses.Draft)
        {
            throw new WorkforceConflictException(
                "A published job version is immutable.",
                WorkforceErrorCodes.JobPublishedImmutable);
        }

        entity.Title = version.Title;
        entity.Level = version.Level;
        entity.Summary = version.Summary;
        entity.Qualifications = version.Qualifications;
        entity.EffectiveFrom = version.EffectiveFrom;
        entity.EffectiveTo = version.EffectiveTo;
        entity.UpdatedAt = version.UpdatedAt;
        entity.RowVersion = expectedRowVersion + 1;
        var oldDuties = await _context.JobDuties
            .Where(item => item.OrganizationId == version.OrganizationId
                && item.JobVersionId == version.JobVersionId)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var dutyEntities = duties.Select(ToEntity).ToArray();
        await using var transaction = await DatabaseTransactionScope.BeginAsync(_context, cancellationToken).ConfigureAwait(false);
        await SaveAsync(cancellationToken).ConfigureAwait(false);
        _context.JobDuties.RemoveRange(oldDuties);
        await SaveAsync(cancellationToken).ConfigureAwait(false);
        _context.JobDuties.AddRange(dutyEntities);
        await SaveAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new JobVersionDetail(
            ToRecord(entity),
            dutyEntities
                .OrderBy(item => item.SortOrder)
                .Select(ToRecord)
                .ToArray());
    }

    public async Task<JobVersionDetail?> PublishVersionAsync(
        string organizationId,
        string jobVersionId,
        int expectedRowVersion,
        DateTimeOffset updatedAt,
        CancellationToken cancellationToken)
    {
        UseOrg(organizationId);
        var entity = await _context.JobVersions
            .SingleOrDefaultAsync(
                item => item.OrganizationId == organizationId
                    && item.JobVersionId == jobVersionId,
                cancellationToken)
            .ConfigureAwait(false);
        if (entity is null)
        {
            return null;
        }

        RequireVersion(entity.RowVersion, expectedRowVersion, "job version");
        if (entity.Status != JobVersionStatuses.Draft)
        {
            throw new WorkforceConflictException(
                "Only a draft job version can be published.",
                WorkforceErrorCodes.JobPublishedImmutable);
        }

        var existingVersions = await _context.JobVersions
            .Where(item => item.OrganizationId == organizationId
                && item.JobDefinitionId == entity.JobDefinitionId
                && item.Status != JobVersionStatuses.Draft
                && item.JobVersionId != jobVersionId)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var retiring = new List<JobDefinitionVersionEntity>();
        foreach (var previous in existingVersions)
        {
            if (previous.Status == JobVersionStatuses.Active
                && previous.EffectiveTo is null)
            {
                if (previous.EffectiveFrom >= entity.EffectiveFrom)
                {
                    throw new WorkforceConflictException(
                        "The new job version must start after the current active version.",
                        WorkforceErrorCodes.JobVersionOverlap);
                }

                retiring.Add(previous);
                continue;
            }

            var previousEnd = previous.EffectiveTo ?? DateOnly.MaxValue;
            var newEnd = entity.EffectiveTo ?? DateOnly.MaxValue;
            if (previous.EffectiveFrom <= newEnd && previousEnd >= entity.EffectiveFrom)
            {
                throw new WorkforceConflictException(
                    "The new job version overlaps an existing published version.",
                    WorkforceErrorCodes.JobVersionOverlap);
            }
        }

        await using var transaction = await DatabaseTransactionScope.BeginAsync(_context, cancellationToken).ConfigureAwait(false);
        foreach (var previous in retiring)
        {
            previous.EffectiveTo = entity.EffectiveFrom.AddDays(-1);
            previous.Status = JobVersionStatuses.Retired;
            previous.UpdatedAt = updatedAt;
            previous.RowVersion = checked(previous.RowVersion + 1);
        }

        if (retiring.Count > 0)
        {
            await SaveAsync(cancellationToken).ConfigureAwait(false);
        }

        entity.Status = JobVersionStatuses.Active;
        entity.UpdatedAt = updatedAt;
        entity.RowVersion = expectedRowVersion + 1;
        await SaveAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return await LoadDetailAsync(entity, cancellationToken).ConfigureAwait(false);
    }

    public async Task<JobVersionDetail?> EndVersionAsync(
        string organizationId,
        string jobVersionId,
        DateOnly effectiveTo,
        int expectedRowVersion,
        DateTimeOffset updatedAt,
        CancellationToken cancellationToken)
    {
        UseOrg(organizationId);
        var entity = await _context.JobVersions
            .SingleOrDefaultAsync(
                item => item.OrganizationId == organizationId
                    && item.JobVersionId == jobVersionId,
                cancellationToken)
            .ConfigureAwait(false);
        if (entity is null)
        {
            return null;
        }

        RequireVersion(entity.RowVersion, expectedRowVersion, "job version");
        entity.EffectiveTo = effectiveTo;
        entity.Status = JobVersionStatuses.Retired;
        entity.UpdatedAt = updatedAt;
        entity.RowVersion = expectedRowVersion + 1;
        await SaveAsync(cancellationToken).ConfigureAwait(false);
        return await LoadDetailAsync(entity, cancellationToken).ConfigureAwait(false);
    }

    public async Task<JobVersionDetail?> GetVersionAtDateAsync(
        string organizationId,
        string jobDefinitionId,
        DateOnly date,
        CancellationToken cancellationToken)
    {
        UseOrg(organizationId);
        var entity = await _context.JobVersions
            .AsNoTracking()
            .Where(item => item.OrganizationId == organizationId
                && item.JobDefinitionId == jobDefinitionId
                && item.Status != JobVersionStatuses.Draft
                && item.EffectiveFrom <= date
                && (item.EffectiveTo == null || item.EffectiveTo >= date))
            .OrderByDescending(item => item.EffectiveFrom)
            .ThenByDescending(item => item.VersionNo)
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        return entity is null
            ? null
            : await LoadDetailAsync(entity, cancellationToken).ConfigureAwait(false);
    }

}
