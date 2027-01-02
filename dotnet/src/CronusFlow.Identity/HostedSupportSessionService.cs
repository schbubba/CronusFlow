using System.Security.Cryptography;
using System.Text;
using CronusFlow.Platform;

namespace CronusFlow.Identity;

public sealed record HostedSupportSessionRecord
{
    public required string SupportSessionId { get; init; }

    public required string GrantId { get; init; }

    public required string OperatorId { get; init; }

    public required string AccountId { get; init; }

    public string? OrganizationId { get; init; }

    public required string Scope { get; init; }

    public required string Reason { get; init; }

    public required DateTimeOffset CreatedAt { get; init; }

    public required DateTimeOffset ExpiresAt { get; init; }

    public DateTimeOffset? RevokedAt { get; init; }
}

public sealed record HostedSupportSessionIssued(
    string Token,
    HostedSupportSessionRecord Session);

/// <summary>
/// Issues and validates short-lived support-access sessions bound to an active
/// <see cref="SupportAccessGrantRecord"/>. Support sessions carry no
/// organization RBAC roles and fail immediately on session revocation, grant
/// revocation or expiry.
/// </summary>
public sealed class HostedSupportSessionService
{
    private static readonly TimeSpan MaxSessionLifetime = TimeSpan.FromHours(1);

    private readonly ISupportAccessGrantRepository _grants;
    private readonly IPlatformOperatorRepository _operators;
    private readonly IPlatformClock _clock;
    private readonly object _gate = new();
    private readonly Dictionary<string, StoredSession> _byId = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _idByTokenHash = new(StringComparer.Ordinal);

    public HostedSupportSessionService(
        ISupportAccessGrantRepository grants,
        IPlatformOperatorRepository operators,
        IPlatformClock clock)
    {
        _grants = grants ?? throw new ArgumentNullException(nameof(grants));
        _operators = operators ?? throw new ArgumentNullException(nameof(operators));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
    }

    public async Task<HostedSupportSessionIssued> IssueAsync(
        string operatorId,
        string grantId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var actorId = PlatformRules.RequireId(operatorId, nameof(operatorId));
        var grantKey = PlatformRules.RequireId(grantId, nameof(grantId));
        await RequireSupportOperatorAsync(actorId, cancellationToken).ConfigureAwait(false);
        var grant = await _grants.GetGrantAsync(grantKey, cancellationToken).ConfigureAwait(false);
        var now = _clock.UtcNow;
        var grantExpiry = grant?.ExpiresAt;
        if (grant is null
            || grant.Status != SupportAccessGrantStatuses.Active
            || string.IsNullOrWhiteSpace(grant.Reason)
            || grantExpiry is null
            || grantExpiry.Value <= now
            || (grant.StartsAt is not null && now < grant.StartsAt.Value))
        {
            throw new HostedIdentityException(
                HostedIdentityErrorCodes.SupportGrantInvalid,
                403,
                "An active, time-bounded support access grant with a reason is required.");
        }

        if (grant.Scope is SupportAccessScopes.OrganizationRead or SupportAccessScopes.OrganizationWrite
            && string.IsNullOrWhiteSpace(grant.OrganizationId))
        {
            throw new HostedIdentityException(
                HostedIdentityErrorCodes.SupportGrantRequired,
                403,
                "Organization support access requires an organization-bound grant.");
        }

        var expiresAt = grantExpiry.Value;
        var maxExpiry = now.Add(MaxSessionLifetime);
        if (maxExpiry < expiresAt)
        {
            expiresAt = maxExpiry;
        }

        if (expiresAt <= now)
        {
            throw new HostedIdentityException(
                HostedIdentityErrorCodes.SupportGrantInvalid,
                403,
                "The support access grant does not have remaining time.");
        }

        var sessionId = $"ssess_{Guid.NewGuid():N}";
        var token = GenerateToken();
        var record = new HostedSupportSessionRecord
        {
            SupportSessionId = sessionId,
            GrantId = grant.GrantId,
            OperatorId = actorId,
            AccountId = grant.AccountId,
            OrganizationId = grant.OrganizationId,
            Scope = grant.Scope,
            Reason = grant.Reason,
            CreatedAt = now,
            ExpiresAt = expiresAt,
        };
        var stored = new StoredSession(record, HashToken(token));
        lock (_gate)
        {
            _byId.Add(sessionId, stored);
            _idByTokenHash.Add(stored.TokenHash, sessionId);
        }

        var audit = PlatformRules.Audit(
            now,
            PlatformActor.Operator(actorId),
            "support_session.issued",
            "support_session",
            sessionId,
            accountId: grant.AccountId,
            organizationId: grant.OrganizationId,
            reason: grant.Reason,
            metadataJson: $"{{\"scope\":\"{grant.Scope}\"}}");
        try
        {
            await _operators.RecordAuditAsync(audit, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            lock (_gate)
            {
                _byId.Remove(sessionId);
                _idByTokenHash.Remove(stored.TokenHash);
            }

            throw;
        }

        return new HostedSupportSessionIssued(token, record);
    }

    public async Task<HostedSupportSessionRecord> ValidateAsync(
        string token,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(token))
        {
            throw InvalidSession();
        }

        var hash = HashToken(token);
        HostedSupportSessionRecord record;
        lock (_gate)
        {
            if (!_idByTokenHash.TryGetValue(hash, out var id)
                || !_byId.TryGetValue(id, out var stored))
            {
                throw InvalidSession();
            }

            record = stored.Record;
        }

        if (record.RevokedAt is not null)
        {
            throw new HostedIdentityException(
                HostedIdentityErrorCodes.SupportSessionRevoked,
                403,
                "The support session has been revoked.");
        }

        await RequireSupportOperatorAsync(record.OperatorId, cancellationToken).ConfigureAwait(false);
        var now = _clock.UtcNow;
        if (now >= record.ExpiresAt)
        {
            throw new HostedIdentityException(
                HostedIdentityErrorCodes.SupportSessionExpired,
                403,
                "The support session has expired.");
        }

        var grant = await _grants.GetGrantAsync(record.GrantId, cancellationToken).ConfigureAwait(false);
        if (grant is null)
        {
            throw new HostedIdentityException(
                HostedIdentityErrorCodes.SupportGrantInvalid,
                403,
                "The support access grant no longer exists.");
        }

        if (grant.RevokedAt is not null || grant.Status == SupportAccessGrantStatuses.Revoked)
        {
            throw new HostedIdentityException(
                HostedIdentityErrorCodes.SupportSessionRevoked,
                403,
                "The support access grant has been revoked.");
        }

        var grantExpiry = grant.ExpiresAt;
        if (grant.Status == SupportAccessGrantStatuses.Expired
            || (grantExpiry is not null && now >= grantExpiry.Value))
        {
            throw new HostedIdentityException(
                HostedIdentityErrorCodes.SupportSessionExpired,
                403,
                "The support access grant has expired.");
        }

        if (grant.Status != SupportAccessGrantStatuses.Active
            || (grant.StartsAt is not null && now < grant.StartsAt.Value)
            || !string.Equals(grant.AccountId, record.AccountId, StringComparison.Ordinal)
            || !string.Equals(grant.OrganizationId, record.OrganizationId, StringComparison.Ordinal)
            || !string.Equals(grant.Scope, record.Scope, StringComparison.Ordinal)
            || string.IsNullOrWhiteSpace(grant.Reason))
        {
            throw new HostedIdentityException(
                HostedIdentityErrorCodes.SupportGrantInvalid,
                403,
                "The support access grant is no longer valid for this session.");
        }

        return record;
    }

    public async Task<HostedSupportSessionRecord> RevokeAsync(
        string sessionId,
        string actorOperatorId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var id = PlatformRules.RequireId(sessionId, nameof(sessionId));
        var actorId = PlatformRules.RequireId(actorOperatorId, nameof(actorOperatorId));
        await RequireSupportOperatorAsync(actorId, cancellationToken).ConfigureAwait(false);
        HostedSupportSessionRecord existing;
        lock (_gate)
        {
            if (!_byId.TryGetValue(id, out var stored))
            {
                throw InvalidSession();
            }

            existing = stored.Record;
        }

        if (existing.RevokedAt is not null)
        {
            return existing;
        }

        var now = _clock.UtcNow;
        var updated = existing with { RevokedAt = now };
        var audit = PlatformRules.Audit(
            now,
            PlatformActor.Operator(actorId),
            "support_session.revoked",
            "support_session",
            id,
            accountId: existing.AccountId,
            organizationId: existing.OrganizationId,
            reason: "support session revoked");
        await _operators.RecordAuditAsync(audit, cancellationToken).ConfigureAwait(false);
        lock (_gate)
        {
            if (_byId.TryGetValue(id, out var stored))
            {
                stored.Record = updated;
            }
        }

        return updated;
    }

    public async Task<HostedSupportSessionRecord> RevokeByTokenAsync(
        string token,
        string actorOperatorId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(token))
        {
            throw InvalidSession();
        }

        var hash = HashToken(token);
        string sessionId;
        lock (_gate)
        {
            if (!_idByTokenHash.TryGetValue(hash, out var id))
            {
                throw InvalidSession();
            }

            sessionId = id;
        }

        return await RevokeAsync(sessionId, actorOperatorId, cancellationToken).ConfigureAwait(false);
    }

    public async Task<TenantContext> ResolveTenantContextAsync(
        string token,
        string? requestId = null,
        string? jobId = null,
        CancellationToken cancellationToken = default)
    {
        var record = await ValidateAsync(token, cancellationToken).ConfigureAwait(false);
        var organizationId = record.OrganizationId;
        if (string.IsNullOrWhiteSpace(organizationId))
        {
            throw new HostedIdentityException(
                HostedIdentityErrorCodes.SupportGrantRequired,
                403,
                "This support session is not bound to an organization.");
        }

        return new TenantContext
        {
            OrganizationId = organizationId,
            AccountId = record.AccountId,
            PrincipalId = record.OperatorId,
            PrincipalType = HostedPrincipalTypes.SupportSession,
            AccountMemberId = null,
            RequestId = string.IsNullOrWhiteSpace(requestId)
                ? $"req_{Guid.NewGuid():N}"
                : requestId,
            JobId = jobId,
            SupportGrantId = record.GrantId,
        };
    }

    public async Task<HostedSupportSessionRecord> ValidateForOrganizationAsync(
        string token,
        string accountId,
        string organizationId,
        CancellationToken cancellationToken = default)
    {
        var record = await ValidateAsync(token, cancellationToken).ConfigureAwait(false);
        if (!string.Equals(record.AccountId, accountId, StringComparison.Ordinal)
            || !string.Equals(record.OrganizationId, organizationId, StringComparison.Ordinal))
        {
            var audit = PlatformRules.Audit(
                _clock.UtcNow,
                PlatformActor.Operator(record.OperatorId),
                "support_session.access",
                "support_session",
                record.SupportSessionId,
                accountId: record.AccountId,
                organizationId: record.OrganizationId,
                outcome: PlatformAuditOutcomes.Denied,
                reason: HostedIdentityErrorCodes.CrossTenantDenied);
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
                // Preserve the original support-session denial if the denial audit write fails.
            }

            throw new HostedIdentityException(
                HostedIdentityErrorCodes.CrossTenantDenied,
                403,
                "The support session is bound to another tenant.");
        }

        return record;
    }

    public HostedPrincipal ToPrincipal(HostedSupportSessionRecord session)
    {
        ArgumentNullException.ThrowIfNull(session);
        return new HostedPrincipal
        {
            PrincipalId = session.OperatorId,
            PrincipalType = HostedPrincipalTypes.SupportSession,
            AccountId = session.AccountId,
            OrganizationId = session.OrganizationId,
            Scopes = [session.Scope],
            SupportGrantId = session.GrantId,
        };
    }

    private async Task RequireSupportOperatorAsync(string operatorId, CancellationToken cancellationToken)
    {
        var operatorRecord = await _operators.GetOperatorAsync(operatorId, cancellationToken)
            .ConfigureAwait(false);
        if (operatorRecord is null || operatorRecord.Status != PlatformOperatorStatuses.Active)
        {
            throw new HostedIdentityException(
                HostedIdentityErrorCodes.SupportGrantInvalid,
                403,
                "An active platform operator is required.");
        }

        var roles = await _operators.ListActiveRolesAsync(operatorId, cancellationToken)
            .ConfigureAwait(false);
        if (!roles.Any(assignment =>
                assignment.RevokedAt is null
                && assignment.Role is PlatformRoles.PlatformOwner
                    or PlatformRoles.PlatformAdmin
                    or PlatformRoles.PlatformSupport))
        {
            throw new HostedIdentityException(
                HostedIdentityErrorCodes.SupportGrantInvalid,
                403,
                "A support-authorized platform role is required.");
        }
    }

    private static string GenerateToken()
    {
        var bytes = RandomNumberGenerator.GetBytes(32);
        return "cf_sup_" + Convert.ToBase64String(bytes)
            .Replace('+', '-')
            .Replace('/', '_')
            .TrimEnd('=');
    }

    private static string HashToken(string token) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token))).ToLowerInvariant();

    private static HostedIdentityException InvalidSession() =>
        new(HostedIdentityErrorCodes.SupportGrantInvalid, 401, "The support session token is not valid.");

    private sealed class StoredSession(HostedSupportSessionRecord record, string tokenHash)
    {
        public HostedSupportSessionRecord Record { get; set; } = record;

        public string TokenHash { get; } = tokenHash;
    }
}
