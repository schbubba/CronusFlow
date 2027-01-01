using System.Globalization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using CronusFlow.Webhooks;

namespace CronusFlow.App.Web.Webhooks;

internal static partial class WebhooksEndpoints
{
    private const string DeliveryResource = "webhook_delivery";
    private const string DeliveryExceptionResource = "webhook_delivery_exception";

    private static void MapDeliveries(
        RouteGroupBuilder group,
        IWebhooksStore store,
        Security.RbacService rbac,
        WebhooksAuditRecorder audit,
        int retentionDays)
    {
        group.MapGet("/deliveries", (HttpContext context) =>
            WebhooksEndpointSupport.Execute(context, () =>
            {
                if (!WebhooksEndpointSupport.TryResolveScope(
                        context, rbac, out var scope, out var error))
                {
                    return error!;
                }

                var query = context.Request.Query;
                var subscriptionId = OptionalQuery(query["subscriptionId"]);
                var status = OptionalQuery(query["status"]);
                var createdAfter = ParseTimestamp(query["createdAfter"], "createdAfter");
                var createdBefore = ParseTimestamp(query["createdBefore"], "createdBefore");
                var cursor = OptionalQuery(query["cursor"]);
                var limit = WebhookLimits.DefaultListLimit;
                var limitText = OptionalQuery(query["limit"]);
                if (limitText is not null
                    && (!int.TryParse(
                            limitText,
                            NumberStyles.None,
                            CultureInfo.InvariantCulture,
                            out limit)
                        || limit < 1
                        || limit > WebhookLimits.MaxListLimit))
                {
                    throw new WebhookValidationException(
                        $"limit must be 1-{WebhookLimits.MaxListLimit}.");
                }

                var page = store.ListDeliveries(
                    scope.OrganizationId,
                    new WebhookDeliveryFilter(
                        subscriptionId,
                        status,
                        createdAfter,
                        createdBefore,
                        cursor,
                        limit));
                return WebhooksEndpointSupport.Json(new WebhookDeliveryListDto(
                    page.Items.Select(WebhooksDtoMapper.ToDto).ToArray(),
                    page.NextCursor));
            }));

        group.MapGet("/deliveries/{deliveryId}", (
            string deliveryId, HttpContext context) =>
            WebhooksEndpointSupport.Execute(context, () =>
            {
                if (!WebhooksEndpointSupport.TryResolveScope(
                        context, rbac, out var scope, out var error))
                {
                    return error!;
                }

                var delivery = store.GetDelivery(scope.OrganizationId, deliveryId);
                if (delivery is null)
                {
                    return WebhooksProblems.NotFound(context, DeliveryResource, deliveryId);
                }

                var exception = store.GetDeliveryExceptionByDelivery(
                    scope.OrganizationId, deliveryId);
                return WebhooksEndpointSupport.Json(new WebhookDeliveryDetailDto(
                    WebhooksDtoMapper.ToDto(delivery),
                    exception is null ? null : WebhooksDtoMapper.ToDto(exception)));
            }));

        group.MapPost("/deliveries/{deliveryId}/retry", async (
            string deliveryId, HttpContext context) =>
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
                        context, bodyBytes, allowEmpty: true, out var body, out var parseError))
                {
                    return parseError!;
                }

                RejectUnknownProperties(body);
                var current = store.GetDelivery(scope.OrganizationId, deliveryId);
                if (current is null)
                {
                    return WebhooksProblems.NotFound(context, DeliveryResource, deliveryId);
                }

                if (audit.Preflight() is { } unavailable)
                {
                    return unavailable;
                }

                var now = DateTimeOffset.UtcNow;
                var retried = store.RetryFailedDelivery(
                    scope.OrganizationId, deliveryId, now, retentionDays);
                if (retried is null)
                {
                    return WebhooksProblems.NotFound(context, DeliveryResource, deliveryId);
                }

                audit.RecordMandatory(
                    context,
                    WebhooksAuditEvents.DeliveryRetried,
                    WebhooksAuditEvents.WebhooksCategory,
                    "retry",
                    DeliveryResource,
                    retried.DeliveryId,
                    new Dictionary<string, object?>
                    {
                        ["deliveryId"] = retried.DeliveryId,
                        ["subscriptionId"] = retried.SubscriptionId,
                        ["eventId"] = retried.EventId,
                        ["status"] = retried.Status,
                        ["attempts"] = retried.Attempts,
                        ["previousAttempts"] = current.Attempts,
                        ["previousErrorCode"] = current.LastErrorCode,
                        ["responseStatus"] = current.ResponseStatus,
                    },
                    rollback: () => store.RestoreDelivery(current));
                var exception = store.GetDeliveryExceptionByDelivery(
                    scope.OrganizationId, deliveryId);
                var dto = new WebhookDeliveryDetailDto(
                    WebhooksDtoMapper.ToDto(retried),
                    exception is null ? null : WebhooksDtoMapper.ToDto(exception));
                WebhooksEndpointSupport.SaveIdempotency(
                    store, scope, context, key, bodyBytes,
                    StatusCodes.Status200OK, WebhooksEndpointSupport.Serialize(dto),
                    null, retried.DeliveryId);
                return WebhooksEndpointSupport.Json(dto);
            });
        });

        group.MapPost("/delivery-exceptions/{exceptionId}/resolve", async (
            string exceptionId, HttpContext context) =>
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

                RejectUnknownProperties(body, "note");
                var note = RequireString(body, "note");
                if (note.Trim().Length > WebhookLimits.MaxExceptionNoteLength)
                {
                    throw new WebhookValidationException(
                        $"note must be 1-{WebhookLimits.MaxExceptionNoteLength} printable characters.");
                }

                var current = store.GetDeliveryException(scope.OrganizationId, exceptionId);
                if (current is null)
                {
                    return WebhooksProblems.NotFound(
                        context, DeliveryExceptionResource, exceptionId);
                }

                if (audit.Preflight() is { } unavailable)
                {
                    return unavailable;
                }

                var currentDelivery = store.GetDelivery(
                    scope.OrganizationId, current.DeliveryId);
                var now = DateTimeOffset.UtcNow;
                var resolved = store.ResolveDeliveryException(
                    scope.OrganizationId, exceptionId, note, now, retentionDays);
                if (resolved is null)
                {
                    return WebhooksProblems.NotFound(
                        context, DeliveryExceptionResource, exceptionId);
                }

                audit.RecordMandatory(
                    context,
                    WebhooksAuditEvents.DeliveryExceptionResolved,
                    WebhooksAuditEvents.WebhooksCategory,
                    "resolve",
                    DeliveryExceptionResource,
                    resolved.ExceptionId,
                    new Dictionary<string, object?>
                    {
                        ["exceptionId"] = resolved.ExceptionId,
                        ["deliveryId"] = resolved.DeliveryId,
                        ["subscriptionId"] = resolved.SubscriptionId,
                        ["status"] = resolved.Status,
                        ["reasonCode"] = resolved.ReasonCode,
                    },
                    rollback: () =>
                    {
                        store.RestoreDeliveryException(current);
                        if (currentDelivery is not null)
                        {
                            store.RestoreDelivery(currentDelivery);
                        }
                    });
                var dto = WebhooksDtoMapper.ToDto(resolved);
                WebhooksEndpointSupport.SaveIdempotency(
                    store, scope, context, key, bodyBytes,
                    StatusCodes.Status200OK, WebhooksEndpointSupport.Serialize(dto),
                    null, resolved.ExceptionId);
                return WebhooksEndpointSupport.Json(dto);
            });
        });
    }

    private static string? OptionalQuery(string? value)
    {
        var text = value?.Trim();
        return string.IsNullOrEmpty(text) ? null : text;
    }

    private static DateTimeOffset? ParseTimestamp(string? value, string name)
    {
        var text = OptionalQuery(value);
        if (text is null)
        {
            return null;
        }

        if (!DateTimeOffset.TryParse(
                text,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out var parsed))
        {
            throw new WebhookValidationException(
                $"{name} must be an ISO 8601 timestamp.");
        }

        return parsed;
    }
}
