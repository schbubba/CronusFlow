using System.Globalization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using StoryForge.App.Audit;
using StoryForge.App.Workforce;
using StoryForge.Data;
using StoryForge.Organization;
using StoryForge.Workforce;
using StoryForge.Workforce.Data;

namespace StoryForge.App.Security;

internal sealed record WorkforceMemberCreateRequest(
    string? GivenName,
    string? FamilyName,
    string? DisplayName,
    string? PrimaryEngagementType,
    string? EmploymentStartDate,
    string? EmploymentEndDate,
    string? UserId);

internal sealed record WorkforceMemberUpdateRequest(
    string? GivenName,
    string? FamilyName,
    string? DisplayName,
    string? Status,
    string? PrimaryEngagementType,
    string? EmploymentStartDate,
    string? EmploymentEndDate,
    int? ExpectedRowVersion);

internal sealed record WorkforceMemberEndRequest(
    string? EndDate,
    string? Reason,
    int? ExpectedRowVersion);

internal sealed record WorkforceMemberLinkUserRequest(
    string? UserId,
    int? ExpectedRowVersion);

internal sealed record WorkforceEngagementCreateRequest(
    string? EngagementType,
    string? StartDate,
    string? EndDate,
    string? JobTitleText);

internal sealed record WorkforceEngagementEndRequest(
    string? EndDate,
    string? ReasonForEnding,
    int? ExpectedRowVersion);

internal sealed record WorkforceContactCreateRequest(
    string? Kind,
    string? Value,
    bool? IsPrimary);

internal sealed record WorkforceAgentDefinitionCreateRequest(
    string? Key,
    string? Name,
    string? Purpose,
    string? DefinitionVersion);

internal sealed record WorkforceAgentStatusRequest(int? ExpectedRowVersion);

internal sealed record WorkforceAgentProvisionRequest(
    string? DefinitionId,
    string? DisplayName,
    string? EffectiveFrom,
    string? AgentId);

internal sealed record WorkforceAgentStateRequest(
    int? ExpectedRowVersion,
    string? Reason);

internal sealed record WorkforceAgentReplaceRequest(
    string? SuccessorAgentId,
    int? ExpectedRowVersion,
    string? Reason);

internal sealed record WorkforceAgentCapabilityRequest(string? CapabilityCode);

internal sealed record WorkforceAgentBindingRequest(
    string? ServiceIdentityId,
    string? BindingRole);

internal sealed record WorkforceAgentAssignmentRequest(
    string? TargetKind,
    string? TargetId,
    string? EffectiveFrom,
    string? EffectiveTo);

internal sealed record WorkforceAgentAssignmentEndRequest(
    string? EffectiveTo,
    int? ExpectedRowVersion);

/// <summary>Additive workforce member and AI agent routes.</summary>
internal static partial class WorkforceEndpoints
{
    private const string Org = "/api/organizations/{organizationId}";

    public static void Map(
        WebApplication app,
        RbacService rbac,
        AuditTrail? audit)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(rbac);

        MapMembers(app, rbac, audit);
        MapAgents(app, rbac, audit);
        MapJobsAndPositions(app, rbac, audit);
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

    private static void ScopeWorkforce(
        WorkforceDbContext workforceDb,
        string organizationId) =>
        workforceDb.UseScope(DataScope.ForOrganization(organizationId));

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

    private static void RecordWorkforceEvent(
        HttpContext context,
        AuditTrail? audit,
        WorkforceDomainEvent domainEvent)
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
                source = domainEvent.Source,
                relatedEntityId = domainEvent.RelatedEntityId,
                effectiveFrom = domainEvent.EffectiveFrom,
                effectiveTo = domainEvent.EffectiveTo,
                outcome = "success",
            },
            domainEvent.Reason,
            organizationId: domainEvent.OrganizationId);
    }

    private static bool TryParseDate(string? value, out DateOnly date) =>
        DateOnly.TryParseExact(
            value?.Trim(),
            "yyyy-MM-dd",
            CultureInfo.InvariantCulture,
            DateTimeStyles.None,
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

    private static void MapAgents(
        WebApplication app,
        RbacService rbac,
        AuditTrail? audit)
    {
        app.MapGet(
            Org + "/workforce/agent-definitions",
            async (
                string organizationId,
                HttpContext context,
                IWorkforceAgentService agents,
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
                    var rows = await agents.ListDefinitionsAsync(
                            organizationId,
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Ok(new
                    {
                        organizationId,
                        agentDefinitions = rows.Select(AgentDefinitionDto).ToArray(),
                    });
                }).ConfigureAwait(false);
            });

        app.MapPost(
            Org + "/workforce/agent-definitions",
            async (
                string organizationId,
                WorkforceAgentDefinitionCreateRequest request,
                HttpContext context,
                IWorkforceAgentService agents,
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
                            ct => agents.CreateDefinitionAsync(
                                new AgentDefinitionCreate(
                                    organizationId,
                                    request.Key ?? string.Empty,
                                    request.Name ?? string.Empty,
                                    request.Purpose ?? string.Empty,
                                    request.DefinitionVersion ?? string.Empty,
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
                        $"{Org.Replace("{organizationId}", organizationId)}/workforce/agent-definitions/{result.Record.DefinitionId}",
                        AgentDefinitionDto(result.Record));
                }).ConfigureAwait(false);
            });

        app.MapGet(
            Org + "/workforce/agent-definitions/{definitionId}",
            async (
                string organizationId,
                string definitionId,
                HttpContext context,
                IWorkforceAgentService agents,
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
                    var row = await agents.GetDefinitionAsync(
                            organizationId,
                            definitionId,
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return row is null
                        ? Results.NotFound(new
                        {
                            error = $"Agent definition '{definitionId}' was not found.",
                            code = WorkforceErrorCodes.NotFound,
                        })
                        : Results.Ok(AgentDefinitionDto(row));
                }).ConfigureAwait(false);
            });

        app.MapPost(
            Org + "/workforce/agent-definitions/{definitionId}/publish",
            (
                string organizationId,
                string definitionId,
                WorkforceAgentStatusRequest request,
                HttpContext context,
                IWorkforceAgentService agents,
                WorkforceTransactionRunner transactions,
                WorkforceDbContext workforceDb) =>
                TransitionAgentDefinitionAsync(
                    rbac,
                    audit,
                    organizationId,
                    definitionId,
                    request,
                    context,
                    agents,
                    transactions,
                    workforceDb,
                    publish: true));

        app.MapPost(
            Org + "/workforce/agent-definitions/{definitionId}/deprecate",
            (
                string organizationId,
                string definitionId,
                WorkforceAgentStatusRequest request,
                HttpContext context,
                IWorkforceAgentService agents,
                WorkforceTransactionRunner transactions,
                WorkforceDbContext workforceDb) =>
                TransitionAgentDefinitionAsync(
                    rbac,
                    audit,
                    organizationId,
                    definitionId,
                    request,
                    context,
                    agents,
                    transactions,
                    workforceDb,
                    publish: false));

        app.MapGet(
            Org + "/workforce/agents",
            async (
                string organizationId,
                HttpContext context,
                IWorkforceAgentService agents,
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
                    var rows = await agents.ListAgentsAsync(
                            organizationId,
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Ok(new
                    {
                        organizationId,
                        agents = rows.Select(AgentDto).ToArray(),
                    });
                }).ConfigureAwait(false);
            });

        app.MapPost(
            Org + "/workforce/agents",
            async (
                string organizationId,
                WorkforceAgentProvisionRequest request,
                HttpContext context,
                IWorkforceAgentService agents,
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
                        request.EffectiveFrom,
                        "effectiveFrom",
                        out var effectiveFrom,
                        out var dateError))
                {
                    return dateError!;
                }

                ScopeWorkforce(workforceDb, organizationId);
                var principalId = PrincipalId(context);
                return await ExecuteAsync(async () =>
                {
                    var result = await transactions.RunAsync(
                            ct => agents.ProvisionAgentAsync(
                                new AgentProvision(
                                    organizationId,
                                    request.DefinitionId ?? string.Empty,
                                    request.DisplayName ?? string.Empty,
                                    effectiveFrom,
                                    request.AgentId,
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
                        $"{Org.Replace("{organizationId}", organizationId)}/workforce/agents/{result.Record.AgentId}",
                        AgentDto(result.Record));
                }).ConfigureAwait(false);
            });

        app.MapGet(
            Org + "/workforce/agents/{agentId}",
            async (
                string organizationId,
                string agentId,
                HttpContext context,
                IWorkforceAgentService agents,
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
                    var row = await agents.GetAgentAsync(
                            organizationId,
                            agentId,
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return row is null
                        ? Results.NotFound(new
                        {
                            error = $"Agent '{agentId}' was not found.",
                            code = WorkforceErrorCodes.NotFound,
                        })
                        : Results.Ok(AgentDto(row));
                }).ConfigureAwait(false);
            });

        app.MapPatch(
            Org + "/workforce/agents/{agentId}",
            async (
                string organizationId,
                string agentId,
                WorkforceAgentStateRequest request,
                HttpContext context,
                IWorkforceAgentService agents,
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
                    var result = await transactions.RunAsync(
                            ct => agents.UpdateConfigurationAsync(
                                new AgentStateChange(
                                    organizationId,
                                    agentId,
                                    request.ExpectedRowVersion!.Value,
                                    principalId,
                                    request.Reason),
                                ct),
                            (change, _) =>
                            {
                                RecordWorkforceEvent(context, audit, change.Event);
                                return Task.CompletedTask;
                            },
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Ok(AgentDto(result.Record));
                }).ConfigureAwait(false);
            });

        app.MapPost(
            Org + "/workforce/agents/{agentId}/activate",
            (
                string organizationId,
                string agentId,
                WorkforceAgentStateRequest request,
                HttpContext context,
                IWorkforceAgentService agents,
                WorkforceTransactionRunner transactions,
                WorkforceDbContext workforceDb) =>
                TransitionAgentAsync(
                    rbac,
                    audit,
                    organizationId,
                    agentId,
                    request,
                    context,
                    agents,
                    transactions,
                    workforceDb,
                    "activate"));

        app.MapPost(
            Org + "/workforce/agents/{agentId}/suspend",
            (
                string organizationId,
                string agentId,
                WorkforceAgentStateRequest request,
                HttpContext context,
                IWorkforceAgentService agents,
                WorkforceTransactionRunner transactions,
                WorkforceDbContext workforceDb) =>
                TransitionAgentAsync(
                    rbac,
                    audit,
                    organizationId,
                    agentId,
                    request,
                    context,
                    agents,
                    transactions,
                    workforceDb,
                    "suspend"));

        app.MapPost(
            Org + "/workforce/agents/{agentId}/resume",
            (
                string organizationId,
                string agentId,
                WorkforceAgentStateRequest request,
                HttpContext context,
                IWorkforceAgentService agents,
                WorkforceTransactionRunner transactions,
                WorkforceDbContext workforceDb) =>
                TransitionAgentAsync(
                    rbac,
                    audit,
                    organizationId,
                    agentId,
                    request,
                    context,
                    agents,
                    transactions,
                    workforceDb,
                    "resume"));

        app.MapPost(
            Org + "/workforce/agents/{agentId}/retire",
            (
                string organizationId,
                string agentId,
                WorkforceAgentStateRequest request,
                HttpContext context,
                IWorkforceAgentService agents,
                WorkforceTransactionRunner transactions,
                WorkforceDbContext workforceDb) =>
                TransitionAgentAsync(
                    rbac,
                    audit,
                    organizationId,
                    agentId,
                    request,
                    context,
                    agents,
                    transactions,
                    workforceDb,
                    "retire"));

        app.MapPost(
            Org + "/workforce/agents/{agentId}/replace",
            async (
                string organizationId,
                string agentId,
                WorkforceAgentReplaceRequest request,
                HttpContext context,
                IWorkforceAgentService agents,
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
                    var result = await transactions.RunAsync(
                            ct => agents.ReplaceAgentAsync(
                                new AgentReplace(
                                    organizationId,
                                    agentId,
                                    request.SuccessorAgentId ?? string.Empty,
                                    request.ExpectedRowVersion!.Value,
                                    principalId,
                                    request.Reason),
                                ct),
                            (change, _) =>
                            {
                                RecordWorkforceEvent(context, audit, change.Event);
                                return Task.CompletedTask;
                            },
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Ok(AgentDto(result.Record));
                }).ConfigureAwait(false);
            });

        app.MapGet(
            Org + "/workforce/agents/{agentId}/lifecycle-events",
            async (
                string organizationId,
                string agentId,
                HttpContext context,
                IWorkforceAgentService agents,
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
                    var rows = await agents.ListLifecycleEventsAsync(
                            organizationId,
                            agentId,
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Ok(new
                    {
                        organizationId,
                        agentId,
                        lifecycleEvents = rows.Select(LifecycleEventDto).ToArray(),
                    });
                }).ConfigureAwait(false);
            });

        app.MapGet(
            Org + "/workforce/agents/{agentId}/capabilities",
            async (
                string organizationId,
                string agentId,
                HttpContext context,
                IWorkforceAgentService agents,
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
                    var rows = await agents.ListCapabilitiesAsync(
                            organizationId,
                            agentId,
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Ok(new
                    {
                        organizationId,
                        agentId,
                        capabilities = rows.Select(CapabilityDto).ToArray(),
                    });
                }).ConfigureAwait(false);
            });

        app.MapPost(
            Org + "/workforce/agents/{agentId}/capabilities",
            async (
                string organizationId,
                string agentId,
                WorkforceAgentCapabilityRequest request,
                HttpContext context,
                IWorkforceAgentService agents,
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
                            ct => agents.AddCapabilityAsync(
                                new AgentCapabilityChange(
                                    organizationId,
                                    agentId,
                                    request.CapabilityCode ?? string.Empty,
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
                        $"{Org.Replace("{organizationId}", organizationId)}/workforce/agents/{agentId}/capabilities/{result.Record.CapabilityCode}",
                        CapabilityDto(result.Record));
                }).ConfigureAwait(false);
            });

        app.MapDelete(
            Org + "/workforce/agents/{agentId}/capabilities/{capabilityCode}",
            async (
                string organizationId,
                string agentId,
                string capabilityCode,
                HttpContext context,
                IWorkforceAgentService agents,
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
                    var removed = await transactions.RunAsync(
                            ct => agents.RemoveCapabilityAsync(
                                new AgentCapabilityChange(
                                    organizationId,
                                    agentId,
                                    capabilityCode,
                                    principalId),
                                ct),
                            (changed, _) =>
                            {
                                if (changed)
                                {
                                    RecordWorkforceEvent(
                                        context,
                                        audit,
                                        new WorkforceDomainEvent(
                                            "workforce.agent.capability_removed",
                                            organizationId,
                                            "workforce_agent",
                                            agentId,
                                            "capability_changed",
                                            DateTimeOffset.UtcNow,
                                            principalId,
                                            capabilityCode,
                                            "explicit"));
                                }

                                return Task.CompletedTask;
                            },
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return removed
                        ? Results.NoContent()
                        : Results.NotFound(new
                        {
                            error = $"Capability '{capabilityCode}' was not found on the agent.",
                            code = WorkforceErrorCodes.NotFound,
                        });
                }).ConfigureAwait(false);
            });

        app.MapGet(
            Org + "/workforce/agents/{agentId}/service-bindings",
            async (
                string organizationId,
                string agentId,
                HttpContext context,
                IWorkforceAgentService agents,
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
                    var rows = await agents.ListBindingsAsync(
                            organizationId,
                            agentId,
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Ok(new
                    {
                        organizationId,
                        agentId,
                        serviceBindings = rows.Select(BindingDto).ToArray(),
                    });
                }).ConfigureAwait(false);
            });

        app.MapPost(
            Org + "/workforce/agents/{agentId}/service-bindings",
            async (
                string organizationId,
                string agentId,
                WorkforceAgentBindingRequest request,
                HttpContext context,
                IWorkforceAgentService agents,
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
                            ct => agents.BindServiceIdentityAsync(
                                new AgentBindServiceIdentity(
                                    organizationId,
                                    agentId,
                                    request.ServiceIdentityId ?? string.Empty,
                                    request.BindingRole ?? string.Empty,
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
                        $"{Org.Replace("{organizationId}", organizationId)}/workforce/agents/{agentId}/service-bindings/{result.Record.BindingId}",
                        BindingDto(result.Record));
                }).ConfigureAwait(false);
            });

        app.MapDelete(
            Org + "/workforce/agents/{agentId}/service-bindings/{bindingId}",
            async (
                string organizationId,
                string agentId,
                string bindingId,
                HttpContext context,
                IWorkforceAgentService agents,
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
                            ct => agents.UnbindServiceIdentityAsync(
                                new AgentUnbindServiceIdentity(
                                    organizationId,
                                    bindingId,
                                    principalId),
                                ct),
                            (change, _) =>
                            {
                                RecordWorkforceEvent(context, audit, change.Event);
                                return Task.CompletedTask;
                            },
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Ok(BindingDto(result.Record));
                }).ConfigureAwait(false);
            });

        app.MapGet(
            Org + "/workforce/agents/{agentId}/assignments",
            async (
                string organizationId,
                string agentId,
                HttpContext context,
                IWorkforceAgentService agents,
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
                    var rows = await agents.ListAssignmentsAsync(
                            organizationId,
                            agentId,
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    return Results.Ok(new
                    {
                        organizationId,
                        agentId,
                        assignments = rows.Select(AgentAssignmentDto).ToArray(),
                    });
                }).ConfigureAwait(false);
            });

        app.MapPost(
            Org + "/workforce/agents/{agentId}/assignments",
            async (
                string organizationId,
                string agentId,
                WorkforceAgentAssignmentRequest request,
                HttpContext context,
                IWorkforceAgentService agents,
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

                ScopeWorkforce(workforceDb, organizationId);
                var principalId = PrincipalId(context);
                return await ExecuteAsync(async () =>
                {
                    var result = await transactions.RunAsync(
                            ct => agents.AssignAgentAsync(
                                new AgentAssignmentCreate(
                                    organizationId,
                                    agentId,
                                    request.TargetKind ?? string.Empty,
                                    request.TargetId ?? string.Empty,
                                    effectiveFrom,
                                    effectiveTo,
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
                        $"{Org.Replace("{organizationId}", organizationId)}/workforce/agents/{agentId}/assignments/{result.Record.AgentAssignmentId}",
                        AgentAssignmentDto(result.Record));
                }).ConfigureAwait(false);
            });

        app.MapPost(
            Org + "/workforce/agents/{agentId}/assignments/{assignmentId}/end",
            async (
                string organizationId,
                string agentId,
                string assignmentId,
                WorkforceAgentAssignmentEndRequest request,
                HttpContext context,
                IWorkforceAgentService agents,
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
                        request.EffectiveTo,
                        "effectiveTo",
                        out var effectiveTo,
                        out var dateError))
                {
                    return dateError!;
                }

                ScopeWorkforce(workforceDb, organizationId);
                var principalId = PrincipalId(context);
                return await ExecuteAsync(async () =>
                {
                    var result = await transactions.RunAsync(
                            ct => agents.EndAssignmentAsync(
                                new AgentAssignmentEnd(
                                    organizationId,
                                    assignmentId,
                                    effectiveTo,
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
                    return Results.Ok(AgentAssignmentDto(result.Record));
                }).ConfigureAwait(false);
            });
    }

    private static async Task<IResult> TransitionAgentDefinitionAsync(
        RbacService rbac,
        AuditTrail? audit,
        string organizationId,
        string definitionId,
        WorkforceAgentStatusRequest request,
        HttpContext context,
        IWorkforceAgentService agents,
        WorkforceTransactionRunner transactions,
        WorkforceDbContext workforceDb,
        bool publish)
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
            var change = new AgentDefinitionStatusChange(
                organizationId,
                definitionId,
                request.ExpectedRowVersion!.Value,
                principalId);
            var result = await transactions.RunAsync(
                    ct => publish
                        ? agents.PublishDefinitionAsync(change, ct)
                        : agents.DeprecateDefinitionAsync(change, ct),
                    (changed, _) =>
                    {
                        RecordWorkforceEvent(context, audit, changed.Event);
                        return Task.CompletedTask;
                    },
                    context.RequestAborted)
                .ConfigureAwait(false);
            return Results.Ok(AgentDefinitionDto(result.Record));
        }).ConfigureAwait(false);
    }

    private static Task<IResult> TransitionAgentAsync(
        RbacService rbac,
        AuditTrail? audit,
        string organizationId,
        string agentId,
        WorkforceAgentStateRequest request,
        HttpContext context,
        IWorkforceAgentService agents,
        WorkforceTransactionRunner transactions,
        WorkforceDbContext workforceDb,
        string transition)
    {
        return ExecuteTransitionAsync();

        async Task<IResult> ExecuteTransitionAsync()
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
                var change = new AgentStateChange(
                    organizationId,
                    agentId,
                    request.ExpectedRowVersion!.Value,
                    principalId,
                    request.Reason);
                var result = await transactions.RunAsync(
                        ct => transition switch
                        {
                            "activate" => agents.ActivateAgentAsync(change, ct),
                            "suspend" => agents.SuspendAgentAsync(change, ct),
                            "resume" => agents.ResumeAgentAsync(change, ct),
                            "retire" => agents.RetireAgentAsync(change, ct),
                            _ => throw new InvalidOperationException(
                                $"Unknown agent transition '{transition}'."),
                        },
                        (changed, _) =>
                        {
                            RecordWorkforceEvent(context, audit, changed.Event);
                            return Task.CompletedTask;
                        },
                        context.RequestAborted)
                    .ConfigureAwait(false);
                return Results.Ok(AgentDto(result.Record));
            }).ConfigureAwait(false);
        }
    }

    private static object MemberDto(HumanMemberRecord member) => new
    {
        memberId = member.MemberId,
        organizationId = member.OrganizationId,
        userId = member.UserId,
        givenName = member.GivenName,
        familyName = member.FamilyName,
        displayName = member.DisplayName,
        status = member.Status,
        primaryEngagementType = member.PrimaryEngagementType,
        employmentStartDate = member.EmploymentStartDate,
        employmentEndDate = member.EmploymentEndDate,
        createdAt = member.CreatedAt,
        updatedAt = member.UpdatedAt,
        rowVersion = member.RowVersion,
    };

    private static object EngagementDto(MemberEngagementRecord engagement) => new
    {
        engagementId = engagement.EngagementId,
        organizationId = engagement.OrganizationId,
        memberId = engagement.MemberId,
        engagementType = engagement.EngagementType,
        status = engagement.Status,
        startDate = engagement.StartDate,
        endDate = engagement.EndDate,
        jobTitleText = engagement.JobTitleText,
        reasonForEnding = engagement.ReasonForEnding,
        createdAt = engagement.CreatedAt,
        updatedAt = engagement.UpdatedAt,
        rowVersion = engagement.RowVersion,
    };

    private static object ContactDto(MemberContactPointRecord contact) => new
    {
        contactPointId = contact.ContactPointId,
        organizationId = contact.OrganizationId,
        memberId = contact.MemberId,
        kind = contact.Kind,
        value = contact.Value,
        isPrimary = contact.IsPrimary,
        createdAt = contact.CreatedAt,
        updatedAt = contact.UpdatedAt,
    };

    private static object AgentDefinitionDto(AgentDefinitionRecord definition) => new
    {
        definitionId = definition.DefinitionId,
        organizationId = definition.OrganizationId,
        key = definition.Key,
        name = definition.Name,
        purpose = definition.Purpose,
        definitionVersion = definition.DefinitionVersion,
        status = definition.Status,
        createdAt = definition.CreatedAt,
        updatedAt = definition.UpdatedAt,
        rowVersion = definition.RowVersion,
    };

    private static object AgentDto(WorkforceAgentRecord agent) => new
    {
        agentId = agent.AgentId,
        organizationId = agent.OrganizationId,
        definitionId = agent.DefinitionId,
        displayName = agent.DisplayName,
        lifecycle = agent.Lifecycle,
        configurationRevision = agent.ConfigurationRevision,
        operationalStatus = agent.OperationalStatus,
        suspendedReason = agent.SuspendedReason,
        effectiveFrom = agent.EffectiveFrom,
        retiredAt = agent.RetiredAt,
        supersededByAgentId = agent.SupersededByAgentId,
        createdAt = agent.CreatedAt,
        updatedAt = agent.UpdatedAt,
        rowVersion = agent.RowVersion,
    };

    private static object LifecycleEventDto(AgentLifecycleEventRecord item) => new
    {
        eventId = item.EventId,
        organizationId = item.OrganizationId,
        agentId = item.AgentId,
        eventType = item.EventType,
        reason = item.Reason,
        actorPrincipalId = item.ActorPrincipalId,
        occurredAt = item.OccurredAt,
    };

    private static object CapabilityDto(AgentCapabilityRecord capability) => new
    {
        capabilityId = capability.CapabilityId,
        organizationId = capability.OrganizationId,
        agentId = capability.AgentId,
        capabilityCode = capability.CapabilityCode,
        createdAt = capability.CreatedAt,
    };

    private static object BindingDto(AgentServiceBindingRecord binding) => new
    {
        bindingId = binding.BindingId,
        organizationId = binding.OrganizationId,
        agentId = binding.AgentId,
        serviceIdentityId = binding.ServiceIdentityId,
        bindingRole = binding.BindingRole,
        boundAt = binding.BoundAt,
        unboundAt = binding.UnboundAt,
        boundBy = binding.BoundBy,
    };

    private static object AgentAssignmentDto(AgentAssignmentRecord assignment) => new
    {
        agentAssignmentId = assignment.AgentAssignmentId,
        organizationId = assignment.OrganizationId,
        agentId = assignment.AgentId,
        targetKind = assignment.TargetKind,
        targetId = assignment.TargetId,
        effectiveFrom = assignment.EffectiveFrom,
        effectiveTo = assignment.EffectiveTo,
        status = assignment.Status,
        assignedBy = assignment.AssignedBy,
        createdAt = assignment.CreatedAt,
        updatedAt = assignment.UpdatedAt,
        rowVersion = assignment.RowVersion,
    };
}
