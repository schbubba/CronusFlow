using System.Globalization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using CronusFlow.App.Audit;
using CronusFlow.App.Workforce;
using CronusFlow.Data;
using CronusFlow.Organization;
using CronusFlow.Workforce;
using CronusFlow.Workforce.Data;

using static CronusFlow.App.Security.OrganizationEndpointSupport;

namespace CronusFlow.App.Security;

internal static partial class WorkforceEndpoints
{
    private static void MapMembers(
        WebApplication app,
        RbacService rbac,
        AuditTrail? audit)
    {
        app.MapGet(
            Org + "/workforce/members",
            async (
                string organizationId,
                bool? includeEnded,
                HttpContext context,
                IWorkforceMemberService members,
                WorkforceDbContext workforceDb) =>
            {
                if (Require(
                        context,
                        rbac,
                        organizationId,
                        RbacPermissions.WorkforceRead) is { } failure)
                {
                    return failure;
                }

                ScopeWorkforce(workforceDb, organizationId);
                return await ExecuteAsync(async () =>
                {
                    var rows = await members.ListMembersAsync(
                            organizationId,
                            includeEnded ?? false,
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Ok(new
                    {
                        organizationId,
                        members = rows.Select(MemberDto).ToArray(),
                    });
                }).ConfigureAwait(false);
            });

        app.MapPost(
            Org + "/workforce/members",
            async (
                string organizationId,
                WorkforceMemberCreateRequest request,
                HttpContext context,
                IWorkforceMemberService members,
                WorkforceTransactionRunner transactions,
                WorkforceDbContext workforceDb) =>
            {
                if (Require(
                        context,
                        rbac,
                        organizationId,
                        RbacPermissions.WorkforceManage,
                        humanOnly: true) is { } failure)
                {
                    return failure;
                }

                if (RequireAudit(audit) is { } unavailable)
                {
                    return unavailable;
                }

                if (!TryOptionalDate(
                        request.EmploymentStartDate,
                        "employmentStartDate",
                        out var startDate,
                        out var startError))
                {
                    return startError!;
                }

                if (!TryOptionalDate(
                        request.EmploymentEndDate,
                        "employmentEndDate",
                        out var endDate,
                        out var endError))
                {
                    return endError!;
                }

                ScopeWorkforce(workforceDb, organizationId);
                var principalId = PrincipalId(context);
                return await ExecuteAsync(async () =>
                {
                    var result = await transactions.RunAsync(
                            ct => members.CreateMemberAsync(
                                new HumanMemberCreate(
                                    organizationId,
                                    request.GivenName ?? string.Empty,
                                    request.FamilyName,
                                    request.DisplayName,
                                    request.PrimaryEngagementType,
                                    startDate,
                                    endDate,
                                    request.UserId,
                                    principalId),
                                ct),
                            (change, _) =>
                            {
                                RecordWorkforceEvent(context, audit, change.Event);
                                return Task.CompletedTask;
                            },
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Created(
                        $"{Org.Replace("{organizationId}", organizationId)}/workforce/members/{result.Record.MemberId}",
                        MemberDto(result.Record));
                }).ConfigureAwait(false);
            });

        app.MapGet(
            Org + "/workforce/members/{memberId}",
            async (
                string organizationId,
                string memberId,
                HttpContext context,
                IWorkforceMemberService members,
                WorkforceDbContext workforceDb) =>
            {
                if (Require(
                        context,
                        rbac,
                        organizationId,
                        RbacPermissions.WorkforceRead) is { } failure)
                {
                    return failure;
                }

                ScopeWorkforce(workforceDb, organizationId);
                return await ExecuteAsync(async () =>
                {
                    var member = await members.GetMemberAsync(
                            organizationId,
                            memberId,
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return member is null
                        ? Results.NotFound(new
                        {
                            error = $"Member '{memberId}' was not found.",
                            code = WorkforceErrorCodes.NotFound,
                        })
                        : Results.Ok(MemberDto(member));
                }).ConfigureAwait(false);
            });

        app.MapPatch(
            Org + "/workforce/members/{memberId}",
            async (
                string organizationId,
                string memberId,
                WorkforceMemberUpdateRequest request,
                HttpContext context,
                IWorkforceMemberService members,
                WorkforceTransactionRunner transactions,
                WorkforceDbContext workforceDb) =>
            {
                if (Require(
                        context,
                        rbac,
                        organizationId,
                        RbacPermissions.WorkforceManage,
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

                if (!TryOptionalDate(
                        request.EmploymentStartDate,
                        "employmentStartDate",
                        out var startDate,
                        out var startError))
                {
                    return startError!;
                }

                if (!TryOptionalDate(
                        request.EmploymentEndDate,
                        "employmentEndDate",
                        out var endDate,
                        out var endError))
                {
                    return endError!;
                }

                ScopeWorkforce(workforceDb, organizationId);
                var principalId = PrincipalId(context);
                return await ExecuteAsync(async () =>
                {
                    var result = await transactions.RunAsync(
                            ct => members.UpdateMemberAsync(
                                new HumanMemberUpdate(
                                    organizationId,
                                    memberId,
                                    request.GivenName ?? string.Empty,
                                    request.FamilyName,
                                    request.DisplayName,
                                    request.Status ?? string.Empty,
                                    request.PrimaryEngagementType,
                                    startDate,
                                    endDate,
                                    request.ExpectedRowVersion!.Value,
                                    principalId),
                                ct),
                            (change, _) =>
                            {
                                RecordWorkforceEvent(context, audit, change.Event);
                                return Task.CompletedTask;
                            },
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Ok(MemberDto(result.Record));
                }).ConfigureAwait(false);
            });

        app.MapPost(
            Org + "/workforce/members/{memberId}/end",
            async (
                string organizationId,
                string memberId,
                WorkforceMemberEndRequest request,
                HttpContext context,
                IWorkforceMemberService members,
                WorkforceTransactionRunner transactions,
                WorkforceDbContext workforceDb) =>
            {
                if (Require(
                        context,
                        rbac,
                        organizationId,
                        RbacPermissions.WorkforceManage,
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
                        request.EndDate,
                        "endDate",
                        out var endDate,
                        out var dateError))
                {
                    return dateError!;
                }

                ScopeWorkforce(workforceDb, organizationId);
                var principalId = PrincipalId(context);
                return await ExecuteAsync(async () =>
                {
                    var result = await transactions.RunAsync(
                            ct => members.EndMemberAsync(
                                new HumanMemberEnd(
                                    organizationId,
                                    memberId,
                                    endDate,
                                    request.Reason,
                                    request.ExpectedRowVersion!.Value,
                                    principalId),
                                ct),
                            (change, _) =>
                            {
                                RecordWorkforceEvent(context, audit, change.Event);
                                return Task.CompletedTask;
                            },
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Ok(MemberDto(result.Record));
                }).ConfigureAwait(false);
            });

        app.MapPost(
            Org + "/workforce/members/{memberId}/link-user",
            async (
                string organizationId,
                string memberId,
                WorkforceMemberLinkUserRequest request,
                HttpContext context,
                IWorkforceMemberService members,
                WorkforceTransactionRunner transactions,
                WorkforceDbContext workforceDb) =>
            {
                if (Require(
                        context,
                        rbac,
                        organizationId,
                        RbacPermissions.WorkforceManage,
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

                ScopeWorkforce(workforceDb, organizationId);
                var principalId = PrincipalId(context);
                return await ExecuteAsync(async () =>
                {
                    // The member service records the link audit event through its
                    // audit sink; the transaction keeps it together with the write.
                    var result = await transactions.RunAsync(
                            ct => members.LinkUserAsync(
                                new HumanMemberLinkUser(
                                    organizationId,
                                    memberId,
                                    request.UserId,
                                    request.ExpectedRowVersion!.Value,
                                    principalId),
                                ct),
                            (_, _) => Task.CompletedTask,
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Ok(MemberDto(result.Record));
                }).ConfigureAwait(false);
            });

        app.MapGet(
            Org + "/workforce/members/{memberId}/engagements",
            async (
                string organizationId,
                string memberId,
                HttpContext context,
                IWorkforceMemberService members,
                WorkforceDbContext workforceDb) =>
            {
                if (Require(
                        context,
                        rbac,
                        organizationId,
                        RbacPermissions.WorkforceRead) is { } failure)
                {
                    return failure;
                }

                ScopeWorkforce(workforceDb, organizationId);
                return await ExecuteAsync(async () =>
                {
                    var rows = await members.ListEngagementsAsync(
                            organizationId,
                            memberId,
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Ok(new
                    {
                        organizationId,
                        memberId,
                        engagements = rows.Select(EngagementDto).ToArray(),
                    });
                }).ConfigureAwait(false);
            });

        app.MapPost(
            Org + "/workforce/members/{memberId}/engagements",
            async (
                string organizationId,
                string memberId,
                WorkforceEngagementCreateRequest request,
                HttpContext context,
                IWorkforceMemberService members,
                WorkforceTransactionRunner transactions,
                WorkforceDbContext workforceDb) =>
            {
                if (Require(
                        context,
                        rbac,
                        organizationId,
                        RbacPermissions.WorkforceManage,
                        humanOnly: true) is { } failure)
                {
                    return failure;
                }

                if (RequireAudit(audit) is { } unavailable)
                {
                    return unavailable;
                }

                if (!TryRequiredDate(
                        request.StartDate,
                        "startDate",
                        out var startDate,
                        out var dateError))
                {
                    return dateError!;
                }

                if (!TryOptionalDate(
                        request.EndDate,
                        "endDate",
                        out var endDate,
                        out var endError))
                {
                    return endError!;
                }

                ScopeWorkforce(workforceDb, organizationId);
                var principalId = PrincipalId(context);
                return await ExecuteAsync(async () =>
                {
                    var result = await transactions.RunAsync(
                            ct => members.AddEngagementAsync(
                                new MemberEngagementCreate(
                                    organizationId,
                                    memberId,
                                    request.EngagementType ?? string.Empty,
                                    startDate,
                                    endDate,
                                    request.JobTitleText,
                                    principalId),
                                ct),
                            (change, _) =>
                            {
                                RecordWorkforceEvent(context, audit, change.Event);
                                return Task.CompletedTask;
                            },
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Created(
                        $"{Org.Replace("{organizationId}", organizationId)}/workforce/members/{memberId}/engagements/{result.Record.EngagementId}",
                        EngagementDto(result.Record));
                }).ConfigureAwait(false);
            });

        app.MapPost(
            Org + "/workforce/members/{memberId}/engagements/{engagementId}/end",
            async (
                string organizationId,
                string memberId,
                string engagementId,
                WorkforceEngagementEndRequest request,
                HttpContext context,
                IWorkforceMemberService members,
                WorkforceTransactionRunner transactions,
                WorkforceDbContext workforceDb) =>
            {
                if (Require(
                        context,
                        rbac,
                        organizationId,
                        RbacPermissions.WorkforceManage,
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
                        request.EndDate,
                        "endDate",
                        out var endDate,
                        out var dateError))
                {
                    return dateError!;
                }

                ScopeWorkforce(workforceDb, organizationId);
                var principalId = PrincipalId(context);
                return await ExecuteAsync(async () =>
                {
                    var result = await transactions.RunAsync(
                            ct => members.EndEngagementAsync(
                                new MemberEngagementEnd(
                                    organizationId,
                                    engagementId,
                                    endDate,
                                    request.ReasonForEnding,
                                    request.ExpectedRowVersion!.Value,
                                    principalId),
                                ct),
                            (change, _) =>
                            {
                                RecordWorkforceEvent(context, audit, change.Event);
                                return Task.CompletedTask;
                            },
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Ok(EngagementDto(result.Record));
                }).ConfigureAwait(false);
            });

        app.MapGet(
            Org + "/workforce/members/{memberId}/contacts",
            async (
                string organizationId,
                string memberId,
                HttpContext context,
                IWorkforceMemberService members,
                WorkforceDbContext workforceDb) =>
            {
                if (Require(
                        context,
                        rbac,
                        organizationId,
                        RbacPermissions.WorkforceRead) is { } failure)
                {
                    return failure;
                }

                ScopeWorkforce(workforceDb, organizationId);
                return await ExecuteAsync(async () =>
                {
                    var rows = await members.ListContactPointsAsync(
                            organizationId,
                            memberId,
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Ok(new
                    {
                        organizationId,
                        memberId,
                        contacts = rows.Select(ContactDto).ToArray(),
                    });
                }).ConfigureAwait(false);
            });

        app.MapPost(
            Org + "/workforce/members/{memberId}/contacts",
            async (
                string organizationId,
                string memberId,
                WorkforceContactCreateRequest request,
                HttpContext context,
                IWorkforceMemberService members,
                WorkforceTransactionRunner transactions,
                WorkforceDbContext workforceDb) =>
            {
                if (Require(
                        context,
                        rbac,
                        organizationId,
                        RbacPermissions.WorkforceManage,
                        humanOnly: true) is { } failure)
                {
                    return failure;
                }

                if (RequireAudit(audit) is { } unavailable)
                {
                    return unavailable;
                }

                ScopeWorkforce(workforceDb, organizationId);
                var principalId = PrincipalId(context);
                return await ExecuteAsync(async () =>
                {
                    var result = await transactions.RunAsync(
                            ct => members.AddContactPointAsync(
                                new MemberContactPointCreate(
                                    organizationId,
                                    memberId,
                                    request.Kind ?? string.Empty,
                                    request.Value ?? string.Empty,
                                    request.IsPrimary ?? false,
                                    principalId),
                                ct),
                            (change, _) =>
                            {
                                RecordWorkforceEvent(context, audit, change.Event);
                                return Task.CompletedTask;
                            },
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Created(
                        $"{Org.Replace("{organizationId}", organizationId)}/workforce/members/{memberId}/contacts/{result.Record.ContactPointId}",
                        ContactDto(result.Record));
                }).ConfigureAwait(false);
            });
    }
}
