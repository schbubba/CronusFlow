using System.Globalization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using CronusFlow.App.Audit;
using CronusFlow.Data;
using CronusFlow.Organization;
using CronusFlow.Organization.Data;
using CronusFlow.Workforce;

using static CronusFlow.App.Security.OrganizationEndpointSupport;

namespace CronusFlow.App.Security;

internal static partial class TemplateEndpoints
{

    private static IResult? RequirePlatformRead(
        HttpContext context,
        RbacService rbac,
        OrganizationDbContext organizationDb,
        out string? activeOrganizationId)
    {
        activeOrganizationId = null;
        if (RbacEndpointSupport.Principal(context) is not { } principal)
        {
            return Results.Json(
                new { error = "Authentication required." },
                statusCode: StatusCodes.Status401Unauthorized);
        }

        activeOrganizationId = rbac.EffectiveActiveOrganizationId(principal);
        if (string.IsNullOrWhiteSpace(activeOrganizationId))
        {
            return RbacEndpointSupport.Forbidden();
        }

        organizationDb.UseScope(DataScope.ForOrganization(activeOrganizationId));
        return null;
    }

    private static bool IsPlatformTemplate(OrganizationTemplateRecord? template) =>
        template is not null
        && template.OwnerOrganizationId is null
        && string.Equals(
            template.Visibility,
            OrganizationTemplateVisibilities.Platform,
            StringComparison.Ordinal);

    private static void MapPlatformRead(WebApplication app, RbacService rbac)
    {
        app.MapGet(
            "/api/templates",
            async (
                HttpContext context,
                IOrganizationTemplateService templates,
                OrganizationDbContext organizationDb) =>
            {
                if (RequirePlatformRead(
                        context,
                        rbac,
                        organizationDb,
                        out _) is { } failure)
                {
                    return failure;
                }

                return await ExecuteAsync(async () =>
                {
                    var rows = await templates
                        .ListTemplatesAsync(null, false, context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Ok(new
                    {
                        templates = rows.Select(TemplateDto).ToArray(),
                    });
                }).ConfigureAwait(false);
            });

        app.MapGet(
            "/api/templates/{templateId}",
            async (
                string templateId,
                HttpContext context,
                IOrganizationTemplateService templates,
                OrganizationDbContext organizationDb) =>
            {
                if (RequirePlatformRead(
                        context,
                        rbac,
                        organizationDb,
                        out _) is { } failure)
                {
                    return failure;
                }

                return await ExecuteAsync(async () =>
                {
                    var template = await templates
                        .GetTemplateAsync(templateId, context.RequestAborted)
                        .ConfigureAwait(false);
                    return IsPlatformTemplate(template)
                        ? Results.Ok(TemplateDto(template!))
                        : TemplateNotFound(templateId);
                }).ConfigureAwait(false);
            });

        app.MapGet(
            "/api/templates/{templateId}/versions",
            async (
                string templateId,
                HttpContext context,
                IOrganizationTemplateService templates,
                OrganizationDbContext organizationDb) =>
            {
                if (RequirePlatformRead(
                        context,
                        rbac,
                        organizationDb,
                        out _) is { } failure)
                {
                    return failure;
                }

                return await ExecuteAsync(async () =>
                {
                    var template = await templates
                        .GetTemplateAsync(templateId, context.RequestAborted)
                        .ConfigureAwait(false);
                    if (!IsPlatformTemplate(template))
                    {
                        return TemplateNotFound(templateId);
                    }

                    var rows = await templates
                        .ListVersionsAsync(templateId, context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Ok(new
                    {
                        templateId,
                        versions = rows.Select(VersionDto).ToArray(),
                    });
                }).ConfigureAwait(false);
            });

        app.MapGet(
            "/api/templates/{templateId}/versions/{templateVersionId}",
            async (
                string templateId,
                string templateVersionId,
                HttpContext context,
                IOrganizationTemplateService templates,
                OrganizationDbContext organizationDb) =>
            {
                if (RequirePlatformRead(
                        context,
                        rbac,
                        organizationDb,
                        out _) is { } failure)
                {
                    return failure;
                }

                return await ExecuteAsync(async () =>
                {
                    var template = await templates
                        .GetTemplateAsync(templateId, context.RequestAborted)
                        .ConfigureAwait(false);
                    if (!IsPlatformTemplate(template))
                    {
                        return TemplateNotFound(templateId);
                    }

                    var version = await FindVersionAsync(
                            templates,
                            templateId,
                            templateVersionId,
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return version is null
                        ? VersionNotFound(templateVersionId)
                        : Results.Ok(VersionDto(version));
                }).ConfigureAwait(false);
            });

        app.MapGet(
            "/api/templates/{templateId}/versions/{templateVersionId}/content",
            async (
                string templateId,
                string templateVersionId,
                HttpContext context,
                IOrganizationTemplateService templates,
                OrganizationDbContext organizationDb) =>
            {
                if (RequirePlatformRead(
                        context,
                        rbac,
                        organizationDb,
                        out _) is { } failure)
                {
                    return failure;
                }

                return await ExecuteAsync(async () =>
                {
                    var template = await templates
                        .GetTemplateAsync(templateId, context.RequestAborted)
                        .ConfigureAwait(false);
                    if (!IsPlatformTemplate(template))
                    {
                        return TemplateNotFound(templateId);
                    }

                    var version = await FindVersionAsync(
                            templates,
                            templateId,
                            templateVersionId,
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    if (version is null)
                    {
                        return VersionNotFound(templateVersionId);
                    }

                    var content = await templates
                        .GetContentAsync(templateVersionId, context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Ok(new
                    {
                        templateId,
                        templateVersionId,
                        content,
                    });
                }).ConfigureAwait(false);
            });

        app.MapGet(
            "/api/templates/{templateId}/versions/{templateVersionId}/export",
            async (
                string templateId,
                string templateVersionId,
                HttpContext context,
                IOrganizationTemplateService templates,
                OrganizationDbContext organizationDb) =>
            {
                if (RequirePlatformRead(
                        context,
                        rbac,
                        organizationDb,
                        out _) is { } failure)
                {
                    return failure;
                }

                return await ExecuteAsync(async () =>
                {
                    var template = await templates
                        .GetTemplateAsync(templateId, context.RequestAborted)
                        .ConfigureAwait(false);
                    if (!IsPlatformTemplate(template))
                    {
                        return TemplateNotFound(templateId);
                    }

                    var version = await FindVersionAsync(
                            templates,
                            templateId,
                            templateVersionId,
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    if (version is null)
                    {
                        return VersionNotFound(templateVersionId);
                    }

                    var document = await templates
                        .ExportVersionAsync(templateVersionId, context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Ok(document);
                }).ConfigureAwait(false);
            });
    }
}
