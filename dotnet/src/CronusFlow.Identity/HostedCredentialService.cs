using System.Security.Cryptography;
using System.Text;
using CronusFlow.Platform;

namespace CronusFlow.Identity;

public static class HostedCredentialKinds
{
    public const string ServiceIdentity = "service_identity";
    public const string ApiToken = "api_token";
    public const string Agent = "agent";
    public static readonly string[] All = [ServiceIdentity, ApiToken, Agent];
}

public static class HostedCredentialStatuses
{
    public const string Active = "active";
    public const string Revoked = "revoked";
}

public static class HostedCredentialScopes
{
    public static readonly IReadOnlyList<string> AgentFixed = ["read", "agent"];

    public static readonly IReadOnlySet<string> Allowed = new HashSet<string>(
        ["read", "run", "agent", "approve", "admin", "audit-read", "audit-export", "audit-admin"],
        StringComparer.Ordinal);

    public static bool AllowsPermission(IEnumerable<string> scopes, string permission) =>
        HostedRbacMirror.PermissionsForScopes(scopes).Contains(permission);
}

public sealed record HostedCredentialCreateRequest
{
    public required string Kind { get; init; }

    public required string AccountId { get; init; }

    public required string OrganizationId { get; init; }

    public required string Name { get; init; }

    public IReadOnlyList<string> Scopes { get; init; } = [];

    public DateTimeOffset? ExpiresAt { get; init; }

    public string? ServiceIdentityId { get; init; }

    public string? AgentId { get; init; }
}

public sealed record HostedCredentialRecord
{
    public required string CredentialId { get; init; }

    public required string Kind { get; init; }

    public required string AccountId { get; init; }

    public required string OrganizationId { get; init; }

    public required string Name { get; init; }

    public required IReadOnlyList<string> Scopes { get; init; }

    public required string Status { get; init; }

    public string? ServiceIdentityId { get; init; }

    public string? AgentId { get; init; }

    public required DateTimeOffset CreatedAt { get; init; }

    public DateTimeOffset? ExpiresAt { get; init; }

    public DateTimeOffset? RotatedAt { get; init; }

    public DateTimeOffset? RevokedAt { get; init; }

    public int RotationCount { get; init; }
}

public sealed record HostedCredentialIssued(
    string Token,
    HostedCredentialRecord Record);

public sealed record HostedCredentialPrincipal(
    HostedCredentialRecord Credential,
    HostedPrincipal Principal);

/// <summary>
/// Hosted service identity, API token and agent token credentials. Credentials
/// are organization-bound, hashed at rest, revocable and never valid on the
/// platform control plane.
/// </summary>
public sealed class HostedCredentialService
{
    private const int DefaultLifetimeDays = 30;

    private readonly IHostedAuthorizationService _authorization;
    private readonly IPlatformClock _clock;
    private readonly IHostedAuditSink? _auditSink;
    private readonly object _gate = new();
    private readonly Dictionary<string, StoredCredential> _byId = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _idByTokenHash = new(StringComparer.Ordinal);

    public HostedCredentialService(
        IHostedAuthorizationService authorization,
        IPlatformClock clock,
        IHostedAuditSink? auditSink = null)
    {
        _authorization = authorization ?? throw new ArgumentNullException(nameof(authorization));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _auditSink = auditSink;
    }

    public async Task<HostedCredentialIssued> CreateAsync(
        HostedCredentialCreateRequest request,
        HostedPrincipal actor,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(actor);
        cancellationToken.ThrowIfCancellationRequested();

        var kind = RequireKind(request.Kind);
        var accountId = RequireText(request.AccountId, nameof(request.AccountId), 128);
        var organizationId = RequireText(request.OrganizationId, nameof(request.OrganizationId), 128);
        var name = RequireText(request.Name, nameof(request.Name), 200);
        var scopes = NormalizeScopes(kind, request.Scopes);
        var now = _clock.UtcNow;
        var expiresAt = request.ExpiresAt ?? now.AddDays(DefaultLifetimeDays);
        if (expiresAt <= now)
        {
            throw new HostedIdentityException(
                HostedIdentityErrorCodes.InvalidConfiguration,
                400,
                "Credential expiry must be in the future.");
        }

        if (request.Kind == HostedCredentialKinds.Agent
            && request.ServiceIdentityId is not null)
        {
            throw new HostedIdentityException(
                HostedIdentityErrorCodes.InvalidConfiguration,
                400,
                "Agent credentials cannot set a service identity id.");
        }

        await RequireTokenAdministratorAsync(
            actor,
            accountId,
            organizationId,
            kind,
            "credential_create",
            cancellationToken).ConfigureAwait(false);

        var credentialId = $"cred_{Guid.NewGuid():N}";
        var token = GenerateToken(kind);
        var record = new HostedCredentialRecord
        {
            CredentialId = credentialId,
            Kind = kind,
            AccountId = accountId,
            OrganizationId = organizationId,
            Name = name,
            Scopes = scopes,
            Status = HostedCredentialStatuses.Active,
            ServiceIdentityId = request.ServiceIdentityId,
            AgentId = request.AgentId,
            CreatedAt = now,
            ExpiresAt = expiresAt,
            RotationCount = 0,
        };
        var stored = new StoredCredential(record, HashToken(token));
        lock (_gate)
        {
            _byId.Add(credentialId, stored);
            _idByTokenHash.Add(stored.TokenHash, credentialId);
        }

        return new HostedCredentialIssued(token, record);
    }

    public Task<HostedCredentialRecord> ValidateAsync(
        string token,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(ValidateInternal(token));
    }

    public async Task<HostedCredentialPrincipal> ValidateForRouteAsync(
        string token,
        string routeKind,
        string? targetAccountId = null,
        string? targetOrganizationId = null,
        string? requiredPermission = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(routeKind);
        var record = ValidateInternal(token);
        if (routeKind == HostedRouteKinds.PlatformControlPlane)
        {
            await RecordDeniedAsync(
                record.CredentialId,
                record.AccountId,
                record.OrganizationId,
                HostedIdentityErrorCodes.ControlPlaneForbidden,
                cancellationToken).ConfigureAwait(false);
            throw new HostedIdentityException(
                HostedIdentityErrorCodes.ControlPlaneForbidden,
                403,
                "Hosted service and agent credentials cannot use control-plane routes.");
        }

        if (targetAccountId is not null
            && !string.Equals(targetAccountId, record.AccountId, StringComparison.Ordinal))
        {
            await RecordDeniedAsync(
                record.CredentialId,
                record.AccountId,
                record.OrganizationId,
                HostedIdentityErrorCodes.CrossTenantDenied,
                cancellationToken).ConfigureAwait(false);
            throw CrossTenant();
        }

        if (targetOrganizationId is not null
            && !string.Equals(targetOrganizationId, record.OrganizationId, StringComparison.Ordinal))
        {
            await RecordDeniedAsync(
                record.CredentialId,
                record.AccountId,
                record.OrganizationId,
                HostedIdentityErrorCodes.CrossTenantDenied,
                cancellationToken).ConfigureAwait(false);
            throw CrossTenant();
        }

        if (string.Equals(requiredPermission, "approval.review", StringComparison.Ordinal)
            && (record.Kind == HostedCredentialKinds.Agent
                || (!record.Scopes.Contains("approve", StringComparer.Ordinal)
                    && !record.Scopes.Contains("admin", StringComparer.Ordinal))))
        {
            throw ApprovalDenied();
        }

        var principal = ToPrincipal(record);
        var decision = _authorization.Authorize(
            principal,
            routeKind,
            targetAccountId ?? record.AccountId,
            targetOrganizationId ?? record.OrganizationId,
            requiredPermission);
        if (!decision.Allowed)
        {
            throw new HostedIdentityException(
                decision.ErrorCode ?? HostedIdentityErrorCodes.ControlPlaneForbidden,
                403,
                decision.Reason ?? "The hosted credential is not allowed to use this route.");
        }

        return new HostedCredentialPrincipal(record, principal);
    }

    public Task<HostedCredentialRecord?> GetAsync(
        string credentialId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var id = RequireText(credentialId, nameof(credentialId), 128);
        lock (_gate)
        {
            return Task.FromResult(
                _byId.TryGetValue(id, out var stored) ? stored.Record : null);
        }
    }

    public async Task<HostedCredentialIssued> RotateAsync(
        string credentialId,
        HostedPrincipal actor,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        cancellationToken.ThrowIfCancellationRequested();
        var id = RequireText(credentialId, nameof(credentialId), 128);
        HostedCredentialRecord existing;
        lock (_gate)
        {
            if (!_byId.TryGetValue(id, out var stored))
            {
                throw InvalidCredential();
            }

            existing = stored.Record;
        }

        await RequireTokenAdministratorAsync(
            actor,
            existing.AccountId,
            existing.OrganizationId,
            existing.Kind,
            existing.CredentialId,
            cancellationToken).ConfigureAwait(false);
        var now = _clock.UtcNow;
        if (existing.RevokedAt is not null || existing.Status == HostedCredentialStatuses.Revoked)
        {
            throw Revoked();
        }

        if (existing.ExpiresAt is not null && now >= existing.ExpiresAt.Value)
        {
            throw Expired();
        }

        var token = GenerateToken(existing.Kind);
        lock (_gate)
        {
            if (!_byId.TryGetValue(id, out var stored))
            {
                throw InvalidCredential();
            }

            var current = stored.Record;
            if (current.RevokedAt is not null || current.Status == HostedCredentialStatuses.Revoked)
            {
                throw Revoked();
            }

            if (current.ExpiresAt is not null && now >= current.ExpiresAt.Value)
            {
                throw Expired();
            }

            _idByTokenHash.Remove(stored.TokenHash);
            var updated = current with
            {
                RotatedAt = now,
                RotationCount = current.RotationCount + 1,
            };
            stored.Record = updated;
            stored.TokenHash = HashToken(token);
            _idByTokenHash[stored.TokenHash] = id;
            return new HostedCredentialIssued(token, updated);
        }
    }

    public async Task<HostedCredentialRecord> RevokeAsync(
        string credentialId,
        HostedPrincipal actor,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        cancellationToken.ThrowIfCancellationRequested();
        var id = RequireText(credentialId, nameof(credentialId), 128);
        HostedCredentialRecord existing;
        lock (_gate)
        {
            if (!_byId.TryGetValue(id, out var stored))
            {
                throw InvalidCredential();
            }

            existing = stored.Record;
        }

        await RequireTokenAdministratorAsync(
            actor,
            existing.AccountId,
            existing.OrganizationId,
            existing.Kind,
            existing.CredentialId,
            cancellationToken).ConfigureAwait(false);
        var now = _clock.UtcNow;
        lock (_gate)
        {
            if (!_byId.TryGetValue(id, out var stored))
            {
                throw InvalidCredential();
            }

            if (stored.Record.RevokedAt is not null)
            {
                return stored.Record;
            }

            var updated = stored.Record with
            {
                Status = HostedCredentialStatuses.Revoked,
                RevokedAt = now,
            };
            stored.Record = updated;
            return updated;
        }
    }

    public async Task AuthorizeApprovalAsync(
        string token,
        string accountId,
        string organizationId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var record = ValidateInternal(token);
        if (record.Kind == HostedCredentialKinds.Agent)
        {
            throw ApprovalDenied();
        }

        if (!string.Equals(record.AccountId, accountId, StringComparison.Ordinal)
            || !string.Equals(record.OrganizationId, organizationId, StringComparison.Ordinal))
        {
            await RecordDeniedAsync(
                record.CredentialId,
                record.AccountId,
                record.OrganizationId,
                HostedIdentityErrorCodes.CrossTenantDenied,
                cancellationToken).ConfigureAwait(false);
            throw CrossTenant();
        }

        if (!record.Scopes.Contains("approve", StringComparer.Ordinal)
            && !record.Scopes.Contains("admin", StringComparer.Ordinal))
        {
            throw ApprovalDenied();
        }

        var principal = ToPrincipal(record);
        var decision = _authorization.Authorize(
            principal,
            HostedRouteKinds.OrganizationData,
            accountId,
            organizationId,
            "approval.review");
        if (!decision.Allowed)
        {
            throw ApprovalDenied();
        }

    }

    private async Task RecordDeniedAsync(
        string credentialId,
        string accountId,
        string organizationId,
        string reason,
        CancellationToken cancellationToken)
    {
        if (_auditSink is null)
        {
            return;
        }

        var audit = HostedAuditEvents.Create(
            _clock.UtcNow,
            PlatformActor.System("hosted_credential_auth"),
            "hosted.credential.access",
            "hosted_credential",
            HostedAuditEvents.SafeTargetId(credentialId),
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
            // Preserve the original credential denial if the denial audit write fails.
        }
    }

    private HostedCredentialRecord ValidateInternal(string token)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            throw InvalidCredential();
        }

        var hash = HashToken(token);
        lock (_gate)
        {
            if (!_idByTokenHash.TryGetValue(hash, out var id)
                || !_byId.TryGetValue(id, out var stored))
            {
                throw InvalidCredential();
            }

            var record = stored.Record;
            if (record.RevokedAt is not null || record.Status == HostedCredentialStatuses.Revoked)
            {
                throw Revoked();
            }

            if (record.ExpiresAt is not null && _clock.UtcNow >= record.ExpiresAt.Value)
            {
                throw Expired();
            }

            return record;
        }
    }

    private async Task RequireTokenAdministratorAsync(
        HostedPrincipal actor,
        string accountId,
        string organizationId,
        string credentialKind,
        string credentialId,
        CancellationToken cancellationToken)
    {
        if (actor.PrincipalType != HostedPrincipalTypes.CustomerUser)
        {
            await RecordDeniedAsync(
                credentialId,
                accountId,
                organizationId,
                HostedIdentityErrorCodes.ControlPlaneForbidden,
                cancellationToken).ConfigureAwait(false);
            throw new HostedIdentityException(
                HostedIdentityErrorCodes.ControlPlaneForbidden,
                403,
                "Only a customer user can manage organization credentials.");
        }

        if (!string.Equals(actor.AccountId, accountId, StringComparison.Ordinal)
            || !string.Equals(actor.OrganizationId, organizationId, StringComparison.Ordinal))
        {
            await RecordDeniedAsync(
                credentialId,
                accountId,
                organizationId,
                HostedIdentityErrorCodes.CrossTenantDenied,
                cancellationToken).ConfigureAwait(false);
            throw CrossTenant();
        }

        var permission = credentialKind == HostedCredentialKinds.Agent
            ? "organization.agents.manage"
            : "organization.service_identities.manage";
        var decision = _authorization.Authorize(
            actor,
            HostedRouteKinds.TokenManagement,
            accountId,
            organizationId,
            permission);
        if (!decision.Allowed)
        {
            await RecordDeniedAsync(
                credentialId,
                accountId,
                organizationId,
                decision.ErrorCode ?? HostedIdentityErrorCodes.ControlPlaneForbidden,
                cancellationToken).ConfigureAwait(false);
            throw new HostedIdentityException(
                decision.ErrorCode ?? HostedIdentityErrorCodes.ControlPlaneForbidden,
                403,
                decision.Reason ?? "The actor cannot manage organization credentials.");
        }
    }

    private static HostedPrincipal ToPrincipal(HostedCredentialRecord record) => new()
    {
        PrincipalId = record.CredentialId,
        PrincipalType = record.Kind switch
        {
            HostedCredentialKinds.Agent => HostedPrincipalTypes.Agent,
            HostedCredentialKinds.ApiToken => HostedPrincipalTypes.ApiToken,
            _ => HostedPrincipalTypes.ServiceIdentity,
        },
        AccountId = record.AccountId,
        OrganizationId = record.OrganizationId,
        Scopes = record.Scopes,
        Permissions = record.Scopes,
        ServiceIdentityId = record.ServiceIdentityId,
        AgentId = record.AgentId,
    };

    private static string RequireKind(string kind)
    {
        if (!HostedCredentialKinds.All.Contains(kind, StringComparer.Ordinal))
        {
            throw new HostedIdentityException(
                HostedIdentityErrorCodes.InvalidConfiguration,
                400,
                "The hosted credential kind is not valid.");
        }

        return kind;
    }

    private static string RequireText(string? value, string name, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > maxLength)
        {
            throw new HostedIdentityException(
                HostedIdentityErrorCodes.InvalidConfiguration,
                400,
                $"{name} is required and must be bounded.");
        }

        return value;
    }

    private static IReadOnlyList<string> NormalizeScopes(
        string kind,
        IReadOnlyList<string>? requested)
    {
        var scopes = requested ?? [];
        if (kind == HostedCredentialKinds.Agent)
        {
            if (scopes.Any(scope => scope is "approve" or "approval" or "admin"))
            {
                throw ApprovalDenied();
            }

            if (scopes.Any(scope =>
                    !HostedCredentialScopes.AgentFixed.Contains(scope, StringComparer.Ordinal)))
            {
                throw new HostedIdentityException(
                    HostedIdentityErrorCodes.InvalidConfiguration,
                    400,
                    "Agent credentials only allow the fixed read and agent scopes.");
            }

            return HostedCredentialScopes.AgentFixed;
        }

        if (scopes.Count == 0)
        {
            throw new HostedIdentityException(
                HostedIdentityErrorCodes.InvalidConfiguration,
                400,
                "At least one scope is required.");
        }

        if (scopes.Any(scope => !HostedCredentialScopes.Allowed.Contains(scope)))
        {
            throw new HostedIdentityException(
                HostedIdentityErrorCodes.InvalidConfiguration,
                400,
                "The credential contains an unknown scope.");
        }

        return scopes.Distinct(StringComparer.Ordinal).ToArray();
    }

    private static string GenerateToken(string kind)
    {
        var prefix = kind switch
        {
            HostedCredentialKinds.Agent => "cf_agt_",
            HostedCredentialKinds.ApiToken => "cf_api_",
            _ => "cf_svc_",
        };
        var bytes = RandomNumberGenerator.GetBytes(32);
        return prefix + Convert.ToBase64String(bytes)
            .Replace('+', '-')
            .Replace('/', '_')
            .TrimEnd('=');
    }

    private static string HashToken(string token) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token))).ToLowerInvariant();

    private static HostedIdentityException InvalidCredential() =>
        new(HostedIdentityErrorCodes.CredentialInvalid, 401, "The hosted credential is not valid.");

    private static HostedIdentityException Expired() =>
        new(HostedIdentityErrorCodes.CredentialExpired, 401, "The hosted credential has expired.");

    private static HostedIdentityException Revoked() =>
        new(HostedIdentityErrorCodes.CredentialRevoked, 401, "The hosted credential has been revoked.");

    private static HostedIdentityException CrossTenant() =>
        new(HostedIdentityErrorCodes.CrossTenantDenied, 403, "The hosted credential is bound to another tenant.");

    private static HostedIdentityException ApprovalDenied() =>
        new(HostedIdentityErrorCodes.ApprovalDenied, 403, "This hosted credential cannot approve.");

    private sealed class StoredCredential(HostedCredentialRecord record, string tokenHash)
    {
        public HostedCredentialRecord Record { get; set; } = record;

        public string TokenHash { get; set; } = tokenHash;
    }
}
