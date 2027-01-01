using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using CronusFlow.App.Web.Workflows;
using CronusFlow.Webhooks;

namespace CronusFlow.App.Web.Webhooks;

internal static partial class WebhooksEndpoints
{
    private static void MapSubscriptions(
        RouteGroupBuilder group,
        IWebhooksStore store,
        Security.RbacService rbac,
        WebhooksAuditRecorder audit,
        IWebhookSecretVault vault,
        WebhooksManagementService management)
    {
        group.MapGet("/subscriptions", (HttpContext context) =>
            WebhooksEndpointSupport.Execute(context, () =>
            {
                if (!WebhooksEndpointSupport.TryResolveScope(
                        context, rbac, out var scope, out var error))
                {
                    return error!;
                }

                var items = store.ListSubscriptions(scope.OrganizationId)
                    .Select(WebhooksDtoMapper.ToDto)
                    .ToArray();
                return WebhooksEndpointSupport.Json(new { items, count = items.Length });
            }));

        group.MapGet("/subscriptions/{subscriptionId}", (
            string subscriptionId, HttpContext context) =>
            WebhooksEndpointSupport.Execute(context, () =>
            {
                if (!WebhooksEndpointSupport.TryResolveScope(
                        context, rbac, out var scope, out var error))
                {
                    return error!;
                }

                var record = store.GetSubscription(scope.OrganizationId, subscriptionId);
                if (record is null)
                {
                    return WebhooksProblems.NotFound(
                        context, SubscriptionResource, subscriptionId);
                }

                context.Response.Headers.ETag =
                    WebhooksEndpointSupport.Etag(record.SubscriptionId, record.Version);
                return WebhooksEndpointSupport.Json(WebhooksDtoMapper.ToDto(record));
            }));

        group.MapPost("/subscriptions", async (HttpContext context) =>
        {
            return await WebhooksEndpointSupport.ExecuteAsync(context, async () =>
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
                if (WebhooksEndpointSupport.TryReplay(
                        context, store, scope, key, bodyBytes) is { } replay)
                {
                    return replay;
                }

                if (!WebhooksEndpointSupport.TryParseObject(
                        context, bodyBytes, allowEmpty: false, out var body, out var parseError))
                {
                    return parseError!;
                }

                RejectUnknownProperties(
                    body, "name", "projectId", "targetUrl", "eventTypes", "schemaVersion");
                var name = WebhookValidation.NormalizeName(RequireString(body, "name"));
                var projectId = management.ValidateSubscriptionProject(
                    scope.OrganizationId,
                    OptionalString(body, "projectId"));

                var targetUrl = (await management.ValidateSubscriptionTargetAsync(
                        RequireString(body, "targetUrl"),
                        context.RequestAborted)
                    .ConfigureAwait(false)).AbsoluteUri;
                var eventTypes = WebhookValidation.NormalizeEventTypes(
                    RequireStringArray(body, "eventTypes"));
                var schemaVersion = WebhookValidation.ValidateSchemaVersion(
                    OptionalInt(body, "schemaVersion") ?? WebhookLimits.SchemaVersion);
                if (audit.Preflight() is { } unavailable)
                {
                    return unavailable;
                }

                var now = DateTimeOffset.UtcNow;
                var id = WebhookIds.NewSubscriptionId();
                var record = new WebhookSubscriptionRecord(
                    scope.OrganizationId,
                    id,
                    name,
                    projectId,
                    targetUrl,
                    eventTypes,
                    schemaVersion,
                    WebhookSecretReferences.ForSubscription(scope.OrganizationId, id),
                    WebhookSubscriptionStatuses.Active,
                    1,
                    null,
                    now,
                    now,
                    null);
                var created = store.CreateSubscription(record);
                audit.RecordMandatory(
                    context,
                    WebhooksAuditEvents.SubscriptionCreated,
                    WebhooksAuditEvents.WebhooksCategory,
                    "create",
                    SubscriptionResource,
                    created.SubscriptionId,
                    SubscriptionAuditMetadata(created, "created", ["name", "projectId", "targetUrl", "eventTypes", "schemaVersion"]),
                    rollback: () => store.DeleteSubscriptionForRollback(
                        scope.OrganizationId, created.SubscriptionId));
                return CreatedSubscription(
                    context, store, scope, key, bodyBytes, created);
            });
        });

        group.MapPatch("/subscriptions/{subscriptionId}", (
            string subscriptionId, HttpContext context) =>
            WebhooksEndpointSupport.ExecuteAsync(context, async () =>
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
                if (WebhooksEndpointSupport.TryReplay(
                        context, store, scope, key, bodyBytes) is { } replay)
                {
                    return replay;
                }

                if (!WebhooksEndpointSupport.TryParseObject(
                        context, bodyBytes, allowEmpty: false, out var body, out var parseError))
                {
                    return parseError!;
                }

                RejectUnknownProperties(
                    body, "name", "targetUrl", "eventTypes", "schemaVersion", "status", "projectId");
                var current = store.GetSubscription(scope.OrganizationId, subscriptionId);
                if (current is null)
                {
                    return WebhooksProblems.NotFound(
                        context, SubscriptionResource, subscriptionId);
                }

                if (WebhooksEndpointSupport.CheckIfMatch(
                        context,
                        WebhooksEndpointSupport.Etag(current.SubscriptionId, current.Version))
                    is { } precondition)
                {
                    return precondition;
                }

                if (body.TryGetProperty("projectId", out _)
                    && !string.Equals(
                        OptionalString(body, "projectId"),
                        current.ProjectId,
                        StringComparison.Ordinal))
                {
                    throw new WebhookValidationException(
                        "projectId is immutable after creation.");
                }

                var name = OptionalString(body, "name");
                if (name is not null)
                {
                    name = WebhookValidation.NormalizeName(name);
                }

                var targetUrl = OptionalString(body, "targetUrl");
                if (targetUrl is not null)
                {
                    targetUrl = (await management.ValidateSubscriptionTargetAsync(
                            targetUrl, context.RequestAborted)
                        .ConfigureAwait(false)).AbsoluteUri;
                }

                IReadOnlyList<string>? eventTypes = null;
                if (body.TryGetProperty("eventTypes", out var eventTypesElement)
                    && eventTypesElement.ValueKind != JsonValueKind.Null)
                {
                    eventTypes = WebhookValidation.NormalizeEventTypes(
                        RequireStringArray(body, "eventTypes"));
                }

                var schemaVersion = OptionalInt(body, "schemaVersion");
                if (schemaVersion is not null)
                {
                    WebhookValidation.ValidateSchemaVersion(schemaVersion);
                }

                var status = OptionalString(body, "status");
                if (status is not null)
                {
                    status = status.Trim().ToLowerInvariant();
                    if (!WebhookSubscriptionStatuses.IsManageable(status))
                    {
                        throw new WebhookValidationException(
                            "status must be active or disabled.");
                    }
                }

                if (audit.Preflight() is { } unavailable)
                {
                    return unavailable;
                }

                var updated = store.UpdateSubscription(
                    scope.OrganizationId,
                    subscriptionId,
                    new WebhookSubscriptionUpdate(
                        name, targetUrl, eventTypes, schemaVersion, status),
                    current.Version,
                    DateTimeOffset.UtcNow);
                if (updated is null)
                {
                    return WebhooksProblems.NotFound(
                        context, SubscriptionResource, subscriptionId);
                }

                var changes = SubscriptionChanges(current, updated);
                var statusChanged = !string.Equals(current.Status, updated.Status, StringComparison.Ordinal);
                var (eventType, action, changeType) = statusChanged
                    ? updated.Status == WebhookSubscriptionStatuses.Disabled
                        ? (WebhooksAuditEvents.SubscriptionDisabled, "disable", "disabled")
                        : (WebhooksAuditEvents.SubscriptionEnabled, "enable", "enabled")
                    : (WebhooksAuditEvents.SubscriptionUpdated, "update", "updated");
                audit.RecordMandatory(
                    context,
                    eventType,
                    WebhooksAuditEvents.WebhooksCategory,
                    action,
                    SubscriptionResource,
                    updated.SubscriptionId,
                    SubscriptionAuditMetadata(updated, changeType, changes),
                    rollback: () => store.RestoreSubscription(current));
                return UpdatedSubscription(
                    context, store, scope, key, bodyBytes, updated);
            }));

        group.MapDelete("/subscriptions/{subscriptionId}", (
            string subscriptionId, HttpContext context) =>
            WebhooksEndpointSupport.ExecuteAsync(context, async () =>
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
                if (WebhooksEndpointSupport.TryReplay(
                        context, store, scope, key, bodyBytes) is { } replay)
                {
                    return replay;
                }

                var current = store.GetSubscription(scope.OrganizationId, subscriptionId);
                if (current is null)
                {
                    return WebhooksProblems.NotFound(
                        context, SubscriptionResource, subscriptionId);
                }

                if (WebhooksEndpointSupport.CheckIfMatch(
                        context,
                        WebhooksEndpointSupport.Etag(current.SubscriptionId, current.Version))
                    is { } precondition)
                {
                    return precondition;
                }

                if (audit.Preflight() is { } unavailable)
                {
                    return unavailable;
                }

                var previousSecret = await vault.ResolveAsync(
                        WebhookSecretReferences.SubscriptionsKind,
                        scope.OrganizationId,
                        subscriptionId,
                        context.RequestAborted)
                    .ConfigureAwait(false);
                await vault.RemoveAsync(
                        WebhookSecretReferences.SubscriptionsKind,
                        scope.OrganizationId,
                        subscriptionId,
                        context.RequestAborted)
                    .ConfigureAwait(false);
                WebhookSubscriptionRecord? deleted;
                try
                {
                    deleted = store.DeleteSubscription(
                        scope.OrganizationId, subscriptionId, current.Version, DateTimeOffset.UtcNow);
                }
                catch
                {
                    await TryRestoreSecretAsync(
                        vault,
                        WebhookSecretReferences.SubscriptionsKind,
                        scope.OrganizationId,
                        subscriptionId,
                        previousSecret,
                        context.RequestAborted).ConfigureAwait(false);
                    throw;
                }

                if (deleted is null)
                {
                    await TryRestoreSecretAsync(
                        vault,
                        WebhookSecretReferences.SubscriptionsKind,
                        scope.OrganizationId,
                        subscriptionId,
                        previousSecret,
                        context.RequestAborted).ConfigureAwait(false);
                    return WebhooksProblems.NotFound(
                        context, SubscriptionResource, subscriptionId);
                }

                try
                {
                    audit.RecordMandatory(
                        context,
                        WebhooksAuditEvents.SubscriptionDeleted,
                        WebhooksAuditEvents.WebhooksCategory,
                        "delete",
                        SubscriptionResource,
                        deleted.SubscriptionId,
                        SubscriptionAuditMetadata(deleted, "deleted", ["status", "deletedAt"]),
                        rollback: () => store.RestoreSubscription(current));
                }
                catch
                {
                    await TryRestoreSecretAsync(
                        vault,
                        WebhookSecretReferences.SubscriptionsKind,
                        scope.OrganizationId,
                        subscriptionId,
                        previousSecret,
                        context.RequestAborted).ConfigureAwait(false);
                    throw;
                }

                WebhooksEndpointSupport.SaveIdempotency(
                    store, scope, context, key, bodyBytes,
                    StatusCodes.Status204NoContent, string.Empty, null, deleted.SubscriptionId);
                return Results.NoContent();
            }));

        group.MapGet("/subscriptions/{subscriptionId}/secret", (
            string subscriptionId, HttpContext context) =>
            WebhooksEndpointSupport.ExecuteAsync(context, async () =>
            {
                if (!WebhooksEndpointSupport.TryResolveScope(
                        context, rbac, out var scope, out var error))
                {
                    return error!;
                }

                var record = store.GetSubscription(scope.OrganizationId, subscriptionId);
                if (record is null)
                {
                    return WebhooksProblems.NotFound(
                        context, SubscriptionResource, subscriptionId);
                }

                var status = await vault.GetStatusAsync(
                        WebhookSecretReferences.SubscriptionsKind,
                        scope.OrganizationId,
                        subscriptionId,
                        context.RequestAborted)
                    .ConfigureAwait(false);
                return WebhooksEndpointSupport.Json(WebhooksDtoMapper.ToStatusDto(
                    WebhookSecretReferences.SubscriptionsKind,
                    subscriptionId,
                    status,
                    record.SecretUpdatedAt));
            }));

        group.MapPut("/subscriptions/{subscriptionId}/secret", (
            string subscriptionId, HttpContext context) =>
            WebhooksEndpointSupport.ExecuteAsync(context, () =>
                HandleSecretPutAsync(
                    context, store, rbac, audit, vault,
                    WebhookSecretReferences.SubscriptionsKind,
                    subscriptionId,
                    isEndpoint: false)));

        group.MapDelete("/subscriptions/{subscriptionId}/secret", (
            string subscriptionId, HttpContext context) =>
            WebhooksEndpointSupport.ExecuteAsync(context, () =>
                HandleSecretDeleteAsync(
                    context, store, rbac, audit, vault,
                    WebhookSecretReferences.SubscriptionsKind,
                    subscriptionId,
                    isEndpoint: false)));
    }

    private static IResult CreatedSubscription(
        HttpContext context,
        IWebhooksStore store,
        WebhooksScope scope,
        string key,
        byte[] bodyBytes,
        WebhookSubscriptionRecord created)
    {
        var dto = WebhooksDtoMapper.ToDto(created);
        context.Response.Headers.ETag =
            WebhooksEndpointSupport.Etag(created.SubscriptionId, created.Version);
        var location = $"{RoutePrefix}/subscriptions/{created.SubscriptionId}";
        WebhooksEndpointSupport.SaveIdempotency(
            store, scope, context, key, bodyBytes,
            StatusCodes.Status201Created, WebhooksEndpointSupport.Serialize(dto),
            location, created.SubscriptionId);
        return WebhooksEndpointSupport.Json(dto, StatusCodes.Status201Created);
    }

    private static IResult UpdatedSubscription(
        HttpContext context,
        IWebhooksStore store,
        WebhooksScope scope,
        string key,
        byte[] bodyBytes,
        WebhookSubscriptionRecord updated)
    {
        var dto = WebhooksDtoMapper.ToDto(updated);
        context.Response.Headers.ETag =
            WebhooksEndpointSupport.Etag(updated.SubscriptionId, updated.Version);
        WebhooksEndpointSupport.SaveIdempotency(
            store, scope, context, key, bodyBytes,
            StatusCodes.Status200OK, WebhooksEndpointSupport.Serialize(dto),
            null, updated.SubscriptionId);
        return WebhooksEndpointSupport.Json(dto);
    }

    private static string[] SubscriptionChanges(
        WebhookSubscriptionRecord before,
        WebhookSubscriptionRecord after)
    {
        var changes = new List<string>();
        if (!string.Equals(before.Name, after.Name, StringComparison.Ordinal))
        {
            changes.Add("name");
        }

        if (!string.Equals(before.TargetUrl, after.TargetUrl, StringComparison.Ordinal))
        {
            changes.Add("targetUrl");
        }

        if (!before.EventTypes.SequenceEqual(after.EventTypes, StringComparer.Ordinal))
        {
            changes.Add("eventTypes");
        }

        if (before.SchemaVersion != after.SchemaVersion)
        {
            changes.Add("schemaVersion");
        }

        if (!string.Equals(before.Status, after.Status, StringComparison.Ordinal))
        {
            changes.Add("status");
        }

        return changes.ToArray();
    }

    private static Dictionary<string, object?> SubscriptionAuditMetadata(
        WebhookSubscriptionRecord record,
        string changeType,
        IReadOnlyList<string> changedFields) =>
        new()
        {
            ["subscriptionId"] = record.SubscriptionId,
            ["changeType"] = changeType,
            ["projectId"] = record.ProjectId,
            ["eventTypes"] = record.EventTypes,
            ["eventCount"] = record.EventTypes.Count,
            ["status"] = record.Status,
            ["version"] = record.Version,
            ["changedFields"] = changedFields,
        };
}
