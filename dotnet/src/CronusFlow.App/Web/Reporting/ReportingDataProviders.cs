using CronusFlow.App.Security;
using CronusFlow.App.Web.Artifacts;
using CronusFlow.App.Web.Databases;
using CronusFlow.App.Web.Workflows;
using CronusFlow.Conductor.Projects;
using CronusFlow.Conductor.Workflows.Runs;
using CronusFlow.Databases;
using CronusFlow.Operations;
using CronusFlow.Reporting;

namespace CronusFlow.App.Web.Reporting;

/// <summary>
/// Host-owned reporting data-provider set. It exposes the validated catalog
/// and resolves allowlisted Operations and project datasets without direct SQL
/// from Reporting into other modules' stores.
/// </summary>
public sealed class ReportingDataProviders
{
    private readonly ReportDataProviderRegistry _registry;
    private readonly ReportingDatabaseProviderResolver? _databaseProviders;
    private readonly ReportLimits? _limits;

    public ReportingDataProviders(
        IOperationsStore operations,
        ProjectStore projects,
        WorkflowRunStore runs,
        ArtifactApi artifacts,
        WorkflowApiService workflows,
        IReportDataAuthorizer authorizer,
        ReportLimits? limits = null)
        : this(
            operations,
            projects,
            runs,
            artifacts,
            workflows,
            authorizer,
            limits,
            null,
            null,
            null,
            null)
    {
    }

    internal ReportingDataProviders(
        IOperationsStore operations,
        ProjectStore projects,
        WorkflowRunStore runs,
        ArtifactApi artifacts,
        WorkflowApiService workflows,
        IReportDataAuthorizer authorizer,
        ReportLimits? limits,
        DatabaseQueryService? databaseQueries,
        IDatabasesStore? databases,
        RbacService? rbac,
        RbacPrincipal? principal)
    {
        ArgumentNullException.ThrowIfNull(operations);
        ArgumentNullException.ThrowIfNull(projects);
        ArgumentNullException.ThrowIfNull(runs);
        ArgumentNullException.ThrowIfNull(artifacts);
        ArgumentNullException.ThrowIfNull(workflows);
        ArgumentNullException.ThrowIfNull(authorizer);

        var providers = new List<IReportDataProvider>
        {
            new OperationsSummaryDataProvider(operations, authorizer),
            new ProjectMetadataDataProvider(projects, authorizer),
            new ProjectArtifactDataProvider(projects, artifacts, authorizer),
            new ProjectDeliverableDataProvider(
                projects,
                runs,
                artifacts,
                workflows,
                authorizer),
        };
        foreach (var datasetKey in ReportingOperationsCatalog.DatasetKeys)
        {
            providers.Add(new OperationsDatasetDataProvider(
                operations,
                authorizer,
                datasetKey));
        }

        if (databaseQueries is not null
            && databases is not null
            && rbac is not null
            && principal is not null)
        {
            _databaseProviders = new ReportingDatabaseProviderResolver(
                databases,
                databaseQueries,
                rbac,
                principal,
                authorizer,
                limits);
        }

        _limits = limits;
        _registry = new ReportDataProviderRegistry(providers, limits);
    }

    public ReportCatalog Catalog => _registry.Catalog;

    /// <summary>Catalog for a concrete caller scope, including authorized saved-query providers.</summary>
    public ReportCatalog CatalogFor(string organizationId, string? projectId)
    {
        if (_databaseProviders is null)
        {
            return _registry.Catalog;
        }

        var datasets = new List<ReportDatasetDescriptor>(_registry.Catalog.Datasets);
        datasets.AddRange(_databaseProviders.ListDescriptors(organizationId, projectId));
        return ReportCatalogValidator.Validate(new ReportCatalog(
            datasets,
            _registry.Catalog.SupportedBlocks,
            _limits ?? ReportLimits.Default));
    }

    public IReadOnlyList<IReportDataProvider> Providers => _registry.Providers;

    public ReportDataset Resolve(string providerId, ReportProviderRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (providerId.StartsWith(
                ReportingDatabaseDescriptorSupport.ProviderPrefix,
                StringComparison.Ordinal))
        {
            if (_databaseProviders is null)
            {
                throw new ReportingValidationException(
                    ReportingErrorContract.ProblemFor(ReportingErrorCodes.BindingNotFound).Message,
                    ReportingErrorCodes.BindingNotFound);
            }

            return _databaseProviders.Resolve(providerId, request);
        }

        return _registry.Resolve(providerId, request);
    }

    public ReportDatasetDescriptor? FindDescriptor(
        string providerId,
        ReportProviderRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var descriptor = _registry.Catalog.FindDataset(providerId);
        if (descriptor is not null)
        {
            return descriptor;
        }

        return _databaseProviders?.FindDescriptor(providerId, request);
    }
}
