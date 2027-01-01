using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using CronusFlow.App.Audit;
using CronusFlow.Data;
using CronusFlow.Organization;
using CronusFlow.Organization.Data;

namespace CronusFlow.App.Security;

internal sealed record GovernanceRoleCreateRequest(
    string? Code,
    string? Name,
    string? Description,
    string? ScopeKind,
    string? SourceTemplateVersionId,
    string? SourceTemplateElementKey);

internal sealed record GovernanceArchiveRequest(int? ExpectedRowVersion);

internal sealed record GovernanceRoleAuthorityBindingRequest(
    string? AuthorityId,
    string? ConstraintJson);

internal sealed record GovernanceRoleAuthoritiesReplaceRequest(
    IReadOnlyList<GovernanceRoleAuthorityBindingRequest>? Authorities);

internal sealed record GovernanceRoleResponsibilitiesReplaceRequest(
    IReadOnlyList<string>? ResponsibilityIds);

internal sealed record GovernanceRoleAssignmentCreateRequest(
    string? OrgRoleId,
    string? HolderKind,
    string? HumanMemberId,
    string? AgentId,
    string? ScopeKind,
    string? ScopeUnitId,
    string? EffectiveFrom,
    string? EffectiveTo,
    string? Notes);

internal sealed record GovernanceRoleAssignmentEndRequest(
    string? EffectiveTo,
    int? ExpectedRowVersion,
    string? Reason);

internal sealed record GovernanceResponsibilityCreateRequest(
    string? Code,
    string? Title,
    string? Description,
    string? Category);

internal sealed record GovernanceResponsibilityAssignmentCreateRequest(
    string? ResponsibilityId,
    string? TargetKind,
    string? OrgRoleId,
    string? ScopeUnitId,
    string? PositionId,
    string? HumanMemberId,
    string? AgentId,
    string? EffectiveFrom,
    string? EffectiveTo,
    string? Source);

internal sealed record GovernanceResponsibilityAssignmentEndRequest(
    string? EffectiveTo,
    int? ExpectedRowVersion);

internal sealed record GovernanceAuthorityCreateRequest(
    string? AuthorityCode,
    string? Title,
    string? Description,
    string? ActionScope,
    bool? RequiresHuman,
    bool? IncludeAncestorUnitScopes);

internal sealed record GovernanceAuthorityCheckApiRequest(
    string? ActorKind,
    string? ActorId,
    string? AuthorityCode,
    string? TargetKind,
    string? TargetUnitId,
    string? ConstraintsJson,
    string? AsOfDate);

/// <summary>Additive organizational role, responsibility and authority routes.</summary>
internal static class GovernanceEndpoints
{
    private const string Org = "/api/organizations/{organizationId}";

    public static void Map(
        WebApplication app,
        RbacService rbac,
        AuditTrail? audit)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(rbac);

        MapOrganizationalRoles(app, rbac, audit);
        MapResponsibilities(app, rbac, audit);
        MapAuthorities(app, rbac, audit);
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

    private static void RecordGovernanceEvent(
        HttpContext context,
        AuditTrail? audit,
        OrganizationGovernanceDomainEvent domainEvent)
    {
        AuditEndpointSupport.Record(
            context,
            audit,
            domainEvent.EventType,
            "workforce",
            domainEvent.Action,
            "success",
            "info",
            domainEvent.EntityType,
            domainEvent.EntityId,
            new
            {
                organizationId = domainEvent.OrganizationId,
                entityType = domainEvent.EntityType,
                entityId = domainEvent.EntityId,
                action = domainEvent.Action,
                actorPrincipalId = domainEvent.ActorPrincipalId,
                outcome = "success",
            },
            domainEvent.Reason,
            organizationId: domainEvent.OrganizationId);
    }

    private static bool TryParseDate(string? value, out DateOnly date) =>
        DateOnly.TryParseExact(
            value?.Trim(),
            "yyyy-MM-dd",
            System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None,
            out date);

    private static bool TryRequiredDate(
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

    private static bool TryOptionalDate(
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

    private static IResult? RequireAudit(AuditTrail? audit) =>
        AuditEndpointSupport.EnsureAvailable(audit);

    private static IResult? RequireRowVersion(int? expectedRowVersion) =>
        expectedRowVersion is null
            ? Results.BadRequest(new { error = "expectedRowVersion is required." })
            : null;

    private static void MapOrganizationalRoles(
        WebApplication app,
        RbacService rbac,
        AuditTrail? audit)
    {
        app.MapGet(
            Org + "/organizational-roles",
            async (
                string organizationId,
                bool? includeArchived,
                HttpContext context,
                IOrganizationGovernanceService governance,
                OrganizationDbContext organizationDb) =>
            {
                if (Require(
                        context,
                        rbac,
                        organizationId,
                        RbacPermissions.OrganizationStructureRead) is { } failure)
                {
                    return failure;
                }

                Scope(organizationDb, organizationId);
                return await ExecuteAsync(async () =>
                {
                    var rows = await governance.ListRolesAsync(
                            organizationId,
                            includeArchived ?? false,
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Ok(new
                    {
                        organizationId,
                        organizationalRoles = rows.Select(RoleDto).ToArray(),
                    });
                }).ConfigureAwait(false);
            });

        app.MapPost(
            Org + "/organizational-roles",
            async (
                string organizationId,
                GovernanceRoleCreateRequest request,
                HttpContext context,
                IOrganizationGovernanceService governance,
                IOrganizationStructureTransactionRunner transactions,
                OrganizationDbContext organizationDb) =>
            {
                if (Require(
                        context,
                        rbac,
                        organizationId,
                        RbacPermissions.GovernanceManage,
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
                            ct => governance.CreateRoleAsync(
                                new OrganizationalRoleCreate(
                                    organizationId,
                                    request.Code ?? string.Empty,
                                    request.Name ?? string.Empty,
                                    request.Description,
                                    request.ScopeKind ?? string.Empty,
                                    request.SourceTemplateVersionId,
                                    request.SourceTemplateElementKey,
                                    principalId),
                                ct),
                            (change, _) =>
                            {
                                RecordGovernanceEvent(context, audit, change.Event);
                                return Task.CompletedTask;
                            },
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Created(
                        $"{Org.Replace("{organizationId}", organizationId)}/organizational-roles/{result.Record.OrgRoleId}",
                        RoleDto(result.Record));
                }).ConfigureAwait(false);
            });

        app.MapGet(
            Org + "/organizational-roles/{roleId}",
            async (
                string organizationId,
                string roleId,
                HttpContext context,
                IOrganizationGovernanceService governance,
                OrganizationDbContext organizationDb) =>
            {
                if (Require(
                        context,
                        rbac,
                        organizationId,
                        RbacPermissions.OrganizationStructureRead) is { } failure)
                {
                    return failure;
                }

                Scope(organizationDb, organizationId);
                return await ExecuteAsync(async () =>
                {
                    var role = await governance.GetRoleAsync(
                            organizationId,
                            roleId,
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return role is null
                        ? NotFound("organizational role", roleId)
                        : Results.Ok(RoleDto(role));
                }).ConfigureAwait(false);
            });

        app.MapPost(
            Org + "/organizational-roles/{roleId}/archive",
            async (
                string organizationId,
                string roleId,
                GovernanceArchiveRequest request,
                HttpContext context,
                IOrganizationGovernanceService governance,
                IOrganizationStructureTransactionRunner transactions,
                OrganizationDbContext organizationDb) =>
            {
                if (Require(
                        context,
                        rbac,
                        organizationId,
                        RbacPermissions.GovernanceManage,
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
                            ct => governance.ArchiveRoleAsync(
                                new GovernanceDefinitionArchive(
                                    organizationId,
                                    roleId,
                                    request.ExpectedRowVersion!.Value,
                                    principalId),
                                ct),
                            (change, _) =>
                            {
                                RecordGovernanceEvent(context, audit, change.Event);
                                return Task.CompletedTask;
                            },
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Ok(RoleDto(result.Record));
                }).ConfigureAwait(false);
            });

        app.MapGet(
            Org + "/organizational-roles/{roleId}/authorities",
            async (
                string organizationId,
                string roleId,
                HttpContext context,
                IOrganizationGovernanceService governance,
                OrganizationDbContext organizationDb) =>
            {
                if (Require(
                        context,
                        rbac,
                        organizationId,
                        RbacPermissions.OrganizationStructureRead) is { } failure)
                {
                    return failure;
                }

                Scope(organizationDb, organizationId);
                return await ExecuteAsync(async () =>
                {
                    var rows = await governance.ListRoleAuthoritiesAsync(
                            organizationId,
                            roleId,
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Ok(new
                    {
                        organizationId,
                        roleId,
                        authorities = rows.Select(RoleAuthorityDto).ToArray(),
                    });
                }).ConfigureAwait(false);
            });

        app.MapPut(
            Org + "/organizational-roles/{roleId}/authorities",
            async (
                string organizationId,
                string roleId,
                GovernanceRoleAuthoritiesReplaceRequest request,
                HttpContext context,
                IOrganizationGovernanceService governance,
                IOrganizationStructureTransactionRunner transactions,
                OrganizationDbContext organizationDb) =>
            {
                if (Require(
                        context,
                        rbac,
                        organizationId,
                        RbacPermissions.GovernanceManage,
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
                    var bindings = (request.Authorities ?? [])
                        .Select(item => new RoleAuthorityBinding(
                            item.AuthorityId ?? string.Empty,
                            item.ConstraintJson))
                        .ToArray();
                    var result = await transactions.RunAsync(
                            ct => governance.ReplaceRoleAuthoritiesAsync(
                                new OrganizationalRoleAuthoritiesReplace(
                                    organizationId,
                                    roleId,
                                    bindings,
                                    principalId),
                                ct),
                            (change, _) =>
                            {
                                RecordGovernanceEvent(context, audit, change.Event);
                                return Task.CompletedTask;
                            },
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Ok(new
                    {
                        organizationId,
                        roleId,
                        authorities = result.Record.Select(RoleAuthorityDto).ToArray(),
                    });
                }).ConfigureAwait(false);
            });

        app.MapDelete(
            Org + "/organizational-roles/{roleId}/authorities",
            async (
                string organizationId,
                string roleId,
                HttpContext context,
                IOrganizationGovernanceService governance,
                IOrganizationStructureTransactionRunner transactions,
                OrganizationDbContext organizationDb) =>
            {
                if (Require(
                        context,
                        rbac,
                        organizationId,
                        RbacPermissions.GovernanceManage,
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
                            ct => governance.ReplaceRoleAuthoritiesAsync(
                                new OrganizationalRoleAuthoritiesReplace(
                                    organizationId,
                                    roleId,
                                    [],
                                    principalId),
                                ct),
                            (change, _) =>
                            {
                                RecordGovernanceEvent(context, audit, change.Event);
                                return Task.CompletedTask;
                            },
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Ok(new
                    {
                        organizationId,
                        roleId,
                        authorities = result.Record.Select(RoleAuthorityDto).ToArray(),
                    });
                }).ConfigureAwait(false);
            });

        app.MapGet(
            Org + "/organizational-roles/{roleId}/responsibilities",
            async (
                string organizationId,
                string roleId,
                HttpContext context,
                IOrganizationGovernanceService governance,
                OrganizationDbContext organizationDb) =>
            {
                if (Require(
                        context,
                        rbac,
                        organizationId,
                        RbacPermissions.OrganizationStructureRead) is { } failure)
                {
                    return failure;
                }

                Scope(organizationDb, organizationId);
                return await ExecuteAsync(async () =>
                {
                    var rows = await governance.ListRoleResponsibilitiesAsync(
                            organizationId,
                            roleId,
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Ok(new
                    {
                        organizationId,
                        roleId,
                        responsibilities = rows.Select(RoleResponsibilityDto).ToArray(),
                    });
                }).ConfigureAwait(false);
            });

        app.MapPut(
            Org + "/organizational-roles/{roleId}/responsibilities",
            async (
                string organizationId,
                string roleId,
                GovernanceRoleResponsibilitiesReplaceRequest request,
                HttpContext context,
                IOrganizationGovernanceService governance,
                IOrganizationStructureTransactionRunner transactions,
                OrganizationDbContext organizationDb) =>
            {
                if (Require(
                        context,
                        rbac,
                        organizationId,
                        RbacPermissions.GovernanceManage,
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
                            ct => governance.ReplaceRoleResponsibilitiesAsync(
                                new OrganizationalRoleResponsibilitiesReplace(
                                    organizationId,
                                    roleId,
                                    request.ResponsibilityIds ?? [],
                                    principalId),
                                ct),
                            (change, _) =>
                            {
                                RecordGovernanceEvent(context, audit, change.Event);
                                return Task.CompletedTask;
                            },
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Ok(new
                    {
                        organizationId,
                        roleId,
                        responsibilities = result.Record
                            .Select(RoleResponsibilityDto)
                            .ToArray(),
                    });
                }).ConfigureAwait(false);
            });

        app.MapDelete(
            Org + "/organizational-roles/{roleId}/responsibilities",
            async (
                string organizationId,
                string roleId,
                HttpContext context,
                IOrganizationGovernanceService governance,
                IOrganizationStructureTransactionRunner transactions,
                OrganizationDbContext organizationDb) =>
            {
                if (Require(
                        context,
                        rbac,
                        organizationId,
                        RbacPermissions.GovernanceManage,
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
                            ct => governance.ReplaceRoleResponsibilitiesAsync(
                                new OrganizationalRoleResponsibilitiesReplace(
                                    organizationId,
                                    roleId,
                                    [],
                                    principalId),
                                ct),
                            (change, _) =>
                            {
                                RecordGovernanceEvent(context, audit, change.Event);
                                return Task.CompletedTask;
                            },
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Ok(new
                    {
                        organizationId,
                        roleId,
                        responsibilities = result.Record
                            .Select(RoleResponsibilityDto)
                            .ToArray(),
                    });
                }).ConfigureAwait(false);
            });

        app.MapGet(
            Org + "/organizational-roles/assignments",
            async (
                string organizationId,
                string? orgRoleId,
                string? holderKind,
                string? holderId,
                bool? includeEnded,
                HttpContext context,
                IOrganizationGovernanceService governance,
                OrganizationDbContext organizationDb) =>
            {
                if (Require(
                        context,
                        rbac,
                        organizationId,
                        RbacPermissions.OrganizationStructureRead) is { } failure)
                {
                    return failure;
                }

                Scope(organizationDb, organizationId);
                return await ExecuteAsync(async () =>
                {
                    var rows = await governance.ListRoleAssignmentsAsync(
                            organizationId,
                            orgRoleId,
                            holderKind,
                            holderId,
                            includeEnded ?? false,
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Ok(new
                    {
                        organizationId,
                        assignments = rows.Select(RoleAssignmentDto).ToArray(),
                    });
                }).ConfigureAwait(false);
            });

        app.MapPost(
            Org + "/organizational-roles/assignments",
            async (
                string organizationId,
                GovernanceRoleAssignmentCreateRequest request,
                HttpContext context,
                IOrganizationGovernanceService governance,
                IOrganizationStructureTransactionRunner transactions,
                OrganizationDbContext organizationDb) =>
            {
                if (Require(
                        context,
                        rbac,
                        organizationId,
                        RbacPermissions.GovernanceManage,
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

                Scope(organizationDb, organizationId);
                var principalId = PrincipalId(context);
                return await ExecuteAsync(async () =>
                {
                    var result = await transactions.RunAsync(
                            ct => governance.CreateRoleAssignmentAsync(
                                new OrganizationalRoleAssignmentCreate(
                                    organizationId,
                                    request.OrgRoleId ?? string.Empty,
                                    request.HolderKind ?? string.Empty,
                                    request.HumanMemberId,
                                    request.AgentId,
                                    request.ScopeKind ?? string.Empty,
                                    request.ScopeUnitId,
                                    effectiveFrom,
                                    effectiveTo,
                                    principalId,
                                    request.Notes),
                                ct),
                            (change, _) =>
                            {
                                RecordGovernanceEvent(context, audit, change.Event);
                                return Task.CompletedTask;
                            },
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Created(
                        $"{Org.Replace("{organizationId}", organizationId)}/organizational-roles/assignments/{result.Record.AssignmentId}",
                        RoleAssignmentDto(result.Record));
                }).ConfigureAwait(false);
            });

        app.MapGet(
            Org + "/organizational-roles/assignments/{assignmentId}",
            async (
                string organizationId,
                string assignmentId,
                HttpContext context,
                IOrganizationGovernanceService governance,
                OrganizationDbContext organizationDb) =>
            {
                if (Require(
                        context,
                        rbac,
                        organizationId,
                        RbacPermissions.OrganizationStructureRead) is { } failure)
                {
                    return failure;
                }

                Scope(organizationDb, organizationId);
                return await ExecuteAsync(async () =>
                {
                    var row = await governance.GetRoleAssignmentAsync(
                            organizationId,
                            assignmentId,
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return row is null
                        ? NotFound("role assignment", assignmentId)
                        : Results.Ok(RoleAssignmentDto(row));
                }).ConfigureAwait(false);
            });

        app.MapPost(
            Org + "/organizational-roles/assignments/{assignmentId}/end",
            async (
                string organizationId,
                string assignmentId,
                GovernanceRoleAssignmentEndRequest request,
                HttpContext context,
                IOrganizationGovernanceService governance,
                IOrganizationStructureTransactionRunner transactions,
                OrganizationDbContext organizationDb) =>
            {
                if (Require(
                        context,
                        rbac,
                        organizationId,
                        RbacPermissions.GovernanceManage,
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

                Scope(organizationDb, organizationId);
                var principalId = PrincipalId(context);
                return await ExecuteAsync(async () =>
                {
                    var result = await transactions.RunAsync(
                            ct => governance.EndRoleAssignmentAsync(
                                new OrganizationalRoleAssignmentEnd(
                                    organizationId,
                                    assignmentId,
                                    effectiveTo,
                                    request.ExpectedRowVersion!.Value,
                                    principalId,
                                    request.Reason),
                                ct),
                            (change, _) =>
                            {
                                RecordGovernanceEvent(context, audit, change.Event);
                                return Task.CompletedTask;
                            },
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Ok(RoleAssignmentDto(result.Record));
                }).ConfigureAwait(false);
            });
    }

    private static void MapResponsibilities(
        WebApplication app,
        RbacService rbac,
        AuditTrail? audit)
    {
        app.MapGet(
            Org + "/responsibilities",
            async (
                string organizationId,
                bool? includeArchived,
                HttpContext context,
                IOrganizationGovernanceService governance,
                OrganizationDbContext organizationDb) =>
            {
                if (Require(
                        context,
                        rbac,
                        organizationId,
                        RbacPermissions.OrganizationStructureRead) is { } failure)
                {
                    return failure;
                }

                Scope(organizationDb, organizationId);
                return await ExecuteAsync(async () =>
                {
                    var rows = await governance.ListResponsibilitiesAsync(
                            organizationId,
                            includeArchived ?? false,
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Ok(new
                    {
                        organizationId,
                        responsibilities = rows.Select(ResponsibilityDto).ToArray(),
                    });
                }).ConfigureAwait(false);
            });

        app.MapPost(
            Org + "/responsibilities",
            async (
                string organizationId,
                GovernanceResponsibilityCreateRequest request,
                HttpContext context,
                IOrganizationGovernanceService governance,
                IOrganizationStructureTransactionRunner transactions,
                OrganizationDbContext organizationDb) =>
            {
                if (Require(
                        context,
                        rbac,
                        organizationId,
                        RbacPermissions.GovernanceManage,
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
                            ct => governance.CreateResponsibilityAsync(
                                new ResponsibilityDefinitionCreate(
                                    organizationId,
                                    request.Code ?? string.Empty,
                                    request.Title ?? string.Empty,
                                    request.Description,
                                    request.Category ?? string.Empty,
                                    principalId),
                                ct),
                            (change, _) =>
                            {
                                RecordGovernanceEvent(context, audit, change.Event);
                                return Task.CompletedTask;
                            },
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Created(
                        $"{Org.Replace("{organizationId}", organizationId)}/responsibilities/{result.Record.ResponsibilityId}",
                        ResponsibilityDto(result.Record));
                }).ConfigureAwait(false);
            });

        app.MapGet(
            Org + "/responsibilities/{responsibilityId}",
            async (
                string organizationId,
                string responsibilityId,
                HttpContext context,
                IOrganizationGovernanceService governance,
                OrganizationDbContext organizationDb) =>
            {
                if (Require(
                        context,
                        rbac,
                        organizationId,
                        RbacPermissions.OrganizationStructureRead) is { } failure)
                {
                    return failure;
                }

                Scope(organizationDb, organizationId);
                return await ExecuteAsync(async () =>
                {
                    var row = await governance.GetResponsibilityAsync(
                            organizationId,
                            responsibilityId,
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return row is null
                        ? NotFound("responsibility", responsibilityId)
                        : Results.Ok(ResponsibilityDto(row));
                }).ConfigureAwait(false);
            });

        app.MapPost(
            Org + "/responsibilities/{responsibilityId}/archive",
            async (
                string organizationId,
                string responsibilityId,
                GovernanceArchiveRequest request,
                HttpContext context,
                IOrganizationGovernanceService governance,
                IOrganizationStructureTransactionRunner transactions,
                OrganizationDbContext organizationDb) =>
            {
                if (Require(
                        context,
                        rbac,
                        organizationId,
                        RbacPermissions.GovernanceManage,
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
                            ct => governance.ArchiveResponsibilityAsync(
                                new GovernanceDefinitionArchive(
                                    organizationId,
                                    responsibilityId,
                                    request.ExpectedRowVersion!.Value,
                                    principalId),
                                ct),
                            (change, _) =>
                            {
                                RecordGovernanceEvent(context, audit, change.Event);
                                return Task.CompletedTask;
                            },
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Ok(ResponsibilityDto(result.Record));
                }).ConfigureAwait(false);
            });

        app.MapGet(
            Org + "/responsibility-assignments",
            async (
                string organizationId,
                string? targetKind,
                string? targetId,
                bool? includeEnded,
                HttpContext context,
                IOrganizationGovernanceService governance,
                OrganizationDbContext organizationDb) =>
            {
                if (Require(
                        context,
                        rbac,
                        organizationId,
                        RbacPermissions.OrganizationStructureRead) is { } failure)
                {
                    return failure;
                }

                Scope(organizationDb, organizationId);
                return await ExecuteAsync(async () =>
                {
                    var rows = await governance.ListResponsibilityAssignmentsAsync(
                            organizationId,
                            targetKind,
                            targetId,
                            includeEnded ?? false,
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Ok(new
                    {
                        organizationId,
                        assignments = rows
                            .Select(ResponsibilityAssignmentDto)
                            .ToArray(),
                    });
                }).ConfigureAwait(false);
            });

        app.MapPost(
            Org + "/responsibility-assignments",
            async (
                string organizationId,
                GovernanceResponsibilityAssignmentCreateRequest request,
                HttpContext context,
                IOrganizationGovernanceService governance,
                IOrganizationStructureTransactionRunner transactions,
                OrganizationDbContext organizationDb) =>
            {
                if (Require(
                        context,
                        rbac,
                        organizationId,
                        RbacPermissions.GovernanceManage,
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

                Scope(organizationDb, organizationId);
                var principalId = PrincipalId(context);
                return await ExecuteAsync(async () =>
                {
                    var result = await transactions.RunAsync(
                            ct => governance.CreateResponsibilityAssignmentAsync(
                                new ResponsibilityAssignmentCreate(
                                    organizationId,
                                    request.ResponsibilityId ?? string.Empty,
                                    request.TargetKind ?? string.Empty,
                                    request.OrgRoleId,
                                    request.ScopeUnitId,
                                    request.PositionId,
                                    request.HumanMemberId,
                                    request.AgentId,
                                    effectiveFrom,
                                    effectiveTo,
                                    request.Source ?? ResponsibilitySources.Direct,
                                    principalId),
                                ct),
                            (change, _) =>
                            {
                                RecordGovernanceEvent(context, audit, change.Event);
                                return Task.CompletedTask;
                            },
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Created(
                        $"{Org.Replace("{organizationId}", organizationId)}/responsibility-assignments/{result.Record.AssignmentId}",
                        ResponsibilityAssignmentDto(result.Record));
                }).ConfigureAwait(false);
            });

        app.MapGet(
            Org + "/responsibility-assignments/{assignmentId}",
            async (
                string organizationId,
                string assignmentId,
                HttpContext context,
                IOrganizationGovernanceService governance,
                OrganizationDbContext organizationDb) =>
            {
                if (Require(
                        context,
                        rbac,
                        organizationId,
                        RbacPermissions.OrganizationStructureRead) is { } failure)
                {
                    return failure;
                }

                Scope(organizationDb, organizationId);
                return await ExecuteAsync(async () =>
                {
                    var row = await governance.GetResponsibilityAssignmentAsync(
                            organizationId,
                            assignmentId,
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return row is null
                        ? NotFound("responsibility assignment", assignmentId)
                        : Results.Ok(ResponsibilityAssignmentDto(row));
                }).ConfigureAwait(false);
            });

        app.MapPost(
            Org + "/responsibility-assignments/{assignmentId}/end",
            async (
                string organizationId,
                string assignmentId,
                GovernanceResponsibilityAssignmentEndRequest request,
                HttpContext context,
                IOrganizationGovernanceService governance,
                IOrganizationStructureTransactionRunner transactions,
                OrganizationDbContext organizationDb) =>
            {
                if (Require(
                        context,
                        rbac,
                        organizationId,
                        RbacPermissions.GovernanceManage,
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

                Scope(organizationDb, organizationId);
                var principalId = PrincipalId(context);
                return await ExecuteAsync(async () =>
                {
                    var result = await transactions.RunAsync(
                            ct => governance.EndResponsibilityAssignmentAsync(
                                new ResponsibilityAssignmentEnd(
                                    organizationId,
                                    assignmentId,
                                    effectiveTo,
                                    request.ExpectedRowVersion!.Value,
                                    principalId),
                                ct),
                            (change, _) =>
                            {
                                RecordGovernanceEvent(context, audit, change.Event);
                                return Task.CompletedTask;
                            },
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Ok(ResponsibilityAssignmentDto(result.Record));
                }).ConfigureAwait(false);
            });
    }

    private static void MapAuthorities(
        WebApplication app,
        RbacService rbac,
        AuditTrail? audit)
    {
        app.MapGet(
            Org + "/governance/authorities",
            async (
                string organizationId,
                bool? includeArchived,
                HttpContext context,
                IOrganizationGovernanceService governance,
                OrganizationDbContext organizationDb) =>
            {
                if (Require(
                        context,
                        rbac,
                        organizationId,
                        RbacPermissions.GovernanceManage,
                        humanOnly: true) is { } failure)
                {
                    return failure;
                }

                Scope(organizationDb, organizationId);
                return await ExecuteAsync(async () =>
                {
                    var rows = await governance.ListAuthoritiesAsync(
                            organizationId,
                            includeArchived ?? false,
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Ok(new
                    {
                        organizationId,
                        authorities = rows.Select(AuthorityDto).ToArray(),
                    });
                }).ConfigureAwait(false);
            });

        app.MapPost(
            Org + "/governance/authorities",
            async (
                string organizationId,
                GovernanceAuthorityCreateRequest request,
                HttpContext context,
                IOrganizationGovernanceService governance,
                IOrganizationStructureTransactionRunner transactions,
                OrganizationDbContext organizationDb) =>
            {
                if (Require(
                        context,
                        rbac,
                        organizationId,
                        RbacPermissions.GovernanceManage,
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
                            ct => governance.CreateAuthorityAsync(
                                new ApprovalAuthorityCreate(
                                    organizationId,
                                    request.AuthorityCode ?? string.Empty,
                                    request.Title ?? string.Empty,
                                    request.Description,
                                    request.ActionScope ?? string.Empty,
                                    request.RequiresHuman ?? false,
                                    request.IncludeAncestorUnitScopes ?? false,
                                    principalId),
                                ct),
                            (change, _) =>
                            {
                                RecordGovernanceEvent(context, audit, change.Event);
                                return Task.CompletedTask;
                            },
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Created(
                        $"{Org.Replace("{organizationId}", organizationId)}/governance/authorities/{result.Record.AuthorityId}",
                        AuthorityDto(result.Record));
                }).ConfigureAwait(false);
            });

        app.MapGet(
            Org + "/governance/authorities/{authorityId}",
            async (
                string organizationId,
                string authorityId,
                HttpContext context,
                IOrganizationGovernanceService governance,
                OrganizationDbContext organizationDb) =>
            {
                if (Require(
                        context,
                        rbac,
                        organizationId,
                        RbacPermissions.GovernanceManage,
                        humanOnly: true) is { } failure)
                {
                    return failure;
                }

                Scope(organizationDb, organizationId);
                return await ExecuteAsync(async () =>
                {
                    var row = await governance.GetAuthorityAsync(
                            organizationId,
                            authorityId,
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return row is null
                        ? NotFound("approval authority", authorityId)
                        : Results.Ok(AuthorityDto(row));
                }).ConfigureAwait(false);
            });

        app.MapPost(
            Org + "/governance/authorities/{authorityId}/archive",
            async (
                string organizationId,
                string authorityId,
                GovernanceArchiveRequest request,
                HttpContext context,
                IOrganizationGovernanceService governance,
                IOrganizationStructureTransactionRunner transactions,
                OrganizationDbContext organizationDb) =>
            {
                if (Require(
                        context,
                        rbac,
                        organizationId,
                        RbacPermissions.GovernanceManage,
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
                            ct => governance.ArchiveAuthorityAsync(
                                new GovernanceDefinitionArchive(
                                    organizationId,
                                    authorityId,
                                    request.ExpectedRowVersion!.Value,
                                    principalId),
                                ct),
                            (change, _) =>
                            {
                                RecordGovernanceEvent(context, audit, change.Event);
                                return Task.CompletedTask;
                            },
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Ok(AuthorityDto(result.Record));
                }).ConfigureAwait(false);
            });

        app.MapPost(
            Org + "/governance/authority-check",
            async (
                string organizationId,
                GovernanceAuthorityCheckApiRequest request,
                HttpContext context,
                IOrganizationGovernanceService governance,
                OrganizationDbContext organizationDb) =>
            {
                if (Require(
                        context,
                        rbac,
                        organizationId,
                        RbacPermissions.GovernanceManage,
                        humanOnly: true) is { } failure)
                {
                    return failure;
                }

                if (RequireAudit(audit) is { } unavailable)
                {
                    return unavailable;
                }

                if (!TryOptionalDate(
                        request.AsOfDate,
                        "asOfDate",
                        out var asOfDate,
                        out var dateError))
                {
                    return dateError!;
                }

                Scope(organizationDb, organizationId);
                var principalId = PrincipalId(context);
                return await ExecuteAsync(async () =>
                {
                    var decision = await governance.CheckAuthorityAsync(
                            new AuthorityCheckRequest(
                                organizationId,
                                request.ActorKind ?? string.Empty,
                                request.ActorId ?? string.Empty,
                                request.AuthorityCode ?? string.Empty,
                                request.TargetKind ?? string.Empty,
                                request.TargetUnitId,
                                request.ConstraintsJson,
                                principalId,
                                asOfDate),
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    AuditEndpointSupport.Record(
                        context,
                        audit,
                        "organization.governance.authority_checked",
                        "workforce",
                        "check_authority",
                        decision.Allowed ? "success" : "denied",
                        decision.Allowed ? "info" : "warning",
                        "approval_authority",
                        decision.AuthorityId ?? request.AuthorityCode,
                        new
                        {
                            organizationId,
                            allowed = decision.Allowed,
                            reasonCode = decision.ReasonCode,
                            authorityCode = decision.AuthorityCode,
                            actorKind = decision.ActorKind,
                            actorId = decision.ActorId,
                            targetKind = decision.TargetKind,
                            targetUnitId = decision.TargetUnitId,
                            matchedAssignmentId = decision.MatchedAssignmentId,
                            matchedOrgRoleId = decision.MatchedOrgRoleId,
                            constraintJson = decision.ConstraintJson,
                            constraintsJson = decision.ConstraintsJson,
                            decisionTrace = decision.DecisionTrace,
                            checkedAt = decision.CheckedAt,
                        },
                        decision.Allowed ? null : decision.ReasonCode,
                        organizationId: organizationId);
                    return Results.Ok(new
                    {
                        allowed = decision.Allowed,
                        reasonCode = decision.ReasonCode,
                        organizationId = decision.OrganizationId,
                        authorityCode = decision.AuthorityCode,
                        authorityId = decision.AuthorityId,
                        actorKind = decision.ActorKind,
                        actorId = decision.ActorId,
                        targetKind = decision.TargetKind,
                        targetUnitId = decision.TargetUnitId,
                        matchedAssignmentId = decision.MatchedAssignmentId,
                        matchedOrgRoleId = decision.MatchedOrgRoleId,
                        constraintJson = decision.ConstraintJson,
                        constraintsJson = decision.ConstraintsJson,
                        checkedAt = decision.CheckedAt,
                        decisionTrace = decision.DecisionTrace,
                    });
                }).ConfigureAwait(false);
            });
    }

    private static IResult NotFound(string kind, string id) =>
        Results.NotFound(new
        {
            error = $"The {kind} '{id}' was not found.",
            code = GovernanceErrorCodes.NotFound,
        });

    private static object RoleDto(OrganizationalRoleRecord role) => new
    {
        orgRoleId = role.OrgRoleId,
        organizationId = role.OrganizationId,
        code = role.Code,
        name = role.Name,
        description = role.Description,
        scopeKind = role.ScopeKind,
        status = role.Status,
        sourceTemplateVersionId = role.SourceTemplateVersionId,
        sourceTemplateElementKey = role.SourceTemplateElementKey,
        createdAt = role.CreatedAt,
        updatedAt = role.UpdatedAt,
        rowVersion = role.RowVersion,
    };

    private static object RoleAuthorityDto(RoleAuthorityRecord binding) => new
    {
        orgRoleId = binding.OrgRoleId,
        authorityId = binding.AuthorityId,
        organizationId = binding.OrganizationId,
        constraintJson = binding.ConstraintJson,
        createdAt = binding.CreatedAt,
    };

    private static object RoleResponsibilityDto(RoleResponsibilityRecord binding) => new
    {
        orgRoleId = binding.OrgRoleId,
        responsibilityId = binding.ResponsibilityId,
        organizationId = binding.OrganizationId,
        createdAt = binding.CreatedAt,
    };

    private static object RoleAssignmentDto(OrganizationalRoleAssignmentRecord assignment) => new
    {
        assignmentId = assignment.AssignmentId,
        organizationId = assignment.OrganizationId,
        orgRoleId = assignment.OrgRoleId,
        holderKind = assignment.HolderKind,
        humanMemberId = assignment.HumanMemberId,
        agentId = assignment.AgentId,
        scopeKind = assignment.ScopeKind,
        scopeUnitId = assignment.ScopeUnitId,
        effectiveFrom = assignment.EffectiveFrom,
        effectiveTo = assignment.EffectiveTo,
        status = assignment.Status,
        assignedByPrincipalId = assignment.AssignedByPrincipalId,
        notes = assignment.Notes,
        createdAt = assignment.CreatedAt,
        updatedAt = assignment.UpdatedAt,
        rowVersion = assignment.RowVersion,
    };

    private static object ResponsibilityDto(ResponsibilityDefinitionRecord responsibility) => new
    {
        responsibilityId = responsibility.ResponsibilityId,
        organizationId = responsibility.OrganizationId,
        code = responsibility.Code,
        title = responsibility.Title,
        description = responsibility.Description,
        category = responsibility.Category,
        status = responsibility.Status,
        createdAt = responsibility.CreatedAt,
        updatedAt = responsibility.UpdatedAt,
        rowVersion = responsibility.RowVersion,
    };

    private static object ResponsibilityAssignmentDto(ResponsibilityAssignmentRecord assignment) => new
    {
        assignmentId = assignment.AssignmentId,
        organizationId = assignment.OrganizationId,
        responsibilityId = assignment.ResponsibilityId,
        targetKind = assignment.TargetKind,
        orgRoleId = assignment.OrgRoleId,
        scopeUnitId = assignment.ScopeUnitId,
        positionId = assignment.PositionId,
        humanMemberId = assignment.HumanMemberId,
        agentId = assignment.AgentId,
        effectiveFrom = assignment.EffectiveFrom,
        effectiveTo = assignment.EffectiveTo,
        status = assignment.Status,
        source = assignment.Source,
        createdAt = assignment.CreatedAt,
        updatedAt = assignment.UpdatedAt,
        rowVersion = assignment.RowVersion,
    };

    private static object AuthorityDto(ApprovalAuthorityRecord authority) => new
    {
        authorityId = authority.AuthorityId,
        organizationId = authority.OrganizationId,
        authorityCode = authority.AuthorityCode,
        title = authority.Title,
        description = authority.Description,
        actionScope = authority.ActionScope,
        requiresHuman = authority.RequiresHuman,
        includeAncestorUnitScopes = authority.IncludeAncestorUnitScopes,
        status = authority.Status,
        createdAt = authority.CreatedAt,
        updatedAt = authority.UpdatedAt,
        rowVersion = authority.RowVersion,
    };
}
