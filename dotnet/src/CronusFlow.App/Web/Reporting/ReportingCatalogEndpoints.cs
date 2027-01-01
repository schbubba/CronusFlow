using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using CronusFlow.App.Security;
using CronusFlow.Conductor.Projects;
using CronusFlow.Databases;
using CronusFlow.Reporting;

namespace CronusFlow.App.Web.Reporting;

/// <summary>Read-only catalog metadata for catalog-driven report definition editors.</summary>
internal static class ReportingCatalogEndpoints
{
    public static void Map(
        WebApplication app,
        ProjectStore? projects = null,
        RbacService? rbac = null,
        IDatabasesStore? databases = null)
    {
        ArgumentNullException.ThrowIfNull(app);

        app.MapGet(
            "/api/organizations/{organizationId}/reporting/catalog",
            (string organizationId, HttpContext context) =>
            {
                try
                {
                    var catalog = ResolveCatalog(
                        organizationId,
                        projectId: null,
                        context,
                        rbac,
                        databases);
                    return Results.Ok(CatalogResponse(
                        catalog,
                        dataset => dataset.Id.StartsWith("operations.", StringComparison.Ordinal)
                            || dataset.Id.StartsWith(
                                ReportingDatabaseDescriptorSupport.ProviderPrefix,
                                StringComparison.Ordinal)));
                }
                catch (Exception exception)
                {
                    return ReportingEndpointSupport.FromException(exception);
                }
            });

        app.MapGet(
            "/api/projects/{projectId}/reporting/catalog",
            (string projectId, HttpContext context) =>
            {
                try
                {
                    var project = projects?.Get(projectId);
                    if (projects is not null && project is null)
                    {
                        return ReportingEndpointSupport.Error(
                            ReportingErrorCodes.NotFound,
                            StatusCodes.Status404NotFound);
                    }

                    var organizationId = project is null
                        ? null
                        : RbacService.EffectiveOrganizationId(project);
                    var catalog = organizationId is not null
                        && rbac is not null
                        && databases is not null
                        ? ResolveCatalog(
                            organizationId,
                            projectId,
                            context,
                            rbac,
                            databases)
                        : ResolveCatalog(
                            organizationId ?? string.Empty,
                            projectId: null,
                            context,
                            rbac: null,
                            databases: null);
                    return Results.Ok(CatalogResponse(
                        catalog,
                        dataset => dataset.Id.StartsWith("project.", StringComparison.Ordinal)
                            || dataset.Id.StartsWith("operations.", StringComparison.Ordinal)
                            || dataset.Id.StartsWith(
                                ReportingDatabaseDescriptorSupport.ProviderPrefix,
                                StringComparison.Ordinal)));
                }
                catch (Exception exception)
                {
                    return ReportingEndpointSupport.FromException(exception);
                }
            });
    }

    private static ReportCatalog ResolveCatalog(
        string organizationId,
        string? projectId,
        HttpContext context,
        RbacService? rbac,
        IDatabasesStore? databases)
    {
        if (rbac is null || databases is null)
        {
            return ReportCatalogDefaults.Create();
        }

        var principal = RbacPrincipal.FromContext(context);
        return new ReportingDynamicCatalog(rbac, databases, principal).Resolve(
            organizationId,
            projectId);
    }

    private static ReportCatalogResponseDto CatalogResponse(
        ReportCatalog catalog,
        Func<ReportDatasetDescriptor, bool> filter) =>
        new(
            catalog with
            {
                Datasets = catalog.Datasets.Where(filter).ToArray(),
            },
            ReportingGenerationService.SupportedFormats);
}
