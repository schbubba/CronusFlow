using System.Globalization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using StoryForge.App.Audit;
using StoryForge.Data;
using StoryForge.Organization;
using StoryForge.Organization.Data;

namespace StoryForge.App.Security;

internal sealed record OrganizationUnitCreateRequest(
    string? ParentUnitId,
    string? UnitType,
    string? Name,
    string? Code,
    string? Description,
    string? EffectiveFrom,
    string? ChangeReason);

internal sealed record OrganizationUnitUpdateRequest(
    string? UnitType,
    string? Name,
    string? Code,
    string? Description,
    string? EffectiveFrom,
    int? ExpectedRowVersion,
    string? ChangeReason);

internal sealed record OrganizationUnitMoveRequest(
    string? ParentUnitId,
    string? EffectiveFrom,
    int? ExpectedRowVersion,
    string? ChangeReason);

internal sealed record OrganizationUnitArchiveRequest(
    string? EffectiveFrom,
    int? ExpectedRowVersion,
    string? ChangeReason);

internal sealed record OrganizationRelationshipCreateRequest(
    string? TargetOrganizationId,
    string? RelationshipType,
    string? EffectiveFrom,
    string? EffectiveTo,
    string? Notes);

/// <summary>Additive organization unit and separate-organization relationship routes.</summary>
internal static class OrganizationStructureEndpoints
{
    public static void Map(
        WebApplication app,
        RbacService rbac,
        AuditTrail? audit)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(rbac);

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

        // Separate-organization relationships.
        app.MapGet(
            "/api/organizations/{organizationId}/relationships",
            async (
                string organizationId,
                HttpContext context,
                IOrganizationRelationshipService relationships,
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
                    var rows = await relationships.ListAsync(
                            organizationId,
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Ok(new
                    {
                        organizationId,
                        relationships = rows.Select(RelationshipDto).ToArray(),
                    });
                }).ConfigureAwait(false);
            });

        app.MapPost(
            "/api/organizations/{organizationId}/relationships",
            async (
                string organizationId,
                OrganizationRelationshipCreateRequest request,
                HttpContext context,
                IOrganizationRelationshipService relationships,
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

                DateOnly? effectiveTo = null;
                if (!string.IsNullOrWhiteSpace(request.EffectiveTo))
                {
                    if (!TryParseDate(request.EffectiveTo, out var parsed))
                    {
                        return Results.BadRequest(new
                        {
                            error = "effectiveTo must be a date in YYYY-MM-DD format.",
                        });
                    }

                    effectiveTo = parsed;
                }

                if (string.IsNullOrWhiteSpace(request.TargetOrganizationId))
                {
                    return Results.BadRequest(new { error = "targetOrganizationId is required." });
                }

                organizationDb.UseScope(DataScope.ForOrganization(organizationId));
                var principalId = PrincipalId(context);
                return await ExecuteAsync(async () =>
                {
                    var result = await transactions.RunAsync(
                            cancellationToken => relationships.CreateAsync(
                                new OrganizationRelationshipCreate(
                                    organizationId,
                                    request.TargetOrganizationId,
                                    request.RelationshipType ?? string.Empty,
                                    effectiveFrom,
                                    effectiveTo,
                                    principalId,
                                    request.Notes),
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
                                        relationshipId = change.Relationship.RelationshipId,
                                        targetOrganizationId =
                                            change.Relationship.TargetOrganizationId,
                                        relationshipType =
                                            change.Relationship.RelationshipType,
                                        effectiveFrom = change.Event.EffectiveFrom,
                                        effectiveTo = change.Event.EffectiveTo,
                                        outcome = "success",
                                    });
                                return Task.CompletedTask;
                            },
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Created(
                        $"/api/organizations/{organizationId}/relationships"
                        + $"?relationshipId={result.Relationship.RelationshipId}",
                        RelationshipDto(result.Relationship));
                }).ConfigureAwait(false);
            });

        app.MapDelete(
            "/api/organizations/{organizationId}/relationships",
            async (
                string organizationId,
                string? relationshipId,
                string? effectiveTo,
                int? rowVersion,
                HttpContext context,
                IOrganizationRelationshipService relationships,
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

                if (string.IsNullOrWhiteSpace(relationshipId))
                {
                    return Results.BadRequest(new { error = "relationshipId is required." });
                }

                if (rowVersion is null)
                {
                    return Results.BadRequest(new { error = "rowVersion is required." });
                }

                DateOnly endDate;
                if (string.IsNullOrWhiteSpace(effectiveTo))
                {
                    endDate = DateOnly.FromDateTime(DateTime.UtcNow);
                }
                else if (!TryParseDate(effectiveTo, out endDate))
                {
                    return Results.BadRequest(new
                    {
                        error = "effectiveTo must be a date in YYYY-MM-DD format.",
                    });
                }

                organizationDb.UseScope(DataScope.ForOrganization(organizationId));
                var principalId = PrincipalId(context);
                return await ExecuteAsync(async () =>
                {
                    var result = await transactions.RunAsync(
                            cancellationToken => relationships.EndAsync(
                                new OrganizationRelationshipEnd(
                                    organizationId,
                                    relationshipId,
                                    endDate,
                                    rowVersion.Value,
                                    principalId),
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
                                        relationshipId = change.Relationship.RelationshipId,
                                        targetOrganizationId =
                                            change.Relationship.TargetOrganizationId,
                                        relationshipType =
                                            change.Relationship.RelationshipType,
                                        effectiveFrom = change.Event.EffectiveFrom,
                                        effectiveTo = change.Event.EffectiveTo,
                                        outcome = "success",
                                    });
                                return Task.CompletedTask;
                            },
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Ok(RelationshipDto(result.Relationship));
                }).ConfigureAwait(false);
            });
    }

    private static IResult? RequireOrganization(
        HttpContext context,
        RbacService rbac,
        string organizationId,
        string permission) =>
        RbacEndpointSupport.RequireOrganization(
            context,
            rbac,
            organizationId,
            permission);

    private static string PrincipalId(HttpContext context)
    {
        var identity = RbacEndpointSupport.Identity(context);
        if (identity is null)
        {
            return "unknown";
        }

        return RbacEndpointSupport.OwnerIdOf(identity)
            ?? identity.ServiceIdentityId
            ?? identity.UserId
            ?? identity.Actor;
    }

    private static void RecordAudit(
        HttpContext context,
        AuditTrail? audit,
        OrganizationStructureDomainEvent domainEvent,
        object metadata) =>
        AuditEndpointSupport.Record(
            context,
            audit,
            domainEvent.EventType,
            "administration",
            domainEvent.Action,
            "success",
            "info",
            domainEvent.EntityType,
            domainEvent.EntityId,
            metadata,
            organizationId: domainEvent.OrganizationId);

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

    private static object RelationshipDto(OrganizationRelationshipRecord relationship) => new
    {
        relationshipId = relationship.RelationshipId,
        sourceOrganizationId = relationship.SourceOrganizationId,
        targetOrganizationId = relationship.TargetOrganizationId,
        relationshipType = relationship.RelationshipType,
        effectiveFrom = relationship.EffectiveFrom,
        effectiveTo = relationship.EffectiveTo,
        status = relationship.Status,
        notes = relationship.Notes,
        createdAt = relationship.CreatedAt,
        updatedAt = relationship.UpdatedAt,
        rowVersion = relationship.RowVersion,
    };

    private static IResult UnitNotFound(string unitId) =>
        Results.Json(
            new
            {
                error = $"Unit '{unitId}' was not found.",
                code = OrganizationStructureErrorCodes.UnitNotFound,
            },
            statusCode: StatusCodes.Status404NotFound);

    private static async Task<IResult> ExecuteAsync(Func<Task<IResult>> action)
    {
        try
        {
            return await action().ConfigureAwait(false);
        }
        catch (OrganizationException exception)
        {
            return Results.Json(
                new { error = exception.Message, code = exception.Code },
                statusCode: exception.StatusCode);
        }
        catch (AuditUnavailableException)
        {
            return AuditEndpointSupport.Unavailable();
        }
    }

    private static bool TryParseRequiredDate(
        string? value,
        string field,
        out DateOnly date,
        out string? error)
    {
        if (TryParseDate(value, out date))
        {
            error = null;
            return true;
        }

        error = $"{field} must be a date in YYYY-MM-DD format.";
        return false;
    }

    private static bool TryParseDate(string? value, out DateOnly date) =>
        DateOnly.TryParseExact(
            value?.Trim(),
            "yyyy-MM-dd",
            CultureInfo.InvariantCulture,
            DateTimeStyles.None,
            out date);
}

