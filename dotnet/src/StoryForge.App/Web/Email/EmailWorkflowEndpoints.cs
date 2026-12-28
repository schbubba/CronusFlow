using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using StoryForge.App.Security;
using StoryForge.Email;

namespace StoryForge.App.Web.Email;

internal sealed record EmailVerifyResultDto(
    bool Success,
    string? ErrorCode,
    string? SafeError,
    string? AccountLabel,
    IReadOnlyList<string> Capabilities);

internal static class EmailWorkflowEndpoints
{
    private static readonly string[] DraftFields =
    [
        "projectId", "connectionId", "to", "cc", "bcc", "subject", "bodyText",
        "attachments", "runId", "stepId", "operationId", "workItemId",
    ];

    public static void Map(
        RouteGroupBuilder group,
        EmailStore store,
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

        MapDraftAction(group, store, rbac, context =>
        {
            if (!EmailEndpointSupport.TryResolveScope(
                    context, rbac, RbacPermissions.EmailRead, out var scope, out var error))
            {
                return (null, error);
            }

            return (scope, null);
        }, workflow);
        MapApprovalRoutes(group, store, rbac, workflow);
        MapSendRoutes(group, store, rbac, workflow);
        MapVerifyRoute(group, store, rbac, workflow);
    }

    private static void MapDraftAction(
        RouteGroupBuilder group,
        EmailStore store,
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

    private static void MapApprovalRoutes(
        RouteGroupBuilder group,
        EmailStore store,
        RbacService rbac,
        EmailWorkflowService workflow)
    {
        foreach (var decision in new[] { EmailApprovalDecisions.Approved, EmailApprovalDecisions.Rejected })
        {
            var path = decision == EmailApprovalDecisions.Approved ? "approve" : "reject";
            group.MapPost($"/drafts/{{draftId}}/{path}",
                async Task<IResult> (HttpContext context, string draftId) =>
                    await EmailEndpointSupport.ExecuteAsync(context, async () =>
                    {
                        if (!EmailEndpointSupport.TryResolveScope(
                                context, rbac, RbacPermissions.EmailRead, out var scope, out var error))
                        {
                            return error!;
                        }

                        if (!scope.Principal.IsUser
                            || !rbac.HasAnyPermission(scope.Principal, RbacPermissions.EmailSend))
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

                        string? note = null;
                        if (body.Length > 0)
                        {
                            if (!EmailEndpointSupport.TryParseObject(
                                    context, body, allowEmpty: true, out var json, out var bodyError))
                            {
                                return bodyError!;
                            }

                            RejectUnknown(json, "note");
                            if (json.TryGetProperty("note", out var noteValue))
                            {
                                if (noteValue.ValueKind != JsonValueKind.String)
                                {
                                    return EmailProblems.Validation(context, "note must be a string.");
                                }

                                note = noteValue.GetString();
                            }
                        }

                        var draft = store.GetDraft(scope.OrganizationId, draftId);
                        if (draft is null)
                        {
                            return EmailProblems.NotFound(context);
                        }

                        if (!rbac.HasProjectPermission(scope.Principal, draft.ProjectId, RbacPermissions.EmailSend))
                        {
                            return EmailProblems.Forbidden(context);
                        }

                        if (!EmailEndpointSupport.IfMatchSatisfied(
                                context, EmailEndpointSupport.Etag(draftId, draft.Version)))
                        {
                            return EmailProblems.PreconditionFailed(context);
                        }

                        var result = await workflow.DecideDraftAsync(
                                scope.OrganizationId,
                                scope.Principal.Id,
                                draftId,
                                draft.Version,
                                decision,
                                note,
                                context.RequestAborted)
                            .ConfigureAwait(false);
                        var dto = EmailWorkflowDtoMapper.ToDto(store, result.Draft);
                        EmailEndpointSupport.SaveIdempotency(
                            store, scope, context, key, body, StatusCodes.Status200OK,
                            JsonSerializer.Serialize(dto, EmailEndpointSupport.JsonOptions),
                            resourceId: draftId);
                        return EmailEndpointSupport.JsonWithEtag(
                            dto, EmailEndpointSupport.Etag(draftId, result.Draft.Version));
                    }));
        }
    }

    private static void MapSendRoutes(
        RouteGroupBuilder group,
        EmailStore store,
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

    private static void MapVerifyRoute(
        RouteGroupBuilder group,
        EmailStore store,
        RbacService rbac,
        EmailWorkflowService workflow)
    {
        group.MapPost("/connections/{connectionId}/verify",
            async Task<IResult> (HttpContext context, string connectionId) =>
                await EmailEndpointSupport.ExecuteAsync(context, async () =>
                {
                    if (!EmailEndpointSupport.TryResolveScope(
                            context, rbac, RbacPermissions.EmailConnectionsManage, out var scope, out var error))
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

                    var connection = store.GetConnection(scope.OrganizationId, connectionId);
                    if (connection is null)
                    {
                        return EmailProblems.NotFound(context);
                    }

                    if (!EmailEndpointSupport.IfMatchSatisfied(
                            context, EmailEndpointSupport.Etag(connectionId, connection.Version)))
                    {
                        return EmailProblems.PreconditionFailed(context);
                    }

                    var result = await workflow.VerifyConnectionAsync(
                            scope.OrganizationId,
                            scope.Principal.Id,
                            connectionId,
                            connection.Version,
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    var updated = store.GetConnection(scope.OrganizationId, connectionId)!;
                    var dto = new EmailVerifyResultDto(
                        result.Success,
                        result.ErrorCode,
                        result.SafeError,
                        result.AccountLabel,
                        result.Capabilities);
                    EmailEndpointSupport.SaveIdempotency(
                        store, scope, context, key, body, StatusCodes.Status200OK,
                        JsonSerializer.Serialize(dto, EmailEndpointSupport.JsonOptions),
                        resourceId: connectionId);
                    return EmailEndpointSupport.JsonWithEtag(
                        dto, EmailEndpointSupport.Etag(connectionId, updated.Version));
                }));
    }

    private static EmailDraftInput ParseDraftInput(JsonElement json)
    {
        RejectUnknown(json, DraftFields);
        if (json.TryGetProperty("bodyHtml", out _) || json.TryGetProperty("body_html", out _))
        {
            throw new EmailValidationException(
                "HTML drafts are not supported in the first slice; use plain bodyText.");
        }

        var projectId = RequiredString(json, "projectId");
        var connectionId = RequiredString(json, "connectionId");
        var to = StringArray(json, "to");
        var cc = StringArray(json, "cc");
        var bcc = StringArray(json, "bcc");
        var subject = RequiredString(json, "subject");
        var bodyText = RequiredString(json, "bodyText");
        var attachments = new List<EmailDraftAttachment>();
        if (json.TryGetProperty("attachments", out var attachmentValue))
        {
            if (attachmentValue.ValueKind == JsonValueKind.Null)
            {
                // no attachments
            }
            else if (attachmentValue.ValueKind != JsonValueKind.Array)
            {
                throw new EmailValidationException("attachments must be an array.");
            }
            else
            {
                foreach (var item in attachmentValue.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object)
                    {
                        throw new EmailValidationException("Each attachment must be an object.");
                    }

                    RejectUnknown(item, "projectId", "artifactId", "version", "fileName",
                        "mediaType", "byteLength", "sha256");
                    attachments.Add(new EmailDraftAttachment(
                        OptionalString(item, "projectId") ?? projectId,
                        RequiredString(item, "artifactId"),
                        RequiredInt(item, "version"),
                        RequiredString(item, "fileName"),
                        RequiredString(item, "mediaType"),
                        RequiredLong(item, "byteLength"),
                        OptionalString(item, "sha256")));
                }
            }
        }

        return new EmailDraftInput(
            projectId,
            connectionId,
            to,
            cc,
            bcc,
            subject,
            bodyText,
            attachments,
            OptionalString(json, "runId"),
            OptionalString(json, "stepId"),
            OptionalString(json, "operationId"),
            OptionalString(json, "workItemId"));
    }

    private static void RejectUnknown(JsonElement json, params string[] allowed)
    {
        if (json.ValueKind != JsonValueKind.Object)
        {
            throw new EmailValidationException("The request body must be a JSON object.");
        }

        foreach (var property in json.EnumerateObject())
        {
            if (!allowed.Contains(property.Name, StringComparer.Ordinal))
            {
                throw new EmailValidationException($"Field '{property.Name}' is not allowed.");
            }
        }
    }

    private static string RequiredString(JsonElement json, string name)
    {
        if (!json.TryGetProperty(name, out var value)
            || value.ValueKind != JsonValueKind.String
            || string.IsNullOrWhiteSpace(value.GetString()))
        {
            throw new EmailValidationException($"{name} is required.");
        }

        return value.GetString()!;
    }

    private static string? OptionalString(JsonElement json, string name)
    {
        if (!json.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (value.ValueKind != JsonValueKind.String)
        {
            throw new EmailValidationException($"{name} must be a string.");
        }

        return string.IsNullOrWhiteSpace(value.GetString()) ? null : value.GetString();
    }

    private static int RequiredInt(JsonElement json, string name)
    {
        if (!json.TryGetProperty(name, out var value)
            || value.ValueKind != JsonValueKind.Number
            || !value.TryGetInt32(out var number))
        {
            throw new EmailValidationException($"{name} must be an integer.");
        }

        return number;
    }

    private static long RequiredLong(JsonElement json, string name)
    {
        if (!json.TryGetProperty(name, out var value)
            || value.ValueKind != JsonValueKind.Number
            || !value.TryGetInt64(out var number))
        {
            throw new EmailValidationException($"{name} must be an integer.");
        }

        return number;
    }

    private static IReadOnlyList<string> StringArray(JsonElement json, string name)
    {
        if (!json.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null)
        {
            return [];
        }

        if (value.ValueKind != JsonValueKind.Array
            || value.EnumerateArray().Any(item => item.ValueKind != JsonValueKind.String))
        {
            throw new EmailValidationException($"{name} must be an array of strings.");
        }

        return value.EnumerateArray().Select(item => item.GetString() ?? string.Empty).ToArray();
    }

    private static int ParseLimit(string? value, int fallback) =>
        int.TryParse(value, out var parsed) ? Math.Clamp(parsed, 1, 100) : fallback;
}
