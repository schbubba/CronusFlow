namespace CronusFlow.Organization;

public sealed partial class OrganizationTemplateInstantiationService
    : IOrganizationTemplateInstantiationService
{
    private async Task<PlanResult> BuildPlanAsync(
        TemplateInstantiationRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var organizationId = OrganizationRules.RequireOrganizationId(request.OrganizationId);
        var versionId = OrganizationTemplateRules.RequireId(
            request.TemplateVersionId,
            "templateVersionId");
        var mode = OrganizationTemplateRules.RequireOneOf(
            request.Mode,
            "mode",
            OrganizationTemplateInstantiationModes.IsValid);
        if (request.EffectiveFrom == default)
        {
            throw new OrganizationTemplateValidationException(
                [new("effectiveFrom", "effectiveFrom is required.")]);
        }

        var actor = OrganizationTemplateRules.RequirePrincipalId(request.ActorPrincipalId);
        var adoptionId = request.AdoptionId is null
            ? null
            : OrganizationTemplateRules.RequireId(request.AdoptionId, "adoptionId");
        var version = await _templates
            .GetVersionAsync(versionId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new OrganizationNotFoundException(
                $"Template version '{versionId}' was not found.",
                OrganizationTemplateErrorCodes.NotFound);
        if (version.Status == OrganizationTemplateVersionStatuses.Draft)
        {
            throw new OrganizationConflictException(
                "Only a published template version can be instantiated.",
                OrganizationTemplateErrorCodes.VersionNotPublished);
        }

        var template = await _templates
            .GetTemplateAsync(version.TemplateId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new OrganizationNotFoundException(
                $"Template '{version.TemplateId}' was not found.",
                OrganizationTemplateErrorCodes.NotFound);
        var content = OrganizationTemplateRules.Normalize(
            await _templates
                .GetContentAsync(versionId, cancellationToken)
                .ConfigureAwait(false));
        var contentErrors = OrganizationTemplateRules.ValidateContent(content);
        if (contentErrors.Count > 0)
        {
            throw new OrganizationTemplateValidationException(contentErrors);
        }

        var conflicts = new List<TemplateInstantiationConflict>();
        var conflictKeys = new HashSet<string>(StringComparer.Ordinal);
        void AddConflict(string kind, string elementKey, string message)
        {
            if (conflictKeys.Add(kind + ":" + elementKey))
            {
                conflicts.Add(new TemplateInstantiationConflict(kind, elementKey, message));
            }
        }

        var referenceErrors = await OrganizationTemplateRules
            .ValidateReferencesAsync(
                content,
                new OrganizationTemplateReferenceContext(
                    template.OwnerOrganizationId,
                    organizationId),
                _references,
                cancellationToken)
            .ConfigureAwait(false);
        foreach (var error in referenceErrors)
        {
            AddConflict("reference", error.ElementKey ?? string.Empty, error.Message);
        }

        var existingUnits = await _units
            .ListAsync(organizationId, true, cancellationToken)
            .ConfigureAwait(false);
        var activeUnitCodes = existingUnits
            .Where(item => item.Status == OrganizationUnitStatuses.Active && item.Code is not null)
            .Select(item => item.Code!)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var unit in content.Units)
        {
            if (activeUnitCodes.Contains(unit.ElementKey))
            {
                AddConflict(
                    "unit",
                    unit.ElementKey,
                    $"A unit with code '{unit.ElementKey}' already exists.");
            }
        }

        var existingRoles = await _governance
            .ListRolesAsync(organizationId, true, cancellationToken)
            .ConfigureAwait(false);
        var roleCodes = existingRoles
            .Select(item => item.Code)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var role in content.Roles)
        {
            if (roleCodes.Contains(role.ElementKey))
            {
                AddConflict(
                    "role",
                    role.ElementKey,
                    $"An organizational role with code '{role.ElementKey}' already exists.");
            }
        }

        var existingResponsibilities = await _governance
            .ListResponsibilitiesAsync(organizationId, true, cancellationToken)
            .ConfigureAwait(false);
        var responsibilityCodes = existingResponsibilities
            .Select(item => item.Code)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var responsibility in content.Responsibilities)
        {
            if (responsibilityCodes.Contains(responsibility.ElementKey))
            {
                AddConflict(
                    "responsibility",
                    responsibility.ElementKey,
                    $"A responsibility with code '{responsibility.ElementKey}' already exists.");
            }
        }

        var authorities = await _governance
            .ListAuthoritiesAsync(organizationId, false, cancellationToken)
            .ConfigureAwait(false);
        var authorityCodes = authorities
            .Select(item => item.AuthorityCode)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var role in content.Roles)
        {
            foreach (var authority in role.Authorities)
            {
                if (!authorityCodes.Contains(authority.AuthorityCode))
                {
                    AddConflict(
                        "authority",
                        authority.AuthorityCode,
                        $"Approval authority '{authority.AuthorityCode}' was not found in the organization.");
                }
            }
        }

        if ((content.Jobs.Count > 0 || content.Positions.Count > 0) && _workforce is null)
        {
            AddConflict(
                "workforce_target",
                string.Empty,
                "A workforce target is required to instantiate jobs or positions.");
        }
        else if (_workforce is not null)
        {
            var provisioned = await _workforce
                .ListProvisionedAsync(organizationId, versionId, cancellationToken)
                .ConfigureAwait(false);
            var unitKeys = content.Units.Select(item => item.ElementKey)
                .ToHashSet(StringComparer.Ordinal);
            foreach (var record in provisioned)
            {
                if (record.Kind is "job_definition" or "position"
                    && (unitKeys.Contains(record.ElementKey)
                        || content.Jobs.Any(item => item.ElementKey == record.ElementKey)
                        || content.Positions.Any(item => item.ElementKey == record.ElementKey)))
                {
                    AddConflict(
                        record.Kind,
                        record.ElementKey,
                        $"Template element '{record.ElementKey}' was already provisioned.");
                }
            }

            if (content.Jobs.Count > 0)
            {
                var jobCodes = (await _workforce
                        .ListJobDefinitionCodesAsync(organizationId, cancellationToken)
                        .ConfigureAwait(false))
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (var job in content.Jobs)
                {
                    if (jobCodes.Contains(job.ElementKey))
                    {
                        AddConflict(
                            "job_definition",
                            job.ElementKey,
                            $"A job definition with code '{job.ElementKey}' already exists.");
                    }
                }
            }

            if (content.Positions.Count > 0)
            {
                var positionCodes = (await _workforce
                        .ListOpenPositionCodesAsync(organizationId, cancellationToken)
                        .ConfigureAwait(false))
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (var position in content.Positions)
                {
                    if (positionCodes.Contains(position.ElementKey))
                    {
                        AddConflict(
                            "position",
                            position.ElementKey,
                            $"An open position with code '{position.ElementKey}' already exists.");
                    }
                }
            }
        }

        var planned = new List<TemplateInstantiationPlanItem>();
        foreach (var unit in OrderUnits(content.Units))
        {
            planned.Add(new("unit", unit.ElementKey, "create", null, null));
        }

        foreach (var responsibility in content.Responsibilities)
        {
            planned.Add(new("responsibility", responsibility.ElementKey, "create", null, null));
        }

        foreach (var role in content.Roles)
        {
            planned.Add(new("role", role.ElementKey, "create", null, null));
        }

        foreach (var job in content.Jobs)
        {
            planned.Add(new("job_definition", job.ElementKey, "create", null, null));
        }

        foreach (var position in OrderPositions(content.Positions))
        {
            planned.Add(new("position", position.ElementKey, "create", null, null));
        }

        var staffingNeeds = content.WorkforceRequirements
            .Select(item => new TemplateStaffingNeed(
                item.RequirementId,
                item.PositionElementKey,
                item.HolderKind,
                item.MinCount,
                item.MaxCount,
                item.CapabilityOrQualification))
            .ToArray();
        foreach (var need in staffingNeeds)
        {
            planned.Add(new(
                "staffing_need",
                need.PositionElementKey,
                "record",
                null,
                $"{need.HolderKind}: {need.MinCount}..{need.MaxCount?.ToString() ?? "any"}"));
        }

        foreach (var association in content.PolicyAssociations)
        {
            planned.Add(new("policy_association", association.PolicyKey, "link", null, null));
        }

        foreach (var association in content.WorkflowAssociations)
        {
            planned.Add(new(
                "workflow_association",
                association.WorkflowPackageKey,
                "link",
                null,
                null));
        }

        foreach (var expectation in content.ScheduleExpectations)
        {
            planned.Add(new(
                "schedule_expectation",
                expectation.ScheduleKind,
                "record",
                null,
                expectation.Cadence));
        }

        return new PlanResult(
            organizationId,
            actor,
            adoptionId,
            mode,
            request.EffectiveFrom,
            version,
            template,
            content,
            planned,
            conflicts,
            staffingNeeds);
    }

}
