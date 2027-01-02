namespace CronusFlow.Organization;

internal static partial class OrganizationTemplateRules
{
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
}
