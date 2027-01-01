namespace CronusFlow.Workforce;

public sealed class WorkforcePositionAssignmentService : IWorkforcePositionAssignmentService
{
    private readonly IWorkforceAssignmentRepository _assignments;
    private readonly IWorkforcePositionRepository _positions;
    private readonly IWorkforceMemberRepository _members;
    private readonly IWorkforceAgentRepository _agents;
    private readonly TimeProvider _clock;

    public WorkforcePositionAssignmentService(
        IWorkforceAssignmentRepository assignments,
        IWorkforcePositionRepository positions,
        IWorkforceMemberRepository members,
        IWorkforceAgentRepository agents,
        TimeProvider? clock = null)
    {
        _assignments = assignments ?? throw new ArgumentNullException(nameof(assignments));
        _positions = positions ?? throw new ArgumentNullException(nameof(positions));
        _members = members ?? throw new ArgumentNullException(nameof(members));
        _agents = agents ?? throw new ArgumentNullException(nameof(agents));
        _clock = clock ?? TimeProvider.System;
    }

    public async Task<WorkforceChangeResult<PositionAssignmentRecord>> CreateAssignmentAsync(
        PositionAssignmentCreate create,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(create);
        var organizationId = WorkforceRules.RequireOrganizationId(create.OrganizationId);
        var positionId = WorkforceRules.RequireId(create.PositionId, "positionId");
        var holderKind = WorkforceRules.RequireOneOf(
            create.HolderKind,
            "holderKind",
            ReportingHolderKinds.IsValid);
        var humanMemberId = NormalizeHolderId(
            holderKind == ReportingHolderKinds.Human,
            create.HumanMemberId,
            "humanMemberId");
        var agentId = NormalizeHolderId(
            holderKind == ReportingHolderKinds.Agent,
            create.AgentId,
            "agentId");
        var assignmentType = WorkforceRules.RequireOneOf(
            create.AssignmentType,
            "assignmentType",
            PositionAssignmentTypes.IsValid);
        var startDate = WorkforceRules.RequireDate(create.StartDate, "startDate");
        var endDate = create.EndDate is { } end
            ? WorkforceRules.RequireDate(end, "endDate")
            : (DateOnly?)null;
        WorkforceRules.RequireDateRange(
            startDate,
            endDate,
            WorkforceErrorCodes.AssignmentDate,
            inclusive: true);
        var source = string.IsNullOrWhiteSpace(create.Source)
            ? PositionAssignmentSources.Direct
            : WorkforceRules.RequireOneOf(
                create.Source,
                "source",
                PositionAssignmentSources.IsValid);
        var status = string.IsNullOrWhiteSpace(create.Status)
            ? PositionAssignmentStatuses.Active
            : WorkforceRules.RequireOneOf(
                create.Status,
                "status",
                PositionAssignmentStatuses.IsValid);
        if (status is not (PositionAssignmentStatuses.Planned or PositionAssignmentStatuses.Active))
        {
            throw new WorkforceValidationException(
                "A new assignment must be planned or active.");
        }

        var assignedBy = WorkforceRules.RequirePrincipalId(create.AssignedByPrincipalId);
        var notes = WorkforceRules.NormalizeText(
            create.Notes,
            "notes",
            WorkforceLimits.MaxReasonLength);
        var position = await _positions
            .GetPositionAsync(organizationId, positionId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new WorkforceNotFoundException($"Position '{positionId}' was not found.");
        if (position.Status == PositionStatuses.Closed)
        {
            throw new WorkforceConflictException(
                "A closed position cannot receive assignments.",
                WorkforceErrorCodes.PositionClosed);
        }

        await RequireHolderActiveAsync(
                organizationId,
                holderKind,
                humanMemberId,
                agentId,
                cancellationToken)
            .ConfigureAwait(false);

        if (assignmentType == PositionAssignmentTypes.Primary)
        {
            var overlapping = await _assignments
                .CountOverlappingPrimaryAssignmentsAsync(
                    organizationId,
                    positionId,
                    startDate,
                    endDate,
                    null,
                    cancellationToken)
                .ConfigureAwait(false);
            if (overlapping >= position.Headcount)
            {
                throw new WorkforceConflictException(
                    "The primary assignment would exceed the position headcount.",
                    WorkforceErrorCodes.AssignmentHeadcount);
            }
        }

        var now = _clock.GetUtcNow();
        var record = await _assignments
            .CreateAssignmentAsync(
                new PositionAssignmentRecord(
                    WorkforceRules.NewPositionAssignmentId(),
                    organizationId,
                    positionId,
                    holderKind,
                    humanMemberId,
                    agentId,
                    assignmentType,
                    startDate,
                    endDate,
                    status,
                    source,
                    assignedBy,
                    notes,
                    now,
                    now,
                    1),
                cancellationToken)
            .ConfigureAwait(false);
        return new WorkforceChangeResult<PositionAssignmentRecord>(
            record,
            new WorkforceDomainEvent(
                "workforce.position_assignment.created",
                organizationId,
                "position_assignment",
                record.AssignmentId,
                "create",
                now,
                assignedBy,
                Source: holderKind,
                EffectiveFrom: record.StartDate,
                EffectiveTo: record.EndDate,
                RelatedEntityId: record.PositionId));
    }

    public async Task<WorkforceChangeResult<PositionAssignmentRecord>> EndAssignmentAsync(
        PositionAssignmentEnd end,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(end);
        var organizationId = WorkforceRules.RequireOrganizationId(end.OrganizationId);
        var assignmentId = WorkforceRules.RequireId(end.AssignmentId, "assignmentId");
        var endDate = WorkforceRules.RequireDate(end.EndDate, "endDate");
        var expected = WorkforceRules.RequireRowVersion(end.ExpectedRowVersion);
        var actor = WorkforceRules.RequirePrincipalId(end.ActorPrincipalId);
        var existing = await _assignments
            .GetAssignmentAsync(organizationId, assignmentId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new WorkforceNotFoundException(
                $"Position assignment '{assignmentId}' was not found.");
        if (existing.Status == PositionAssignmentStatuses.Planned)
        {
            throw new WorkforceConflictException(
                "A planned assignment must be activated or cancelled.",
                WorkforceErrorCodes.AssignmentStatus);
        }

        if (existing.Status is PositionAssignmentStatuses.Ended
            or PositionAssignmentStatuses.Cancelled)
        {
            throw new WorkforceConflictException(
                "The position assignment is already ended or cancelled.",
                WorkforceErrorCodes.Conflict);
        }

        if (endDate < existing.StartDate)
        {
            throw new WorkforceValidationException(
                "endDate must not be earlier than startDate.",
                WorkforceErrorCodes.AssignmentDate);
        }

        var updated = await _assignments
            .EndAssignmentAsync(
                organizationId,
                assignmentId,
                endDate,
                expected,
                _clock.GetUtcNow(),
                cancellationToken)
            .ConfigureAwait(false)
            ?? throw new WorkforceNotFoundException(
                $"Position assignment '{assignmentId}' was not found.");
        return new WorkforceChangeResult<PositionAssignmentRecord>(
            updated,
            new WorkforceDomainEvent(
                "workforce.position_assignment.ended",
                organizationId,
                "position_assignment",
                updated.AssignmentId,
                "end",
                _clock.GetUtcNow(),
                actor,
                Source: updated.HolderKind,
                EffectiveFrom: updated.StartDate,
                EffectiveTo: updated.EndDate,
                RelatedEntityId: updated.PositionId));
    }

    public async Task<WorkforceChangeResult<PositionAssignmentRecord>> ActivateAssignmentAsync(
        PositionAssignmentStatusChange change,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(change);
        var organizationId = WorkforceRules.RequireOrganizationId(change.OrganizationId);
        var assignmentId = WorkforceRules.RequireId(change.AssignmentId, "assignmentId");
        var expected = WorkforceRules.RequireRowVersion(change.ExpectedRowVersion);
        var actor = WorkforceRules.RequirePrincipalId(change.ActorPrincipalId);
        var reason = WorkforceRules.NormalizeText(
            change.Reason,
            "reason",
            WorkforceLimits.MaxReasonLength);
        var existing = await _assignments
            .GetAssignmentAsync(organizationId, assignmentId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new WorkforceNotFoundException(
                $"Position assignment '{assignmentId}' was not found.");
        if (existing.Status != PositionAssignmentStatuses.Planned)
        {
            throw new WorkforceConflictException(
                "Only a planned assignment can be activated.",
                WorkforceErrorCodes.AssignmentStatus);
        }

        var position = await _positions
            .GetPositionAsync(organizationId, existing.PositionId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new WorkforceNotFoundException(
                $"Position '{existing.PositionId}' was not found.");
        if (position.Status == PositionStatuses.Closed)
        {
            throw new WorkforceConflictException(
                "A closed position cannot receive assignments.",
                WorkforceErrorCodes.PositionClosed);
        }

        await RequireHolderActiveAsync(
                organizationId,
                existing.HolderKind,
                existing.HumanMemberId,
                existing.AgentId,
                cancellationToken)
            .ConfigureAwait(false);

        if (existing.AssignmentType == PositionAssignmentTypes.Primary)
        {
            var overlapping = await _assignments
                .CountOverlappingPrimaryAssignmentsAsync(
                    organizationId,
                    existing.PositionId,
                    existing.StartDate,
                    existing.EndDate,
                    existing.AssignmentId,
                    cancellationToken)
                .ConfigureAwait(false);
            if (overlapping >= position.Headcount)
            {
                throw new WorkforceConflictException(
                    "The primary assignment would exceed the position headcount.",
                    WorkforceErrorCodes.AssignmentHeadcount);
            }
        }

        var now = _clock.GetUtcNow();
        var updated = await _assignments
            .UpdateAssignmentStatusAsync(
                organizationId,
                assignmentId,
                PositionAssignmentStatuses.Active,
                expected,
                now,
                cancellationToken)
            .ConfigureAwait(false)
            ?? throw new WorkforceNotFoundException(
                $"Position assignment '{assignmentId}' was not found.");
        return new WorkforceChangeResult<PositionAssignmentRecord>(
            updated,
            new WorkforceDomainEvent(
                "workforce.position_assignment.activated",
                organizationId,
                "position_assignment",
                updated.AssignmentId,
                "activate",
                now,
                actor,
                reason,
                updated.HolderKind,
                updated.StartDate,
                updated.EndDate,
                updated.PositionId));
    }

    public async Task<WorkforceChangeResult<PositionAssignmentRecord>> CancelAssignmentAsync(
        PositionAssignmentStatusChange change,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(change);
        var organizationId = WorkforceRules.RequireOrganizationId(change.OrganizationId);
        var assignmentId = WorkforceRules.RequireId(change.AssignmentId, "assignmentId");
        var expected = WorkforceRules.RequireRowVersion(change.ExpectedRowVersion);
        var actor = WorkforceRules.RequirePrincipalId(change.ActorPrincipalId);
        var reason = WorkforceRules.NormalizeText(
            change.Reason,
            "reason",
            WorkforceLimits.MaxReasonLength);
        var existing = await _assignments
            .GetAssignmentAsync(organizationId, assignmentId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new WorkforceNotFoundException(
                $"Position assignment '{assignmentId}' was not found.");
        if (existing.Status != PositionAssignmentStatuses.Planned)
        {
            throw new WorkforceConflictException(
                "Only a planned assignment can be cancelled.",
                WorkforceErrorCodes.AssignmentStatus);
        }

        var now = _clock.GetUtcNow();
        var updated = await _assignments
            .UpdateAssignmentStatusAsync(
                organizationId,
                assignmentId,
                PositionAssignmentStatuses.Cancelled,
                expected,
                now,
                cancellationToken)
            .ConfigureAwait(false)
            ?? throw new WorkforceNotFoundException(
                $"Position assignment '{assignmentId}' was not found.");
        return new WorkforceChangeResult<PositionAssignmentRecord>(
            updated,
            new WorkforceDomainEvent(
                "workforce.position_assignment.cancelled",
                organizationId,
                "position_assignment",
                updated.AssignmentId,
                "cancel",
                now,
                actor,
                reason,
                updated.HolderKind,
                updated.StartDate,
                updated.EndDate,
                updated.PositionId));
    }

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

public sealed class WorkforceMemberReportingService : IWorkforceMemberReportingService
{
    private readonly IWorkforceReportingRepository _reporting;
    private readonly IWorkforcePositionRepository _positions;
    private readonly IWorkforceMemberRepository _members;
    private readonly IWorkforceAgentRepository _agents;
    private readonly TimeProvider _clock;

    public WorkforceMemberReportingService(
        IWorkforceReportingRepository reporting,
        IWorkforcePositionRepository positions,
        IWorkforceMemberRepository members,
        IWorkforceAgentRepository agents,
        TimeProvider? clock = null)
    {
        _reporting = reporting ?? throw new ArgumentNullException(nameof(reporting));
        _positions = positions ?? throw new ArgumentNullException(nameof(positions));
        _members = members ?? throw new ArgumentNullException(nameof(members));
        _agents = agents ?? throw new ArgumentNullException(nameof(agents));
        _clock = clock ?? TimeProvider.System;
    }

    public async Task<WorkforceChangeResult<MemberReportingLineRecord>> CreateReportingLineAsync(
        MemberReportingLineCreate create,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(create);
        var organizationId = WorkforceRules.RequireOrganizationId(create.OrganizationId);
        var reportsKind = WorkforceRules.RequireOneOf(
            create.ReportsKind,
            "reportsKind",
            ReportingHolderKinds.IsValid);
        var reportsHumanId = NormalizeId(
            reportsKind == ReportingHolderKinds.Human,
            create.ReportsHumanMemberId,
            "reportsHumanMemberId");
        var reportsAgentId = NormalizeId(
            reportsKind == ReportingHolderKinds.Agent,
            create.ReportsAgentId,
            "reportsAgentId");
        var managerKind = WorkforceRules.RequireOneOf(
            create.ManagerKind,
            "managerKind",
            ReportingManagerKinds.IsValid);
        var managerHumanId = NormalizeId(
            managerKind == ReportingManagerKinds.Human,
            create.ManagerHumanMemberId,
            "managerHumanMemberId");
        var managerAgentId = NormalizeId(
            managerKind == ReportingManagerKinds.Agent,
            create.ManagerAgentId,
            "managerAgentId");
        var managerPositionId = NormalizeId(
            managerKind == ReportingManagerKinds.Position,
            create.ManagerPositionId,
            "managerPositionId");
        if (reportsKind == ManagerHolderKind(managerKind)
            && ((reportsKind == ReportingHolderKinds.Human
                    && reportsHumanId == managerHumanId)
                || (reportsKind == ReportingHolderKinds.Agent
                    && reportsAgentId == managerAgentId)))
        {
            throw new WorkforceValidationException(
                "A person or agent cannot report to themselves.",
                WorkforceErrorCodes.ReportingSelf);
        }

        var relationshipType = WorkforceRules.RequireOneOf(
            create.RelationshipType,
            "relationshipType",
            ReportingLineRelationshipTypes.IsValid);
        var effectiveFrom = WorkforceRules.RequireDate(create.EffectiveFrom, "effectiveFrom");
        var effectiveTo = create.EffectiveTo is { } to
            ? WorkforceRules.RequireDate(to, "effectiveTo")
            : (DateOnly?)null;
        WorkforceRules.RequireDateRange(
            effectiveFrom,
            effectiveTo,
            WorkforceErrorCodes.AssignmentDate,
            inclusive: false);
        var notes = WorkforceRules.NormalizeText(
            create.Notes,
            "notes",
            WorkforceLimits.MaxReasonLength);
        var actor = WorkforceRules.RequirePrincipalId(create.ActorPrincipalId);

        await RequireHolderAsync(
                organizationId,
                reportsKind,
                reportsHumanId,
                reportsAgentId,
                "reporting holder",
                cancellationToken)
            .ConfigureAwait(false);
        await RequireManagerAsync(
                organizationId,
                managerKind,
                managerHumanId,
                managerAgentId,
                managerPositionId,
                cancellationToken)
            .ConfigureAwait(false);

        if (relationshipType == ReportingLineRelationshipTypes.Administrative
            && await _reporting
                .HasOverlappingAdministrativeLineAsync(
                    organizationId,
                    reportsKind,
                    reportsHumanId,
                    reportsAgentId,
                    effectiveFrom,
                    effectiveTo,
                    cancellationToken)
                .ConfigureAwait(false))
        {
            throw new WorkforceConflictException(
                "The holder already has an active administrative reporting line for this period.",
                WorkforceErrorCodes.ReportingActiveExists);
        }

        var now = _clock.GetUtcNow();
        var record = await _reporting
            .CreateReportingLineAsync(
                new MemberReportingLineRecord(
                    WorkforceRules.NewReportingLineId(),
                    organizationId,
                    reportsKind,
                    reportsHumanId,
                    reportsAgentId,
                    managerKind,
                    managerHumanId,
                    managerAgentId,
                    managerPositionId,
                    relationshipType,
                    effectiveFrom,
                    effectiveTo,
                    notes,
                    now,
                    now,
                    1),
                cancellationToken)
            .ConfigureAwait(false);
        return new WorkforceChangeResult<MemberReportingLineRecord>(
            record,
            new WorkforceDomainEvent(
                "workforce.member_reporting_line.created",
                organizationId,
                "member_reporting_line",
                record.ReportingLineId,
                "create",
                now,
                actor,
                Source: reportsKind,
                EffectiveFrom: record.EffectiveFrom,
                EffectiveTo: record.EffectiveTo,
                RelatedEntityId: reportsHumanId ?? reportsAgentId));
    }

    public async Task<WorkforceChangeResult<MemberReportingLineRecord>> EndReportingLineAsync(
        MemberReportingLineEnd end,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(end);
        var organizationId = WorkforceRules.RequireOrganizationId(end.OrganizationId);
        var id = WorkforceRules.RequireId(end.ReportingLineId, "reportingLineId");
        var effectiveTo = WorkforceRules.RequireDate(end.EffectiveTo, "effectiveTo");
        var expected = WorkforceRules.RequireRowVersion(end.ExpectedRowVersion);
        var actor = WorkforceRules.RequirePrincipalId(end.ActorPrincipalId);
        var existing = await _reporting
            .GetReportingLineAsync(organizationId, id, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new WorkforceNotFoundException(
                $"Reporting line '{id}' was not found.");
        if (existing.EffectiveTo is not null)
        {
            throw new WorkforceConflictException(
                "The reporting line is already ended.",
                WorkforceErrorCodes.Conflict);
        }

        if (effectiveTo <= existing.EffectiveFrom)
        {
            throw new WorkforceValidationException(
                "effectiveTo must be later than effectiveFrom.",
                WorkforceErrorCodes.AssignmentDate);
        }

        var updated = await _reporting
            .EndReportingLineAsync(
                organizationId,
                id,
                effectiveTo,
                expected,
                _clock.GetUtcNow(),
                cancellationToken)
            .ConfigureAwait(false)
            ?? throw new WorkforceNotFoundException(
                $"Reporting line '{id}' was not found.");
        return new WorkforceChangeResult<MemberReportingLineRecord>(
            updated,
            new WorkforceDomainEvent(
                "workforce.member_reporting_line.ended",
                organizationId,
                "member_reporting_line",
                updated.ReportingLineId,
                "end",
                _clock.GetUtcNow(),
                actor,
                Source: updated.ReportsKind,
                EffectiveFrom: updated.EffectiveFrom,
                EffectiveTo: updated.EffectiveTo,
                RelatedEntityId: updated.ReportsHumanMemberId ?? updated.ReportsAgentId));
    }

    public Task<IReadOnlyList<MemberReportingLineRecord>> ListReportingLinesAsync(
        string organizationId,
        string? reportsKind,
        string? holderId,
        bool includeEnded,
        CancellationToken cancellationToken)
    {
        var org = WorkforceRules.RequireOrganizationId(organizationId);
        var kind = string.IsNullOrWhiteSpace(reportsKind)
            ? null
            : WorkforceRules.RequireOneOf(
                reportsKind,
                "reportsKind",
                ReportingHolderKinds.IsValid);
        var normalizedHolder = string.IsNullOrWhiteSpace(holderId)
            ? null
            : WorkforceRules.RequireId(holderId.Trim(), "holderId");
        return _reporting.ListReportingLinesAsync(
            org,
            kind,
            normalizedHolder,
            includeEnded,
            cancellationToken);
    }

    public async Task<ReportingResolutionRecord?> ResolveEffectiveReportingAsync(
        string organizationId,
        string reportsKind,
        string? humanMemberId,
        string? agentId,
        DateOnly date,
        CancellationToken cancellationToken)
    {
        var org = WorkforceRules.RequireOrganizationId(organizationId);
        var kind = WorkforceRules.RequireOneOf(
            reportsKind,
            "reportsKind",
            ReportingHolderKinds.IsValid);
        var humanId = NormalizeId(
            kind == ReportingHolderKinds.Human,
            humanMemberId,
            "humanMemberId");
        var agentHolderId = NormalizeId(
            kind == ReportingHolderKinds.Agent,
            agentId,
            "agentId");
        WorkforceRules.RequireDate(date, "date");
        var explicitLine = await _reporting
            .FindExplicitAdministrativeLineAsync(
                org,
                kind,
                humanId,
                agentHolderId,
                date,
                cancellationToken)
            .ConfigureAwait(false);
        if (explicitLine is not null)
        {
            return new ReportingResolutionRecord(
                org,
                kind,
                humanId,
                agentHolderId,
                date,
                "explicit",
                explicitLine.RelationshipType,
                explicitLine.ManagerKind,
                explicitLine.ManagerHumanMemberId,
                explicitLine.ManagerAgentId,
                explicitLine.ManagerPositionId,
                null,
                explicitLine.ReportingLineId);
        }

        var assignment = await _reporting
            .FindPrimaryPositionAssignmentAsync(
                org,
                kind,
                humanId,
                agentHolderId,
                date,
                cancellationToken)
            .ConfigureAwait(false);
        if (assignment is null)
        {
            return null;
        }

        var positionReporting = await _reporting
            .FindAdministrativeReportingAsync(
                org,
                assignment.PositionId,
                date,
                cancellationToken)
            .ConfigureAwait(false);
        if (positionReporting is null)
        {
            return null;
        }

        return new ReportingResolutionRecord(
            org,
            kind,
            humanId,
            agentHolderId,
            date,
            "position",
            ReportingLineRelationshipTypes.Administrative,
            ReportingManagerKinds.Position,
            null,
            null,
            positionReporting.ReportsToPositionId,
            assignment.PositionId,
            null);
    }

    private async Task RequireHolderAsync(
        string organizationId,
        string kind,
        string? humanMemberId,
        string? agentId,
        string label,
        CancellationToken cancellationToken)
    {
        if (kind == ReportingHolderKinds.Human)
        {
            var member = await _members
                .GetMemberAsync(organizationId, humanMemberId!, cancellationToken)
                .ConfigureAwait(false);
            if (member is null || member.Status == WorkforceMemberStatuses.Ended)
            {
                throw new WorkforceValidationException(
                    $"The {label} must exist and be active in the same organization.",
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
                    $"The {label} must exist and not be retired in the same organization.",
                    WorkforceErrorCodes.AssignmentHolderInvalid);
            }
        }
    }

    private async Task RequireManagerAsync(
        string organizationId,
        string kind,
        string? humanMemberId,
        string? agentId,
        string? positionId,
        CancellationToken cancellationToken)
    {
        if (kind == ReportingManagerKinds.Position)
        {
            var position = await _positions
                .GetPositionAsync(organizationId, positionId!, cancellationToken)
                .ConfigureAwait(false);
            if (position is null)
            {
                throw new WorkforceValidationException(
                    "The manager position must exist in the same organization.",
                    WorkforceErrorCodes.AssignmentHolderInvalid);
            }

            return;
        }

        await RequireHolderAsync(
                organizationId,
                kind == ReportingManagerKinds.Human
                    ? ReportingHolderKinds.Human
                    : ReportingHolderKinds.Agent,
                humanMemberId,
                agentId,
                "manager",
                cancellationToken)
            .ConfigureAwait(false);
    }

    private static string? NormalizeId(bool expected, string? value, string field)
    {
        if (!expected)
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                throw new WorkforceValidationException(
                    $"{field} must be empty for this kind.");
            }

            return null;
        }

        if (string.IsNullOrWhiteSpace(value))
        {
            throw new WorkforceValidationException($"{field} is required for this kind.");
        }

        return WorkforceRules.RequireId(value.Trim(), field);
    }

    private static string? ManagerHolderKind(string managerKind) =>
        managerKind switch
        {
            ReportingManagerKinds.Human => ReportingHolderKinds.Human,
            ReportingManagerKinds.Agent => ReportingHolderKinds.Agent,
            _ => null,
        };
}
