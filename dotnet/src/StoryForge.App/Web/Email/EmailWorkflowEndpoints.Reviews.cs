using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using StoryForge.App.Security;
using StoryForge.Email;

namespace StoryForge.App.Web.Email;

internal static partial class EmailWorkflowEndpoints
{
    private static void MapApprovalRoutes(
        RouteGroupBuilder group,
        IEmailStore store,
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
}
