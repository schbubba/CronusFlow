using System.Net;
using System.Net.Http;
using System.Text.Json;
using StoryForge.Core.Webhooks;
using StoryForge.Operations;

namespace StoryForge.App.Web.Operations;

/// <summary>
/// Operations adapter over the shared host webhook destination policy. Saves
/// reject literal and obvious internal destinations plus private DNS answers;
/// dispatch re-checks every answer and the default socket connector validates
/// and pins the connected public address. Redirects are never followed.
/// </summary>
internal static class WebhookDestinationPolicy
{
    internal const string BlockedMessage = PublicWebhookPolicy.BlockedMessage;

    internal static async Task ValidateForSaveAsync(
        JsonElement? config,
        CancellationToken cancellationToken,
        Func<string, CancellationToken, Task<IReadOnlyList<IPAddress>>>? resolver = null)
    {
        if (!TryReadEndpointUrl(config, out var text))
        {
            return;
        }

        if (!PublicWebhookPolicy.TryParseOutboundEndpointUrl(text, out var uri, out var error))
        {
            throw new OperationsValidationException(error!);
        }

        try
        {
            await PublicWebhookPolicy.ValidateForSaveAsync(
                    uri!,
                    cancellationToken,
                    resolver ?? PublicWebhookPolicy.DefaultResolver)
                .ConfigureAwait(false);
        }
        catch (PublicWebhookBlockedException exception)
        {
            throw new OperationsValidationException(exception.Message);
        }
    }

    internal static Task<bool> IsAllowedForDispatchAsync(
        Uri endpointUrl,
        Func<string, CancellationToken, Task<IReadOnlyList<IPAddress>>> resolver,
        CancellationToken cancellationToken) =>
        PublicWebhookPolicy.IsAllowedForDispatchAsync(
            endpointUrl,
            resolver,
            cancellationToken);

    internal static async Task<Stream> ConnectPublicAsync(
        string host,
        int port,
        Func<string, CancellationToken, Task<IReadOnlyList<IPAddress>>> resolver,
        CancellationToken cancellationToken,
        Func<IPAddress, int, CancellationToken, Task<Stream>>? connector = null)
    {
        try
        {
            return await PublicWebhookPolicy.ConnectPublicAsync(
                    host,
                    port,
                    resolver,
                    cancellationToken,
                    connector)
                .ConfigureAwait(false);
        }
        catch (PublicWebhookBlockedException exception)
        {
            throw new WebhookDestinationBlockedException(exception.Message, exception.InnerException);
        }
    }

    internal static Task<IReadOnlyList<IPAddress>> DefaultResolver(
        string host,
        CancellationToken cancellationToken) =>
        PublicWebhookPolicy.DefaultResolver(host, cancellationToken);

    internal static bool IsLiteralHost(Uri uri) => PublicWebhookPolicy.IsLiteralHost(uri);

    internal static bool TryReadEndpointUrl(JsonElement? config, out string text)
    {
        text = string.Empty;
        if (config is null
            || config.Value.ValueKind != JsonValueKind.Object
            || !config.Value.TryGetProperty("endpointUrl", out var urlElement)
            || urlElement.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        text = urlElement.GetString() ?? string.Empty;
        return true;
    }
}

internal sealed class WebhookDestinationBlockedException : HttpRequestException
{
    public WebhookDestinationBlockedException()
        : base("The webhook destination is not a public address.")
    {
    }

    public WebhookDestinationBlockedException(string message)
        : base(message)
    {
    }

    public WebhookDestinationBlockedException(string message, Exception? innerException)
        : base(message, innerException)
    {
    }
}
