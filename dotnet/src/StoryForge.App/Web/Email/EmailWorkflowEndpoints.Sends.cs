using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using StoryForge.App.Security;
using StoryForge.Email;

namespace StoryForge.App.Web.Email;

internal static partial class EmailWorkflowEndpoints
{
    private static void MapSendRoutes(
        RouteGroupBuilder group,
        IEmailStore store,
        RbacService rbac,
        EmailWorkflowService workflow)
    {
        group.MapGet("/sends", (HttpContext context) =>
            EmailEndpointSupport.Execute(context, () =>
            {
                if (!EmailEndpointSupport.TryResolveScope(
                        context, rbac, RbacPermissions.EmailRead, out var scope, out var error))
                {
                    return error!;
                }

                var projectId = context.Request.Query["projectId"].ToString();
                var status = context.Request.Query["status"].ToString();
                var limit = ParseLimit(context.Request.Query["limit"].ToString(), 50);
                if (!string.IsNullOrWhiteSpace(projectId)
                    && !rbac.HasProjectPermission(scope.Principal, projectId, RbacPermissions.EmailRead))
                {
                    return EmailProblems.Forbidden(context);
                }

                var sends = store.ListSends(
                        scope.OrganizationId,
                        string.IsNullOrWhiteSpace(projectId) ? null : projectId,
                        string.IsNullOrWhiteSpace(status) ? null : status,
                        limit)
                    .Where(send => store.GetDraft(scope.OrganizationId, send.DraftId) is { } draft
                        && rbac.HasProjectPermission(scope.Principal, draft.ProjectId, RbacPermissions.EmailRead))
                    .Select(EmailWorkflowDtoMapper.ToDto)
                    .ToArray();
                return EmailEndpointSupport.JsonWithEtag(
                    new EmailSendListDto(sends), "\"email-sends\"");
            }));

        group.MapGet("/sends/{sendId}", (HttpContext context, string sendId) =>
            EmailEndpointSupport.Execute(context, () =>
            {
                if (!EmailEndpointSupport.TryResolveScope(
                        context, rbac, RbacPermissions.EmailRead, out var scope, out var error))
                {
                    return error!;
                }

                var send = store.GetSend(scope.OrganizationId, sendId);
                if (send is null)
                {
                    return EmailProblems.NotFound(context);
                }

                var draft = store.GetDraft(scope.OrganizationId, send.DraftId);
                if (draft is null)
                {
                    return EmailProblems.NotFound(context);
                }

                if (!rbac.HasProjectPermission(scope.Principal, draft.ProjectId, RbacPermissions.EmailRead))
                {
                    return EmailProblems.Forbidden(context);
                }

                return EmailEndpointSupport.JsonWithEtag(
                    EmailWorkflowDtoMapper.ToDto(send), $"\"{sendId}\"");
            }));

        group.MapPost("/sends/{sendId}/retry",
            async Task<IResult> (HttpContext context, string sendId) =>
                await EmailEndpointSupport.ExecuteAsync(context, async () =>
                {
                    if (!EmailEndpointSupport.TryResolveScope(
                            context, rbac, RbacPermissions.EmailRead, out var scope, out var error))
                    {
                        return error!;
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

                    var send = store.GetSend(scope.OrganizationId, sendId);
                    if (send is null)
                    {
                        return EmailProblems.NotFound(context);
                    }

                    var draft = store.GetDraft(scope.OrganizationId, send.DraftId);
                    if (draft is null)
                    {
                        return EmailProblems.NotFound(context);
                    }

                    if (!rbac.HasProjectPermission(scope.Principal, draft.ProjectId, RbacPermissions.EmailSend))
                    {
                        return EmailProblems.Forbidden(context);
                    }

                    var retried = workflow.RetryFailedSend(
                        scope.OrganizationId, scope.Principal.Id, sendId);
                    var dto = EmailWorkflowDtoMapper.ToDto(retried);
                    EmailEndpointSupport.SaveIdempotency(
                        store, scope, context, key, body, StatusCodes.Status200OK,
                        JsonSerializer.Serialize(dto, EmailEndpointSupport.JsonOptions),
                        resourceId: sendId);
                    return EmailEndpointSupport.JsonWithEtag(dto, $"\"{sendId}\"");
                }));

        group.MapGet("/send-exceptions", (HttpContext context) =>
            EmailEndpointSupport.Execute(context, () =>
            {
                if (!EmailEndpointSupport.TryResolveScope(
                        context, rbac, RbacPermissions.EmailRead, out var scope, out var error))
                {
                    return error!;
                }

                var exceptions = store.ListExceptions(
                        scope.OrganizationId,
                        string.IsNullOrWhiteSpace(context.Request.Query["status"])
                            ? null
                            : context.Request.Query["status"].ToString(),
                        50)
                    .Where(exception =>
                    {
                        var send = store.GetSend(scope.OrganizationId, exception.SendId);
                        var draft = send is null
                            ? null
                            : store.GetDraft(scope.OrganizationId, send.DraftId);
                        return draft is not null
                            && rbac.HasProjectPermission(
                                scope.Principal, draft.ProjectId, RbacPermissions.EmailRead);
                    })
                    .Select(EmailWorkflowDtoMapper.ToDto)
                    .ToArray();
                return EmailEndpointSupport.JsonWithEtag(
                    new EmailSendExceptionListDto(exceptions), "\"email-send-exceptions\"");
            }));

        group.MapPost("/send-exceptions/{exceptionId}/resolve",
            async Task<IResult> (HttpContext context, string exceptionId) =>
                await EmailEndpointSupport.ExecuteAsync(context, async () =>
                {
                    if (!EmailEndpointSupport.TryResolveScope(
                            context, rbac, RbacPermissions.EmailRead, out var scope, out var error))
                    {
                        return error!;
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

                    if (!EmailEndpointSupport.TryParseObject(
                            context, body, allowEmpty: false, out var json, out var bodyError))
                    {
                        return bodyError!;
                    }

                    RejectUnknown(json, "note");
                    var note = RequiredString(json, "note");
                    var exception = store.GetException(scope.OrganizationId, exceptionId);
                    if (exception is null)
                    {
                        return EmailProblems.NotFound(context);
                    }

                    var send = store.GetSend(scope.OrganizationId, exception.SendId);
                    var draft = send is null
                        ? null
                        : store.GetDraft(scope.OrganizationId, send.DraftId);
                    if (draft is null)
                    {
                        return EmailProblems.NotFound(context);
                    }

                    if (!rbac.HasProjectPermission(scope.Principal, draft.ProjectId, RbacPermissions.EmailSend))
                    {
                        return EmailProblems.Forbidden(context);
                    }

                    var resolved = workflow.ResolveException(
                        scope.OrganizationId, scope.Principal.Id, exceptionId, note);
                    var dto = EmailWorkflowDtoMapper.ToDto(resolved);
                    EmailEndpointSupport.SaveIdempotency(
                        store, scope, context, key, body, StatusCodes.Status200OK,
                        JsonSerializer.Serialize(dto, EmailEndpointSupport.JsonOptions),
                        resourceId: exceptionId);
                    return EmailEndpointSupport.JsonWithEtag(dto, $"\"{exceptionId}\"");
                }));
    }
}
