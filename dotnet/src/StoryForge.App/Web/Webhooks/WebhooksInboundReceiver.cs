using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http;
using StoryForge.App.Audit;
using StoryForge.App.Web.Workflows;
using StoryForge.Conductor.Workflows;
using StoryForge.Core.Webhooks;
using StoryForge.Webhooks;

namespace StoryForge.App.Web.Webhooks;

/// <summary>
/// Public HMAC-authenticated inbound receiver. It enforces the design check
/// order, records safe receipts and mandatory audit with rollback, and creates
/// only a durable trigger job; workflow runs start later through the worker.
/// </summary>
internal sealed class WebhooksInboundReceiver
{
    private const string ReceiveAction = "receive";
    private const string EndpointTarget = "webhook_inbound_endpoint";

    private readonly IWebhooksStore _store;
    private readonly IWebhookSecretVault _vault;
    private readonly WorkflowCatalog? _catalog;
    private readonly WebhooksAuditRecorder _audit;
    private readonly Func<DateTimeOffset> _clock;
    private readonly int _retentionDays;

    public WebhooksInboundReceiver(
        IWebhooksStore store,
        IWebhookSecretVault vault,
        WorkflowCatalog? catalog,
        WebhooksAuditRecorder audit,
        Func<DateTimeOffset>? clock = null,
        int retentionDays = WebhookRetention.DefaultDays)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentNullException.ThrowIfNull(audit);
        _store = store;
        _vault = vault;
        _catalog = catalog;
        _audit = audit;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        _retentionDays = WebhookRetention.ValidateDays(retentionDays);
    }

    public async Task<IResult> HandleAsync(
        HttpContext context,
        string endpointId,
        CancellationToken cancellationToken)
    {
        var endpoint = _store.FindInboundEndpoint(endpointId, includeDeleted: true);
        if (endpoint is null)
        {
            return Problem(
                context,
                StatusCodes.Status404NotFound,
                "webhooks.not-found",
                "Not found",
                "The requested resource was not found.");
        }

        var now = _clock();
        var recent = _store.CountRecentInboundReceipts(
            endpoint.OrganizationId, endpoint.EndpointId, now.AddSeconds(-60));
        if (recent >= endpoint.RateLimitPerMinute)
        {
            return RateLimited(context);
        }

        if (endpoint.Status != WebhookInboundEndpointStatuses.Active)
        {
            return Reject(
                context,
                endpoint,
                WebhookInboundReasons.EndpointDisabled,
                StatusCodes.Status403Forbidden,
                "Forbidden",
                eventId: null,
                payloadHash: null,
                payloadBytes: null,
                now);
        }

        var (body, tooLarge) = await ReadLimitedBodyAsync(
                context, endpoint.MaxBodyBytes, cancellationToken)
            .ConfigureAwait(false);
        if (tooLarge)
        {
            return Reject(
                context,
                endpoint,
                WebhookInboundReasons.PayloadTooLarge,
                StatusCodes.Status413PayloadTooLarge,
                "Payload too large",
                eventId: null,
                payloadHash: null,
                payloadBytes: null,
                now);
        }

        var payloadHash = Hash(body);
        var payloadBytes = body.Length;
        string? secret = null;
        try
        {
            secret = await _vault.ResolveAsync(
                    WebhookSecretReferences.InboundKind,
                    endpoint.OrganizationId,
                    endpoint.EndpointId,
                    cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            secret = null;
        }

        if (string.IsNullOrEmpty(secret))
        {
            return Reject(
                context,
                endpoint,
                WebhookInboundReasons.SecretUnavailable,
                StatusCodes.Status503ServiceUnavailable,
                "Service unavailable",
                eventId: null,
                payloadHash,
                payloadBytes,
                now);
        }

        var eventIdHeader = context.Request.Headers["X-StoryForge-Event-Id"].ToString().Trim();
        var eventId = WebhookSecretReferences.IsSafeId(eventIdHeader) ? eventIdHeader : null;
        if (eventId is null)
        {
            return Reject(
                context,
                endpoint,
                WebhookInboundReasons.SignatureInvalid,
                StatusCodes.Status401Unauthorized,
                "Unauthorized",
                eventId: null,
                payloadHash,
                payloadBytes,
                now);
        }

        var timestampText = context.Request.Headers["X-StoryForge-Timestamp"].ToString().Trim();
        if (!long.TryParse(
                timestampText,
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var timestampSeconds))
        {
            return Reject(
                context,
                endpoint,
                WebhookInboundReasons.SignatureInvalid,
                StatusCodes.Status401Unauthorized,
                "Unauthorized",
                eventId,
                payloadHash,
                payloadBytes,
                now);
        }

        DateTimeOffset timestamp;
        try
        {
            timestamp = DateTimeOffset.FromUnixTimeSeconds(timestampSeconds);
        }
        catch (ArgumentOutOfRangeException)
        {
            return Reject(
                context,
                endpoint,
                WebhookInboundReasons.SignatureInvalid,
                StatusCodes.Status401Unauthorized,
                "Unauthorized",
                eventId,
                payloadHash,
                payloadBytes,
                now);
        }

        if (Math.Abs((now - timestamp).TotalSeconds) > endpoint.ReplayWindowSeconds)
        {
            return Reject(
                context,
                endpoint,
                WebhookInboundReasons.TimestampExpired,
                StatusCodes.Status401Unauthorized,
                "Unauthorized",
                eventId,
                payloadHash,
                payloadBytes,
                now);
        }

        var signature = context.Request.Headers["X-StoryForge-Signature"].ToString().Trim();
        var bodyText = Encoding.UTF8.GetString(body);
        if (!WebhookSigning.VerifySignature(
                secret, timestampText, bodyText, signature))
        {
            return Reject(
                context,
                endpoint,
                WebhookInboundReasons.SignatureInvalid,
                StatusCodes.Status401Unauthorized,
                "Unauthorized",
                eventId,
                payloadHash,
                payloadBytes,
                now);
        }

        if (!IsJsonContentType(context.Request.ContentType))
        {
            return Reject(
                context,
                endpoint,
                WebhookInboundReasons.TriggerInvalidInput,
                StatusCodes.Status400BadRequest,
                "Bad request",
                eventId,
                payloadHash,
                payloadBytes,
                now);
        }

        if (_audit.Preflight() is not null)
        {
            return AuditUnavailable(context);
        }

        WebhookInboundAcceptResult? duplicateOrConflict;
        try
        {
            duplicateOrConflict = _store.RecordInboundDuplicateOrConflict(
                endpoint.OrganizationId,
                endpoint.EndpointId,
                eventId,
                payloadHash,
                payloadBytes,
                now,
                _retentionDays,
                endpoint.RateLimitPerMinute,
                result => AuditExistingInTransaction(
                    context, endpoint, result, eventId, payloadBytes));
        }
        catch (WebhookRateLimitedException)
        {
            return RateLimited(context);
        }
        catch (AuditUnavailableException)
        {
            return AuditUnavailable(context);
        }

        if (duplicateOrConflict is not null)
        {
            return CompleteExisting(context, duplicateOrConflict);
        }

        if (_catalog is null)
        {
            return RejectAfterPreflight(
                context,
                endpoint,
                WebhookInboundReasons.TriggerUnavailable,
                StatusCodes.Status409Conflict,
                "Conflict",
                eventId,
                payloadHash,
                payloadBytes,
                now);
        }

        var package = _catalog.FindPackage(
            endpoint.OrganizationId, endpoint.WorkflowId, endpoint.WorkflowVersion);
        if (package is null)
        {
            return RejectAfterPreflight(
                context,
                endpoint,
                WebhookInboundReasons.TriggerUnavailable,
                StatusCodes.Status409Conflict,
                "Conflict",
                eventId,
                payloadHash,
                payloadBytes,
                now);
        }

        string mappedJson;
        try
        {
            mappedJson = MapAndValidate(body, endpoint, package);
        }
        catch (Exception exception) when (
            exception is WebhookValidationException or JsonException
            or ArgumentException or InvalidOperationException)
        {
            return RejectAfterPreflight(
                context,
                endpoint,
                WebhookInboundReasons.TriggerInvalidInput,
                StatusCodes.Status400BadRequest,
                "Bad request",
                eventId,
                payloadHash,
                payloadBytes,
                now);
        }

        var requestKey = WebhookIds.InboundTriggerRequestKey(endpoint.EndpointId, eventId);
        WebhookInboundAcceptResult accepted;
        try
        {
            accepted = _store.AcceptInboundEvent(
                endpoint.OrganizationId,
                endpoint.EndpointId,
                eventId,
                payloadHash,
                payloadBytes,
                mappedJson,
                endpoint.ProjectId,
                endpoint.WorkflowId,
                endpoint.WorkflowVersion,
                endpoint.ServiceIdentityId,
                requestKey,
                now,
                _retentionDays,
                endpoint.RateLimitPerMinute,
                result => AuditInTransaction(() =>
                {
                    var trigger = result.Trigger
                        ?? throw new InvalidOperationException(
                            "An accepted receipt needs a trigger job.");
                    _audit.RecordMandatory(
                        context,
                        WebhooksAuditEvents.InboundAccepted,
                        WebhooksAuditEvents.WebhooksCategory,
                        ReceiveAction,
                        EndpointTarget,
                        endpoint.EndpointId,
                        new Dictionary<string, object?>
                        {
                            ["endpointId"] = endpoint.EndpointId,
                            ["receiptId"] = result.Receipt.ReceiptId,
                            ["triggerId"] = trigger.TriggerId,
                            ["eventId"] = eventId,
                            ["status"] = result.Receipt.Status,
                            ["projectId"] = endpoint.ProjectId,
                            ["workflowId"] = endpoint.WorkflowId,
                            ["workflowVersion"] = endpoint.WorkflowVersion,
                            ["serviceIdentityId"] = endpoint.ServiceIdentityId,
                            ["payloadBytes"] = payloadBytes,
                        });
                }));
        }
        catch (WebhookRateLimitedException)
        {
            return RateLimited(context);
        }
        catch (AuditUnavailableException)
        {
            return AuditUnavailable(context);
        }

        if (accepted.Outcome != WebhookInboundAcceptOutcome.Accepted)
        {
            return CompleteExisting(context, accepted);
        }

        var trigger = accepted.Trigger
            ?? throw new InvalidOperationException("An accepted receipt needs a trigger job.");
        return WebhooksEndpointSupport.Json(
            new WebhookInboundReceiverResponseDto(
                true, false, accepted.Receipt.ReceiptId, trigger.TriggerId),
            StatusCodes.Status202Accepted);
    }

    private void AuditExistingInTransaction(
        HttpContext context,
        WebhookInboundEndpointRecord endpoint,
        WebhookInboundAcceptResult result,
        string eventId,
        int payloadBytes)
    {
        if (result.Outcome == WebhookInboundAcceptOutcome.Duplicate)
        {
            var existingReceipt = result.ExistingReceipt
                ?? throw new InvalidOperationException("A duplicate needs an accepted receipt.");
            AuditInTransaction(() => _audit.RecordMandatory(
                context,
                WebhooksAuditEvents.InboundDuplicate,
                WebhooksAuditEvents.WebhooksCategory,
                ReceiveAction,
                EndpointTarget,
                endpoint.EndpointId,
                new Dictionary<string, object?>
                {
                    ["endpointId"] = endpoint.EndpointId,
                    ["receiptId"] = result.Receipt.ReceiptId,
                    ["existingReceiptId"] = existingReceipt.ReceiptId,
                    ["triggerId"] = existingReceipt.TriggerId,
                    ["eventId"] = eventId,
                    ["status"] = result.Receipt.Status,
                    ["payloadBytes"] = payloadBytes,
                }));
            return;
        }

        if (result.Outcome == WebhookInboundAcceptOutcome.Conflict)
        {
            AuditInTransaction(() => _audit.RecordMandatory(
                context,
                WebhooksAuditEvents.InboundRejected,
                WebhooksAuditEvents.WebhooksCategory,
                ReceiveAction,
                EndpointTarget,
                endpoint.EndpointId,
                new Dictionary<string, object?>
                {
                    ["endpointId"] = endpoint.EndpointId,
                    ["receiptId"] = result.Receipt.ReceiptId,
                    ["existingReceiptId"] = result.ExistingReceipt?.ReceiptId,
                    ["eventId"] = eventId,
                    ["status"] = result.Receipt.Status,
                    ["reasonCode"] = WebhookInboundReasons.EventConflict,
                    ["payloadBytes"] = payloadBytes,
                }));
            return;
        }

        throw new InvalidOperationException("Unexpected inbound outcome.");
    }

    private void AuditInTransaction(Action record)
    {
        try
        {
            record();
        }
        catch (Exception exception)
        {
            throw new AuditUnavailableException(
                "The audit store is not available; the inbound event was not admitted.",
                exception);
        }
    }

    private IResult CompleteExisting(
        HttpContext context,
        WebhookInboundAcceptResult result)
    {
        if (result.Outcome == WebhookInboundAcceptOutcome.Duplicate)
        {
            var existingReceipt = result.ExistingReceipt
                ?? throw new InvalidOperationException("A duplicate needs an accepted receipt.");
            return WebhooksEndpointSupport.Json(
                new WebhookInboundReceiverResponseDto(
                    true,
                    true,
                    existingReceipt.ReceiptId,
                    existingReceipt.TriggerId),
                StatusCodes.Status200OK);
        }

        if (result.Outcome == WebhookInboundAcceptOutcome.Conflict)
        {
            return Problem(
                context,
                StatusCodes.Status409Conflict,
                WebhookInboundReasons.EventConflict,
                "Conflict",
                "The event id was already accepted with a different payload.");
        }

        throw new InvalidOperationException("Unexpected inbound outcome.");
    }

    private IResult Reject(
        HttpContext context,
        WebhookInboundEndpointRecord endpoint,
        string reason,
        int status,
        string title,
        string? eventId,
        string? payloadHash,
        int? payloadBytes,
        DateTimeOffset now)
    {
        if (_audit.Preflight() is not null)
        {
            return AuditUnavailable(context);
        }

        return RejectAfterPreflight(
            context, endpoint, reason, status, title,
            eventId, payloadHash, payloadBytes, now);
    }

    private IResult RejectAfterPreflight(
        HttpContext context,
        WebhookInboundEndpointRecord endpoint,
        string reason,
        int status,
        string title,
        string? eventId,
        string? payloadHash,
        int? payloadBytes,
        DateTimeOffset now)
    {
        try
        {
            _store.RecordInboundRejected(
                endpoint.OrganizationId,
                endpoint.EndpointId,
                eventId,
                reason,
                payloadHash,
                payloadBytes,
                now,
                _retentionDays,
                endpoint.RateLimitPerMinute,
                receipt => AuditInTransaction(() => _audit.RecordMandatory(
                    context,
                    WebhooksAuditEvents.InboundRejected,
                    WebhooksAuditEvents.WebhooksCategory,
                    ReceiveAction,
                    EndpointTarget,
                    endpoint.EndpointId,
                    new Dictionary<string, object?>
                    {
                        ["endpointId"] = endpoint.EndpointId,
                        ["receiptId"] = receipt.ReceiptId,
                        ["eventId"] = eventId,
                        ["status"] = receipt.Status,
                        ["reasonCode"] = reason,
                        ["payloadBytes"] = payloadBytes,
                    })));
        }
        catch (WebhookRateLimitedException)
        {
            return RateLimited(context);
        }
        catch (AuditUnavailableException)
        {
            return AuditUnavailable(context);
        }
        catch (Exception)
        {
            return Problem(
                context,
                StatusCodes.Status503ServiceUnavailable,
                "webhooks.storage-unavailable",
                "Service unavailable",
                "The request could not be processed.");
        }

        return Problem(context, status, reason, title, "The inbound event was rejected.");
    }

    private static string MapAndValidate(
        byte[] body,
        WebhookInboundEndpointRecord endpoint,
        WorkflowPackage package)
    {
        if (body.Length == 0)
        {
            throw new WebhookValidationException("A JSON object request body is required.");
        }

        using var bodyDocument = JsonDocument.Parse(body);
        if (bodyDocument.RootElement.ValueKind != JsonValueKind.Object)
        {
            throw new WebhookValidationException("The request body must be a JSON object.");
        }

        var declaredInputs = package.Inputs
            .Select(input => new WebhookWorkflowInput(input.Name, input.Required))
            .ToArray();
        var mappedJson = WebhookInputMapping.Apply(
            endpoint.InputMappingJson, bodyDocument.RootElement, declaredInputs);
        using var mappedDocument = JsonDocument.Parse(mappedJson);
        var mappedRoot = mappedDocument.RootElement;
        var modelsByPath = package.Models.ToDictionary(
            model => model.SourcePath, StringComparer.Ordinal);
        foreach (var input in package.Inputs)
        {
            if (!mappedRoot.TryGetProperty(input.Name, out var valueElement))
            {
                if (input.Required)
                {
                    throw new WebhookValidationException(
                        $"Required workflow input '{input.Name}' is missing.");
                }

                continue;
            }

            if (!modelsByPath.TryGetValue(input.ModelPath, out var model))
            {
                throw new WebhookValidationException(
                    $"Workflow input '{input.Name}' has no model in the published package.");
            }

            var node = JsonNode.Parse(valueElement.GetRawText());
            var errors = WorkflowValueValidator.Validate(model, node, modelsByPath);
            if (errors.Count > 0)
            {
                throw new WebhookValidationException(
                    $"Workflow input '{input.Name}' does not match its model.");
            }
        }

        return mappedJson;
    }

    private static bool IsJsonContentType(string? contentType)
    {
        if (string.IsNullOrWhiteSpace(contentType))
        {
            return false;
        }

        var mediaType = contentType.Split(';', 2)[0].Trim();
        return string.Equals(mediaType, "application/json", StringComparison.OrdinalIgnoreCase);
    }

    private static async Task<(byte[] Body, bool TooLarge)> ReadLimitedBodyAsync(
        HttpContext context,
        int maxBytes,
        CancellationToken cancellationToken)
    {
        if (context.Request.ContentLength is > 0 and var length && length > maxBytes)
        {
            return ([], true);
        }

        using var buffer = new MemoryStream();
        var chunk = new byte[4096];
        while (true)
        {
            var read = await context.Request.Body.ReadAsync(chunk, cancellationToken)
                .ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            if (buffer.Length + read > maxBytes)
            {
                return ([], true);
            }

            buffer.Write(chunk, 0, read);
        }

        return (buffer.ToArray(), false);
    }

    private static string Hash(byte[] body) =>
        Convert.ToHexString(SHA256.HashData(body)).ToLowerInvariant();

    private static IResult RateLimited(HttpContext context)
    {
        context.Response.Headers.RetryAfter = "60";
        return Problem(
            context,
            StatusCodes.Status429TooManyRequests,
            WebhookInboundReasons.RateLimited,
            "Too many requests",
            "The inbound endpoint rate limit was exceeded.");
    }

    private static IResult AuditUnavailable(HttpContext context) =>
        Problem(
            context,
            StatusCodes.Status503ServiceUnavailable,
            "webhooks.audit-unavailable",
            "Service unavailable",
            "The request could not be processed.");

    private static IResult Problem(
        HttpContext context,
        int status,
        string code,
        string title,
        string detail) =>
        WebhooksProblems.Create(context, status, code, title, detail);
}
