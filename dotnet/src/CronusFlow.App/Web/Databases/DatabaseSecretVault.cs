using CronusFlow.App.Web.Settings;

namespace CronusFlow.App.Web.Databases;

internal sealed class DatabaseVaultException : Exception
{
    public DatabaseVaultException(string message)
        : base(message)
    {
    }
}

internal sealed record DatabaseVaultStatus(
    bool SecretSet,
    bool Removed,
    bool RestartRequired,
    string? Warning);

/// <summary>
/// Host boundary for database passwords. Metadata stores only a canonical
/// vault://databases reference; values never enter databases.db or API output.
/// </summary>
internal interface IDatabaseSecretVault
{
    Task<DatabaseVaultStatus> GetStatusAsync(
        string organizationId,
        string connectionId,
        CancellationToken cancellationToken);

    Task<DatabaseVaultStatus> SetAsync(
        string organizationId,
        string connectionId,
        string secret,
        CancellationToken cancellationToken);

    Task<DatabaseVaultStatus> RemoveAsync(
        string organizationId,
        string connectionId,
        CancellationToken cancellationToken);

    Task<string?> ResolveAsync(
        string organizationId,
        string connectionId,
        CancellationToken cancellationToken);
}

internal sealed class RuntimeDatabaseSecretVault : IDatabaseSecretVault
{
    private readonly ProviderSettingsTransport _transport;

    public RuntimeDatabaseSecretVault(ProviderSettingsTransport transport)
    {
        ArgumentNullException.ThrowIfNull(transport);
        _transport = transport;
    }

    public async Task<DatabaseVaultStatus> GetStatusAsync(
        string organizationId,
        string connectionId,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            var status = await _transport
                .GetDatabaseSecretStatusAsync(organizationId, connectionId, cancellationToken)
                .ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(status.Warning) || status.SecretSet is null)
            {
                throw new DatabaseVaultException("The credential vault is not available.");
            }

            return ToStatus(status);
        }
        catch (ProviderSettingsException exception)
        {
            throw MapFailure(exception);
        }
    }

    public async Task<DatabaseVaultStatus> SetAsync(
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
                .UpdateDatabaseSecretAsync(organizationId, connectionId, secret, cancellationToken)
                .ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(status.Warning) || status.SecretSet != true)
            {
                throw new DatabaseVaultException("The credential vault is not available.");
            }

            return ToStatus(status);
        }
        catch (ProviderSettingsException exception)
        {
            throw MapFailure(exception);
        }
    }

    public async Task<DatabaseVaultStatus> RemoveAsync(
        string organizationId,
        string connectionId,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            var status = await _transport
                .UpdateDatabaseSecretAsync(organizationId, connectionId, null, cancellationToken)
                .ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(status.Warning))
            {
                throw new DatabaseVaultException("The credential vault is not available.");
            }

            return ToStatus(status);
        }
        catch (ProviderSettingsException exception)
        {
            throw MapFailure(exception);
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
                .ResolveDatabaseSecretAsync(organizationId, connectionId, cancellationToken)
                .ConfigureAwait(false);
            if (string.IsNullOrEmpty(resolved.Secret))
            {
                throw new DatabaseVaultException("The credential vault has no database secret.");
            }

            return resolved.Secret;
        }
        catch (ProviderSettingsException exception) when (exception.StatusCode == 404)
        {
            return null;
        }
        catch (ProviderSettingsException exception)
        {
            throw MapFailure(exception);
        }
    }

    private static DatabaseVaultStatus ToStatus(
        InferencePlatform.Generated.Models.DatabaseSecretStatusResponse status) =>
        new(
            status.SecretSet == true,
            status.Removed == true,
            status.RestartRequired == true,
            null);

    private static DatabaseVaultException MapFailure(ProviderSettingsException exception) =>
        exception.StatusCode switch
        {
            400 => new DatabaseVaultException("The credential vault reference is invalid."),
            _ => new DatabaseVaultException("The credential vault is not available."),
        };
}

internal sealed class UnavailableDatabaseSecretVault : IDatabaseSecretVault
{
    private static DatabaseVaultException Unavailable() =>
        new("The credential vault is not available.");

    public Task<DatabaseVaultStatus> GetStatusAsync(
        string organizationId,
        string connectionId,
        CancellationToken cancellationToken) => throw Unavailable();

    public Task<DatabaseVaultStatus> SetAsync(
        string organizationId,
        string connectionId,
        string secret,
        CancellationToken cancellationToken) => throw Unavailable();

    public Task<DatabaseVaultStatus> RemoveAsync(
        string organizationId,
        string connectionId,
        CancellationToken cancellationToken) => throw Unavailable();

    public Task<string?> ResolveAsync(
        string organizationId,
        string connectionId,
        CancellationToken cancellationToken) => throw Unavailable();
}
