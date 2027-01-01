using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using CronusFlow.App.Audit;
using CronusFlow.App.Security;
using CronusFlow.Conductor.Projects;
using CronusFlow.Core.Organizations;
using CronusFlow.Email;

namespace CronusFlow.App.Web.Email;

internal static partial class EmailEndpoints
{
    private static void MapSecretRoutes(
        RouteGroupBuilder group,
        IEmailStore store,
        RbacService rbac,
        EmailAuditRecorder recorder,
        IEmailSecretVault vault)
    {
        group.MapPut("/connections/{connectionId}/secret", async Task<IResult> (HttpContext context, string connectionId) =>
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

                if (!EmailEndpointSupport.TryParseObject(context, body, allowEmpty: false, out var json, out var bodyError))
                {
                    return bodyError!;
                }

                RejectUnknown(json, "secret");
                var secret = EmailValidation.ValidateSecretString(
                    OptionalString(json, "secret"));
                var current = store.GetConnection(scope.OrganizationId, connectionId);
                if (current is null)
                {
                    return EmailProblems.NotFound(context);
                }

                if (!EmailEndpointSupport.IfMatchSatisfied(
                        context, EmailEndpointSupport.Etag(connectionId, current.Version)))
                {
                    return EmailProblems.PreconditionFailed(context);
                }

                if (recorder.Preflight() is { } auditError)
                {
                    return auditError;
                }

                var previousSecret = await TryResolveAsync(vault, scope.OrganizationId, connectionId, context.RequestAborted)
                    .ConfigureAwait(false);
                var status = await vault.SetAsync(scope.OrganizationId, connectionId, secret, context.RequestAborted)
                    .ConfigureAwait(false);
                var credentialAction = previousSecret is null ? "set" : "rotated";
                EmailConnectionRecord updated;
                try
                {
                    updated = store.MarkSecretChanged(
                        scope.OrganizationId, connectionId, current.Version, DateTimeOffset.UtcNow);
                }
                catch
                {
                    await RestoreSecretAsync(vault, scope.OrganizationId, connectionId, previousSecret, context.RequestAborted)
                        .ConfigureAwait(false);
                    throw;
                }

                try
                {
                    recorder.RecordMandatory(
                        context,
                        EmailAuditEvents.SecretUpdated,
                        EmailAuditEvents.CredentialsCategory,
                        credentialAction,
                        "email_connection",
                        $"{scope.OrganizationId}/{connectionId}",
                        new Dictionary<string, object?>
                        {
                            ["connectionId"] = connectionId,
                            ["providerKind"] = updated.ProviderKind,
                            ["status"] = updated.Status,
                            ["version"] = updated.Version,
                            ["credentialAction"] = credentialAction,
                            ["secretSet"] = status.SecretSet,
                            ["removed"] = false,
                            ["restartRequired"] = status.RestartRequired,
                        },
                        rollback: () => store.RestoreConnection(current));
                }
                catch
                {
                    await RestoreSecretAsync(vault, scope.OrganizationId, connectionId, previousSecret, context.RequestAborted)
                        .ConfigureAwait(false);
                    throw;
                }

                var response = EmailDtoMapper.ToStatus(status);
                EmailEndpointSupport.SaveIdempotency(
                    store, scope, context, key, body, StatusCodes.Status200OK,
                    JsonSerializer.Serialize(response, EmailEndpointSupport.JsonOptions),
                    resourceId: connectionId);
                return EmailEndpointSupport.JsonWithEtag(
                    response,
                    EmailEndpointSupport.Etag(connectionId, updated.Version));
            }));

        group.MapDelete("/connections/{connectionId}/secret", async Task<IResult> (HttpContext context, string connectionId) =>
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

                var current = store.GetConnection(scope.OrganizationId, connectionId);
                if (current is null)
                {
                    return EmailProblems.NotFound(context);
                }

                if (!EmailEndpointSupport.IfMatchSatisfied(
                        context, EmailEndpointSupport.Etag(connectionId, current.Version)))
                {
                    return EmailProblems.PreconditionFailed(context);
                }

                if (recorder.Preflight() is { } auditError)
                {
                    return auditError;
                }

                var previousSecret = await TryResolveAsync(vault, scope.OrganizationId, connectionId, context.RequestAborted)
                    .ConfigureAwait(false);
                var status = await vault.RemoveAsync(scope.OrganizationId, connectionId, context.RequestAborted)
                    .ConfigureAwait(false);
                EmailConnectionRecord updated;
                try
                {
                    updated = store.MarkSecretChanged(
                        scope.OrganizationId, connectionId, current.Version, DateTimeOffset.UtcNow);
                }
                catch
                {
                    await RestoreSecretAsync(vault, scope.OrganizationId, connectionId, previousSecret, context.RequestAborted)
                        .ConfigureAwait(false);
                    throw;
                }

                try
                {
                    recorder.RecordMandatory(
                        context,
                        EmailAuditEvents.SecretUpdated,
                        EmailAuditEvents.CredentialsCategory,
                        "remove",
                        "email_connection",
                        $"{scope.OrganizationId}/{connectionId}",
                        new Dictionary<string, object?>
                        {
                            ["connectionId"] = connectionId,
                            ["providerKind"] = updated.ProviderKind,
                            ["status"] = updated.Status,
                            ["version"] = updated.Version,
                            ["credentialAction"] = "removed",
                            ["secretSet"] = false,
                            ["removed"] = previousSecret is not null,
                            ["restartRequired"] = status.RestartRequired,
                        },
                        rollback: () => store.RestoreConnection(current));
                }
                catch
                {
                    await RestoreSecretAsync(vault, scope.OrganizationId, connectionId, previousSecret, context.RequestAborted)
                        .ConfigureAwait(false);
                    throw;
                }

                var response = new EmailSecretStatusDto(false, status.RestartRequired, status.Warning);
                EmailEndpointSupport.SaveIdempotency(
                    store, scope, context, key, body, StatusCodes.Status200OK,
                    JsonSerializer.Serialize(response, EmailEndpointSupport.JsonOptions),
                    resourceId: connectionId);
                return EmailEndpointSupport.JsonWithEtag(
                    response,
                    EmailEndpointSupport.Etag(connectionId, updated.Version));
            }));
    }
}
