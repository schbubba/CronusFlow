using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using StoryForge.App.Audit;
using StoryForge.App.Security;
using StoryForge.Reporting;
using StoryForge.Reporting.Audit;

namespace StoryForge.App.Web.Reporting;

internal static partial class ReportingGenerationEndpoints
{
    private static void MapOrganization(
        WebApplication app,
        ReportingGenerationService service,
        AuditTrail? audit)
    {
        const string Base = "/api/organizations/{organizationId}/reporting/generations";

        app.MapGet(
            Base,
            (string organizationId, int? limit, HttpContext context) =>
            {
                try
                {
                    var principal = RbacPrincipal.FromContext(context);
                    return Results.Ok(service.ListGenerations(
                        principal,
                        organizationId,
                        projectId: null,
                        limit));
                }
                catch (Exception exception)
                {
                    return ReportingEndpointSupport.FromException(exception);
                }
            });

        app.MapGet(
            $"{Base}/{{generationId}}",
            (string organizationId, string generationId, HttpContext context) =>
            {
                try
                {
                    var principal = RbacPrincipal.FromContext(context);
                    var job = service.GetGeneration(
                        principal,
                        organizationId,
                        projectId: null,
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
            $"{Base}/{{generationId}}/download",
            (string organizationId, string generationId, HttpContext context) =>
            {
                if (AuditEndpointSupport.EnsureAvailable(audit) is { } unavailable)
                {
                    return unavailable;
                }

                try
                {
                    var principal = RbacPrincipal.FromContext(context);
                    var download = service.GetOrganizationDownload(
                        principal,
                        organizationId,
                        generationId);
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
            Base,
            async (string organizationId, HttpContext context) =>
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
                        organizationId,
                        projectId: null,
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
            $"{Base}/{{generationId}}/refresh",
            async (string organizationId, string generationId, HttpContext context) =>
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
                        organizationId,
                        projectId: null,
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
            $"{Base}/{{generationId}}/regenerate",
            (string organizationId, string generationId, HttpContext context) =>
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
                        organizationId,
                        projectId: null,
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
            $"{Base}/{{generationId}}/cancel",
            (string organizationId, string generationId, HttpContext context) =>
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
                        organizationId,
                        projectId: null,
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
            "/api/organizations/{organizationId}/reporting/triggers",
            (string organizationId, string? reportKey, string? triggerKind, string? state, int? limit, HttpContext context) =>
            {
                try
                {
                    var principal = RbacPrincipal.FromContext(context);
                    return Results.Ok(service.ListTriggers(
                        principal,
                        organizationId,
                        projectId: null,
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
            "/api/organizations/{organizationId}/reporting/triggers/{triggerRecordId}",
            (string organizationId, string triggerRecordId, HttpContext context) =>
            {
                try
                {
                    var principal = RbacPrincipal.FromContext(context);
                    return Results.Ok(service.GetTrigger(
                        principal,
                        organizationId,
                        projectId: null,
                        triggerRecordId));
                }
                catch (Exception exception)
                {
                    return ReportingEndpointSupport.FromException(exception);
                }
            });
    }
}
