using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using StoryForge.App.Security;
using StoryForge.Email;

namespace StoryForge.App.Web.Email;

internal static partial class EmailWorkflowEndpoints
{
    private static void MapDraftRoutes(
        RouteGroupBuilder group,
        IEmailStore store,
        RbacService rbac,
        EmailWorkflowService workflow)
    {
        group.MapGet("/drafts", (HttpContext context) =>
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

                var drafts = store.ListDrafts(
                        scope.OrganizationId,
                        string.IsNullOrWhiteSpace(projectId) ? null : projectId,
                        string.IsNullOrWhiteSpace(status) ? null : status,
                        limit)
                    .Where(draft => rbac.HasProjectPermission(
                        scope.Principal, draft.ProjectId, RbacPermissions.EmailRead))
                    .Select(draft => EmailWorkflowDtoMapper.ToDto(store, draft))
                    .ToArray();
                return EmailEndpointSupport.JsonWithEtag(
                    new EmailDraftListDto(drafts), "\"email-drafts\"");
            }));

        group.MapPost("/drafts", async Task<IResult> (HttpContext context) =>
            await EmailEndpointSupport.ExecuteAsync(context, async () =>
            {
                if (!EmailEndpointSupport.TryResolveScope(
                        context, rbac, RbacPermissions.EmailRead, out var scope, out var error))
                {
                    return error!;
                }

                if (!scope.Principal.IsUser
                    || !rbac.HasAnyPermission(scope.Principal, RbacPermissions.EmailWrite))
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

                if (!EmailEndpointSupport.TryParseObject(
                        context, body, allowEmpty: false, out var json, out var bodyError))
                {
                    return bodyError!;
                }

                var input = ParseDraftInput(json);
                var draft = await workflow.CreateDraftAsync(
                        scope.OrganizationId,
                        scope.Principal.Id,
                        input,
                        cancellationToken: context.RequestAborted)
                    .ConfigureAwait(false);
                var dto = EmailWorkflowDtoMapper.ToDto(store, draft);
                var location = $"/api/email/drafts/{draft.DraftId}";
                EmailEndpointSupport.SaveIdempotency(
                    store,
                    scope,
                    context,
                    key,
                    body,
                    StatusCodes.Status201Created,
                    JsonSerializer.Serialize(dto, EmailEndpointSupport.JsonOptions),
                    location,
                    draft.DraftId);
                return EmailEndpointSupport.JsonWithEtag(
                    dto,
                    EmailEndpointSupport.Etag(draft.DraftId, draft.Version),
                    StatusCodes.Status201Created,
                    location);
            }));

        group.MapGet("/drafts/{draftId}", (HttpContext context, string draftId) =>
            EmailEndpointSupport.Execute(context, () =>
            {
                if (!EmailEndpointSupport.TryResolveScope(
                        context, rbac, RbacPermissions.EmailRead, out var scope, out var error))
                {
                    return error!;
                }

                var draft = store.GetDraft(scope.OrganizationId, draftId);
                if (draft is null)
                {
                    return EmailProblems.NotFound(context);
                }

                if (!rbac.HasProjectPermission(scope.Principal, draft.ProjectId, RbacPermissions.EmailRead))
                {
                    return EmailProblems.Forbidden(context);
                }

                return EmailEndpointSupport.JsonWithEtag(
                    EmailWorkflowDtoMapper.ToDto(store, draft),
                    EmailEndpointSupport.Etag(draft.DraftId, draft.Version));
            }));

        group.MapPatch("/drafts/{draftId}", async Task<IResult> (HttpContext context, string draftId) =>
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

                var draft = store.GetDraft(scope.OrganizationId, draftId);
                if (draft is null)
                {
                    return EmailProblems.NotFound(context);
                }

                if (!rbac.HasProjectPermission(scope.Principal, draft.ProjectId, RbacPermissions.EmailWrite))
                {
                    return EmailProblems.Forbidden(context);
                }

                if (!EmailEndpointSupport.IfMatchSatisfied(
                        context, EmailEndpointSupport.Etag(draftId, draft.Version)))
                {
                    return EmailProblems.PreconditionFailed(context);
                }

                var input = ParseDraftInput(json);
                var updated = await workflow.UpdateDraftAsync(
                        scope.OrganizationId,
                        scope.Principal.Id,
                        draftId,
                        draft.Version,
                        input,
                        context.RequestAborted)
                    .ConfigureAwait(false);
                var dto = EmailWorkflowDtoMapper.ToDto(store, updated);
                EmailEndpointSupport.SaveIdempotency(
                    store, scope, context, key, body, StatusCodes.Status200OK,
                    JsonSerializer.Serialize(dto, EmailEndpointSupport.JsonOptions),
                    resourceId: draftId);
                return EmailEndpointSupport.JsonWithEtag(
                    dto,
                    EmailEndpointSupport.Etag(draftId, updated.Version));
            }));
    }

    private static void MapDraftAction(
        RouteGroupBuilder group,
        IEmailStore store,
        RbacService rbac,
        Func<HttpContext, (EmailScope? Scope, IResult? Error)> resolve,
        EmailWorkflowService workflow)
    {
        group.MapPost("/drafts/{draftId}/submit",
            async Task<IResult> (HttpContext context, string draftId) =>
                await EmailEndpointSupport.ExecuteAsync(context, async () =>
                {
                    var (scope, error) = resolve(context);
                    if (scope is null)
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

                    var draft = store.GetDraft(scope.OrganizationId, draftId);
                    if (draft is null)
                    {
                        return EmailProblems.NotFound(context);
                    }

                    if (!rbac.HasProjectPermission(scope.Principal, draft.ProjectId, RbacPermissions.EmailWrite))
                    {
                        return EmailProblems.Forbidden(context);
                    }

                    if (!EmailEndpointSupport.IfMatchSatisfied(
                            context, EmailEndpointSupport.Etag(draftId, draft.Version)))
                    {
                        return EmailProblems.PreconditionFailed(context);
                    }

                    workflow.SubmitDraft(scope.OrganizationId, scope.Principal.Id, draftId, draft.Version);
                    var updated = store.GetDraft(scope.OrganizationId, draftId)!;
                    var dto = EmailWorkflowDtoMapper.ToDto(store, updated);
                    EmailEndpointSupport.SaveIdempotency(
                        store, scope, context, key, body, StatusCodes.Status200OK,
                        JsonSerializer.Serialize(dto, EmailEndpointSupport.JsonOptions),
                        resourceId: draftId);
                    return EmailEndpointSupport.JsonWithEtag(
                        dto, EmailEndpointSupport.Etag(draftId, updated.Version));
                }));

        group.MapPost("/drafts/{draftId}/cancel",
            async Task<IResult> (HttpContext context, string draftId) =>
                await EmailEndpointSupport.ExecuteAsync(context, async () =>
                {
                    var (scope, error) = resolve(context);
                    if (scope is null)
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

                    var draft = store.GetDraft(scope.OrganizationId, draftId);
                    if (draft is null)
                    {
                        return EmailProblems.NotFound(context);
                    }

                    if (!EmailEndpointSupport.IfMatchSatisfied(
                            context, EmailEndpointSupport.Etag(draftId, draft.Version)))
                    {
                        return EmailProblems.PreconditionFailed(context);
                    }

                    var updated = workflow.CancelDraft(
                        scope.OrganizationId, scope.Principal.Id, draftId, draft.Version);
                    var dto = EmailWorkflowDtoMapper.ToDto(store, updated);
                    EmailEndpointSupport.SaveIdempotency(
                        store, scope, context, key, body, StatusCodes.Status200OK,
                        JsonSerializer.Serialize(dto, EmailEndpointSupport.JsonOptions),
                        resourceId: draftId);
                    return EmailEndpointSupport.JsonWithEtag(
                        dto, EmailEndpointSupport.Etag(draftId, updated.Version));
                }));
    }
}
