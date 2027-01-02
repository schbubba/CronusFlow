using System.Text.Json;

namespace CronusFlow.Organization;

public sealed partial class OrganizationTemplateInstantiationService
    : IOrganizationTemplateInstantiationService
{
    private readonly IOrganizationTemplateRepository _templates;
    private readonly IOrganizationUnitService _units;
    private readonly IOrganizationGovernanceService _governance;
    private readonly IOrganizationTemplateWorkforceTarget? _workforce;
    private readonly IOrganizationTemplateReferenceDirectory? _references;
    private readonly TimeProvider _clock;

    public OrganizationTemplateInstantiationService(
        IOrganizationTemplateRepository templates,
        IOrganizationUnitService units,
        IOrganizationGovernanceService governance,
        IOrganizationTemplateWorkforceTarget? workforce = null,
        IOrganizationTemplateReferenceDirectory? references = null,
        TimeProvider? clock = null)
    {
        _templates = templates ?? throw new ArgumentNullException(nameof(templates));
        _units = units ?? throw new ArgumentNullException(nameof(units));
        _governance = governance ?? throw new ArgumentNullException(nameof(governance));
        _workforce = workforce;
        _references = references;
        _clock = clock ?? TimeProvider.System;
    }

    public async Task<TemplateInstantiationPreview> PreviewAsync(
        TemplateInstantiationRequest request,
        CancellationToken cancellationToken)
    {
        var plan = await BuildPlanAsync(request, cancellationToken).ConfigureAwait(false);
        var now = _clock.GetUtcNow();
        var record = await _templates
            .CreateInstantiationAsync(
                new TemplateInstantiationRecord(
                    OrganizationTemplateRules.NewInstantiationId(),
                    plan.OrganizationId,
                    request.AdoptionId,
                    plan.Version.TemplateVersionId,
                    plan.Mode,
                    now,
                    now,
                    OrganizationTemplateInstantiationStatuses.Previewed,
                    SerializeSummary(plan.Planned, plan.Conflicts, [], plan.StaffingNeeds),
                    plan.Actor),
                cancellationToken)
            .ConfigureAwait(false);
        return new TemplateInstantiationPreview(
            record.InstantiationId,
            plan.OrganizationId,
            plan.Version.TemplateVersionId,
            plan.Mode,
            plan.Planned,
            plan.Conflicts);
    }

    public async Task<TemplateInstantiationResult> ApplyAsync(
        TemplateInstantiationRequest request,
        CancellationToken cancellationToken)
    {
        var plan = await BuildPlanAsync(request, cancellationToken).ConfigureAwait(false);
        var now = _clock.GetUtcNow();
        if (plan.Conflicts.Count > 0)
        {
            var rejected = await _templates
                .CreateInstantiationAsync(
                    new TemplateInstantiationRecord(
                        OrganizationTemplateRules.NewInstantiationId(),
                        plan.OrganizationId,
                        request.AdoptionId,
                        plan.Version.TemplateVersionId,
                        plan.Mode,
                        now,
                        now,
                        OrganizationTemplateInstantiationStatuses.Rejected,
                        SerializeSummary(plan.Planned, plan.Conflicts, [], plan.StaffingNeeds),
                        plan.Actor),
                    cancellationToken)
                .ConfigureAwait(false);
            _ = rejected;
            throw new OrganizationConflictException(
                plan.Conflicts[0].Message,
                OrganizationTemplateErrorCodes.InstantiationConflict);
        }

        var record = await _templates
            .CreateInstantiationAsync(
                new TemplateInstantiationRecord(
                    OrganizationTemplateRules.NewInstantiationId(),
                    plan.OrganizationId,
                    request.AdoptionId,
                    plan.Version.TemplateVersionId,
                    plan.Mode,
                    now,
                    null,
                    OrganizationTemplateInstantiationStatuses.Previewed,
                    null,
                    plan.Actor),
                cancellationToken)
            .ConfigureAwait(false);
        var created = new List<TemplateCreatedRecord>();
        var compensationErrors = new List<string>();
        try
        {
            var authorityByCode = (await _governance
                    .ListAuthoritiesAsync(plan.OrganizationId, false, cancellationToken)
                    .ConfigureAwait(false))
                .ToDictionary(
                    item => item.AuthorityCode,
                    item => item.AuthorityId,
                    StringComparer.OrdinalIgnoreCase);

            var unitIds = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var unit in OrderUnits(plan.Content.Units))
            {
                var createdUnit = await _units
                    .CreateAsync(
                        new OrganizationUnitCreate(
                            plan.OrganizationId,
                            unit.ParentElementKey is null
                                ? null
                                : unitIds[unit.ParentElementKey],
                            unit.UnitType,
                            unit.Name,
                            unit.ElementKey,
                            null,
                            request.EffectiveFrom,
                            plan.Actor,
                            "Template instantiation",
                            plan.Version.TemplateVersionId,
                            unit.ElementKey),
                        cancellationToken)
                    .ConfigureAwait(false);
                unitIds[unit.ElementKey] = createdUnit.Unit.UnitId;
                created.Add(new TemplateCreatedRecord(
                    "unit",
                    unit.ElementKey,
                    createdUnit.Unit.UnitId));
            }

            var responsibilityIds = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var responsibility in plan.Content.Responsibilities)
            {
                var createdResponsibility = await _governance
                    .CreateResponsibilityAsync(
                        new ResponsibilityDefinitionCreate(
                            plan.OrganizationId,
                            responsibility.ElementKey,
                            responsibility.Title,
                            responsibility.Description,
                            responsibility.Category,
                            plan.Actor,
                            plan.Version.TemplateVersionId,
                            responsibility.ElementKey),
                        cancellationToken)
                    .ConfigureAwait(false);
                responsibilityIds[responsibility.ElementKey] =
                    createdResponsibility.Record.ResponsibilityId;
                created.Add(new TemplateCreatedRecord(
                    "responsibility",
                    responsibility.ElementKey,
                    createdResponsibility.Record.ResponsibilityId));
            }

            var roleIds = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var role in plan.Content.Roles)
            {
                var createdRole = await _governance
                    .CreateRoleAsync(
                        new OrganizationalRoleCreate(
                            plan.OrganizationId,
                            role.ElementKey,
                            role.Name,
                            role.Description,
                            role.ScopeKind,
                            plan.Version.TemplateVersionId,
                            role.ElementKey,
                            plan.Actor),
                        cancellationToken)
                    .ConfigureAwait(false);
                roleIds[role.ElementKey] = createdRole.Record.OrgRoleId;
                created.Add(new TemplateCreatedRecord(
                    "role",
                    role.ElementKey,
                    createdRole.Record.OrgRoleId));
                var bindings = role.Authorities
                    .Select(item => new RoleAuthorityBinding(
                        authorityByCode[item.AuthorityCode],
                        item.ConstraintJson))
                    .ToArray();
                if (bindings.Length > 0)
                {
                    await _governance
                        .ReplaceRoleAuthoritiesAsync(
                            new OrganizationalRoleAuthoritiesReplace(
                                plan.OrganizationId,
                                createdRole.Record.OrgRoleId,
                                bindings,
                                plan.Actor),
                            cancellationToken)
                        .ConfigureAwait(false);
                }

                var roleResponsibilityIds = plan.Content.RoleResponsibilities
                    .Where(item => string.Equals(
                        item.RoleElementKey,
                        role.ElementKey,
                        StringComparison.Ordinal))
                    .Select(item => responsibilityIds[item.ResponsibilityElementKey])
                    .ToArray();
                if (roleResponsibilityIds.Length > 0)
                {
                    await _governance
                        .ReplaceRoleResponsibilitiesAsync(
                            new OrganizationalRoleResponsibilitiesReplace(
                                plan.OrganizationId,
                                createdRole.Record.OrgRoleId,
                                roleResponsibilityIds,
                                plan.Actor),
                            cancellationToken)
                        .ConfigureAwait(false);
                }

            }

            var jobResults = new Dictionary<string, TemplateJobProvisionResult>(
                StringComparer.Ordinal);
            if (plan.Content.Jobs.Count > 0 || plan.Content.Positions.Count > 0)
            {
                var target = _workforce
                    ?? throw new OrganizationConflictException(
                        "A workforce target is required to instantiate jobs or positions.",
                        OrganizationTemplateErrorCodes.InstantiationConflict);
                foreach (var job in plan.Content.Jobs)
                {
                    var result = await target
                        .CreateJobAsync(
                            plan.OrganizationId,
                            plan.Version.TemplateVersionId,
                            new TemplateJobProvisionRequest(
                                job.ElementKey,
                                job.ElementKey,
                                job.Title,
                                job.Level,
                                job.Summary,
                                job.Qualifications,
                                job.Duties
                                    .OrderBy(item => item.SortOrder)
                                    .Select(item => item.Description)
                                    .ToArray(),
                                request.EffectiveFrom),
                            plan.Actor,
                            cancellationToken)
                        .ConfigureAwait(false);
                    jobResults[job.ElementKey] = result;
                    created.Add(new TemplateCreatedRecord(
                        "job_definition",
                        job.ElementKey,
                        result.JobDefinitionId));
                    created.Add(new TemplateCreatedRecord(
                        "job_version",
                        job.ElementKey,
                        result.JobVersionId));
                }

                var positionIds = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var position in OrderPositions(plan.Content.Positions))
                {
                    var jobResult = jobResults[position.JobElementKey];
                    var result = await target
                        .CreatePositionAsync(
                            plan.OrganizationId,
                            plan.Version.TemplateVersionId,
                            new TemplatePositionProvisionRequest(
                                position.ElementKey,
                                position.ElementKey,
                                position.TitleOverride,
                                position.Headcount,
                                unitIds[position.UnitElementKey],
                                jobResult.JobDefinitionId,
                                jobResult.JobVersionId,
                                request.EffectiveFrom),
                            plan.Actor,
                            cancellationToken)
                        .ConfigureAwait(false);
                    positionIds[position.ElementKey] = result.PositionId;
                    created.Add(new TemplateCreatedRecord(
                        "position",
                        position.ElementKey,
                        result.PositionId));
                }

                foreach (var position in plan.Content.Positions)
                {
                    if (position.ReportsToElementKey is null)
                    {
                        continue;
                    }

                    await target
                        .AddPositionReportingAsync(
                            plan.OrganizationId,
                            positionIds[position.ElementKey],
                            positionIds[position.ReportsToElementKey],
                            "administrative",
                            request.EffectiveFrom,
                            plan.Actor,
                            cancellationToken)
                        .ConfigureAwait(false);
                }

                foreach (var link in plan.Content.PositionResponsibilities)
                {
                    var result = await _governance
                        .CreateResponsibilityAssignmentAsync(
                            new ResponsibilityAssignmentCreate(
                                plan.OrganizationId,
                                responsibilityIds[link.ResponsibilityElementKey],
                                ResponsibilityTargetKinds.Position,
                                null,
                                null,
                                positionIds[link.PositionElementKey],
                                null,
                                null,
                                request.EffectiveFrom,
                                null,
                                ResponsibilitySources.Template,
                                plan.Actor),
                            cancellationToken)
                        .ConfigureAwait(false);
                    created.Add(new TemplateCreatedRecord(
                        "position_responsibility",
                        link.PositionElementKey + ":" + link.ResponsibilityElementKey,
                        result.Record.AssignmentId));
                }
            }

            foreach (var link in plan.Content.UnitResponsibilities)
            {
                var result = await _governance
                    .CreateResponsibilityAssignmentAsync(
                        new ResponsibilityAssignmentCreate(
                            plan.OrganizationId,
                            responsibilityIds[link.ResponsibilityElementKey],
                            ResponsibilityTargetKinds.Unit,
                            null,
                            unitIds[link.UnitElementKey],
                            null,
                            null,
                            null,
                            request.EffectiveFrom,
                            null,
                            ResponsibilitySources.Template,
                            plan.Actor),
                        cancellationToken)
                    .ConfigureAwait(false);
                created.Add(new TemplateCreatedRecord(
                    "unit_responsibility",
                    link.UnitElementKey + ":" + link.ResponsibilityElementKey,
                    result.Record.AssignmentId));
            }

            var associations = plan.Content.PolicyAssociations.Count
                + plan.Content.WorkflowAssociations.Count
                + plan.Content.ScheduleExpectations.Count;
            var completedAt = _clock.GetUtcNow();
            var updated = await _templates
                .UpdateInstantiationAsync(
                    plan.OrganizationId,
                    record.InstantiationId,
                    OrganizationTemplateInstantiationStatuses.Applied,
                    completedAt,
                    SerializeAppliedSummary(created, plan.StaffingNeeds, associations),
                    cancellationToken)
                .ConfigureAwait(false)
                ?? throw new OrganizationNotFoundException(
                    $"Template instantiation '{record.InstantiationId}' was not found.",
                    OrganizationTemplateErrorCodes.NotFound);
            return new TemplateInstantiationResult(
                updated,
                created,
                plan.StaffingNeeds);
        }
        catch (Exception exception)
        {
            await CompensateAsync(
                    plan,
                    created,
                    compensationErrors,
                    CancellationToken.None)
                .ConfigureAwait(false);
            var failedAt = _clock.GetUtcNow();
            try
            {
                await _templates
                    .UpdateInstantiationAsync(
                        plan.OrganizationId,
                        record.InstantiationId,
                        OrganizationTemplateInstantiationStatuses.Failed,
                        failedAt,
                        SerializeFailedSummary(exception.Message, created, compensationErrors),
                        CancellationToken.None)
                    .ConfigureAwait(false);
            }
            catch
            {
                // Preserve the original failure.
            }

            throw;
        }
    }

    private async Task CompensateAsync(
        PlanResult plan,
        IReadOnlyList<TemplateCreatedRecord> created,
        ICollection<string> errors,
        CancellationToken cancellationToken)
    {
        var workforceRecords = created
            .Where(item => item.Kind is "job_definition" or "job_version" or "position")
            .Select(item => new TemplateProvisionedRecord(item.Kind, item.ElementKey, item.RecordId))
            .ToArray();
        if (_workforce is not null && workforceRecords.Length > 0)
        {
            try
            {
                await _workforce
                    .CompensateAsync(plan.OrganizationId, workforceRecords, plan.Actor, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                errors.Add("workforce: " + exception.Message);
            }
        }

        foreach (var role in created
                     .Where(item => item.Kind == "role")
                     .Reverse())
        {
            try
            {
                await _governance
                    .ArchiveRoleAsync(
                        new GovernanceDefinitionArchive(
                            plan.OrganizationId,
                            role.RecordId,
                            1,
                            plan.Actor),
                        cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                errors.Add("role: " + exception.Message);
            }
        }

        foreach (var responsibility in created
                     .Where(item => item.Kind == "responsibility")
                     .Reverse())
        {
            try
            {
                await _governance
                    .ArchiveResponsibilityAsync(
                        new GovernanceDefinitionArchive(
                            plan.OrganizationId,
                            responsibility.RecordId,
                            1,
                            plan.Actor),
                        cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                errors.Add("responsibility: " + exception.Message);
            }
        }

        foreach (var unit in created
                     .Where(item => item.Kind == "unit")
                     .Reverse())
        {
            try
            {
                await _units
                    .ArchiveAsync(
                        new OrganizationUnitArchive(
                            plan.OrganizationId,
                            unit.RecordId,
                            plan.EffectiveFrom.AddDays(1),
                            plan.Actor,
                            1,
                            "Template instantiation compensation"),
                        cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                errors.Add("unit: " + exception.Message);
            }
        }
    }

    private static IEnumerable<TemplateUnitDefinition> OrderUnits(
        IReadOnlyList<TemplateUnitDefinition> units)
    {
        var byKey = units.ToDictionary(item => item.ElementKey, StringComparer.Ordinal);
        int Depth(TemplateUnitDefinition unit)
        {
            var depth = 0;
            var current = unit;
            var visited = new HashSet<string>(StringComparer.Ordinal);
            while (current.ParentElementKey is not null
                && visited.Add(current.ElementKey)
                && byKey.TryGetValue(current.ParentElementKey, out var parent))
            {
                depth++;
                current = parent;
            }

            return depth;
        }

        return units
            .OrderBy(Depth)
            .ThenBy(item => item.SortOrder)
            .ThenBy(item => item.ElementKey, StringComparer.Ordinal);
    }

    private static IEnumerable<TemplatePositionDefinition> OrderPositions(
        IReadOnlyList<TemplatePositionDefinition> positions)
    {
        var byKey = positions.ToDictionary(item => item.ElementKey, StringComparer.Ordinal);
        int Depth(TemplatePositionDefinition position)
        {
            var depth = 0;
            var current = position;
            var visited = new HashSet<string>(StringComparer.Ordinal);
            while (current.ReportsToElementKey is not null
                && visited.Add(current.ElementKey)
                && byKey.TryGetValue(current.ReportsToElementKey, out var manager))
            {
                depth++;
                current = manager;
            }

            return depth;
        }

        return positions
            .OrderBy(Depth)
            .ThenBy(item => item.ElementKey, StringComparer.Ordinal);
    }

    private static string SerializeSummary(
        IReadOnlyList<TemplateInstantiationPlanItem> planned,
        IReadOnlyList<TemplateInstantiationConflict> conflicts,
        IReadOnlyList<TemplateCreatedRecord> created,
        IReadOnlyList<TemplateStaffingNeed> staffingNeeds) =>
        JsonSerializer.Serialize(
            new { planned, conflicts, created, staffingNeeds },
            OrganizationTemplateRules.JsonOptions);

    private static string SerializeAppliedSummary(
        IReadOnlyList<TemplateCreatedRecord> created,
        IReadOnlyList<TemplateStaffingNeed> staffingNeeds,
        int associationCount) =>
        JsonSerializer.Serialize(
            new { created, staffingNeeds, associationCount },
            OrganizationTemplateRules.JsonOptions);

    private static string SerializeFailedSummary(
        string error,
        IReadOnlyList<TemplateCreatedRecord> created,
        IReadOnlyList<string> compensationErrors) =>
        JsonSerializer.Serialize(
            new { error, created, compensationErrors },
            OrganizationTemplateRules.JsonOptions);

    private sealed record PlanResult(
        string OrganizationId,
        string Actor,
        string? AdoptionId,
        string Mode,
        DateOnly EffectiveFrom,
        OrganizationTemplateVersionRecord Version,
        OrganizationTemplateRecord Template,
        OrganizationTemplateContent Content,
        IReadOnlyList<TemplateInstantiationPlanItem> Planned,
        IReadOnlyList<TemplateInstantiationConflict> Conflicts,
        IReadOnlyList<TemplateStaffingNeed> StaffingNeeds);
}
