using System.Globalization;
using Microsoft.AspNetCore.Http;
using CronusFlow.App.Audit;
using CronusFlow.Data;
using CronusFlow.Organization;
using CronusFlow.Organization.Data;
using CronusFlow.Workforce;
using CronusFlow.Workforce.Data;

namespace CronusFlow.App.Security;

/// <summary>Shared helpers for organization governance, template and workforce endpoint families.</summary>
internal static class OrganizationEndpointSupport
{
    internal static IResult? Require(
        HttpContext context,
        RbacService rbac,
        string organizationId,
        string permission,
        bool humanOnly = false)
    {
        if (RbacEndpointSupport.RequireOrganization(
                context,
                rbac,
                organizationId,
                permission) is { } failure)
        {
            return failure;
        }

        if (humanOnly && !RbacEndpointSupport.IsHuman(context))
        {
            return RbacEndpointSupport.Forbidden();
        }

        return null;
    }

    internal static void Scope(
        OrganizationDbContext organizationDb,
        string organizationId) =>
        organizationDb.UseScope(DataScope.ForOrganization(organizationId));

    internal static void ScopeWorkforce(
        WorkforceDbContext workforceDb,
        string organizationId) =>
        workforceDb.UseScope(DataScope.ForOrganization(organizationId));

    internal static string PrincipalId(HttpContext context)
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

    internal static async Task<IResult> ExecuteAsync(
        Func<Task<IResult>> action,
        Func<Exception, IResult?>? mapDomainException = null)
    {
        try
        {
            return await action().ConfigureAwait(false);
        }
        catch (AuditUnavailableException)
        {
            return AuditEndpointSupport.Unavailable();
        }
        catch (Exception exception) when (mapDomainException?.Invoke(exception) is { } mapped)
        {
            return mapped;
        }
        catch (OrganizationException exception)
        {
            return Results.Json(
                new { error = exception.Message, code = exception.Code },
                statusCode: exception.StatusCode);
        }
    }

    internal static bool TryParseDate(string? value, out DateOnly date) =>
        DateOnly.TryParseExact(
            value?.Trim(),
            "yyyy-MM-dd",
            CultureInfo.InvariantCulture,
            DateTimeStyles.None,
            out date);

    internal static bool TryRequiredDate(
        string? value,
        string field,
        out DateOnly date,
        out IResult? error)
    {
        if (TryParseDate(value, out date))
        {
            error = null;
            return true;
        }

        error = Results.BadRequest(new
        {
            error = $"{field} must be a date in YYYY-MM-DD format.",
        });
        return false;
    }

    internal static bool TryOptionalDate(
        string? value,
        string field,
        out DateOnly? date,
        out IResult? error)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            date = null;
            error = null;
            return true;
        }

        if (TryParseDate(value, out var parsed))
        {
            date = parsed;
            error = null;
            return true;
        }

        date = null;
        error = Results.BadRequest(new
        {
            error = $"{field} must be a date in YYYY-MM-DD format.",
        });
        return false;
    }

    internal static IResult? RequireAudit(AuditTrail? audit) =>
        AuditEndpointSupport.EnsureAvailable(audit);

    internal static IResult? RequireRowVersion(int? expectedRowVersion) =>
        expectedRowVersion is null
            ? Results.BadRequest(new { error = "expectedRowVersion is required." })
            : null;
}
