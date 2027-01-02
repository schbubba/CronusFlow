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

    private static void MapProposals(
        WebApplication app,
        RbacService rbac,
        AuditTrail? audit)
    {
        app.MapGet(
            Org + "/template-update-proposals",
            async (
                string organizationId,
                HttpContext context,
                IOrganizationTemplateAdoptionService proposals,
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
                    var rows = await proposals
                        .ListProposalsAsync(organizationId, context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Ok(new
                    {
                        organizationId,
                        proposals = rows.Select(ProposalDto).ToArray(),
                    });
                }).ConfigureAwait(false);
            });

        app.MapGet(
            Org + "/template-update-proposals/{proposalId}",
            async (
                string organizationId,
                string proposalId,
                HttpContext context,
                IOrganizationTemplateAdoptionService proposals,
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
                    var proposal = await proposals
                        .GetProposalAsync(
                            organizationId,
                            proposalId,
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return proposal is null
                        ? Results.Json(
                            new
                            {
                                error = $"Template update proposal '{proposalId}' was not found.",
                                code = OrganizationTemplateErrorCodes.NotFound,
                            },
                            statusCode: StatusCodes.Status404NotFound)
                        : Results.Ok(ProposalDto(proposal));
                }).ConfigureAwait(false);
            });

        app.MapPost(
            Org + "/template-update-proposals",
            async (
                string organizationId,
                OrganizationTemplateProposalCreateRequest request,
                HttpContext context,
                IOrganizationTemplateAdoptionService proposals,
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
                            ct => proposals.CreateProposalAsync(
                                new TemplateUpdateProposalCreate(
                                    organizationId,
                                    request.AdoptionId ?? string.Empty,
                                    request.ToVersionId ?? string.Empty,
                                    principalId),
                                ct),
                            (proposal, _) =>
                            {
                                RecordTemplateEvent(
                                    context,
                                    audit,
                                    OrganizationTemplateEventTypes.ProposalCreated,
                                    "create_proposal",
                                    "template_update_proposal",
                                    proposal.ProposalId,
                                    new
                                    {
                                        organizationId,
                                        proposalId = proposal.ProposalId,
                                        adoptionId = proposal.AdoptionId,
                                        outcome = "success",
                                    },
                                    organizationId);
                                return Task.CompletedTask;
                            },
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Created(
                        $"/api/organizations/{organizationId}/template-update-proposals/{result.ProposalId}",
                        ProposalDto(result));
                }).ConfigureAwait(false);
            });

        app.MapPost(
            Org + "/template-update-proposals/{proposalId}/preview",
            async (
                string organizationId,
                string proposalId,
                HttpContext context,
                IOrganizationTemplateAdoptionService proposals,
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
                return await ExecuteAsync(async () =>
                {
                    var preview = await transactions.RunAsync(
                            ct => proposals.PreviewProposalAsync(
                                organizationId,
                                proposalId,
                                ct),
                            (result, _) =>
                            {
                                RecordTemplateEvent(
                                    context,
                                    audit,
                                    OrganizationTemplateEventTypes.ProposalPreviewed,
                                    "preview_proposal",
                                    "template_update_proposal",
                                    result.Proposal.ProposalId,
                                    new
                                    {
                                        organizationId,
                                        proposalId = result.Proposal.ProposalId,
                                        changes = result.Diff.Count,
                                        outcome = "success",
                                    },
                                    organizationId);
                                return Task.CompletedTask;
                            },
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Ok(new
                    {
                        proposal = ProposalDto(preview.Proposal),
                        diff = preview.Diff.Select(item => new
                        {
                            kind = item.Kind,
                            elementKey = item.ElementKey,
                            change = item.Change,
                            field = item.Field,
                            before = item.Before,
                            after = item.After,
                        }).ToArray(),
                    });
                }).ConfigureAwait(false);
            });

        app.MapPost(
            Org + "/template-update-proposals/{proposalId}/approve",
            async (
                string organizationId,
                string proposalId,
                OrganizationTemplateRowVersionRequest request,
                HttpContext context,
                IOrganizationTemplateAdoptionService proposals,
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
                            ct => proposals.ApproveProposalAsync(
                                new TemplateUpdateProposalDecision(
                                    organizationId,
                                    proposalId,
                                    request.ExpectedRowVersion!.Value,
                                    principalId),
                                ct),
                            (proposal, _) =>
                            {
                                RecordTemplateEvent(
                                    context,
                                    audit,
                                    OrganizationTemplateEventTypes.ProposalApproved,
                                    "approve_proposal",
                                    "template_update_proposal",
                                    proposal.ProposalId,
                                    new
                                    {
                                        organizationId,
                                        proposalId = proposal.ProposalId,
                                        outcome = "success",
                                    },
                                    organizationId);
                                return Task.CompletedTask;
                            },
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Ok(ProposalDto(result));
                }).ConfigureAwait(false);
            });

        app.MapPost(
            Org + "/template-update-proposals/{proposalId}/apply",
            async (
                string organizationId,
                string proposalId,
                OrganizationTemplateRowVersionRequest request,
                HttpContext context,
                IOrganizationTemplateAdoptionService proposals,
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
                    var result = await proposals
                        .ApplyProposalAsync(
                            new TemplateUpdateProposalDecision(
                                organizationId,
                                proposalId,
                                request.ExpectedRowVersion!.Value,
                                principalId),
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    RecordTemplateEvent(
                        context,
                        audit,
                        OrganizationTemplateEventTypes.ProposalApplied,
                        "apply_proposal",
                        "template_update_proposal",
                        result.Proposal.ProposalId,
                        new
                        {
                            organizationId,
                            proposalId = result.Proposal.ProposalId,
                            instantiationId = result.Instantiation.Instantiation.InstantiationId,
                            applied = result.AppliedDiff.Count,
                            outcome = "success",
                        },
                        organizationId);
                    return Results.Ok(new
                    {
                        proposal = ProposalDto(result.Proposal),
                        instantiation = result.Instantiation,
                        appliedDiff = result.AppliedDiff.Select(item => new
                        {
                            kind = item.Kind,
                            elementKey = item.ElementKey,
                            change = item.Change,
                            field = item.Field,
                            before = item.Before,
                            after = item.After,
                        }).ToArray(),
                    });
                }).ConfigureAwait(false);
            });
    }
}
