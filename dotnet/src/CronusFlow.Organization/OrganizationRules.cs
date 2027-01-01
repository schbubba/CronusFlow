using System.Globalization;
using System.Text.RegularExpressions;

namespace CronusFlow.Organization;

/// <summary>
/// Organization validation and normalization shared by the EF Core persistence
/// implementation. These helpers never open a database.
/// </summary>
internal static class OrganizationRules
{
    private static readonly Regex SafeIdPattern = new(
        "^[A-Za-z0-9][A-Za-z0-9_.:-]{0,127}$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex LocalePattern = new(
        "^[A-Za-z]{2,3}([-_][A-Za-z0-9]{2,8})*$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    internal static string RequireOrganizationId(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)
            || value.Length > OrganizationLimits.MaxOrganizationIdLength
            || !SafeIdPattern.IsMatch(value))
        {
            throw new OrganizationValidationException(
                "organizationId must be a bounded safe identifier.");
        }

        return value;
    }

    internal static string RequireDisplayName(string? value)
    {
        var normalized = RequireText(value, "displayName", OrganizationLimits.MaxDisplayNameLength);
        return normalized ?? throw new OrganizationValidationException("displayName is required.");
    }

    internal static string? NormalizeLegalName(string? value) =>
        RequireText(value, "legalName", OrganizationLimits.MaxLegalNameLength);

    internal static string? NormalizeDescription(string? value) =>
        RequireText(value, "description", OrganizationLimits.MaxDescriptionLength);

    internal static string? NormalizeKind(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var normalized = value.Trim().ToLowerInvariant();
        if (!OrganizationKinds.IsValid(normalized))
        {
            throw new OrganizationValidationException(
                "organizationKind is not a supported organization kind.");
        }

        return normalized;
    }

    internal static string? NormalizeTimeZone(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var normalized = value.Trim();
        if (normalized.Length > OrganizationLimits.MaxTimeZoneLength
            || normalized.Any(char.IsControl)
            || !TimeZoneInfo.TryFindSystemTimeZoneById(normalized, out _))
        {
            throw new OrganizationValidationException("timezone must be a valid IANA time zone name.");
        }

        return normalized;
    }

    internal static string? NormalizeDefaultLocale(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var normalized = value.Trim();
        if (normalized.Length > OrganizationLimits.MaxDefaultLocaleLength
            || normalized.Any(char.IsControl)
            || !LocalePattern.IsMatch(normalized))
        {
            throw new OrganizationValidationException("defaultLocale must be a bounded locale tag.");
        }

        return normalized;
    }

    internal static string RequireStatus(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new OrganizationValidationException("status is required.");
        }

        var normalized = value.Trim().ToLowerInvariant();
        if (!OrganizationStatuses.IsValid(normalized))
        {
            throw new OrganizationValidationException(
                "status must be active, disabled or removed.");
        }

        return normalized;
    }

    internal static int RequireRowVersion(int value)
    {
        if (value < 1)
        {
            throw new OrganizationValidationException("rowVersion must be positive.");
        }

        return value;
    }

    internal static DateTimeOffset RequireTimestamp(DateTimeOffset value, string field)
    {
        if (value == default)
        {
            throw new OrganizationValidationException($"{field} is required.");
        }

        return value.ToUniversalTime();
    }

    internal static int RequireListLimit(int limit)
    {
        if (limit is < 1 or > OrganizationLimits.MaxListLimit)
        {
            throw new OrganizationValidationException(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"limit must be between 1 and {OrganizationLimits.MaxListLimit}."));
        }

        return limit;
    }

    private static string? RequireText(string? value, string field, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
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
