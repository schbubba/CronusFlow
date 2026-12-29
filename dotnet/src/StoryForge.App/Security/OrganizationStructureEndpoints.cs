using System.Globalization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using StoryForge.App.Audit;
using StoryForge.Organization;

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
internal static partial class OrganizationStructureEndpoints
{
    public static void Map(
        WebApplication app,
        RbacService rbac,
        AuditTrail? audit)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(rbac);

        MapUnits(app, rbac, audit);
        MapRelationships(app, rbac, audit);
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
