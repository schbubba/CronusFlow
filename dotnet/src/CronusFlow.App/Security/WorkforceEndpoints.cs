using System.Globalization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using CronusFlow.App.Audit;
using CronusFlow.App.Workforce;
using CronusFlow.Data;
using CronusFlow.Organization;
using CronusFlow.Workforce;
using CronusFlow.Workforce.Data;

namespace CronusFlow.App.Security;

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

    private static void MapAgents(
        WebApplication app,
        RbacService rbac,
        AuditTrail? audit)
    {
        MapAgentDefinitions(app, rbac, audit);
        MapAgentCapabilitiesAndAssignments(app, rbac, audit);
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
