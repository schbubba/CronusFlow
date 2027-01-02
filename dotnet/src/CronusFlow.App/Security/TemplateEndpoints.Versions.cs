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

    private static void MapVersions(
        WebApplication app,
        RbacService rbac,
        AuditTrail? audit)
    {
        app.MapGet(
            Org + "/templates/{templateId}/versions",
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
                    var template = await templates
                        .GetTemplateAsync(templateId, context.RequestAborted)
                        .ConfigureAwait(false);
                    if (template is null)
                    {
                        return TemplateNotFound(templateId);
                    }

                    var rows = await templates
                        .ListVersionsAsync(templateId, context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Ok(new
                    {
                        organizationId,
                        templateId,
                        versions = rows.Select(VersionDto).ToArray(),
                    });
                }).ConfigureAwait(false);
            });

        app.MapPost(
            Org + "/templates/{templateId}/versions",
            async (
                string organizationId,
                string templateId,
                OrganizationTemplateVersionCreateRequest request,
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
                            ct => templates.CreateVersionAsync(
                                new OrganizationTemplateCreateVersion(
                                    templateId,
                                    request.Changelog,
                                    principalId),
                                ct),
                            (version, _) =>
                            {
                                RecordTemplateEvent(
                                    context,
                                    audit,
                                    OrganizationTemplateEventTypes.VersionCreated,
                                    "create_version",
                                    "organization_template_version",
                                    version.TemplateVersionId,
                                    new
                                    {
                                        organizationId,
                                        templateId,
                                        templateVersionId = version.TemplateVersionId,
                                        versionNo = version.VersionNo,
                                        outcome = "success",
                                    },
                                    organizationId);
                                return Task.CompletedTask;
                            },
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Created(
                        $"/api/organizations/{organizationId}/templates/{templateId}/versions/{result.TemplateVersionId}",
                        VersionDto(result));
                }).ConfigureAwait(false);
            });

        app.MapGet(
            Org + "/templates/{templateId}/versions/{templateVersionId}",
            async (
                string organizationId,
                string templateId,
                string templateVersionId,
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
            Org + "/templates/{templateId}/versions/{templateVersionId}/content",
            async (
                string organizationId,
                string templateId,
                string templateVersionId,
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
                        organizationId,
                        templateId,
                        templateVersionId,
                        content,
                    });
                }).ConfigureAwait(false);
            });

        app.MapPut(
            Org + "/templates/{templateId}/versions/{templateVersionId}/content",
            async (
                string organizationId,
                string templateId,
                string templateVersionId,
                OrganizationTemplateContent content,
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

                    var result = await transactions.RunAsync(
                            ct => templates.UpdateDraftContentAsync(
                                new OrganizationTemplateDraftUpdate(
                                    templateVersionId,
                                    content,
                                    principalId),
                                ct),
                            (updated, _) =>
                            {
                                RecordTemplateEvent(
                                    context,
                                    audit,
                                    "organization.template.draft_content_updated",
                                    "update_content",
                                    "organization_template_version",
                                    updated.TemplateVersionId,
                                    new
                                    {
                                        organizationId,
                                        templateId,
                                        templateVersionId = updated.TemplateVersionId,
                                        outcome = "success",
                                    },
                                    organizationId);
                                return Task.CompletedTask;
                            },
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Ok(VersionDto(result));
                }).ConfigureAwait(false);
            });

        app.MapPost(
            Org + "/templates/{templateId}/versions/{templateVersionId}/draft",
            async (
                string organizationId,
                string templateId,
                string templateVersionId,
                OrganizationTemplateDraftCopyRequest request,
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
                    var source = await FindVersionAsync(
                            templates,
                            templateId,
                            templateVersionId,
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    if (source is null)
                    {
                        return VersionNotFound(templateVersionId);
                    }

                    var result = await transactions.RunAsync(
                            ct => templates.CreateDraftFromPublishedAsync(
                                new OrganizationTemplateDraftFromPublished(
                                    templateVersionId,
                                    request.Changelog,
                                    principalId),
                                ct),
                            (version, _) =>
                            {
                                RecordTemplateEvent(
                                    context,
                                    audit,
                                    OrganizationTemplateEventTypes.VersionCreated,
                                    "create_draft",
                                    "organization_template_version",
                                    version.TemplateVersionId,
                                    new
                                    {
                                        organizationId,
                                        templateId,
                                        templateVersionId = version.TemplateVersionId,
                                        sourceVersionId = templateVersionId,
                                        versionNo = version.VersionNo,
                                        outcome = "success",
                                    },
                                    organizationId);
                                return Task.CompletedTask;
                            },
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Created(
                        $"/api/organizations/{organizationId}/templates/{templateId}/versions/{result.TemplateVersionId}",
                        VersionDto(result));
                }).ConfigureAwait(false);
            });

        app.MapPost(
            Org + "/templates/{templateId}/versions/{templateVersionId}/publish",
            async (
                string organizationId,
                string templateId,
                string templateVersionId,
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
                    var draft = await FindVersionAsync(
                            templates,
                            templateId,
                            templateVersionId,
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    if (draft is null)
                    {
                        return VersionNotFound(templateVersionId);
                    }

                    var result = await transactions.RunAsync(
                            ct => templates.PublishVersionAsync(
                                new OrganizationTemplatePublish(templateVersionId, principalId),
                                ct),
                            (version, _) =>
                            {
                                RecordTemplateEvent(
                                    context,
                                    audit,
                                    OrganizationTemplateEventTypes.VersionPublished,
                                    "publish",
                                    "organization_template_version",
                                    version.TemplateVersionId,
                                    new
                                    {
                                        organizationId,
                                        templateId,
                                        templateVersionId = version.TemplateVersionId,
                                        versionNo = version.VersionNo,
                                        contentHash = version.ContentHash,
                                        outcome = "success",
                                    },
                                    organizationId);
                                return Task.CompletedTask;
                            },
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Ok(VersionDto(result));
                }).ConfigureAwait(false);
            });

        app.MapDelete(
            Org + "/templates/{templateId}/versions/{templateVersionId}",
            async (
                string organizationId,
                string templateId,
                string templateVersionId,
                int? expectedRowVersion,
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

                if (RequireRowVersion(expectedRowVersion) is { } rowError)
                {
                    return rowError;
                }

                Scope(organizationDb, organizationId);
                var principalId = PrincipalId(context);
                return await ExecuteAsync(async () =>
                {
                    var draft = await FindVersionAsync(
                            templates,
                            templateId,
                            templateVersionId,
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    if (draft is null)
                    {
                        return VersionNotFound(templateVersionId);
                    }

                    await transactions.RunAsync(
                            async ct =>
                            {
                                await templates
                                    .DeleteDraftVersionAsync(
                                        new OrganizationTemplateVersionDelete(
                                            templateVersionId,
                                            expectedRowVersion!.Value,
                                            principalId),
                                        ct)
                                    .ConfigureAwait(false);
                                return true;
                            },
                            (_, _) =>
                            {
                                RecordTemplateEvent(
                                    context,
                                    audit,
                                    OrganizationTemplateEventTypes.VersionDeleted,
                                    "delete_draft",
                                    "organization_template_version",
                                    templateVersionId,
                                    new
                                    {
                                        organizationId,
                                        templateId,
                                        templateVersionId,
                                        outcome = "success",
                                    },
                                    organizationId);
                                return Task.CompletedTask;
                            },
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.NoContent();
                }).ConfigureAwait(false);
            });

        app.MapGet(
            Org + "/templates/{templateId}/versions/{templateVersionId}/export",
            async (
                string organizationId,
                string templateId,
                string templateVersionId,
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
