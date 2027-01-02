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
}
