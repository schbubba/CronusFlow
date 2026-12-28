using System.Globalization;
using System.Text.Json;
using StoryForge.App.Security;
using StoryForge.App.Web.Databases;
using StoryForge.Databases;
using StoryForge.Reporting;

namespace StoryForge.App.Web.Reporting;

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
