using StoryForge.Data;
using StoryForge.Organization;
using StoryForge.Organization.Data;
using StoryForge.Workforce;
using StoryForge.Workforce.Data;

namespace StoryForge.App.Workforce;

/// <summary>Host adapter that exposes organization units to the Workforce module.</summary>
internal sealed class WorkforceUnitDirectory : IWorkforceUnitDirectory
{
    private readonly IOrganizationUnitService _units;
    private readonly OrganizationDbContext _organizationDb;

    public WorkforceUnitDirectory(
        IOrganizationUnitService units,
        OrganizationDbContext organizationDb)
    {
        _units = units ?? throw new ArgumentNullException(nameof(units));
        _organizationDb = organizationDb
            ?? throw new ArgumentNullException(nameof(organizationDb));
    }

    public async Task<WorkforceUnitLookup?> GetUnitAsync(
        string organizationId,
        string unitId,
        CancellationToken cancellationToken)
    {
        _organizationDb.UseScope(DataScope.ForOrganization(organizationId));
        var unit = await _units
            .GetAsync(organizationId, unitId, cancellationToken)
            .ConfigureAwait(false);
        return unit is null
            ? null
            : new WorkforceUnitLookup(unit.UnitId, unit.OrganizationId, unit.Status);
    }
}

/// <summary>Host adapter that exposes Workforce holders and positions to governance.</summary>
internal sealed class OrganizationWorkforceDirectory : IOrganizationWorkforceDirectory
{
    private readonly IWorkforceMemberRepository _members;
    private readonly IWorkforceAgentRepository _agents;
    private readonly IWorkforcePositionRepository _positions;
    private readonly WorkforceDbContext _workforceDb;

    public OrganizationWorkforceDirectory(
        IWorkforceMemberRepository members,
        IWorkforceAgentRepository agents,
        IWorkforcePositionRepository positions,
        WorkforceDbContext workforceDb)
    {
        _members = members ?? throw new ArgumentNullException(nameof(members));
        _agents = agents ?? throw new ArgumentNullException(nameof(agents));
        _positions = positions ?? throw new ArgumentNullException(nameof(positions));
        _workforceDb = workforceDb
            ?? throw new ArgumentNullException(nameof(workforceDb));
    }

    public async Task<bool> MemberExistsAsync(
        string organizationId,
        string memberId,
        CancellationToken cancellationToken)
    {
        _workforceDb.UseScope(DataScope.ForOrganization(organizationId));
        var member = await _members
            .GetMemberAsync(organizationId, memberId, cancellationToken)
            .ConfigureAwait(false);
        return member is not null && member.Status != WorkforceMemberStatuses.Ended;
    }

    public async Task<bool> AgentExistsAsync(
        string organizationId,
        string agentId,
        CancellationToken cancellationToken)
    {
        _workforceDb.UseScope(DataScope.ForOrganization(organizationId));
        var agent = await _agents
            .GetAgentAsync(organizationId, agentId, cancellationToken)
            .ConfigureAwait(false);
        return agent is not null && agent.Lifecycle != AgentLifecycles.Retired;
    }

    public async Task<bool> PositionExistsAsync(
        string organizationId,
        string positionId,
        CancellationToken cancellationToken)
    {
        _workforceDb.UseScope(DataScope.ForOrganization(organizationId));
        var position = await _positions
            .GetPositionAsync(organizationId, positionId, cancellationToken)
            .ConfigureAwait(false);
        return position is not null;
    }
}

/// <summary>
/// Host adapter that blocks archiving an organization unit while it still has
/// open positions in the Workforce module database.
/// </summary>
internal sealed class WorkforceOrganizationUnitArchivePreCheck
    : IOrganizationUnitArchivePreCheck
{
    private readonly IWorkforcePositionRepository _positions;
    private readonly WorkforceDbContext _workforceDb;

    public WorkforceOrganizationUnitArchivePreCheck(
        IWorkforcePositionRepository positions,
        WorkforceDbContext workforceDb)
    {
        _positions = positions ?? throw new ArgumentNullException(nameof(positions));
        _workforceDb = workforceDb ?? throw new ArgumentNullException(nameof(workforceDb));
    }

    public async Task<OrganizationUnitArchivePreCheckResult> CheckAsync(
        string organizationId,
        string unitId,
        CancellationToken cancellationToken)
    {
        _workforceDb.UseScope(DataScope.ForOrganization(organizationId));
        var openPositions = await _positions
            .CountOpenPositionsInUnitAsync(organizationId, unitId, cancellationToken)
            .ConfigureAwait(false);
        return openPositions == 0
            ? OrganizationUnitArchivePreCheckResult.Allow
            : OrganizationUnitArchivePreCheckResult.Blocked(
                "The unit has open positions and cannot be archived until they are closed or moved.",
                openPositions);
    }
}
