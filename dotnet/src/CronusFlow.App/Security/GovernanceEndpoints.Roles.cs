using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using CronusFlow.App.Audit;
using CronusFlow.Data;
using CronusFlow.Organization;
using CronusFlow.Organization.Data;

using static CronusFlow.App.Security.OrganizationEndpointSupport;

namespace CronusFlow.App.Security;

internal static partial class GovernanceEndpoints
{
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
}
