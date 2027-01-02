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

    private static void MapInstantiation(
        WebApplication app,
        RbacService rbac,
        AuditTrail? audit)
    {
        app.MapPost(
            Org + "/templates/{templateId}/instantiate/preview",
            async (
                string organizationId,
                string templateId,
                OrganizationTemplateInstantiateRequest request,
                HttpContext context,
                IOrganizationTemplateService templates,
                IOrganizationTemplateInstantiationService instantiation,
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

                if (!TryRequiredDate(
                        request.EffectiveFrom,
                        "effectiveFrom",
                        out var effectiveFrom,
                        out var dateError))
                {
                    return dateError!;
                }

                Scope(organizationDb, organizationId);
                var principalId = PrincipalId(context);
                return await ExecuteAsync(async () =>
                {
                    var versionId = request.TemplateVersionId ?? string.Empty;
                    var version = await FindVersionAsync(
                            templates,
                            templateId,
                            versionId,
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    if (version is null)
                    {
                        return VersionNotFound(versionId);
                    }

                    var preview = await transactions.RunAsync(
                            ct => instantiation.PreviewAsync(
                                new TemplateInstantiationRequest(
                                    organizationId,
                                    versionId,
                                    request.AdoptionId,
                                    request.Mode ?? OrganizationTemplateInstantiationModes.Initial,
                                    effectiveFrom,
                                    principalId),
                                ct),
                            (result, _) =>
                            {
                                RecordTemplateEvent(
                                    context,
                                    audit,
                                    OrganizationTemplateEventTypes.InstantiationPreviewed,
                                    "preview_instantiation",
                                    "template_instantiation",
                                    result.InstantiationId,
                                    new
                                    {
                                        organizationId,
                                        templateId,
                                        templateVersionId = versionId,
                                        instantiationId = result.InstantiationId,
                                        conflicts = result.Conflicts.Count,
                                        outcome = "success",
                                    },
                                    organizationId);
                                return Task.CompletedTask;
                            },
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Ok(preview);
                }).ConfigureAwait(false);
            });

        app.MapPost(
            Org + "/templates/{templateId}/instantiate/apply",
            async (
                string organizationId,
                string templateId,
                OrganizationTemplateInstantiateRequest request,
                HttpContext context,
                IOrganizationTemplateService templates,
                IOrganizationTemplateInstantiationService instantiation,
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

                if (!TryRequiredDate(
                        request.EffectiveFrom,
                        "effectiveFrom",
                        out var effectiveFrom,
                        out var dateError))
                {
                    return dateError!;
                }

                Scope(organizationDb, organizationId);
                var principalId = PrincipalId(context);
                return await ExecuteAsync(async () =>
                {
                    var versionId = request.TemplateVersionId ?? string.Empty;
                    var version = await FindVersionAsync(
                            templates,
                            templateId,
                            versionId,
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    if (version is null)
                    {
                        return VersionNotFound(versionId);
                    }

                    var result = await instantiation
                        .ApplyAsync(
                            new TemplateInstantiationRequest(
                                organizationId,
                                versionId,
                                request.AdoptionId,
                                request.Mode ?? OrganizationTemplateInstantiationModes.Initial,
                                effectiveFrom,
                                principalId),
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    RecordTemplateEvent(
                        context,
                        audit,
                        OrganizationTemplateEventTypes.InstantiationApplied,
                        "apply_instantiation",
                        "template_instantiation",
                        result.Instantiation.InstantiationId,
                        new
                        {
                            organizationId,
                            templateId,
                            templateVersionId = versionId,
                            instantiationId = result.Instantiation.InstantiationId,
                            created = result.Created.Count,
                            outcome = "success",
                        },
                        organizationId);
                    return Results.Ok(result);
                }).ConfigureAwait(false);
            });
    }
}
