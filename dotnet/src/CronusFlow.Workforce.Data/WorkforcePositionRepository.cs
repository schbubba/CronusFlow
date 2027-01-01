using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using CronusFlow.Data;

namespace CronusFlow.Workforce.Data;

internal sealed class WorkforcePositionRepository :
    IWorkforcePositionRepository,
    IWorkforceAssignmentRepository,
    IWorkforceReportingRepository
{
    private readonly WorkforceDbContext _context;

    public WorkforcePositionRepository(WorkforceDbContext context)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
    }

    public async Task<PositionRecord> CreatePositionAsync(
        PositionRecord record,
        CancellationToken cancellationToken)
    {
        UseOrg(record.OrganizationId);
        var entity = ToEntity(record);
        _context.Positions.Add(entity);
        await SaveAsync(
                cancellationToken,
                "An open position with this code already exists.",
                WorkforceErrorCodes.PositionCodeExists)
            .ConfigureAwait(false);
        return ToRecord(entity);
    }

    public async Task<PositionRecord?> GetPositionAsync(
        string organizationId,
        string positionId,
        CancellationToken cancellationToken)
    {
        UseOrg(organizationId);
        var entity = await _context.Positions
            .AsNoTracking()
            .SingleOrDefaultAsync(
                item => item.OrganizationId == organizationId
                    && item.PositionId == positionId,
                cancellationToken)
            .ConfigureAwait(false);
        return entity is null ? null : ToRecord(entity);
    }

    public async Task<PositionRecord?> FindOpenPositionByCodeAsync(
        string organizationId,
        string code,
        CancellationToken cancellationToken)
    {
        UseOrg(organizationId);
        var entity = await _context.Positions
            .AsNoTracking()
            .Where(item => item.OrganizationId == organizationId
                && item.Code == code
                && item.Status != PositionStatuses.Closed)
            .OrderByDescending(item => item.EffectiveFrom)
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        return entity is null ? null : ToRecord(entity);
    }

    public async Task<IReadOnlyList<PositionRecord>> ListPositionsAsync(
        string organizationId,
        bool includeClosed,
        string? unitId,
        DateOnly? asOf,
        CancellationToken cancellationToken)
    {
        UseOrg(organizationId);
        var query = _context.Positions
            .AsNoTracking()
            .Where(item => item.OrganizationId == organizationId);
        if (!includeClosed)
        {
            query = query.Where(item => item.Status != PositionStatuses.Closed);
        }

        if (unitId is not null)
        {
            query = query.Where(item => item.UnitId == unitId);
        }

        if (asOf is { } date)
        {
            query = query.Where(item =>
                item.EffectiveFrom <= date
                && (item.EffectiveTo == null || item.EffectiveTo > date));
        }

        return await query
            .OrderBy(item => item.Code)
            .ThenByDescending(item => item.EffectiveFrom)
            .ThenBy(item => item.PositionId)
            .Select(item => ToRecord(item))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<PositionRecord> VersionPositionAsync(
        PositionRecord closedRecord,
        PositionRecord successor,
        int expectedRowVersion,
        CancellationToken cancellationToken)
    {
        UseOrg(closedRecord.OrganizationId);
        await using var transaction = await DatabaseTransactionScope.BeginAsync(_context, cancellationToken).ConfigureAwait(false);
        var old = await _context.Positions
            .SingleOrDefaultAsync(
                item => item.OrganizationId == closedRecord.OrganizationId
                    && item.PositionId == closedRecord.PositionId,
                cancellationToken)
            .ConfigureAwait(false)
            ?? throw new WorkforceNotFoundException(
                $"Position '{closedRecord.PositionId}' was not found.");
        RequireVersion(old.RowVersion, expectedRowVersion, "position");
        if (old.Status == PositionStatuses.Closed)
        {
            throw new WorkforceConflictException(
                "The position is already closed.",
                WorkforceErrorCodes.PositionClosed);
        }

        old.Status = closedRecord.Status;
        old.EffectiveTo = closedRecord.EffectiveTo;
        old.ClosedAt = closedRecord.ClosedAt;
        old.UpdatedAt = closedRecord.UpdatedAt;
        old.RowVersion = checked(expectedRowVersion + 1);
        var openRelationships = await _context.PositionReporting
            .Where(item => item.OrganizationId == closedRecord.OrganizationId
                && (item.PositionId == closedRecord.PositionId
                    || item.ReportsToPositionId == closedRecord.PositionId)
                && item.EffectiveTo == null)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        foreach (var relationship in openRelationships)
        {
            relationship.EffectiveTo = relationship.EffectiveFrom >= closedRecord.EffectiveTo
                ? relationship.EffectiveFrom.AddDays(1)
                : closedRecord.EffectiveTo;
            relationship.RowVersion = checked(relationship.RowVersion + 1);
        }

        var next = ToEntity(successor);
        _context.Positions.Add(next);
        await SaveAsync(
                cancellationToken,
                "An open position with this code already exists.",
                WorkforceErrorCodes.PositionCodeExists)
            .ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return ToRecord(next);
    }

    public async Task<PositionRecord?> ClosePositionAsync(
        PositionRecord position,
        int expectedRowVersion,
        CancellationToken cancellationToken)
    {
        UseOrg(position.OrganizationId);
        var entity = await _context.Positions
            .SingleOrDefaultAsync(
                item => item.OrganizationId == position.OrganizationId
                    && item.PositionId == position.PositionId,
                cancellationToken)
            .ConfigureAwait(false);
        if (entity is null)
        {
            return null;
        }

        RequireVersion(entity.RowVersion, expectedRowVersion, "position");
        entity.Status = position.Status;
        entity.EffectiveTo = position.EffectiveTo;
        entity.ClosedAt = position.ClosedAt;
        entity.UpdatedAt = position.UpdatedAt;
        entity.RowVersion = checked(expectedRowVersion + 1);
        await SaveAsync(cancellationToken).ConfigureAwait(false);
        return ToRecord(entity);
    }

    public async Task<int> CountOpenPositionsInUnitAsync(
        string organizationId,
        string unitId,
        CancellationToken cancellationToken)
    {
        UseOrg(organizationId);
        return await _context.Positions
            .AsNoTracking()
            .CountAsync(
                item => item.OrganizationId == organizationId
                    && item.UnitId == unitId
                    && item.Status != PositionStatuses.Closed
                    && item.EffectiveTo == null,
                cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<PositionResponsibilityRecord> CreateResponsibilityAsync(
        PositionResponsibilityRecord record,
        CancellationToken cancellationToken)
    {
        UseOrg(record.OrganizationId);
        var entity = new PositionResponsibilityEntity
        {
            PositionResponsibilityId = record.PositionResponsibilityId,
            OrganizationId = record.OrganizationId,
            PositionId = record.PositionId,
            ResponsibilityId = record.ResponsibilityId,
            Weight = record.Weight,
            EffectiveFrom = record.EffectiveFrom,
            EffectiveTo = record.EffectiveTo,
            CreatedAt = record.CreatedAt,
        };
        _context.PositionResponsibilities.Add(entity);
        await SaveAsync(
                cancellationToken,
                "The position responsibility already exists.",
                WorkforceErrorCodes.PositionResponsibilityOverlap)
            .ConfigureAwait(false);
        return ToRecord(entity);
    }

    public async Task<PositionResponsibilityRecord?> GetResponsibilityAsync(
        string organizationId,
        string positionResponsibilityId,
        CancellationToken cancellationToken)
    {
        UseOrg(organizationId);
        var entity = await _context.PositionResponsibilities
            .AsNoTracking()
            .SingleOrDefaultAsync(
                item => item.OrganizationId == organizationId
                    && item.PositionResponsibilityId == positionResponsibilityId,
                cancellationToken)
            .ConfigureAwait(false);
        return entity is null ? null : ToRecord(entity);
    }

    public async Task<PositionResponsibilityRecord?> EndResponsibilityAsync(
        string organizationId,
        string positionResponsibilityId,
        DateOnly effectiveTo,
        CancellationToken cancellationToken)
    {
        UseOrg(organizationId);
        var entity = await _context.PositionResponsibilities
            .SingleOrDefaultAsync(
                item => item.OrganizationId == organizationId
                    && item.PositionResponsibilityId == positionResponsibilityId,
                cancellationToken)
            .ConfigureAwait(false);
        if (entity is null)
        {
            return null;
        }

        entity.EffectiveTo = effectiveTo;
        await SaveAsync(cancellationToken).ConfigureAwait(false);
        return ToRecord(entity);
    }

    public async Task<IReadOnlyList<PositionResponsibilityRecord>> ListResponsibilitiesAsync(
        string organizationId,
        string positionId,
        CancellationToken cancellationToken)
    {
        UseOrg(organizationId);
        return await _context.PositionResponsibilities
            .AsNoTracking()
            .Where(item => item.OrganizationId == organizationId
                && item.PositionId == positionId)
            .OrderBy(item => item.EffectiveFrom)
            .ThenBy(item => item.PositionResponsibilityId)
            .Select(item => ToRecord(item))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<bool> HasOverlappingResponsibilityAsync(
        string organizationId,
        string positionId,
        string responsibilityId,
        DateOnly effectiveFrom,
        DateOnly? effectiveTo,
        CancellationToken cancellationToken)
    {
        UseOrg(organizationId);
        var rows = await _context.PositionResponsibilities
            .AsNoTracking()
            .Where(item => item.OrganizationId == organizationId
                && item.PositionId == positionId
                && item.ResponsibilityId == responsibilityId)
            .Select(item => new { item.EffectiveFrom, item.EffectiveTo })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var newEnd = effectiveTo ?? DateOnly.MaxValue;
        return rows.Any(item =>
            item.EffectiveFrom < newEnd
            && effectiveFrom < (item.EffectiveTo ?? DateOnly.MaxValue));
    }

    public async Task<PositionReportingRelationshipRecord> CreateReportingRelationshipAsync(
        PositionReportingRelationshipRecord record,
        CancellationToken cancellationToken)
    {
        UseOrg(record.OrganizationId);
        var entity = new PositionReportingRelationshipEntity
        {
            PositionReportingId = record.PositionReportingId,
            OrganizationId = record.OrganizationId,
            PositionId = record.PositionId,
            ReportsToPositionId = record.ReportsToPositionId,
            RelationshipType = record.RelationshipType,
            EffectiveFrom = record.EffectiveFrom,
            EffectiveTo = record.EffectiveTo,
            CreatedAt = record.CreatedAt,
            RowVersion = record.RowVersion,
        };
        _context.PositionReporting.Add(entity);
        await SaveAsync(
                cancellationToken,
                "The position reporting relationship already exists.",
                WorkforceErrorCodes.PositionReportingCurrentExists)
            .ConfigureAwait(false);
        return ToRecord(entity);
    }

    public async Task<PositionReportingRelationshipRecord?> GetReportingRelationshipAsync(
        string organizationId,
        string positionReportingId,
        CancellationToken cancellationToken)
    {
        UseOrg(organizationId);
        var entity = await _context.PositionReporting
            .AsNoTracking()
            .SingleOrDefaultAsync(
                item => item.OrganizationId == organizationId
                    && item.PositionReportingId == positionReportingId,
                cancellationToken)
            .ConfigureAwait(false);
        return entity is null ? null : ToRecord(entity);
    }

    public async Task<PositionReportingRelationshipRecord?> EndReportingRelationshipAsync(
        string organizationId,
        string positionReportingId,
        DateOnly effectiveTo,
        int expectedRowVersion,
        DateTimeOffset updatedAt,
        CancellationToken cancellationToken)
    {
        UseOrg(organizationId);
        var entity = await _context.PositionReporting
            .SingleOrDefaultAsync(
                item => item.OrganizationId == organizationId
                    && item.PositionReportingId == positionReportingId,
                cancellationToken)
            .ConfigureAwait(false);
        if (entity is null)
        {
            return null;
        }

        RequireVersion(entity.RowVersion, expectedRowVersion, "position reporting relationship");
        entity.EffectiveTo = effectiveTo;
        entity.RowVersion = checked(expectedRowVersion + 1);
        await SaveAsync(cancellationToken).ConfigureAwait(false);
        return ToRecord(entity);
    }

    public async Task<IReadOnlyList<PositionReportingRelationshipRecord>>
        ListReportingRelationshipsAsync(
            string organizationId,
            string positionId,
            CancellationToken cancellationToken)
    {
        UseOrg(organizationId);
        return await _context.PositionReporting
            .AsNoTracking()
            .Where(item => item.OrganizationId == organizationId
                && item.PositionId == positionId)
            .OrderBy(item => item.EffectiveFrom)
            .ThenBy(item => item.PositionReportingId)
            .Select(item => ToRecord(item))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<PositionReportingRelationshipRecord>>
        ListReportingRelationshipsAtDateAsync(
            string organizationId,
            DateOnly date,
            CancellationToken cancellationToken)
    {
        UseOrg(organizationId);
        return await _context.PositionReporting
            .AsNoTracking()
            .Where(item => item.OrganizationId == organizationId
                && item.EffectiveFrom <= date
                && (item.EffectiveTo == null || item.EffectiveTo > date))
            .OrderBy(item => item.PositionId)
            .ThenByDescending(item => item.EffectiveFrom)
            .Select(item => ToRecord(item))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<bool> HasOpenAdministrativeReportingAsync(
        string organizationId,
        string positionId,
        CancellationToken cancellationToken)
    {
        UseOrg(organizationId);
        return await _context.PositionReporting
            .AsNoTracking()
            .AnyAsync(
                item => item.OrganizationId == organizationId
                    && item.PositionId == positionId
                    && item.RelationshipType == PositionReportingRelationshipTypes.Administrative
                    && item.EffectiveTo == null,
                cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<PositionReportingRelationshipRecord>>
        ListAdministrativeReportingRelationshipsAsync(
            string organizationId,
            CancellationToken cancellationToken)
    {
        UseOrg(organizationId);
        return await _context.PositionReporting
            .AsNoTracking()
            .Where(item => item.OrganizationId == organizationId
                && item.RelationshipType == PositionReportingRelationshipTypes.Administrative)
            .OrderBy(item => item.PositionId)
            .ThenBy(item => item.EffectiveFrom)
            .Select(item => ToRecord(item))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<PositionAssignmentRecord> CreateAssignmentAsync(
        PositionAssignmentRecord record,
        CancellationToken cancellationToken)
    {
        UseOrg(record.OrganizationId);
        var entity = ToEntity(record);
        _context.PositionAssignments.Add(entity);
        await SaveAsync(
                cancellationToken,
                "The position assignment already exists.",
                WorkforceErrorCodes.AlreadyExists)
            .ConfigureAwait(false);
        return ToRecord(entity);
    }

    public async Task<PositionAssignmentRecord?> GetAssignmentAsync(
        string organizationId,
        string assignmentId,
        CancellationToken cancellationToken)
    {
        UseOrg(organizationId);
        var entity = await _context.PositionAssignments
            .AsNoTracking()
            .SingleOrDefaultAsync(
                item => item.OrganizationId == organizationId
                    && item.AssignmentId == assignmentId,
                cancellationToken)
            .ConfigureAwait(false);
        return entity is null ? null : ToRecord(entity);
    }

    public async Task<PositionAssignmentRecord?> EndAssignmentAsync(
        string organizationId,
        string assignmentId,
        DateOnly endDate,
        int expectedRowVersion,
        DateTimeOffset updatedAt,
        CancellationToken cancellationToken)
    {
        UseOrg(organizationId);
        var entity = await _context.PositionAssignments
            .SingleOrDefaultAsync(
                item => item.OrganizationId == organizationId
                    && item.AssignmentId == assignmentId,
                cancellationToken)
            .ConfigureAwait(false);
        if (entity is null)
        {
            return null;
        }

        RequireVersion(entity.RowVersion, expectedRowVersion, "position assignment");
        entity.EndDate = endDate;
        entity.Status = PositionAssignmentStatuses.Ended;
        entity.UpdatedAt = updatedAt;
        entity.RowVersion = checked(expectedRowVersion + 1);
        await SaveAsync(cancellationToken).ConfigureAwait(false);
        return ToRecord(entity);
    }

    public async Task<PositionAssignmentRecord?> UpdateAssignmentStatusAsync(
        string organizationId,
        string assignmentId,
        string status,
        int expectedRowVersion,
        DateTimeOffset updatedAt,
        CancellationToken cancellationToken)
    {
        UseOrg(organizationId);
        var entity = await _context.PositionAssignments
            .SingleOrDefaultAsync(
                item => item.OrganizationId == organizationId
                    && item.AssignmentId == assignmentId,
                cancellationToken)
            .ConfigureAwait(false);
        if (entity is null)
        {
            return null;
        }

        RequireVersion(entity.RowVersion, expectedRowVersion, "position assignment");
        entity.Status = status;
        entity.UpdatedAt = updatedAt;
        entity.RowVersion = checked(expectedRowVersion + 1);
        await SaveAsync(cancellationToken).ConfigureAwait(false);
        return ToRecord(entity);
    }

    public async Task<IReadOnlyList<PositionAssignmentRecord>> ListAssignmentsAsync(
        string organizationId,
        string? positionId,
        bool includeEnded,
        CancellationToken cancellationToken)
    {
        UseOrg(organizationId);
        var query = _context.PositionAssignments
            .AsNoTracking()
            .Where(item => item.OrganizationId == organizationId);
        if (positionId is not null)
        {
            query = query.Where(item => item.PositionId == positionId);
        }

        if (!includeEnded)
        {
            query = query.Where(item =>
                item.Status != PositionAssignmentStatuses.Ended
                && item.Status != PositionAssignmentStatuses.Cancelled);
        }

        return await query
            .OrderByDescending(item => item.StartDate)
            .ThenBy(item => item.AssignmentId)
            .Select(item => ToRecord(item))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<int> CountOverlappingPrimaryAssignmentsAsync(
        string organizationId,
        string positionId,
        DateOnly startDate,
        DateOnly? endDate,
        string? excludeAssignmentId,
        CancellationToken cancellationToken)
    {
        UseOrg(organizationId);
        var rows = await _context.PositionAssignments
            .AsNoTracking()
            .Where(item => item.OrganizationId == organizationId
                && item.PositionId == positionId
                && item.AssignmentType == PositionAssignmentTypes.Primary
                && (item.Status == PositionAssignmentStatuses.Planned
                    || item.Status == PositionAssignmentStatuses.Active
                    || item.Status == PositionAssignmentStatuses.Ended)
                && (excludeAssignmentId == null || item.AssignmentId != excludeAssignmentId))
            .Select(item => new { item.StartDate, item.EndDate })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var newEnd = endDate ?? DateOnly.MaxValue;
        return rows.Count(item =>
            item.StartDate < newEnd
            && startDate < (item.EndDate ?? DateOnly.MaxValue));
    }

    public async Task<PositionVacancyRecord?> GetVacancyAsync(
        string organizationId,
        string positionId,
        DateOnly date,
        CancellationToken cancellationToken)
    {
        UseOrg(organizationId);
        var position = await _context.Positions
            .AsNoTracking()
            .SingleOrDefaultAsync(
                item => item.OrganizationId == organizationId
                    && item.PositionId == positionId,
                cancellationToken)
            .ConfigureAwait(false);
        if (position is null)
        {
            return null;
        }

        var covering = await CountCoveringAsync(
                organizationId,
                position.PositionId,
                date,
                cancellationToken)
            .ConfigureAwait(false);
        return new PositionVacancyRecord(
            position.PositionId,
            position.OrganizationId,
            position.UnitId,
            date,
            position.Headcount,
            covering,
            covering == 0);
    }

    public async Task<IReadOnlyList<PositionVacancyRecord>> ListVacanciesAsync(
        string organizationId,
        DateOnly date,
        CancellationToken cancellationToken)
    {
        UseOrg(organizationId);
        var positions = await _context.Positions
            .AsNoTracking()
            .Where(item => item.OrganizationId == organizationId
                && item.EffectiveFrom <= date
                && (item.EffectiveTo == null || item.EffectiveTo > date))
            .OrderBy(item => item.Code)
            .ThenBy(item => item.PositionId)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var coveringQuery = _context.PositionAssignments
            .AsNoTracking()
            .Where(item => item.OrganizationId == organizationId
                && (item.AssignmentType == PositionAssignmentTypes.Primary
                    || item.AssignmentType == PositionAssignmentTypes.Acting
                    || item.AssignmentType == PositionAssignmentTypes.Temporary));
        var covering = await CoveringOn(coveringQuery, date)
            .Select(item => item.PositionId)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var counts = covering
            .GroupBy(id => id, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);
        return positions.Select(position =>
        {
            var count = counts.GetValueOrDefault(position.PositionId);
            return new PositionVacancyRecord(
                position.PositionId,
                position.OrganizationId,
                position.UnitId,
                date,
                position.Headcount,
                count,
                count == 0);
        }).ToArray();
    }

    public async Task<MemberReportingLineRecord> CreateReportingLineAsync(
        MemberReportingLineRecord record,
        CancellationToken cancellationToken)
    {
        UseOrg(record.OrganizationId);
        var entity = ToEntity(record);
        _context.MemberReportingLines.Add(entity);
        await SaveAsync(
                cancellationToken,
                "An active administrative reporting line already exists for this holder.",
                WorkforceErrorCodes.ReportingActiveExists)
            .ConfigureAwait(false);
        return ToRecord(entity);
    }

    public async Task<MemberReportingLineRecord?> GetReportingLineAsync(
        string organizationId,
        string reportingLineId,
        CancellationToken cancellationToken)
    {
        UseOrg(organizationId);
        var entity = await _context.MemberReportingLines
            .AsNoTracking()
            .SingleOrDefaultAsync(
                item => item.OrganizationId == organizationId
                    && item.ReportingLineId == reportingLineId,
                cancellationToken)
            .ConfigureAwait(false);
        return entity is null ? null : ToRecord(entity);
    }

    public async Task<MemberReportingLineRecord?> EndReportingLineAsync(
        string organizationId,
        string reportingLineId,
        DateOnly effectiveTo,
        int expectedRowVersion,
        DateTimeOffset updatedAt,
        CancellationToken cancellationToken)
    {
        UseOrg(organizationId);
        var entity = await _context.MemberReportingLines
            .SingleOrDefaultAsync(
                item => item.OrganizationId == organizationId
                    && item.ReportingLineId == reportingLineId,
                cancellationToken)
            .ConfigureAwait(false);
        if (entity is null)
        {
            return null;
        }

        RequireVersion(entity.RowVersion, expectedRowVersion, "reporting line");
        entity.EffectiveTo = effectiveTo;
        entity.UpdatedAt = updatedAt;
        entity.RowVersion = checked(expectedRowVersion + 1);
        await SaveAsync(cancellationToken).ConfigureAwait(false);
        return ToRecord(entity);
    }

    public async Task<IReadOnlyList<MemberReportingLineRecord>> ListReportingLinesAsync(
        string organizationId,
        string? reportsKind,
        string? holderId,
        bool includeEnded,
        CancellationToken cancellationToken)
    {
        UseOrg(organizationId);
        var query = _context.MemberReportingLines
            .AsNoTracking()
            .Where(item => item.OrganizationId == organizationId);
        if (reportsKind is not null)
        {
            query = query.Where(item => item.ReportsKind == reportsKind);
        }

        if (holderId is not null)
        {
            query = query.Where(item =>
                item.ReportsHumanMemberId == holderId
                || item.ReportsAgentId == holderId);
        }

        if (!includeEnded)
        {
            query = query.Where(item => item.EffectiveTo == null);
        }

        return await query
            .OrderByDescending(item => item.EffectiveFrom)
            .ThenBy(item => item.ReportingLineId)
            .Select(item => ToRecord(item))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<bool> HasOverlappingAdministrativeLineAsync(
        string organizationId,
        string reportsKind,
        string? reportsHumanMemberId,
        string? reportsAgentId,
        DateOnly effectiveFrom,
        DateOnly? effectiveTo,
        CancellationToken cancellationToken)
    {
        UseOrg(organizationId);
        var query = _context.MemberReportingLines
            .AsNoTracking()
            .Where(item => item.OrganizationId == organizationId
                && item.ReportsKind == reportsKind
                && item.RelationshipType == ReportingLineRelationshipTypes.Administrative);
        if (reportsKind == ReportingHolderKinds.Human)
        {
            query = query.Where(item => item.ReportsHumanMemberId == reportsHumanMemberId);
        }
        else
        {
            query = query.Where(item => item.ReportsAgentId == reportsAgentId);
        }

        var rows = await query
            .Select(item => new { item.EffectiveFrom, item.EffectiveTo })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var newEnd = effectiveTo ?? DateOnly.MaxValue;
        return rows.Any(item =>
            item.EffectiveFrom < newEnd
            && effectiveFrom < (item.EffectiveTo ?? DateOnly.MaxValue));
    }

    public async Task<MemberReportingLineRecord?> FindExplicitAdministrativeLineAsync(
        string organizationId,
        string reportsKind,
        string? reportsHumanMemberId,
        string? reportsAgentId,
        DateOnly date,
        CancellationToken cancellationToken)
    {
        UseOrg(organizationId);
        var query = _context.MemberReportingLines
            .AsNoTracking()
            .Where(item => item.OrganizationId == organizationId
                && item.ReportsKind == reportsKind
                && item.RelationshipType == ReportingLineRelationshipTypes.Administrative
                && item.EffectiveFrom <= date
                && (item.EffectiveTo == null || item.EffectiveTo > date));
        if (reportsKind == ReportingHolderKinds.Human)
        {
            query = query.Where(item => item.ReportsHumanMemberId == reportsHumanMemberId);
        }
        else
        {
            query = query.Where(item => item.ReportsAgentId == reportsAgentId);
        }

        var entity = await query
            .OrderByDescending(item => item.EffectiveFrom)
            .ThenByDescending(item => item.CreatedAt)
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        return entity is null ? null : ToRecord(entity);
    }

    public async Task<PositionAssignmentRecord?> FindPrimaryPositionAssignmentAsync(
        string organizationId,
        string holderKind,
        string? humanMemberId,
        string? agentId,
        DateOnly date,
        CancellationToken cancellationToken)
    {
        UseOrg(organizationId);
        var query = _context.PositionAssignments
            .AsNoTracking()
            .Where(item => item.OrganizationId == organizationId
                && item.HolderKind == holderKind
                && item.AssignmentType == PositionAssignmentTypes.Primary);
        query = CoveringOn(query, date);
        if (holderKind == ReportingHolderKinds.Human)
        {
            query = query.Where(item => item.HumanMemberId == humanMemberId);
        }
        else
        {
            query = query.Where(item => item.AgentId == agentId);
        }

        var entity = await query
            .OrderByDescending(item => item.StartDate)
            .ThenByDescending(item => item.CreatedAt)
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        return entity is null ? null : ToRecord(entity);
    }

    public async Task<PositionReportingRelationshipRecord?> FindAdministrativeReportingAsync(
        string organizationId,
        string positionId,
        DateOnly date,
        CancellationToken cancellationToken)
    {
        UseOrg(organizationId);
        var entity = await _context.PositionReporting
            .AsNoTracking()
            .Where(item => item.OrganizationId == organizationId
                && item.PositionId == positionId
                && item.RelationshipType == PositionReportingRelationshipTypes.Administrative
                && item.EffectiveFrom <= date
                && (item.EffectiveTo == null || item.EffectiveTo > date))
            .OrderByDescending(item => item.EffectiveFrom)
            .ThenByDescending(item => item.CreatedAt)
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        return entity is null ? null : ToRecord(entity);
    }

    private async Task<int> CountCoveringAsync(
        string organizationId,
        string positionId,
        DateOnly date,
        CancellationToken cancellationToken)
    {
        UseOrg(organizationId);
        var query = _context.PositionAssignments
            .AsNoTracking()
            .Where(item => item.OrganizationId == organizationId
                && item.PositionId == positionId
                && (item.AssignmentType == PositionAssignmentTypes.Primary
                    || item.AssignmentType == PositionAssignmentTypes.Acting
                    || item.AssignmentType == PositionAssignmentTypes.Temporary));
        return await CoveringOn(query, date)
            .CountAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    private static IQueryable<PositionAssignmentEntity> CoveringOn(
        IQueryable<PositionAssignmentEntity> query,
        DateOnly date) =>
        query.Where(item =>
            (item.Status == PositionAssignmentStatuses.Active
                || item.Status == PositionAssignmentStatuses.Ended)
            && item.StartDate <= date
            && (item.EndDate == null || item.EndDate > date));

    private void UseOrg(string organizationId) =>
        _context.UseScope(DataScope.ForOrganization(organizationId));

    private static void RequireVersion(int actual, int expected, string entity)
    {
        if (actual != expected)
        {
            throw new WorkforceConflictException(
                $"The {entity} changed since it was read.",
                WorkforceErrorCodes.RowVersionConflict);
        }
    }

    private async Task SaveAsync(
        CancellationToken cancellationToken,
        string? conflictMessage = null,
        string conflictCode = WorkforceErrorCodes.Conflict)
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
            throw new WorkforceConflictException(
                "The record changed since it was read.",
                WorkforceErrorCodes.RowVersionConflict);
        }
        catch (DbUpdateException exception) when (IsConstraintViolation(exception))
        {
            _context.ChangeTracker.Clear();
            throw new WorkforceConflictException(
                conflictMessage ?? "The workforce record conflicts with existing data.",
                conflictCode);
        }
    }

    private static bool IsConstraintViolation(DbUpdateException exception) =>
        exception.InnerException is SqliteException { SqliteErrorCode: 19 };

    private static PositionEntity ToEntity(PositionRecord record) =>
        new()
        {
            PositionId = record.PositionId,
            OrganizationId = record.OrganizationId,
            UnitId = record.UnitId,
            JobDefinitionId = record.JobDefinitionId,
            JobVersionId = record.JobVersionId,
            Code = record.Code,
            TitleOverride = record.TitleOverride,
            LevelOverride = record.LevelOverride,
            Headcount = record.Headcount,
            EngagementTypesAllowed = record.EngagementTypesAllowed,
            Status = record.Status,
            EffectiveFrom = record.EffectiveFrom,
            EffectiveTo = record.EffectiveTo,
            ClosedAt = record.ClosedAt,
            SupersedesPositionId = record.SupersedesPositionId,
            SourceTemplateVersionId = record.SourceTemplateVersionId,
            SourceTemplateElementKey = record.SourceTemplateElementKey,
            CreatedAt = record.CreatedAt,
            UpdatedAt = record.UpdatedAt,
            RowVersion = record.RowVersion,
        };

    private static PositionRecord ToRecord(PositionEntity entity) =>
        new(
            entity.PositionId,
            entity.OrganizationId,
            entity.UnitId,
            entity.JobDefinitionId,
            entity.JobVersionId,
            entity.Code,
            entity.TitleOverride,
            entity.LevelOverride,
            entity.Headcount,
            entity.EngagementTypesAllowed,
            entity.Status,
            entity.EffectiveFrom,
            entity.EffectiveTo,
            entity.ClosedAt,
            entity.SupersedesPositionId,
            entity.SourceTemplateVersionId,
            entity.SourceTemplateElementKey,
            entity.CreatedAt,
            entity.UpdatedAt,
            entity.RowVersion);

    private static PositionResponsibilityRecord ToRecord(PositionResponsibilityEntity entity) =>
        new(
            entity.PositionResponsibilityId,
            entity.OrganizationId,
            entity.PositionId,
            entity.ResponsibilityId,
            entity.Weight,
            entity.EffectiveFrom,
            entity.EffectiveTo,
            entity.CreatedAt);

    private static PositionReportingRelationshipRecord ToRecord(
        PositionReportingRelationshipEntity entity) =>
        new(
            entity.PositionReportingId,
            entity.OrganizationId,
            entity.PositionId,
            entity.ReportsToPositionId,
            entity.RelationshipType,
            entity.EffectiveFrom,
            entity.EffectiveTo,
            entity.CreatedAt,
            entity.RowVersion);

    private static PositionAssignmentEntity ToEntity(PositionAssignmentRecord record) =>
        new()
        {
            AssignmentId = record.AssignmentId,
            OrganizationId = record.OrganizationId,
            PositionId = record.PositionId,
            HolderKind = record.HolderKind,
            HumanMemberId = record.HumanMemberId,
            AgentId = record.AgentId,
            AssignmentType = record.AssignmentType,
            StartDate = record.StartDate,
            EndDate = record.EndDate,
            Status = record.Status,
            Source = record.Source,
            AssignedByPrincipalId = record.AssignedByPrincipalId,
            Notes = record.Notes,
            CreatedAt = record.CreatedAt,
            UpdatedAt = record.UpdatedAt,
            RowVersion = record.RowVersion,
        };

    private static PositionAssignmentRecord ToRecord(PositionAssignmentEntity entity) =>
        new(
            entity.AssignmentId,
            entity.OrganizationId,
            entity.PositionId,
            entity.HolderKind,
            entity.HumanMemberId,
            entity.AgentId,
            entity.AssignmentType,
            entity.StartDate,
            entity.EndDate,
            entity.Status,
            entity.Source,
            entity.AssignedByPrincipalId,
            entity.Notes,
            entity.CreatedAt,
            entity.UpdatedAt,
            entity.RowVersion);

    private static MemberReportingLineEntity ToEntity(MemberReportingLineRecord record) =>
        new()
        {
            ReportingLineId = record.ReportingLineId,
            OrganizationId = record.OrganizationId,
            ReportsKind = record.ReportsKind,
            ReportsHumanMemberId = record.ReportsHumanMemberId,
            ReportsAgentId = record.ReportsAgentId,
            ManagerKind = record.ManagerKind,
            ManagerHumanMemberId = record.ManagerHumanMemberId,
            ManagerAgentId = record.ManagerAgentId,
            ManagerPositionId = record.ManagerPositionId,
            RelationshipType = record.RelationshipType,
            EffectiveFrom = record.EffectiveFrom,
            EffectiveTo = record.EffectiveTo,
            Notes = record.Notes,
            CreatedAt = record.CreatedAt,
            UpdatedAt = record.UpdatedAt,
            RowVersion = record.RowVersion,
        };

    private static MemberReportingLineRecord ToRecord(MemberReportingLineEntity entity) =>
        new(
            entity.ReportingLineId,
            entity.OrganizationId,
            entity.ReportsKind,
            entity.ReportsHumanMemberId,
            entity.ReportsAgentId,
            entity.ManagerKind,
            entity.ManagerHumanMemberId,
            entity.ManagerAgentId,
            entity.ManagerPositionId,
            entity.RelationshipType,
            entity.EffectiveFrom,
            entity.EffectiveTo,
            entity.Notes,
            entity.CreatedAt,
            entity.UpdatedAt,
            entity.RowVersion);
}
