using System.Globalization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using CronusFlow.App.Audit;
using CronusFlow.Data;
using CronusFlow.Organization;
using CronusFlow.Organization.Data;
using CronusFlow.Workforce;

namespace CronusFlow.App.Security;

internal sealed record OrganizationTemplateCreateRequest(
    string? Key,
    string? Name,
    string? Description,
    string? Visibility);

internal sealed record OrganizationTemplatePatchRequest(
    string? Status,
    int? ExpectedRowVersion);

internal sealed record OrganizationTemplateVersionCreateRequest(string? Changelog);

internal sealed record OrganizationTemplateDraftCopyRequest(string? Changelog);

internal sealed record OrganizationTemplateImportRequest(
    string? TemplateId,
    string? Key,
    string? Name,
    string? Description,
    string? Visibility,
    int? VersionNo,
    string? Changelog,
    string? ContentHash,
    OrganizationTemplateContent? Content);

internal sealed record OrganizationTemplateInstantiateRequest(
    string? TemplateVersionId,
    string? AdoptionId,
    string? Mode,
    string? EffectiveFrom);

internal sealed record OrganizationTemplateAdoptionCreateRequest(string? TemplateVersionId);

internal sealed record OrganizationTemplateRowVersionRequest(int? ExpectedRowVersion);

internal sealed record OrganizationTemplateProposalCreateRequest(
    string? AdoptionId,
    string? ToVersionId);

/// <summary>Additive organization template, adoption, proposal and export routes.</summary>
internal static partial class TemplateEndpoints
{
    private const string Org = "/api/organizations/{organizationId}";

    public static void Map(
        WebApplication app,
        RbacService rbac,
        AuditTrail? audit)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(rbac);

        MapTemplates(app, rbac, audit);
        MapVersions(app, rbac, audit);
        MapInstantiation(app, rbac, audit);
        MapAdoptions(app, rbac, audit);
        MapProposals(app, rbac, audit);
        MapPlatformRead(app, rbac);
    }

    private static IResult? Require(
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

    private static void Scope(
        OrganizationDbContext organizationDb,
        string organizationId) =>
        organizationDb.UseScope(DataScope.ForOrganization(organizationId));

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

    private static async Task<IResult> ExecuteAsync(Func<Task<IResult>> action)
    {
        try
        {
            return await action().ConfigureAwait(false);
        }
        catch (OrganizationTemplateValidationException exception)
        {
            return Results.Json(
                new
                {
                    error = exception.Message,
                    code = exception.Code,
                    errors = exception.Errors
                        .Select(item => new
                        {
                            field = item.Field,
                            message = item.Message,
                            elementKey = item.ElementKey,
                        })
                        .ToArray(),
                },
                statusCode: exception.StatusCode);
        }
        catch (DataScopeException)
        {
            return Results.Json(
                new
                {
                    error = "The requested template was not found.",
                    code = OrganizationTemplateErrorCodes.NotFound,
                },
                statusCode: StatusCodes.Status404NotFound);
        }
        catch (WorkforceException exception)
        {
            return Results.Json(
                new { error = exception.Message, code = exception.Code },
                statusCode: exception.StatusCode);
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

    private static void RecordTemplateEvent(
        HttpContext context,
        AuditTrail? audit,
        string eventType,
        string action,
        string targetType,
        string? targetId,
        object metadata,
        string? organizationId) =>
        AuditEndpointSupport.Record(
            context,
            audit,
            eventType,
            "administration",
            action,
            "success",
            "info",
            targetType,
            targetId,
            metadata,
            organizationId: organizationId);

    private static IResult? RequireAudit(AuditTrail? audit) =>
        AuditEndpointSupport.EnsureAvailable(audit);

    private static IResult? RequireRowVersion(int? expectedRowVersion) =>
        expectedRowVersion is null
            ? Results.BadRequest(new { error = "expectedRowVersion is required." })
            : null;

    private static IResult TemplateNotFound(string templateId) =>
        Results.Json(
            new
            {
                error = $"Template '{templateId}' was not found.",
                code = OrganizationTemplateErrorCodes.NotFound,
            },
            statusCode: StatusCodes.Status404NotFound);

    private static IResult VersionNotFound(string templateVersionId) =>
        Results.Json(
            new
            {
                error = $"Template version '{templateVersionId}' was not found.",
                code = OrganizationTemplateErrorCodes.NotFound,
            },
            statusCode: StatusCodes.Status404NotFound);

    private static bool TryRequiredDate(
        string? value,
        string field,
        out DateOnly date,
        out IResult? error)
    {
        if (DateOnly.TryParseExact(
                value?.Trim(),
                "yyyy-MM-dd",
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out date))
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

    private static object TemplateDto(OrganizationTemplateRecord item) => new
    {
        templateId = item.TemplateId,
        ownerOrganizationId = item.OwnerOrganizationId,
        key = item.Key,
        name = item.Name,
        description = item.Description,
        visibility = item.Visibility,
        status = item.Status,
        latestPublishedVersionNo = item.LatestPublishedVersionNo,
        createdAt = item.CreatedAt,
        updatedAt = item.UpdatedAt,
        rowVersion = item.RowVersion,
    };

    private static object VersionDto(OrganizationTemplateVersionRecord item) => new
    {
        templateVersionId = item.TemplateVersionId,
        templateId = item.TemplateId,
        versionNo = item.VersionNo,
        status = item.Status,
        changelog = item.Changelog,
        contentHash = item.ContentHash,
        publishedAt = item.PublishedAt,
        publishedByPrincipalId = item.PublishedByPrincipalId,
        createdAt = item.CreatedAt,
        rowVersion = item.RowVersion,
    };

    private static object AdoptionDto(OrganizationTemplateAdoptionRecord item) => new
    {
        adoptionId = item.AdoptionId,
        organizationId = item.OrganizationId,
        templateVersionId = item.TemplateVersionId,
        templateId = item.TemplateId,
        adoptedAt = item.AdoptedAt,
        adoptedByPrincipalId = item.AdoptedByPrincipalId,
        status = item.Status,
        rowVersion = item.RowVersion,
    };

    private static object ProposalDto(TemplateUpdateProposalRecord item) => new
    {
        proposalId = item.ProposalId,
        organizationId = item.OrganizationId,
        adoptionId = item.AdoptionId,
        fromVersionId = item.FromVersionId,
        toVersionId = item.ToVersionId,
        status = item.Status,
        diffSummaryJson = item.DiffSummaryJson,
        createdByPrincipalId = item.CreatedByPrincipalId,
        approvedByPrincipalId = item.ApprovedByPrincipalId,
        createdAt = item.CreatedAt,
        decidedAt = item.DecidedAt,
        rowVersion = item.RowVersion,
    };

    private static async Task<OrganizationTemplateVersionRecord?> FindVersionAsync(
        IOrganizationTemplateService templates,
        string templateId,
        string templateVersionId,
        CancellationToken cancellationToken)
    {
        var version = await templates
            .GetVersionAsync(templateVersionId, cancellationToken)
            .ConfigureAwait(false);
        return version is not null
            && string.Equals(version.TemplateId, templateId, StringComparison.Ordinal)
                ? version
                : null;
    }
}
