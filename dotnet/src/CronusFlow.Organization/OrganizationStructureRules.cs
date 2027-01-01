using System.Globalization;
using System.Text.RegularExpressions;

namespace CronusFlow.Organization;

internal static class OrganizationStructureRules
{
    private static readonly Regex SafeIdPattern = new(
        "^[A-Za-z0-9][A-Za-z0-9_.:-]{0,127}$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    internal static string RequireUnitId(string? value, string field = "unitId")
    {
        if (string.IsNullOrWhiteSpace(value)
            || value.Length > OrganizationStructureLimits.MaxIdLength
            || !SafeIdPattern.IsMatch(value))
        {
            throw new OrganizationValidationException(
                $"{field} must be a bounded safe identifier.");
        }

        return value;
    }

    internal static string RequireRelationshipId(string? value) =>
        RequireUnitId(value, "relationshipId");

    internal static string RequirePrincipalId(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)
            || value.Length > OrganizationStructureLimits.MaxPrincipalIdLength
            || value.Any(char.IsControl))
        {
            throw new OrganizationValidationException(
                "changedByPrincipalId is required.");
        }

        return value.Trim();
    }

    internal static string RequireName(string? value)
    {
        var name = RequireText(
            value,
            "name",
            OrganizationStructureLimits.MaxNameLength,
            required: true)!;
        return name;
    }

    internal static string NormalizeName(string name) =>
        name.Trim().ToLowerInvariant();

    internal static string? NormalizeCode(string? value) =>
        RequireText(
            value,
            "code",
            OrganizationStructureLimits.MaxCodeLength,
            required: false);

    internal static string? NormalizeDescription(string? value) =>
        RequireText(
            value,
            "description",
            OrganizationStructureLimits.MaxDescriptionLength,
            required: false);

    internal static string? NormalizeChangeReason(string? value) =>
        RequireText(
            value,
            "changeReason",
            OrganizationStructureLimits.MaxChangeReasonLength,
            required: false);

    internal static string? NormalizeNotes(string? value) =>
        RequireText(
            value,
            "notes",
            OrganizationStructureLimits.MaxNotesLength,
            required: false);

    internal static string? NormalizeParentUnitId(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        return RequireUnitId(value.Trim(), "parentUnitId");
    }

    internal static string RequireUnitType(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new OrganizationValidationException("unitType is required.");
        }

        var normalized = value.Trim().ToLowerInvariant();
        if (!OrganizationUnitTypes.IsValid(normalized))
        {
            throw new OrganizationValidationException(
                "unitType is not a supported organization unit type.");
        }

        return normalized;
    }

    internal static string RequireRelationshipType(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new OrganizationValidationException(
                "relationshipType is required.");
        }

        var normalized = value.Trim().ToLowerInvariant();
        if (!OrganizationRelationshipTypes.IsValid(normalized))
        {
            throw new OrganizationValidationException(
                "relationshipType is not a supported relationship type.");
        }

        return normalized;
    }

    internal static DateOnly RequireDate(DateOnly value, string field)
    {
        if (value == default)
        {
            throw new OrganizationValidationException($"{field} is required.");
        }

        return value;
    }

    internal static void RequireDateOrder(
        DateOnly from,
        DateOnly? to,
        string code = OrganizationStructureErrorCodes.UnitEffectiveDate)
    {
        if (to is not null && to.Value <= from)
        {
            throw new OrganizationValidationException(
                "effectiveTo must be later than effectiveFrom.",
                code);
        }
    }

    internal static int RequireRowVersion(int value, string field = "rowVersion")
    {
        if (value < 1)
        {
            throw new OrganizationValidationException($"{field} must be positive.");
        }

        return value;
    }

    internal static string FormatDate(DateOnly value) =>
        value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    internal static DateOnly ParseDate(string value) =>
        DateOnly.ParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture);

    internal static string NewUnitId() =>
        "unit_" + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture);

    internal static string NewHistoryId() =>
        "uhist_" + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture);

    internal static string NewRelationshipId() =>
        "rel_" + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture);

    private static string? RequireText(
        string? value,
        string field,
        int maxLength,
        bool required)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            if (required)
            {
                throw new OrganizationValidationException($"{field} is required.");
            }

            return null;
        }

        var normalized = value.Trim();
        if (normalized.Length > maxLength || normalized.Any(char.IsControl))
        {
            throw new OrganizationValidationException(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"{field} must be at most {maxLength} characters and contain no control characters."));
        }

        return normalized;
    }
}
