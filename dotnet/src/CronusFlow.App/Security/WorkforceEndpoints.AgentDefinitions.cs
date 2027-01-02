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
    private static void MapAgentDefinitions(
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
    }
}
