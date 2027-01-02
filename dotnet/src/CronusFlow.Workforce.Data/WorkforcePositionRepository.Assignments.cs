using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using CronusFlow.Data;

namespace CronusFlow.Workforce.Data;

internal sealed partial class WorkforcePositionRepository :
    IWorkforcePositionRepository,
    IWorkforceAssignmentRepository,
    IWorkforceReportingRepository
{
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

}
