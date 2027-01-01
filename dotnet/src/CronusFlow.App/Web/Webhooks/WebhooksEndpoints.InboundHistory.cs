using System.Globalization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using CronusFlow.App.Audit;
using CronusFlow.App.Security;
using CronusFlow.App.Web.Workflows;
using CronusFlow.Webhooks;

namespace CronusFlow.App.Web.Webhooks;

internal static partial class WebhooksEndpoints
{
    private const string InboundReceiptResource = "webhook_inbound_receipt";
    private const string InboundTriggerResource = "webhook_inbound_trigger";

    private static void MapInboundHistoryAndReceiver(
        RouteGroupBuilder group,
        IWebhooksStore store,
        RbacService rbac,
        WebhooksAuditRecorder audit,
        IWebhookSecretVault vault,
        WorkflowCatalog? workflowCatalog,
        int retentionDays)
    {
        var receiver = new WebhooksInboundReceiver(
            store,
            vault,
            workflowCatalog,
            audit,
            retentionDays: retentionDays);
        group.MapPost("/inbound/{endpointId}", (string endpointId, HttpContext context) =>
            WebhooksEndpointSupport.ExecuteAsync(
                context,
                () => receiver.HandleAsync(
                    context, endpointId, context.RequestAborted)));

        group.MapGet("/inbound-receipts", (HttpContext context) =>
            WebhooksEndpointSupport.Execute(context, () =>
            {
                if (!WebhooksEndpointSupport.TryResolveScope(
                        context, rbac, out var scope, out var error))
                {
                    return error!;
                }

                var query = context.Request.Query;
                var endpointId = OptionalQuery(query["endpointId"]);
                var status = OptionalQuery(query["status"]);
                var receivedAfter = ParseTimestamp(query["receivedAfter"], "receivedAfter");
                var receivedBefore = ParseTimestamp(query["receivedBefore"], "receivedBefore");
                var cursor = OptionalQuery(query["cursor"]);
                var limit = ParseListLimit(query["limit"]);
                var page = store.ListInboundReceipts(
                    scope.OrganizationId,
                    new WebhookInboundReceiptFilter(
                        endpointId,
                        status,
                        receivedAfter,
                        receivedBefore,
                        cursor,
                        limit));
                return WebhooksEndpointSupport.Json(new WebhookInboundReceiptListDto(
                    page.Items.Select(WebhooksDtoMapper.ToDto).ToArray(),
                    page.NextCursor));
            }));

        group.MapGet("/inbound-triggers", (HttpContext context) =>
            WebhooksEndpointSupport.Execute(context, () =>
            {
                if (!WebhooksEndpointSupport.TryResolveScope(
                        context, rbac, out var scope, out var error))
                {
                    return error!;
                }

                var query = context.Request.Query;
                var endpointId = OptionalQuery(query["endpointId"]);
                var status = OptionalQuery(query["status"]);
                var createdAfter = ParseTimestamp(query["createdAfter"], "createdAfter");
                var createdBefore = ParseTimestamp(query["createdBefore"], "createdBefore");
                var cursor = OptionalQuery(query["cursor"]);
                var limit = ParseListLimit(query["limit"]);
                var page = store.ListInboundTriggers(
                    scope.OrganizationId,
                    new WebhookInboundTriggerFilter(
                        endpointId,
                        status,
                        createdAfter,
                        createdBefore,
                        cursor,
                        limit));
                return WebhooksEndpointSupport.Json(new WebhookInboundTriggerListDto(
                    page.Items.Select(WebhooksDtoMapper.ToDto).ToArray(),
                    page.NextCursor));
            }));

        group.MapPost("/inbound-triggers/{triggerId}/retry", async (
            string triggerId, HttpContext context) =>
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
                var current = store.GetInboundTrigger(scope.OrganizationId, triggerId);
                if (current is null)
                {
                    return WebhooksProblems.NotFound(
                        context, InboundTriggerResource, triggerId);
                }

                if (audit.Preflight() is { } unavailable)
                {
                    return unavailable;
                }

                var now = DateTimeOffset.UtcNow;
                WebhookInboundTriggerRecord? retried;
                try
                {
                    retried = store.RetryFailedInboundTrigger(
                        scope.OrganizationId,
                        triggerId,
                        now,
                        retentionDays,
                        updated =>
                        {
                            try
                            {
                                audit.RecordMandatory(
                                    context,
                                    WebhooksAuditEvents.TriggerRetried,
                                    WebhooksAuditEvents.WebhooksCategory,
                                    "retry",
                                    InboundTriggerResource,
                                    updated.TriggerId,
                                    new Dictionary<string, object?>
                                    {
                                        ["triggerId"] = updated.TriggerId,
                                        ["endpointId"] = updated.EndpointId,
                                        ["receiptId"] = updated.ReceiptId,
                                        ["eventId"] = updated.EventId,
                                        ["projectId"] = updated.ProjectId,
                                        ["workflowId"] = updated.WorkflowId,
                                        ["workflowVersion"] = updated.WorkflowVersion,
                                        ["serviceIdentityId"] = updated.ServiceIdentityId,
                                        ["status"] = updated.Status,
                                        ["attempts"] = updated.Attempts,
                                        ["previousAttempts"] = current.Attempts,
                                        ["previousErrorCode"] = current.LastErrorCode,
                                    });
                            }
                            catch (Exception exception)
                            {
                                throw new AuditUnavailableException(
                                    "The audit store is not available; the inbound trigger was not retried.",
                                    exception);
                            }
                        });
                }
                catch (AuditUnavailableException)
                {
                    return WebhooksProblems.AuditUnavailable(context);
                }

                if (retried is null)
                {
                    return WebhooksProblems.NotFound(
                        context, InboundTriggerResource, triggerId);
                }

                var dto = WebhooksDtoMapper.ToDto(retried);
                WebhooksEndpointSupport.SaveIdempotency(
                    store, scope, context, key, bodyBytes,
                    StatusCodes.Status200OK, WebhooksEndpointSupport.Serialize(dto),
                    null, retried.TriggerId);
                return WebhooksEndpointSupport.Json(dto);
            });
        });
    }

    private static int ParseListLimit(string? value)
    {
        var text = OptionalQuery(value);
        if (text is null)
        {
            return WebhookLimits.DefaultListLimit;
        }

        if (!int.TryParse(
                text,
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var limit)
            || limit < 1
            || limit > WebhookLimits.MaxListLimit)
        {
            throw new WebhookValidationException(
                $"limit must be 1-{WebhookLimits.MaxListLimit}.");
        }

        return limit;
    }
}
