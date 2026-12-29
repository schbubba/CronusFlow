using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using StoryForge.App.Security;
using StoryForge.Email;

namespace StoryForge.App.Web.Email;

internal static partial class EmailWorkflowEndpoints
{
    private static void MapVerifyRoute(
        RouteGroupBuilder group,
        IEmailStore store,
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
}
