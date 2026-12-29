using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using StoryForge.App.Audit;
using StoryForge.App.Security;
using StoryForge.Conductor.Projects;
using StoryForge.Core.Organizations;
using StoryForge.Email;

namespace StoryForge.App.Web.Email;

internal static partial class EmailEndpoints
{
    private static void MapConnectionRoutes(
        RouteGroupBuilder group,
        IEmailStore store,
        RbacService rbac,
        EmailAuditRecorder recorder,
        IEmailSecretVault vault,
        EmailOptions options,
        IReadOnlyDictionary<string, IEmailProvider> providers)
    {
        group.MapPost("/connections", async Task<IResult> (HttpContext context) =>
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

                RejectUnknown(json, "name", "providerKind", "config");
                var name = EmailValidation.NormalizeName(OptionalString(json, "name"));
                var providerKind = EmailValidation.ValidateProviderKind(OptionalString(json, "providerKind"));
                if (!json.TryGetProperty("config", out var configElement)
                    || configElement.ValueKind != JsonValueKind.Object)
                {
                    throw new EmailValidationException("config must be a JSON object.");
                }

                var configJson = EmailValidation.CanonicalConfigJson(providerKind, configElement);
                options.ValidateConnectionConfig(providerKind, configJson);
                if (recorder.Preflight() is { } auditError)
                {
                    return auditError;
                }

                var now = DateTimeOffset.UtcNow;
                var connectionId = EmailIds.NewConnectionId();
                var record = store.CreateConnection(new EmailConnectionRecord(
                    scope.OrganizationId,
                    connectionId,
                    name,
                    providerKind,
                    EmailConnectionStatuses.Pending,
                    configJson,
                    EmailSecretReferences.ForConnection(scope.OrganizationId, connectionId),
                    "[]",
                    "[]",
                    null,
                    1,
                    null,
                    null,
                    null,
                    now,
                    now,
                    null));
                recorder.RecordMandatory(
                    context,
                    EmailAuditEvents.ConnectionCreated,
                    EmailAuditEvents.EmailCategory,
                    "create",
                    "email_connection",
                    connectionId,
                    new Dictionary<string, object?>
                    {
                        ["connectionId"] = connectionId,
                        ["providerKind"] = providerKind,
                        ["status"] = record.Status,
                        ["version"] = record.Version,
                        ["connectionCount"] = store.ListConnections(scope.OrganizationId).Count,
                    },
                    rollback: () => store.DeleteConnectionForRollback(scope.OrganizationId, connectionId));
                var dto = await ToSafeDtoAsync(record, vault, context.RequestAborted).ConfigureAwait(false);
                var location = $"/api/email/connections/{connectionId}";
                var responseJson = EmailEndpointSupport.JsonWithEtag(
                    dto,
                    EmailEndpointSupport.Etag(connectionId, record.Version),
                    StatusCodes.Status201Created,
                    location);
                EmailEndpointSupport.SaveIdempotency(
                    store, scope, context, key, body, StatusCodes.Status201Created,
                    JsonSerializer.Serialize(dto, EmailEndpointSupport.JsonOptions),
                    location, connectionId);
                return responseJson;
            }));

        group.MapPatch("/connections/{connectionId}", async Task<IResult> (HttpContext context, string connectionId) =>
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

                RejectUnknown(json, "name", "config", "status");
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

                string? configJson = null;
                if (json.TryGetProperty("config", out var configElement)
                    && configElement.ValueKind != JsonValueKind.Null)
                {
                    if (configElement.ValueKind != JsonValueKind.Object)
                    {
                        throw new EmailValidationException("config must be a JSON object.");
                    }

                    configJson = EmailValidation.CanonicalConfigJson(current.ProviderKind, configElement);
                    options.ValidateConnectionConfig(current.ProviderKind, configJson);
                }

                string? status = null;
                if (json.TryGetProperty("status", out var statusElement)
                    && statusElement.ValueKind != JsonValueKind.Null)
                {
                    status = statusElement.ValueKind == JsonValueKind.String
                        ? statusElement.GetString()!.Trim().ToLowerInvariant()
                        : throw new EmailValidationException("status must be a string.");
                    if (status is not (EmailConnectionStatuses.Disabled or EmailConnectionStatuses.Pending))
                    {
                        throw new EmailValidationException(
                            "PATCH status may only disable or return a connection to pending.");
                    }
                }

                var name = json.TryGetProperty("name", out var nameElement)
                    && nameElement.ValueKind != JsonValueKind.Null
                        ? EmailValidation.NormalizeName(
                            nameElement.ValueKind == JsonValueKind.String
                                ? nameElement.GetString()
                                : throw new EmailValidationException("name must be a string."))
                        : null;
                if (recorder.Preflight() is { } auditError)
                {
                    return auditError;
                }

                var updated = store.UpdateConnection(
                    scope.OrganizationId,
                    connectionId,
                    new EmailConnectionUpdate(
                        name, status, configJson,
                        ClearVerification: configJson is not null || status is not null),
                    current.Version,
                    DateTimeOffset.UtcNow);
                recorder.RecordMandatory(
                    context,
                    status == EmailConnectionStatuses.Disabled
                        ? EmailAuditEvents.ConnectionDisabled
                        : EmailAuditEvents.ConnectionChanged,
                    EmailAuditEvents.EmailCategory,
                    status == EmailConnectionStatuses.Disabled ? "disable" : "update",
                    "email_connection",
                    connectionId,
                    new Dictionary<string, object?>
                    {
                        ["connectionId"] = connectionId,
                        ["providerKind"] = updated.ProviderKind,
                        ["status"] = updated.Status,
                        ["version"] = updated.Version,
                    },
                    rollback: () => store.RestoreConnection(current));
                var dto = await ToSafeDtoAsync(updated, vault, context.RequestAborted).ConfigureAwait(false);
                EmailEndpointSupport.SaveIdempotency(
                    store, scope, context, key, body, StatusCodes.Status200OK,
                    JsonSerializer.Serialize(dto, EmailEndpointSupport.JsonOptions),
                    resourceId: connectionId);
                return EmailEndpointSupport.JsonWithEtag(
                    dto,
                    EmailEndpointSupport.Etag(connectionId, updated.Version));
            }));

        group.MapDelete("/connections/{connectionId}", async Task<IResult> (HttpContext context, string connectionId) =>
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
                if (!string.IsNullOrWhiteSpace(previousSecret)
                    && providers.TryGetValue(current.ProviderKind, out var provider)
                    && provider is IEmailOAuthProvider oauthProvider)
                {
                    try
                    {
                        _ = await oauthProvider.RevokeAsync(
                                current, previousSecret, context.RequestAborted)
                            .ConfigureAwait(false);
                    }
                    catch (Exception)
                    {
                        // Remote revocation is best effort; local removal still proceeds.
                    }
                }

                await vault.RemoveAsync(scope.OrganizationId, connectionId, context.RequestAborted)
                    .ConfigureAwait(false);
                EmailConnectionRecord revoked;
                try
                {
                    revoked = store.RevokeConnection(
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
                        EmailAuditEvents.ConnectionDisconnected,
                        EmailAuditEvents.EmailCategory,
                        "revoke",
                        "email_connection",
                        connectionId,
                        new Dictionary<string, object?>
                        {
                            ["connectionId"] = connectionId,
                            ["providerKind"] = revoked.ProviderKind,
                            ["status"] = revoked.Status,
                            ["version"] = revoked.Version,
                        },
                        rollback: () => store.RestoreConnection(current));
                }
                catch
                {
                    await RestoreSecretAsync(vault, scope.OrganizationId, connectionId, previousSecret, context.RequestAborted)
                        .ConfigureAwait(false);
                    throw;
                }

                var dto = await ToSafeDtoAsync(revoked, vault, context.RequestAborted).ConfigureAwait(false);
                EmailEndpointSupport.SaveIdempotency(
                    store, scope, context, key, body, StatusCodes.Status200OK,
                    JsonSerializer.Serialize(dto, EmailEndpointSupport.JsonOptions),
                    resourceId: connectionId);
                return EmailEndpointSupport.JsonWithEtag(
                    dto,
                    EmailEndpointSupport.Etag(connectionId, revoked.Version));
            }));
    }
}
