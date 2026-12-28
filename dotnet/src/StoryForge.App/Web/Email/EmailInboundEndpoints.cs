using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using StoryForge.App.Audit;
using StoryForge.App.Security;
using StoryForge.Email;

namespace StoryForge.App.Web.Email;

internal sealed record EmailInboundBindingDto(
    string BindingId,
    string ConnectionId,
    string Name,
    string ProjectId,
    string WorkflowId,
    string WorkflowVersion,
    string ServiceIdentityId,
    JsonElement Mapping,
    IReadOnlyList<string> SenderAllowlist,
    string SenderAuthPolicy,
    int MaxMessageBytes,
    int MaxMessagesPerPoll,
    int ProcessingIntervalSeconds,
    string Status,
    int Version,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    EmailInboundCursorDto? Cursor);

internal sealed record EmailInboundCursorDto(
    string BindingId,
    string ConnectionId,
    string MailboxKey,
    int UidValidity,
    int LastUid,
    DateTimeOffset? LastPollAt,
    DateTimeOffset? LastSuccessAt,
    string? LastErrorCode,
    int Version,
    DateTimeOffset UpdatedAt);

internal sealed record EmailInboundBindingListDto(IReadOnlyList<EmailInboundBindingDto> Items);

internal sealed record EmailInboundBindingDetailDto(
    EmailInboundBindingDto Binding,
    EmailInboundCursorDto? Cursor);

internal sealed record EmailInboundReceiptDto(
    string ReceiptId,
    string ConnectionId,
    string BindingId,
    string MailboxKey,
    string ProviderMessageId,
    string? RfcMessageId,
    string PayloadHash,
    string SenderAuthResult,
    string SenderAuthEvidence,
    string Status,
    string? ReasonCode,
    string? TriggerId,
    string? ReviewNote,
    string? ReviewedByUserId,
    DateTimeOffset? ReviewedAt,
    DateTimeOffset ReceivedAt,
    DateTimeOffset ExpiresAt);

internal sealed record EmailInboundReceiptListDto(IReadOnlyList<EmailInboundReceiptDto> Items);

internal sealed record EmailInboundTriggerDto(
    string TriggerId,
    string ReceiptId,
    string BindingId,
    string ProjectId,
    string WorkflowId,
    string WorkflowVersion,
    string ServiceIdentityId,
    string Status,
    int Attempts,
    int MaxAttempts,
    string? RunId,
    string? LastErrorCode,
    string? LastError,
    DateTimeOffset NextAttemptAt,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? CompletedAt,
    DateTimeOffset ExpiresAt);

internal sealed record EmailInboundTriggerListDto(IReadOnlyList<EmailInboundTriggerDto> Items);

internal sealed record EmailInboundReleaseDto(
    EmailInboundReceiptDto Receipt,
    EmailInboundTriggerDto Trigger);

internal static class EmailInboundEndpoints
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
        EmailStore store,
        RbacService rbac,
        EmailInboundService? inbound,
        AuditTrail? audit = null)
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

        group.MapPost("/inbound-receipts/{receiptId}/release",
            async Task<IResult> (HttpContext context, string receiptId) =>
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

                    var receipt = store.GetInboundReceipt(scope.OrganizationId, receiptId);
                    if (receipt is null)
                    {
                        return EmailProblems.NotFound(context);
                    }

                    if (!EmailEndpointSupport.IfMatchSatisfied(
                            context, $"\"{receiptId}\""))
                    {
                        return EmailProblems.PreconditionFailed(context);
                    }

                    string? reason = null;
                    if (body.Length > 0)
                    {
                        if (!EmailEndpointSupport.TryParseObject(
                                context, body, allowEmpty: true, out var json, out var bodyError))
                        {
                            return bodyError!;
                        }

                        RejectUnknown(json, "reason", "note");
                        reason = OptionalString(json, "reason") ?? OptionalString(json, "note");
                    }

                    try
                    {
                        var released = await inbound.ReleaseQuarantineAsync(
                                scope.OrganizationId, scope.Principal.Id, receiptId, reason,
                                context.RequestAborted)
                            .ConfigureAwait(false);
                        var dto = new EmailInboundReleaseDto(
                            ToDto(released.Receipt), ToDto(released.Trigger));
                        EmailEndpointSupport.SaveIdempotency(
                            store, scope, context, key, body, StatusCodes.Status200OK,
                            JsonSerializer.Serialize(dto, EmailEndpointSupport.JsonOptions),
                            resourceId: receiptId);
                        return EmailEndpointSupport.JsonWithEtag(
                            dto, $"\"{receiptId}\"");
                    }
                    catch (Exception exception)
                    {
                        RecordReleaseRejected(audit, receipt, scope.Principal.Id, exception);
                        throw;
                    }
                }));

        group.MapPost("/inbound-receipts/{receiptId}/reject",
            async Task<IResult> (HttpContext context, string receiptId) =>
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

                    var receipt = store.GetInboundReceipt(scope.OrganizationId, receiptId);
                    if (receipt is null)
                    {
                        return EmailProblems.NotFound(context);
                    }

                    if (!EmailEndpointSupport.IfMatchSatisfied(context, $"\"{receiptId}\""))
                    {
                        return EmailProblems.PreconditionFailed(context);
                    }

                    string? note = null;
                    if (body.Length > 0)
                    {
                        if (!EmailEndpointSupport.TryParseObject(
                                context, body, allowEmpty: true, out var json, out var bodyError))
                        {
                            return bodyError!;
                        }

                        RejectUnknown(json, "note", "reason");
                        note = OptionalString(json, "note") ?? OptionalString(json, "reason");
                    }

                    var rejected = inbound.RejectQuarantine(
                        scope.OrganizationId, scope.Principal.Id, receiptId, note);
                    var dto = ToDto(rejected);
                    EmailEndpointSupport.SaveIdempotency(
                        store, scope, context, key, body, StatusCodes.Status200OK,
                        JsonSerializer.Serialize(dto, EmailEndpointSupport.JsonOptions),
                        resourceId: receiptId);
                    return EmailEndpointSupport.JsonWithEtag(dto, $"\"{receiptId}\"");
                }));

        group.MapPost("/inbound-triggers/{triggerId}/retry",
            async Task<IResult> (HttpContext context, string triggerId) =>
                await EmailEndpointSupport.ExecuteAsync(context, async () =>
                {
                    if (!EmailEndpointSupport.TryResolveScope(
                            context, rbac, RbacPermissions.EmailRead, out var scope, out var error))
                    {
                        return error!;
                    }

                    if (inbound is null)
                    {
                        return EmailProblems.ProviderUnavailable(
                            context, "The email inbound service is not available.");
                    }

                    var canManage = rbac.HasOrganizationPermission(
                        scope.Principal, scope.OrganizationId,
                        RbacPermissions.EmailConnectionsManage);
                    if (!canManage
                        && !rbac.HasAnyPermission(scope.Principal, RbacPermissions.EmailWrite))
                    {
                        return EmailProblems.Forbidden(context);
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

                    var trigger = store.GetInboundTrigger(scope.OrganizationId, triggerId);
                    if (trigger is null)
                    {
                        return EmailProblems.NotFound(context);
                    }

                    if (!canManage
                        && !rbac.HasProjectPermission(
                            scope.Principal, trigger.ProjectId, RbacPermissions.EmailWrite))
                    {
                        return EmailProblems.Forbidden(context);
                    }

                    var retried = inbound.RetryFailedTrigger(
                        scope.OrganizationId, scope.Principal.Id, triggerId);
                    var dto = ToDto(retried);
                    EmailEndpointSupport.SaveIdempotency(
                        store, scope, context, key, body, StatusCodes.Status200OK,
                        JsonSerializer.Serialize(dto, EmailEndpointSupport.JsonOptions),
                        resourceId: triggerId);
                    return EmailEndpointSupport.JsonWithEtag(dto, $"\"{triggerId}\"");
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
        EmailStore store,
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

    private static EmailInboundBindingDto ToDto(EmailStore store, EmailInboundBindingRecord binding)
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
