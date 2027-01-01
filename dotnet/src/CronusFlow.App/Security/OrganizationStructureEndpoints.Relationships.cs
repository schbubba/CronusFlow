using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using CronusFlow.App.Audit;
using CronusFlow.Data;
using CronusFlow.Organization;
using CronusFlow.Organization.Data;

namespace CronusFlow.App.Security;

internal static partial class OrganizationStructureEndpoints
{
    private static void MapRelationships(
        WebApplication app,
        RbacService rbac,
        AuditTrail? audit)
    {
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
}
