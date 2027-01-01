using CronusFlow.App.Web.Settings;

namespace CronusFlow.App.Web.Webhooks;

/// <summary>Safe vault failure. Messages never contain secret values.</summary>
internal sealed class WebhooksVaultException : Exception
{
    public WebhooksVaultException(string message)
        : base(message)
    {
    }
}

internal sealed record WebhookSecretVaultStatus(
    bool SecretSet,
    bool Removed,
    bool RestartRequired,
    string? Warning);

/// <summary>
/// Host secret-vault boundary for platform webhooks. The host stores only a
/// canonical vault:// reference and proxies writes and status through the
/// runtime admin routes. Secret values never enter webhooks.db or API output.
/// </summary>
internal interface IWebhookSecretVault
{
    Task<WebhookSecretVaultStatus> GetStatusAsync(
        string kind,
        string organizationId,
        string webhookId,
        CancellationToken cancellationToken);

    Task<WebhookSecretVaultStatus> SetAsync(
        string kind,
        string organizationId,
        string webhookId,
        string secret,
        CancellationToken cancellationToken);

    Task<WebhookSecretVaultStatus> RemoveAsync(
        string kind,
        string organizationId,
        string webhookId,
        CancellationToken cancellationToken);

    Task<string?> ResolveAsync(
        string kind,
        string organizationId,
        string webhookId,
        CancellationToken cancellationToken);
}

internal sealed class RuntimeWebhookSecretVault : IWebhookSecretVault
{
    private readonly ProviderSettingsTransport _transport;

    public RuntimeWebhookSecretVault(ProviderSettingsTransport transport)
    {
        ArgumentNullException.ThrowIfNull(transport);
        _transport = transport;
    }

    public async Task<WebhookSecretVaultStatus> GetStatusAsync(
        string kind,
        string organizationId,
        string webhookId,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            var status = await _transport
                .GetWebhookSecretStatusAsync(kind, organizationId, webhookId, cancellationToken)
                .ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(status.Warning) || status.SecretSet is null)
            {
                throw new WebhooksVaultException("The credential vault is not available.");
            }

            return ToStatus(status);
        }
        catch (ProviderSettingsException exception)
        {
            throw MapFailure(exception, resolving: false);
        }
    }

    public async Task<WebhookSecretVaultStatus> SetAsync(
        string kind,
        string organizationId,
        string webhookId,
        string secret,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(secret);
        try
        {
            var status = await _transport
                .UpdateWebhookSecretAsync(
                    kind,
                    organizationId,
                    webhookId,
                    secret,
                    cancellationToken)
                .ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(status.Warning) || status.SecretSet != true)
            {
                throw new WebhooksVaultException("The credential vault is not available.");
            }

            return ToStatus(status);
        }
        catch (ProviderSettingsException exception)
        {
            throw MapFailure(exception, resolving: false);
        }
    }

    public async Task<WebhookSecretVaultStatus> RemoveAsync(
        string kind,
        string organizationId,
        string webhookId,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            var status = await _transport
                .UpdateWebhookSecretAsync(
                    kind,
                    organizationId,
                    webhookId,
                    secret: null,
                    cancellationToken)
                .ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(status.Warning))
            {
                throw new WebhooksVaultException("The credential vault is not available.");
            }

            return ToStatus(status);
        }
        catch (ProviderSettingsException exception)
        {
            throw MapFailure(exception, resolving: false);
        }
    }

    public async Task<string?> ResolveAsync(
        string kind,
        string organizationId,
        string webhookId,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            var resolved = await _transport
                .ResolveWebhookSecretAsync(kind, organizationId, webhookId, cancellationToken)
                .ConfigureAwait(false);
            if (string.IsNullOrEmpty(resolved.Secret))
            {
                throw new WebhooksVaultException("The credential vault has no webhook secret.");
            }

            return resolved.Secret;
        }
        catch (ProviderSettingsException exception) when (exception.StatusCode == 404)
        {
            return null;
        }
        catch (ProviderSettingsException exception)
        {
            throw MapFailure(exception, resolving: true);
        }
    }

    private static WebhookSecretVaultStatus ToStatus(
        InferencePlatform.Generated.Models.WebhookSecretStatusResponse status) =>
        new(
            status.SecretSet == true,
            status.Removed == true,
            status.RestartRequired == true,
            null);

    private static WebhooksVaultException MapFailure(
        ProviderSettingsException exception,
        bool resolving) =>
        exception.StatusCode switch
        {
            400 => new WebhooksVaultException("The credential vault reference is invalid."),
            404 when resolving => new WebhooksVaultException(
                "The credential vault has no webhook secret."),
            _ => new WebhooksVaultException("The credential vault is not available."),
        };
}

/// <summary>Fails closed when no runtime vault transport is configured.</summary>
internal sealed class UnavailableWebhookSecretVault : IWebhookSecretVault
{
    private static WebhooksVaultException Unavailable() =>
        new("The credential vault is not available.");

    public Task<WebhookSecretVaultStatus> GetStatusAsync(
        string kind,
        string organizationId,
        string webhookId,
        CancellationToken cancellationToken) => throw Unavailable();

    public Task<WebhookSecretVaultStatus> SetAsync(
        string kind,
        string organizationId,
        string webhookId,
        string secret,
        CancellationToken cancellationToken) => throw Unavailable();

    public Task<WebhookSecretVaultStatus> RemoveAsync(
        string kind,
        string organizationId,
        string webhookId,
        CancellationToken cancellationToken) => throw Unavailable();

    public Task<string?> ResolveAsync(
        string kind,
        string organizationId,
        string webhookId,
        CancellationToken cancellationToken) => throw Unavailable();
}
