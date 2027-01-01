using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace CronusFlow.Organization;

internal static class OrganizationTemplateRules
{
    private static readonly Regex SafeKeyPattern = new(
        "^[A-Za-z0-9][A-Za-z0-9_.:-]{0,63}$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    internal static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false,
    };

    internal static string RequireId(string? value, string field) =>
        OrganizationGovernanceRules.RequireDefinitionId(value, field);

    internal static string RequireElementKey(string? value, string field)
    {
        if (string.IsNullOrWhiteSpace(value)
            || value.Length > OrganizationTemplateLimits.MaxElementKeyLength
            || !SafeKeyPattern.IsMatch(value.Trim()))
        {
            throw Invalid(
                field,
                "Element keys must be bounded safe identifiers of at most 64 characters.");
        }

        return value.Trim();
    }

    internal static string RequireText(string? value, string field, int maxLength)
    {
        var normalized = NormalizeText(value, field, maxLength);
        return normalized ?? throw Invalid(field, $"{field} is required.");
    }

    internal static string? NormalizeText(string? value, string field, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var normalized = value.Trim();
        if (normalized.Length > maxLength || normalized.Any(char.IsControl))
        {
            throw Invalid(field, $"{field} must be at most {maxLength} characters and contain no control characters.");
        }

        return normalized;
    }

    internal static string RequireOneOf(
        string? value,
        string field,
        Func<string?, bool> valid)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw Invalid(field, $"{field} is required.");
        }

        var normalized = value.Trim().ToLowerInvariant();
        if (!valid(normalized))
        {
            throw Invalid(field, $"{field} is not a supported value.");
        }

        return normalized;
    }

    internal static string RequirePrincipalId(string? value) =>
        OrganizationGovernanceRules.RequirePrincipalId(value);

    internal static int RequireRowVersion(int value) =>
        OrganizationGovernanceRules.RequireRowVersion(value);

    internal static string NewTemplateId() => "tpl_" + Guid.NewGuid().ToString("N");

    internal static string NewVersionId() => "tplver_" + Guid.NewGuid().ToString("N");

    internal static string NewAdoptionId() => "tpladopt_" + Guid.NewGuid().ToString("N");

    internal static string NewInstantiationId() => "tplrun_" + Guid.NewGuid().ToString("N");

    internal static string NewProposalId() => "tplprop_" + Guid.NewGuid().ToString("N");

    internal static OrganizationTemplateContent Normalize(OrganizationTemplateContent content)
    {
        ArgumentNullException.ThrowIfNull(content);
        return new OrganizationTemplateContent(
            (content.Units ?? [])
                .OrderBy(item => item.SortOrder)
                .ThenBy(item => item.ElementKey, StringComparer.Ordinal)
                .Select(item => item with
                {
                    ElementKey = item.ElementKey?.Trim() ?? string.Empty,
                    ParentElementKey = Blank(item.ParentElementKey),
                    Name = item.Name?.Trim() ?? string.Empty,
                    UnitType = item.UnitType?.Trim().ToLowerInvariant() ?? string.Empty,
                })
                .ToArray(),
            (content.Jobs ?? [])
                .OrderBy(item => item.ElementKey, StringComparer.Ordinal)
                .Select(item => item with
                {
                    ElementKey = item.ElementKey?.Trim() ?? string.Empty,
                    Title = item.Title?.Trim() ?? string.Empty,
                    Level = Blank(item.Level),
                    Summary = Blank(item.Summary),
                    Qualifications = Blank(item.Qualifications),
                    Duties = (item.Duties ?? [])
                        .OrderBy(duty => duty.SortOrder)
                        .Select(duty => duty with
                        {
                            Description = duty.Description?.Trim() ?? string.Empty,
                        })
                        .ToArray(),
                })
                .ToArray(),
            (content.Positions ?? [])
                .OrderBy(item => item.ElementKey, StringComparer.Ordinal)
                .Select(item => item with
                {
                    ElementKey = item.ElementKey?.Trim() ?? string.Empty,
                    UnitElementKey = item.UnitElementKey?.Trim() ?? string.Empty,
                    JobElementKey = item.JobElementKey?.Trim() ?? string.Empty,
                    TitleOverride = Blank(item.TitleOverride),
                    ReportsToElementKey = Blank(item.ReportsToElementKey),
                })
                .ToArray(),
            (content.Roles ?? [])
                .OrderBy(item => item.ElementKey, StringComparer.Ordinal)
                .Select(item => item with
                {
                    ElementKey = item.ElementKey?.Trim() ?? string.Empty,
                    Name = item.Name?.Trim() ?? string.Empty,
                    ScopeKind = item.ScopeKind?.Trim().ToLowerInvariant() ?? string.Empty,
                    Description = Blank(item.Description),
                    Authorities = (item.Authorities ?? [])
                        .OrderBy(authority => authority.AuthorityCode, StringComparer.Ordinal)
                        .Select(authority => authority with
                        {
                            AuthorityCode = authority.AuthorityCode?.Trim() ?? string.Empty,
                            ConstraintJson = Blank(authority.ConstraintJson),
                        })
                        .ToArray(),
                })
                .ToArray(),
            (content.Responsibilities ?? [])
                .OrderBy(item => item.ElementKey, StringComparer.Ordinal)
                .Select(item => item with
                {
                    ElementKey = item.ElementKey?.Trim() ?? string.Empty,
                    Title = item.Title?.Trim() ?? string.Empty,
                    Description = Blank(item.Description),
                    Category = item.Category?.Trim().ToLowerInvariant() ?? string.Empty,
                })
                .ToArray(),
            (content.UnitResponsibilities ?? [])
                .OrderBy(item => item.UnitElementKey, StringComparer.Ordinal)
                .ThenBy(item => item.ResponsibilityElementKey, StringComparer.Ordinal)
                .Select(item => item with
                {
                    UnitElementKey = item.UnitElementKey?.Trim() ?? string.Empty,
                    ResponsibilityElementKey =
                        item.ResponsibilityElementKey?.Trim() ?? string.Empty,
                })
                .ToArray(),
            (content.PositionResponsibilities ?? [])
                .OrderBy(item => item.PositionElementKey, StringComparer.Ordinal)
                .ThenBy(item => item.ResponsibilityElementKey, StringComparer.Ordinal)
                .Select(item => item with
                {
                    PositionElementKey = item.PositionElementKey?.Trim() ?? string.Empty,
                    ResponsibilityElementKey =
                        item.ResponsibilityElementKey?.Trim() ?? string.Empty,
                })
                .ToArray(),
            (content.RoleResponsibilities ?? [])
                .OrderBy(item => item.RoleElementKey, StringComparer.Ordinal)
                .ThenBy(item => item.ResponsibilityElementKey, StringComparer.Ordinal)
                .Select(item => item with
                {
                    RoleElementKey = item.RoleElementKey?.Trim() ?? string.Empty,
                    ResponsibilityElementKey =
                        item.ResponsibilityElementKey?.Trim() ?? string.Empty,
                })
                .ToArray(),
            (content.WorkforceRequirements ?? [])
                .OrderBy(item => item.RequirementId, StringComparer.Ordinal)
                .Select(item => item with
                {
                    RequirementId = item.RequirementId?.Trim() ?? string.Empty,
                    PositionElementKey = item.PositionElementKey?.Trim() ?? string.Empty,
                    HolderKind = item.HolderKind?.Trim().ToLowerInvariant() ?? string.Empty,
                    CapabilityOrQualification = Blank(item.CapabilityOrQualification),
                })
                .ToArray(),
            (content.PolicyAssociations ?? [])
                .OrderBy(item => item.PolicyKey, StringComparer.Ordinal)
                .ThenBy(item => item.UnitElementKey, StringComparer.Ordinal)
                .ThenBy(item => item.RoleElementKey, StringComparer.Ordinal)
                .Select(item => item with
                {
                    PolicyKey = item.PolicyKey?.Trim() ?? string.Empty,
                    UnitElementKey = Blank(item.UnitElementKey),
                    RoleElementKey = Blank(item.RoleElementKey),
                })
                .ToArray(),
            (content.WorkflowAssociations ?? [])
                .OrderBy(item => item.WorkflowPackageKey, StringComparer.Ordinal)
                .ThenBy(item => item.UnitElementKey, StringComparer.Ordinal)
                .ThenBy(item => item.PositionElementKey, StringComparer.Ordinal)
                .ThenBy(item => item.RoleElementKey, StringComparer.Ordinal)
                .Select(item => item with
                {
                    WorkflowPackageKey = item.WorkflowPackageKey?.Trim() ?? string.Empty,
                    UnitElementKey = Blank(item.UnitElementKey),
                    PositionElementKey = Blank(item.PositionElementKey),
                    RoleElementKey = Blank(item.RoleElementKey),
                })
                .ToArray(),
            (content.ScheduleExpectations ?? [])
                .Select(item => item with
                {
                    ScheduleKind = item.ScheduleKind?.Trim() ?? string.Empty,
                    Cadence = item.Cadence?.Trim() ?? string.Empty,
                    Description = Blank(item.Description),
                    ReportingExpectation = Blank(item.ReportingExpectation),
                    UnitElementKey = Blank(item.UnitElementKey),
                    PositionElementKey = Blank(item.PositionElementKey),
                    RoleElementKey = Blank(item.RoleElementKey),
                })
                .ToArray());
    }

    internal static IReadOnlyList<OrganizationTemplateValidationError> ValidateContent(
        OrganizationTemplateContent content)
    {
        ArgumentNullException.ThrowIfNull(content);
        var errors = new List<OrganizationTemplateValidationError>();

        var units = new Dictionary<string, TemplateUnitDefinition>(StringComparer.Ordinal);
        foreach (var unit in content.Units ?? [])
        {
            ValidateElementKey(unit.ElementKey, "units", errors);
            if (!units.TryAdd(unit.ElementKey, unit))
            {
                errors.Add(new("units.elementKey", "Duplicate unit element key.", unit.ElementKey));
            }

            ValidateRequiredText(unit.Name, 200, "units.name", unit.ElementKey, errors);
            if (!OrganizationUnitTypes.IsValid(unit.UnitType))
            {
                errors.Add(new("units.unitType", "Unsupported unit type.", unit.ElementKey));
            }

            if (unit.SortOrder < 0)
            {
                errors.Add(new("units.sortOrder", "sortOrder must not be negative.", unit.ElementKey));
            }
        }

        foreach (var unit in units.Values)
        {
            if (unit.ParentElementKey is not null
                && (!units.ContainsKey(unit.ParentElementKey)
                    || string.Equals(unit.ParentElementKey, unit.ElementKey, StringComparison.Ordinal)))
            {
                errors.Add(new(
                    "units.parentElementKey",
                    "The parent unit reference is missing or points to itself.",
                    unit.ElementKey));
            }
        }

        ValidateUnitCycles(units, errors);

        var jobs = new Dictionary<string, TemplateJobDefinition>(StringComparer.Ordinal);
        foreach (var job in content.Jobs ?? [])
        {
            ValidateElementKey(job.ElementKey, "jobs", errors);
            if (!jobs.TryAdd(job.ElementKey, job))
            {
                errors.Add(new("jobs.elementKey", "Duplicate job element key.", job.ElementKey));
            }

            ValidateRequiredText(job.Title, 200, "jobs.title", job.ElementKey, errors);
            ValidateOptionalText(job.Level, 200, "jobs.level", job.ElementKey, errors);
            ValidateOptionalText(job.Summary, 2000, "jobs.summary", job.ElementKey, errors);
            ValidateOptionalText(job.Qualifications, 2000, "jobs.qualifications", job.ElementKey, errors);
            var dutyOrders = new HashSet<int>();
            foreach (var duty in job.Duties ?? [])
            {
                if (duty.SortOrder < 0 || !dutyOrders.Add(duty.SortOrder))
                {
                    errors.Add(new(
                        "jobs.duties.sortOrder",
                        "Duty sort orders must be unique and non-negative.",
                        job.ElementKey));
                }

                ValidateRequiredText(
                    duty.Description,
                    2000,
                    "jobs.duties.description",
                    job.ElementKey,
                    errors);
            }
        }

        var positions = new Dictionary<string, TemplatePositionDefinition>(StringComparer.Ordinal);
        foreach (var position in content.Positions ?? [])
        {
            ValidateElementKey(position.ElementKey, "positions", errors);
            if (!positions.TryAdd(position.ElementKey, position))
            {
                errors.Add(new(
                    "positions.elementKey",
                    "Duplicate position element key.",
                    position.ElementKey));
            }

            if (!units.ContainsKey(position.UnitElementKey))
            {
                errors.Add(new(
                    "positions.unitElementKey",
                    "The referenced unit is missing.",
                    position.ElementKey));
            }

            if (!jobs.ContainsKey(position.JobElementKey))
            {
                errors.Add(new(
                    "positions.jobElementKey",
                    "The referenced job definition is missing.",
                    position.ElementKey));
            }

            if (position.Headcount <= 0)
            {
                errors.Add(new(
                    "positions.headcount",
                    "Headcount must be positive.",
                    position.ElementKey));
            }

            ValidateOptionalText(
                position.TitleOverride,
                200,
                "positions.titleOverride",
                position.ElementKey,
                errors);
        }

        foreach (var position in positions.Values)
        {
            if (position.ReportsToElementKey is not null
                && (!positions.ContainsKey(position.ReportsToElementKey)
                    || string.Equals(
                        position.ReportsToElementKey,
                        position.ElementKey,
                        StringComparison.Ordinal)))
            {
                errors.Add(new(
                    "positions.reportsToElementKey",
                    "The reporting position reference is missing or points to itself.",
                    position.ElementKey));
            }
        }

        ValidatePositionReportingCycles(positions, errors);

        var roles = new Dictionary<string, TemplateRoleDefinition>(StringComparer.Ordinal);
        foreach (var role in content.Roles ?? [])
        {
            ValidateElementKey(role.ElementKey, "roles", errors);
            if (!roles.TryAdd(role.ElementKey, role))
            {
                errors.Add(new("roles.elementKey", "Duplicate role element key.", role.ElementKey));
            }

            ValidateRequiredText(role.Name, 200, "roles.name", role.ElementKey, errors);
            if (!GovernanceScopeKinds.IsValid(role.ScopeKind))
            {
                errors.Add(new("roles.scopeKind", "Unsupported role scope kind.", role.ElementKey));
            }

            ValidateOptionalText(role.Description, 1000, "roles.description", role.ElementKey, errors);
            var authorityCodes = new HashSet<string>(StringComparer.Ordinal);
            foreach (var authority in role.Authorities ?? [])
            {
                if (string.IsNullOrWhiteSpace(authority.AuthorityCode)
                    || authority.AuthorityCode.Length > 100
                    || !authorityCodes.Add(authority.AuthorityCode))
                {
                    errors.Add(new(
                        "roles.authorities.authorityCode",
                        "Authority codes must be non-empty and unique per role.",
                        role.ElementKey));
                }

                if (authority.ConstraintJson is not null)
                {
                    try
                    {
                        using var _ = JsonDocument.Parse(authority.ConstraintJson);
                    }
                    catch (JsonException)
                    {
                        errors.Add(new(
                            "roles.authorities.constraintJson",
                            "Authority constraints must be valid JSON.",
                            role.ElementKey));
                    }
                }
            }
        }

        var responsibilities =
            new Dictionary<string, TemplateResponsibilityDefinition>(StringComparer.Ordinal);
        foreach (var responsibility in content.Responsibilities ?? [])
        {
            ValidateElementKey(responsibility.ElementKey, "responsibilities", errors);
            if (!responsibilities.TryAdd(responsibility.ElementKey, responsibility))
            {
                errors.Add(new(
                    "responsibilities.elementKey",
                    "Duplicate responsibility element key.",
                    responsibility.ElementKey));
            }

            ValidateRequiredText(
                responsibility.Title,
                200,
                "responsibilities.title",
                responsibility.ElementKey,
                errors);
            ValidateOptionalText(
                responsibility.Description,
                1000,
                "responsibilities.description",
                responsibility.ElementKey,
                errors);
            if (!ResponsibilityCategories.IsValid(responsibility.Category))
            {
                errors.Add(new(
                    "responsibilities.category",
                    "Unsupported responsibility category.",
                    responsibility.ElementKey));
            }
        }

        var unitLinks = new HashSet<(string, string)>();
        foreach (var link in content.UnitResponsibilities ?? [])
        {
            if (!units.ContainsKey(link.UnitElementKey)
                || !responsibilities.ContainsKey(link.ResponsibilityElementKey)
                || !unitLinks.Add((link.UnitElementKey, link.ResponsibilityElementKey)))
            {
                errors.Add(new(
                    "unitResponsibilities",
                    "The unit responsibility link is missing an endpoint or is duplicated.",
                    link.UnitElementKey));
            }
        }

        var positionLinks = new HashSet<(string, string)>();
        foreach (var link in content.PositionResponsibilities ?? [])
        {
            if (!positions.ContainsKey(link.PositionElementKey)
                || !responsibilities.ContainsKey(link.ResponsibilityElementKey)
                || !positionLinks.Add((link.PositionElementKey, link.ResponsibilityElementKey)))
            {
                errors.Add(new(
                    "positionResponsibilities",
                    "The position responsibility link is missing an endpoint or is duplicated.",
                    link.PositionElementKey));
            }
        }

        var roleLinks = new HashSet<(string, string)>();
        foreach (var link in content.RoleResponsibilities ?? [])
        {
            if (!roles.ContainsKey(link.RoleElementKey)
                || !responsibilities.ContainsKey(link.ResponsibilityElementKey)
                || !roleLinks.Add((link.RoleElementKey, link.ResponsibilityElementKey)))
            {
                errors.Add(new(
                    "roleResponsibilities",
                    "The role responsibility link is missing an endpoint or is duplicated.",
                    link.RoleElementKey));
            }
        }

        var requirementIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var requirement in content.WorkforceRequirements ?? [])
        {
            if (string.IsNullOrWhiteSpace(requirement.RequirementId)
                || requirement.RequirementId.Length > 128
                || !requirementIds.Add(requirement.RequirementId))
            {
                errors.Add(new(
                    "workforceRequirements.requirementId",
                    "Requirement ids must be non-empty and unique.",
                    requirement.RequirementId));
            }

            if (!positions.ContainsKey(requirement.PositionElementKey))
            {
                errors.Add(new(
                    "workforceRequirements.positionElementKey",
                    "The referenced position is missing.",
                    requirement.RequirementId));
            }

            if (!GovernanceHolderKinds.IsValid(requirement.HolderKind))
            {
                errors.Add(new(
                    "workforceRequirements.holderKind",
                    "Holder kind must be human or agent.",
                    requirement.RequirementId));
            }

            if (requirement.MinCount < 0
                || (requirement.MaxCount is { } max
                    && (max < requirement.MinCount || max < 0)))
            {
                errors.Add(new(
                    "workforceRequirements.counts",
                    "Requirement counts are invalid.",
                    requirement.RequirementId));
            }

            ValidateOptionalText(
                requirement.CapabilityOrQualification,
                500,
                "workforceRequirements.capabilityOrQualification",
                requirement.RequirementId,
                errors);
        }

        foreach (var association in content.PolicyAssociations ?? [])
        {
            ValidateRequiredText(association.PolicyKey, 128, "policyAssociations.policyKey", null, errors);
            if (association.UnitElementKey is not null && !units.ContainsKey(association.UnitElementKey))
            {
                errors.Add(new(
                    "policyAssociations.unitElementKey",
                    "The referenced unit is missing.",
                    association.UnitElementKey));
            }

            if (association.RoleElementKey is not null && !roles.ContainsKey(association.RoleElementKey))
            {
                errors.Add(new(
                    "policyAssociations.roleElementKey",
                    "The referenced role is missing.",
                    association.RoleElementKey));
            }
        }

        foreach (var association in content.WorkflowAssociations ?? [])
        {
            ValidateRequiredText(
                association.WorkflowPackageKey,
                128,
                "workflowAssociations.workflowPackageKey",
                null,
                errors);
            if (association.UnitElementKey is not null && !units.ContainsKey(association.UnitElementKey))
            {
                errors.Add(new(
                    "workflowAssociations.unitElementKey",
                    "The referenced unit is missing.",
                    association.UnitElementKey));
            }

            if (association.PositionElementKey is not null
                && !positions.ContainsKey(association.PositionElementKey))
            {
                errors.Add(new(
                    "workflowAssociations.positionElementKey",
                    "The referenced position is missing.",
                    association.PositionElementKey));
            }

            if (association.RoleElementKey is not null && !roles.ContainsKey(association.RoleElementKey))
            {
                errors.Add(new(
                    "workflowAssociations.roleElementKey",
                    "The referenced role is missing.",
                    association.RoleElementKey));
            }
        }

        foreach (var expectation in content.ScheduleExpectations ?? [])
        {
            ValidateRequiredText(expectation.ScheduleKind, 100, "scheduleExpectations.scheduleKind", null, errors);
            ValidateRequiredText(expectation.Cadence, 100, "scheduleExpectations.cadence", null, errors);
            ValidateOptionalText(
                expectation.Description,
                1000,
                "scheduleExpectations.description",
                null,
                errors);
            ValidateOptionalText(
                expectation.ReportingExpectation,
                500,
                "scheduleExpectations.reportingExpectation",
                null,
                errors);
            var targetCount = 0;
            if (expectation.UnitElementKey is not null)
            {
                targetCount++;
                if (!units.ContainsKey(expectation.UnitElementKey))
                {
                    errors.Add(new(
                        "scheduleExpectations.unitElementKey",
                        "The referenced unit is missing.",
                        expectation.UnitElementKey));
                }
            }

            if (expectation.PositionElementKey is not null)
            {
                targetCount++;
                if (!positions.ContainsKey(expectation.PositionElementKey))
                {
                    errors.Add(new(
                        "scheduleExpectations.positionElementKey",
                        "The referenced position is missing.",
                        expectation.PositionElementKey));
                }
            }

            if (expectation.RoleElementKey is not null)
            {
                targetCount++;
                if (!roles.ContainsKey(expectation.RoleElementKey))
                {
                    errors.Add(new(
                        "scheduleExpectations.roleElementKey",
                        "The referenced role is missing.",
                        expectation.RoleElementKey));
                }
            }

            if (targetCount > 1)
            {
                errors.Add(new(
                    "scheduleExpectations.target",
                    "A schedule expectation may name at most one target.",
                    null));
            }
        }

        return errors;
    }

    internal static async Task<IReadOnlyList<OrganizationTemplateValidationError>>
        ValidateReferencesAsync(
            OrganizationTemplateContent content,
            OrganizationTemplateReferenceContext context,
            IOrganizationTemplateReferenceDirectory? directory,
            CancellationToken cancellationToken)
    {
        if (directory is null)
        {
            return [];
        }

        var errors = new List<OrganizationTemplateValidationError>();
        var organizationId = context.TargetOrganizationId ?? context.OwnerOrganizationId;
        foreach (var role in content.Roles ?? [])
        {
            foreach (var authority in role.Authorities ?? [])
            {
                if (string.IsNullOrWhiteSpace(authority.AuthorityCode))
                {
                    continue;
                }

                if (!await directory
                        .AuthorityCodeExistsAsync(
                            organizationId,
                            authority.AuthorityCode,
                            cancellationToken)
                        .ConfigureAwait(false))
                {
                    errors.Add(new(
                        "roles.authorities.authorityCode",
                        $"Authority code '{authority.AuthorityCode}' is not available.",
                        role.ElementKey));
                }
            }
        }

        foreach (var association in content.WorkflowAssociations ?? [])
        {
            if (string.IsNullOrWhiteSpace(association.WorkflowPackageKey))
            {
                continue;
            }

            if (!await directory
                    .WorkflowPackageExistsAsync(
                        organizationId,
                        association.WorkflowPackageKey,
                        cancellationToken)
                    .ConfigureAwait(false))
            {
                errors.Add(new(
                    "workflowAssociations.workflowPackageKey",
                    $"Workflow package '{association.WorkflowPackageKey}' was not found.",
                    null));
            }
        }

        return errors;
    }

    internal static string ComputeContentHash(OrganizationTemplateContent content)
    {
        var normalized = Normalize(content);
        var canonical = new
        {
            units = normalized.Units.Select(item => new
            {
                item.ElementKey,
                item.ParentElementKey,
                item.Name,
                item.UnitType,
                item.SortOrder,
                item.IsRequired,
            }),
            jobs = normalized.Jobs.Select(item => new
            {
                item.ElementKey,
                item.Title,
                item.Level,
                item.Summary,
                item.Qualifications,
                duties = item.Duties.Select(duty => new
                {
                    duty.SortOrder,
                    duty.Description,
                }),
            }),
            positions = normalized.Positions.Select(item => new
            {
                item.ElementKey,
                item.UnitElementKey,
                item.JobElementKey,
                item.TitleOverride,
                item.Headcount,
                item.ReportsToElementKey,
                item.IsRequired,
            }),
            roles = normalized.Roles.Select(item => new
            {
                item.ElementKey,
                item.Name,
                item.ScopeKind,
                item.Description,
                authorities = item.Authorities.Select(authority => new
                {
                    authority.AuthorityCode,
                    authority.ConstraintJson,
                }),
            }),
            responsibilities = normalized.Responsibilities.Select(item => new
            {
                item.ElementKey,
                item.Title,
                item.Description,
                item.Category,
            }),
            unitResponsibilities = normalized.UnitResponsibilities.Select(item => new
            {
                item.UnitElementKey,
                item.ResponsibilityElementKey,
            }),
            positionResponsibilities = normalized.PositionResponsibilities.Select(item => new
            {
                item.PositionElementKey,
                item.ResponsibilityElementKey,
            }),
            roleResponsibilities = normalized.RoleResponsibilities.Select(item => new
            {
                item.RoleElementKey,
                item.ResponsibilityElementKey,
            }),
            workforceRequirements = normalized.WorkforceRequirements.Select(item => new
            {
                item.RequirementId,
                item.PositionElementKey,
                item.HolderKind,
                item.MinCount,
                item.MaxCount,
                item.CapabilityOrQualification,
            }),
            policyAssociations = normalized.PolicyAssociations.Select(item => new
            {
                item.PolicyKey,
                item.UnitElementKey,
                item.RoleElementKey,
            }),
            workflowAssociations = normalized.WorkflowAssociations.Select(item => new
            {
                item.WorkflowPackageKey,
                item.UnitElementKey,
                item.PositionElementKey,
                item.RoleElementKey,
            }),
            scheduleExpectations = normalized.ScheduleExpectations.Select(item => new
            {
                item.ScheduleKind,
                item.Cadence,
                item.Description,
                item.ReportingExpectation,
                item.UnitElementKey,
                item.PositionElementKey,
                item.RoleElementKey,
            }),
        };
        var bytes = JsonSerializer.SerializeToUtf8Bytes(canonical, JsonOptions);
        return Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    }

    internal static string? Blank(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static void ValidateElementKey(
        string? value,
        string field,
        ICollection<OrganizationTemplateValidationError> errors)
    {
        if (string.IsNullOrWhiteSpace(value)
            || value.Length > OrganizationTemplateLimits.MaxElementKeyLength
            || !SafeKeyPattern.IsMatch(value))
        {
            errors.Add(new(
                $"{field}.elementKey",
                "Element keys must be bounded safe identifiers of at most 64 characters."));
        }
    }

    private static void ValidateRequiredText(
        string? value,
        int maxLength,
        string field,
        string? elementKey,
        ICollection<OrganizationTemplateValidationError> errors)
    {
        if (string.IsNullOrWhiteSpace(value)
            || value.Trim().Length > maxLength
            || value.Any(char.IsControl))
        {
            errors.Add(new(field, $"{field} is required and must be at most {maxLength} characters.", elementKey));
        }
    }

    private static void ValidateOptionalText(
        string? value,
        int maxLength,
        string field,
        string? elementKey,
        ICollection<OrganizationTemplateValidationError> errors)
    {
        if (value is null)
        {
            return;
        }

        if (value.Trim().Length > maxLength || value.Any(char.IsControl))
        {
            errors.Add(new(field, $"{field} must be at most {maxLength} characters.", elementKey));
        }
    }

    private static void ValidateUnitCycles(
        IReadOnlyDictionary<string, TemplateUnitDefinition> units,
        ICollection<OrganizationTemplateValidationError> errors)
    {
        var reported = new HashSet<string>(StringComparer.Ordinal);
        foreach (var unit in units.Values)
        {
            var visited = new HashSet<string>(StringComparer.Ordinal);
            var current = unit;
            var depth = 0;
            while (current.ParentElementKey is not null
                && units.TryGetValue(current.ParentElementKey, out var parent))
            {
                depth++;
                if (!visited.Add(current.ElementKey))
                {
                    if (reported.Add(unit.ElementKey))
                    {
                        errors.Add(new(
                            "units.parentElementKey",
                            "The unit parent references form a cycle.",
                            unit.ElementKey));
                    }

                    break;
                }

                if (depth > OrganizationStructureLimits.MaxDepthEdges)
                {
                    if (reported.Add(unit.ElementKey))
                    {
                        errors.Add(new(
                            "units.parentElementKey",
                            "The unit hierarchy exceeds the maximum depth.",
                            unit.ElementKey));
                    }

                    break;
                }

                current = parent;
            }
        }
    }

    private static void ValidatePositionReportingCycles(
        IReadOnlyDictionary<string, TemplatePositionDefinition> positions,
        ICollection<OrganizationTemplateValidationError> errors)
    {
        var reported = new HashSet<string>(StringComparer.Ordinal);
        foreach (var position in positions.Values)
        {
            var visited = new HashSet<string>(StringComparer.Ordinal);
            var current = position;
            while (current.ReportsToElementKey is not null
                && positions.TryGetValue(current.ReportsToElementKey, out var manager))
            {
                if (!visited.Add(current.ElementKey))
                {
                    if (reported.Add(position.ElementKey))
                    {
                        errors.Add(new(
                            "positions.reportsToElementKey",
                            "The reporting references form a cycle.",
                            position.ElementKey));
                    }

                    break;
                }

                current = manager;
            }
        }
    }

    private static OrganizationTemplateValidationException Invalid(
        string field,
        string message) =>
        new([new(field, message)]);

    internal static string FormatDate(DateOnly value) =>
        value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}
