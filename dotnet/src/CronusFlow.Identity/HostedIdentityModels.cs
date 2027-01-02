using System.Security.Cryptography;
using System.Text;

namespace CronusFlow.Identity;

public static class IdentityPlanes
{
    public const string Customer = "customer";
    public const string Operator = "operator";
    public static readonly string[] All = [Customer, Operator];
}

public static class HostedIdentityErrorCodes
{
    public const string InvalidConfiguration = "invalid_configuration";
    public const string TrustPathConflict = "trust_path_conflict";
    public const string InvalidState = "invalid_state";
    public const string CallbackOriginDenied = "callback_origin_denied";
    public const string PkceFailed = "pkce_failed";
    public const string NonceMismatch = "nonce_mismatch";
    public const string IssuerMismatch = "issuer_mismatch";
    public const string AudienceMismatch = "audience_mismatch";
    public const string TokenExpired = "token_expired";
    public const string EmailUnverified = "email_unverified";
    public const string MfaRequired = "mfa_required";
    public const string UnknownRole = "unknown_role";
    public const string SessionInvalid = "session_invalid";
    public const string SessionExpired = "session_expired";
    public const string SessionRevoked = "session_revoked";
    public const string CsrfInvalid = "csrf_invalid";
    public const string InvitationInvalid = "invitation_invalid";
    public const string InvitationExpired = "invitation_expired";
    public const string InvitationEmailMismatch = "invitation_email_mismatch";
    public const string TenantNotFound = "tenant_not_found";
    public const string TenantForbidden = "tenant_forbidden";
    public const string AccountSuspended = "account_suspended";
    public const string OrganizationDisabled = "organization_disabled";
    public const string CredentialInvalid = "credential_invalid";
    public const string CredentialExpired = "credential_expired";
    public const string CredentialRevoked = "credential_revoked";
    public const string ControlPlaneForbidden = "control_plane_forbidden";
    public const string CrossTenantDenied = "cross_tenant_denied";
    public const string SupportGrantRequired = "support_grant_required";
    public const string SupportGrantInvalid = "support_grant_invalid";
    public const string SupportSessionExpired = "support_session_expired";
    public const string SupportSessionRevoked = "support_session_revoked";
    public const string ApprovalDenied = "approval_denied";
    public const string RateLimited = "rate_limited";
    public const string IdpUnavailable = "idp_unavailable";
}

public sealed class HostedIdentityException : Exception
{
    public HostedIdentityException(string code, int statusCode, string message)
        : base(message)
    {
        Code = code;
        StatusCode = statusCode;
    }

    public string Code { get; }

    public int StatusCode { get; }
}

public sealed record HostedOidcProviderConfig(
    string Plane,
    string Authority,
    string Issuer,
    string ClientId,
    string Audience,
    string RedirectUri,
    IReadOnlyList<string> AllowedCallbackOrigins,
    IReadOnlyList<string> Scopes)
{
    public void Validate()
    {
        if (!IdentityPlanes.All.Contains(Plane, StringComparer.Ordinal))
        {
            throw new HostedIdentityException(
                HostedIdentityErrorCodes.InvalidConfiguration,
                500,
                "The OIDC identity plane must be customer or operator.");
        }

        if (!IsAbsoluteEndpoint(Authority) || !IsAbsoluteEndpoint(Issuer))
        {
            throw new HostedIdentityException(
                HostedIdentityErrorCodes.InvalidConfiguration,
                500,
                "The OIDC authority and issuer must be absolute URLs.");
        }

        if (string.IsNullOrWhiteSpace(ClientId)
            || string.IsNullOrWhiteSpace(Audience)
            || string.IsNullOrWhiteSpace(RedirectUri)
            || AllowedCallbackOrigins is null
            || AllowedCallbackOrigins.Count == 0
            || Scopes is null
            || Scopes.Count == 0)
        {
            throw new HostedIdentityException(
                HostedIdentityErrorCodes.InvalidConfiguration,
                500,
                "The OIDC client, audience, redirect URI, callback origins and scopes are required.");
        }

        if (!Uri.TryCreate(RedirectUri, UriKind.Absolute, out var redirect)
            || !IsSecureEndpoint(redirect))
        {
            throw new HostedIdentityException(
                HostedIdentityErrorCodes.InvalidConfiguration,
                500,
                "The OIDC redirect URI must be an absolute HTTP or HTTPS URI.");
        }

        var redirectOrigin = redirect.GetLeftPart(UriPartial.Authority);
        if (!AllowedCallbackOrigins.Any(origin =>
                string.Equals(origin, redirectOrigin, StringComparison.OrdinalIgnoreCase)))
        {
            throw new HostedIdentityException(
                HostedIdentityErrorCodes.InvalidConfiguration,
                500,
                "The OIDC redirect URI origin must be in the callback allowlist.");
        }
    }

    private static bool IsAbsoluteEndpoint(string value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri)
        && IsSecureEndpoint(uri);

    internal static bool IsSecureEndpoint(Uri uri) =>
        uri.Scheme == Uri.UriSchemeHttps
        || (uri.Scheme == Uri.UriSchemeHttp && IsLoopbackHost(uri.Host));

    private static bool IsLoopbackHost(string host) =>
        host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
        || host.Equals("127.0.0.1", StringComparison.Ordinal)
        || host.Equals("::1", StringComparison.Ordinal)
        || host.Equals("[::1]", StringComparison.Ordinal);
}

public sealed record HostedSessionRecord
{
    public required string SessionId { get; init; }

    public required string Plane { get; init; }

    public required string Issuer { get; init; }

    public required string Subject { get; init; }

    public required string UserId { get; init; }

    public required string Email { get; init; }

    public required bool EmailVerified { get; init; }

    public required string DisplayName { get; init; }

    public required bool MfaVerified { get; init; }

    public DateTimeOffset? AuthTime { get; init; }

    public required DateTimeOffset CreatedAt { get; init; }

    public required DateTimeOffset ExpiresAt { get; init; }

    public required DateTimeOffset LastRotatedAt { get; init; }

    public DateTimeOffset? RevokedAt { get; init; }

    public int RotationCount { get; init; }
}

public sealed record HostedSessionTokens(
    string SessionToken,
    string CsrfToken,
    HostedSessionRecord Session);

public sealed record CreateHostedSessionRequest
{
    public required string Plane { get; init; }

    public required string Issuer { get; init; }

    public required string Subject { get; init; }

    public required string UserId { get; init; }

    public required string Email { get; init; }

    public required bool EmailVerified { get; init; }

    public required string DisplayName { get; init; }

    public required bool MfaVerified { get; init; }

    public DateTimeOffset? AuthTime { get; init; }

    public TimeSpan? Lifetime { get; init; }
}

public sealed record HostedOidcIdentity
{
    public required string Plane { get; init; }

    public required string Issuer { get; init; }

    public required string Subject { get; init; }

    public required string Email { get; init; }

    public required bool EmailVerified { get; init; }

    public required string DisplayName { get; init; }

    public required bool MfaVerified { get; init; }

    public DateTimeOffset? AuthTime { get; init; }

    public DateTimeOffset? ExpiresAt { get; init; }

    public IReadOnlyList<string> Roles { get; init; } = [];
}

public static class HostedUserIds
{
    public static string Derive(string issuer, string subject)
    {
        var normalized = $"{issuer.Trim()}\n{subject.Trim()}";
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(normalized));
        return $"user_{Convert.ToHexString(bytes).ToLowerInvariant()[..32]}";
    }
}

public static class HostedAccountRoleNames
{
    public const string AccountOwner = "account_owner";
    public const string AccountAdmin = "account_admin";
    public const string AccountBilling = "account_billing";
    public const string AccountMember = "account_member";
    public static readonly string[] All =
        [AccountOwner, AccountAdmin, AccountBilling, AccountMember];
}

public sealed record HostedMeIdentity(
    string Issuer,
    string Subject,
    string Email,
    bool EmailVerified,
    bool MfaVerified,
    bool SessionMfaVerified,
    DateTimeOffset? AuthTime);

public sealed record HostedMeOrganization(
    string OrganizationId,
    string Name,
    string? Description,
    string OwnerUserId,
    string? Status,
    string? ParentOrganizationId,
    bool IsActive,
    IReadOnlyList<string> Roles);

public sealed record HostedMeMembership(
    string AccountId,
    string AccountDisplayName,
    string MemberId,
    string Status,
    IReadOnlyList<string> Roles,
    IReadOnlyList<HostedMeOrganization> Organizations);

public sealed record HostedMeResponse(
    string Mode,
    string Actor,
    IReadOnlyList<string> Scopes,
    string Kind,
    string UserId,
    string DisplayName,
    string? PrincipalType = null,
    string? ServiceIdentityId = null,
    string? AgentId = null,
    string? DelegatedByUserId = null,
    string? ActiveOrganizationId = null,
    IReadOnlyList<string>? Permissions = null,
    IReadOnlyList<HostedMeOrganization>? Organizations = null,
    IReadOnlyList<HostedMeMembership>? AccountMemberships = null,
    HostedMeIdentity? HostedIdentity = null,
    IReadOnlyList<string>? PlatformRoles = null);

public interface IHostedMembershipQuery
{
    Task<IReadOnlyList<HostedMeMembership>> ListForUserAsync(
        string userId,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Optional hosted organization-role projection. Returns the active
/// organization RBAC roles for a hosted user in one account/organization.
/// The host supplies this when organization roles are projected separately
/// from account membership.
/// </summary>
public interface IHostedOrganizationRoleResolver
{
    Task<IReadOnlyList<string>> GetRolesAsync(
        string userId,
        string accountId,
        string organizationId,
        CancellationToken cancellationToken = default);
}
