using StoryForge.App.Security;
using StoryForge.App.Web.Databases;
using StoryForge.Databases;
using StoryForge.Reporting;

namespace StoryForge.App.Web.Reporting;

/// <summary>
/// Resolves dynamic saved-query report providers. It enforces pinned
/// queryVersion/descriptorHash, reporting and database permissions, project
/// scope and saved-query project matching, then executes through the single
/// host <see cref="DatabaseQueryService"/> runner.
/// </summary>
internal sealed class ReportingDatabaseProviderResolver
{
    private readonly IDatabasesStore _databases;
    private readonly DatabaseQueryService _queryService;
    private readonly RbacService _rbac;
    private readonly RbacPrincipal _principal;
    private readonly IReportDataAuthorizer _authorizer;
    private readonly ReportLimits _limits;

    public ReportingDatabaseProviderResolver(
        IDatabasesStore databases,
        DatabaseQueryService queryService,
        RbacService rbac,
        RbacPrincipal principal,
        IReportDataAuthorizer authorizer,
        ReportLimits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(databases);
        ArgumentNullException.ThrowIfNull(queryService);
        ArgumentNullException.ThrowIfNull(rbac);
        ArgumentNullException.ThrowIfNull(principal);
        ArgumentNullException.ThrowIfNull(authorizer);
        _databases = databases;
        _queryService = queryService;
        _rbac = rbac;
        _principal = principal;
        _authorizer = authorizer;
        _limits = limits ?? ReportLimits.Default;
    }

    public ReportDataset Resolve(string providerId, ReportProviderRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!ReportingDatabaseDescriptorSupport.TryParseProviderId(providerId, out var queryId))
        {
            throw ReportingDatabaseDescriptorSupport.BindingNotFound();
        }

        DemandProviderAuthority(request);
        var state = LoadPinnedState(
            request.OrganizationId,
            request.ProjectId,
            queryId,
            request.QueryVersion,
            request.DescriptorHash);
        var provider = new ReportingDatabaseDataProvider(
            state,
            _queryService,
            _rbac,
            _principal,
            _authorizer);
        var registry = new ReportDataProviderRegistry([provider], _limits);
        return registry.Resolve(providerId, request);
    }

    public ReportDatasetDescriptor? FindDescriptor(
        string providerId,
        ReportProviderRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!ReportingDatabaseDescriptorSupport.TryParseProviderId(providerId, out var queryId))
        {
            return null;
        }

        try
        {
            DemandProviderAuthority(request);
            var query = _databases.GetQuery(request.OrganizationId, queryId);
            if (query is null)
            {
                return null;
            }

            return ReportingDatabaseDescriptorSupport.TryLoadCurrent(
                _databases,
                request.OrganizationId,
                query,
                request.ProjectId)?.Descriptor;
        }
        catch (ReportingException)
        {
            return null;
        }
    }

    public IReadOnlyList<ReportDatasetDescriptor> ListDescriptors(
        string organizationId,
        string? projectId)
    {
        var descriptors = new List<ReportDatasetDescriptor>();
        if (!CanListProviders(organizationId, projectId))
        {
            return descriptors;
        }

        foreach (var query in _databases.ListQueries(organizationId))
        {
            var state = ReportingDatabaseDescriptorSupport.TryLoadCurrent(
                _databases,
                organizationId,
                query,
                projectId);
            if (state is not null)
            {
                descriptors.Add(state.Descriptor);
            }
        }

        return descriptors;
    }

    private bool CanListProviders(string organizationId, string? projectId)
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

    private void DemandProviderAuthority(ReportProviderRequest request)
    {
        if (!_rbac.IsActive(_principal)
            || !_principal.IsUser
            || _principal.IsAgent
            || !_rbac.CanSeeOrganization(_principal, request.OrganizationId))
        {
            throw Forbidden();
        }

        if (!_rbac.HasOrganizationPermission(
                _principal,
                request.OrganizationId,
                RbacPermissions.DatabasesExecute))
        {
            throw Forbidden();
        }

        if (request.ProjectId is null)
        {
            _authorizer.DemandOrganization(request.OrganizationId);
            return;
        }

        var project = _rbac.GetProject(request.ProjectId);
        if (project is null
            || !string.Equals(
                RbacService.EffectiveOrganizationId(project),
                request.OrganizationId,
                StringComparison.Ordinal)
            || !_rbac.CanSeeProject(_principal, project.ProjectId))
        {
            throw Forbidden();
        }

        _authorizer.DemandProject(request.OrganizationId, request.ProjectId);
    }

    private ReportingDatabaseDescriptorSupport.ProviderState LoadPinnedState(
        string organizationId,
        string? projectId,
        string queryId,
        int? queryVersion,
        string? descriptorHash)
    {
        var query = _databases.GetQuery(organizationId, queryId);
        if (query is null || query.Status == DatabaseQueryStatuses.Deleted)
        {
            throw ReportingDatabaseDescriptorSupport.BindingNotFound();
        }

        if (query.Status != DatabaseQueryStatuses.Active
            || query.PublishedVersion is null
            || queryVersion is null
            || descriptorHash is null
            || queryVersion.Value != query.PublishedVersion.Value)
        {
            throw ReportingDatabaseDescriptorSupport.ProviderChanged();
        }

        if (projectId is null)
        {
            if (query.ProjectId is not null)
            {
                throw ReportingDatabaseDescriptorSupport.ProviderChanged();
            }
        }
        else if (query.ProjectId is not null
            && !string.Equals(query.ProjectId, projectId, StringComparison.Ordinal))
        {
            throw ReportingDatabaseDescriptorSupport.ProviderChanged();
        }

        var version = _databases.GetVersion(organizationId, queryId, queryVersion.Value);
        if (version is null
            || version.Status != DatabaseQueryVersionStatuses.Published
            || !string.Equals(
                version.DescriptorHash,
                descriptorHash,
                StringComparison.OrdinalIgnoreCase))
        {
            throw ReportingDatabaseDescriptorSupport.ProviderChanged();
        }

        var connection = _databases.GetConnection(organizationId, query.ConnectionId);
        if (connection is null
            || connection.Status != DatabaseConnectionStatuses.Active)
        {
            throw ReportingDatabaseDescriptorSupport.ProviderChanged();
        }

        var queryDescriptor = ReportingDatabaseDescriptorSupport.ParseDescriptor(version);
        var descriptor = ReportingDatabaseDescriptorSupport.BuildDescriptor(
            query,
            version,
            connection,
            queryDescriptor);
        if (descriptor.QueryVersion != queryVersion
            || !string.Equals(
                descriptor.DescriptorHash,
                descriptorHash,
                StringComparison.OrdinalIgnoreCase))
        {
            throw ReportingDatabaseDescriptorSupport.ProviderChanged();
        }

        return new ReportingDatabaseDescriptorSupport.ProviderState(
            query,
            version,
            connection,
            queryDescriptor,
            descriptor);
    }

    private static ReportingValidationException Forbidden() =>
        new(
            ReportingErrorContract.ProblemFor(ReportingErrorCodes.GenerationForbidden).Message,
            ReportingErrorCodes.GenerationForbidden);
}
