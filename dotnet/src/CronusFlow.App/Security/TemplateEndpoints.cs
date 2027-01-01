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
internal static class TemplateEndpoints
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

    private static void MapTemplates(
        WebApplication app,
        RbacService rbac,
        AuditTrail? audit)
    {
        app.MapGet(
            Org + "/templates",
            async (
                string organizationId,
                bool? includePlatform,
                HttpContext context,
                IOrganizationTemplateService templates,
                OrganizationDbContext organizationDb) =>
            {
                if (Require(
                        context,
                        rbac,
                        organizationId,
                        RbacPermissions.OrganizationTemplateRead) is { } failure)
                {
                    return failure;
                }

                Scope(organizationDb, organizationId);
                return await ExecuteAsync(async () =>
                {
                    var rows = await templates
                        .ListTemplatesAsync(
                            organizationId,
                            includePlatform ?? true,
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Ok(new
                    {
                        organizationId,
                        templates = rows.Select(TemplateDto).ToArray(),
                    });
                }).ConfigureAwait(false);
            });

        app.MapPost(
            Org + "/templates",
            async (
                string organizationId,
                OrganizationTemplateCreateRequest request,
                HttpContext context,
                IOrganizationTemplateService templates,
                IOrganizationStructureTransactionRunner transactions,
                OrganizationDbContext organizationDb) =>
            {
                if (Require(
                        context,
                        rbac,
                        organizationId,
                        RbacPermissions.OrganizationTemplateManage,
                        humanOnly: true) is { } failure)
                {
                    return failure;
                }

                if (RequireAudit(audit) is { } unavailable)
                {
                    return unavailable;
                }

                Scope(organizationDb, organizationId);
                var principalId = PrincipalId(context);
                return await ExecuteAsync(async () =>
                {
                    var result = await transactions.RunAsync(
                            ct => templates.CreateTemplateAsync(
                                new OrganizationTemplateCreate(
                                    organizationId,
                                    request.Key ?? string.Empty,
                                    request.Name ?? string.Empty,
                                    request.Description,
                                    request.Visibility ?? OrganizationTemplateVisibilities.Private,
                                    principalId),
                                ct),
                            (record, _) =>
                            {
                                RecordTemplateEvent(
                                    context,
                                    audit,
                                    OrganizationTemplateEventTypes.TemplateCreated,
                                    "create",
                                    "organization_template",
                                    record.TemplateId,
                                    new
                                    {
                                        organizationId,
                                        templateId = record.TemplateId,
                                        key = record.Key,
                                        outcome = "success",
                                    },
                                    organizationId);
                                return Task.CompletedTask;
                            },
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Created(
                        $"/api/organizations/{organizationId}/templates/{result.TemplateId}",
                        TemplateDto(result));
                }).ConfigureAwait(false);
            });

        app.MapGet(
            Org + "/templates/{templateId}",
            async (
                string organizationId,
                string templateId,
                HttpContext context,
                IOrganizationTemplateService templates,
                OrganizationDbContext organizationDb) =>
            {
                if (Require(
                        context,
                        rbac,
                        organizationId,
                        RbacPermissions.OrganizationTemplateRead) is { } failure)
                {
                    return failure;
                }

                Scope(organizationDb, organizationId);
                return await ExecuteAsync(async () =>
                {
                    var record = await templates
                        .GetTemplateAsync(templateId, context.RequestAborted)
                        .ConfigureAwait(false);
                    return record is null
                        ? TemplateNotFound(templateId)
                        : Results.Ok(TemplateDto(record));
                }).ConfigureAwait(false);
            });

        app.MapPatch(
            Org + "/templates/{templateId}",
            async (
                string organizationId,
                string templateId,
                OrganizationTemplatePatchRequest request,
                HttpContext context,
                IOrganizationTemplateService templates,
                IOrganizationStructureTransactionRunner transactions,
                OrganizationDbContext organizationDb) =>
            {
                if (Require(
                        context,
                        rbac,
                        organizationId,
                        RbacPermissions.OrganizationTemplateManage,
                        humanOnly: true) is { } failure)
                {
                    return failure;
                }

                if (RequireAudit(audit) is { } unavailable)
                {
                    return unavailable;
                }

                if (!string.IsNullOrWhiteSpace(request.Status)
                    && !string.Equals(
                        request.Status.Trim(),
                        OrganizationTemplateStatuses.Deprecated,
                        StringComparison.Ordinal))
                {
                    return Results.BadRequest(new
                    {
                        error = "Only status 'deprecated' is supported.",
                    });
                }

                if (RequireRowVersion(request.ExpectedRowVersion) is { } rowError)
                {
                    return rowError;
                }

                Scope(organizationDb, organizationId);
                var principalId = PrincipalId(context);
                return await ExecuteAsync(async () =>
                {
                    var result = await transactions.RunAsync(
                            ct => templates.DeprecateTemplateAsync(
                                new OrganizationTemplateDeprecate(
                                    templateId,
                                    request.ExpectedRowVersion!.Value,
                                    principalId),
                                ct),
                            (record, _) =>
                            {
                                RecordTemplateEvent(
                                    context,
                                    audit,
                                    OrganizationTemplateEventTypes.TemplateDeprecated,
                                    "deprecate",
                                    "organization_template",
                                    record.TemplateId,
                                    new
                                    {
                                        organizationId,
                                        templateId = record.TemplateId,
                                        outcome = "success",
                                    },
                                    organizationId);
                                return Task.CompletedTask;
                            },
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Ok(TemplateDto(result));
                }).ConfigureAwait(false);
            });

        app.MapPost(
            Org + "/templates/import",
            async (
                string organizationId,
                OrganizationTemplateImportRequest request,
                HttpContext context,
                IOrganizationTemplateService templates,
                IOrganizationStructureTransactionRunner transactions,
                OrganizationDbContext organizationDb) =>
            {
                if (Require(
                        context,
                        rbac,
                        organizationId,
                        RbacPermissions.OrganizationTemplateManage,
                        humanOnly: true) is { } failure)
                {
                    return failure;
                }

                if (RequireAudit(audit) is { } unavailable)
                {
                    return unavailable;
                }

                Scope(organizationDb, organizationId);
                var principalId = PrincipalId(context);
                return await ExecuteAsync(async () =>
                {
                    var result = await transactions.RunAsync(
                            ct => templates.ImportVersionAsync(
                                new OrganizationTemplateImport(
                                    organizationId,
                                    request.TemplateId ?? string.Empty,
                                    request.Key ?? string.Empty,
                                    request.Name ?? string.Empty,
                                    request.Description,
                                    request.Visibility ?? OrganizationTemplateVisibilities.Private,
                                    request.VersionNo ?? 0,
                                    request.Changelog,
                                    request.ContentHash ?? string.Empty,
                                    request.Content ?? OrganizationTemplateContent.Empty,
                                    principalId),
                                ct),
                            (version, _) =>
                            {
                                RecordTemplateEvent(
                                    context,
                                    audit,
                                    OrganizationTemplateEventTypes.VersionCreated,
                                    "import",
                                    "organization_template_version",
                                    version.TemplateVersionId,
                                    new
                                    {
                                        organizationId,
                                        templateVersionId = version.TemplateVersionId,
                                        templateId = version.TemplateId,
                                        versionNo = version.VersionNo,
                                        outcome = "success",
                                    },
                                    organizationId);
                                return Task.CompletedTask;
                            },
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Created(
                        $"/api/organizations/{organizationId}/templates/{result.TemplateId}/versions/{result.TemplateVersionId}",
                        VersionDto(result));
                }).ConfigureAwait(false);
            });
    }

    private static void MapVersions(
        WebApplication app,
        RbacService rbac,
        AuditTrail? audit)
    {
        app.MapGet(
            Org + "/templates/{templateId}/versions",
            async (
                string organizationId,
                string templateId,
                HttpContext context,
                IOrganizationTemplateService templates,
                OrganizationDbContext organizationDb) =>
            {
                if (Require(
                        context,
                        rbac,
                        organizationId,
                        RbacPermissions.OrganizationTemplateRead) is { } failure)
                {
                    return failure;
                }

                Scope(organizationDb, organizationId);
                return await ExecuteAsync(async () =>
                {
                    var template = await templates
                        .GetTemplateAsync(templateId, context.RequestAborted)
                        .ConfigureAwait(false);
                    if (template is null)
                    {
                        return TemplateNotFound(templateId);
                    }

                    var rows = await templates
                        .ListVersionsAsync(templateId, context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Ok(new
                    {
                        organizationId,
                        templateId,
                        versions = rows.Select(VersionDto).ToArray(),
                    });
                }).ConfigureAwait(false);
            });

        app.MapPost(
            Org + "/templates/{templateId}/versions",
            async (
                string organizationId,
                string templateId,
                OrganizationTemplateVersionCreateRequest request,
                HttpContext context,
                IOrganizationTemplateService templates,
                IOrganizationStructureTransactionRunner transactions,
                OrganizationDbContext organizationDb) =>
            {
                if (Require(
                        context,
                        rbac,
                        organizationId,
                        RbacPermissions.OrganizationTemplateManage,
                        humanOnly: true) is { } failure)
                {
                    return failure;
                }

                if (RequireAudit(audit) is { } unavailable)
                {
                    return unavailable;
                }

                Scope(organizationDb, organizationId);
                var principalId = PrincipalId(context);
                return await ExecuteAsync(async () =>
                {
                    var result = await transactions.RunAsync(
                            ct => templates.CreateVersionAsync(
                                new OrganizationTemplateCreateVersion(
                                    templateId,
                                    request.Changelog,
                                    principalId),
                                ct),
                            (version, _) =>
                            {
                                RecordTemplateEvent(
                                    context,
                                    audit,
                                    OrganizationTemplateEventTypes.VersionCreated,
                                    "create_version",
                                    "organization_template_version",
                                    version.TemplateVersionId,
                                    new
                                    {
                                        organizationId,
                                        templateId,
                                        templateVersionId = version.TemplateVersionId,
                                        versionNo = version.VersionNo,
                                        outcome = "success",
                                    },
                                    organizationId);
                                return Task.CompletedTask;
                            },
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Created(
                        $"/api/organizations/{organizationId}/templates/{templateId}/versions/{result.TemplateVersionId}",
                        VersionDto(result));
                }).ConfigureAwait(false);
            });

        app.MapGet(
            Org + "/templates/{templateId}/versions/{templateVersionId}",
            async (
                string organizationId,
                string templateId,
                string templateVersionId,
                HttpContext context,
                IOrganizationTemplateService templates,
                OrganizationDbContext organizationDb) =>
            {
                if (Require(
                        context,
                        rbac,
                        organizationId,
                        RbacPermissions.OrganizationTemplateRead) is { } failure)
                {
                    return failure;
                }

                Scope(organizationDb, organizationId);
                return await ExecuteAsync(async () =>
                {
                    var version = await FindVersionAsync(
                            templates,
                            templateId,
                            templateVersionId,
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return version is null
                        ? VersionNotFound(templateVersionId)
                        : Results.Ok(VersionDto(version));
                }).ConfigureAwait(false);
            });

        app.MapGet(
            Org + "/templates/{templateId}/versions/{templateVersionId}/content",
            async (
                string organizationId,
                string templateId,
                string templateVersionId,
                HttpContext context,
                IOrganizationTemplateService templates,
                OrganizationDbContext organizationDb) =>
            {
                if (Require(
                        context,
                        rbac,
                        organizationId,
                        RbacPermissions.OrganizationTemplateRead) is { } failure)
                {
                    return failure;
                }

                Scope(organizationDb, organizationId);
                return await ExecuteAsync(async () =>
                {
                    var version = await FindVersionAsync(
                            templates,
                            templateId,
                            templateVersionId,
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    if (version is null)
                    {
                        return VersionNotFound(templateVersionId);
                    }

                    var content = await templates
                        .GetContentAsync(templateVersionId, context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Ok(new
                    {
                        organizationId,
                        templateId,
                        templateVersionId,
                        content,
                    });
                }).ConfigureAwait(false);
            });

        app.MapPut(
            Org + "/templates/{templateId}/versions/{templateVersionId}/content",
            async (
                string organizationId,
                string templateId,
                string templateVersionId,
                OrganizationTemplateContent content,
                HttpContext context,
                IOrganizationTemplateService templates,
                IOrganizationStructureTransactionRunner transactions,
                OrganizationDbContext organizationDb) =>
            {
                if (Require(
                        context,
                        rbac,
                        organizationId,
                        RbacPermissions.OrganizationTemplateManage,
                        humanOnly: true) is { } failure)
                {
                    return failure;
                }

                if (RequireAudit(audit) is { } unavailable)
                {
                    return unavailable;
                }

                Scope(organizationDb, organizationId);
                var principalId = PrincipalId(context);
                return await ExecuteAsync(async () =>
                {
                    var version = await FindVersionAsync(
                            templates,
                            templateId,
                            templateVersionId,
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    if (version is null)
                    {
                        return VersionNotFound(templateVersionId);
                    }

                    var result = await transactions.RunAsync(
                            ct => templates.UpdateDraftContentAsync(
                                new OrganizationTemplateDraftUpdate(
                                    templateVersionId,
                                    content,
                                    principalId),
                                ct),
                            (updated, _) =>
                            {
                                RecordTemplateEvent(
                                    context,
                                    audit,
                                    "organization.template.draft_content_updated",
                                    "update_content",
                                    "organization_template_version",
                                    updated.TemplateVersionId,
                                    new
                                    {
                                        organizationId,
                                        templateId,
                                        templateVersionId = updated.TemplateVersionId,
                                        outcome = "success",
                                    },
                                    organizationId);
                                return Task.CompletedTask;
                            },
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Ok(VersionDto(result));
                }).ConfigureAwait(false);
            });

        app.MapPost(
            Org + "/templates/{templateId}/versions/{templateVersionId}/draft",
            async (
                string organizationId,
                string templateId,
                string templateVersionId,
                OrganizationTemplateDraftCopyRequest request,
                HttpContext context,
                IOrganizationTemplateService templates,
                IOrganizationStructureTransactionRunner transactions,
                OrganizationDbContext organizationDb) =>
            {
                if (Require(
                        context,
                        rbac,
                        organizationId,
                        RbacPermissions.OrganizationTemplateManage,
                        humanOnly: true) is { } failure)
                {
                    return failure;
                }

                if (RequireAudit(audit) is { } unavailable)
                {
                    return unavailable;
                }

                Scope(organizationDb, organizationId);
                var principalId = PrincipalId(context);
                return await ExecuteAsync(async () =>
                {
                    var source = await FindVersionAsync(
                            templates,
                            templateId,
                            templateVersionId,
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    if (source is null)
                    {
                        return VersionNotFound(templateVersionId);
                    }

                    var result = await transactions.RunAsync(
                            ct => templates.CreateDraftFromPublishedAsync(
                                new OrganizationTemplateDraftFromPublished(
                                    templateVersionId,
                                    request.Changelog,
                                    principalId),
                                ct),
                            (version, _) =>
                            {
                                RecordTemplateEvent(
                                    context,
                                    audit,
                                    OrganizationTemplateEventTypes.VersionCreated,
                                    "create_draft",
                                    "organization_template_version",
                                    version.TemplateVersionId,
                                    new
                                    {
                                        organizationId,
                                        templateId,
                                        templateVersionId = version.TemplateVersionId,
                                        sourceVersionId = templateVersionId,
                                        versionNo = version.VersionNo,
                                        outcome = "success",
                                    },
                                    organizationId);
                                return Task.CompletedTask;
                            },
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Created(
                        $"/api/organizations/{organizationId}/templates/{templateId}/versions/{result.TemplateVersionId}",
                        VersionDto(result));
                }).ConfigureAwait(false);
            });

        app.MapPost(
            Org + "/templates/{templateId}/versions/{templateVersionId}/publish",
            async (
                string organizationId,
                string templateId,
                string templateVersionId,
                HttpContext context,
                IOrganizationTemplateService templates,
                IOrganizationStructureTransactionRunner transactions,
                OrganizationDbContext organizationDb) =>
            {
                if (Require(
                        context,
                        rbac,
                        organizationId,
                        RbacPermissions.OrganizationTemplateManage,
                        humanOnly: true) is { } failure)
                {
                    return failure;
                }

                if (RequireAudit(audit) is { } unavailable)
                {
                    return unavailable;
                }

                Scope(organizationDb, organizationId);
                var principalId = PrincipalId(context);
                return await ExecuteAsync(async () =>
                {
                    var draft = await FindVersionAsync(
                            templates,
                            templateId,
                            templateVersionId,
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    if (draft is null)
                    {
                        return VersionNotFound(templateVersionId);
                    }

                    var result = await transactions.RunAsync(
                            ct => templates.PublishVersionAsync(
                                new OrganizationTemplatePublish(templateVersionId, principalId),
                                ct),
                            (version, _) =>
                            {
                                RecordTemplateEvent(
                                    context,
                                    audit,
                                    OrganizationTemplateEventTypes.VersionPublished,
                                    "publish",
                                    "organization_template_version",
                                    version.TemplateVersionId,
                                    new
                                    {
                                        organizationId,
                                        templateId,
                                        templateVersionId = version.TemplateVersionId,
                                        versionNo = version.VersionNo,
                                        contentHash = version.ContentHash,
                                        outcome = "success",
                                    },
                                    organizationId);
                                return Task.CompletedTask;
                            },
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Ok(VersionDto(result));
                }).ConfigureAwait(false);
            });

        app.MapDelete(
            Org + "/templates/{templateId}/versions/{templateVersionId}",
            async (
                string organizationId,
                string templateId,
                string templateVersionId,
                int? expectedRowVersion,
                HttpContext context,
                IOrganizationTemplateService templates,
                IOrganizationStructureTransactionRunner transactions,
                OrganizationDbContext organizationDb) =>
            {
                if (Require(
                        context,
                        rbac,
                        organizationId,
                        RbacPermissions.OrganizationTemplateManage,
                        humanOnly: true) is { } failure)
                {
                    return failure;
                }

                if (RequireAudit(audit) is { } unavailable)
                {
                    return unavailable;
                }

                if (RequireRowVersion(expectedRowVersion) is { } rowError)
                {
                    return rowError;
                }

                Scope(organizationDb, organizationId);
                var principalId = PrincipalId(context);
                return await ExecuteAsync(async () =>
                {
                    var draft = await FindVersionAsync(
                            templates,
                            templateId,
                            templateVersionId,
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    if (draft is null)
                    {
                        return VersionNotFound(templateVersionId);
                    }

                    await transactions.RunAsync(
                            async ct =>
                            {
                                await templates
                                    .DeleteDraftVersionAsync(
                                        new OrganizationTemplateVersionDelete(
                                            templateVersionId,
                                            expectedRowVersion!.Value,
                                            principalId),
                                        ct)
                                    .ConfigureAwait(false);
                                return true;
                            },
                            (_, _) =>
                            {
                                RecordTemplateEvent(
                                    context,
                                    audit,
                                    OrganizationTemplateEventTypes.VersionDeleted,
                                    "delete_draft",
                                    "organization_template_version",
                                    templateVersionId,
                                    new
                                    {
                                        organizationId,
                                        templateId,
                                        templateVersionId,
                                        outcome = "success",
                                    },
                                    organizationId);
                                return Task.CompletedTask;
                            },
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.NoContent();
                }).ConfigureAwait(false);
            });

        app.MapGet(
            Org + "/templates/{templateId}/versions/{templateVersionId}/export",
            async (
                string organizationId,
                string templateId,
                string templateVersionId,
                HttpContext context,
                IOrganizationTemplateService templates,
                OrganizationDbContext organizationDb) =>
            {
                if (Require(
                        context,
                        rbac,
                        organizationId,
                        RbacPermissions.OrganizationTemplateRead) is { } failure)
                {
                    return failure;
                }

                Scope(organizationDb, organizationId);
                return await ExecuteAsync(async () =>
                {
                    var version = await FindVersionAsync(
                            templates,
                            templateId,
                            templateVersionId,
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    if (version is null)
                    {
                        return VersionNotFound(templateVersionId);
                    }

                    var document = await templates
                        .ExportVersionAsync(templateVersionId, context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Ok(document);
                }).ConfigureAwait(false);
            });
    }

    private static void MapInstantiation(
        WebApplication app,
        RbacService rbac,
        AuditTrail? audit)
    {
        app.MapPost(
            Org + "/templates/{templateId}/instantiate/preview",
            async (
                string organizationId,
                string templateId,
                OrganizationTemplateInstantiateRequest request,
                HttpContext context,
                IOrganizationTemplateService templates,
                IOrganizationTemplateInstantiationService instantiation,
                IOrganizationStructureTransactionRunner transactions,
                OrganizationDbContext organizationDb) =>
            {
                if (Require(
                        context,
                        rbac,
                        organizationId,
                        RbacPermissions.OrganizationTemplateManage,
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

                Scope(organizationDb, organizationId);
                var principalId = PrincipalId(context);
                return await ExecuteAsync(async () =>
                {
                    var versionId = request.TemplateVersionId ?? string.Empty;
                    var version = await FindVersionAsync(
                            templates,
                            templateId,
                            versionId,
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    if (version is null)
                    {
                        return VersionNotFound(versionId);
                    }

                    var preview = await transactions.RunAsync(
                            ct => instantiation.PreviewAsync(
                                new TemplateInstantiationRequest(
                                    organizationId,
                                    versionId,
                                    request.AdoptionId,
                                    request.Mode ?? OrganizationTemplateInstantiationModes.Initial,
                                    effectiveFrom,
                                    principalId),
                                ct),
                            (result, _) =>
                            {
                                RecordTemplateEvent(
                                    context,
                                    audit,
                                    OrganizationTemplateEventTypes.InstantiationPreviewed,
                                    "preview_instantiation",
                                    "template_instantiation",
                                    result.InstantiationId,
                                    new
                                    {
                                        organizationId,
                                        templateId,
                                        templateVersionId = versionId,
                                        instantiationId = result.InstantiationId,
                                        conflicts = result.Conflicts.Count,
                                        outcome = "success",
                                    },
                                    organizationId);
                                return Task.CompletedTask;
                            },
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Ok(preview);
                }).ConfigureAwait(false);
            });

        app.MapPost(
            Org + "/templates/{templateId}/instantiate/apply",
            async (
                string organizationId,
                string templateId,
                OrganizationTemplateInstantiateRequest request,
                HttpContext context,
                IOrganizationTemplateService templates,
                IOrganizationTemplateInstantiationService instantiation,
                OrganizationDbContext organizationDb) =>
            {
                if (Require(
                        context,
                        rbac,
                        organizationId,
                        RbacPermissions.OrganizationTemplateManage,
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

                Scope(organizationDb, organizationId);
                var principalId = PrincipalId(context);
                return await ExecuteAsync(async () =>
                {
                    var versionId = request.TemplateVersionId ?? string.Empty;
                    var version = await FindVersionAsync(
                            templates,
                            templateId,
                            versionId,
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    if (version is null)
                    {
                        return VersionNotFound(versionId);
                    }

                    var result = await instantiation
                        .ApplyAsync(
                            new TemplateInstantiationRequest(
                                organizationId,
                                versionId,
                                request.AdoptionId,
                                request.Mode ?? OrganizationTemplateInstantiationModes.Initial,
                                effectiveFrom,
                                principalId),
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    RecordTemplateEvent(
                        context,
                        audit,
                        OrganizationTemplateEventTypes.InstantiationApplied,
                        "apply_instantiation",
                        "template_instantiation",
                        result.Instantiation.InstantiationId,
                        new
                        {
                            organizationId,
                            templateId,
                            templateVersionId = versionId,
                            instantiationId = result.Instantiation.InstantiationId,
                            created = result.Created.Count,
                            outcome = "success",
                        },
                        organizationId);
                    return Results.Ok(result);
                }).ConfigureAwait(false);
            });
    }

    private static void MapAdoptions(
        WebApplication app,
        RbacService rbac,
        AuditTrail? audit)
    {
        app.MapGet(
            Org + "/template-adoptions",
            async (
                string organizationId,
                HttpContext context,
                IOrganizationTemplateAdoptionService adoptions,
                OrganizationDbContext organizationDb) =>
            {
                if (Require(
                        context,
                        rbac,
                        organizationId,
                        RbacPermissions.OrganizationTemplateRead) is { } failure)
                {
                    return failure;
                }

                Scope(organizationDb, organizationId);
                return await ExecuteAsync(async () =>
                {
                    var rows = await adoptions
                        .ListAdoptionsAsync(organizationId, context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Ok(new
                    {
                        organizationId,
                        adoptions = rows.Select(AdoptionDto).ToArray(),
                    });
                }).ConfigureAwait(false);
            });

        app.MapPost(
            Org + "/template-adoptions",
            async (
                string organizationId,
                OrganizationTemplateAdoptionCreateRequest request,
                HttpContext context,
                IOrganizationTemplateAdoptionService adoptions,
                IOrganizationStructureTransactionRunner transactions,
                OrganizationDbContext organizationDb) =>
            {
                if (Require(
                        context,
                        rbac,
                        organizationId,
                        RbacPermissions.OrganizationTemplateManage,
                        humanOnly: true) is { } failure)
                {
                    return failure;
                }

                if (RequireAudit(audit) is { } unavailable)
                {
                    return unavailable;
                }

                Scope(organizationDb, organizationId);
                var principalId = PrincipalId(context);
                return await ExecuteAsync(async () =>
                {
                    var result = await transactions.RunAsync(
                            ct => adoptions.AdoptAsync(
                                new TemplateAdoptionCreate(
                                    organizationId,
                                    request.TemplateVersionId ?? string.Empty,
                                    principalId),
                                ct),
                            (adoption, _) =>
                            {
                                RecordTemplateEvent(
                                    context,
                                    audit,
                                    OrganizationTemplateEventTypes.AdoptionCreated,
                                    "adopt",
                                    "template_adoption",
                                    adoption.AdoptionId,
                                    new
                                    {
                                        organizationId,
                                        adoptionId = adoption.AdoptionId,
                                        templateVersionId = adoption.TemplateVersionId,
                                        outcome = "success",
                                    },
                                    organizationId);
                                return Task.CompletedTask;
                            },
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Created(
                        $"/api/organizations/{organizationId}/template-adoptions/{result.AdoptionId}",
                        AdoptionDto(result));
                }).ConfigureAwait(false);
            });

        app.MapPost(
            Org + "/template-adoptions/{adoptionId}/withdraw",
            async (
                string organizationId,
                string adoptionId,
                OrganizationTemplateRowVersionRequest request,
                HttpContext context,
                IOrganizationTemplateAdoptionService adoptions,
                IOrganizationStructureTransactionRunner transactions,
                OrganizationDbContext organizationDb) =>
            {
                if (Require(
                        context,
                        rbac,
                        organizationId,
                        RbacPermissions.OrganizationTemplateManage,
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

                Scope(organizationDb, organizationId);
                var principalId = PrincipalId(context);
                return await ExecuteAsync(async () =>
                {
                    var result = await transactions.RunAsync(
                            ct => adoptions.WithdrawAdoptionAsync(
                                new TemplateAdoptionWithdraw(
                                    organizationId,
                                    adoptionId,
                                    request.ExpectedRowVersion!.Value,
                                    principalId),
                                ct),
                            (adoption, _) =>
                            {
                                RecordTemplateEvent(
                                    context,
                                    audit,
                                    OrganizationTemplateEventTypes.AdoptionWithdrawn,
                                    "withdraw",
                                    "template_adoption",
                                    adoption.AdoptionId,
                                    new
                                    {
                                        organizationId,
                                        adoptionId = adoption.AdoptionId,
                                        outcome = "success",
                                    },
                                    organizationId);
                                return Task.CompletedTask;
                            },
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Ok(AdoptionDto(result));
                }).ConfigureAwait(false);
            });
    }

    private static void MapProposals(
        WebApplication app,
        RbacService rbac,
        AuditTrail? audit)
    {
        app.MapGet(
            Org + "/template-update-proposals",
            async (
                string organizationId,
                HttpContext context,
                IOrganizationTemplateAdoptionService proposals,
                OrganizationDbContext organizationDb) =>
            {
                if (Require(
                        context,
                        rbac,
                        organizationId,
                        RbacPermissions.OrganizationTemplateRead) is { } failure)
                {
                    return failure;
                }

                Scope(organizationDb, organizationId);
                return await ExecuteAsync(async () =>
                {
                    var rows = await proposals
                        .ListProposalsAsync(organizationId, context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Ok(new
                    {
                        organizationId,
                        proposals = rows.Select(ProposalDto).ToArray(),
                    });
                }).ConfigureAwait(false);
            });

        app.MapGet(
            Org + "/template-update-proposals/{proposalId}",
            async (
                string organizationId,
                string proposalId,
                HttpContext context,
                IOrganizationTemplateAdoptionService proposals,
                OrganizationDbContext organizationDb) =>
            {
                if (Require(
                        context,
                        rbac,
                        organizationId,
                        RbacPermissions.OrganizationTemplateRead) is { } failure)
                {
                    return failure;
                }

                Scope(organizationDb, organizationId);
                return await ExecuteAsync(async () =>
                {
                    var proposal = await proposals
                        .GetProposalAsync(
                            organizationId,
                            proposalId,
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return proposal is null
                        ? Results.Json(
                            new
                            {
                                error = $"Template update proposal '{proposalId}' was not found.",
                                code = OrganizationTemplateErrorCodes.NotFound,
                            },
                            statusCode: StatusCodes.Status404NotFound)
                        : Results.Ok(ProposalDto(proposal));
                }).ConfigureAwait(false);
            });

        app.MapPost(
            Org + "/template-update-proposals",
            async (
                string organizationId,
                OrganizationTemplateProposalCreateRequest request,
                HttpContext context,
                IOrganizationTemplateAdoptionService proposals,
                IOrganizationStructureTransactionRunner transactions,
                OrganizationDbContext organizationDb) =>
            {
                if (Require(
                        context,
                        rbac,
                        organizationId,
                        RbacPermissions.OrganizationTemplateManage,
                        humanOnly: true) is { } failure)
                {
                    return failure;
                }

                if (RequireAudit(audit) is { } unavailable)
                {
                    return unavailable;
                }

                Scope(organizationDb, organizationId);
                var principalId = PrincipalId(context);
                return await ExecuteAsync(async () =>
                {
                    var result = await transactions.RunAsync(
                            ct => proposals.CreateProposalAsync(
                                new TemplateUpdateProposalCreate(
                                    organizationId,
                                    request.AdoptionId ?? string.Empty,
                                    request.ToVersionId ?? string.Empty,
                                    principalId),
                                ct),
                            (proposal, _) =>
                            {
                                RecordTemplateEvent(
                                    context,
                                    audit,
                                    OrganizationTemplateEventTypes.ProposalCreated,
                                    "create_proposal",
                                    "template_update_proposal",
                                    proposal.ProposalId,
                                    new
                                    {
                                        organizationId,
                                        proposalId = proposal.ProposalId,
                                        adoptionId = proposal.AdoptionId,
                                        outcome = "success",
                                    },
                                    organizationId);
                                return Task.CompletedTask;
                            },
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Created(
                        $"/api/organizations/{organizationId}/template-update-proposals/{result.ProposalId}",
                        ProposalDto(result));
                }).ConfigureAwait(false);
            });

        app.MapPost(
            Org + "/template-update-proposals/{proposalId}/preview",
            async (
                string organizationId,
                string proposalId,
                HttpContext context,
                IOrganizationTemplateAdoptionService proposals,
                IOrganizationStructureTransactionRunner transactions,
                OrganizationDbContext organizationDb) =>
            {
                if (Require(
                        context,
                        rbac,
                        organizationId,
                        RbacPermissions.OrganizationTemplateManage,
                        humanOnly: true) is { } failure)
                {
                    return failure;
                }

                if (RequireAudit(audit) is { } unavailable)
                {
                    return unavailable;
                }

                Scope(organizationDb, organizationId);
                return await ExecuteAsync(async () =>
                {
                    var preview = await transactions.RunAsync(
                            ct => proposals.PreviewProposalAsync(
                                organizationId,
                                proposalId,
                                ct),
                            (result, _) =>
                            {
                                RecordTemplateEvent(
                                    context,
                                    audit,
                                    OrganizationTemplateEventTypes.ProposalPreviewed,
                                    "preview_proposal",
                                    "template_update_proposal",
                                    result.Proposal.ProposalId,
                                    new
                                    {
                                        organizationId,
                                        proposalId = result.Proposal.ProposalId,
                                        changes = result.Diff.Count,
                                        outcome = "success",
                                    },
                                    organizationId);
                                return Task.CompletedTask;
                            },
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Ok(new
                    {
                        proposal = ProposalDto(preview.Proposal),
                        diff = preview.Diff.Select(item => new
                        {
                            kind = item.Kind,
                            elementKey = item.ElementKey,
                            change = item.Change,
                            field = item.Field,
                            before = item.Before,
                            after = item.After,
                        }).ToArray(),
                    });
                }).ConfigureAwait(false);
            });

        app.MapPost(
            Org + "/template-update-proposals/{proposalId}/approve",
            async (
                string organizationId,
                string proposalId,
                OrganizationTemplateRowVersionRequest request,
                HttpContext context,
                IOrganizationTemplateAdoptionService proposals,
                IOrganizationStructureTransactionRunner transactions,
                OrganizationDbContext organizationDb) =>
            {
                if (Require(
                        context,
                        rbac,
                        organizationId,
                        RbacPermissions.OrganizationTemplateManage,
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

                Scope(organizationDb, organizationId);
                var principalId = PrincipalId(context);
                return await ExecuteAsync(async () =>
                {
                    var result = await transactions.RunAsync(
                            ct => proposals.ApproveProposalAsync(
                                new TemplateUpdateProposalDecision(
                                    organizationId,
                                    proposalId,
                                    request.ExpectedRowVersion!.Value,
                                    principalId),
                                ct),
                            (proposal, _) =>
                            {
                                RecordTemplateEvent(
                                    context,
                                    audit,
                                    OrganizationTemplateEventTypes.ProposalApproved,
                                    "approve_proposal",
                                    "template_update_proposal",
                                    proposal.ProposalId,
                                    new
                                    {
                                        organizationId,
                                        proposalId = proposal.ProposalId,
                                        outcome = "success",
                                    },
                                    organizationId);
                                return Task.CompletedTask;
                            },
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Ok(ProposalDto(result));
                }).ConfigureAwait(false);
            });

        app.MapPost(
            Org + "/template-update-proposals/{proposalId}/apply",
            async (
                string organizationId,
                string proposalId,
                OrganizationTemplateRowVersionRequest request,
                HttpContext context,
                IOrganizationTemplateAdoptionService proposals,
                OrganizationDbContext organizationDb) =>
            {
                if (Require(
                        context,
                        rbac,
                        organizationId,
                        RbacPermissions.OrganizationTemplateManage,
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

                Scope(organizationDb, organizationId);
                var principalId = PrincipalId(context);
                return await ExecuteAsync(async () =>
                {
                    var result = await proposals
                        .ApplyProposalAsync(
                            new TemplateUpdateProposalDecision(
                                organizationId,
                                proposalId,
                                request.ExpectedRowVersion!.Value,
                                principalId),
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    RecordTemplateEvent(
                        context,
                        audit,
                        OrganizationTemplateEventTypes.ProposalApplied,
                        "apply_proposal",
                        "template_update_proposal",
                        result.Proposal.ProposalId,
                        new
                        {
                            organizationId,
                            proposalId = result.Proposal.ProposalId,
                            instantiationId = result.Instantiation.Instantiation.InstantiationId,
                            applied = result.AppliedDiff.Count,
                            outcome = "success",
                        },
                        organizationId);
                    return Results.Ok(new
                    {
                        proposal = ProposalDto(result.Proposal),
                        instantiation = result.Instantiation,
                        appliedDiff = result.AppliedDiff.Select(item => new
                        {
                            kind = item.Kind,
                            elementKey = item.ElementKey,
                            change = item.Change,
                            field = item.Field,
                            before = item.Before,
                            after = item.After,
                        }).ToArray(),
                    });
                }).ConfigureAwait(false);
            });
    }

    private static IResult? RequirePlatformRead(
        HttpContext context,
        RbacService rbac,
        OrganizationDbContext organizationDb,
        out string? activeOrganizationId)
    {
        activeOrganizationId = null;
        if (RbacEndpointSupport.Principal(context) is not { } principal)
        {
            return Results.Json(
                new { error = "Authentication required." },
                statusCode: StatusCodes.Status401Unauthorized);
        }

        activeOrganizationId = rbac.EffectiveActiveOrganizationId(principal);
        if (string.IsNullOrWhiteSpace(activeOrganizationId))
        {
            return RbacEndpointSupport.Forbidden();
        }

        organizationDb.UseScope(DataScope.ForOrganization(activeOrganizationId));
        return null;
    }

    private static bool IsPlatformTemplate(OrganizationTemplateRecord? template) =>
        template is not null
        && template.OwnerOrganizationId is null
        && string.Equals(
            template.Visibility,
            OrganizationTemplateVisibilities.Platform,
            StringComparison.Ordinal);

    private static void MapPlatformRead(WebApplication app, RbacService rbac)
    {
        app.MapGet(
            "/api/templates",
            async (
                HttpContext context,
                IOrganizationTemplateService templates,
                OrganizationDbContext organizationDb) =>
            {
                if (RequirePlatformRead(
                        context,
                        rbac,
                        organizationDb,
                        out _) is { } failure)
                {
                    return failure;
                }

                return await ExecuteAsync(async () =>
                {
                    var rows = await templates
                        .ListTemplatesAsync(null, false, context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Ok(new
                    {
                        templates = rows.Select(TemplateDto).ToArray(),
                    });
                }).ConfigureAwait(false);
            });

        app.MapGet(
            "/api/templates/{templateId}",
            async (
                string templateId,
                HttpContext context,
                IOrganizationTemplateService templates,
                OrganizationDbContext organizationDb) =>
            {
                if (RequirePlatformRead(
                        context,
                        rbac,
                        organizationDb,
                        out _) is { } failure)
                {
                    return failure;
                }

                return await ExecuteAsync(async () =>
                {
                    var template = await templates
                        .GetTemplateAsync(templateId, context.RequestAborted)
                        .ConfigureAwait(false);
                    return IsPlatformTemplate(template)
                        ? Results.Ok(TemplateDto(template!))
                        : TemplateNotFound(templateId);
                }).ConfigureAwait(false);
            });

        app.MapGet(
            "/api/templates/{templateId}/versions",
            async (
                string templateId,
                HttpContext context,
                IOrganizationTemplateService templates,
                OrganizationDbContext organizationDb) =>
            {
                if (RequirePlatformRead(
                        context,
                        rbac,
                        organizationDb,
                        out _) is { } failure)
                {
                    return failure;
                }

                return await ExecuteAsync(async () =>
                {
                    var template = await templates
                        .GetTemplateAsync(templateId, context.RequestAborted)
                        .ConfigureAwait(false);
                    if (!IsPlatformTemplate(template))
                    {
                        return TemplateNotFound(templateId);
                    }

                    var rows = await templates
                        .ListVersionsAsync(templateId, context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Ok(new
                    {
                        templateId,
                        versions = rows.Select(VersionDto).ToArray(),
                    });
                }).ConfigureAwait(false);
            });

        app.MapGet(
            "/api/templates/{templateId}/versions/{templateVersionId}",
            async (
                string templateId,
                string templateVersionId,
                HttpContext context,
                IOrganizationTemplateService templates,
                OrganizationDbContext organizationDb) =>
            {
                if (RequirePlatformRead(
                        context,
                        rbac,
                        organizationDb,
                        out _) is { } failure)
                {
                    return failure;
                }

                return await ExecuteAsync(async () =>
                {
                    var template = await templates
                        .GetTemplateAsync(templateId, context.RequestAborted)
                        .ConfigureAwait(false);
                    if (!IsPlatformTemplate(template))
                    {
                        return TemplateNotFound(templateId);
                    }

                    var version = await FindVersionAsync(
                            templates,
                            templateId,
                            templateVersionId,
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return version is null
                        ? VersionNotFound(templateVersionId)
                        : Results.Ok(VersionDto(version));
                }).ConfigureAwait(false);
            });

        app.MapGet(
            "/api/templates/{templateId}/versions/{templateVersionId}/content",
            async (
                string templateId,
                string templateVersionId,
                HttpContext context,
                IOrganizationTemplateService templates,
                OrganizationDbContext organizationDb) =>
            {
                if (RequirePlatformRead(
                        context,
                        rbac,
                        organizationDb,
                        out _) is { } failure)
                {
                    return failure;
                }

                return await ExecuteAsync(async () =>
                {
                    var template = await templates
                        .GetTemplateAsync(templateId, context.RequestAborted)
                        .ConfigureAwait(false);
                    if (!IsPlatformTemplate(template))
                    {
                        return TemplateNotFound(templateId);
                    }

                    var version = await FindVersionAsync(
                            templates,
                            templateId,
                            templateVersionId,
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    if (version is null)
                    {
                        return VersionNotFound(templateVersionId);
                    }

                    var content = await templates
                        .GetContentAsync(templateVersionId, context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Ok(new
                    {
                        templateId,
                        templateVersionId,
                        content,
                    });
                }).ConfigureAwait(false);
            });

        app.MapGet(
            "/api/templates/{templateId}/versions/{templateVersionId}/export",
            async (
                string templateId,
                string templateVersionId,
                HttpContext context,
                IOrganizationTemplateService templates,
                OrganizationDbContext organizationDb) =>
            {
                if (RequirePlatformRead(
                        context,
                        rbac,
                        organizationDb,
                        out _) is { } failure)
                {
                    return failure;
                }

                return await ExecuteAsync(async () =>
                {
                    var template = await templates
                        .GetTemplateAsync(templateId, context.RequestAborted)
                        .ConfigureAwait(false);
                    if (!IsPlatformTemplate(template))
                    {
                        return TemplateNotFound(templateId);
                    }

                    var version = await FindVersionAsync(
                            templates,
                            templateId,
                            templateVersionId,
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    if (version is null)
                    {
                        return VersionNotFound(templateVersionId);
                    }

                    var document = await templates
                        .ExportVersionAsync(templateVersionId, context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Ok(document);
                }).ConfigureAwait(false);
            });
    }
}
