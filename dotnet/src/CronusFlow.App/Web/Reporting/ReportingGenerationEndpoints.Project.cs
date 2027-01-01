using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using CronusFlow.App.Audit;
using CronusFlow.App.Security;
using CronusFlow.Reporting;
using CronusFlow.Reporting.Audit;

namespace CronusFlow.App.Web.Reporting;

internal static partial class ReportingGenerationEndpoints
{
    private static void MapProject(
        WebApplication app,
        ReportingGenerationService service,
        AuditTrail? audit)
    {
        const string Base = "/api/projects/{projectId}/reporting";

        app.MapGet(
            $"{Base}/definitions",
            (string projectId) =>
            {
                try
                {
                    return Results.Ok(service.ListProjectDefinitions(projectId));
                }
                catch (Exception exception)
                {
                    return ReportingEndpointSupport.FromException(exception);
                }
            });

        app.MapGet(
            $"{Base}/generations",
            (string projectId, int? limit, HttpContext context) =>
            {
                try
                {
                    var principal = RbacPrincipal.FromContext(context);
                    return Results.Ok(service.ListGenerations(
                        principal,
                        organizationId: string.Empty,
                        projectId,
                        limit));
                }
                catch (Exception exception)
                {
                    return ReportingEndpointSupport.FromException(exception);
                }
            });

        app.MapGet(
            $"{Base}/generations/{{generationId}}",
            (string projectId, string generationId, HttpContext context) =>
            {
                try
                {
                    var principal = RbacPrincipal.FromContext(context);
                    var job = service.GetGeneration(
                        principal,
                        organizationId: string.Empty,
                        projectId,
                        generationId);
                    RecordDocumentReadIfPresent(context, audit, service, job);
                    return Results.Ok(job);
                }
                catch (Exception exception)
                {
                    return ReportingEndpointSupport.FromException(exception);
                }
            });

        app.MapGet(
            $"{Base}/generations/{{generationId}}/download",
            (string projectId, string generationId, HttpContext context) =>
            {
                if (AuditEndpointSupport.EnsureAvailable(audit) is { } unavailable)
                {
                    return unavailable;
                }

                try
                {
                    var principal = RbacPrincipal.FromContext(context);
                    var download = service.GetDownload(principal, projectId, generationId);
                    RecordDownloaded(context, audit, download);
                    return Results.File(
                        download.Bytes,
                        download.MediaType,
                        download.FileName,
                        enableRangeProcessing: true);
                }
                catch (Exception exception)
                {
                    return ReportingEndpointSupport.FromException(exception);
                }
            });

        app.MapPost(
            $"{Base}/generations",
            async (string projectId, HttpContext context) =>
            {
                if (AuditEndpointSupport.EnsureAvailable(audit) is { } unavailable)
                {
                    return unavailable;
                }

                var (body, error) = await ReportingEndpointSupport.ReadJsonAsync<
                    ReportGenerationRequestDto>(context);
                if (error is not null)
                {
                    return error;
                }

                try
                {
                    var principal = RbacPrincipal.FromContext(context);
                    var key = context.Request.Headers[IdempotencyHeader].ToString();
                    var outcome = service.RequestGeneration(
                        principal,
                        organizationId: string.Empty,
                        projectId,
                        body,
                        key,
                        ActorName(context));
                    if (outcome.Created)
                    {
                        RecordRequested(context, audit, outcome.Job);
                    }

                    return AcceptedOrOk(context, outcome);
                }
                catch (Exception exception)
                {
                    return ReportingEndpointSupport.FromException(exception);
                }
            });

        app.MapPost(
            $"{Base}/generations/{{generationId}}/refresh",
            async (string projectId, string generationId, HttpContext context) =>
            {
                if (AuditEndpointSupport.EnsureAvailable(audit) is { } unavailable)
                {
                    return unavailable;
                }

                var (body, error) = await ReportingEndpointSupport.ReadOptionalJsonAsync<
                    ReportGenerationRefreshRequestDto>(context);
                if (error is not null)
                {
                    return error;
                }

                try
                {
                    var principal = RbacPrincipal.FromContext(context);
                    var key = context.Request.Headers[IdempotencyHeader].ToString();
                    var outcome = service.RefreshGeneration(
                        principal,
                        organizationId: string.Empty,
                        projectId,
                        generationId,
                        body,
                        key,
                        ActorName(context));
                    if (outcome.Created)
                    {
                        RecordRequested(context, audit, outcome.Job);
                    }

                    return AcceptedOrOk(context, outcome);
                }
                catch (Exception exception)
                {
                    return ReportingEndpointSupport.FromException(exception);
                }
            });

        app.MapPost(
            $"{Base}/generations/{{generationId}}/regenerate",
            (string projectId, string generationId, HttpContext context) =>
            {
                if (AuditEndpointSupport.EnsureAvailable(audit) is { } unavailable)
                {
                    return unavailable;
                }

                try
                {
                    var principal = RbacPrincipal.FromContext(context);
                    var key = context.Request.Headers[IdempotencyHeader].ToString();
                    var outcome = service.RegenerateGeneration(
                        principal,
                        organizationId: string.Empty,
                        projectId,
                        generationId,
                        key,
                        ActorName(context));
                    if (outcome.Created)
                    {
                        RecordRequested(context, audit, outcome.Job);
                    }

                    return AcceptedOrOk(context, outcome);
                }
                catch (Exception exception)
                {
                    return ReportingEndpointSupport.FromException(exception);
                }
            });

        app.MapPost(
            $"{Base}/generations/{{generationId}}/cancel",
            (string projectId, string generationId, HttpContext context) =>
            {
                if (AuditEndpointSupport.EnsureAvailable(audit) is { } unavailable)
                {
                    return unavailable;
                }

                try
                {
                    var principal = RbacPrincipal.FromContext(context);
                    var outcome = service.CancelGeneration(
                        principal,
                        organizationId: string.Empty,
                        projectId,
                        generationId,
                        context.Request.Query["reasonCode"].FirstOrDefault());
                    if (outcome.Changed)
                    {
                        RecordCancelled(context, audit, outcome.Job, outcome.ReasonCode);
                    }

                    return Results.Ok(outcome.Job);
                }
                catch (Exception exception)
                {
                    return ReportingEndpointSupport.FromException(exception);
                }
            });

        app.MapGet(
            $"{Base}/triggers",
            (string projectId, string? reportKey, string? triggerKind, string? state, int? limit, HttpContext context) =>
            {
                try
                {
                    var principal = RbacPrincipal.FromContext(context);
                    return Results.Ok(service.ListTriggers(
                        principal,
                        organizationId: string.Empty,
                        projectId,
                        reportKey,
                        triggerKind,
                        state,
                        limit));
                }
                catch (Exception exception)
                {
                    return ReportingEndpointSupport.FromException(exception);
                }
            });

        app.MapGet(
            $"{Base}/triggers/{{triggerRecordId}}",
            (string projectId, string triggerRecordId, HttpContext context) =>
            {
                try
                {
                    var principal = RbacPrincipal.FromContext(context);
                    return Results.Ok(service.GetTrigger(
                        principal,
                        organizationId: string.Empty,
                        projectId,
                        triggerRecordId));
                }
                catch (Exception exception)
                {
                    return ReportingEndpointSupport.FromException(exception);
                }
            });
    }
}
