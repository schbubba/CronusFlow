using CronusFlow.Identity;
using CronusFlow.Platform;

namespace CronusFlow.App.Web;

/// <summary>OIDC provider settings for one hosted identity trust path.</summary>
public sealed class HostedOidcProviderOptions
{
    public string Plane { get; set; } = string.Empty;

    public string Authority { get; set; } = string.Empty;

    public string Issuer { get; set; } = string.Empty;

    public string ClientId { get; set; } = string.Empty;

    public string Audience { get; set; } = string.Empty;

    public string RedirectUri { get; set; } = string.Empty;

    public string[] AllowedCallbackOrigins { get; set; } = [];

    public string[] Scopes { get; set; } = [];

    internal HostedOidcProviderConfig ToConfig(string defaultPlane) => new(
        string.IsNullOrWhiteSpace(Plane) ? defaultPlane : Plane.Trim(),
        Authority ?? string.Empty,
        Issuer ?? string.Empty,
        ClientId ?? string.Empty,
        Audience ?? string.Empty,
        RedirectUri ?? string.Empty,
        AllowedCallbackOrigins ?? [],
        Scopes ?? []);
}

/// <summary>
/// Hosted identity route composition settings. Disabled by default so a
/// self-hosted server never composes hosted OIDC routes or the hosted database.
/// </summary>
public sealed class HostedIdentityOptions
{
    public bool Enabled { get; set; }

    public string DataDirectory { get; set; } = "hosted-data";

    public string SessionDatabasePath { get; set; } = "hosted-sessions.db";

    public HostedOidcProviderOptions? Customer { get; set; }

    public HostedOidcProviderOptions? Operator { get; set; }

    public HostedAuthProtectionOptions Protection { get; set; } = new();

    internal IOidcHttpTransport? OidcTransport { get; set; }

    internal IPlatformClock? Clock { get; set; }

    /// <summary>
    /// Optional organization-role resolver supplied by a composing host. When
    /// unset, the host falls back to its organization RBAC role store.
    /// </summary>
    public IHostedOrganizationRoleResolver? OrganizationRoleResolver { get; set; }

    internal HostedOidcProviderConfig ResolveCustomerConfig() =>
        (Customer ?? new HostedOidcProviderOptions()).ToConfig(IdentityPlanes.Customer);

    internal HostedOidcProviderConfig ResolveOperatorConfig() =>
        (Operator ?? new HostedOidcProviderOptions()).ToConfig(IdentityPlanes.Operator);

    public void Validate()
    {
        if (!Enabled)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(DataDirectory))
        {
            throw new InvalidOperationException("Hosted identity data directory is required.");
        }

        if (string.IsNullOrWhiteSpace(SessionDatabasePath))
        {
            throw new InvalidOperationException("Hosted identity session database path is required.");
        }

        if (Customer is null || Operator is null)
        {
            throw new InvalidOperationException(
                "Hosted identity requires both customer and operator OIDC provider settings.");
        }

        try
        {
            HostedIdentityTrustPaths.ValidatePair(
                ResolveCustomerConfig(),
                ResolveOperatorConfig());
            Protection.Validate();
        }
        catch (HostedIdentityException exception)
        {
            throw new InvalidOperationException(exception.Message, exception);
        }
    }
}
