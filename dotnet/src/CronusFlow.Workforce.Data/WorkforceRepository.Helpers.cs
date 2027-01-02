using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using CronusFlow.Data;

namespace CronusFlow.Workforce.Data;

internal sealed partial class WorkforceRepository
{
    // ---- Helpers ---------------------------------------------------------

    private async Task<JobVersionDetail> LoadDetailAsync(
        JobDefinitionVersionEntity version,
        CancellationToken cancellationToken)
    {
        var duties = await _context.JobDuties
            .AsNoTracking()
            .Where(item => item.OrganizationId == version.OrganizationId
                && item.JobVersionId == version.JobVersionId)
            .OrderBy(item => item.SortOrder)
            .Select(item => ToRecord(item))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        return new JobVersionDetail(ToRecord(version), duties);
    }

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

    private static HumanMemberRecord ToRecord(HumanMemberEntity e) =>
        new(
            e.MemberId, e.OrganizationId, e.UserId, e.GivenName, e.FamilyName,
            e.DisplayName, e.Status, e.PrimaryEngagementType,
            e.EmploymentStartDate, e.EmploymentEndDate, e.CreatedAt, e.UpdatedAt,
            e.RowVersion);

    private static MemberEngagementRecord ToRecord(MemberEngagementEntity e) =>
        new(
            e.EngagementId, e.OrganizationId, e.MemberId, e.EngagementType, e.Status,
            e.StartDate, e.EndDate, e.JobTitleText, e.ReasonForEnding,
            e.CreatedAt, e.UpdatedAt, e.RowVersion);

    private static MemberContactPointRecord ToRecord(MemberContactPointEntity e) =>
        new(
            e.ContactPointId, e.OrganizationId, e.MemberId, e.Kind, e.Value,
            e.IsPrimary, e.CreatedAt, e.UpdatedAt);

    private static AgentDefinitionRecord ToRecord(AgentDefinitionEntity e) =>
        new(
            e.DefinitionId, e.OrganizationId, e.Key, e.Name, e.Purpose,
            e.DefinitionVersion, e.Status, e.CreatedAt, e.UpdatedAt, e.RowVersion);

    private static WorkforceAgentRecord ToRecord(WorkforceAgentEntity e) =>
        new(
            e.AgentId, e.OrganizationId, e.DefinitionId, e.DisplayName, e.Lifecycle,
            e.ConfigurationRevision, e.OperationalStatus, e.SuspendedReason,
            e.EffectiveFrom, e.RetiredAt, e.SupersededByAgentId, e.CreatedAt,
            e.UpdatedAt, e.RowVersion);

    private static AgentCapabilityRecord ToRecord(AgentCapabilityEntity e) =>
        new(e.CapabilityId, e.OrganizationId, e.AgentId, e.CapabilityCode, e.CreatedAt);

    private static AgentServiceBindingRecord ToRecord(AgentServiceBindingEntity e) =>
        new(
            e.BindingId, e.OrganizationId, e.AgentId, e.ServiceIdentityId,
            e.BindingRole, e.BoundAt, e.UnboundAt, e.BoundBy);

    private static AgentLifecycleEventRecord ToRecord(AgentLifecycleEventEntity e) =>
        new(
            e.EventId, e.OrganizationId, e.AgentId, e.EventType, e.Reason,
            e.ActorPrincipalId, e.OccurredAt);

    private static AgentLifecycleEventEntity ToEntity(AgentLifecycleEventRecord record) =>
        new()
        {
            EventId = record.EventId,
            OrganizationId = record.OrganizationId,
            AgentId = record.AgentId,
            EventType = record.EventType,
            Reason = record.Reason,
            ActorPrincipalId = record.ActorPrincipalId,
            OccurredAt = record.OccurredAt,
        };

    private static AgentAssignmentRecord ToRecord(AgentAssignmentEntity e) =>
        new(
            e.AgentAssignmentId, e.OrganizationId, e.AgentId, e.TargetKind,
            e.TargetId, e.EffectiveFrom, e.EffectiveTo, e.Status, e.AssignedBy,
            e.CreatedAt, e.UpdatedAt, e.RowVersion);

    private static JobDefinitionRecord ToRecord(JobDefinitionEntity e) =>
        new(
            e.JobDefinitionId, e.OrganizationId, e.Code, e.JobFamily, e.Status,
            e.CreatedAt, e.UpdatedAt, e.RowVersion,
            e.SourceTemplateVersionId, e.SourceTemplateElementKey);

    private static JobDefinitionVersionRecord ToRecord(JobDefinitionVersionEntity e) =>
        new(
            e.JobVersionId, e.OrganizationId, e.JobDefinitionId, e.VersionNo,
            e.Title, e.Level, e.Summary, e.Qualifications, e.EffectiveFrom,
            e.EffectiveTo, e.Status, e.CreatedAt, e.UpdatedAt, e.RowVersion,
            e.SourceTemplateVersionId, e.SourceTemplateElementKey);

    private static JobDefinitionDutyEntity ToEntity(JobDefinitionDutyRecord record) =>
        new()
        {
            DutyId = record.DutyId,
            OrganizationId = record.OrganizationId,
            JobVersionId = record.JobVersionId,
            Description = record.Description,
            SortOrder = record.SortOrder,
        };

    private static JobDefinitionDutyRecord ToRecord(JobDefinitionDutyEntity e) =>
        new(e.DutyId, e.OrganizationId, e.JobVersionId, e.Description, e.SortOrder);

    private static BridgeRunRecord ToRecord(BridgeRunEntity e) =>
        new(
            e.RunId, e.OrganizationId, e.Mode, e.Status, e.ActorPrincipalId,
            e.StartedAt, e.CompletedAt, e.SummaryJson);

    private static BridgeProvenanceRecord ToRecord(BridgeRecordEntity e) =>
        new(
            e.RecordId, e.RunId, e.OrganizationId, e.EntityType, e.EntityId,
            e.SourceKind, e.SourceId, e.CreatedAt);
}
