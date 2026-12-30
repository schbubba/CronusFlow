using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using StoryForge.App.Audit;
using StoryForge.App.Workforce;
using StoryForge.Data;
using StoryForge.Workforce;
using StoryForge.Workforce.Data;

namespace StoryForge.App.Security;

internal sealed record WorkforceJobDefinitionCreateRequest(
    string? Code,
    string? JobFamily);

internal sealed record WorkforceJobDefinitionStatusRequest(int? ExpectedRowVersion);

internal sealed record WorkforceJobVersionCreateRequest(
    int? VersionNo,
    string? Title,
    string? Level,
    string? Summary,
    string? Qualifications,
    string? EffectiveFrom,
    string? EffectiveTo,
    IReadOnlyList<string>? Duties);

internal sealed record WorkforceJobVersionUpdateRequest(
    string? Title,
    string? Level,
    string? Summary,
    string? Qualifications,
    string? EffectiveFrom,
    string? EffectiveTo,
    IReadOnlyList<string>? Duties,
    int? ExpectedRowVersion);

internal sealed record WorkforceJobVersionStatusRequest(int? ExpectedRowVersion);

internal sealed record WorkforceJobVersionEndRequest(
    string? EffectiveTo,
    int? ExpectedRowVersion);

internal sealed record WorkforcePositionCreateRequest(
    string? UnitId,
    string? JobDefinitionId,
    string? JobVersionId,
    string? Code,
    string? TitleOverride,
    string? LevelOverride,
    int? Headcount,
    string? EngagementTypesAllowed,
    string? Status,
    string? EffectiveFrom,
    string? EffectiveTo,
    string? SourceTemplateVersionId,
    string? SourceTemplateElementKey);

internal sealed record WorkforcePositionVersionRequest(
    string? NewUnitId,
    string? NewJobVersionId,
    string? EffectiveFrom,
    int? ExpectedRowVersion,
    string? Reason);

internal sealed record WorkforcePositionMoveRequest(
    string? NewUnitId,
    string? EffectiveFrom,
    int? ExpectedRowVersion,
    string? Reason);

internal sealed record WorkforcePositionCloseRequest(
    string? EffectiveTo,
    int? ExpectedRowVersion,
    string? Reason);

internal sealed record WorkforcePositionResponsibilityCreateRequest(
    string? ResponsibilityId,
    int? Weight,
    string? EffectiveFrom,
    string? EffectiveTo);

internal sealed record WorkforcePositionResponsibilityEndRequest(string? EffectiveTo);

internal sealed record WorkforcePositionReportingCreateRequest(
    string? ReportsToPositionId,
    string? RelationshipType,
    string? EffectiveFrom,
    string? EffectiveTo);

internal sealed record WorkforcePositionReportingEndRequest(
    string? EffectiveTo,
    int? ExpectedRowVersion);

internal sealed record WorkforcePositionAssignmentCreateRequest(
    string? HolderKind,
    string? HumanMemberId,
    string? AgentId,
    string? AssignmentType,
    string? StartDate,
    string? EndDate,
    string? Source,
    string? Notes,
    string? Status);

internal sealed record WorkforcePositionAssignmentEndRequest(
    string? EndDate,
    int? ExpectedRowVersion);

internal sealed record WorkforcePositionAssignmentStatusChangeRequest(
    int? ExpectedRowVersion,
    string? Reason);

internal sealed record WorkforceReportingLineCreateRequest(
    string? ReportsKind,
    string? ReportsHumanMemberId,
    string? ReportsAgentId,
    string? ManagerKind,
    string? ManagerHumanMemberId,
    string? ManagerAgentId,
    string? ManagerPositionId,
    string? RelationshipType,
    string? EffectiveFrom,
    string? EffectiveTo,
    string? Notes);

internal sealed record WorkforceReportingLineEndRequest(
    string? EffectiveTo,
    int? ExpectedRowVersion);

internal static partial class WorkforceEndpoints
{
    private static void MapJobsAndPositions(
        WebApplication app,
        RbacService rbac,
        AuditTrail? audit)
    {
        MapJobs(app, rbac, audit);
        MapPositions(app, rbac, audit);
        MapAssignmentsAndReporting(app, rbac, audit);
    }

    private static void MapJobs(
        WebApplication app,
        RbacService rbac,
        AuditTrail? audit)
    {
        app.MapGet(
            Org + "/workforce/job-definitions",
            async (
                string organizationId,
                bool? includeArchived,
                HttpContext context,
                IWorkforceJobService jobs,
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
                    var rows = await jobs.ListDefinitionsAsync(
                            organizationId,
                            includeArchived ?? false,
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Ok(new
                    {
                        organizationId,
                        jobDefinitions = rows.Select(JobDefinitionDto).ToArray(),
                    });
                }).ConfigureAwait(false);
            });

        app.MapPost(
            Org + "/workforce/job-definitions",
            async (
                string organizationId,
                WorkforceJobDefinitionCreateRequest request,
                HttpContext context,
                IWorkforceJobService jobs,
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

                ScopeWorkforce(workforceDb, organizationId);
                var principalId = PrincipalId(context);
                return await ExecuteAsync(async () =>
                {
                    var result = await transactions.RunAsync(
                            ct => jobs.CreateDefinitionAsync(
                                new JobDefinitionCreate(
                                    organizationId,
                                    request.Code ?? string.Empty,
                                    request.JobFamily,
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
                        $"{Org.Replace("{organizationId}", organizationId)}/workforce/job-definitions/{result.Record.JobDefinitionId}",
                        JobDefinitionDto(result.Record));
                }).ConfigureAwait(false);
            });

        app.MapGet(
            Org + "/workforce/job-definitions/{jobDefinitionId}",
            async (
                string organizationId,
                string jobDefinitionId,
                HttpContext context,
                IWorkforceJobService jobs,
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
                    var row = await jobs.GetDefinitionAsync(
                            organizationId,
                            jobDefinitionId,
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return row is null
                        ? Results.NotFound(new
                        {
                            error = $"Job definition '{jobDefinitionId}' was not found.",
                            code = WorkforceErrorCodes.NotFound,
                        })
                        : Results.Ok(JobDefinitionDto(row));
                }).ConfigureAwait(false);
            });

        app.MapPatch(
            Org + "/workforce/job-definitions/{jobDefinitionId}",
            async (
                string organizationId,
                string jobDefinitionId,
                WorkforceJobDefinitionStatusRequest request,
                HttpContext context,
                IWorkforceJobService jobs,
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

                ScopeWorkforce(workforceDb, organizationId);
                var principalId = PrincipalId(context);
                return await ExecuteAsync(async () =>
                {
                    var result = await transactions.RunAsync(
                            ct => jobs.ArchiveDefinitionAsync(
                                new JobDefinitionStatusChange(
                                    organizationId,
                                    jobDefinitionId,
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
                    return Results.Ok(JobDefinitionDto(result.Record));
                }).ConfigureAwait(false);
            });

        app.MapGet(
            Org + "/workforce/job-definitions/{jobDefinitionId}/versions",
            async (
                string organizationId,
                string jobDefinitionId,
                HttpContext context,
                IWorkforceJobService jobs,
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
                    var rows = await jobs.ListVersionsAsync(
                            organizationId,
                            jobDefinitionId,
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Ok(new
                    {
                        organizationId,
                        jobDefinitionId,
                        versions = rows.Select(JobVersionDetailDto).ToArray(),
                    });
                }).ConfigureAwait(false);
            });

        app.MapGet(
            Org + "/workforce/job-definitions/{jobDefinitionId}/versions/{jobVersionId}",
            async (
                string organizationId,
                string jobDefinitionId,
                string jobVersionId,
                HttpContext context,
                IWorkforceJobService jobs,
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
                    var row = await jobs.GetVersionAsync(
                            organizationId,
                            jobVersionId,
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return row is null || row.Version.JobDefinitionId != jobDefinitionId
                        ? Results.NotFound(new
                        {
                            error = $"Job version '{jobVersionId}' was not found.",
                            code = WorkforceErrorCodes.NotFound,
                        })
                        : Results.Ok(JobVersionDetailDto(row));
                }).ConfigureAwait(false);
            });

        app.MapPost(
            Org + "/workforce/job-definitions/{jobDefinitionId}/versions",
            async (
                string organizationId,
                string jobDefinitionId,
                WorkforceJobVersionCreateRequest request,
                HttpContext context,
                IWorkforceJobService jobs,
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
                            ct => jobs.CreateVersionAsync(
                                new JobVersionCreate(
                                    organizationId,
                                    jobDefinitionId,
                                    request.VersionNo ?? 0,
                                    request.Title ?? string.Empty,
                                    request.Level,
                                    request.Summary,
                                    request.Qualifications,
                                    effectiveFrom,
                                    effectiveTo,
                                    request.Duties ?? [],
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
                        $"{Org.Replace("{organizationId}", organizationId)}/workforce/job-definitions/{jobDefinitionId}/versions/{result.Record.Version.JobVersionId}",
                        JobVersionDetailDto(result.Record));
                }).ConfigureAwait(false);
            });

        app.MapPatch(
            Org + "/workforce/job-definitions/{jobDefinitionId}/versions/{jobVersionId}",
            async (
                string organizationId,
                string jobDefinitionId,
                string jobVersionId,
                WorkforceJobVersionUpdateRequest request,
                HttpContext context,
                IWorkforceJobService jobs,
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
                    var existing = await jobs.GetVersionAsync(
                            organizationId,
                            jobVersionId,
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    if (existing is null
                        || existing.Version.JobDefinitionId != jobDefinitionId)
                    {
                        return Results.NotFound(new
                        {
                            error = $"Job version '{jobVersionId}' was not found.",
                            code = WorkforceErrorCodes.NotFound,
                        });
                    }

                    var result = await transactions.RunAsync(
                            ct => jobs.UpdateDraftVersionAsync(
                                new JobVersionUpdateDraft(
                                    organizationId,
                                    jobVersionId,
                                    request.Title ?? string.Empty,
                                    request.Level,
                                    request.Summary,
                                    request.Qualifications,
                                    effectiveFrom,
                                    effectiveTo,
                                    request.Duties ?? [],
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
                    return Results.Ok(JobVersionDetailDto(result.Record));
                }).ConfigureAwait(false);
            });

        app.MapPost(
            Org + "/workforce/job-definitions/{jobDefinitionId}/versions/{jobVersionId}/publish",
            (
                string organizationId,
                string jobDefinitionId,
                string jobVersionId,
                WorkforceJobVersionStatusRequest request,
                HttpContext context,
                IWorkforceJobService jobs,
                WorkforceTransactionRunner transactions,
                WorkforceDbContext workforceDb) =>
                TransitionJobVersionAsync(
                    rbac,
                    audit,
                    organizationId,
                    jobDefinitionId,
                    jobVersionId,
                    request,
                    null,
                    context,
                    jobs,
                    transactions,
                    workforceDb,
                    end: false));

        app.MapPost(
            Org + "/workforce/job-definitions/{jobDefinitionId}/versions/{jobVersionId}/end",
            (
                string organizationId,
                string jobDefinitionId,
                string jobVersionId,
                WorkforceJobVersionEndRequest request,
                HttpContext context,
                IWorkforceJobService jobs,
                WorkforceTransactionRunner transactions,
                WorkforceDbContext workforceDb) =>
                TransitionJobVersionAsync(
                    rbac,
                    audit,
                    organizationId,
                    jobDefinitionId,
                    jobVersionId,
                    null,
                    request,
                    context,
                    jobs,
                    transactions,
                    workforceDb,
                    end: true));
    }

    private static async Task<IResult> TransitionJobVersionAsync(
        RbacService rbac,
        AuditTrail? audit,
        string organizationId,
        string jobDefinitionId,
        string jobVersionId,
        WorkforceJobVersionStatusRequest? request,
        WorkforceJobVersionEndRequest? endRequest,
        HttpContext context,
        IWorkforceJobService jobs,
        WorkforceTransactionRunner transactions,
        WorkforceDbContext workforceDb,
        bool end)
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

        var expectedRowVersion = end
            ? endRequest?.ExpectedRowVersion
            : request?.ExpectedRowVersion;
        if (RequireRowVersion(expectedRowVersion) is { } rowError)
        {
            return rowError;
        }

        DateOnly effectiveTo = default;
        if (end && !TryRequiredDate(
                endRequest?.EffectiveTo,
                "effectiveTo",
                out effectiveTo,
                out var dateError))
        {
            return dateError!;
        }

        ScopeWorkforce(workforceDb, organizationId);
        var principalId = PrincipalId(context);
        return await ExecuteAsync(async () =>
        {
            var existing = await jobs.GetVersionAsync(
                    organizationId,
                    jobVersionId,
                    context.RequestAborted)
                .ConfigureAwait(false);
            if (existing is null
                || existing.Version.JobDefinitionId != jobDefinitionId)
            {
                return Results.NotFound(new
                {
                    error = $"Job version '{jobVersionId}' was not found.",
                    code = WorkforceErrorCodes.NotFound,
                });
            }

            var result = await transactions.RunAsync(
                    ct => end
                        ? jobs.EndVersionAsync(
                            new JobVersionEnd(
                                organizationId,
                                jobVersionId,
                                effectiveTo,
                                expectedRowVersion!.Value,
                                principalId),
                            ct)
                        : jobs.PublishVersionAsync(
                            new JobVersionPublish(
                                organizationId,
                                jobVersionId,
                                expectedRowVersion!.Value,
                                principalId),
                            ct),
                    (change, _) =>
                    {
                        RecordWorkforceEvent(context, audit, change.Event);
                        return Task.CompletedTask;
                    },
                    context.RequestAborted)
                .ConfigureAwait(false);
            return Results.Ok(JobVersionDetailDto(result.Record));
        }).ConfigureAwait(false);
    }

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

    private static void MapAssignmentsAndReporting(
        WebApplication app,
        RbacService rbac,
        AuditTrail? audit)
    {
        app.MapGet(
            Org + "/workforce/assignments",
            async (
                string organizationId,
                string? positionId,
                bool? includeEnded,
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

                ScopeWorkforce(workforceDb, organizationId);
                return await ExecuteAsync(async () =>
                {
                    var rows = await assignments.ListAssignmentsAsync(
                            organizationId,
                            positionId,
                            includeEnded ?? false,
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Ok(new
                    {
                        organizationId,
                        assignments = rows.Select(PositionAssignmentDto).ToArray(),
                    });
                }).ConfigureAwait(false);
            });

        app.MapGet(
            Org + "/workforce/positions/{positionId}/assignments",
            async (
                string organizationId,
                string positionId,
                bool? includeEnded,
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

                ScopeWorkforce(workforceDb, organizationId);
                return await ExecuteAsync(async () =>
                {
                    var rows = await assignments.ListAssignmentsAsync(
                            organizationId,
                            positionId,
                            includeEnded ?? false,
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Ok(new
                    {
                        organizationId,
                        positionId,
                        assignments = rows.Select(PositionAssignmentDto).ToArray(),
                    });
                }).ConfigureAwait(false);
            });

        app.MapPost(
            Org + "/workforce/positions/{positionId}/assignments",
            async (
                string organizationId,
                string positionId,
                WorkforcePositionAssignmentCreateRequest request,
                HttpContext context,
                IWorkforcePositionAssignmentService assignments,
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
                        request.StartDate,
                        "startDate",
                        out var startDate,
                        out var dateError))
                {
                    return dateError!;
                }

                if (!TryOptionalDate(
                        request.EndDate,
                        "endDate",
                        out var endDate,
                        out var endError))
                {
                    return endError!;
                }

                ScopeWorkforce(workforceDb, organizationId);
                var principalId = PrincipalId(context);
                return await ExecuteAsync(async () =>
                {
                    var result = await transactions.RunAsync(
                            ct => assignments.CreateAssignmentAsync(
                                new PositionAssignmentCreate(
                                    organizationId,
                                    positionId,
                                    request.HolderKind ?? string.Empty,
                                    request.HumanMemberId,
                                    request.AgentId,
                                    request.AssignmentType ?? string.Empty,
                                    startDate,
                                    endDate,
                                    request.Source ?? PositionAssignmentSources.Direct,
                                    principalId,
                                    request.Notes,
                                    request.Status),
                                ct),
                            (change, _) =>
                            {
                                RecordWorkforceEvent(context, audit, change.Event);
                                return Task.CompletedTask;
                            },
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Created(
                        $"{Org.Replace("{organizationId}", organizationId)}/workforce/assignments/{result.Record.AssignmentId}",
                        PositionAssignmentDto(result.Record));
                }).ConfigureAwait(false);
            });

        app.MapPost(
            Org + "/workforce/positions/{positionId}/assignments/{assignmentId}/end",
            async (
                string organizationId,
                string positionId,
                string assignmentId,
                WorkforcePositionAssignmentEndRequest request,
                HttpContext context,
                IWorkforcePositionAssignmentService assignments,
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
                        request.EndDate,
                        "endDate",
                        out var endDate,
                        out var dateError))
                {
                    return dateError!;
                }

                ScopeWorkforce(workforceDb, organizationId);
                var principalId = PrincipalId(context);
                return await ExecuteAsync(async () =>
                {
                    var result = await transactions.RunAsync(
                            ct => assignments.EndAssignmentAsync(
                                new PositionAssignmentEnd(
                                    organizationId,
                                    assignmentId,
                                    endDate,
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
                    return Results.Ok(PositionAssignmentDto(result.Record));
                }).ConfigureAwait(false);
            });

        app.MapPost(
            Org + "/workforce/assignments/{assignmentId}/activate",
            async (
                string organizationId,
                string assignmentId,
                WorkforcePositionAssignmentStatusChangeRequest request,
                HttpContext context,
                IWorkforcePositionAssignmentService assignments,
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

                ScopeWorkforce(workforceDb, organizationId);
                var principalId = PrincipalId(context);
                return await ExecuteAsync(async () =>
                {
                    var result = await transactions.RunAsync(
                            ct => assignments.ActivateAssignmentAsync(
                                new PositionAssignmentStatusChange(
                                    organizationId,
                                    assignmentId,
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
                    return Results.Ok(PositionAssignmentDto(result.Record));
                }).ConfigureAwait(false);
            });

        app.MapPost(
            Org + "/workforce/assignments/{assignmentId}/cancel",
            async (
                string organizationId,
                string assignmentId,
                WorkforcePositionAssignmentStatusChangeRequest request,
                HttpContext context,
                IWorkforcePositionAssignmentService assignments,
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

                ScopeWorkforce(workforceDb, organizationId);
                var principalId = PrincipalId(context);
                return await ExecuteAsync(async () =>
                {
                    var result = await transactions.RunAsync(
                            ct => assignments.CancelAssignmentAsync(
                                new PositionAssignmentStatusChange(
                                    organizationId,
                                    assignmentId,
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
                    return Results.Ok(PositionAssignmentDto(result.Record));
                }).ConfigureAwait(false);
            });

        app.MapGet(
            Org + "/workforce/reporting-lines",
            async (
                string organizationId,
                string? reportsKind,
                string? holderId,
                bool? includeEnded,
                HttpContext context,
                IWorkforceMemberReportingService reporting,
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
                    var rows = await reporting.ListReportingLinesAsync(
                            organizationId,
                            reportsKind,
                            holderId,
                            includeEnded ?? false,
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Ok(new
                    {
                        organizationId,
                        reportingLines = rows.Select(ReportingLineDto).ToArray(),
                    });
                }).ConfigureAwait(false);
            });

        app.MapPost(
            Org + "/workforce/reporting-lines",
            async (
                string organizationId,
                WorkforceReportingLineCreateRequest request,
                HttpContext context,
                IWorkforceMemberReportingService reporting,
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
                            ct => reporting.CreateReportingLineAsync(
                                new MemberReportingLineCreate(
                                    organizationId,
                                    request.ReportsKind ?? string.Empty,
                                    request.ReportsHumanMemberId,
                                    request.ReportsAgentId,
                                    request.ManagerKind ?? string.Empty,
                                    request.ManagerHumanMemberId,
                                    request.ManagerAgentId,
                                    request.ManagerPositionId,
                                    request.RelationshipType
                                        ?? ReportingLineRelationshipTypes.Administrative,
                                    effectiveFrom,
                                    effectiveTo,
                                    request.Notes,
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
                        $"{Org.Replace("{organizationId}", organizationId)}/workforce/reporting-lines/{result.Record.ReportingLineId}",
                        ReportingLineDto(result.Record));
                }).ConfigureAwait(false);
            });

        app.MapGet(
            Org + "/workforce/reporting-lines/resolve",
            async (
                string organizationId,
                string? reportsKind,
                string? humanMemberId,
                string? agentId,
                string? asOf,
                HttpContext context,
                IWorkforceMemberReportingService reporting,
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
                    var row = await reporting.ResolveEffectiveReportingAsync(
                            organizationId,
                            reportsKind ?? string.Empty,
                            humanMemberId,
                            agentId,
                            date,
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Ok(new
                    {
                        organizationId,
                        reportsKind,
                        humanMemberId,
                        agentId,
                        asOf = date,
                        resolution = row is null ? null : ReportingResolutionDto(row),
                    });
                }).ConfigureAwait(false);
            });

        app.MapPost(
            Org + "/workforce/reporting-lines/{reportingLineId}/end",
            async (
                string organizationId,
                string reportingLineId,
                WorkforceReportingLineEndRequest request,
                HttpContext context,
                IWorkforceMemberReportingService reporting,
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
                            ct => reporting.EndReportingLineAsync(
                                new MemberReportingLineEnd(
                                    organizationId,
                                    reportingLineId,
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
                    return Results.Ok(ReportingLineDto(result.Record));
                }).ConfigureAwait(false);
            });
    }

    private static object JobDefinitionDto(JobDefinitionRecord definition) => new
    {
        jobDefinitionId = definition.JobDefinitionId,
        organizationId = definition.OrganizationId,
        code = definition.Code,
        jobFamily = definition.JobFamily,
        status = definition.Status,
        createdAt = definition.CreatedAt,
        updatedAt = definition.UpdatedAt,
        rowVersion = definition.RowVersion,
    };

    private static object JobVersionDetailDto(JobVersionDetail detail) => new
    {
        jobVersionId = detail.Version.JobVersionId,
        jobDefinitionId = detail.Version.JobDefinitionId,
        organizationId = detail.Version.OrganizationId,
        versionNo = detail.Version.VersionNo,
        title = detail.Version.Title,
        level = detail.Version.Level,
        summary = detail.Version.Summary,
        qualifications = detail.Version.Qualifications,
        effectiveFrom = detail.Version.EffectiveFrom,
        effectiveTo = detail.Version.EffectiveTo,
        status = detail.Version.Status,
        createdAt = detail.Version.CreatedAt,
        updatedAt = detail.Version.UpdatedAt,
        rowVersion = detail.Version.RowVersion,
        duties = detail.Duties.Select(duty => new
        {
            dutyId = duty.DutyId,
            jobVersionId = duty.JobVersionId,
            description = duty.Description,
            sortOrder = duty.SortOrder,
        }).ToArray(),
    };

    private static object PositionDto(PositionRecord position) => new
    {
        positionId = position.PositionId,
        organizationId = position.OrganizationId,
        unitId = position.UnitId,
        jobDefinitionId = position.JobDefinitionId,
        jobVersionId = position.JobVersionId,
        code = position.Code,
        titleOverride = position.TitleOverride,
        levelOverride = position.LevelOverride,
        headcount = position.Headcount,
        engagementTypesAllowed = position.EngagementTypesAllowed,
        status = position.Status,
        effectiveFrom = position.EffectiveFrom,
        effectiveTo = position.EffectiveTo,
        closedAt = position.ClosedAt,
        supersedesPositionId = position.SupersedesPositionId,
        sourceTemplateVersionId = position.SourceTemplateVersionId,
        sourceTemplateElementKey = position.SourceTemplateElementKey,
        createdAt = position.CreatedAt,
        updatedAt = position.UpdatedAt,
        rowVersion = position.RowVersion,
    };

    private static object PositionResponsibilityDto(
        PositionResponsibilityRecord responsibility) => new
    {
        positionResponsibilityId = responsibility.PositionResponsibilityId,
        organizationId = responsibility.OrganizationId,
        positionId = responsibility.PositionId,
        responsibilityId = responsibility.ResponsibilityId,
        weight = responsibility.Weight,
        effectiveFrom = responsibility.EffectiveFrom,
        effectiveTo = responsibility.EffectiveTo,
        createdAt = responsibility.CreatedAt,
    };

    private static object PositionReportingDto(
        PositionReportingRelationshipRecord relationship) => new
    {
        positionReportingId = relationship.PositionReportingId,
        organizationId = relationship.OrganizationId,
        positionId = relationship.PositionId,
        reportsToPositionId = relationship.ReportsToPositionId,
        relationshipType = relationship.RelationshipType,
        effectiveFrom = relationship.EffectiveFrom,
        effectiveTo = relationship.EffectiveTo,
        createdAt = relationship.CreatedAt,
        rowVersion = relationship.RowVersion,
    };

    private static object PositionAssignmentDto(PositionAssignmentRecord assignment) => new
    {
        assignmentId = assignment.AssignmentId,
        organizationId = assignment.OrganizationId,
        positionId = assignment.PositionId,
        holderKind = assignment.HolderKind,
        humanMemberId = assignment.HumanMemberId,
        agentId = assignment.AgentId,
        assignmentType = assignment.AssignmentType,
        startDate = assignment.StartDate,
        endDate = assignment.EndDate,
        status = assignment.Status,
        source = assignment.Source,
        assignedByPrincipalId = assignment.AssignedByPrincipalId,
        notes = assignment.Notes,
        createdAt = assignment.CreatedAt,
        updatedAt = assignment.UpdatedAt,
        rowVersion = assignment.RowVersion,
    };

    private static object VacancyDto(PositionVacancyRecord vacancy) => new
    {
        positionId = vacancy.PositionId,
        organizationId = vacancy.OrganizationId,
        unitId = vacancy.UnitId,
        asOfDate = vacancy.AsOfDate,
        headcount = vacancy.Headcount,
        coveringCount = vacancy.CoveringCount,
        vacant = vacancy.Vacant,
    };

    private static object ReportingLineDto(MemberReportingLineRecord line) => new
    {
        reportingLineId = line.ReportingLineId,
        organizationId = line.OrganizationId,
        reportsKind = line.ReportsKind,
        reportsHumanMemberId = line.ReportsHumanMemberId,
        reportsAgentId = line.ReportsAgentId,
        managerKind = line.ManagerKind,
        managerHumanMemberId = line.ManagerHumanMemberId,
        managerAgentId = line.ManagerAgentId,
        managerPositionId = line.ManagerPositionId,
        relationshipType = line.RelationshipType,
        effectiveFrom = line.EffectiveFrom,
        effectiveTo = line.EffectiveTo,
        notes = line.Notes,
        createdAt = line.CreatedAt,
        updatedAt = line.UpdatedAt,
        rowVersion = line.RowVersion,
    };

    private static object ReportingResolutionDto(ReportingResolutionRecord resolution) => new
    {
        organizationId = resolution.OrganizationId,
        reportsKind = resolution.ReportsKind,
        reportsHumanMemberId = resolution.ReportsHumanMemberId,
        reportsAgentId = resolution.ReportsAgentId,
        asOfDate = resolution.AsOfDate,
        source = resolution.Source,
        relationshipType = resolution.RelationshipType,
        managerKind = resolution.ManagerKind,
        managerHumanMemberId = resolution.ManagerHumanMemberId,
        managerAgentId = resolution.ManagerAgentId,
        managerPositionId = resolution.ManagerPositionId,
        positionId = resolution.PositionId,
        reportingLineId = resolution.ReportingLineId,
    };
}
