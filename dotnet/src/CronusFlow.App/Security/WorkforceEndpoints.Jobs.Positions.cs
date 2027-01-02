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
    private static void MapPositions(
        WebApplication app,
        RbacService rbac,
        AuditTrail? audit)
    {
        app.MapGet(
            Org + "/workforce/positions",
            async (
                string organizationId,
                bool? includeClosed,
                string? unitId,
                string? asOf,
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

                if (!TryOptionalDate(asOf, "asOf", out var asOfDate, out var dateError))
                {
                    return dateError!;
                }

                ScopeWorkforce(workforceDb, organizationId);
                return await ExecuteAsync(async () =>
                {
                    var rows = await positions.ListPositionsAsync(
                            organizationId,
                            includeClosed ?? false,
                            unitId,
                            asOfDate,
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Ok(new
                    {
                        organizationId,
                        positions = rows.Select(PositionDto).ToArray(),
                    });
                }).ConfigureAwait(false);
            });

        app.MapPost(
            Org + "/workforce/positions",
            async (
                string organizationId,
                WorkforcePositionCreateRequest request,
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
                            ct => positions.CreatePositionAsync(
                                new PositionCreate(
                                    organizationId,
                                    request.UnitId ?? string.Empty,
                                    request.JobDefinitionId ?? string.Empty,
                                    request.JobVersionId ?? string.Empty,
                                    request.Code ?? string.Empty,
                                    request.TitleOverride,
                                    request.LevelOverride,
                                    request.Headcount ?? 1,
                                    request.EngagementTypesAllowed,
                                    request.Status ?? PositionStatuses.Active,
                                    effectiveFrom,
                                    effectiveTo,
                                    request.SourceTemplateVersionId,
                                    request.SourceTemplateElementKey,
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
                        $"{Org.Replace("{organizationId}", organizationId)}/workforce/positions/{result.Record.PositionId}",
                        PositionDto(result.Record));
                }).ConfigureAwait(false);
            });

        app.MapGet(
            Org + "/workforce/positions/vacancies",
            async (
                string organizationId,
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
                    var rows = await assignments.ListVacanciesAsync(
                            organizationId,
                            date,
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Ok(new
                    {
                        organizationId,
                        asOf = date,
                        vacancies = rows.Select(VacancyDto).ToArray(),
                    });
                }).ConfigureAwait(false);
            });

        app.MapGet(
            Org + "/workforce/positions/{positionId}",
            async (
                string organizationId,
                string positionId,
                string? asOf,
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

                if (!TryOptionalDate(asOf, "asOf", out var asOfDate, out var dateError))
                {
                    return dateError!;
                }

                ScopeWorkforce(workforceDb, organizationId);
                return await ExecuteAsync(async () =>
                {
                    PositionRecord? row;
                    if (asOfDate is { } date)
                    {
                        var rows = await positions.ListPositionsAsync(
                                organizationId,
                                includeClosed: true,
                                unitId: null,
                                asOf: date,
                                context.RequestAborted)
                            .ConfigureAwait(false);
                        row = rows.FirstOrDefault(item => item.PositionId == positionId);
                    }
                    else
                    {
                        row = await positions.GetPositionAsync(
                                organizationId,
                                positionId,
                                context.RequestAborted)
                            .ConfigureAwait(false);
                    }

                    return row is null
                        ? Results.NotFound(new
                        {
                            error = $"Position '{positionId}' was not found.",
                            code = WorkforceErrorCodes.NotFound,
                        })
                        : Results.Ok(PositionDto(row));
                }).ConfigureAwait(false);
            });

        app.MapGet(
            Org + "/workforce/positions/{positionId}/history",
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
                    var all = await positions.ListPositionsAsync(
                            organizationId,
                            includeClosed: true,
                            unitId: null,
                            asOf: null,
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    var target = all.FirstOrDefault(item => item.PositionId == positionId);
                    if (target is null)
                    {
                        return Results.NotFound(new
                        {
                            error = $"Position '{positionId}' was not found.",
                            code = WorkforceErrorCodes.NotFound,
                        });
                    }

                    var byId = all.ToDictionary(item => item.PositionId, StringComparer.Ordinal);
                    var chain = new List<PositionRecord>();
                    var current = target;
                    var visited = new HashSet<string>(StringComparer.Ordinal);
                    while (current is not null && visited.Add(current.PositionId))
                    {
                        chain.Add(current);
                        current = current.SupersedesPositionId is { } previousId
                            && byId.TryGetValue(previousId, out var previous)
                            ? previous
                            : null;
                    }

                    var last = target;
                    visited.Clear();
                    while (visited.Add(last.PositionId))
                    {
                        var next = all.FirstOrDefault(
                            item => item.SupersedesPositionId == last.PositionId);
                        if (next is null)
                        {
                            break;
                        }

                        chain.Add(next);
                        last = next;
                    }

                    return Results.Ok(new
                    {
                        organizationId,
                        positionId,
                        history = chain
                            .OrderBy(item => item.EffectiveFrom)
                            .ThenBy(item => item.PositionId)
                            .Select(PositionDto)
                            .ToArray(),
                    });
                }).ConfigureAwait(false);
            });

        app.MapPost(
            Org + "/workforce/positions/{positionId}/version",
            async (
                string organizationId,
                string positionId,
                WorkforcePositionVersionRequest request,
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
                        request.EffectiveFrom,
                        "effectiveFrom",
                        out var effectiveFrom,
                        out var dateError))
                {
                    return dateError!;
                }

                ScopeWorkforce(workforceDb, organizationId);
                var principalId = PrincipalId(context);
                return await ExecuteAsync(async () =>
                {
                    var result = await transactions.RunAsync(
                            ct => positions.VersionPositionAsync(
                                new PositionVersion(
                                    organizationId,
                                    positionId,
                                    request.NewUnitId ?? string.Empty,
                                    request.NewJobVersionId ?? string.Empty,
                                    effectiveFrom,
                                    request.ExpectedRowVersion!.Value,
                                    principalId,
                                    request.Reason),
                                ct),
                            (change, _) =>
                            {
                                RecordWorkforceEvent(context, audit, change.Event);
                                return Task.CompletedTask;
                            },
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Ok(PositionDto(result.Record));
                }).ConfigureAwait(false);
            });

        app.MapPost(
            Org + "/workforce/positions/{positionId}/move",
            async (
                string organizationId,
                string positionId,
                WorkforcePositionMoveRequest request,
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
                        request.EffectiveFrom,
                        "effectiveFrom",
                        out var effectiveFrom,
                        out var dateError))
                {
                    return dateError!;
                }

                if (string.IsNullOrWhiteSpace(request.NewUnitId))
                {
                    return Results.BadRequest(new { error = "newUnitId is required." });
                }

                ScopeWorkforce(workforceDb, organizationId);
                var principalId = PrincipalId(context);
                return await ExecuteAsync(async () =>
                {
                    var existing = await positions.GetPositionAsync(
                            organizationId,
                            positionId,
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    if (existing is null)
                    {
                        return Results.NotFound(new
                        {
                            error = $"Position '{positionId}' was not found.",
                            code = WorkforceErrorCodes.NotFound,
                        });
                    }

                    var result = await transactions.RunAsync(
                            ct => positions.VersionPositionAsync(
                                new PositionVersion(
                                    organizationId,
                                    positionId,
                                    request.NewUnitId!,
                                    existing.JobVersionId,
                                    effectiveFrom,
                                    request.ExpectedRowVersion!.Value,
                                    principalId,
                                    request.Reason),
                                ct),
                            (change, _) =>
                            {
                                RecordWorkforceEvent(context, audit, change.Event);
                                return Task.CompletedTask;
                            },
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Ok(PositionDto(result.Record));
                }).ConfigureAwait(false);
            });

        app.MapPost(
            Org + "/workforce/positions/{positionId}/close",
            async (
                string organizationId,
                string positionId,
                WorkforcePositionCloseRequest request,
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
                            ct => positions.ClosePositionAsync(
                                new PositionClose(
                                    organizationId,
                                    positionId,
                                    effectiveTo,
                                    request.ExpectedRowVersion!.Value,
                                    principalId,
                                    request.Reason),
                                ct),
                            (change, _) =>
                            {
                                RecordWorkforceEvent(context, audit, change.Event);
                                return Task.CompletedTask;
                            },
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Ok(PositionDto(result.Record));
                }).ConfigureAwait(false);
            });
        MapPositionRelations(app, rbac, audit);
    }
}
