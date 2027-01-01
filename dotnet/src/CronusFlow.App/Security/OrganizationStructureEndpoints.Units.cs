using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using CronusFlow.App.Audit;
using CronusFlow.Data;
using CronusFlow.Organization;
using CronusFlow.Organization.Data;

namespace CronusFlow.App.Security;

internal static partial class OrganizationStructureEndpoints
{
    private static void MapUnits(
        WebApplication app,
        RbacService rbac,
        AuditTrail? audit)
    {
        // Units.
        app.MapGet(
            "/api/organizations/{organizationId}/units",
            async (
                string organizationId,
                bool? includeArchived,
                HttpContext context,
                IOrganizationUnitService units,
                OrganizationDbContext organizationDb) =>
            {
                if (RequireOrganization(
                        context,
                        rbac,
                        organizationId,
                        RbacPermissions.OrganizationStructureRead) is { } failure)
                {
                    return failure;
                }

                organizationDb.UseScope(DataScope.ForOrganization(organizationId));
                return await ExecuteAsync(async () =>
                {
                    var rows = await units.ListAsync(
                            organizationId,
                            includeArchived ?? false,
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Ok(new
                    {
                        organizationId,
                        units = rows.Select(UnitDto).ToArray(),
                    });
                }).ConfigureAwait(false);
            });

        app.MapPost(
            "/api/organizations/{organizationId}/units",
            async (
                string organizationId,
                OrganizationUnitCreateRequest request,
                HttpContext context,
                IOrganizationUnitService units,
                IOrganizationStructureTransactionRunner transactions,
                OrganizationDbContext organizationDb) =>
            {
                if (RequireOrganization(
                        context,
                        rbac,
                        organizationId,
                        RbacPermissions.OrganizationStructureManage) is { } failure)
                {
                    return failure;
                }

                if (!RbacEndpointSupport.IsHuman(context))
                {
                    return RbacEndpointSupport.Forbidden();
                }

                if (AuditEndpointSupport.EnsureAvailable(audit) is { } unavailable)
                {
                    return unavailable;
                }

                if (!TryParseRequiredDate(
                        request.EffectiveFrom,
                        "effectiveFrom",
                        out var effectiveFrom,
                        out var dateError))
                {
                    return Results.BadRequest(new { error = dateError });
                }

                organizationDb.UseScope(DataScope.ForOrganization(organizationId));
                var principalId = PrincipalId(context);
                return await ExecuteAsync(async () =>
                {
                    var result = await transactions.RunAsync(
                            async cancellationToken =>
                            {
                                var create = new OrganizationUnitCreate(
                                    organizationId,
                                    request.ParentUnitId,
                                    request.UnitType ?? string.Empty,
                                    request.Name ?? string.Empty,
                                    request.Code,
                                    request.Description,
                                    effectiveFrom,
                                    principalId,
                                    request.ChangeReason);
                                return await units.CreateAsync(create, cancellationToken)
                                    .ConfigureAwait(false);
                            },
                            (change, _) =>
                            {
                                RecordAudit(
                                    context,
                                    audit,
                                    change.Event,
                                    new
                                    {
                                        organizationId,
                                        unitId = change.Unit.UnitId,
                                        parentUnitId = change.Unit.ParentUnitId,
                                        unitType = change.Unit.UnitType,
                                        name = change.Unit.Name,
                                        code = change.Unit.Code,
                                        effectiveFrom = change.Unit.EffectiveFrom,
                                        changeReason = change.Event.ChangeReason,
                                        outcome = "success",
                                    });
                                return Task.CompletedTask;
                            },
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Created(
                        $"/api/organizations/{organizationId}/units/{result.Unit.UnitId}",
                        UnitDto(result.Unit));
                }).ConfigureAwait(false);
            });

        app.MapGet(
            "/api/organizations/{organizationId}/units/tree",
            async (
                string organizationId,
                bool? includeArchived,
                string? asOf,
                HttpContext context,
                IOrganizationUnitService units,
                OrganizationDbContext organizationDb) =>
            {
                if (RequireOrganization(
                        context,
                        rbac,
                        organizationId,
                        RbacPermissions.OrganizationStructureRead) is { } failure)
                {
                    return failure;
                }

                DateOnly? asOfDate = null;
                if (!string.IsNullOrWhiteSpace(asOf))
                {
                    if (!TryParseDate(asOf, out var parsed))
                    {
                        return Results.BadRequest(new
                        {
                            error = "asOf must be a date in YYYY-MM-DD format.",
                        });
                    }

                    asOfDate = parsed;
                }

                organizationDb.UseScope(DataScope.ForOrganization(organizationId));
                return await ExecuteAsync(async () =>
                {
                    var tree = await units.GetTreeAsync(
                            organizationId,
                            includeArchived ?? false,
                            asOfDate,
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Ok(new
                    {
                        organizationId,
                        tree = tree.Select(TreeNodeDto).ToArray(),
                    });
                }).ConfigureAwait(false);
            });

        app.MapGet(
            "/api/organizations/{organizationId}/units/{unitId}",
            async (
                string organizationId,
                string unitId,
                string? asOf,
                HttpContext context,
                IOrganizationUnitService units,
                OrganizationDbContext organizationDb) =>
            {
                if (RequireOrganization(
                        context,
                        rbac,
                        organizationId,
                        RbacPermissions.OrganizationStructureRead) is { } failure)
                {
                    return failure;
                }

                DateOnly? asOfDate = null;
                if (!string.IsNullOrWhiteSpace(asOf))
                {
                    if (!TryParseDate(asOf, out var parsed))
                    {
                        return Results.BadRequest(new
                        {
                            error = "asOf must be a date in YYYY-MM-DD format.",
                        });
                    }

                    asOfDate = parsed;
                }

                organizationDb.UseScope(DataScope.ForOrganization(organizationId));
                return await ExecuteAsync(async () =>
                {
                    var unit = asOfDate is { } date
                        ? await units.GetAtDateAsync(
                                organizationId,
                                unitId,
                                date,
                                context.RequestAborted)
                            .ConfigureAwait(false)
                        : await units.GetAsync(
                                organizationId,
                                unitId,
                                context.RequestAborted)
                            .ConfigureAwait(false);
                    return unit is null
                        ? UnitNotFound(unitId)
                        : Results.Ok(UnitDto(unit));
                }).ConfigureAwait(false);
            });

        app.MapPatch(
            "/api/organizations/{organizationId}/units/{unitId}",
            async (
                string organizationId,
                string unitId,
                OrganizationUnitUpdateRequest request,
                HttpContext context,
                IOrganizationUnitService units,
                IOrganizationStructureTransactionRunner transactions,
                OrganizationDbContext organizationDb) =>
            {
                if (RequireOrganization(
                        context,
                        rbac,
                        organizationId,
                        RbacPermissions.OrganizationStructureManage) is { } failure)
                {
                    return failure;
                }

                if (!RbacEndpointSupport.IsHuman(context))
                {
                    return RbacEndpointSupport.Forbidden();
                }

                if (AuditEndpointSupport.EnsureAvailable(audit) is { } unavailable)
                {
                    return unavailable;
                }

                if (!TryParseRequiredDate(
                        request.EffectiveFrom,
                        "effectiveFrom",
                        out var effectiveFrom,
                        out var dateError))
                {
                    return Results.BadRequest(new { error = dateError });
                }

                if (request.ExpectedRowVersion is null)
                {
                    return Results.BadRequest(new { error = "expectedRowVersion is required." });
                }

                organizationDb.UseScope(DataScope.ForOrganization(organizationId));
                var principalId = PrincipalId(context);
                return await ExecuteAsync(async () =>
                {
                    var result = await transactions.RunAsync(
                            cancellationToken => units.UpdateAsync(
                                new OrganizationUnitUpdate(
                                    organizationId,
                                    unitId,
                                    request.UnitType ?? string.Empty,
                                    request.Name ?? string.Empty,
                                    request.Code,
                                    request.Description,
                                    effectiveFrom,
                                    principalId,
                                    request.ExpectedRowVersion.Value,
                                    request.ChangeReason),
                                cancellationToken),
                            (change, _) =>
                            {
                                RecordAudit(
                                    context,
                                    audit,
                                    change.Event,
                                    new
                                    {
                                        organizationId,
                                        unitId = change.Unit.UnitId,
                                        name = change.Unit.Name,
                                        unitType = change.Unit.UnitType,
                                        code = change.Unit.Code,
                                        effectiveFrom = change.Event.EffectiveFrom,
                                        changeReason = change.Event.ChangeReason,
                                        outcome = "success",
                                    });
                                return Task.CompletedTask;
                            },
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Ok(UnitDto(result.Unit));
                }).ConfigureAwait(false);
            });

        app.MapPost(
            "/api/organizations/{organizationId}/units/{unitId}/move",
            async (
                string organizationId,
                string unitId,
                OrganizationUnitMoveRequest request,
                HttpContext context,
                IOrganizationUnitService units,
                IOrganizationStructureTransactionRunner transactions,
                OrganizationDbContext organizationDb) =>
            {
                if (RequireOrganization(
                        context,
                        rbac,
                        organizationId,
                        RbacPermissions.OrganizationStructureManage) is { } failure)
                {
                    return failure;
                }

                if (!RbacEndpointSupport.IsHuman(context))
                {
                    return RbacEndpointSupport.Forbidden();
                }

                if (AuditEndpointSupport.EnsureAvailable(audit) is { } unavailable)
                {
                    return unavailable;
                }

                if (!TryParseRequiredDate(
                        request.EffectiveFrom,
                        "effectiveFrom",
                        out var effectiveFrom,
                        out var dateError))
                {
                    return Results.BadRequest(new { error = dateError });
                }

                if (request.ExpectedRowVersion is null)
                {
                    return Results.BadRequest(new { error = "expectedRowVersion is required." });
                }

                organizationDb.UseScope(DataScope.ForOrganization(organizationId));
                var principalId = PrincipalId(context);
                return await ExecuteAsync(async () =>
                {
                    var result = await transactions.RunAsync(
                            cancellationToken => units.MoveAsync(
                                new OrganizationUnitMove(
                                    organizationId,
                                    unitId,
                                    request.ParentUnitId,
                                    effectiveFrom,
                                    principalId,
                                    request.ExpectedRowVersion.Value,
                                    request.ChangeReason),
                                cancellationToken),
                            (change, _) =>
                            {
                                RecordAudit(
                                    context,
                                    audit,
                                    change.Event,
                                    new
                                    {
                                        organizationId,
                                        unitId = change.Unit.UnitId,
                                        previousParentUnitId = change.Event.PreviousParentUnitId,
                                        parentUnitId = change.Unit.ParentUnitId,
                                        unitType = change.Unit.UnitType,
                                        name = change.Unit.Name,
                                        code = change.Unit.Code,
                                        effectiveFrom = change.Event.EffectiveFrom,
                                        changeReason = change.Event.ChangeReason,
                                        outcome = "success",
                                    });
                                return Task.CompletedTask;
                            },
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Ok(UnitDto(result.Unit));
                }).ConfigureAwait(false);
            });

        app.MapPost(
            "/api/organizations/{organizationId}/units/{unitId}/archive",
            async (
                string organizationId,
                string unitId,
                OrganizationUnitArchiveRequest request,
                HttpContext context,
                IOrganizationUnitService units,
                IOrganizationStructureTransactionRunner transactions,
                OrganizationDbContext organizationDb) =>
            {
                if (RequireOrganization(
                        context,
                        rbac,
                        organizationId,
                        RbacPermissions.OrganizationStructureManage) is { } failure)
                {
                    return failure;
                }

                if (!RbacEndpointSupport.IsHuman(context))
                {
                    return RbacEndpointSupport.Forbidden();
                }

                if (AuditEndpointSupport.EnsureAvailable(audit) is { } unavailable)
                {
                    return unavailable;
                }

                if (!TryParseRequiredDate(
                        request.EffectiveFrom,
                        "effectiveFrom",
                        out var effectiveFrom,
                        out var dateError))
                {
                    return Results.BadRequest(new { error = dateError });
                }

                if (request.ExpectedRowVersion is null)
                {
                    return Results.BadRequest(new { error = "expectedRowVersion is required." });
                }

                organizationDb.UseScope(DataScope.ForOrganization(organizationId));
                var principalId = PrincipalId(context);
                return await ExecuteAsync(async () =>
                {
                    var result = await transactions.RunAsync(
                            cancellationToken => units.ArchiveAsync(
                                new OrganizationUnitArchive(
                                    organizationId,
                                    unitId,
                                    effectiveFrom,
                                    principalId,
                                    request.ExpectedRowVersion.Value,
                                    request.ChangeReason),
                                cancellationToken),
                            (change, _) =>
                            {
                                RecordAudit(
                                    context,
                                    audit,
                                    change.Event,
                                    new
                                    {
                                        organizationId,
                                        unitId = change.Unit.UnitId,
                                        unitType = change.Unit.UnitType,
                                        name = change.Unit.Name,
                                        code = change.Unit.Code,
                                        effectiveTo = change.Unit.EffectiveTo,
                                        changeReason = change.Event.ChangeReason,
                                        outcome = "success",
                                    });
                                return Task.CompletedTask;
                            },
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Ok(UnitDto(result.Unit));
                }).ConfigureAwait(false);
            });

        app.MapGet(
            "/api/organizations/{organizationId}/units/{unitId}/history",
            async (
                string organizationId,
                string unitId,
                HttpContext context,
                IOrganizationUnitService units,
                OrganizationDbContext organizationDb) =>
            {
                if (RequireOrganization(
                        context,
                        rbac,
                        organizationId,
                        RbacPermissions.OrganizationStructureRead) is { } failure)
                {
                    return failure;
                }

                organizationDb.UseScope(DataScope.ForOrganization(organizationId));
                return await ExecuteAsync(async () =>
                {
                    var unit = await units.GetAsync(
                            organizationId,
                            unitId,
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    if (unit is null)
                    {
                        return UnitNotFound(unitId);
                    }

                    var history = await units.GetHistoryAsync(
                            organizationId,
                            unitId,
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Ok(new
                    {
                        organizationId,
                        unitId,
                        history = history.Select(HistoryDto).ToArray(),
                    });
                }).ConfigureAwait(false);
            });
    }

    private static object UnitDto(OrganizationUnitRecord unit) => new
    {
        unitId = unit.UnitId,
        organizationId = unit.OrganizationId,
        parentUnitId = unit.ParentUnitId,
        unitType = unit.UnitType,
        name = unit.Name,
        code = unit.Code,
        description = unit.Description,
        status = unit.Status,
        effectiveFrom = unit.EffectiveFrom,
        effectiveTo = unit.EffectiveTo,
        sourceTemplateVersionId = unit.SourceTemplateVersionId,
        sourceTemplateElementKey = unit.SourceTemplateElementKey,
        createdAt = unit.CreatedAt,
        updatedAt = unit.UpdatedAt,
        rowVersion = unit.RowVersion,
    };

    private static object TreeNodeDto(OrganizationUnitTreeNode node) => new
    {
        unitId = node.Unit.UnitId,
        organizationId = node.Unit.OrganizationId,
        parentUnitId = node.Unit.ParentUnitId,
        unitType = node.Unit.UnitType,
        name = node.Unit.Name,
        code = node.Unit.Code,
        description = node.Unit.Description,
        status = node.Unit.Status,
        effectiveFrom = node.Unit.EffectiveFrom,
        effectiveTo = node.Unit.EffectiveTo,
        sourceTemplateVersionId = node.Unit.SourceTemplateVersionId,
        sourceTemplateElementKey = node.Unit.SourceTemplateElementKey,
        createdAt = node.Unit.CreatedAt,
        updatedAt = node.Unit.UpdatedAt,
        rowVersion = node.Unit.RowVersion,
        children = node.Children.Select(TreeNodeDto).ToArray(),
    };

    private static object HistoryDto(OrganizationUnitHistoryRecord history) => new
    {
        historyId = history.HistoryId,
        organizationId = history.OrganizationId,
        unitId = history.UnitId,
        validFrom = history.ValidFrom,
        validTo = history.ValidTo,
        parentUnitId = history.ParentUnitId,
        unitType = history.UnitType,
        name = history.Name,
        code = history.Code,
        status = history.Status,
        changeReason = history.ChangeReason,
        changedByPrincipalId = history.ChangedByPrincipalId,
        recordedAt = history.RecordedAt,
    };

    private static IResult UnitNotFound(string unitId) =>
        Results.Json(
            new
            {
                error = $"Unit '{unitId}' was not found.",
                code = OrganizationStructureErrorCodes.UnitNotFound,
            },
            statusCode: StatusCodes.Status404NotFound);
}
