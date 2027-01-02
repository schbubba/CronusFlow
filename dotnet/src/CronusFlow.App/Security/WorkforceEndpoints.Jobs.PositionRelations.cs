using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using CronusFlow.App.Audit;
using CronusFlow.App.Workforce;
using CronusFlow.Data;
using CronusFlow.Workforce;
using CronusFlow.Workforce.Data;

using static CronusFlow.App.Security.OrganizationEndpointSupport;

namespace CronusFlow.App.Security;

internal static partial class WorkforceEndpoints
{
    private static void MapPositionRelations(
        WebApplication app,
        RbacService rbac,
        AuditTrail? audit)
    {
        app.MapGet(
            Org + "/workforce/positions/{positionId}/responsibilities",
            async (
                string organizationId,
                string positionId,
                HttpContext context,
                IWorkforcePositionService positions,
                WorkforceDbContext workforceDb) =>
            {
                if (Require(
                        context,
                        rbac,
                        organizationId,
                        RbacPermissions.WorkforceRead) is { } failure)
                {
                    return failure;
                }

                ScopeWorkforce(workforceDb, organizationId);
                return await ExecuteAsync(async () =>
                {
                    var rows = await positions.ListResponsibilitiesAsync(
                            organizationId,
                            positionId,
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Ok(new
                    {
                        organizationId,
                        positionId,
                        responsibilities = rows.Select(PositionResponsibilityDto).ToArray(),
                    });
                }).ConfigureAwait(false);
            });

        app.MapPost(
            Org + "/workforce/positions/{positionId}/responsibilities",
            async (
                string organizationId,
                string positionId,
                WorkforcePositionResponsibilityCreateRequest request,
                HttpContext context,
                IWorkforcePositionService positions,
                WorkforceTransactionRunner transactions,
                WorkforceDbContext workforceDb) =>
            {
                if (Require(
                        context,
                        rbac,
                        organizationId,
                        RbacPermissions.WorkforceManage,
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

                ScopeWorkforce(workforceDb, organizationId);
                var principalId = PrincipalId(context);
                return await ExecuteAsync(async () =>
                {
                    var result = await transactions.RunAsync(
                            ct => positions.AddResponsibilityAsync(
                                new PositionResponsibilityCreate(
                                    organizationId,
                                    positionId,
                                    request.ResponsibilityId ?? string.Empty,
                                    request.Weight,
                                    effectiveFrom,
                                    effectiveTo,
                                    principalId),
                                ct),
                            (change, _) =>
                            {
                                RecordWorkforceEvent(context, audit, change.Event);
                                return Task.CompletedTask;
                            },
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Created(
                        $"{Org.Replace("{organizationId}", organizationId)}/workforce/positions/{positionId}/responsibilities/{result.Record.PositionResponsibilityId}",
                        PositionResponsibilityDto(result.Record));
                }).ConfigureAwait(false);
            });

        app.MapPost(
            Org + "/workforce/positions/{positionId}/responsibilities/{positionResponsibilityId}/end",
            async (
                string organizationId,
                string positionId,
                string positionResponsibilityId,
                WorkforcePositionResponsibilityEndRequest request,
                HttpContext context,
                IWorkforcePositionService positions,
                WorkforceTransactionRunner transactions,
                WorkforceDbContext workforceDb) =>
            {
                if (Require(
                        context,
                        rbac,
                        organizationId,
                        RbacPermissions.WorkforceManage,
                        humanOnly: true) is { } failure)
                {
                    return failure;
                }

                if (RequireAudit(audit) is { } unavailable)
                {
                    return unavailable;
                }

                if (!TryRequiredDate(
                        request.EffectiveTo,
                        "effectiveTo",
                        out var effectiveTo,
                        out var dateError))
                {
                    return dateError!;
                }

                ScopeWorkforce(workforceDb, organizationId);
                var principalId = PrincipalId(context);
                return await ExecuteAsync(async () =>
                {
                    var result = await transactions.RunAsync(
                            ct => positions.EndResponsibilityAsync(
                                new PositionResponsibilityEnd(
                                    organizationId,
                                    positionResponsibilityId,
                                    effectiveTo,
                                    principalId),
                                ct),
                            (change, _) =>
                            {
                                RecordWorkforceEvent(context, audit, change.Event);
                                return Task.CompletedTask;
                            },
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Ok(PositionResponsibilityDto(result.Record));
                }).ConfigureAwait(false);
            });

        app.MapGet(
            Org + "/workforce/positions/{positionId}/reporting-relationships",
            async (
                string organizationId,
                string positionId,
                HttpContext context,
                IWorkforcePositionService positions,
                WorkforceDbContext workforceDb) =>
            {
                if (Require(
                        context,
                        rbac,
                        organizationId,
                        RbacPermissions.WorkforceRead) is { } failure)
                {
                    return failure;
                }

                ScopeWorkforce(workforceDb, organizationId);
                return await ExecuteAsync(async () =>
                {
                    var rows = await positions.ListReportingRelationshipsAsync(
                            organizationId,
                            positionId,
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Ok(new
                    {
                        organizationId,
                        positionId,
                        reportingRelationships = rows
                            .Select(PositionReportingDto)
                            .ToArray(),
                    });
                }).ConfigureAwait(false);
            });

        app.MapPost(
            Org + "/workforce/positions/{positionId}/reporting-relationships",
            async (
                string organizationId,
                string positionId,
                WorkforcePositionReportingCreateRequest request,
                HttpContext context,
                IWorkforcePositionService positions,
                WorkforceTransactionRunner transactions,
                WorkforceDbContext workforceDb) =>
            {
                if (Require(
                        context,
                        rbac,
                        organizationId,
                        RbacPermissions.WorkforceManage,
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

                ScopeWorkforce(workforceDb, organizationId);
                var principalId = PrincipalId(context);
                return await ExecuteAsync(async () =>
                {
                    var result = await transactions.RunAsync(
                            ct => positions.AddReportingRelationshipAsync(
                                new PositionReportingCreate(
                                    organizationId,
                                    positionId,
                                    request.ReportsToPositionId ?? string.Empty,
                                    request.RelationshipType
                                        ?? PositionReportingRelationshipTypes.Administrative,
                                    effectiveFrom,
                                    effectiveTo,
                                    principalId),
                                ct),
                            (change, _) =>
                            {
                                RecordWorkforceEvent(context, audit, change.Event);
                                return Task.CompletedTask;
                            },
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Created(
                        $"{Org.Replace("{organizationId}", organizationId)}/workforce/positions/{positionId}/reporting-relationships/{result.Record.PositionReportingId}",
                        PositionReportingDto(result.Record));
                }).ConfigureAwait(false);
            });

        app.MapPost(
            Org + "/workforce/positions/{positionId}/reporting-relationships/{positionReportingId}/end",
            async (
                string organizationId,
                string positionId,
                string positionReportingId,
                WorkforcePositionReportingEndRequest request,
                HttpContext context,
                IWorkforcePositionService positions,
                WorkforceTransactionRunner transactions,
                WorkforceDbContext workforceDb) =>
            {
                if (Require(
                        context,
                        rbac,
                        organizationId,
                        RbacPermissions.WorkforceManage,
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

                ScopeWorkforce(workforceDb, organizationId);
                var principalId = PrincipalId(context);
                return await ExecuteAsync(async () =>
                {
                    var result = await transactions.RunAsync(
                            ct => positions.EndReportingRelationshipAsync(
                                new PositionReportingEnd(
                                    organizationId,
                                    positionReportingId,
                                    effectiveTo,
                                    request.ExpectedRowVersion!.Value,
                                    principalId),
                                ct),
                            (change, _) =>
                            {
                                RecordWorkforceEvent(context, audit, change.Event);
                                return Task.CompletedTask;
                            },
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Ok(PositionReportingDto(result.Record));
                }).ConfigureAwait(false);
            });

        app.MapGet(
            Org + "/workforce/positions/{positionId}/vacancy",
            async (
                string organizationId,
                string positionId,
                string? asOf,
                HttpContext context,
                IWorkforcePositionAssignmentService assignments,
                WorkforceDbContext workforceDb) =>
            {
                if (Require(
                        context,
                        rbac,
                        organizationId,
                        RbacPermissions.WorkforceRead) is { } failure)
                {
                    return failure;
                }

                if (!TryOptionalDate(asOf, "asOf", out var asOfDate, out var dateError))
                {
                    return dateError!;
                }

                var date = asOfDate ?? DateOnly.FromDateTime(DateTime.UtcNow);
                ScopeWorkforce(workforceDb, organizationId);
                return await ExecuteAsync(async () =>
                {
                    var row = await assignments.GetVacancyAsync(
                            organizationId,
                            positionId,
                            date,
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return row is null
                        ? Results.NotFound(new
                        {
                            error = $"Position '{positionId}' was not found.",
                            code = WorkforceErrorCodes.NotFound,
                        })
                        : Results.Ok(VacancyDto(row));
                }).ConfigureAwait(false);
            });
    }
}
