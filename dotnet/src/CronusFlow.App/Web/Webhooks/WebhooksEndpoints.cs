using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using CronusFlow.App.Audit;
using CronusFlow.App.Security;
using CronusFlow.App.Web.Workflows;
using CronusFlow.Conductor.Projects;
using CronusFlow.Webhooks;

namespace CronusFlow.App.Web.Webhooks;

/// <summary>
/// Platform webhook management API. Every route requires the human-only
/// webhooks.manage permission, resolves the active organization from the
/// caller, and writes safe mandatory audit with rollback on failure.
/// </summary>
internal static partial class WebhooksEndpoints
{
    public const string RoutePrefix = "/api/webhooks";
    public const string SubscriptionResource = "webhook_subscription";
    public const string EndpointResource = "webhook_inbound_endpoint";

    public static RouteGroupBuilder Map(
        WebApplication app,
        IWebhooksStore store,
        RbacService rbac,
        ProjectStore projects,
        WorkflowCatalog? workflowCatalog,
        AuditTrail? audit,
        IWebhookSecretVault? secretVault = null,
        WebhooksManagementService? management = null,
        int retentionDays = WebhookRetention.DefaultDays)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(rbac);
        ArgumentNullException.ThrowIfNull(projects);
        var group = app.MapGroup(RoutePrefix);
        var auditRecorder = new WebhooksAuditRecorder(audit);
        var vault = secretVault ?? new UnavailableWebhookSecretVault();
        var validation = management
            ?? new WebhooksManagementService(projects, rbac, workflowCatalog);
        var validatedRetentionDays = WebhookRetention.ValidateDays(retentionDays);
        MapOverview(group, store, rbac);
        MapCatalogue(group, rbac);
        MapSubscriptions(group, store, rbac, auditRecorder, vault, validation);
        MapDeliveries(group, store, rbac, auditRecorder, validatedRetentionDays);
        MapInboundEndpoints(group, store, rbac, auditRecorder, vault, validation);
        MapInboundHistoryAndReceiver(
            group, store, rbac, auditRecorder, vault,
            workflowCatalog, validatedRetentionDays);
        return group;
    }

    private static void MapOverview(
        RouteGroupBuilder group,
        IWebhooksStore store,
        RbacService rbac)
    {
        group.MapGet(string.Empty, (HttpContext context) =>
            WebhooksEndpointSupport.Execute(context, () =>
            {
                if (!WebhooksEndpointSupport.TryResolveScope(
                        context, rbac, out var scope, out var error))
                {
                    return error!;
                }

                var subscriptions = store.ListSubscriptions(scope.OrganizationId);
                var endpoints = store.ListInboundEndpoints(scope.OrganizationId);
                return WebhooksEndpointSupport.Json(new WebhookOverviewDto(
                    DateTimeOffset.UtcNow,
                    WebhookEventCatalogue.SchemaVersion,
                    Counts(subscriptions.Select(item => item.Status)),
                    Counts(endpoints.Select(item => item.Status)),
                    subscriptions
                        .OrderByDescending(item => item.UpdatedAt)
                        .ThenBy(item => item.SubscriptionId, StringComparer.Ordinal)
                        .Take(5)
                        .Select(WebhooksDtoMapper.ToDto)
                        .ToArray(),
                    endpoints
                        .OrderByDescending(item => item.UpdatedAt)
                        .ThenBy(item => item.EndpointId, StringComparer.Ordinal)
                        .Take(5)
                        .Select(WebhooksDtoMapper.ToDto)
                        .ToArray()));
            }));
    }

    private static void MapCatalogue(RouteGroupBuilder group, RbacService rbac)
    {
        group.MapGet("/event-catalogue", (HttpContext context) =>
            WebhooksEndpointSupport.Execute(context, () =>
            {
                if (!WebhooksEndpointSupport.TryResolveScope(
                        context, rbac, out _, out var error))
                {
                    return error!;
                }

                return WebhooksEndpointSupport.Json(WebhooksDtoMapper.ToDto());
            }));
    }

    private static WebhookOverviewCountsDto Counts(IEnumerable<string> statuses)
    {
        var active = 0;
        var disabled = 0;
        foreach (var status in statuses)
        {
            if (status == WebhookSubscriptionStatuses.Active)
            {
                active++;
            }
            else if (status == WebhookSubscriptionStatuses.Disabled)
            {
                disabled++;
            }
        }

        return new WebhookOverviewCountsDto(active, disabled, active + disabled);
    }

    private static void RejectUnknownProperties(JsonElement body, params string[] allowed)
    {
        foreach (var property in body.EnumerateObject())
        {
            if (!allowed.Contains(property.Name, StringComparer.Ordinal))
            {
                throw new WebhookValidationException(
                    $"Request field '{property.Name}' is not allowed.");
            }
        }
    }

    private static string RequireString(JsonElement body, string name)
    {
        var value = OptionalString(body, name);
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new WebhookValidationException($"{name} is required.");
        }

        return value;
    }

    private static string? OptionalString(JsonElement body, string name)
    {
        if (!body.TryGetProperty(name, out var element)
            || element.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (element.ValueKind != JsonValueKind.String)
        {
            throw new WebhookValidationException($"{name} must be a string.");
        }

        return element.GetString();
    }

    private static int? OptionalInt(JsonElement body, string name)
    {
        if (!body.TryGetProperty(name, out var element)
            || element.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (element.ValueKind != JsonValueKind.Number || !element.TryGetInt32(out var value))
        {
            throw new WebhookValidationException($"{name} must be an integer.");
        }

        return value;
    }

    private static List<string> RequireStringArray(JsonElement body, string name)
    {
        if (!body.TryGetProperty(name, out var element)
            || element.ValueKind != JsonValueKind.Array)
        {
            throw new WebhookValidationException($"{name} must be an array of strings.");
        }

        var result = new List<string>();
        foreach (var item in element.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String)
            {
                throw new WebhookValidationException($"{name} must contain only strings.");
            }

            result.Add(item.GetString() ?? string.Empty);
        }

        return result;
    }

    private static string RequireMappingJson(JsonElement body, string name)
    {
        if (!body.TryGetProperty(name, out var element))
        {
            throw new WebhookValidationException($"{name} is required.");
        }

        if (element.ValueKind == JsonValueKind.Object)
        {
            return element.GetRawText();
        }

        if (element.ValueKind == JsonValueKind.String)
        {
            var text = element.GetString();
            if (!string.IsNullOrWhiteSpace(text))
            {
                return text;
            }
        }

        throw new WebhookValidationException($"{name} must be a JSON object.");
    }

    private static string ValidateSecretValue(string secret)
    {
        if (string.IsNullOrWhiteSpace(secret)
            || secret.Length > 4096
            || secret.Any(char.IsControl))
        {
            throw new WebhookValidationException(
                "secret must be a non-empty printable value of at most 4096 characters.");
        }

        return secret;
    }

    private static async Task TryRestoreSecretAsync(
        IWebhookSecretVault vault,
        string kind,
        string organizationId,
        string webhookId,
        string? previousSecret,
        CancellationToken cancellationToken)
    {
        try
        {
            if (previousSecret is null)
            {
                await vault.RemoveAsync(kind, organizationId, webhookId, cancellationToken)
                    .ConfigureAwait(false);
            }
            else
            {
                await vault.SetAsync(
                        kind, organizationId, webhookId, previousSecret, cancellationToken)
                    .ConfigureAwait(false);
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // Rollback is best effort; the original failure is returned.
        }
    }
}
