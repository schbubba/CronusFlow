using System.Text.RegularExpressions;

namespace CronusFlow.Data;

public enum DataScopeKind
{
    Organization = 1,
    OrganizationProject = 2,
    TrustedSystem = 3,
}

public enum OrganizationAvailability
{
    Active = 1,
    SoftRemoved = 2,
}

public sealed class DataScopeException : InvalidOperationException
{
    public DataScopeException(string message) : base(message)
    {
    }
}

/// <summary>
/// Explicit organization, organization/project or trusted system scope.
/// No ambient or default scope exists.
/// </summary>
public sealed record DataScope
{
    private static readonly Regex SafeIdPattern = new(
        "^[A-Za-z0-9][A-Za-z0-9_.:-]{0,127}$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    internal DataScope(
        DataScopeKind kind,
        string? organizationId,
        string? projectId,
        OrganizationAvailability availability,
        string? trustedScopeName,
        string? trustedSourceName)
    {
        Kind = kind;
        OrganizationId = organizationId;
        ProjectId = projectId;
        OrganizationAvailability = availability;
        TrustedScopeName = trustedScopeName;
        TrustedSourceName = trustedSourceName;
    }

    public DataScopeKind Kind { get; }

    public string? OrganizationId { get; }

    public string? ProjectId { get; }

    public OrganizationAvailability OrganizationAvailability { get; }

    public string? TrustedScopeName { get; }

    public string? TrustedSourceName { get; }

    public bool IsTrusted => Kind == DataScopeKind.TrustedSystem;

    public static DataScope ForOrganization(
        string organizationId,
        OrganizationAvailability availability = OrganizationAvailability.Active)
    {
        var organization = RequireId(organizationId, nameof(organizationId));
        return new DataScope(
            DataScopeKind.Organization,
            organization,
            null,
            availability,
            null,
            null);
    }

    public static DataScope ForOrganizationProject(
        string organizationId,
        string projectId)
    {
        var organization = RequireId(organizationId, nameof(organizationId));
        var project = RequireId(projectId, nameof(projectId));
        return new DataScope(
            DataScopeKind.OrganizationProject,
            organization,
            project,
            OrganizationAvailability.Active,
            null,
            null);
    }

    internal static string RequireId(string? value, string parameter)
    {
        if (string.IsNullOrWhiteSpace(value)
            || value.Length > 128
            || !SafeIdPattern.IsMatch(value))
        {
            throw new DataScopeException($"{parameter} must be a bounded safe identifier.");
        }

        return value;
    }

    public void EnsureOrganizationAccessible()
    {
        if (IsTrusted)
        {
            return;
        }

        if (OrganizationAvailability != OrganizationAvailability.Active)
        {
            throw new DataScopeException("The organization is not accessible in this data scope.");
        }
    }
}

public sealed class TrustedDataScopeSource
{
    private static readonly HashSet<string> AllowedNames = new(StringComparer.Ordinal)
    {
        "restore",
        "organization-purge",
        "workforce-purge",
        "recovery",
        "background-worker",
        "platform-control-plane",
    };

    private readonly HashSet<string> _allowedNames;
    private readonly CronusFlowDiagnosticsCollector? _diagnostics;

    internal TrustedDataScopeSource(
        string sourceName,
        IEnumerable<string> allowedNames,
        CronusFlowDiagnosticsCollector? diagnostics)
    {
        if (string.IsNullOrWhiteSpace(sourceName)
            || sourceName.Length > 128
            || sourceName.Any(char.IsControl))
        {
            throw new ArgumentException("A host-owned trusted scope source name is required.", nameof(sourceName));
        }

        var names = allowedNames
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Select(name => name.Trim())
            .ToArray();
        if (names.Length == 0 || names.Any(name => !AllowedNames.Contains(name)))
        {
            throw new ArgumentException("Trusted scopes must use allowlisted names.", nameof(allowedNames));
        }

        SourceName = sourceName;
        _allowedNames = new HashSet<string>(names, StringComparer.Ordinal);
        _diagnostics = diagnostics;
    }

    public string SourceName { get; }

    public DataScope CreateScope(
        string allowlistedName,
        string? organizationId = null,
        string? projectId = null)
    {
        if (string.IsNullOrWhiteSpace(allowlistedName)
            || !AllowedNames.Contains(allowlistedName)
            || !_allowedNames.Contains(allowlistedName))
        {
            throw new DataScopeException("The trusted scope name is not allowlisted for this source.");
        }

        string? organization = null;
        if (organizationId is not null)
        {
            organization = DataScope.RequireId(organizationId, nameof(organizationId));
        }

        string? project = null;
        if (projectId is not null)
        {
            if (organization is null)
            {
                throw new DataScopeException("A project trusted scope requires an organization.");
            }

            project = DataScope.RequireId(projectId, nameof(projectId));
        }

        _diagnostics?.Record(new CronusFlowDiagnosticEvent(
            "trusted-scope",
            0,
            allowlistedName));

        return new DataScope(
            DataScopeKind.TrustedSystem,
            organization,
            project,
            OrganizationAvailability.Active,
            allowlistedName,
            SourceName);
    }
}

public static class CronusFlowTrustedScopes
{
    public static TrustedDataScopeSource CreateHostSource(
        string hostSourceName,
        IEnumerable<string> allowedNames,
        CronusFlowDiagnosticsCollector? diagnostics = null) =>
        new(hostSourceName, allowedNames, diagnostics);
}

public interface IOrganizationScopedEntity
{
    string OrganizationId { get; }
}

public interface IProjectScopedEntity
{
    string? ProjectId { get; }
}

public static class DataScopeGuard
{
    public static void ValidateWrite(
        DataScope? scope,
        IEnumerable<object> entries,
        bool isDelete)
    {
        _ = isDelete;
        ArgumentNullException.ThrowIfNull(entries);
        ValidateScope(scope);
        scope!.EnsureOrganizationAccessible();
        foreach (var entry in entries)
        {
            ValidateEntity(scope, entry);
        }
    }

    public static void ValidateScope(DataScope? scope)
    {
        if (scope is null)
        {
            throw new DataScopeException("An explicit data scope is required for database access.");
        }

        switch (scope.Kind)
        {
            case DataScopeKind.Organization:
                DataScope.RequireId(scope.OrganizationId, nameof(scope.OrganizationId));
                if (scope.ProjectId is not null)
                {
                    throw new DataScopeException("An organization scope cannot carry a project id.");
                }
                break;
            case DataScopeKind.OrganizationProject:
                DataScope.RequireId(scope.OrganizationId, nameof(scope.OrganizationId));
                DataScope.RequireId(scope.ProjectId, nameof(scope.ProjectId));
                if (scope.OrganizationAvailability != OrganizationAvailability.Active)
                {
                    throw new DataScopeException("A removed organization cannot be accessed with a project scope.");
                }
                break;
            case DataScopeKind.TrustedSystem:
                if (string.IsNullOrWhiteSpace(scope.TrustedScopeName)
                    || string.IsNullOrWhiteSpace(scope.TrustedSourceName)
                    || scope.TrustedScopeName is not ("restore" or "organization-purge" or "workforce-purge" or "recovery" or "background-worker" or "platform-control-plane"))
                {
                    throw new DataScopeException("The trusted system scope is not allowlisted.");
                }
                break;
            default:
                throw new DataScopeException("The data scope is not recognized.");
        }
    }

    /// <summary>
    /// Requires an active organization-scoped data scope that matches the
    /// requested organization. Missing, trusted, soft-removed or mismatched
    /// scopes throw so callers fail closed.
    /// </summary>
    public static void ValidateOrganizationScope(DataScope? scope, string organizationId)
    {
        ValidateScope(scope);
        DataScope.RequireId(organizationId, nameof(organizationId));
        if (scope!.Kind is not (DataScopeKind.Organization or DataScopeKind.OrganizationProject))
        {
            throw new DataScopeException(
                "An organization-scoped data scope is required for this operation.");
        }

        if (!string.Equals(scope.OrganizationId, organizationId, StringComparison.Ordinal))
        {
            throw new DataScopeException(
                "The organization data scope does not match the requested organization.");
        }

        scope.EnsureOrganizationAccessible();
    }

    private static void ValidateEntity(DataScope scope, object entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (entry is IOrganizationScopedEntity organization
            && scope.OrganizationId is not null
            && !string.Equals(organization.OrganizationId, scope.OrganizationId, StringComparison.Ordinal))
        {
            throw new DataScopeException("The entity organization does not match the active data scope.");
        }

        if (entry is IProjectScopedEntity project)
        {
            if (scope.ProjectId is not null)
            {
                if (!string.Equals(project.ProjectId, scope.ProjectId, StringComparison.Ordinal))
                {
                    throw new DataScopeException("The entity project does not match the active data scope.");
                }
            }
            else if (scope.Kind == DataScopeKind.Organization && project.ProjectId is not null)
            {
                throw new DataScopeException("A project-scoped entity requires an explicit project scope.");
            }
        }
    }
}
