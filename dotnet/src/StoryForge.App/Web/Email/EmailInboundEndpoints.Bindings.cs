using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using StoryForge.App.Audit;
using StoryForge.App.Security;
using StoryForge.Email;

namespace StoryForge.App.Web.Email;

internal static partial class EmailInboundEndpoints
{
    private static void MapBindingRoutes(
        RouteGroupBuilder group,
        IEmailStore store,
        RbacService rbac,
        EmailInboundService? inbound)
    {
        group.MapGet("/inbound-bindings", (HttpContext context) =>
            EmailEndpointSupport.Execute(context, () =>
            {
                if (!EmailEndpointSupport.TryResolveScope(
                        context, rbac, RbacPermissions.EmailRead, out var scope, out var error))
                {
                    return error!;
                }

                var limit = ParseLimit(context.Request.Query["limit"].ToString(), 50);
                var items = store.ListInboundBindings(scope.OrganizationId)
                    .Where(binding => rbac.HasProjectPermission(
                        scope.Principal, binding.ProjectId, RbacPermissions.EmailRead))
                    .Take(limit)
                    .Select(binding => ToDto(store, binding))
                    .ToArray();
                return EmailEndpointSupport.JsonWithEtag(
                    new EmailInboundBindingListDto(items), "\"email-inbound-bindings\"");
            }));

        group.MapGet("/inbound-bindings/{bindingId}", (HttpContext context, string bindingId) =>
            EmailEndpointSupport.Execute(context, () =>
            {
                if (!EmailEndpointSupport.TryResolveScope(
                        context, rbac, RbacPermissions.EmailRead, out var scope, out var error))
                {
                    return error!;
                }

                var binding = store.GetInboundBinding(scope.OrganizationId, bindingId);
                if (binding is null)
                {
                    return EmailProblems.NotFound(context);
                }

                if (!rbac.HasProjectPermission(
                        scope.Principal, binding.ProjectId, RbacPermissions.EmailRead))
                {
                    return EmailProblems.Forbidden(context);
                }

                return EmailEndpointSupport.JsonWithEtag(
                    new EmailInboundBindingDetailDto(
                        ToDto(store, binding), ToCursorDto(store.GetInboundCursor(
                            scope.OrganizationId, binding.BindingId))),
                    EmailEndpointSupport.Etag(binding.BindingId, binding.Version));
            }));

        group.MapPost("/inbound-bindings", async Task<IResult> (HttpContext context) =>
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

                if (!EmailEndpointSupport.TryParseObject(
                        context, body, allowEmpty: false, out var json, out var bodyError))
                {
                    return bodyError!;
                }

                RejectUnknown(json, BindingFields);
                var input = ParseBindingInput(json, existing: null);
                var created = inbound.CreateBinding(
                    scope.OrganizationId, scope.Principal.Id, input, context.RequestAborted);
                var dto = ToDto(store, created);
                var location = $"/api/email/inbound-bindings/{created.BindingId}";
                EmailEndpointSupport.SaveIdempotency(
                    store, scope, context, key, body, StatusCodes.Status201Created,
                    JsonSerializer.Serialize(dto, EmailEndpointSupport.JsonOptions),
                    location, created.BindingId);
                return EmailEndpointSupport.JsonWithEtag(
                    dto, EmailEndpointSupport.Etag(created.BindingId, created.Version),
                    StatusCodes.Status201Created, location);
            }));

        group.MapPatch("/inbound-bindings/{bindingId}", async Task<IResult> (
                HttpContext context, string bindingId) =>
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

                var current = store.GetInboundBinding(scope.OrganizationId, bindingId);
                if (current is null)
                {
                    return EmailProblems.NotFound(context);
                }

                if (!EmailEndpointSupport.IfMatchSatisfied(
                        context, EmailEndpointSupport.Etag(bindingId, current.Version)))
                {
                    return EmailProblems.PreconditionFailed(context);
                }

                if (!EmailEndpointSupport.TryParseObject(
                        context, body, allowEmpty: false, out var json, out var bodyError))
                {
                    return bodyError!;
                }

                RejectUnknown(json, BindingFields);
                var input = ParseBindingInput(json, current);
                var updated = inbound.UpdateBinding(
                    scope.OrganizationId, scope.Principal.Id, bindingId, current.Version,
                    input, context.RequestAborted);
                var dto = ToDto(store, updated);
                EmailEndpointSupport.SaveIdempotency(
                    store, scope, context, key, body, StatusCodes.Status200OK,
                    JsonSerializer.Serialize(dto, EmailEndpointSupport.JsonOptions),
                    resourceId: bindingId);
                return EmailEndpointSupport.JsonWithEtag(
                    dto, EmailEndpointSupport.Etag(bindingId, updated.Version));
            }));

        group.MapDelete("/inbound-bindings/{bindingId}", async Task<IResult> (
                HttpContext context, string bindingId) =>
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

                var current = store.GetInboundBinding(scope.OrganizationId, bindingId);
                if (current is null)
                {
                    return EmailProblems.NotFound(context);
                }

                if (!EmailEndpointSupport.IfMatchSatisfied(
                        context, EmailEndpointSupport.Etag(bindingId, current.Version)))
                {
                    return EmailProblems.PreconditionFailed(context);
                }

                var updated = inbound.DisableBinding(
                    scope.OrganizationId, scope.Principal.Id, bindingId, current.Version);
                var dto = ToDto(store, updated);
                EmailEndpointSupport.SaveIdempotency(
                    store, scope, context, key, body, StatusCodes.Status200OK,
                    JsonSerializer.Serialize(dto, EmailEndpointSupport.JsonOptions),
                    resourceId: bindingId);
                return EmailEndpointSupport.JsonWithEtag(
                    dto, EmailEndpointSupport.Etag(bindingId, updated.Version));
            }));
    }
}
