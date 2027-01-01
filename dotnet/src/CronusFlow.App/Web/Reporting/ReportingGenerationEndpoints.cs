using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using CronusFlow.App.Audit;
using CronusFlow.App.Security;
using CronusFlow.Reporting;
using CronusFlow.Reporting.Audit;

namespace CronusFlow.App.Web.Reporting;

/// <summary>
/// Organization and project report generation status, request, refresh,
/// regenerate, cancel and download endpoints.
/// </summary>
internal static partial class ReportingGenerationEndpoints
{
    private const string IdempotencyHeader = "Idempotency-Key";

    public static void Map(
        WebApplication app,
        ReportingGenerationService service,
        AuditTrail? audit = null)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(service);
        MapOrganization(app, service, audit);
        MapProject(app, service, audit);
        MapPreviews(app, service);
    }

    private static void MapPreviews(
        WebApplication app,
        ReportingGenerationService service)
    {
        app.MapPost(
            "/api/organizations/{organizationId}/reporting/preview",
            async (string organizationId, HttpContext context) =>
            {
                var (body, error) = await ReportingEndpointSupport.ReadJsonAsync<
                    ReportPreviewRequestDto>(context);
                if (error is not null)
                {
                    return error;
                }

                try
                {
                    var principal = RbacPrincipal.FromContext(context);
                    return Results.Ok(service.Preview(
                        principal,
                        organizationId,
                        projectId: null,
                        body,
                        context.RequestAborted));
                }
                catch (Exception exception)
                {
                    return ReportingEndpointSupport.FromException(exception);
                }
            });

        app.MapPost(
            "/api/projects/{projectId}/reporting/preview",
            async (string projectId, HttpContext context) =>
            {
                var (body, error) = await ReportingEndpointSupport.ReadJsonAsync<
                    ReportPreviewRequestDto>(context);
                if (error is not null)
                {
                    return error;
                }

                try
                {
                    var principal = RbacPrincipal.FromContext(context);
                    return Results.Ok(service.Preview(
                        principal,
                        organizationId: string.Empty,
                        projectId,
                        body,
                        context.RequestAborted));
                }
                catch (Exception exception)
                {
                    return ReportingEndpointSupport.FromException(exception);
                }
            });
    }

    private static IResult AcceptedOrOk(
        HttpContext context,
        ReportGenerationCreateOutcome outcome)
    {
        var job = outcome.Job;
        if (outcome.Created)
        {
            context.Response.Headers.Location = job.ProjectId is null
                ? $"/api/organizations/{Uri.EscapeDataString(job.OrganizationId)}"
                    + $"/reporting/generations/{Uri.EscapeDataString(job.GenerationId)}"
                : $"/api/projects/{Uri.EscapeDataString(job.ProjectId)}"
                    + $"/reporting/generations/{Uri.EscapeDataString(job.GenerationId)}";
        }

        return Results.Json(
            job,
            statusCode: outcome.Created
                ? StatusCodes.Status202Accepted
                : StatusCodes.Status200OK);
    }

    private static string? ActorName(HttpContext context) =>
        (context.Items["storivara.identity"] as AuthIdentity)?.DisplayName;
}
