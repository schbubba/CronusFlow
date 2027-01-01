using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using CronusFlow.App.Audit;
using CronusFlow.App.Security;
using CronusFlow.Email;

namespace CronusFlow.App.Web.Email;

internal static partial class EmailInboundEndpoints
{
    private static void MapActionRoutes(
        RouteGroupBuilder group,
        IEmailStore store,
        RbacService rbac,
        EmailInboundService? inbound,
        AuditTrail? audit)
    {
        group.MapPost("/inbound-receipts/{receiptId}/release",
            async Task<IResult> (HttpContext context, string receiptId) =>
                await EmailEndpointSupport.ExecuteAsync(context, async () =>
                {
                    if (!EmailEndpointSupport.TryResolveScope(
                            context, rbac, RbacPermissions.EmailConnectionsManage,
                            out var scope, out var error))
                    {
                        return error!;
                    }

                    if (inbound is null)
                    {
                        return EmailProblems.ProviderUnavailable(
                            context, "The email inbound service is not available.");
                    }

                    if (EmailEndpointSupport.RequireIdempotencyKey(context, out var key) is { } keyError)
                    {
                        return keyError;
                    }

                    var body = await EmailEndpointSupport.ReadBodyAsync(context).ConfigureAwait(false);
                    if (EmailEndpointSupport.TryReplay(context, store, scope, key, body) is { } replay)
                    {
                        return replay;
                    }

                    var receipt = store.GetInboundReceipt(scope.OrganizationId, receiptId);
                    if (receipt is null)
                    {
                        return EmailProblems.NotFound(context);
                    }

                    if (!EmailEndpointSupport.IfMatchSatisfied(
                            context, $"\"{receiptId}\""))
                    {
                        return EmailProblems.PreconditionFailed(context);
                    }

                    string? reason = null;
                    if (body.Length > 0)
                    {
                        if (!EmailEndpointSupport.TryParseObject(
                                context, body, allowEmpty: true, out var json, out var bodyError))
                        {
                            return bodyError!;
                        }

                        RejectUnknown(json, "reason", "note");
                        reason = OptionalString(json, "reason") ?? OptionalString(json, "note");
                    }

                    try
                    {
                        var released = await inbound.ReleaseQuarantineAsync(
                                scope.OrganizationId, scope.Principal.Id, receiptId, reason,
                                context.RequestAborted)
                            .ConfigureAwait(false);
                        var dto = new EmailInboundReleaseDto(
                            ToDto(released.Receipt), ToDto(released.Trigger));
                        EmailEndpointSupport.SaveIdempotency(
                            store, scope, context, key, body, StatusCodes.Status200OK,
                            JsonSerializer.Serialize(dto, EmailEndpointSupport.JsonOptions),
                            resourceId: receiptId);
                        return EmailEndpointSupport.JsonWithEtag(
                            dto, $"\"{receiptId}\"");
                    }
                    catch (Exception exception)
                    {
                        RecordReleaseRejected(audit, receipt, scope.Principal.Id, exception);
                        throw;
                    }
                }));

        group.MapPost("/inbound-receipts/{receiptId}/reject",
            async Task<IResult> (HttpContext context, string receiptId) =>
                await EmailEndpointSupport.ExecuteAsync(context, async () =>
                {
                    if (!EmailEndpointSupport.TryResolveScope(
                            context, rbac, RbacPermissions.EmailConnectionsManage,
                            out var scope, out var error))
                    {
                        return error!;
                    }

                    if (inbound is null)
                    {
                        return EmailProblems.ProviderUnavailable(
                            context, "The email inbound service is not available.");
                    }

                    if (EmailEndpointSupport.RequireIdempotencyKey(context, out var key) is { } keyError)
                    {
                        return keyError;
                    }

                    var body = await EmailEndpointSupport.ReadBodyAsync(context).ConfigureAwait(false);
                    if (EmailEndpointSupport.TryReplay(context, store, scope, key, body) is { } replay)
                    {
                        return replay;
                    }

                    var receipt = store.GetInboundReceipt(scope.OrganizationId, receiptId);
                    if (receipt is null)
                    {
                        return EmailProblems.NotFound(context);
                    }

                    if (!EmailEndpointSupport.IfMatchSatisfied(context, $"\"{receiptId}\""))
                    {
                        return EmailProblems.PreconditionFailed(context);
                    }

                    string? note = null;
                    if (body.Length > 0)
                    {
                        if (!EmailEndpointSupport.TryParseObject(
                                context, body, allowEmpty: true, out var json, out var bodyError))
                        {
                            return bodyError!;
                        }

                        RejectUnknown(json, "note", "reason");
                        note = OptionalString(json, "note") ?? OptionalString(json, "reason");
                    }

                    var rejected = inbound.RejectQuarantine(
                        scope.OrganizationId, scope.Principal.Id, receiptId, note);
                    var dto = ToDto(rejected);
                    EmailEndpointSupport.SaveIdempotency(
                        store, scope, context, key, body, StatusCodes.Status200OK,
                        JsonSerializer.Serialize(dto, EmailEndpointSupport.JsonOptions),
                        resourceId: receiptId);
                    return EmailEndpointSupport.JsonWithEtag(dto, $"\"{receiptId}\"");
                }));

        group.MapPost("/inbound-triggers/{triggerId}/retry",
            async Task<IResult> (HttpContext context, string triggerId) =>
                await EmailEndpointSupport.ExecuteAsync(context, async () =>
                {
                    if (!EmailEndpointSupport.TryResolveScope(
                            context, rbac, RbacPermissions.EmailRead, out var scope, out var error))
                    {
                        return error!;
                    }

                    if (inbound is null)
                    {
                        return EmailProblems.ProviderUnavailable(
                            context, "The email inbound service is not available.");
                    }

                    var canManage = rbac.HasOrganizationPermission(
                        scope.Principal, scope.OrganizationId,
                        RbacPermissions.EmailConnectionsManage);
                    if (!canManage
                        && !rbac.HasAnyPermission(scope.Principal, RbacPermissions.EmailWrite))
                    {
                        return EmailProblems.Forbidden(context);
                    }

                    if (EmailEndpointSupport.RequireIdempotencyKey(context, out var key) is { } keyError)
                    {
                        return keyError;
                    }

                    var body = await EmailEndpointSupport.ReadBodyAsync(context).ConfigureAwait(false);
                    if (EmailEndpointSupport.TryReplay(context, store, scope, key, body) is { } replay)
                    {
                        return replay;
                    }

                    var trigger = store.GetInboundTrigger(scope.OrganizationId, triggerId);
                    if (trigger is null)
                    {
                        return EmailProblems.NotFound(context);
                    }

                    if (!canManage
                        && !rbac.HasProjectPermission(
                            scope.Principal, trigger.ProjectId, RbacPermissions.EmailWrite))
                    {
                        return EmailProblems.Forbidden(context);
                    }

                    var retried = inbound.RetryFailedTrigger(
                        scope.OrganizationId, scope.Principal.Id, triggerId);
                    var dto = ToDto(retried);
                    EmailEndpointSupport.SaveIdempotency(
                        store, scope, context, key, body, StatusCodes.Status200OK,
                        JsonSerializer.Serialize(dto, EmailEndpointSupport.JsonOptions),
                        resourceId: triggerId);
                    return EmailEndpointSupport.JsonWithEtag(dto, $"\"{triggerId}\"");
                }));
    }
}
