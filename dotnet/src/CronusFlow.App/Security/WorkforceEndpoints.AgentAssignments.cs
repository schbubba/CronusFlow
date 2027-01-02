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
    private static void MapAgentCapabilitiesAndAssignments(
        WebApplication app,
        RbacService rbac,
        AuditTrail? audit)
    {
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
}
