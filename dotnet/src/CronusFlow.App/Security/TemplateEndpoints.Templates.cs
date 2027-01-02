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

    private static void MapTemplates(
        WebApplication app,
        RbacService rbac,
        AuditTrail? audit)
    {
        app.MapGet(
            Org + "/templates",
            async (
                string organizationId,
                bool? includePlatform,
                HttpContext context,
                IOrganizationTemplateService templates,
                OrganizationDbContext organizationDb) =>
            {
                if (Require(
                        context,
                        rbac,
                        organizationId,
                        RbacPermissions.OrganizationTemplateRead) is { } failure)
                {
                    return failure;
                }

                Scope(organizationDb, organizationId);
                return await ExecuteAsync(async () =>
                {
                    var rows = await templates
                        .ListTemplatesAsync(
                            organizationId,
                            includePlatform ?? true,
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Ok(new
                    {
                        organizationId,
                        templates = rows.Select(TemplateDto).ToArray(),
                    });
                }).ConfigureAwait(false);
            });

        app.MapPost(
            Org + "/templates",
            async (
                string organizationId,
                OrganizationTemplateCreateRequest request,
                HttpContext context,
                IOrganizationTemplateService templates,
                IOrganizationStructureTransactionRunner transactions,
                OrganizationDbContext organizationDb) =>
            {
                if (Require(
                        context,
                        rbac,
                        organizationId,
                        RbacPermissions.OrganizationTemplateManage,
                        humanOnly: true) is { } failure)
                {
                    return failure;
                }

                if (RequireAudit(audit) is { } unavailable)
                {
                    return unavailable;
                }

                Scope(organizationDb, organizationId);
                var principalId = PrincipalId(context);
                return await ExecuteAsync(async () =>
                {
                    var result = await transactions.RunAsync(
                            ct => templates.CreateTemplateAsync(
                                new OrganizationTemplateCreate(
                                    organizationId,
                                    request.Key ?? string.Empty,
                                    request.Name ?? string.Empty,
                                    request.Description,
                                    request.Visibility ?? OrganizationTemplateVisibilities.Private,
                                    principalId),
                                ct),
                            (record, _) =>
                            {
                                RecordTemplateEvent(
                                    context,
                                    audit,
                                    OrganizationTemplateEventTypes.TemplateCreated,
                                    "create",
                                    "organization_template",
                                    record.TemplateId,
                                    new
                                    {
                                        organizationId,
                                        templateId = record.TemplateId,
                                        key = record.Key,
                                        outcome = "success",
                                    },
                                    organizationId);
                                return Task.CompletedTask;
                            },
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Created(
                        $"/api/organizations/{organizationId}/templates/{result.TemplateId}",
                        TemplateDto(result));
                }).ConfigureAwait(false);
            });

        app.MapGet(
            Org + "/templates/{templateId}",
            async (
                string organizationId,
                string templateId,
                HttpContext context,
                IOrganizationTemplateService templates,
                OrganizationDbContext organizationDb) =>
            {
                if (Require(
                        context,
                        rbac,
                        organizationId,
                        RbacPermissions.OrganizationTemplateRead) is { } failure)
                {
                    return failure;
                }

                Scope(organizationDb, organizationId);
                return await ExecuteAsync(async () =>
                {
                    var record = await templates
                        .GetTemplateAsync(templateId, context.RequestAborted)
                        .ConfigureAwait(false);
                    return record is null
                        ? TemplateNotFound(templateId)
                        : Results.Ok(TemplateDto(record));
                }).ConfigureAwait(false);
            });

        app.MapPatch(
            Org + "/templates/{templateId}",
            async (
                string organizationId,
                string templateId,
                OrganizationTemplatePatchRequest request,
                HttpContext context,
                IOrganizationTemplateService templates,
                IOrganizationStructureTransactionRunner transactions,
                OrganizationDbContext organizationDb) =>
            {
                if (Require(
                        context,
                        rbac,
                        organizationId,
                        RbacPermissions.OrganizationTemplateManage,
                        humanOnly: true) is { } failure)
                {
                    return failure;
                }

                if (RequireAudit(audit) is { } unavailable)
                {
                    return unavailable;
                }

                if (!string.IsNullOrWhiteSpace(request.Status)
                    && !string.Equals(
                        request.Status.Trim(),
                        OrganizationTemplateStatuses.Deprecated,
                        StringComparison.Ordinal))
                {
                    return Results.BadRequest(new
                    {
                        error = "Only status 'deprecated' is supported.",
                    });
                }

                if (RequireRowVersion(request.ExpectedRowVersion) is { } rowError)
                {
                    return rowError;
                }

                Scope(organizationDb, organizationId);
                var principalId = PrincipalId(context);
                return await ExecuteAsync(async () =>
                {
                    var result = await transactions.RunAsync(
                            ct => templates.DeprecateTemplateAsync(
                                new OrganizationTemplateDeprecate(
                                    templateId,
                                    request.ExpectedRowVersion!.Value,
                                    principalId),
                                ct),
                            (record, _) =>
                            {
                                RecordTemplateEvent(
                                    context,
                                    audit,
                                    OrganizationTemplateEventTypes.TemplateDeprecated,
                                    "deprecate",
                                    "organization_template",
                                    record.TemplateId,
                                    new
                                    {
                                        organizationId,
                                        templateId = record.TemplateId,
                                        outcome = "success",
                                    },
                                    organizationId);
                                return Task.CompletedTask;
                            },
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Ok(TemplateDto(result));
                }).ConfigureAwait(false);
            });

        app.MapPost(
            Org + "/templates/import",
            async (
                string organizationId,
                OrganizationTemplateImportRequest request,
                HttpContext context,
                IOrganizationTemplateService templates,
                IOrganizationStructureTransactionRunner transactions,
                OrganizationDbContext organizationDb) =>
            {
                if (Require(
                        context,
                        rbac,
                        organizationId,
                        RbacPermissions.OrganizationTemplateManage,
                        humanOnly: true) is { } failure)
                {
                    return failure;
                }

                if (RequireAudit(audit) is { } unavailable)
                {
                    return unavailable;
                }

                Scope(organizationDb, organizationId);
                var principalId = PrincipalId(context);
                return await ExecuteAsync(async () =>
                {
                    var result = await transactions.RunAsync(
                            ct => templates.ImportVersionAsync(
                                new OrganizationTemplateImport(
                                    organizationId,
                                    request.TemplateId ?? string.Empty,
                                    request.Key ?? string.Empty,
                                    request.Name ?? string.Empty,
                                    request.Description,
                                    request.Visibility ?? OrganizationTemplateVisibilities.Private,
                                    request.VersionNo ?? 0,
                                    request.Changelog,
                                    request.ContentHash ?? string.Empty,
                                    request.Content ?? OrganizationTemplateContent.Empty,
                                    principalId),
                                ct),
                            (version, _) =>
                            {
                                RecordTemplateEvent(
                                    context,
                                    audit,
                                    OrganizationTemplateEventTypes.VersionCreated,
                                    "import",
                                    "organization_template_version",
                                    version.TemplateVersionId,
                                    new
                                    {
                                        organizationId,
                                        templateVersionId = version.TemplateVersionId,
                                        templateId = version.TemplateId,
                                        versionNo = version.VersionNo,
                                        outcome = "success",
                                    },
                                    organizationId);
                                return Task.CompletedTask;
                            },
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Created(
                        $"/api/organizations/{organizationId}/templates/{result.TemplateId}/versions/{result.TemplateVersionId}",
                        VersionDto(result));
                }).ConfigureAwait(false);
            });
    }
}
