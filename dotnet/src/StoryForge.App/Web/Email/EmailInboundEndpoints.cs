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
    private static readonly string[] BindingFields =
    [
        "connectionId", "name", "projectId", "workflowId", "workflowVersion",
        "serviceIdentityId", "inputMapping", "mapping", "senderAllowlist",
        "senderAuthPolicy", "maxMessageBytes", "maxMessagesPerPoll",
        "processingIntervalSeconds", "status",
    ];

    public static void Map(
        RouteGroupBuilder group,
        IEmailStore store,
        RbacService rbac,
        EmailInboundService? inbound,
        AuditTrail? audit = null)
    {
        MapBindingRoutes(group, store, rbac, inbound);
        MapReadRoutes(group, store, rbac);
        MapActionRoutes(group, store, rbac, inbound, audit);
    }

    private static void MapReadRoutes(
        RouteGroupBuilder group,
        IEmailStore store,
        RbacService rbac)
    {
        group.MapGet("/inbound-receipts", (HttpContext context) =>
            EmailEndpointSupport.Execute(context, () =>
            {
                if (!EmailEndpointSupport.TryResolveScope(
                        context, rbac, RbacPermissions.EmailRead, out var scope, out var error))
                {
                    return error!;
                }

                var bindingId = context.Request.Query["bindingId"].ToString();
                var status = context.Request.Query["status"].ToString();
                var limit = ParseLimit(context.Request.Query["limit"].ToString(), 50);
                var receipts = store.ListInboundReceipts(
                        scope.OrganizationId,
                        string.IsNullOrWhiteSpace(bindingId) ? null : bindingId,
                        string.IsNullOrWhiteSpace(status) ? null : status,
                        100)
                    .Where(receipt => CanReadReceipt(store, rbac, scope, receipt))
                    .Take(limit)
                    .Select(ToDto)
                    .ToArray();
                return EmailEndpointSupport.JsonWithEtag(
                    new EmailInboundReceiptListDto(receipts), "\"email-inbound-receipts\"");
            }));

        group.MapGet("/inbound-quarantine", (HttpContext context) =>
            EmailEndpointSupport.Execute(context, () =>
            {
                if (!EmailEndpointSupport.TryResolveScope(
                        context, rbac, RbacPermissions.EmailRead, out var scope, out var error))
                {
                    return error!;
                }

                var limit = ParseLimit(context.Request.Query["limit"].ToString(), 50);
                var receipts = store.ListInboundQuarantine(scope.OrganizationId, 100)
                    .Where(receipt => CanReadReceipt(store, rbac, scope, receipt))
                    .Take(limit)
                    .Select(ToDto)
                    .ToArray();
                return EmailEndpointSupport.JsonWithEtag(
                    new EmailInboundReceiptListDto(receipts), "\"email-inbound-quarantine\"");
            }));

        group.MapGet("/inbound-triggers", (HttpContext context) =>
            EmailEndpointSupport.Execute(context, () =>
            {
                if (!EmailEndpointSupport.TryResolveScope(
                        context, rbac, RbacPermissions.EmailRead, out var scope, out var error))
                {
                    return error!;
                }

                var bindingId = context.Request.Query["bindingId"].ToString();
                var status = context.Request.Query["status"].ToString();
                var limit = ParseLimit(context.Request.Query["limit"].ToString(), 50);
                var triggers = store.ListInboundTriggers(
                        scope.OrganizationId,
                        string.IsNullOrWhiteSpace(bindingId) ? null : bindingId,
                        string.IsNullOrWhiteSpace(status) ? null : status,
                        100)
                    .Where(trigger => rbac.HasProjectPermission(
                        scope.Principal, trigger.ProjectId, RbacPermissions.EmailRead))
                    .Take(limit)
                    .Select(ToDto)
                    .ToArray();
                return EmailEndpointSupport.JsonWithEtag(
                    new EmailInboundTriggerListDto(triggers), "\"email-inbound-triggers\"");
            }));
    }

    private static EmailInboundBindingInput ParseBindingInput(
        JsonElement json,
        EmailInboundBindingRecord? existing)
    {
        var connectionId = OptionalString(json, "connectionId")
            ?? existing?.ConnectionId
            ?? throw new EmailValidationException("connectionId is required.");
        var name = OptionalString(json, "name") ?? existing?.Name
            ?? throw new EmailValidationException("name is required.");
        var projectId = OptionalString(json, "projectId") ?? existing?.ProjectId
            ?? throw new EmailValidationException("projectId is required.");
        var workflowId = OptionalString(json, "workflowId") ?? existing?.WorkflowId
            ?? throw new EmailValidationException("workflowId is required.");
        var workflowVersion = OptionalString(json, "workflowVersion") ?? existing?.WorkflowVersion
            ?? throw new EmailValidationException("workflowVersion is required.");
        var serviceIdentityId = OptionalString(json, "serviceIdentityId")
            ?? existing?.ServiceIdentityId
            ?? throw new EmailValidationException("serviceIdentityId is required.");
        string mappingJson;
        var mappingProperty = json.TryGetProperty("inputMapping", out var inputMapping)
            ? inputMapping
            : json.TryGetProperty("mapping", out var mapping) ? mapping : (JsonElement?)null;
        if (mappingProperty is { } mappingElement && mappingElement.ValueKind != JsonValueKind.Null)
        {
            mappingJson = mappingElement.ValueKind == JsonValueKind.Object
                ? mappingElement.GetRawText()
                : mappingElement.ValueKind == JsonValueKind.String
                    ? mappingElement.GetString() ?? string.Empty
                    : throw new EmailValidationException("inputMapping must be a JSON object.");
        }
        else
        {
            mappingJson = existing?.MappingJson
                ?? throw new EmailValidationException("inputMapping is required.");
        }

        IReadOnlyList<string> allowlist;
        if (json.TryGetProperty("senderAllowlist", out var allowlistElement)
            && allowlistElement.ValueKind != JsonValueKind.Null)
        {
            if (allowlistElement.ValueKind != JsonValueKind.Array
                || allowlistElement.EnumerateArray().Any(item => item.ValueKind != JsonValueKind.String))
            {
                throw new EmailValidationException("senderAllowlist must be an array of strings.");
            }

            allowlist = allowlistElement.EnumerateArray()
                .Select(item => item.GetString() ?? string.Empty)
                .ToArray();
        }
        else if (existing is not null)
        {
            allowlist = JsonSerializer.Deserialize<string[]>(existing.SenderAllowlistJson) ?? [];
        }
        else
        {
            throw new EmailValidationException("senderAllowlist is required.");
        }

        var senderAuthPolicy = OptionalString(json, "senderAuthPolicy")
            ?? existing?.SenderAuthPolicy
            ?? throw new EmailValidationException("senderAuthPolicy is required.");
        var maxMessageBytes = OptionalInt(json, "maxMessageBytes")
            ?? existing?.MaxMessageBytes
            ?? EmailInboundLimits.DefaultMessageBytes;
        var maxMessagesPerPoll = OptionalInt(json, "maxMessagesPerPoll")
            ?? existing?.MaxMessagesPerPoll
            ?? EmailInboundLimits.MaxMessagesPerPoll;
        var interval = OptionalInt(json, "processingIntervalSeconds")
            ?? existing?.ProcessingIntervalSeconds
            ?? EmailInboundLimits.DefaultPollIntervalSeconds;
        var status = OptionalString(json, "status")
            ?? existing?.Status
            ?? EmailInboundBindingStatuses.Active;
        return new EmailInboundBindingInput(
            connectionId, name, projectId, workflowId, workflowVersion, serviceIdentityId,
            mappingJson, allowlist, senderAuthPolicy, maxMessageBytes,
            maxMessagesPerPoll, interval, status);
    }

    private static bool CanReadReceipt(
        IEmailStore store,
        RbacService rbac,
        EmailScope scope,
        EmailInboundReceiptRecord receipt)
    {
        var binding = store.GetInboundBinding(scope.OrganizationId, receipt.BindingId);
        return binding is not null
            && rbac.HasProjectPermission(scope.Principal, binding.ProjectId, RbacPermissions.EmailRead);
    }

    private static void RecordReleaseRejected(
        AuditTrail? audit,
        EmailInboundReceiptRecord receipt,
        string actorUserId,
        Exception exception)
    {
        try
        {
            var auditSink = new EmailWorkflowAudit(audit);
            if (!auditSink.Enabled)
            {
                return;
            }

            auditSink.Record(
                EmailAuditEvents.InboundReceiptReleaseRejected,
                "release_rejected",
                "email_inbound_receipt",
                receipt.ReceiptId,
                new Dictionary<string, object?>
                {
                    ["receiptId"] = receipt.ReceiptId,
                    ["bindingId"] = receipt.BindingId,
                    ["projectId"] = null,
                    ["reviewedByUserId"] = actorUserId,
                    ["reasonCode"] = exception is EmailValidationException or EmailStateException
                        ? "release.revalidation_failed"
                        : "release.refused",
                },
                actorUserId,
                bestEffort: true,
                outcome: "failure");
        }
        catch (Exception)
        {
        }
    }

    private static EmailInboundBindingDto ToDto(IEmailStore store, EmailInboundBindingRecord binding)
    {
        using var mapping = JsonDocument.Parse(binding.MappingJson);
        var allowlist = JsonSerializer.Deserialize<string[]>(binding.SenderAllowlistJson) ?? [];
        return new EmailInboundBindingDto(
            binding.BindingId,
            binding.ConnectionId,
            binding.Name,
            binding.ProjectId,
            binding.WorkflowId,
            binding.WorkflowVersion,
            binding.ServiceIdentityId,
            mapping.RootElement.Clone(),
            allowlist,
            binding.SenderAuthPolicy,
            binding.MaxMessageBytes,
            binding.MaxMessagesPerPoll,
            binding.ProcessingIntervalSeconds,
            binding.Status,
            binding.Version,
            binding.CreatedAt,
            binding.UpdatedAt,
            ToCursorDto(store.GetInboundCursor(binding.OrganizationId, binding.BindingId)));
    }

    private static EmailInboundCursorDto? ToCursorDto(EmailInboundCursorRecord? cursor) =>
        cursor is null
            ? null
            : new EmailInboundCursorDto(
                cursor.BindingId,
                cursor.ConnectionId,
                cursor.MailboxKey,
                cursor.UidValidity,
                cursor.LastUid,
                cursor.LastPollAt,
                cursor.LastSuccessAt,
                cursor.LastErrorCode,
                cursor.Version,
                cursor.UpdatedAt);

    private static EmailInboundReceiptDto ToDto(EmailInboundReceiptRecord receipt) =>
        new(
            receipt.ReceiptId,
            receipt.ConnectionId,
            receipt.BindingId,
            receipt.MailboxKey,
            receipt.ProviderMessageId,
            receipt.RfcMessageId,
            receipt.PayloadHash,
            receipt.SenderAuthResult,
            receipt.SenderAuthEvidence,
            receipt.Status,
            receipt.ReasonCode,
            receipt.TriggerId,
            receipt.ReviewNote,
            receipt.ReviewedByUserId,
            receipt.ReviewedAt,
            receipt.ReceivedAt,
            receipt.ExpiresAt);

    private static EmailInboundTriggerDto ToDto(EmailTriggerJobRecord trigger) =>
        new(
            trigger.TriggerId,
            trigger.ReceiptId,
            trigger.BindingId,
            trigger.ProjectId,
            trigger.WorkflowId,
            trigger.WorkflowVersion,
            trigger.ServiceIdentityId,
            trigger.Status,
            trigger.Attempts,
            trigger.MaxAttempts,
            trigger.RunId,
            trigger.LastErrorCode,
            trigger.LastError,
            trigger.NextAttemptAt,
            trigger.CreatedAt,
            trigger.UpdatedAt,
            trigger.CompletedAt,
            trigger.ExpiresAt);

    private static void RejectUnknown(JsonElement json, params string[] allowed)
    {
        if (json.ValueKind != JsonValueKind.Object)
        {
            throw new EmailValidationException("The request body must be a JSON object.");
        }

        foreach (var property in json.EnumerateObject())
        {
            if (!allowed.Contains(property.Name, StringComparer.Ordinal))
            {
                throw new EmailValidationException($"Field '{property.Name}' is not allowed.");
            }
        }
    }

    private static string? OptionalString(JsonElement json, string name)
    {
        if (!json.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (value.ValueKind != JsonValueKind.String)
        {
            throw new EmailValidationException($"{name} must be a string.");
        }

        return string.IsNullOrWhiteSpace(value.GetString()) ? null : value.GetString();
    }

    private static int? OptionalInt(JsonElement json, string name)
    {
        if (!json.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out var parsed))
        {
            throw new EmailValidationException($"{name} must be an integer.");
        }

        return parsed;
    }

    private static int ParseLimit(string? value, int fallback) =>
        int.TryParse(value, out var parsed) ? Math.Clamp(parsed, 1, 100) : fallback;
}
