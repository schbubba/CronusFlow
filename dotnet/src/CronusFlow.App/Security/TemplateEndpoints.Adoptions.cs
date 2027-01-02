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

    private static void MapAdoptions(
        WebApplication app,
        RbacService rbac,
        AuditTrail? audit)
    {
        app.MapGet(
            Org + "/template-adoptions",
            async (
                string organizationId,
                HttpContext context,
                IOrganizationTemplateAdoptionService adoptions,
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
                    var rows = await adoptions
                        .ListAdoptionsAsync(organizationId, context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Ok(new
                    {
                        organizationId,
                        adoptions = rows.Select(AdoptionDto).ToArray(),
                    });
                }).ConfigureAwait(false);
            });

        app.MapPost(
            Org + "/template-adoptions",
            async (
                string organizationId,
                OrganizationTemplateAdoptionCreateRequest request,
                HttpContext context,
                IOrganizationTemplateAdoptionService adoptions,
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
                            ct => adoptions.AdoptAsync(
                                new TemplateAdoptionCreate(
                                    organizationId,
                                    request.TemplateVersionId ?? string.Empty,
                                    principalId),
                                ct),
                            (adoption, _) =>
                            {
                                RecordTemplateEvent(
                                    context,
                                    audit,
                                    OrganizationTemplateEventTypes.AdoptionCreated,
                                    "adopt",
                                    "template_adoption",
                                    adoption.AdoptionId,
                                    new
                                    {
                                        organizationId,
                                        adoptionId = adoption.AdoptionId,
                                        templateVersionId = adoption.TemplateVersionId,
                                        outcome = "success",
                                    },
                                    organizationId);
                                return Task.CompletedTask;
                            },
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Created(
                        $"/api/organizations/{organizationId}/template-adoptions/{result.AdoptionId}",
                        AdoptionDto(result));
                }).ConfigureAwait(false);
            });

        app.MapPost(
            Org + "/template-adoptions/{adoptionId}/withdraw",
            async (
                string organizationId,
                string adoptionId,
                OrganizationTemplateRowVersionRequest request,
                HttpContext context,
                IOrganizationTemplateAdoptionService adoptions,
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

                if (RequireRowVersion(request.ExpectedRowVersion) is { } rowError)
                {
                    return rowError;
                }

                Scope(organizationDb, organizationId);
                var principalId = PrincipalId(context);
                return await ExecuteAsync(async () =>
                {
                    var result = await transactions.RunAsync(
                            ct => adoptions.WithdrawAdoptionAsync(
                                new TemplateAdoptionWithdraw(
                                    organizationId,
                                    adoptionId,
                                    request.ExpectedRowVersion!.Value,
                                    principalId),
                                ct),
                            (adoption, _) =>
                            {
                                RecordTemplateEvent(
                                    context,
                                    audit,
                                    OrganizationTemplateEventTypes.AdoptionWithdrawn,
                                    "withdraw",
                                    "template_adoption",
                                    adoption.AdoptionId,
                                    new
                                    {
                                        organizationId,
                                        adoptionId = adoption.AdoptionId,
                                        outcome = "success",
                                    },
                                    organizationId);
                                return Task.CompletedTask;
                            },
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Ok(AdoptionDto(result));
                }).ConfigureAwait(false);
            });
    }
}
