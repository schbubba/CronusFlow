using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using CronusFlow.Data;

namespace CronusFlow.Organization.Data;

internal sealed partial class OrganizationGovernanceRepository
{
    public async Task<OrganizationalRoleAssignmentRecord> CreateRoleAssignmentAsync(
        OrganizationalRoleAssignmentRecord record,
        CancellationToken cancellationToken)
    {
        RequireOrganizationScope(record.OrganizationId);
        var entity = new OrganizationalRoleAssignmentEntity
        {
            AssignmentId = record.AssignmentId,
            OrganizationId = record.OrganizationId,
            OrgRoleId = record.OrgRoleId,
            HolderKind = record.HolderKind,
            HumanMemberId = record.HumanMemberId,
            AgentId = record.AgentId,
            ScopeKind = record.ScopeKind,
            ScopeUnitId = record.ScopeUnitId,
            EffectiveFrom = record.EffectiveFrom,
            EffectiveTo = record.EffectiveTo,
            Status = record.Status,
            AssignedByPrincipalId = record.AssignedByPrincipalId,
            Notes = record.Notes,
            CreatedAt = record.CreatedAt,
            UpdatedAt = record.UpdatedAt,
            RowVersion = record.RowVersion,
        };
        _context.RoleAssignments.Add(entity);
        await SaveAsync(
                cancellationToken,
                "An identical active role assignment already exists.",
                GovernanceErrorCodes.RoleAssignmentDuplicate)
            .ConfigureAwait(false);
        return ToRecord(entity);
    }

    public async Task<OrganizationalRoleAssignmentRecord?> GetRoleAssignmentAsync(
        string organizationId,
        string assignmentId,
        CancellationToken cancellationToken)
    {
        RequireOrganizationScope(organizationId);
        var entity = await _context.RoleAssignments
            .AsNoTracking()
            .SingleOrDefaultAsync(
                item => item.OrganizationId == organizationId
                    && item.AssignmentId == assignmentId,
                cancellationToken)
            .ConfigureAwait(false);
        return entity is null ? null : ToRecord(entity);
    }

    public async Task<OrganizationalRoleAssignmentRecord?> EndRoleAssignmentAsync(
        string organizationId,
        string assignmentId,
        DateOnly effectiveTo,
        int expectedRowVersion,
        DateTimeOffset updatedAt,
        CancellationToken cancellationToken)
    {
        RequireOrganizationScope(organizationId);
        var entity = await _context.RoleAssignments
            .SingleOrDefaultAsync(
                item => item.OrganizationId == organizationId
                    && item.AssignmentId == assignmentId,
                cancellationToken)
            .ConfigureAwait(false);
        if (entity is null)
        {
            return null;
        }

        RequireVersion(entity.RowVersion, expectedRowVersion, "role assignment");
        entity.EffectiveTo = effectiveTo;
        entity.Status = RoleAssignmentStatuses.Ended;
        entity.UpdatedAt = updatedAt;
        entity.RowVersion = checked(expectedRowVersion + 1);
        await SaveAsync(cancellationToken).ConfigureAwait(false);
        return ToRecord(entity);
    }

    public async Task<IReadOnlyList<OrganizationalRoleAssignmentRecord>> ListRoleAssignmentsAsync(
        string organizationId,
        string? orgRoleId,
        string? holderKind,
        string? holderId,
        bool includeEnded,
        CancellationToken cancellationToken)
    {
        RequireOrganizationScope(organizationId);
        var query = _context.RoleAssignments
            .AsNoTracking()
            .Where(item => item.OrganizationId == organizationId);
        if (!includeEnded)
        {
            query = query.Where(item => item.Status == RoleAssignmentStatuses.Active);
        }

        if (orgRoleId is not null)
        {
            query = query.Where(item => item.OrgRoleId == orgRoleId);
        }

        if (holderKind is not null && holderId is not null)
        {
            query = holderKind == GovernanceHolderKinds.Human
                ? query.Where(item => item.HolderKind == GovernanceHolderKinds.Human
                    && item.HumanMemberId == holderId)
                : query.Where(item => item.HolderKind == GovernanceHolderKinds.Agent
                    && item.AgentId == holderId);
        }

        return await query
            .OrderBy(item => item.CreatedAt)
            .ThenBy(item => item.AssignmentId)
            .Select(item => ToRecord(item))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<OrganizationalRoleAssignmentRecord>>
        ListEffectiveRoleAssignmentsAsync(
            string organizationId,
            string holderKind,
            string holderId,
            DateOnly date,
            CancellationToken cancellationToken)
    {
        RequireOrganizationScope(organizationId);
        var query = _context.RoleAssignments
            .AsNoTracking()
            .Where(item => item.OrganizationId == organizationId
                && item.HolderKind == holderKind
                && item.Status != RoleAssignmentStatuses.Superseded
                && item.EffectiveFrom <= date
                && (item.EffectiveTo == null || item.EffectiveTo > date));
        query = holderKind == GovernanceHolderKinds.Human
            ? query.Where(item => item.HumanMemberId == holderId)
            : query.Where(item => item.AgentId == holderId);
        return await query
            .OrderBy(item => item.AssignmentId)
            .Select(item => ToRecord(item))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<bool> HasActiveRoleAssignmentAsync(
        string organizationId,
        string orgRoleId,
        string holderKind,
        string? humanMemberId,
        string? agentId,
        string scopeKind,
        string? scopeUnitId,
        CancellationToken cancellationToken)
    {
        RequireOrganizationScope(organizationId);
        var query = _context.RoleAssignments
            .AsNoTracking()
            .Where(item => item.OrganizationId == organizationId
                && item.OrgRoleId == orgRoleId
                && item.HolderKind == holderKind
                && item.Status == RoleAssignmentStatuses.Active
                && item.ScopeKind == scopeKind
                && item.ScopeUnitId == scopeUnitId);
        query = holderKind == GovernanceHolderKinds.Human
            ? query.Where(item => item.HumanMemberId == humanMemberId)
            : query.Where(item => item.AgentId == agentId);
        return await query.AnyAsync(cancellationToken).ConfigureAwait(false);
    }
}
