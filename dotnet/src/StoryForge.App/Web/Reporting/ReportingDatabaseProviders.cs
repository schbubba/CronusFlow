using System.Globalization;
using System.Text.Json;
using StoryForge.App.Security;
using StoryForge.App.Web.Databases;
using StoryForge.Databases;
using StoryForge.Reporting;

namespace StoryForge.App.Web.Reporting;

/// <summary>Builds safe reporting descriptors from pinned saved-query versions.</summary>
internal static class ReportingDatabaseDescriptorSupport
{
    public const string ProviderPrefix = "database.";

    public static string ProviderId(string queryId) => $"{ProviderPrefix}{queryId}";

    public static bool TryParseProviderId(string? providerId, out string queryId)
    {
        queryId = string.Empty;
        if (string.IsNullOrWhiteSpace(providerId)
            || !providerId.StartsWith(ProviderPrefix, StringComparison.Ordinal))
        {
            return false;
        }

        var candidate = providerId[ProviderPrefix.Length..];
        if (!DatabaseIds.IsSafeId(candidate))
        {
            return false;
        }

        queryId = candidate;
        return true;
    }

    public static ReportDatasetDescriptor BuildDescriptor(
        DatabaseSavedQueryRecord query,
        DatabaseQueryVersionRecord version,
        DatabaseConnectionRecord connection,
        DatabaseQueryDescriptor queryDescriptor)
    {
        _ = connection;
        var fields = new List<ReportFieldDescriptor>(queryDescriptor.Columns.Count);
        foreach (var column in queryDescriptor.Columns)
        {
            if (!ReportingIdentifiers.IsValid(column.Name))
            {
                throw ProviderChanged();
            }

            var valueType = MapValueType(column.Type);
            var sensitivity = MapSensitivity(column.Sensitivity);
            fields.Add(new ReportFieldDescriptor(
                column.Name,
                column.Label,
                valueType,
                sensitivity,
                Reportable: !string.Equals(
                    sensitivity,
                    ReportSensitivities.Restricted,
                    StringComparison.Ordinal),
                MaxLength: Math.Min(column.MaxTextLength, ReportingLimits.MaxTextLength)));
        }

        var parameters = new List<ReportProviderParameterDescriptor>(queryDescriptor.Parameters.Count);
        foreach (var parameter in queryDescriptor.Parameters)
        {
            if (!ReportingIdentifiers.IsValid(parameter.Name))
            {
                throw ProviderChanged();
            }

            parameters.Add(new ReportProviderParameterDescriptor(
                parameter.Name,
                MapParameterType(parameter.Type),
                parameter.Required,
                parameter.DefaultValue,
                Math.Min(parameter.MaxLength, 500),
                parameter.AllowedValues is { Count: > 0 } ? parameter.AllowedValues : null));
        }

        var maxRowLimit = Math.Min(queryDescriptor.MaxRowLimit, ReportingLimits.MaxRowsPerTable);
        var defaultRowLimit = Math.Min(
            Math.Min(queryDescriptor.DefaultRowLimit, maxRowLimit),
            ReportingLimits.DefaultRowLimit);
        if (defaultRowLimit < 1 || maxRowLimit < defaultRowLimit)
        {
            throw ProviderChanged();
        }

        return new ReportDatasetDescriptor(
            ProviderId(query.QueryId),
            query.Name,
            "Read-only saved query provider.",
            fields,
            defaultRowLimit,
            maxRowLimit)
        {
            QueryVersion = version.Version,
            DescriptorHash = version.DescriptorHash,
            SourceId = query.QueryId,
            ProjectId = query.ProjectId,
            Parameters = parameters,
        };
    }

    public static DatabaseQueryDescriptor ParseDescriptor(DatabaseQueryVersionRecord version)
    {
        try
        {
            using var parameters = JsonDocument.Parse(version.ParametersJson);
            using var columns = JsonDocument.Parse(version.ColumnsJson);
            using var allowedUses = JsonDocument.Parse(version.AllowedUsesJson);
            var descriptor = DatabaseQueryPolicy.BuildDescriptor(
                parameters.RootElement,
                columns.RootElement,
                allowedUses.RootElement,
                version.DefaultRowLimit,
                version.MaxRowLimit,
                version.TimeoutSeconds);
            if (!string.Equals(
                    descriptor.DescriptorHash,
                    version.DescriptorHash,
                    StringComparison.OrdinalIgnoreCase)
                || !descriptor.AllowedUses.Contains(
                    DatabaseUses.Reporting,
                    StringComparer.Ordinal))
            {
                throw ProviderChanged();
            }

            return descriptor;
        }
        catch (ReportingException)
        {
            throw;
        }
        catch (Exception exception) when (
            exception is JsonException
                or DatabaseException
                or ArgumentException
                or InvalidOperationException)
        {
            throw ProviderChanged();
        }
    }

    public static string MapValueType(string type) =>
        type switch
        {
            DatabaseColumnTypes.Text => ReportValueTypes.Text,
            DatabaseColumnTypes.Integer => ReportValueTypes.Integer,
            DatabaseColumnTypes.Number => ReportValueTypes.Number,
            DatabaseColumnTypes.Boolean => ReportValueTypes.Boolean,
            DatabaseColumnTypes.Date => ReportValueTypes.Date,
            DatabaseColumnTypes.DateTime or "timestamp" => ReportValueTypes.DateTime,
            _ => throw ProviderChanged(),
        };

    private static string MapParameterType(string type) =>
        type switch
        {
            DatabaseParameterTypes.Text => ReportValueTypes.Text,
            DatabaseParameterTypes.Integer => ReportValueTypes.Integer,
            DatabaseParameterTypes.Number => ReportValueTypes.Number,
            DatabaseParameterTypes.Boolean => ReportValueTypes.Boolean,
            DatabaseParameterTypes.Date => ReportValueTypes.Date,
            DatabaseParameterTypes.Timestamp or "timestamp" => ReportValueTypes.DateTime,
            _ => throw ProviderChanged(),
        };

    private static string MapSensitivity(string sensitivity) =>
        sensitivity switch
        {
            DatabaseSensitivities.Public => ReportSensitivities.Public,
            DatabaseSensitivities.Internal => ReportSensitivities.Internal,
            DatabaseSensitivities.Confidential => ReportSensitivities.Confidential,
            DatabaseSensitivities.Restricted => ReportSensitivities.Restricted,
            _ => throw ProviderChanged(),
        };

    public static ReportingValidationException ProviderChanged() =>
        Safe(ReportingErrorCodes.ProviderChanged);

    public static ReportingValidationException BindingNotFound() =>
        Safe(ReportingErrorCodes.BindingNotFound);

    private static ReportingValidationException Safe(string code) =>
        new(
            ReportingErrorContract.ProblemFor(code).Message,
            code);

    internal sealed record ProviderState(
        DatabaseSavedQueryRecord Query,
        DatabaseQueryVersionRecord Version,
        DatabaseConnectionRecord Connection,
        DatabaseQueryDescriptor QueryDescriptor,
        ReportDatasetDescriptor Descriptor);

    public static ProviderState? TryLoadCurrent(
        DatabasesStore databases,
        string organizationId,
        DatabaseSavedQueryRecord query,
        string? projectId)
    {
        if (query.Status != DatabaseQueryStatuses.Active
            || query.PublishedVersion is null)
        {
            return null;
        }

        if (projectId is null && query.ProjectId is not null)
        {
            return null;
        }

        if (projectId is not null
            && query.ProjectId is not null
            && !string.Equals(query.ProjectId, projectId, StringComparison.Ordinal))
        {
            return null;
        }

        var version = databases.GetVersion(
            organizationId,
            query.QueryId,
            query.PublishedVersion.Value);
        if (version is null
            || version.Status != DatabaseQueryVersionStatuses.Published)
        {
            return null;
        }

        var connection = databases.GetConnection(organizationId, query.ConnectionId);
        if (connection is null
            || connection.Status != DatabaseConnectionStatuses.Active)
        {
            return null;
        }

        try
        {
            var queryDescriptor = ParseDescriptor(version);
            var descriptor = BuildDescriptor(query, version, connection, queryDescriptor);
            return new ProviderState(query, version, connection, queryDescriptor, descriptor);
        }
        catch (ReportingException)
        {
            return null;
        }
    }
}

/// <summary>
/// Principal-aware reporting catalog over static providers and authorized
/// active saved queries. It never opens a database or exposes SQL, host/path,
/// schema or credential metadata.
/// </summary>
internal sealed class ReportingDynamicCatalog : IReportCatalogResolver
{
    private readonly RbacService _rbac;
    private readonly DatabasesStore _databases;
    private readonly RbacPrincipal _principal;
    private readonly ReportLimits _limits;

    public ReportingDynamicCatalog(
        RbacService rbac,
        DatabasesStore databases,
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

/// <summary>
/// Resolves dynamic saved-query report providers. It enforces pinned
/// queryVersion/descriptorHash, reporting and database permissions, project
/// scope and saved-query project matching, then executes through the single
/// host <see cref="DatabaseQueryService"/> runner.
/// </summary>
internal sealed class ReportingDatabaseProviderResolver
{
    private readonly DatabasesStore _databases;
    private readonly DatabaseQueryService _queryService;
    private readonly RbacService _rbac;
    private readonly RbacPrincipal _principal;
    private readonly IReportDataAuthorizer _authorizer;
    private readonly ReportLimits _limits;

    public ReportingDatabaseProviderResolver(
        DatabasesStore databases,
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

internal sealed class ReportingDatabaseDataProvider : IReportDataProvider
{
    private readonly ReportingDatabaseDescriptorSupport.ProviderState _state;
    private readonly DatabaseQueryService _queryService;
    private readonly RbacService _rbac;
    private readonly RbacPrincipal _principal;
    private readonly IReportDataAuthorizer _authorizer;

    public ReportingDatabaseDataProvider(
        ReportingDatabaseDescriptorSupport.ProviderState state,
        DatabaseQueryService queryService,
        RbacService rbac,
        RbacPrincipal principal,
        IReportDataAuthorizer authorizer)
    {
        _state = state;
        _queryService = queryService;
        _rbac = rbac;
        _principal = principal;
        _authorizer = authorizer;
    }

    public string ProviderId => _state.Descriptor.Id;

    public ReportDatasetDescriptor Descriptor => _state.Descriptor;

    public ReportDataset Resolve(ReportProviderRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        DemandAuthority(request);
        var parameters = BuildParameters(request);
        var effectiveRowLimit = Math.Min(
            request.RowLimit ?? Descriptor.DefaultRowLimit,
            Math.Min(_state.Version.MaxRowLimit, DatabaseLimits.MaxRowLimit));
        if (effectiveRowLimit < DatabaseLimits.MinRowLimit)
        {
            throw Safe(ReportingErrorCodes.LimitExceeded);
        }

        var timeoutSeconds = Math.Min(
            _state.Version.TimeoutSeconds,
            DatabaseLimits.MaxTimeoutSeconds);
        DatabaseQueryResult result;
        try
        {
            result = _queryService
                .ExecuteAsync(
                    new DatabaseQueryExecutionRequest(
                        request.OrganizationId,
                        request.ProjectId,
                        _state.Query.ConnectionId,
                        _state.Query.QueryId,
                        _state.Version.Version,
                        DatabaseQueryExecutionUses.Reporting,
                        _principal,
                        parameters,
                        effectiveRowLimit,
                        _state.Version.DescriptorHash,
                        timeoutSeconds),
                    request.CancellationToken)
                .ConfigureAwait(false)
                .GetAwaiter()
                .GetResult();
        }
        catch (ReportingException)
        {
            throw;
        }
        catch (DatabaseException exception)
        {
            throw MapDatabaseError(exception);
        }
        catch (TimeoutException)
        {
            throw Safe(ReportingErrorCodes.RequestFailed);
        }
        catch (OperationCanceledException)
        {
            throw Safe(ReportingErrorCodes.RequestFailed);
        }
        catch (Exception)
        {
            throw Safe(ReportingErrorCodes.RequestFailed);
        }

        var totalRowCount = result.RowCount + (result.Truncated ? 1 : 0);
        var source = new ReportSourceReference(
            "database",
            _state.Query.QueryId,
            _state.Version.Version.ToString(CultureInfo.InvariantCulture),
            ProviderId,
            request.AsOf,
            result.RowCount,
            _state.Version.DescriptorHash,
            request.OrganizationId,
            request.ProjectId);
        return ReportDatasetProjector.Project(
            Descriptor,
            result.Rows,
            totalRowCount,
            result.Truncated,
            request,
            [source]);
    }

    private void DemandAuthority(ReportProviderRequest request)
    {
        if (!_rbac.IsActive(_principal)
            || !_principal.IsUser
            || _principal.IsAgent
            || !_rbac.CanSeeOrganization(_principal, request.OrganizationId)
            || !_rbac.HasOrganizationPermission(
                _principal,
                request.OrganizationId,
                RbacPermissions.DatabasesExecute))
        {
            throw Safe(ReportingErrorCodes.GenerationForbidden);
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
            throw Safe(ReportingErrorCodes.GenerationForbidden);
        }

        _authorizer.DemandProject(request.OrganizationId, request.ProjectId);
    }

    private static JsonElement BuildParameters(ReportProviderRequest request)
    {
        var values = new SortedDictionary<string, string?>(StringComparer.Ordinal);
        foreach (var (key, value) in request.SafeParameters)
        {
            if (value is not null)
            {
                values[key] = value;
            }
        }

        return JsonSerializer.SerializeToElement(values);
    }

    private static ReportingValidationException MapDatabaseError(DatabaseException exception) =>
        exception.Code switch
        {
            DatabaseErrorCodes.PrincipalDenied => Safe(ReportingErrorCodes.GenerationForbidden),
            DatabaseErrorCodes.ParameterInvalid => Safe("report.parameter.invalid"),
            DatabaseErrorCodes.ResultLimitExceeded
                or DatabaseErrorCodes.ResultTooLarge => Safe(ReportingErrorCodes.LimitExceeded),
            DatabaseErrorCodes.NotFound
                or DatabaseErrorCodes.Disabled
                or DatabaseErrorCodes.PreconditionFailed
                or DatabaseErrorCodes.QueryBlocked
                or DatabaseErrorCodes.QueryInvalid
                or DatabaseErrorCodes.QueryUnresolved
                or DatabaseErrorCodes.UnsupportedEngine => Safe(ReportingErrorCodes.ProviderChanged),
            _ => Safe(ReportingErrorCodes.RequestFailed),
        };

    private static ReportingValidationException Safe(string code) =>
        new(
            ReportingErrorContract.ProblemFor(code).Message,
            code);
}
