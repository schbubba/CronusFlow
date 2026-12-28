using StoryForge.App.Security;
using StoryForge.Databases;
using StoryForge.Reporting;

namespace StoryForge.App.Web.Reporting;

/// <summary>
/// Principal-aware reporting catalog over static providers and authorized
/// active saved queries. It never opens a database or exposes SQL, host/path,
/// schema or credential metadata.
/// </summary>
internal sealed class ReportingDynamicCatalog : IReportCatalogResolver
{
    private readonly RbacService _rbac;
    private readonly IDatabasesStore _databases;
    private readonly RbacPrincipal _principal;
    private readonly ReportLimits _limits;

    public ReportingDynamicCatalog(
        RbacService rbac,
        IDatabasesStore databases,
        RbacPrincipal principal,
        ReportLimits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(rbac);
        ArgumentNullException.ThrowIfNull(databases);
        ArgumentNullException.ThrowIfNull(principal);
        _rbac = rbac;
        _databases = databases;
        _principal = principal;
        _limits = limits ?? ReportLimits.Default;
    }

    public ReportCatalog Resolve(string organizationId, string? projectId)
    {
        ReportingIdentifiers.Validate(organizationId, "organizationId");
        if (projectId is not null)
        {
            ReportingIdentifiers.Validate(projectId, "projectId");
        }

        var staticCatalog = ReportCatalogDefaults.Create();
        var datasets = new List<ReportDatasetDescriptor>(staticCatalog.Datasets);
        if (CanSeeDatabaseProviders(organizationId, projectId))
        {
            foreach (var query in _databases.ListQueries(organizationId))
            {
                var state = ReportingDatabaseDescriptorSupport.TryLoadCurrent(
                    _databases,
                    organizationId,
                    query,
                    projectId);
                if (state is not null)
                {
                    datasets.Add(state.Descriptor);
                }
            }
        }

        return ReportCatalogValidator.Validate(new ReportCatalog(
            datasets,
            staticCatalog.SupportedBlocks,
            _limits));
    }

    public ReportCatalog ResolveForDefinition(ReportDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        var staticCatalog = ReportCatalogDefaults.Create();
        if (!_rbac.IsActive(_principal)
            || !_principal.IsUser
            || _principal.IsAgent
            || !_rbac.CanSeeOrganization(_principal, definition.OrganizationId)
            || !_rbac.HasOrganizationPermission(
                _principal,
                definition.OrganizationId,
                RbacPermissions.DatabasesExecute))
        {
            return staticCatalog;
        }

        var datasets = new List<ReportDatasetDescriptor>(staticCatalog.Datasets);
        foreach (var query in _databases.ListQueries(definition.OrganizationId))
        {
            if (!CanApproveQuery(definition.OrganizationId, query.ProjectId))
            {
                continue;
            }

            var state = ReportingDatabaseDescriptorSupport.TryLoadCurrent(
                _databases,
                definition.OrganizationId,
                query,
                projectId: null);
            if (state is null && query.ProjectId is not null)
            {
                state = ReportingDatabaseDescriptorSupport.TryLoadCurrent(
                    _databases,
                    definition.OrganizationId,
                    query,
                    query.ProjectId);
            }

            if (state is not null)
            {
                datasets.Add(state.Descriptor);
            }
        }

        return ReportCatalogValidator.Validate(new ReportCatalog(
            datasets,
            staticCatalog.SupportedBlocks,
            _limits));
    }

    private bool CanApproveQuery(string organizationId, string? queryProjectId)
    {
        if (queryProjectId is null)
        {
            return _rbac.HasOrganizationPermission(
                    _principal,
                    organizationId,
                    RbacPermissions.ReportingRead)
                && _rbac.HasOrganizationPermission(
                    _principal,
                    organizationId,
                    RbacPermissions.OperationsRead);
        }

        var project = _rbac.GetProject(queryProjectId);
        return project is not null
            && string.Equals(
                RbacService.EffectiveOrganizationId(project),
                organizationId,
                StringComparison.Ordinal)
            && _rbac.CanSeeProject(_principal, project.ProjectId)
            && _rbac.HasProjectPermission(
                _principal,
                project,
                RbacPermissions.ReportingRead)
            && _rbac.HasProjectPermission(
                _principal,
                project,
                RbacPermissions.ProjectRead);
    }

    private bool CanSeeDatabaseProviders(string organizationId, string? projectId)
    {
        if (!_rbac.IsActive(_principal)
            || !_principal.IsUser
            || _principal.IsAgent
            || !_rbac.CanSeeOrganization(_principal, organizationId)
            || !_rbac.HasOrganizationPermission(
                _principal,
                organizationId,
                RbacPermissions.DatabasesExecute))
        {
            return false;
        }

        if (projectId is null)
        {
            return _rbac.HasOrganizationPermission(
                    _principal,
                    organizationId,
                    RbacPermissions.ReportingRead)
                && _rbac.HasOrganizationPermission(
                    _principal,
                    organizationId,
                    RbacPermissions.OperationsRead);
        }

        var project = _rbac.GetProject(projectId);
        return project is not null
            && string.Equals(
                RbacService.EffectiveOrganizationId(project),
                organizationId,
                StringComparison.Ordinal)
            && _rbac.CanSeeProject(_principal, project.ProjectId)
            && _rbac.HasProjectPermission(
                _principal,
                project,
                RbacPermissions.ReportingRead)
            && _rbac.HasProjectPermission(
                _principal,
                project,
                RbacPermissions.ProjectRead);
    }
}
