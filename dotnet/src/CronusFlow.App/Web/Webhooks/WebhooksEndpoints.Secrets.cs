using Microsoft.AspNetCore.Http;
using CronusFlow.App.Security;
using CronusFlow.Webhooks;

namespace CronusFlow.App.Web.Webhooks;

internal static partial class WebhooksEndpoints
{
    private static async Task<IResult> HandleSecretPutAsync(
        HttpContext context,
        IWebhooksStore store,
        RbacService rbac,
        WebhooksAuditRecorder audit,
        IWebhookSecretVault vault,
        string kind,
        string webhookId,
        bool isEndpoint)
    {
        if (!WebhooksEndpointSupport.TryResolveScope(
                context, rbac, out var scope, out var error))
        {
            return error!;
        }

        if (WebhooksEndpointSupport.RequireIdempotencyKey(context, out var key)
            is { } keyError)
        {
            return keyError;
        }

        var bodyBytes = await WebhooksEndpointSupport.ReadBodyAsync(context);
        if (WebhooksEndpointSupport.TryReplay(context, store, scope, key, bodyBytes)
            is { } replay)
        {
            return replay;
        }

        if (!WebhooksEndpointSupport.TryParseObject(
                context, bodyBytes, allowEmpty: false, out var body, out var parseError))
        {
            return parseError!;
        }

        RejectUnknownProperties(body, "secret");
        var secret = ValidateSecretValue(RequireString(body, "secret"));

        WebhookSubscriptionRecord? previousSub = null;
        WebhookInboundEndpointRecord? previousEndpoint = null;
        if (isEndpoint)
        {
            previousEndpoint = store.GetInboundEndpoint(scope.OrganizationId, webhookId);
            if (previousEndpoint is null)
            {
                return WebhooksProblems.NotFound(context, EndpointResource, webhookId);
            }

            if (WebhooksEndpointSupport.CheckIfMatch(
                    context,
                    WebhooksEndpointSupport.Etag(
                        previousEndpoint.EndpointId, previousEndpoint.Version))
                is { } precondition)
            {
                return precondition;
            }
        }
        else
        {
            previousSub = store.GetSubscription(scope.OrganizationId, webhookId);
            if (previousSub is null)
            {
                return WebhooksProblems.NotFound(context, SubscriptionResource, webhookId);
            }

            if (WebhooksEndpointSupport.CheckIfMatch(
                    context,
                    WebhooksEndpointSupport.Etag(
                        previousSub.SubscriptionId, previousSub.Version))
                is { } precondition)
            {
                return precondition;
            }
        }

        if (audit.Preflight() is { } unavailable)
        {
            return unavailable;
        }

        var previousSecret = await vault.ResolveAsync(
                kind, scope.OrganizationId, webhookId, context.RequestAborted)
            .ConfigureAwait(false);
        var setStatus = await vault.SetAsync(
                kind, scope.OrganizationId, webhookId, secret, context.RequestAborted)
            .ConfigureAwait(false);
        var now = DateTimeOffset.UtcNow;
        int updatedVersion;
        DateTimeOffset? secretUpdatedAt;
        try
        {
            if (isEndpoint)
            {
                var updated = store.SetInboundEndpointSecretState(
                    scope.OrganizationId, webhookId, now, now);
                if (updated is null)
                {
                    await TryRestoreSecretAsync(
                        vault, kind, scope.OrganizationId, webhookId, previousSecret,
                        context.RequestAborted).ConfigureAwait(false);
                    return WebhooksProblems.NotFound(context, EndpointResource, webhookId);
                }

                updatedVersion = updated.Version;
                secretUpdatedAt = updated.SecretUpdatedAt;
            }
            else
            {
                var updated = store.SetSubscriptionSecretState(
                    scope.OrganizationId, webhookId, now, now);
                if (updated is null)
                {
                    await TryRestoreSecretAsync(
                        vault, kind, scope.OrganizationId, webhookId, previousSecret,
                        context.RequestAborted).ConfigureAwait(false);
                    return WebhooksProblems.NotFound(context, SubscriptionResource, webhookId);
                }

                updatedVersion = updated.Version;
                secretUpdatedAt = updated.SecretUpdatedAt;
            }
        }
        catch
        {
            await TryRestoreSecretAsync(
                vault, kind, scope.OrganizationId, webhookId, previousSecret,
                context.RequestAborted).ConfigureAwait(false);
            throw;
        }

        var action = previousSecret is null ? "set" : "rotate";
        var targetType = isEndpoint ? EndpointResource : SubscriptionResource;
        Action rollback = isEndpoint
            ? () => store.RestoreInboundEndpoint(previousEndpoint!)
            : () => store.RestoreSubscription(previousSub!);
        try
        {
            audit.RecordMandatory(
                context,
                WebhooksAuditEvents.SecretUpdated,
                WebhooksAuditEvents.CredentialsCategory,
                action,
                targetType,
                webhookId,
                SecretAuditMetadata(kind, webhookId, action, secretSet: true, updatedVersion),
                rollback: rollback);
        }
        catch
        {
            await TryRestoreSecretAsync(
                vault, kind, scope.OrganizationId, webhookId, previousSecret,
                context.RequestAborted).ConfigureAwait(false);
            throw;
        }

        var dto = new WebhookSecretStatusDto(
            kind,
            webhookId,
            SecretSet: true,
            setStatus.RestartRequired,
            Warning: null,
            secretUpdatedAt);
        context.Response.Headers.ETag =
            WebhooksEndpointSupport.Etag(webhookId, updatedVersion);
        WebhooksEndpointSupport.SaveIdempotency(
            store, scope, context, key, bodyBytes,
            StatusCodes.Status200OK, WebhooksEndpointSupport.Serialize(dto),
            null, webhookId);
        return WebhooksEndpointSupport.Json(dto);
    }

    private static async Task<IResult> HandleSecretDeleteAsync(
        HttpContext context,
        IWebhooksStore store,
        RbacService rbac,
        WebhooksAuditRecorder audit,
        IWebhookSecretVault vault,
        string kind,
        string webhookId,
        bool isEndpoint)
    {
        if (!WebhooksEndpointSupport.TryResolveScope(
                context, rbac, out var scope, out var error))
        {
            return error!;
        }

        if (WebhooksEndpointSupport.RequireIdempotencyKey(context, out var key)
            is { } keyError)
        {
            return keyError;
        }

        var bodyBytes = await WebhooksEndpointSupport.ReadBodyAsync(context);
        if (WebhooksEndpointSupport.TryReplay(context, store, scope, key, bodyBytes)
            is { } replay)
        {
            return replay;
        }

        WebhookSubscriptionRecord? previousSub = null;
        WebhookInboundEndpointRecord? previousEndpoint = null;
        if (isEndpoint)
        {
            previousEndpoint = store.GetInboundEndpoint(scope.OrganizationId, webhookId);
            if (previousEndpoint is null)
            {
                return WebhooksProblems.NotFound(context, EndpointResource, webhookId);
            }

            if (WebhooksEndpointSupport.CheckIfMatch(
                    context,
                    WebhooksEndpointSupport.Etag(
                        previousEndpoint.EndpointId, previousEndpoint.Version))
                is { } precondition)
            {
                return precondition;
            }
        }
        else
        {
            previousSub = store.GetSubscription(scope.OrganizationId, webhookId);
            if (previousSub is null)
            {
                return WebhooksProblems.NotFound(context, SubscriptionResource, webhookId);
            }

            if (WebhooksEndpointSupport.CheckIfMatch(
                    context,
                    WebhooksEndpointSupport.Etag(
                        previousSub.SubscriptionId, previousSub.Version))
                is { } precondition)
            {
                return precondition;
            }
        }

        if (audit.Preflight() is { } unavailable)
        {
            return unavailable;
        }

        var previousSecret = await vault.ResolveAsync(
                kind, scope.OrganizationId, webhookId, context.RequestAborted)
            .ConfigureAwait(false);
        var removedStatus = await vault.RemoveAsync(
                kind, scope.OrganizationId, webhookId, context.RequestAborted)
            .ConfigureAwait(false);
        var now = DateTimeOffset.UtcNow;
        int updatedVersion;
        try
        {
            if (isEndpoint)
            {
                var updated = store.SetInboundEndpointSecretState(
                    scope.OrganizationId, webhookId, null, now);
                if (updated is null)
                {
                    await TryRestoreSecretAsync(
                        vault, kind, scope.OrganizationId, webhookId, previousSecret,
                        context.RequestAborted).ConfigureAwait(false);
                    return WebhooksProblems.NotFound(context, EndpointResource, webhookId);
                }

                updatedVersion = updated.Version;
            }
            else
            {
                var updated = store.SetSubscriptionSecretState(
                    scope.OrganizationId, webhookId, null, now);
                if (updated is null)
                {
                    await TryRestoreSecretAsync(
                        vault, kind, scope.OrganizationId, webhookId, previousSecret,
                        context.RequestAborted).ConfigureAwait(false);
                    return WebhooksProblems.NotFound(context, SubscriptionResource, webhookId);
                }

                updatedVersion = updated.Version;
            }
        }
        catch
        {
            await TryRestoreSecretAsync(
                vault, kind, scope.OrganizationId, webhookId, previousSecret,
                context.RequestAborted).ConfigureAwait(false);
            throw;
        }

        var targetType = isEndpoint ? EndpointResource : SubscriptionResource;
        Action rollback = isEndpoint
            ? () => store.RestoreInboundEndpoint(previousEndpoint!)
            : () => store.RestoreSubscription(previousSub!);
        try
        {
            audit.RecordMandatory(
                context,
                WebhooksAuditEvents.SecretUpdated,
                WebhooksAuditEvents.CredentialsCategory,
                "remove",
                targetType,
                webhookId,
                SecretAuditMetadata(kind, webhookId, "remove", secretSet: false, updatedVersion),
                rollback: rollback);
        }
        catch
        {
            await TryRestoreSecretAsync(
                vault, kind, scope.OrganizationId, webhookId, previousSecret,
                context.RequestAborted).ConfigureAwait(false);
            throw;
        }

        var dto = new WebhookSecretStatusDto(
            kind,
            webhookId,
            SecretSet: false,
            removedStatus.RestartRequired,
            Warning: null,
            SecretUpdatedAt: null);
        context.Response.Headers.ETag =
            WebhooksEndpointSupport.Etag(webhookId, updatedVersion);
        WebhooksEndpointSupport.SaveIdempotency(
            store, scope, context, key, bodyBytes,
            StatusCodes.Status200OK, WebhooksEndpointSupport.Serialize(dto),
            null, webhookId);
        return WebhooksEndpointSupport.Json(dto);
    }

    private static Dictionary<string, object?> SecretAuditMetadata(
        string kind,
        string webhookId,
        string action,
        bool secretSet,
        int version) =>
        new()
        {
            ["webhookId"] = webhookId,
            ["kind"] = kind,
            ["action"] = action,
            ["secretSet"] = secretSet,
            ["version"] = version,
        };
}
