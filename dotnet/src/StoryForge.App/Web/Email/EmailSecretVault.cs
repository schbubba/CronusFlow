using StoryForge.App.Web.Settings;

namespace StoryForge.App.Web.Email;

internal sealed class EmailVaultException(string message) : Exception(message);

internal sealed record EmailSecretVaultStatus(
    bool SecretSet,
    bool Removed,
    bool RestartRequired,
    string? Warning);

internal interface IEmailSecretVault
{
    Task<EmailSecretVaultStatus> GetStatusAsync(
        string organizationId,
        string connectionId,
        CancellationToken cancellationToken);

    Task<EmailSecretVaultStatus> SetAsync(
        string organizationId,
        string connectionId,
        string secret,
        CancellationToken cancellationToken);

    Task<EmailSecretVaultStatus> RemoveAsync(
        string organizationId,
        string connectionId,
        CancellationToken cancellationToken);

    Task<string?> ResolveAsync(
        string organizationId,
        string connectionId,
        CancellationToken cancellationToken);
}

internal sealed class RuntimeEmailSecretVault : IEmailSecretVault
{
    private readonly ProviderSettingsTransport _transport;

    public RuntimeEmailSecretVault(ProviderSettingsTransport transport)
    {
        ArgumentNullException.ThrowIfNull(transport);
        _transport = transport;
    }

    public async Task<EmailSecretVaultStatus> GetStatusAsync(
        string organizationId,
        string connectionId,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            var status = await _transport
                .GetEmailSecretStatusAsync(organizationId, connectionId, cancellationToken)
                .ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(status.Warning) || status.SecretSet is null)
            {
                throw new EmailVaultException("The credential vault is not available.");
            }

            return ToStatus(status);
        }
        catch (ProviderSettingsException exception)
        {
            throw MapFailure(exception, resolving: false);
        }
    }

    public async Task<EmailSecretVaultStatus> SetAsync(
        string organizationId,
        string connectionId,
        string secret,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(secret);
        try
        {
            var status = await _transport
                .UpdateEmailSecretAsync(organizationId, connectionId, secret, cancellationToken)
                .ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(status.Warning) || status.SecretSet != true)
            {
                throw new EmailVaultException("The credential vault is not available.");
            }

            return ToStatus(status);
        }
        catch (ProviderSettingsException exception)
        {
            throw MapFailure(exception, resolving: false);
        }
    }

    public async Task<EmailSecretVaultStatus> RemoveAsync(
        string organizationId,
        string connectionId,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            var status = await _transport
                .UpdateEmailSecretAsync(organizationId, connectionId, secret: null, cancellationToken)
                .ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(status.Warning))
            {
                throw new EmailVaultException("The credential vault is not available.");
            }

            return ToStatus(status);
        }
        catch (ProviderSettingsException exception)
        {
            throw MapFailure(exception, resolving: false);
        }
    }

    public async Task<string?> ResolveAsync(
        string organizationId,
        string connectionId,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            var resolved = await _transport
                .ResolveEmailSecretAsync(organizationId, connectionId, cancellationToken)
                .ConfigureAwait(false);
            return string.IsNullOrEmpty(resolved.Secret) ? null : resolved.Secret;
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

    private static EmailSecretVaultStatus ToStatus(
        InferencePlatform.Generated.Models.EmailSecretStatusResponse status) =>
        new(
            status.SecretSet == true,
            status.Removed == true,
            status.RestartRequired == true,
            null);

    private static EmailVaultException MapFailure(ProviderSettingsException exception, bool resolving) =>
        exception.StatusCode switch
        {
            400 => new EmailVaultException("The credential vault reference is invalid."),
            404 when resolving => new EmailVaultException("The credential vault has no email secret."),
            _ => new EmailVaultException("The credential vault is not available."),
        };
}

internal sealed class UnavailableEmailSecretVault : IEmailSecretVault
{
    private static EmailVaultException Unavailable() =>
        new("The credential vault is not available.");

    public Task<EmailSecretVaultStatus> GetStatusAsync(
        string organizationId, string connectionId, CancellationToken cancellationToken) =>
        throw Unavailable();

    public Task<EmailSecretVaultStatus> SetAsync(
        string organizationId, string connectionId, string secret, CancellationToken cancellationToken) =>
        throw Unavailable();

    public Task<EmailSecretVaultStatus> RemoveAsync(
        string organizationId, string connectionId, CancellationToken cancellationToken) =>
        throw Unavailable();

    public Task<string?> ResolveAsync(
        string organizationId, string connectionId, CancellationToken cancellationToken) =>
        throw Unavailable();
}
