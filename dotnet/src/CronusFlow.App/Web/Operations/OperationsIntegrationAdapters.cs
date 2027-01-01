using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using CronusFlow.Core.Webhooks;
using CronusFlow.Operations;

namespace CronusFlow.App.Web.Operations;

public interface IIntegrationSecretResolver
{
    Task<string?> ResolveSecretAsync(
        string organizationId,
        string connectionId,
        string secretReference,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Host secret-injection boundary. The host resolves a canonical
/// <c>vault://integrations/{organizationId}/{connectionId}</c> reference from
/// the runtime managed vault; tests replace this resolver with a fake. Secret
/// values never enter operations.db, API responses or logs.
/// </summary>
internal sealed class UnavailableIntegrationSecretResolver : IIntegrationSecretResolver
{
    public Task<string?> ResolveSecretAsync(
        string organizationId,
        string connectionId,
        string secretReference,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult<string?>(null);
    }
}

public sealed record IntegrationVerificationRequest(
    IntegrationEndpointRecord Endpoint,
    IntegrationConnectionRecord Connection,
    IReadOnlyDictionary<string, string> Headers,
    byte[] Body,
    string Secret,
    DateTimeOffset Now);

public sealed record IntegrationVerificationResult(
    bool Valid,
    string? ReasonCode,
    string? ProviderEventId,
    string? EventType);

public sealed record IntegrationAdapterRequest(
    IntegrationActionRecord Action,
    IntegrationConnectionRecord Connection,
    string PayloadJson,
    string IdempotencyKey,
    int TimeoutSeconds,
    string Secret);

public sealed record IntegrationAdapterResult(
    bool Succeeded,
    bool Retryable,
    bool Unknown,
    string? ReasonCode,
    string? Detail,
    string? ExternalId,
    DateTimeOffset? FreshnessAt,
    int? ResponseStatus,
    string? ResponseJson)
{
    public static IntegrationAdapterResult Success(
        string? externalId = null,
        DateTimeOffset? freshnessAt = null,
        int? responseStatus = null,
        string responseJson = "{}") =>
        new(true, false, false, null, null, externalId, freshnessAt, responseStatus, responseJson);

    public static IntegrationAdapterResult Failure(
        string reasonCode,
        string detail,
        bool retryable = false,
        int? responseStatus = null) =>
        new(false, retryable, false, reasonCode, detail, null, null, responseStatus, null);

    public static IntegrationAdapterResult UnknownOutcome(
        string reasonCode,
        string detail) =>
        new(false, false, true, reasonCode, detail, null, null, null, null);
}

public interface IIntegrationAdapter
{
    string Kind { get; }

    Task<IntegrationVerificationResult> VerifyInboundAsync(
        IntegrationVerificationRequest request,
        CancellationToken cancellationToken);

    Task<IntegrationAdapterResult> DispatchAsync(
        IntegrationAdapterRequest request,
        CancellationToken cancellationToken);
}

/// <summary>{adapter contract}: signed webhook verification and action dispatch.</summary>
internal sealed class WebhookIntegrationAdapter : IIntegrationAdapter
{
    private readonly HttpClient _http;
    private readonly Func<DateTimeOffset> _clock;
    private readonly Func<string, CancellationToken, Task<IReadOnlyList<IPAddress>>> _addressResolver;

    public WebhookIntegrationAdapter(
        HttpClient? http = null,
        Func<DateTimeOffset>? clock = null,
        string kind = IntegrationAdapterKinds.SignedWebhook,
        Func<string, CancellationToken, Task<IReadOnlyList<IPAddress>>>? addressResolver = null)
    {
        _addressResolver = addressResolver ?? WebhookDestinationPolicy.DefaultResolver;
        _http = http ?? CreateDefaultClient(_addressResolver);
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        Kind = kind;
    }

    internal static SocketsHttpHandler CreateDefaultHandler(
        Func<string, CancellationToken, Task<IReadOnlyList<IPAddress>>> resolver) =>
        WebhookHttpTransport.CreatePinnedHandler(resolver);

    internal static HttpClient CreateDefaultClient(
        Func<string, CancellationToken, Task<IReadOnlyList<IPAddress>>> resolver) =>
        new(CreateDefaultHandler(resolver));

    public string Kind { get; }

    public Task<IntegrationVerificationResult> VerifyInboundAsync(
        IntegrationVerificationRequest request,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!TryHeader(request.Headers, "X-StoryForge-Event-Id", out var eventId)
            || !OperationsDefinitionValidator.IsSafeToken(eventId, 128))
        {
            return Task.FromResult(new IntegrationVerificationResult(
                false, "event-id.missing", null, null));
        }

        if (!TryHeader(request.Headers, "X-StoryForge-Timestamp", out var timestampText)
            || !long.TryParse(timestampText, out var timestampSeconds))
        {
            return Task.FromResult(new IntegrationVerificationResult(
                false, "timestamp.invalid", eventId, null));
        }

        DateTimeOffset timestamp;
        try
        {
            timestamp = DateTimeOffset.FromUnixTimeSeconds(timestampSeconds);
        }
        catch (ArgumentOutOfRangeException)
        {
            return Task.FromResult(new IntegrationVerificationResult(
                false, "timestamp.invalid", eventId, null));
        }

        if (Math.Abs((request.Now - timestamp).TotalSeconds) > request.Endpoint.ReplayWindowSeconds)
        {
            return Task.FromResult(new IntegrationVerificationResult(
                false, "timestamp.expired", eventId, null));
        }

        var bodyText = Encoding.UTF8.GetString(request.Body);
        if (!TryHeader(request.Headers, "X-StoryForge-Signature", out var signature)
            || !WebhookSigning.VerifySignature(
                request.Secret,
                timestampText,
                bodyText,
                signature))
        {
            return Task.FromResult(new IntegrationVerificationResult(
                false, "signature.invalid", eventId, null));
        }

        var eventType = TryHeader(request.Headers, "X-StoryForge-Event-Type", out var type)
            ? type
            : null;
        return Task.FromResult(new IntegrationVerificationResult(
            true, null, eventId, eventType));
    }

    public async Task<IntegrationAdapterResult> DispatchAsync(
        IntegrationAdapterRequest request,
        CancellationToken cancellationToken)
    {
        Uri endpointUrl;
        try
        {
            using var config = JsonDocument.Parse(request.Connection.ConfigJson);
            if (!config.RootElement.TryGetProperty("endpointUrl", out var urlElement)
                || urlElement.ValueKind != JsonValueKind.String)
            {
                return IntegrationAdapterResult.Failure(
                    "config.missing", "endpointUrl is not configured.");
            }

            if (!IntegrationValidation.TryParseOutboundEndpointUrl(
                    urlElement.GetString(),
                    out var parsed,
                    out _))
            {
                return IntegrationAdapterResult.Failure(
                    "destination.blocked",
                    "The webhook destination is not a public https address.");
            }

            endpointUrl = parsed!;
        }
        catch (Exception)
        {
            return IntegrationAdapterResult.Failure(
                "config.invalid", "Hook configuration is invalid.");
        }

        var timestamp = _clock().ToUnixTimeSeconds()
            .ToString(System.Globalization.CultureInfo.InvariantCulture);
        var result = await WebhookHttpTransport.SendSignedPostAsync(
                _http,
                new WebhookSignedPostRequest(
                    endpointUrl,
                    request.PayloadJson,
                    timestamp,
                    request.Secret ?? string.Empty,
                    request.IdempotencyKey,
                    new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                    {
                        ["X-StoryForge-Operation"] = request.Action.Operation,
                    },
                    TimeSpan.FromSeconds(Math.Clamp(request.TimeoutSeconds, 1, 60)),
                    ["X-External-Id", "X-Freshness-At"]),
                _addressResolver,
                cancellationToken)
            .ConfigureAwait(false);
        if (result.Cancelled)
        {
            throw new OperationCanceledException(cancellationToken);
        }

        if (result.Blocked)
        {
            return IntegrationAdapterResult.Failure(
                "destination.blocked",
                "The webhook destination is not a public address.");
        }

        if (result.TimedOut)
        {
            if (!result.RequestSent)
            {
                return IntegrationAdapterResult.Failure(
                    "timeout",
                    "The webhook destination could not be validated before the action timeout.",
                    retryable: true);
            }

            return IntegrationAdapterResult.UnknownOutcome(
                "timeout", "The provider outcome is unknown after the action timeout.");
        }

        if (result.TransportFailed || result.StatusCode is null)
        {
            return IntegrationAdapterResult.UnknownOutcome(
                "transport.error", "The provider outcome is unknown after a transport error.");
        }

        var status = result.StatusCode.Value;
        if (result.Redirected)
        {
            return IntegrationAdapterResult.Failure(
                "provider.redirect",
                "The provider redirect was refused.",
                retryable: false,
                responseStatus: status);
        }

        if (status is >= 200 and < 300)
        {
            result.ResponseHeaders.TryGetValue("X-External-Id", out var externalId);
            if (externalId is not null
                && !OperationsDefinitionValidator.IsSafeToken(externalId, 128))
            {
                externalId = null;
            }

            DateTimeOffset? freshness = null;
            if (result.ResponseHeaders.TryGetValue("X-Freshness-At", out var freshnessText)
                && DateTimeOffset.TryParse(freshnessText, out var parsedFreshness))
            {
                freshness = parsedFreshness;
            }

            var safeResponse = JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                ["status"] = status,
            }, OperationsJson.Options);
            return IntegrationAdapterResult.Success(
                externalId, freshness, status, safeResponse);
        }

        if (status is >= 500 and < 600)
        {
            return IntegrationAdapterResult.Failure(
                "provider.unavailable", $"Provider returned HTTP {status}.",
                retryable: true, responseStatus: status);
        }

        return IntegrationAdapterResult.Failure(
            "provider.rejected", $"Provider returned HTTP {status}.",
            retryable: false, responseStatus: status);
    }

    private static bool TryHeader(
        IReadOnlyDictionary<string, string> headers,
        string name,
        out string value)
    {
        foreach (var pair in headers)
        {
            if (string.Equals(pair.Key, name, StringComparison.OrdinalIgnoreCase))
            {
                value = pair.Value.Trim();
                return true;
            }
        }

        value = string.Empty;
        return false;
    }
}
