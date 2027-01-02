using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using CronusFlow.Data;

namespace CronusFlow.Workforce.Data;

internal sealed partial class WorkforcePositionRepository :
    IWorkforcePositionRepository,
    IWorkforceAssignmentRepository,
    IWorkforceReportingRepository
{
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
