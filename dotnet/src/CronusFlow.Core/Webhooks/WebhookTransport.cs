using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace CronusFlow.Core.Webhooks;

/// <summary>Raised when a webhook destination is blocked by the public-address policy.</summary>
public sealed class PublicWebhookBlockedException : HttpRequestException
{
    public PublicWebhookBlockedException()
        : base("The webhook destination is not a public address.")
    {
    }

    public PublicWebhookBlockedException(string message)
        : base(message)
    {
    }

    public PublicWebhookBlockedException(string message, Exception? innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>
/// One host egress policy for webhook destinations. Operations adapters and
/// platform webhook delivery both use these checks; the IP ranges, host-name
/// rules and DNS pinning are never copied into a feature module.
/// </summary>
public static class PublicWebhookPolicy
{
    public const string BlockedMessage =
        "endpointUrl must resolve to a public address.";

    public const int MaxOutboundUrlLength = 1024;

    public static bool TryParseOutboundEndpointUrl(
        string? text,
        out Uri? uri,
        out string? error)
    {
        uri = null;
        error = null;
        if (string.IsNullOrWhiteSpace(text)
            || text.Length > MaxOutboundUrlLength
            || !Uri.TryCreate(text, UriKind.Absolute, out var parsed)
            || !parsed.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase)
            || !string.IsNullOrEmpty(parsed.UserInfo)
            || !string.IsNullOrEmpty(parsed.Fragment))
        {
            error = "endpointUrl must be an absolute https URL without credentials, fragment or more than 1024 characters.";
            return false;
        }

        var host = parsed.IdnHost.TrimEnd('.');
        if (string.IsNullOrWhiteSpace(host))
        {
            error = "endpointUrl must include a host.";
            return false;
        }

        if (IPAddress.TryParse(host.Trim('[', ']'), out var address))
        {
            if (!IsPublicAddress(address))
            {
                error = BlockedMessage;
                return false;
            }
        }
        else if (!IsPublicHostName(host))
        {
            error = "endpointUrl must use a public host name.";
            return false;
        }

        uri = parsed;
        return true;
    }

    public static bool IsPublicHostName(string? host)
    {
        var value = (host ?? string.Empty).Trim().TrimEnd('.').ToLowerInvariant();
        if (value.Length == 0 || !value.Contains('.'))
        {
            return false;
        }

        if (value == "localhost"
            || value == "metadata"
            || value.StartsWith("metadata.", StringComparison.Ordinal)
            || value.EndsWith(".localhost", StringComparison.Ordinal)
            || value.EndsWith(".local", StringComparison.Ordinal)
            || value.EndsWith(".internal", StringComparison.Ordinal)
            || value.EndsWith(".home.arpa", StringComparison.Ordinal)
            || value.EndsWith(".lan", StringComparison.Ordinal)
            || value.EndsWith(".home", StringComparison.Ordinal)
            || value.EndsWith(".corp", StringComparison.Ordinal)
            || value.EndsWith(".intranet", StringComparison.Ordinal)
            || value.EndsWith(".localdomain", StringComparison.Ordinal))
        {
            return false;
        }

        return true;
    }

    public static bool IsPublicAddress(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            var bytes = address.GetAddressBytes();
            if (bytes[0] == 0
                || bytes[0] == 10
                || bytes[0] == 127
                || bytes[0] >= 224
                || (bytes[0] == 100 && bytes[1] is >= 64 and <= 127)
                || (bytes[0] == 169 && bytes[1] == 254)
                || (bytes[0] == 172 && bytes[1] is >= 16 and <= 31)
                || (bytes[0] == 192 && bytes[1] == 168)
                || (bytes[0] == 192 && bytes[1] == 0 && bytes[2] is 0 or 2)
                || (bytes[0] == 192 && bytes[1] == 31 && bytes[2] == 196)
                || (bytes[0] == 192 && bytes[1] == 52 && bytes[2] == 193)
                || (bytes[0] == 192 && bytes[1] == 88 && bytes[2] == 99)
                || (bytes[0] == 192 && bytes[1] == 175 && bytes[2] == 48)
                || (bytes[0] == 198 && bytes[1] is 18 or 19 or 51)
                || (bytes[0] == 203 && bytes[1] == 0 && bytes[2] == 113))
            {
                return false;
            }

            return true;
        }

        if (address.AddressFamily != AddressFamily.InterNetworkV6)
        {
            return false;
        }

        if (IPAddress.IsLoopback(address) || address.Equals(IPAddress.IPv6Any))
        {
            return false;
        }

        var v6 = address.GetAddressBytes();
        var firstTwelveZero = true;
        for (var index = 0; index < 12; index++)
        {
            if (v6[index] != 0)
            {
                firstTwelveZero = false;
                break;
            }
        }

        if (firstTwelveZero || (v6[0] & 0xe0) != 0x20)
        {
            return false;
        }

        // Reject documentation, IETF special-purpose 2001::/23 (Teredo,
        // benchmarking, ORCHID and similar) and 6to4 prefixes.
        if ((v6[0] == 0x20 && v6[1] == 0x01 && v6[2] == 0x0d && v6[3] == 0xb8)
            || (v6[0] == 0x20 && v6[1] == 0x01 && v6[2] <= 0x01)
            || (v6[0] == 0x20 && v6[1] == 0x02))
        {
            return false;
        }

        return true;
    }

    /// <summary>
    /// Saves reject literal internal destinations and private DNS answers when
    /// DNS is available. Dispatch re-checks every answer and pins the socket.
    /// </summary>
    public static async Task ValidateForSaveAsync(
        Uri endpointUrl,
        CancellationToken cancellationToken,
        Func<string, CancellationToken, Task<IReadOnlyList<IPAddress>>>? resolver = null)
    {
        ArgumentNullException.ThrowIfNull(endpointUrl);
        if (IsLiteralHost(endpointUrl))
        {
            return;
        }

        var addresses = await TryResolveAsync(
                endpointUrl.IdnHost.TrimEnd('.'),
                resolver ?? DefaultResolver,
                cancellationToken)
            .ConfigureAwait(false);
        if (addresses is null)
        {
            // The host may be created before DNS is available. Dispatch fails
            // closed and re-checks every answer before any request is sent.
            return;
        }

        if (!AllPublic(addresses))
        {
            throw new PublicWebhookBlockedException(BlockedMessage);
        }
    }

    public static async Task<bool> IsAllowedForDispatchAsync(
        Uri endpointUrl,
        Func<string, CancellationToken, Task<IReadOnlyList<IPAddress>>> resolver,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(endpointUrl);
        ArgumentNullException.ThrowIfNull(resolver);
        if (!TryParseOutboundEndpointUrl(
                endpointUrl.AbsoluteUri,
                out var parsed,
                out _))
        {
            return false;
        }

        if (IsLiteralHost(parsed!))
        {
            return true;
        }

        var addresses = await TryResolveAsync(
                parsed!.IdnHost.TrimEnd('.'),
                resolver,
                cancellationToken)
            .ConfigureAwait(false);
        return addresses is not null && AllPublic(addresses);
    }

    public static async Task<Stream> ConnectPublicAsync(
        string host,
        int port,
        Func<string, CancellationToken, Task<IReadOnlyList<IPAddress>>> resolver,
        CancellationToken cancellationToken,
        Func<IPAddress, int, CancellationToken, Task<Stream>>? connector = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(host);
        ArgumentNullException.ThrowIfNull(resolver);
        IReadOnlyList<IPAddress> addresses;
        if (IPAddress.TryParse(host.Trim('[', ']'), out var literal))
        {
            addresses = [literal];
        }
        else
        {
            addresses = await TryResolveAsync(
                    host.TrimEnd('.'),
                    resolver,
                    cancellationToken)
                .ConfigureAwait(false)
                ?? throw new PublicWebhookBlockedException(
                    "The webhook destination could not be resolved.");
        }

        if (!AllPublic(addresses))
        {
            throw new PublicWebhookBlockedException();
        }

        var connect = connector ?? ConnectSocketAsync;
        Exception? lastFailure = null;
        foreach (var address in addresses)
        {
            try
            {
                return await connect(address, port, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is SocketException or IOException)
            {
                lastFailure = exception;
            }
        }

        throw new PublicWebhookBlockedException(
            "The webhook destination could not be connected.",
            lastFailure);
    }

    public static async Task<IReadOnlyList<IPAddress>> DefaultResolver(
        string host,
        CancellationToken cancellationToken) =>
        await Dns.GetHostAddressesAsync(host, cancellationToken).ConfigureAwait(false);

    public static bool IsLiteralHost(Uri uri)
    {
        ArgumentNullException.ThrowIfNull(uri);
        return IPAddress.TryParse(uri.IdnHost.TrimEnd('.').Trim('[', ']'), out _);
    }

    private static async Task<Stream> ConnectSocketAsync(
        IPAddress address,
        int port,
        CancellationToken cancellationToken)
    {
        var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp)
        {
            NoDelay = true,
        };
        try
        {
            await socket.ConnectAsync(new IPEndPoint(address, port), cancellationToken)
                .ConfigureAwait(false);
        }
        catch
        {
            socket.Dispose();
            throw;
        }

        return new NetworkStream(socket, ownsSocket: true);
    }

    private static async Task<IReadOnlyList<IPAddress>?> TryResolveAsync(
        string host,
        Func<string, CancellationToken, Task<IReadOnlyList<IPAddress>>> resolver,
        CancellationToken cancellationToken)
    {
        try
        {
            return await resolver(host, cancellationToken).ConfigureAwait(false);
        }
        catch (SocketException)
        {
            return null;
        }
    }

    private static bool AllPublic(IReadOnlyList<IPAddress> addresses) =>
        addresses.Count > 0 && addresses.All(IsPublicAddress);
}

/// <summary>Shared HMAC-SHA256 helpers for signed CronusFlow webhooks.</summary>
public static class WebhookSigning
{
    public static string ComputeSignature(string secret, string timestamp, string payload)
    {
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(secret ?? string.Empty));
        return Convert.ToHexString(
                hmac.ComputeHash(Encoding.UTF8.GetBytes($"{timestamp}.{payload}")))
            .ToLowerInvariant();
    }

    public static string SignatureHeader(string secret, string timestamp, string payload) =>
        $"sha256={ComputeSignature(secret, timestamp, payload)}";

    public static bool VerifySignature(
        string secret,
        string timestamp,
        string payload,
        string? signatureHeader)
    {
        if (string.IsNullOrWhiteSpace(signatureHeader))
        {
            return false;
        }

        var provided = signatureHeader.Trim();
        if (provided.StartsWith("sha256=", StringComparison.OrdinalIgnoreCase))
        {
            provided = provided["sha256=".Length..];
        }

        provided = provided.ToLowerInvariant();
        var expected = ComputeSignature(secret, timestamp, payload);
        return CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(provided),
            Encoding.UTF8.GetBytes(expected));
    }
}

public sealed record WebhookSignedPostRequest(
    Uri TargetUrl,
    string PayloadJson,
    string Timestamp,
    string Secret,
    string? IdempotencyKey,
    IReadOnlyDictionary<string, string>? Headers,
    TimeSpan Timeout,
    IReadOnlyList<string>? CaptureResponseHeaders = null);

public sealed record WebhookSignedPostResult(
    bool RequestSent,
    bool Blocked,
    bool Redirected,
    bool TimedOut,
    bool TransportFailed,
    int? StatusCode,
    IReadOnlyDictionary<string, string> ResponseHeaders,
    bool Cancelled = false);

/// <summary>
/// Bounded signed HTTP POST transport. It refuses redirects, pins the connected
/// public socket, stores only the status and explicitly requested safe response
/// headers, and never reads or keeps the response body.
/// </summary>
public static class WebhookHttpTransport
{
    public static SocketsHttpHandler CreatePinnedHandler(
        Func<string, CancellationToken, Task<IReadOnlyList<IPAddress>>> resolver)
    {
        ArgumentNullException.ThrowIfNull(resolver);
        return new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            ConnectCallback = (context, cancellationToken) =>
                new ValueTask<Stream>(PublicWebhookPolicy.ConnectPublicAsync(
                    context.DnsEndPoint.Host,
                    context.DnsEndPoint.Port,
                    resolver,
                    cancellationToken)),
        };
    }

    public static HttpClient CreatePinnedClient(
        Func<string, CancellationToken, Task<IReadOnlyList<IPAddress>>> resolver) =>
        new(CreatePinnedHandler(resolver));

    public static async Task<WebhookSignedPostResult> SendSignedPostAsync(
        HttpClient http,
        WebhookSignedPostRequest request,
        Func<string, CancellationToken, Task<IReadOnlyList<IPAddress>>> resolver,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(resolver);
        var empty = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(request.Timeout);
        var sent = false;
        try
        {
            if (!await PublicWebhookPolicy.IsAllowedForDispatchAsync(
                    request.TargetUrl,
                    resolver,
                    timeout.Token)
                .ConfigureAwait(false))
            {
                return new WebhookSignedPostResult(
                    RequestSent: false,
                    Blocked: true,
                    Redirected: false,
                    TimedOut: false,
                    TransportFailed: false,
                    StatusCode: null,
                    ResponseHeaders: empty);
            }

            using var message = new HttpRequestMessage(HttpMethod.Post, request.TargetUrl)
            {
                Content = new StringContent(request.PayloadJson, Encoding.UTF8, "application/json"),
            };
            if (request.Headers is not null)
            {
                foreach (var pair in request.Headers)
                {
                    message.Headers.TryAddWithoutValidation(pair.Key, pair.Value);
                }
            }

            if (!string.IsNullOrWhiteSpace(request.IdempotencyKey))
            {
                message.Headers.TryAddWithoutValidation("Idempotency-Key", request.IdempotencyKey);
            }

            message.Headers.TryAddWithoutValidation("X-StoryForge-Timestamp", request.Timestamp);
            message.Headers.TryAddWithoutValidation(
                "X-StoryForge-Signature",
                WebhookSigning.SignatureHeader(
                    request.Secret,
                    request.Timestamp,
                    request.PayloadJson));
            sent = true;
            using var response = await http.SendAsync(
                    message,
                    HttpCompletionOption.ResponseHeadersRead,
                    timeout.Token)
                .ConfigureAwait(false);
            var status = (int)response.StatusCode;
            var captured = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (request.CaptureResponseHeaders is not null)
            {
                foreach (var name in request.CaptureResponseHeaders)
                {
                    if (!response.Headers.TryGetValues(name, out var values))
                    {
                        continue;
                    }

                    var value = values.FirstOrDefault()?.Trim();
                    if (!string.IsNullOrEmpty(value)
                        && value.Length <= 512
                        && !value.Any(char.IsControl))
                    {
                        captured[name] = value;
                    }
                }
            }

            return new WebhookSignedPostResult(
                RequestSent: true,
                Blocked: false,
                Redirected: status is >= 300 and < 400,
                TimedOut: false,
                TransportFailed: false,
                StatusCode: status,
                ResponseHeaders: captured);
        }
        catch (PublicWebhookBlockedException)
        {
            return new WebhookSignedPostResult(
                RequestSent: sent,
                Blocked: true,
                Redirected: false,
                TimedOut: false,
                TransportFailed: false,
                StatusCode: null,
                ResponseHeaders: empty);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new WebhookSignedPostResult(
                RequestSent: sent,
                Blocked: false,
                Redirected: false,
                TimedOut: true,
                TransportFailed: false,
                StatusCode: null,
                ResponseHeaders: empty);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return new WebhookSignedPostResult(
                RequestSent: sent,
                Blocked: false,
                Redirected: false,
                TimedOut: false,
                TransportFailed: false,
                StatusCode: null,
                ResponseHeaders: empty,
                Cancelled: true);
        }
        catch (HttpRequestException exception)
        {
            // Name resolution, connection and TLS errors happen before HTTP
            // request bytes are sent. Keep them retryable for platform webhooks
            // while all later failures stay ambiguous/unknown.
            var preSend = exception.HttpRequestError is
                HttpRequestError.NameResolutionError
                or HttpRequestError.ConnectionError
                or HttpRequestError.SecureConnectionError
                or HttpRequestError.ProxyTunnelError;
            return new WebhookSignedPostResult(
                RequestSent: preSend ? false : sent,
                Blocked: false,
                Redirected: false,
                TimedOut: false,
                TransportFailed: true,
                StatusCode: null,
                ResponseHeaders: empty);
        }
    }
}
