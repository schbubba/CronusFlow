using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using CronusFlow.App.Audit;
using CronusFlow.Data;
using CronusFlow.Organization;
using CronusFlow.Organization.Data;

using static CronusFlow.App.Security.OrganizationEndpointSupport;

namespace CronusFlow.App.Security;

internal static partial class GovernanceEndpoints
{
    private static void MapResponsibilities(
        WebApplication app,
        RbacService rbac,
        AuditTrail? audit)
    {
        app.MapGet(
            Org + "/responsibilities",
            async (
                string organizationId,
                bool? includeArchived,
                HttpContext context,
                IOrganizationGovernanceService governance,
                OrganizationDbContext organizationDb) =>
            {
                if (Require(
                        context,
                        rbac,
                        organizationId,
                        RbacPermissions.OrganizationStructureRead) is { } failure)
                {
                    return failure;
                }

                Scope(organizationDb, organizationId);
                return await ExecuteAsync(async () =>
                {
                    var rows = await governance.ListResponsibilitiesAsync(
                            organizationId,
                            includeArchived ?? false,
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Ok(new
                    {
                        organizationId,
                        responsibilities = rows.Select(ResponsibilityDto).ToArray(),
                    });
                }).ConfigureAwait(false);
            });

        app.MapPost(
            Org + "/responsibilities",
            async (
                string organizationId,
                GovernanceResponsibilityCreateRequest request,
                HttpContext context,
                IOrganizationGovernanceService governance,
                IOrganizationStructureTransactionRunner transactions,
                OrganizationDbContext organizationDb) =>
            {
                if (Require(
                        context,
                        rbac,
                        organizationId,
                        RbacPermissions.GovernanceManage,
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
                            ct => governance.CreateResponsibilityAsync(
                                new ResponsibilityDefinitionCreate(
                                    organizationId,
                                    request.Code ?? string.Empty,
                                    request.Title ?? string.Empty,
                                    request.Description,
                                    request.Category ?? string.Empty,
                                    principalId),
                                ct),
                            (change, _) =>
                            {
                                RecordGovernanceEvent(context, audit, change.Event);
                                return Task.CompletedTask;
                            },
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Created(
                        $"{Org.Replace("{organizationId}", organizationId)}/responsibilities/{result.Record.ResponsibilityId}",
                        ResponsibilityDto(result.Record));
                }).ConfigureAwait(false);
            });

        app.MapGet(
            Org + "/responsibilities/{responsibilityId}",
            async (
                string organizationId,
                string responsibilityId,
                HttpContext context,
                IOrganizationGovernanceService governance,
                OrganizationDbContext organizationDb) =>
            {
                if (Require(
                        context,
                        rbac,
                        organizationId,
                        RbacPermissions.OrganizationStructureRead) is { } failure)
                {
                    return failure;
                }

                Scope(organizationDb, organizationId);
                return await ExecuteAsync(async () =>
                {
                    var row = await governance.GetResponsibilityAsync(
                            organizationId,
                            responsibilityId,
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return row is null
                        ? NotFound("responsibility", responsibilityId)
                        : Results.Ok(ResponsibilityDto(row));
                }).ConfigureAwait(false);
            });

        app.MapPost(
            Org + "/responsibilities/{responsibilityId}/archive",
            async (
                string organizationId,
                string responsibilityId,
                GovernanceArchiveRequest request,
                HttpContext context,
                IOrganizationGovernanceService governance,
                IOrganizationStructureTransactionRunner transactions,
                OrganizationDbContext organizationDb) =>
            {
                if (Require(
                        context,
                        rbac,
                        organizationId,
                        RbacPermissions.GovernanceManage,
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
                            ct => governance.ArchiveResponsibilityAsync(
                                new GovernanceDefinitionArchive(
                                    organizationId,
                                    responsibilityId,
                                    request.ExpectedRowVersion!.Value,
                                    principalId),
                                ct),
                            (change, _) =>
                            {
                                RecordGovernanceEvent(context, audit, change.Event);
                                return Task.CompletedTask;
                            },
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Ok(ResponsibilityDto(result.Record));
                }).ConfigureAwait(false);
            });

        app.MapGet(
            Org + "/responsibility-assignments",
            async (
                string organizationId,
                string? targetKind,
                string? targetId,
                bool? includeEnded,
                HttpContext context,
                IOrganizationGovernanceService governance,
                OrganizationDbContext organizationDb) =>
            {
                if (Require(
                        context,
                        rbac,
                        organizationId,
                        RbacPermissions.OrganizationStructureRead) is { } failure)
                {
                    return failure;
                }

                Scope(organizationDb, organizationId);
                return await ExecuteAsync(async () =>
                {
                    var rows = await governance.ListResponsibilityAssignmentsAsync(
                            organizationId,
                            targetKind,
                            targetId,
                            includeEnded ?? false,
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Ok(new
                    {
                        organizationId,
                        assignments = rows
                            .Select(ResponsibilityAssignmentDto)
                            .ToArray(),
                    });
                }).ConfigureAwait(false);
            });

        app.MapPost(
            Org + "/responsibility-assignments",
            async (
                string organizationId,
                GovernanceResponsibilityAssignmentCreateRequest request,
                HttpContext context,
                IOrganizationGovernanceService governance,
                IOrganizationStructureTransactionRunner transactions,
                OrganizationDbContext organizationDb) =>
            {
                if (Require(
                        context,
                        rbac,
                        organizationId,
                        RbacPermissions.GovernanceManage,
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

                if (!TryOptionalDate(
                        request.EffectiveTo,
                        "effectiveTo",
                        out var effectiveTo,
                        out var endError))
                {
                    return endError!;
                }

                Scope(organizationDb, organizationId);
                var principalId = PrincipalId(context);
                return await ExecuteAsync(async () =>
                {
                    var result = await transactions.RunAsync(
                            ct => governance.CreateResponsibilityAssignmentAsync(
                                new ResponsibilityAssignmentCreate(
                                    organizationId,
                                    request.ResponsibilityId ?? string.Empty,
                                    request.TargetKind ?? string.Empty,
                                    request.OrgRoleId,
                                    request.ScopeUnitId,
                                    request.PositionId,
                                    request.HumanMemberId,
                                    request.AgentId,
                                    effectiveFrom,
                                    effectiveTo,
                                    request.Source ?? ResponsibilitySources.Direct,
                                    principalId),
                                ct),
                            (change, _) =>
                            {
                                RecordGovernanceEvent(context, audit, change.Event);
                                return Task.CompletedTask;
                            },
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Created(
                        $"{Org.Replace("{organizationId}", organizationId)}/responsibility-assignments/{result.Record.AssignmentId}",
                        ResponsibilityAssignmentDto(result.Record));
                }).ConfigureAwait(false);
            });

        app.MapGet(
            Org + "/responsibility-assignments/{assignmentId}",
            async (
                string organizationId,
                string assignmentId,
                HttpContext context,
                IOrganizationGovernanceService governance,
                OrganizationDbContext organizationDb) =>
            {
                if (Require(
                        context,
                        rbac,
                        organizationId,
                        RbacPermissions.OrganizationStructureRead) is { } failure)
                {
                    return failure;
                }

                Scope(organizationDb, organizationId);
                return await ExecuteAsync(async () =>
                {
                    var row = await governance.GetResponsibilityAssignmentAsync(
                            organizationId,
                            assignmentId,
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return row is null
                        ? NotFound("responsibility assignment", assignmentId)
                        : Results.Ok(ResponsibilityAssignmentDto(row));
                }).ConfigureAwait(false);
            });

        app.MapPost(
            Org + "/responsibility-assignments/{assignmentId}/end",
            async (
                string organizationId,
                string assignmentId,
                GovernanceResponsibilityAssignmentEndRequest request,
                HttpContext context,
                IOrganizationGovernanceService governance,
                IOrganizationStructureTransactionRunner transactions,
                OrganizationDbContext organizationDb) =>
            {
                if (Require(
                        context,
                        rbac,
                        organizationId,
                        RbacPermissions.GovernanceManage,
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

                if (!TryRequiredDate(
                        request.EffectiveTo,
                        "effectiveTo",
                        out var effectiveTo,
                        out var dateError))
                {
                    return dateError!;
                }

                Scope(organizationDb, organizationId);
                var principalId = PrincipalId(context);
                return await ExecuteAsync(async () =>
                {
                    var result = await transactions.RunAsync(
                            ct => governance.EndResponsibilityAssignmentAsync(
                                new ResponsibilityAssignmentEnd(
                                    organizationId,
                                    assignmentId,
                                    effectiveTo,
                                    request.ExpectedRowVersion!.Value,
                                    principalId),
                                ct),
                            (change, _) =>
                            {
                                RecordGovernanceEvent(context, audit, change.Event);
                                return Task.CompletedTask;
                            },
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Ok(ResponsibilityAssignmentDto(result.Record));
                }).ConfigureAwait(false);
            });
    }
}
