using System.Globalization;
using System.Text.RegularExpressions;

namespace StoryForge.Organization;

internal static class OrganizationGovernanceRules
{
    private static readonly Regex SafeCodePattern = new(
        "^[A-Za-z0-9][A-Za-z0-9_.:-]{0,63}$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    internal static string RequireDefinitionId(string? value, string field)
    {
        if (string.IsNullOrWhiteSpace(value)
            || value.Length > OrganizationStructureLimits.MaxIdLength
            || !Regex.IsMatch(
                value,
                "^[A-Za-z0-9][A-Za-z0-9_.:-]{0,127}$",
                RegexOptions.CultureInvariant))
        {
            throw new OrganizationValidationException(
                $"{field} must be a bounded safe identifier.",
                GovernanceErrorCodes.ValidationFailed);
        }

        return value;
    }

    internal static string RequireCode(string? value, string field)
    {
        if (string.IsNullOrWhiteSpace(value)
            || value.Trim().Length > 64
            || !SafeCodePattern.IsMatch(value.Trim()))
        {
            throw new OrganizationValidationException(
                $"{field} must be a bounded safe code.",
                GovernanceErrorCodes.ValidationFailed);
        }

        return value.Trim();
    }

    internal static string RequireAuthorityCode(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)
            || value.Trim().Length > 100
            || !SafeCodePattern.IsMatch(value.Trim()))
        {
            throw new OrganizationValidationException(
                "authorityCode must be a bounded safe code.",
                GovernanceErrorCodes.ValidationFailed);
        }

        return value.Trim().ToLowerInvariant();
    }

    internal static string RequireText(string? value, string field, int maxLength)
    {
        var normalized = NormalizeText(value, field, maxLength);
        return normalized
            ?? throw new OrganizationValidationException(
                $"{field} is required.",
                GovernanceErrorCodes.ValidationFailed);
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
            throw new OrganizationValidationException(
                $"{field} must be at most {maxLength} characters and contain no control characters.",
                GovernanceErrorCodes.ValidationFailed);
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
            throw new OrganizationValidationException(
                $"{field} is required.",
                GovernanceErrorCodes.ValidationFailed);
        }

        var normalized = value.Trim().ToLowerInvariant();
        if (!valid(normalized))
        {
            throw new OrganizationValidationException(
                $"{field} is not a supported value.",
                GovernanceErrorCodes.ValidationFailed);
        }

        return normalized;
    }

    internal static string? NormalizeOptionalOneOf(
        string? value,
        string field,
        Func<string?, bool> valid)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        return RequireOneOf(value, field, valid);
    }

    internal static string RequirePrincipalId(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)
            || value.Trim().Length > OrganizationStructureLimits.MaxPrincipalIdLength
            || value.Any(char.IsControl))
        {
            throw new OrganizationValidationException(
                "actorPrincipalId is required.",
                GovernanceErrorCodes.ValidationFailed);
        }

        return value.Trim();
    }

    internal static DateOnly RequireDate(DateOnly value, string field)
    {
        if (value == default)
        {
            throw new OrganizationValidationException(
                $"{field} is required.",
                GovernanceErrorCodes.ValidationFailed);
        }

        return value;
    }

    internal static void RequireDateOrder(
        DateOnly from,
        DateOnly? to,
        string message)
    {
        if (to is not null && to.Value <= from)
        {
            throw new OrganizationValidationException(message);
        }
    }

    internal static int RequireRowVersion(int value)
    {
        if (value < 1)
        {
            throw new OrganizationValidationException(
                "expectedRowVersion must be positive.",
                GovernanceErrorCodes.ValidationFailed);
        }

        return value;
    }

    internal static string NewResponsibilityId() => "resp_" + Guid.NewGuid().ToString("N");

    internal static string NewRoleId() => "orgrole_" + Guid.NewGuid().ToString("N");

    internal static string NewAuthorityId() => "auth_" + Guid.NewGuid().ToString("N");

    internal static string NewRoleAssignmentId() =>
        "roleassign_" + Guid.NewGuid().ToString("N");

    internal static string NewResponsibilityAssignmentId() =>
        "respassign_" + Guid.NewGuid().ToString("N");

    internal static string FormatDate(DateOnly value) =>
        value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}
