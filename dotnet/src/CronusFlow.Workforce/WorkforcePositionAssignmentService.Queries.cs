namespace CronusFlow.Workforce;

public sealed partial class WorkforcePositionAssignmentService
{
    public Task<PositionAssignmentRecord?> GetAssignmentAsync(
        string organizationId,
        string assignmentId,
        CancellationToken cancellationToken) =>
        _assignments.GetAssignmentAsync(
            WorkforceRules.RequireOrganizationId(organizationId),
            WorkforceRules.RequireId(assignmentId, "assignmentId"),
            cancellationToken);

    public Task<IReadOnlyList<PositionAssignmentRecord>> ListAssignmentsAsync(
        string organizationId,
        string? positionId,
        bool includeEnded,
        CancellationToken cancellationToken)
    {
        var org = WorkforceRules.RequireOrganizationId(organizationId);
        var normalized = string.IsNullOrWhiteSpace(positionId)
            ? null
            : WorkforceRules.RequireId(positionId.Trim(), "positionId");
        return _assignments.ListAssignmentsAsync(
            org,
            normalized,
            includeEnded,
            cancellationToken);
    }

    public async Task<PositionVacancyRecord?> GetVacancyAsync(
        string organizationId,
        string positionId,
        DateOnly date,
        CancellationToken cancellationToken)
    {
        var org = WorkforceRules.RequireOrganizationId(organizationId);
        var id = WorkforceRules.RequireId(positionId, "positionId");
        WorkforceRules.RequireDate(date, "date");
        var position = await _positions
            .GetPositionAsync(org, id, cancellationToken)
            .ConfigureAwait(false);
        return position is null
            ? null
            : await _assignments
                .GetVacancyAsync(org, id, date, cancellationToken)
                .ConfigureAwait(false);
    }

    public Task<IReadOnlyList<PositionVacancyRecord>> ListVacanciesAsync(
        string organizationId,
        DateOnly date,
        CancellationToken cancellationToken)
    {
        var org = WorkforceRules.RequireOrganizationId(organizationId);
        WorkforceRules.RequireDate(date, "date");
        return _assignments.ListVacanciesAsync(org, date, cancellationToken);
    }

    private async Task RequireHolderActiveAsync(
        string organizationId,
        string holderKind,
        string? humanMemberId,
        string? agentId,
        CancellationToken cancellationToken)
    {
        if (holderKind == ReportingHolderKinds.Human)
        {
            var member = await _members
                .GetMemberAsync(organizationId, humanMemberId!, cancellationToken)
                .ConfigureAwait(false);
            if (member is null || member.Status == WorkforceMemberStatuses.Ended)
            {
                throw new WorkforceValidationException(
                    "The human member must exist and be active in the same organization.",
                    WorkforceErrorCodes.AssignmentHolderInvalid);
            }
        }
        else
        {
            var agent = await _agents
                .GetAgentAsync(organizationId, agentId!, cancellationToken)
                .ConfigureAwait(false);
            if (agent is null || agent.Lifecycle == AgentLifecycles.Retired)
            {
                throw new WorkforceValidationException(
                    "The agent must exist and not be retired in the same organization.",
                    WorkforceErrorCodes.AssignmentHolderInvalid);
            }
        }
    }

    private static string? NormalizeHolderId(bool expected, string? value, string field)
    {
        if (!expected)
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                throw new WorkforceValidationException(
                    $"{field} must be empty for this holder kind.",
                    WorkforceErrorCodes.AssignmentHolderInvalid);
            }

            return null;
        }

        if (string.IsNullOrWhiteSpace(value))
        {
            throw new WorkforceValidationException(
                $"{field} is required for this holder kind.",
                WorkforceErrorCodes.AssignmentHolderInvalid);
        }

        return WorkforceRules.RequireId(value.Trim(), field);
    }
}
