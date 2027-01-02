namespace CronusFlow.Identity;

public interface IHostedSessionStore
{
    Task InitializeAsync(CancellationToken cancellationToken = default);

    Task<HostedSessionTokens> CreateAsync(
        CreateHostedSessionRequest request,
        CancellationToken cancellationToken = default);

    Task<HostedSessionRecord?> GetByTokenAsync(
        string sessionToken,
        CancellationToken cancellationToken = default);

    Task<HostedSessionTokens> RotateAsync(
        string sessionToken,
        CancellationToken cancellationToken = default);

    Task<bool> ValidateCsrfAsync(
        string sessionToken,
        string csrfToken,
        CancellationToken cancellationToken = default);

    Task<bool> RevokeAsync(
        string sessionToken,
        CancellationToken cancellationToken = default);

    Task<bool> RevokeByIdAsync(
        string sessionId,
        CancellationToken cancellationToken = default);

    Task<int> RevokeAllForPrincipalAsync(
        string plane,
        string userId,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<HostedSessionRecord>> ListActiveAsync(
        string plane,
        string userId,
        CancellationToken cancellationToken = default);
}

public static class HostedPrincipalTypes
{
    public const string CustomerUser = "customer_user";
    public const string PlatformOperator = "platform_operator";
    public const string ServiceIdentity = "service_identity";
    public const string Agent = "agent";
    public const string ApiToken = "api_token";
    public const string SupportSession = "support_session";
    public static readonly string[] All =
        [CustomerUser, PlatformOperator, ServiceIdentity, Agent, ApiToken, SupportSession];
}

public static class HostedRouteKinds
{
    public const string PlatformControlPlane = "platform_control_plane";
    public const string AccountMetadata = "account_metadata";
    public const string OrganizationData = "organization_data";
    public const string TokenManagement = "token_management";
    public const string SupportAccess = "support_access";
    public static readonly string[] All =
        [PlatformControlPlane, AccountMetadata, OrganizationData, TokenManagement, SupportAccess];
}

public sealed record HostedPrincipal
{
    public required string PrincipalId { get; init; }

    public required string PrincipalType { get; init; }

    public string? AccountId { get; init; }

    public string? OrganizationId { get; init; }

    public IReadOnlyList<string> AccountRoles { get; init; } = [];

    public IReadOnlyList<string> OrganizationRoles { get; init; } = [];

    public IReadOnlyList<string> PlatformRoles { get; init; } = [];

    public IReadOnlyList<string> Permissions { get; init; } = [];

    public IReadOnlyList<string> Scopes { get; init; } = [];

    public string? SupportGrantId { get; init; }

    public string? ServiceIdentityId { get; init; }

    public string? AgentId { get; init; }
}

public sealed record HostedAuthorizationDecision(
    bool Allowed,
    string? ErrorCode = null,
    string? Reason = null)
{
    public static HostedAuthorizationDecision Allow() => new(true);

    public static HostedAuthorizationDecision Deny(string errorCode, string reason) =>
        new(false, errorCode, reason);
}

public interface IHostedAuthorizationService
{
    HostedAuthorizationDecision Authorize(
        HostedPrincipal principal,
        string routeKind,
        string? targetAccountId = null,
        string? targetOrganizationId = null,
        string? requiredPermission = null);

    void Require(
        HostedPrincipal principal,
        string routeKind,
        string? targetAccountId = null,
        string? targetOrganizationId = null,
        string? requiredPermission = null);
}

public sealed record TenantResolutionRequest
{
    public required string AccountId { get; init; }

    public required string OrganizationId { get; init; }

    public required string PrincipalId { get; init; }

    public string? AccountMemberId { get; init; }

    public string? RequestId { get; init; }

    public string? JobId { get; init; }
}

public interface ITenantResolutionService
{
    Task<TenantContext> ResolveAsync(
        TenantResolutionRequest request,
        CancellationToken cancellationToken = default);
}

public sealed record TenantContext
{
    public required string OrganizationId { get; init; }

    public required string AccountId { get; init; }

    public required string PrincipalId { get; init; }

    public required string PrincipalType { get; init; }

    public string? AccountMemberId { get; init; }

    public required string RequestId { get; init; }

    public string? JobId { get; init; }

    public string? SupportGrantId { get; init; }
}

public static class TenantContextScope
{
    private static readonly AsyncLocal<TenantContext?> CurrentContext = new();

    public static TenantContext? Current => CurrentContext.Value;

    public static IDisposable Begin(TenantContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var previous = CurrentContext.Value;
        CurrentContext.Value = context;
        return new Scope(previous);
    }

    public static void Set(TenantContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        CurrentContext.Value = context;
    }

    public static void Clear() => CurrentContext.Value = null;

    private sealed class Scope(TenantContext? previous) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            CurrentContext.Value = previous;
        }
    }
}
