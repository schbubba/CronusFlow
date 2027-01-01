namespace CronusFlow.Organization;

/// <summary>Organization lifecycle status mirrored from the security lifecycle.</summary>
public static class OrganizationStatuses
{
    public const string Active = "active";
    public const string Disabled = "disabled";
    public const string Removed = "removed";

    public static readonly IReadOnlyList<string> All = [Active, Disabled, Removed];

    public static bool IsValid(string? value) =>
        value is Active or Disabled or Removed;
}

/// <summary>Controlled catalog of organization kinds. Other kinds stay null.</summary>
public static class OrganizationKinds
{
    public const string Company = "company";
    public const string DepartmentOfGroup = "department_of_group";
    public const string Nonprofit = "nonprofit";
    public const string SoleTrader = "sole_trader";
    public const string Other = "other";

    public static readonly IReadOnlyList<string> All =
    [
        Company,
        DepartmentOfGroup,
        Nonprofit,
        SoleTrader,
        Other,
    ];

    public static bool IsValid(string? value) =>
        value is Company or DepartmentOfGroup or Nonprofit or SoleTrader or Other;
}

public static class OrganizationLimits
{
    public const int MaxDisplayNameLength = 200;
    public const int MaxLegalNameLength = 300;
    public const int MaxDescriptionLength = 2000;
    public const int MaxTimeZoneLength = 64;
    public const int MaxDefaultLocaleLength = 16;
    public const int MaxOrganizationIdLength = 128;
    public const int MaxListLimit = 1000;
}

public static class OrganizationErrorCodes
{
    public const string ValidationFailed = "organization.validation_failed";
    public const string Conflict = "organization.conflict";
    public const string AlreadyExists = "organization.already_exists";
    public const string RowVersionConflict = "organization.row_version_conflict";
}

public class OrganizationException : Exception
{
    public OrganizationException(int statusCode, string code, string message)
        : base(message)
    {
        StatusCode = statusCode;
        Code = code;
    }

    public int StatusCode { get; }

    public string Code { get; }
}

public sealed class OrganizationValidationException : OrganizationException
{
    public OrganizationValidationException(
        string message,
        string code = OrganizationErrorCodes.ValidationFailed)
        : base(400, code, message)
    {
    }
}

public sealed class OrganizationConflictException : OrganizationException
{
    public OrganizationConflictException(
        string message,
        string code = OrganizationErrorCodes.Conflict)
        : base(409, code, message)
    {
    }
}

/// <summary>Canonical organization registry row (organization.db organizations table).</summary>
public sealed record OrganizationRecord(
    string OrganizationId,
    string DisplayName,
    string? LegalName,
    string? Description,
    string? OrganizationKind,
    string Status,
    string? TimeZone,
    string? DefaultLocale,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    int RowVersion);

/// <summary>Editable business profile fields. Ownership, status and lifecycle stay security-owned.</summary>
public sealed record OrganizationProfileUpdate(
    string DisplayName,
    string? LegalName,
    string? Description,
    string? OrganizationKind,
    string? TimeZone,
    string? DefaultLocale);
