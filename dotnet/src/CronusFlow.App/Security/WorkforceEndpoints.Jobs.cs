using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using CronusFlow.App.Audit;
using CronusFlow.App.Workforce;
using CronusFlow.Data;
using CronusFlow.Workforce;
using CronusFlow.Workforce.Data;

using static CronusFlow.App.Security.OrganizationEndpointSupport;

namespace CronusFlow.App.Security;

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
}
