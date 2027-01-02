using CronusFlow.Platform;

namespace CronusFlow.Identity;

public sealed record HostedMfaRouteRule(
    string RouteKind,
    string? RequiredPermission,
    string Description);

public sealed class HostedMfaPolicy
{
    private static readonly HashSet<string> PrivilegedCustomerRoles = new(
        [
            HostedAccountRoleNames.AccountOwner,
            HostedAccountRoleNames.AccountAdmin,
            "owner",
            "administrator",
            PlatformRoles.PlatformOwner,
            PlatformRoles.PlatformAdmin,
            PlatformRoles.PlatformSupport,
            PlatformRoles.PlatformBilling,
            PlatformRoles.PlatformReadonly,
        ],
        StringComparer.Ordinal);

    private static readonly HashSet<string> PrivilegedPermissions = new(
        [
            "organization.members.manage",
            "organization.ownership.transfer",
            "organization.remove",
            "organization.update",
            "organization.service_identities.manage",
            "organization.agents.manage",
            "workforce.manage",
            "governance.manage",
            "organization.template.manage",
            "approval.review",
        ],
        StringComparer.Ordinal);

    private readonly IPlatformClock _clock;

    public HostedMfaPolicy(IPlatformClock clock, TimeSpan? maxMfaAge = null)
    {
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        MaxMfaAge = maxMfaAge ?? TimeSpan.FromHours(8);
        if (MaxMfaAge <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(maxMfaAge));
        }
    }

    public TimeSpan MaxMfaAge { get; }

    public static IReadOnlyList<HostedMfaRouteRule> RouteCoverage { get; } =
    [
        new(HostedRouteKinds.PlatformControlPlane, null, "Every hosted platform control-plane route requires operator MFA."),
        new(HostedRouteKinds.TokenManagement, null, "Hosted service identity and API token management requires MFA."),
        new(HostedRouteKinds.SupportAccess, null, "Hosted support-access routes require MFA."),
        new(HostedRouteKinds.AccountMetadata, "organization.members.manage", "Account membership management requires MFA."),
        new(HostedRouteKinds.AccountMetadata, "organization.ownership.transfer", "Account ownership transfer requires MFA."),
        new(HostedRouteKinds.AccountMetadata, "organization.remove", "Account removal requires MFA."),
        new(HostedRouteKinds.OrganizationData, "organization.update", "Organization updates require MFA."),
        new(HostedRouteKinds.OrganizationData, "organization.members.manage", "Organization membership changes require MFA."),
        new(HostedRouteKinds.OrganizationData, "organization.service_identities.manage", "Service identity management requires MFA."),
        new(HostedRouteKinds.OrganizationData, "organization.agents.manage", "Agent management requires MFA."),
        new(HostedRouteKinds.OrganizationData, "workforce.manage", "Human-only workforce management requires MFA."),
        new(HostedRouteKinds.OrganizationData, "governance.manage", "Human-only governance management requires MFA."),
        new(HostedRouteKinds.OrganizationData, "organization.template.manage", "Human-only template management requires MFA."),
        new(HostedRouteKinds.OrganizationData, "approval.review", "Approval review requires MFA."),
    ];

    public bool RequiresMfaForRoles(IEnumerable<string>? roles) =>
        roles is not null && roles.Any(role => PrivilegedCustomerRoles.Contains(role));

    public bool RequiresMfaForRoute(string routeKind, string? requiredPermission = null) =>
        RouteCoverage.Any(rule =>
            string.Equals(rule.RouteKind, routeKind, StringComparison.Ordinal)
            && (rule.RequiredPermission is null
                || string.Equals(rule.RequiredPermission, requiredPermission, StringComparison.Ordinal)));

    public bool HasFreshMfa(bool mfaVerified, DateTimeOffset? authTime)
    {
        if (!mfaVerified || authTime is null)
        {
            return false;
        }

        var now = _clock.UtcNow;
        if (authTime.Value > now.AddMinutes(2))
        {
            return false;
        }

        return now - authTime.Value <= MaxMfaAge;
    }

    public void RequireMfaForIdentity(HostedOidcIdentity identity)
    {
        ArgumentNullException.ThrowIfNull(identity);
        if (!HasFreshMfa(identity.MfaVerified, identity.AuthTime))
        {
            throw new HostedIdentityException(
                HostedIdentityErrorCodes.MfaRequired,
                403,
                "A verified, current MFA sign-in is required.");
        }
    }

    public void RequireFreshMfa(bool mfaVerified, DateTimeOffset? authTime)
    {
        if (!HasFreshMfa(mfaVerified, authTime))
        {
            throw new HostedIdentityException(
                HostedIdentityErrorCodes.MfaRequired,
                403,
                "A verified, current MFA sign-in is required.");
        }
    }

    public void RequireMfa(
        HostedSessionRecord session,
        IEnumerable<string>? roles = null,
        string? routeKind = null,
        string? requiredPermission = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        var now = _clock.UtcNow;
        if (session.RevokedAt is not null)
        {
            throw new HostedIdentityException(
                HostedIdentityErrorCodes.SessionRevoked,
                401,
                "The hosted session has been revoked.");
        }

        if (session.ExpiresAt <= now)
        {
            throw new HostedIdentityException(
                HostedIdentityErrorCodes.SessionExpired,
                401,
                "The hosted session has expired.");
        }

        var required = string.Equals(session.Plane, IdentityPlanes.Operator, StringComparison.Ordinal)
            || RequiresMfaForRoles(roles)
            || (routeKind is not null && RequiresMfaForRoute(routeKind, requiredPermission));
        if (!required)
        {
            return;
        }

        if (!HasFreshMfa(session.MfaVerified, session.AuthTime))
        {
            throw new HostedIdentityException(
                HostedIdentityErrorCodes.MfaRequired,
                403,
                "A verified, current MFA session is required for this route or role.");
        }
    }

    public void Enforce(
        HostedSessionRecord session,
        HostedPrincipal principal,
        string routeKind,
        string? requiredPermission = null)
    {
        ArgumentNullException.ThrowIfNull(principal);
        var roles = principal.AccountRoles
            .Concat(principal.OrganizationRoles)
            .Concat(principal.PlatformRoles)
            .ToArray();
        if (string.Equals(principal.PrincipalType, HostedPrincipalTypes.PlatformOperator, StringComparison.Ordinal))
        {
            roles = roles.Append(PlatformRoles.PlatformOwner).ToArray();
        }

        RequireMfa(session, roles, routeKind, requiredPermission);
    }
}

public sealed record HostedCustomerSignInResult(
    HostedSessionTokens Tokens,
    HostedOidcIdentity Identity);

public sealed record HostedOperatorSignInResult(
    HostedSessionTokens Tokens,
    HostedOidcIdentity Identity,
    PlatformOperatorRecord Operator,
    IReadOnlyList<string> Roles);

public sealed class HostedCustomerAuthService
{
    private readonly OidcClient _oidc;
    private readonly IHostedSessionStore _sessions;
    private readonly HostedOidcProviderConfig _config;
    private const string AuthFailureActorId = "hosted_customer_auth";
    private readonly IHostedMembershipQuery? _membershipQuery;
    private readonly HostedMfaPolicy _mfaPolicy;
    private readonly TimeSpan _sessionLifetime;
    private readonly IPlatformClock _clock;
    private readonly HostedAuthRateLimiter _rateLimiter;
    private readonly IHostedAuditSink? _auditSink;

    public HostedCustomerAuthService(
        OidcClient oidc,
        IHostedSessionStore sessions,
        HostedOidcProviderConfig customerConfig,
        IPlatformClock clock,
        IHostedMembershipQuery? membershipQuery = null,
        HostedMfaPolicy? mfaPolicy = null,
        TimeSpan? sessionLifetime = null,
        HostedAuthRateLimiter? rateLimiter = null,
        IHostedAuditSink? auditSink = null)
    {
        _oidc = oidc ?? throw new ArgumentNullException(nameof(oidc));
        _sessions = sessions ?? throw new ArgumentNullException(nameof(sessions));
        _config = customerConfig ?? throw new ArgumentNullException(nameof(customerConfig));
        HostedIdentityTrustPaths.ValidatePlane(_config, IdentityPlanes.Customer);
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _membershipQuery = membershipQuery;
        _mfaPolicy = mfaPolicy ?? new HostedMfaPolicy(clock);
        _sessionLifetime = sessionLifetime ?? TimeSpan.FromHours(12);
        if (_sessionLifetime <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(sessionLifetime));
        }

        _rateLimiter = rateLimiter ?? new HostedAuthRateLimiter(clock);
        _auditSink = auditSink;
    }

    public HostedOidcProviderConfig Config => _config;

    public Task<HostedOidcAuthorizeRequest> BeginSignInAsync(CancellationToken cancellationToken = default) =>
        BeginSignInAsync(null, cancellationToken);

    public async Task<HostedOidcAuthorizeRequest> BeginSignInAsync(
        string? clientKey,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            _rateLimiter.EnsureAllowed(IdentityPlanes.Customer, clientKey ?? "anonymous");
        }
        catch (HostedIdentityException exception)
        {
            await RecordFailureAsync(null, exception.Code, cancellationToken).ConfigureAwait(false);
            throw;
        }

        try
        {
            return await _oidc.BeginSignInAsync(_config, cancellationToken).ConfigureAwait(false);
        }
        catch (HostedIdentityException exception)
        {
            if (exception.Code != HostedIdentityErrorCodes.IdpUnavailable)
            {
                _rateLimiter.RecordFailure(IdentityPlanes.Customer, clientKey ?? "anonymous");
            }

            await RecordFailureAsync(null, exception.Code, cancellationToken).ConfigureAwait(false);
            throw;
        }
    }

    public Task<HostedCustomerSignInResult> CompleteSignInAsync(
        string code,
        string state,
        string callbackOrigin,
        CancellationToken cancellationToken = default) =>
        CompleteSignInAsync(code, state, callbackOrigin, null, cancellationToken);

    public async Task<HostedCustomerSignInResult> CompleteSignInAsync(
        string code,
        string state,
        string callbackOrigin,
        string? clientKey,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var key = clientKey ?? "anonymous";
        try
        {
            _rateLimiter.EnsureAllowed(IdentityPlanes.Customer, key);
        }
        catch (HostedIdentityException exception)
        {
            await RecordFailureAsync(null, exception.Code, cancellationToken).ConfigureAwait(false);
            throw;
        }

        HostedOidcIdentity? identity = null;
        HostedSessionTokens tokens;
        try
        {
            identity = await _oidc.CompleteSignInAsync(
                _config,
                code,
                state,
                callbackOrigin,
                cancellationToken).ConfigureAwait(false);
            if (!string.Equals(identity.Plane, IdentityPlanes.Customer, StringComparison.Ordinal))
            {
                throw new HostedIdentityException(
                    HostedIdentityErrorCodes.TrustPathConflict,
                    403,
                    "The sign-in identity is not from the customer trust path.");
            }

            if (!identity.EmailVerified)
            {
                throw new HostedIdentityException(
                    HostedIdentityErrorCodes.EmailUnverified,
                    403,
                    "The customer identity requires a verified email address.");
            }

            await _sessions.InitializeAsync(cancellationToken).ConfigureAwait(false);
            tokens = await _sessions.CreateAsync(
                new CreateHostedSessionRequest
                {
                    Plane = IdentityPlanes.Customer,
                    Issuer = identity.Issuer,
                    Subject = identity.Subject,
                    UserId = HostedUserIds.Derive(identity.Issuer, identity.Subject),
                    Email = identity.Email,
                    EmailVerified = identity.EmailVerified,
                    DisplayName = identity.DisplayName,
                    MfaVerified = identity.MfaVerified,
                    AuthTime = identity.AuthTime,
                    Lifetime = _sessionLifetime,
                },
                cancellationToken).ConfigureAwait(false);
        }
        catch (HostedIdentityException exception)
        {
            if (exception.Code is not (HostedIdentityErrorCodes.IdpUnavailable or HostedIdentityErrorCodes.RateLimited))
            {
                _rateLimiter.RecordFailure(IdentityPlanes.Customer, key);
            }

            var userId = identity is null
                ? null
                : HostedUserIds.Derive(identity.Issuer, identity.Subject);
            await RecordFailureAsync(userId, exception.Code, cancellationToken).ConfigureAwait(false);
            throw;
        }

        if (_auditSink is not null)
        {
            try
            {
                var userId = HostedUserIds.Derive(identity.Issuer, identity.Subject);
                var (accountId, organizationId) = await ResolveAuditTenantAsync(userId, cancellationToken)
                    .ConfigureAwait(false);
                var audit = HostedAuditEvents.Create(
                    _clock.UtcNow,
                    PlatformActor.Customer(userId),
                    "hosted.customer.signed_in",
                    "hosted_user",
                    userId,
                    accountId,
                    organizationId,
                    PlatformAuditOutcomes.Succeeded);
                await _auditSink.RecordAsync(audit, cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                await _sessions.RevokeAsync(tokens.SessionToken, CancellationToken.None).ConfigureAwait(false);
                throw;
            }
        }

        _rateLimiter.RecordSuccess(IdentityPlanes.Customer, key);
        return new HostedCustomerSignInResult(tokens, identity);
    }

    public async Task<bool> SignOutAsync(string sessionToken, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(sessionToken))
        {
            return false;
        }

        var session = await _sessions.GetByTokenAsync(sessionToken, cancellationToken).ConfigureAwait(false);
        var revoked = await _sessions.RevokeAsync(sessionToken, cancellationToken).ConfigureAwait(false);
        if (revoked && session is not null && _auditSink is not null)
        {
            var audit = HostedAuditEvents.Create(
                _clock.UtcNow,
                PlatformActor.Customer(session.UserId),
                "hosted.customer.signed_out",
                "hosted_user",
                session.UserId,
                outcome: PlatformAuditOutcomes.Succeeded);
            try
            {
                await _auditSink.RecordAsync(audit, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                // The session is already revoked; keep logout successful.
            }
        }

        return revoked;
    }

    private async Task RecordFailureAsync(
        string? userId,
        string reason,
        CancellationToken cancellationToken)
    {
        if (_auditSink is null)
        {
            return;
        }

        var (accountId, organizationId) = userId is null
            ? (null, null)
            : await ResolveAuditTenantAsync(userId, cancellationToken).ConfigureAwait(false);
        var actor = userId is null
            ? PlatformActor.System(AuthFailureActorId)
            : PlatformActor.Customer(userId);
        var audit = HostedAuditEvents.Create(
            _clock.UtcNow,
            actor,
            "hosted.customer.sign_in",
            "hosted_user",
            HostedAuditEvents.SafeTargetId(userId),
            accountId,
            organizationId,
            PlatformAuditOutcomes.Denied,
            reason);
        try
        {
            await _auditSink.RecordAsync(audit, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            // Preserve the original sign-in denial if the denial audit write fails.
        }
    }

    private async Task<(string? AccountId, string? OrganizationId)> ResolveAuditTenantAsync(
        string userId,
        CancellationToken cancellationToken)
    {
        if (_membershipQuery is null)
        {
            return (null, null);
        }

        try
        {
            var memberships = await _membershipQuery.ListForUserAsync(userId, cancellationToken)
                .ConfigureAwait(false);
            var membership = memberships.FirstOrDefault();
            if (membership is null)
            {
                return (null, null);
            }

            return (membership.AccountId,
                membership.Organizations.FirstOrDefault()?.OrganizationId);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return (null, null);
        }
    }

    public Task<HostedSessionTokens> RotateSessionAsync(
        string sessionToken,
        CancellationToken cancellationToken = default) =>
        _sessions.RotateAsync(sessionToken, cancellationToken);

    public Task<bool> ValidateCsrfAsync(
        string sessionToken,
        string csrfToken,
        CancellationToken cancellationToken = default) =>
        _sessions.ValidateCsrfAsync(sessionToken, csrfToken, cancellationToken);

    public async Task<HostedMeResponse> BuildMeAsync(
        string sessionToken,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(sessionToken))
        {
            throw new HostedIdentityException(
                HostedIdentityErrorCodes.SessionInvalid,
                401,
                "A hosted customer session is required.");
        }

        var session = await _sessions.GetByTokenAsync(sessionToken, cancellationToken).ConfigureAwait(false)
            ?? throw new HostedIdentityException(
                HostedIdentityErrorCodes.SessionInvalid,
                401,
                "The hosted customer session is invalid or has expired.");
        if (!string.Equals(session.Plane, IdentityPlanes.Customer, StringComparison.Ordinal))
        {
            throw new HostedIdentityException(
                HostedIdentityErrorCodes.SessionInvalid,
                401,
                "The session does not belong to the customer identity plane.");
        }

        IReadOnlyList<HostedMeMembership> memberships = _membershipQuery is null
            ? []
            : await _membershipQuery.ListForUserAsync(session.UserId, cancellationToken).ConfigureAwait(false);
        var roleNames = memberships
            .SelectMany(membership => membership.Roles
                .Concat(membership.Organizations.SelectMany(organization => organization.Roles)))
            .ToArray();
        _mfaPolicy.RequireMfa(session, roleNames);

        var organizations = memberships
            .SelectMany(membership => membership.Organizations)
            .GroupBy(organization => organization.OrganizationId, StringComparer.Ordinal)
            .Select(group =>
            {
                var first = group.First();
                return first with
                {
                    Roles = group.SelectMany(organization => organization.Roles)
                        .Distinct(StringComparer.Ordinal)
                        .OrderBy(role => role, StringComparer.Ordinal)
                        .ToArray(),
                };
            })
            .OrderBy(organization => organization.OrganizationId, StringComparer.Ordinal)
            .ToArray();
        var permissions = memberships
            .SelectMany(membership => membership.Roles.SelectMany(PermissionsForAccountRole))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(permission => permission, StringComparer.Ordinal)
            .ToArray();
        return new HostedMeResponse(
            Mode: "Network",
            Actor: session.Email,
            Scopes: [],
            Kind: "user",
            UserId: session.UserId,
            DisplayName: session.DisplayName,
            PrincipalType: HostedPrincipalTypes.CustomerUser,
            ActiveOrganizationId: organizations.FirstOrDefault()?.OrganizationId,
            Permissions: permissions,
            Organizations: organizations,
            AccountMemberships: memberships,
            HostedIdentity: new HostedMeIdentity(
                session.Issuer,
                session.Subject,
                session.Email,
                session.EmailVerified,
                session.MfaVerified,
                session.MfaVerified,
                session.AuthTime));
    }

    public void EnsureMfa(
        HostedSessionRecord session,
        IEnumerable<string> roles,
        string routeKind,
        string? requiredPermission = null)
    {
        _mfaPolicy.RequireMfa(session, roles, routeKind, requiredPermission);
    }

    private static IEnumerable<string> PermissionsForAccountRole(string role) =>
        role switch
        {
            HostedAccountRoleNames.AccountOwner =>
            [
                "account.read",
                "account.update",
                "account.members.manage",
                "account.billing.manage",
                "account.ownership.transfer",
            ],
            HostedAccountRoleNames.AccountAdmin =>
            [
                "account.read",
                "account.update",
                "account.members.manage",
            ],
            HostedAccountRoleNames.AccountBilling =>
            [
                "account.read",
                "account.billing.manage",
            ],
            HostedAccountRoleNames.AccountMember => ["account.read"],
            _ => [],
        };
}

public sealed class HostedOperatorAuthService
{
    private const string DeniedActorId = "hosted_operator_auth";

    private readonly OidcClient _oidc;
    private readonly IHostedSessionStore _sessions;
    private readonly HostedOidcProviderConfig _config;
    private readonly IPlatformOperatorRepository _operators;
    private readonly IPlatformClock _clock;
    private readonly HostedMfaPolicy _mfaPolicy;
    private readonly TimeSpan _sessionLifetime;
    private readonly HostedAuthRateLimiter _rateLimiter;

    public HostedOperatorAuthService(
        OidcClient oidc,
        IHostedSessionStore sessions,
        HostedOidcProviderConfig operatorConfig,
        IPlatformOperatorRepository operators,
        IPlatformClock clock,
        HostedMfaPolicy? mfaPolicy = null,
        TimeSpan? sessionLifetime = null,
        HostedAuthRateLimiter? rateLimiter = null)
    {
        _oidc = oidc ?? throw new ArgumentNullException(nameof(oidc));
        _sessions = sessions ?? throw new ArgumentNullException(nameof(sessions));
        _config = operatorConfig ?? throw new ArgumentNullException(nameof(operatorConfig));
        HostedIdentityTrustPaths.ValidatePlane(_config, IdentityPlanes.Operator);
        _operators = operators ?? throw new ArgumentNullException(nameof(operators));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _mfaPolicy = mfaPolicy ?? new HostedMfaPolicy(clock);
        _sessionLifetime = sessionLifetime ?? TimeSpan.FromHours(8);
        if (_sessionLifetime <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(sessionLifetime));
        }

        _rateLimiter = rateLimiter ?? new HostedAuthRateLimiter(clock);
    }

    public HostedOidcProviderConfig Config => _config;

    public Task<HostedOidcAuthorizeRequest> BeginSignInAsync(CancellationToken cancellationToken = default) =>
        BeginSignInAsync(null, cancellationToken);

    public async Task<HostedOidcAuthorizeRequest> BeginSignInAsync(
        string? clientKey,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var key = clientKey ?? "anonymous";
        try
        {
            _rateLimiter.EnsureAllowed(IdentityPlanes.Operator, key);
        }
        catch (HostedIdentityException exception)
        {
            await RecordDeniedAsync(null, DeniedActorId, exception.Code, cancellationToken)
                .ConfigureAwait(false);
            throw;
        }

        try
        {
            return await _oidc.BeginSignInAsync(_config, cancellationToken).ConfigureAwait(false);
        }
        catch (HostedIdentityException exception)
        {
            if (exception.Code != HostedIdentityErrorCodes.IdpUnavailable)
            {
                _rateLimiter.RecordFailure(IdentityPlanes.Operator, key);
            }

            await RecordDeniedAsync(null, DeniedActorId, exception.Code, cancellationToken)
                .ConfigureAwait(false);
            throw;
        }
    }

    public Task<HostedOperatorSignInResult> CompleteSignInAsync(
        string code,
        string state,
        string callbackOrigin,
        CancellationToken cancellationToken = default) =>
        CompleteSignInAsync(code, state, callbackOrigin, null, cancellationToken);

    public async Task<HostedOperatorSignInResult> CompleteSignInAsync(
        string code,
        string state,
        string callbackOrigin,
        string? clientKey,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var key = clientKey ?? "anonymous";
        try
        {
            _rateLimiter.EnsureAllowed(IdentityPlanes.Operator, key);
        }
        catch (HostedIdentityException exception)
        {
            await RecordDeniedAsync(null, DeniedActorId, exception.Code, cancellationToken)
                .ConfigureAwait(false);
            throw;
        }

        HostedOidcIdentity identity;
        try
        {
            identity = await _oidc.CompleteSignInAsync(
                _config,
                code,
                state,
                callbackOrigin,
                cancellationToken).ConfigureAwait(false);
        }
        catch (HostedIdentityException exception)
        {
            if (exception.Code != HostedIdentityErrorCodes.IdpUnavailable)
            {
                _rateLimiter.RecordFailure(IdentityPlanes.Operator, key);
            }

            await RecordDeniedAsync(null, DeniedActorId, exception.Code, cancellationToken)
                .ConfigureAwait(false);
            throw;
        }

        if (!string.Equals(identity.Plane, IdentityPlanes.Operator, StringComparison.Ordinal))
        {
            throw new HostedIdentityException(
                HostedIdentityErrorCodes.TrustPathConflict,
                403,
                "The sign-in identity is not from the operator trust path.");
        }

        var now = _clock.UtcNow;
        var operatorRecord = (await _operators.ListOperatorsAsync(1000, cancellationToken).ConfigureAwait(false))
            .FirstOrDefault(item =>
                string.Equals(item.Issuer, identity.Issuer, StringComparison.Ordinal)
                && string.Equals(item.Subject, identity.Subject, StringComparison.Ordinal));
        var auditTargetId = operatorRecord?.OperatorId
            ?? HostedUserIds.Derive(identity.Issuer, identity.Subject);
        if (operatorRecord is null || operatorRecord.Status != PlatformOperatorStatuses.Active)
        {
            _rateLimiter.RecordFailure(IdentityPlanes.Operator, key);
            await RecordDeniedAsync(
                operatorRecord?.OperatorId,
                auditTargetId,
                "operator_not_active",
                cancellationToken).ConfigureAwait(false);
            throw new HostedIdentityException(
                HostedIdentityErrorCodes.InvalidState,
                403,
                "The platform operator is not active or is not registered.");
        }

        if (!_mfaPolicy.HasFreshMfa(identity.MfaVerified, identity.AuthTime))
        {
            _rateLimiter.RecordFailure(IdentityPlanes.Operator, key);
            await RecordDeniedAsync(
                operatorRecord.OperatorId,
                operatorRecord.OperatorId,
                "mfa_required",
                cancellationToken).ConfigureAwait(false);
            throw new HostedIdentityException(
                HostedIdentityErrorCodes.MfaRequired,
                403,
                "Platform operator sign-in requires a verified, current MFA claim.");
        }

        string[] roles;
        try
        {
            roles = NormalizePlatformRoles(identity.Roles);
        }
        catch (HostedIdentityException)
        {
            _rateLimiter.RecordFailure(IdentityPlanes.Operator, key);
            await RecordDeniedAsync(
                operatorRecord.OperatorId,
                operatorRecord.OperatorId,
                "unknown_role",
                cancellationToken).ConfigureAwait(false);
            throw;
        }

        if (roles.Length == 0)
        {
            _rateLimiter.RecordFailure(IdentityPlanes.Operator, key);
            await RecordDeniedAsync(
                operatorRecord.OperatorId,
                operatorRecord.OperatorId,
                "unknown_role",
                cancellationToken).ConfigureAwait(false);
            throw new HostedIdentityException(
                HostedIdentityErrorCodes.UnknownRole,
                403,
                "Platform operator claims must include only Phase 1 platform roles.");
        }

        var activeAssignments = await _operators
            .ListActiveRolesAsync(operatorRecord.OperatorId, cancellationToken)
            .ConfigureAwait(false);
        var assignedRoles = activeAssignments
            .Where(assignment => assignment.RevokedAt is null)
            .Select(assignment => assignment.Role)
            .Where(role => PlatformRoles.All.Contains(role, StringComparer.Ordinal))
            .ToHashSet(StringComparer.Ordinal);
        var effectiveRoles = roles.Where(assignedRoles.Contains).ToArray();
        if (effectiveRoles.Length == 0)
        {
            _rateLimiter.RecordFailure(IdentityPlanes.Operator, key);
            await RecordDeniedAsync(
                operatorRecord.OperatorId,
                operatorRecord.OperatorId,
                "unassigned_role",
                cancellationToken).ConfigureAwait(false);
            throw new HostedIdentityException(
                HostedIdentityErrorCodes.UnknownRole,
                403,
                "No assigned Phase 1 platform role matches the operator claims.");
        }

        await _sessions.InitializeAsync(cancellationToken).ConfigureAwait(false);
        var tokens = await _sessions.CreateAsync(
            new CreateHostedSessionRequest
            {
                Plane = IdentityPlanes.Operator,
                Issuer = identity.Issuer,
                Subject = identity.Subject,
                UserId = operatorRecord.OperatorId,
                Email = identity.Email,
                EmailVerified = identity.EmailVerified,
                DisplayName = operatorRecord.DisplayName,
                MfaVerified = true,
                AuthTime = identity.AuthTime,
                Lifetime = _sessionLifetime,
            },
            cancellationToken).ConfigureAwait(false);
        var signInAudit = PlatformRules.Audit(
            now,
            PlatformActor.Operator(operatorRecord.OperatorId),
            "platform_operator.signed_in",
            "platform_operator",
            operatorRecord.OperatorId,
            metadataJson: "{\"roles\":[\"" + string.Join("\",\"", effectiveRoles) + "\"]}");
        try
        {
            await _operators.RecordAuditAsync(signInAudit, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await _sessions.RevokeAsync(tokens.SessionToken, CancellationToken.None).ConfigureAwait(false);
            throw;
        }

        _rateLimiter.RecordSuccess(IdentityPlanes.Operator, key);
        return new HostedOperatorSignInResult(tokens, identity, operatorRecord, effectiveRoles);
    }

    public async Task<bool> SignOutAsync(
        string sessionToken,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(sessionToken))
        {
            return false;
        }

        var session = await _sessions.GetByTokenAsync(sessionToken, cancellationToken).ConfigureAwait(false);
        var revoked = await _sessions.RevokeAsync(sessionToken, cancellationToken).ConfigureAwait(false);
        if (revoked && session is not null)
        {
            var audit = PlatformRules.Audit(
                _clock.UtcNow,
                PlatformActor.Operator(session.UserId),
                "platform_operator.signed_out",
                "platform_operator",
                session.UserId);
            try
            {
                await _operators.RecordAuditAsync(audit, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                // The session is already revoked; keep logout successful.
            }
        }

        return revoked;
    }

    public async Task<HostedMeResponse> BuildMeAsync(
        string sessionToken,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(sessionToken))
        {
            throw new HostedIdentityException(
                HostedIdentityErrorCodes.SessionInvalid,
                401,
                "A hosted operator session is required.");
        }

        var session = await _sessions.GetByTokenAsync(sessionToken, cancellationToken).ConfigureAwait(false)
            ?? throw new HostedIdentityException(
                HostedIdentityErrorCodes.SessionInvalid,
                401,
                "The hosted operator session is invalid or has expired.");
        if (!string.Equals(session.Plane, IdentityPlanes.Operator, StringComparison.Ordinal))
        {
            throw new HostedIdentityException(
                HostedIdentityErrorCodes.SessionInvalid,
                401,
                "The session does not belong to the operator identity plane.");
        }

        var operatorRecord = await _operators.GetOperatorAsync(session.UserId, cancellationToken)
            .ConfigureAwait(false);
        if (operatorRecord is null || operatorRecord.Status != PlatformOperatorStatuses.Active)
        {
            throw new HostedIdentityException(
                HostedIdentityErrorCodes.SessionInvalid,
                401,
                "The platform operator is not active or is not registered.");
        }

        var assignments = await _operators
            .ListActiveRolesAsync(session.UserId, cancellationToken)
            .ConfigureAwait(false);
        var roles = assignments
            .Where(assignment => assignment.RevokedAt is null
                && PlatformRoles.All.Contains(assignment.Role, StringComparer.Ordinal))
            .Select(assignment => assignment.Role)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(role => role, StringComparer.Ordinal)
            .ToArray();
        if (roles.Length == 0)
        {
            throw new HostedIdentityException(
                HostedIdentityErrorCodes.UnknownRole,
                403,
                "No active Phase 1 platform role is assigned to the operator.");
        }

        _mfaPolicy.RequireMfa(
            session,
            roles,
            HostedRouteKinds.PlatformControlPlane);
        return new HostedMeResponse(
            Mode: "Network",
            Actor: session.Email,
            Scopes: [],
            Kind: "operator",
            UserId: session.UserId,
            DisplayName: session.DisplayName,
            PrincipalType: HostedPrincipalTypes.PlatformOperator,
            ActiveOrganizationId: null,
            Permissions: [],
            Organizations: [],
            AccountMemberships: [],
            HostedIdentity: new HostedMeIdentity(
                session.Issuer,
                session.Subject,
                session.Email,
                session.EmailVerified,
                session.MfaVerified,
                session.MfaVerified,
                session.AuthTime),
            PlatformRoles: roles);
    }

    private async Task RecordDeniedAsync(
        string? operatorId,
        string targetId,
        string reason,
        CancellationToken cancellationToken)
    {
        var now = _clock.UtcNow;
        var actor = operatorId is null
            ? PlatformActor.System(DeniedActorId)
            : PlatformActor.Operator(operatorId);
        var audit = PlatformRules.Audit(
            now,
            actor,
            "platform_operator.sign_in",
            "platform_operator",
            targetId,
            outcome: PlatformAuditOutcomes.Denied,
            reason: reason);
        try
        {
            await _operators.RecordAuditAsync(audit, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            // Preserve the original operator denial if the denial audit write fails.
        }
    }

    private static string[] NormalizePlatformRoles(IReadOnlyList<string> claimedRoles)
    {
        var roles = new List<string>();
        foreach (var raw in claimedRoles)
        {
            var role = raw?.Trim() ?? string.Empty;
            if (!PlatformRoles.All.Contains(role, StringComparer.Ordinal))
            {
                throw new HostedIdentityException(
                    HostedIdentityErrorCodes.UnknownRole,
                    403,
                    "Platform operator claims include a role outside Phase 1 platform roles.");
            }

            if (!roles.Contains(role, StringComparer.Ordinal))
            {
                roles.Add(role);
            }
        }

        return roles.ToArray();
    }
}
