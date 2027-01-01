using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using CronusFlow.App.Web.Workflows;
using CronusFlow.Webhooks;

namespace CronusFlow.App.Web.Webhooks;

internal static partial class WebhooksEndpoints
{
    private static void MapInboundEndpoints(
        RouteGroupBuilder group,
        IWebhooksStore store,
        Security.RbacService rbac,
        WebhooksAuditRecorder audit,
        IWebhookSecretVault vault,
        WebhooksManagementService management)
    {
        group.MapGet("/inbound-endpoints", (HttpContext context) =>
            WebhooksEndpointSupport.Execute(context, () =>
            {
                if (!WebhooksEndpointSupport.TryResolveScope(
                        context, rbac, out var scope, out var error))
                {
                    return error!;
                }

                var items = store.ListInboundEndpoints(scope.OrganizationId)
                    .Select(WebhooksDtoMapper.ToDto)
                    .ToArray();
                return WebhooksEndpointSupport.Json(new { items, count = items.Length });
            }));

        group.MapGet("/inbound-endpoints/{endpointId}", (
            string endpointId, HttpContext context) =>
            WebhooksEndpointSupport.Execute(context, () =>
            {
                if (!WebhooksEndpointSupport.TryResolveScope(
                        context, rbac, out var scope, out var error))
                {
                    return error!;
                }

                var record = store.GetInboundEndpoint(scope.OrganizationId, endpointId);
                if (record is null)
                {
                    return WebhooksProblems.NotFound(context, EndpointResource, endpointId);
                }

                context.Response.Headers.ETag =
                    WebhooksEndpointSupport.Etag(record.EndpointId, record.Version);
                return WebhooksEndpointSupport.Json(WebhooksDtoMapper.ToDto(record));
            }));

        group.MapPost("/inbound-endpoints", async (HttpContext context) =>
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
                    body,
                    "name",
                    "projectId",
                    "workflowId",
                    "workflowVersion",
                    "serviceIdentityId",
                    "inputMapping",
                    "status",
                    "maxBodyBytes",
                    "rateLimitPerMinute",
                    "replayWindowSeconds");
                var name = WebhookValidation.NormalizeName(RequireString(body, "name"));
                var projectId = RequireString(body, "projectId");
                var workflowId = RequireString(body, "workflowId");
                var workflowVersion = WebhookValidation.ValidateWorkflowVersion(
                    RequireString(body, "workflowVersion"));
                var serviceIdentityId = RequireString(body, "serviceIdentityId");
                var mappingRaw = RequireMappingJson(body, "inputMapping");
                var mappingJson = management.ValidateInboundEndpoint(
                    scope.OrganizationId,
                    projectId,
                    workflowId,
                    workflowVersion,
                    serviceIdentityId,
                    mappingRaw);
                var status = NormalizeEndpointStatus(OptionalString(body, "status"))
                    ?? WebhookInboundEndpointStatuses.Active;
                var maxBodyBytes = WebhookValidation.ValidateBodyBytes(
                    OptionalInt(body, "maxBodyBytes"));
                var rateLimit = WebhookValidation.ValidateRateLimit(
                    OptionalInt(body, "rateLimitPerMinute"));
                var replayWindow = WebhookValidation.ValidateReplayWindow(
                    OptionalInt(body, "replayWindowSeconds"));
                if (audit.Preflight() is { } unavailable)
                {
                    return unavailable;
                }

                var now = DateTimeOffset.UtcNow;
                var id = WebhookIds.NewEndpointId();
                var record = new WebhookInboundEndpointRecord(
                    scope.OrganizationId,
                    id,
                    name,
                    projectId,
                    workflowId,
                    workflowVersion,
                    serviceIdentityId,
                    mappingJson,
                    WebhookSecretReferences.ForInboundEndpoint(scope.OrganizationId, id),
                    status,
                    maxBodyBytes,
                    rateLimit,
                    replayWindow,
                    1,
                    null,
                    now,
                    now,
                    null);
                var created = store.CreateInboundEndpoint(record);
                audit.RecordMandatory(
                    context,
                    WebhooksAuditEvents.EndpointCreated,
                    WebhooksAuditEvents.WebhooksCategory,
                    "create",
                    EndpointResource,
                    created.EndpointId,
                    EndpointAuditMetadata(
                        created,
                        "created",
                        ["name", "projectId", "workflowId", "workflowVersion", "serviceIdentityId", "inputMapping", "maxBodyBytes", "rateLimitPerMinute", "replayWindowSeconds"]),
                    rollback: () => store.DeleteInboundEndpointForRollback(
                        scope.OrganizationId, created.EndpointId));
                var dto = WebhooksDtoMapper.ToDto(created);
                context.Response.Headers.ETag =
                    WebhooksEndpointSupport.Etag(created.EndpointId, created.Version);
                var location = $"{RoutePrefix}/inbound-endpoints/{created.EndpointId}";
                WebhooksEndpointSupport.SaveIdempotency(
                    store, scope, context, key, bodyBytes,
                    StatusCodes.Status201Created, WebhooksEndpointSupport.Serialize(dto),
                    location, created.EndpointId);
                return WebhooksEndpointSupport.Json(dto, StatusCodes.Status201Created);
            });
        });

        group.MapPatch("/inbound-endpoints/{endpointId}", (
            string endpointId, HttpContext context) =>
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
                    body,
                    "name",
                    "projectId",
                    "workflowId",
                    "workflowVersion",
                    "serviceIdentityId",
                    "inputMapping",
                    "status",
                    "maxBodyBytes",
                    "rateLimitPerMinute",
                    "replayWindowSeconds");
                var current = store.GetInboundEndpoint(scope.OrganizationId, endpointId);
                if (current is null)
                {
                    return WebhooksProblems.NotFound(context, EndpointResource, endpointId);
                }

                if (WebhooksEndpointSupport.CheckIfMatch(
                        context,
                        WebhooksEndpointSupport.Etag(current.EndpointId, current.Version))
                    is { } precondition)
                {
                    return precondition;
                }

                var name = OptionalString(body, "name");
                if (name is not null)
                {
                    name = WebhookValidation.NormalizeName(name);
                }

                var projectId = OptionalString(body, "projectId") ?? current.ProjectId;
                var workflowId = OptionalString(body, "workflowId") ?? current.WorkflowId;
                var workflowVersion = OptionalString(body, "workflowVersion") is { } providedVersion
                    ? WebhookValidation.ValidateWorkflowVersion(providedVersion)
                    : current.WorkflowVersion;
                var serviceIdentityId = OptionalString(body, "serviceIdentityId")
                    ?? current.ServiceIdentityId;
                var mappingRaw = body.TryGetProperty("inputMapping", out var mappingElement)
                    && mappingElement.ValueKind != JsonValueKind.Null
                    ? RequireMappingJson(body, "inputMapping")
                    : current.InputMappingJson;
                var mappingJson = management.ValidateInboundEndpoint(
                    scope.OrganizationId,
                    projectId,
                    workflowId,
                    workflowVersion,
                    serviceIdentityId,
                    mappingRaw);
                var status = NormalizeEndpointStatus(OptionalString(body, "status"));
                if (status is not null && !WebhookInboundEndpointStatuses.IsManageable(status))
                {
                    throw new WebhookValidationException(
                        "status must be active or disabled.");
                }

                var maxBodyBytes = OptionalInt(body, "maxBodyBytes");
                if (maxBodyBytes is not null)
                {
                    WebhookValidation.ValidateBodyBytes(maxBodyBytes);
                }

                var rateLimit = OptionalInt(body, "rateLimitPerMinute");
                if (rateLimit is not null)
                {
                    WebhookValidation.ValidateRateLimit(rateLimit);
                }

                var replayWindow = OptionalInt(body, "replayWindowSeconds");
                if (replayWindow is not null)
                {
                    WebhookValidation.ValidateReplayWindow(replayWindow);
                }

                if (audit.Preflight() is { } unavailable)
                {
                    return unavailable;
                }

                var updated = store.UpdateInboundEndpoint(
                    scope.OrganizationId,
                    endpointId,
                    new WebhookInboundEndpointUpdate(
                        name,
                        projectId,
                        workflowId,
                        workflowVersion,
                        serviceIdentityId,
                        mappingJson,
                        status,
                        maxBodyBytes,
                        rateLimit,
                        replayWindow),
                    current.Version,
                    DateTimeOffset.UtcNow);
                if (updated is null)
                {
                    return WebhooksProblems.NotFound(context, EndpointResource, endpointId);
                }

                var changes = EndpointChanges(current, updated);
                var statusChanged = !string.Equals(
                    current.Status, updated.Status, StringComparison.Ordinal);
                var (eventType, action, changeType) = statusChanged
                    ? updated.Status == WebhookInboundEndpointStatuses.Disabled
                        ? (WebhooksAuditEvents.EndpointDisabled, "disable", "disabled")
                        : (WebhooksAuditEvents.EndpointEnabled, "enable", "enabled")
                    : (WebhooksAuditEvents.EndpointUpdated, "update", "updated");
                audit.RecordMandatory(
                    context,
                    eventType,
                    WebhooksAuditEvents.WebhooksCategory,
                    action,
                    EndpointResource,
                    updated.EndpointId,
                    EndpointAuditMetadata(updated, changeType, changes),
                    rollback: () => store.RestoreInboundEndpoint(current));
                var dto = WebhooksDtoMapper.ToDto(updated);
                context.Response.Headers.ETag =
                    WebhooksEndpointSupport.Etag(updated.EndpointId, updated.Version);
                WebhooksEndpointSupport.SaveIdempotency(
                    store, scope, context, key, bodyBytes,
                    StatusCodes.Status200OK, WebhooksEndpointSupport.Serialize(dto),
                    null, updated.EndpointId);
                return WebhooksEndpointSupport.Json(dto);
            }));

        group.MapDelete("/inbound-endpoints/{endpointId}", (
            string endpointId, HttpContext context) =>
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

                var current = store.GetInboundEndpoint(scope.OrganizationId, endpointId);
                if (current is null)
                {
                    return WebhooksProblems.NotFound(context, EndpointResource, endpointId);
                }

                if (WebhooksEndpointSupport.CheckIfMatch(
                        context,
                        WebhooksEndpointSupport.Etag(current.EndpointId, current.Version))
                    is { } precondition)
                {
                    return precondition;
                }

                if (audit.Preflight() is { } unavailable)
                {
                    return unavailable;
                }

                var previousSecret = await vault.ResolveAsync(
                        WebhookSecretReferences.InboundKind,
                        scope.OrganizationId,
                        endpointId,
                        context.RequestAborted)
                    .ConfigureAwait(false);
                await vault.RemoveAsync(
                        WebhookSecretReferences.InboundKind,
                        scope.OrganizationId,
                        endpointId,
                        context.RequestAborted)
                    .ConfigureAwait(false);
                WebhookInboundEndpointRecord? deleted;
                try
                {
                    deleted = store.DeleteInboundEndpoint(
                        scope.OrganizationId, endpointId, current.Version, DateTimeOffset.UtcNow);
                }
                catch
                {
                    await TryRestoreSecretAsync(
                        vault,
                        WebhookSecretReferences.InboundKind,
                        scope.OrganizationId,
                        endpointId,
                        previousSecret,
                        context.RequestAborted).ConfigureAwait(false);
                    throw;
                }

                if (deleted is null)
                {
                    await TryRestoreSecretAsync(
                        vault,
                        WebhookSecretReferences.InboundKind,
                        scope.OrganizationId,
                        endpointId,
                        previousSecret,
                        context.RequestAborted).ConfigureAwait(false);
                    return WebhooksProblems.NotFound(context, EndpointResource, endpointId);
                }

                try
                {
                    audit.RecordMandatory(
                        context,
                        WebhooksAuditEvents.EndpointDeleted,
                        WebhooksAuditEvents.WebhooksCategory,
                        "delete",
                        EndpointResource,
                        deleted.EndpointId,
                        EndpointAuditMetadata(deleted, "deleted", ["status", "deletedAt"]),
                        rollback: () => store.RestoreInboundEndpoint(current));
                }
                catch
                {
                    await TryRestoreSecretAsync(
                        vault,
                        WebhookSecretReferences.InboundKind,
                        scope.OrganizationId,
                        endpointId,
                        previousSecret,
                        context.RequestAborted).ConfigureAwait(false);
                    throw;
                }

                WebhooksEndpointSupport.SaveIdempotency(
                    store, scope, context, key, bodyBytes,
                    StatusCodes.Status204NoContent, string.Empty, null, deleted.EndpointId);
                return Results.NoContent();
            }));

        group.MapGet("/inbound-endpoints/{endpointId}/secret", (
            string endpointId, HttpContext context) =>
            WebhooksEndpointSupport.ExecuteAsync(context, async () =>
            {
                if (!WebhooksEndpointSupport.TryResolveScope(
                        context, rbac, out var scope, out var error))
                {
                    return error!;
                }

                var record = store.GetInboundEndpoint(scope.OrganizationId, endpointId);
                if (record is null)
                {
                    return WebhooksProblems.NotFound(context, EndpointResource, endpointId);
                }

                var status = await vault.GetStatusAsync(
                        WebhookSecretReferences.InboundKind,
                        scope.OrganizationId,
                        endpointId,
                        context.RequestAborted)
                    .ConfigureAwait(false);
                return WebhooksEndpointSupport.Json(WebhooksDtoMapper.ToStatusDto(
                    WebhookSecretReferences.InboundKind,
                    endpointId,
                    status,
                    record.SecretUpdatedAt));
            }));

        group.MapPut("/inbound-endpoints/{endpointId}/secret", (
            string endpointId, HttpContext context) =>
            WebhooksEndpointSupport.ExecuteAsync(context, () =>
                HandleSecretPutAsync(
                    context, store, rbac, audit, vault,
                    WebhookSecretReferences.InboundKind,
                    endpointId,
                    isEndpoint: true)));

        group.MapDelete("/inbound-endpoints/{endpointId}/secret", (
            string endpointId, HttpContext context) =>
            WebhooksEndpointSupport.ExecuteAsync(context, () =>
                HandleSecretDeleteAsync(
                    context, store, rbac, audit, vault,
                    WebhookSecretReferences.InboundKind,
                    endpointId,
                    isEndpoint: true)));
    }

    private static string? NormalizeEndpointStatus(string? value) =>
        value?.Trim().ToLowerInvariant();

    private static string[] EndpointChanges(
        WebhookInboundEndpointRecord before,
        WebhookInboundEndpointRecord after)
    {
        var changes = new List<string>();
        if (!string.Equals(before.Name, after.Name, StringComparison.Ordinal))
        {
            changes.Add("name");
        }

        if (!string.Equals(before.ProjectId, after.ProjectId, StringComparison.Ordinal))
        {
            changes.Add("projectId");
        }

        if (!string.Equals(before.WorkflowId, after.WorkflowId, StringComparison.Ordinal))
        {
            changes.Add("workflowId");
        }

        if (before.WorkflowVersion != after.WorkflowVersion)
        {
            changes.Add("workflowVersion");
        }

        if (!string.Equals(
                before.ServiceIdentityId, after.ServiceIdentityId, StringComparison.Ordinal))
        {
            changes.Add("serviceIdentityId");
        }

        if (!string.Equals(
                before.InputMappingJson, after.InputMappingJson, StringComparison.Ordinal))
        {
            changes.Add("inputMapping");
        }

        if (!string.Equals(before.Status, after.Status, StringComparison.Ordinal))
        {
            changes.Add("status");
        }

        if (before.MaxBodyBytes != after.MaxBodyBytes)
        {
            changes.Add("maxBodyBytes");
        }

        if (before.RateLimitPerMinute != after.RateLimitPerMinute)
        {
            changes.Add("rateLimitPerMinute");
        }

        if (before.ReplayWindowSeconds != after.ReplayWindowSeconds)
        {
            changes.Add("replayWindowSeconds");
        }

        return changes.ToArray();
    }

    private static Dictionary<string, object?> EndpointAuditMetadata(
        WebhookInboundEndpointRecord record,
        string changeType,
        IReadOnlyList<string> changedFields) =>
        new()
        {
            ["endpointId"] = record.EndpointId,
            ["changeType"] = changeType,
            ["projectId"] = record.ProjectId,
            ["workflowId"] = record.WorkflowId,
            ["workflowVersion"] = record.WorkflowVersion,
            ["serviceIdentityId"] = record.ServiceIdentityId,
            ["maxBodyBytes"] = record.MaxBodyBytes,
            ["rateLimitPerMinute"] = record.RateLimitPerMinute,
            ["replayWindowSeconds"] = record.ReplayWindowSeconds,
            ["status"] = record.Status,
            ["version"] = record.Version,
            ["changedFields"] = changedFields,
        };
}
