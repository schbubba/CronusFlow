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
