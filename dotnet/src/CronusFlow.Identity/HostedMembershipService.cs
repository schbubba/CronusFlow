using System.Security.Cryptography;
using System.Text;
using CronusFlow.Platform;

namespace CronusFlow.Identity;

public sealed record HostedUserClaims(
    string Issuer,
    string Subject,
    string Email,
    bool EmailVerified,
    string DisplayName);

public static class HostedInvitationStatuses
{
    public const string Pending = "pending";
    public const string Accepted = "accepted";
    public const string Revoked = "revoked";
    public const string Expired = "expired";
    public static readonly string[] All = [Pending, Accepted, Revoked, Expired];
}

public static class HostedMembershipErrorCodes
{
    public const string InvalidClaims = "invalid_claims";
    public const string OwnerConsentRequired = "owner_consent_required";
    public const string MemberNotActive = "member_not_active";
    public const string MembershipNotAuthorized = "membership_not_authorized";
}

public sealed record CreateHostedInvitationRequest
{
    public required string AccountId { get; init; }

    public string? OrganizationId { get; init; }

    public required string Email { get; init; }

    public required string Role { get; init; }

    public required string InvitedByMemberId { get; init; }

    public string? ConsentReference { get; init; }

    public TimeSpan? Lifetime { get; init; }
}

public sealed record HostedInvitationRecord
{
    public required string InvitationId { get; init; }

    public required string AccountId { get; init; }

    public string? OrganizationId { get; init; }

    public required string Email { get; init; }

    public required string Role { get; init; }

    public required string InvitedByMemberId { get; init; }

    public string? ConsentReference { get; init; }

    public required string Status { get; init; }

    public required DateTimeOffset CreatedAt { get; init; }

    public required DateTimeOffset ExpiresAt { get; init; }

    public DateTimeOffset? AcceptedAt { get; init; }

    public string? AcceptedByUserId { get; init; }

    public DateTimeOffset? RevokedAt { get; init; }

    public string? RevokedByMemberId { get; init; }

    public int RowVersion { get; init; }
}

public sealed record HostedInvitationCreated(
    HostedInvitationRecord Invitation,
    string? Token,
    bool Created);

public sealed record HostedMembershipProvisionResult(
    string AccountId,
    string UserId,
    string MemberId,
    AccountMemberRecord Member,
    AccountRoleAssignmentRecord RoleAssignment,
    bool MemberCreated,
    bool MembershipAccepted,
    bool RoleCreated,
    bool OrganizationLinked,
    string? InvitationId = null);

public sealed class HostedMembershipService : IHostedMembershipQuery
{
    private static readonly TimeSpan DefaultInvitationLifetime = TimeSpan.FromDays(7);
    private readonly AccountService _accounts;
    private readonly IPlatformClock _clock;
    private readonly object _invitationLock = new();
    private readonly Dictionary<string, StoredInvitation> _invitations = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _invitationByTokenHash = new(StringComparer.Ordinal);
    private readonly IHostedAuditSink? _auditSink;
    private readonly IHostedOrganizationRoleResolver? _organizationRoles;

    public HostedMembershipService(
        AccountService accounts,
        IPlatformClock clock,
        IHostedAuditSink? auditSink = null,
        IHostedOrganizationRoleResolver? organizationRoles = null)
    {
        _accounts = accounts ?? throw new ArgumentNullException(nameof(accounts));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _auditSink = auditSink;
        _organizationRoles = organizationRoles;
    }

    public async Task<HostedMembershipProvisionResult> ProvisionFromClaimsAsync(
        HostedUserClaims claims,
        string accountId,
        string? organizationId,
        string role,
        string? ownerConsentReference = null,
        CancellationToken cancellationToken = default)
    {
        var verified = ValidateClaims(claims);
        var normalizedRole = ValidateRole(role);
        var normalizedAccountId = RequireId(accountId, nameof(accountId));
        var normalizedOrganizationId = organizationId is null
            ? null
            : RequireId(organizationId, nameof(organizationId));
        await EnsureAccountCanProvisionAsync(normalizedAccountId, cancellationToken).ConfigureAwait(false);
        var userId = HostedUserIds.Derive(verified.Issuer, verified.Subject);
        return await ProvisionAsync(
            verified,
            userId,
            normalizedAccountId,
            normalizedOrganizationId,
            normalizedRole,
            ownerConsentReference,
            invitationId: null,
            cancellationToken).ConfigureAwait(false);
    }

    public async Task<HostedInvitationCreated> CreateInvitationAsync(
        CreateHostedInvitationRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var accountId = RequireId(request.AccountId, nameof(request.AccountId));
        var organizationId = request.OrganizationId is null
            ? null
            : RequireId(request.OrganizationId, nameof(request.OrganizationId));
        var inviterMemberId = RequireId(request.InvitedByMemberId, nameof(request.InvitedByMemberId));
        var email = NormalizeEmail(request.Email);
        var role = ValidateRole(request.Role);
        var now = _clock.UtcNow;
        await EnsureAccountCanProvisionAsync(accountId, cancellationToken).ConfigureAwait(false);
        await EnsureInviterCanInviteAsync(accountId, inviterMemberId, role, cancellationToken)
            .ConfigureAwait(false);
        var consentReference = NormalizeOwnerConsentReference(accountId, request.ConsentReference);
        if (role == AccountRoles.AccountOwner && consentReference is null)
        {
            throw new HostedIdentityException(
                HostedMembershipErrorCodes.OwnerConsentRequired,
                403,
                "An account-owner invitation requires the existing owner's consent reference.");
        }

        var expiresAt = now + (request.Lifetime ?? DefaultInvitationLifetime);
        if (request.Lifetime is { } lifetime && lifetime <= TimeSpan.Zero)
        {
            throw new HostedIdentityException(
                HostedIdentityErrorCodes.InvitationInvalid,
                400,
                "The invitation lifetime must be greater than zero.");
        }

        HostedInvitationCreated created;
        lock (_invitationLock)
        {
            var pending = _invitations.Values
                .Where(item => item.Record.AccountId == accountId
                    && item.Record.Status == HostedInvitationStatuses.Pending
                    && string.Equals(item.Record.Email, email, StringComparison.Ordinal)
                    && string.Equals(item.Record.Role, role, StringComparison.Ordinal))
                .OrderBy(item => item.Record.CreatedAt)
                .FirstOrDefault();
            if (pending is not null)
            {
                if (pending.Record.ExpiresAt > now)
                {
                    return new HostedInvitationCreated(
                        pending.Record,
                        Token: null,
                        Created: false);
                }

                pending.Record = pending.Record with { Status = HostedInvitationStatuses.Expired };
            }

            var token = CreateToken();
            var record = new HostedInvitationRecord
            {
                InvitationId = $"hinv_{Guid.NewGuid():N}",
                AccountId = accountId,
                OrganizationId = organizationId,
                Email = email,
                Role = role,
                InvitedByMemberId = inviterMemberId,
                ConsentReference = consentReference,
                Status = HostedInvitationStatuses.Pending,
                CreatedAt = now,
                ExpiresAt = expiresAt,
                RowVersion = 1,
            };
            var tokenHash = HashToken(token);
            _invitations.Add(record.InvitationId, new StoredInvitation(record));
            _invitationByTokenHash[tokenHash] = record.InvitationId;
            created = new HostedInvitationCreated(record, token, Created: true);
        }

        if (_auditSink is not null && created.Created)
        {
            var audit = HostedAuditEvents.Create(
                now,
                PlatformActor.System("hosted-membership"),
                "hosted.invitation.created",
                "hosted_invitation",
                created.Invitation.InvitationId,
                created.Invitation.AccountId,
                created.Invitation.OrganizationId,
                PlatformAuditOutcomes.Succeeded,
                metadataJson: $"{{\"role\":\"{created.Invitation.Role}\"}}");
            await _auditSink.RecordAsync(audit, cancellationToken).ConfigureAwait(false);
        }

        return created;
    }

    public async Task<HostedMembershipProvisionResult> AcceptInvitationAsync(
        string token,
        HostedUserClaims claims,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            throw new HostedIdentityException(
                HostedIdentityErrorCodes.InvitationInvalid,
                400,
                "The invitation token is invalid.");
        }

        var verified = ValidateClaims(claims);
        var tokenHash = HashToken(token.Trim());
        var stored = RequireStoredInvitationByTokenHash(tokenHash);
        var record = stored.Record;
        var now = _clock.UtcNow;
        if (record.Status == HostedInvitationStatuses.Pending && record.ExpiresAt <= now)
        {
            UpdateInvitation(record.InvitationId, item => item with
            {
                Status = HostedInvitationStatuses.Expired,
                RowVersion = item.RowVersion + 1,
            });
            throw new HostedIdentityException(
                HostedIdentityErrorCodes.InvitationExpired,
                410,
                "The invitation has expired.");
        }

        if (record.Status == HostedInvitationStatuses.Expired)
        {
            throw new HostedIdentityException(
                HostedIdentityErrorCodes.InvitationExpired,
                410,
                "The invitation has expired.");
        }

        if (record.Status is HostedInvitationStatuses.Accepted or HostedInvitationStatuses.Revoked)
        {
            throw new HostedIdentityException(
                HostedIdentityErrorCodes.InvitationInvalid,
                400,
                "The invitation is no longer pending.");
        }

        if (!string.Equals(record.Email, verified.Email, StringComparison.Ordinal))
        {
            throw new HostedIdentityException(
                HostedIdentityErrorCodes.InvitationEmailMismatch,
                403,
                "The verified email address does not match the invitation.");
        }

        await EnsureAccountCanProvisionAsync(record.AccountId, cancellationToken).ConfigureAwait(false);
        var userId = HostedUserIds.Derive(verified.Issuer, verified.Subject);
        var result = await ProvisionAsync(
            verified,
            userId,
            record.AccountId,
            record.OrganizationId,
            record.Role,
            record.ConsentReference,
            record.InvitationId,
            cancellationToken).ConfigureAwait(false);

        UpdateInvitation(record.InvitationId, item => item with
        {
            Status = HostedInvitationStatuses.Accepted,
            AcceptedAt = now,
            AcceptedByUserId = userId,
            RowVersion = item.RowVersion + 1,
        });
        if (_auditSink is not null)
        {
            var audit = HostedAuditEvents.Create(
                now,
                PlatformActor.Customer(userId),
                "hosted.invitation.accepted",
                "hosted_invitation",
                record.InvitationId,
                record.AccountId,
                record.OrganizationId,
                PlatformAuditOutcomes.Succeeded,
                metadataJson: $"{{\"role\":\"{record.Role}\"}}");
            await _auditSink.RecordAsync(audit, cancellationToken).ConfigureAwait(false);
        }

        return result;
    }

    public async Task<HostedInvitationRecord> RevokeInvitationAsync(
        string invitationId,
        string actorMemberId,
        CancellationToken cancellationToken = default)
    {
        var id = RequireId(invitationId, nameof(invitationId));
        var actorId = RequireId(actorMemberId, nameof(actorMemberId));
        var record = GetInvitationRecord(id)
            ?? throw new HostedIdentityException(
                HostedIdentityErrorCodes.InvitationInvalid,
                404,
                "The invitation was not found.");
        if (record.Status == HostedInvitationStatuses.Revoked)
        {
            return record;
        }

        if (record.Status == HostedInvitationStatuses.Accepted)
        {
            throw new HostedIdentityException(
                HostedIdentityErrorCodes.InvitationInvalid,
                409,
                "An accepted invitation cannot be revoked.");
        }

        if (record.Status == HostedInvitationStatuses.Expired || record.ExpiresAt <= _clock.UtcNow)
        {
            UpdateInvitation(record.InvitationId, item => item with
            {
                Status = HostedInvitationStatuses.Expired,
                RowVersion = item.RowVersion + 1,
            });
            throw new HostedIdentityException(
                HostedIdentityErrorCodes.InvitationExpired,
                410,
                "The invitation has expired.");
        }

        await EnsureActorCanManageInvitationAsync(record.AccountId, actorId, cancellationToken)
            .ConfigureAwait(false);
        var now = _clock.UtcNow;
        var revoked = UpdateInvitation(record.InvitationId, item => item with
        {
            Status = HostedInvitationStatuses.Revoked,
            RevokedAt = now,
            RevokedByMemberId = actorId,
            RowVersion = item.RowVersion + 1,
        });
        if (_auditSink is not null)
        {
            var audit = HostedAuditEvents.Create(
                now,
                PlatformActor.Customer(actorId),
                "hosted.invitation.revoked",
                "hosted_invitation",
                record.InvitationId,
                record.AccountId,
                record.OrganizationId,
                PlatformAuditOutcomes.Succeeded,
                metadataJson: $"{{\"role\":\"{record.Role}\"}}");
            await _auditSink.RecordAsync(audit, cancellationToken).ConfigureAwait(false);
        }

        return revoked;
    }

    public Task<HostedInvitationRecord?> GetInvitationAsync(
        string invitationId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(GetInvitationRecord(RequireId(invitationId, nameof(invitationId))));
    }

    public Task<IReadOnlyList<HostedInvitationRecord>> ListInvitationsAsync(
        string accountId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var id = RequireId(accountId, nameof(accountId));
        lock (_invitationLock)
        {
            IReadOnlyList<HostedInvitationRecord> records = _invitations.Values
                .Select(item => item.Record)
                .Where(item => item.AccountId == id)
                .OrderBy(item => item.CreatedAt)
                .ThenBy(item => item.InvitationId, StringComparer.Ordinal)
                .ToArray();
            return Task.FromResult(records);
        }
    }

    public async Task<IReadOnlyList<HostedMeMembership>> ListForUserAsync(
        string userId,
        CancellationToken cancellationToken = default)
    {
        var normalizedUserId = RequireId(userId, nameof(userId));
        var accounts = await _accounts.ListAccountsAsync(1000, cancellationToken).ConfigureAwait(false);
        var memberships = new List<HostedMeMembership>();
        foreach (var account in accounts.OrderBy(item => item.AccountId, StringComparer.Ordinal))
        {
            var members = await _accounts.ListMembersAsync(account.AccountId, cancellationToken)
                .ConfigureAwait(false);
            var member = members.FirstOrDefault(item =>
                item.Status == AccountMemberStatuses.Active
                && string.Equals(item.UserId, normalizedUserId, StringComparison.Ordinal));
            if (member is null)
            {
                continue;
            }

            var assignments = await _accounts
                .ListRoleAssignmentsAsync(account.AccountId, member.AccountMemberId, cancellationToken)
                .ConfigureAwait(false);
            var roles = assignments
                .Where(item => item.RevokedAt is null)
                .Select(item => item.Role)
                .Distinct(StringComparer.Ordinal)
                .OrderBy(role => role, StringComparer.Ordinal)
                .ToArray();
            var links = await _accounts.ListOrganizationLinksAsync(account.AccountId, cancellationToken)
                .ConfigureAwait(false);
            var organizations = new List<HostedMeOrganization>();
            foreach (var link in links
                .Where(item => item.Status != AccountOrganizationStatuses.Removed)
                .OrderBy(item => item.OrganizationId, StringComparer.Ordinal))
            {
                var organizationRoles = _organizationRoles is null
                    ? []
                    : await _organizationRoles.GetRolesAsync(
                            normalizedUserId,
                            account.AccountId,
                            link.OrganizationId,
                            cancellationToken)
                        .ConfigureAwait(false);
                organizations.Add(new HostedMeOrganization(
                    link.OrganizationId,
                    link.OrganizationId,
                    Description: null,
                    OwnerUserId: string.Empty,
                    link.Status,
                    ParentOrganizationId: null,
                    link.Status == AccountOrganizationStatuses.Active,
                    Roles: organizationRoles
                        .Distinct(StringComparer.Ordinal)
                        .OrderBy(role => role, StringComparer.Ordinal)
                        .ToArray()));
            }
            memberships.Add(new HostedMeMembership(
                account.AccountId,
                account.DisplayName,
                member.AccountMemberId,
                member.Status,
                roles,
                organizations.ToArray()));
        }

        return memberships;
    }

    private async Task<HostedMembershipProvisionResult> ProvisionAsync(
        ValidatedClaims claims,
        string userId,
        string accountId,
        string? organizationId,
        string role,
        string? ownerConsentReference,
        string? invitationId,
        CancellationToken cancellationToken)
    {
        var actor = PlatformActor.System("hosted-membership");
        var members = await _accounts.ListMembersAsync(accountId, cancellationToken).ConfigureAwait(false);
        var member = members.FirstOrDefault(item =>
            string.Equals(item.UserId, userId, StringComparison.Ordinal));
        if (member is not null
            && member.Status is not (AccountMemberStatuses.Invited or AccountMemberStatuses.Active))
        {
            throw new HostedIdentityException(
                HostedMembershipErrorCodes.MemberNotActive,
                403,
                "The account member is suspended or removed and cannot be provisioned.");
        }

        var targetMemberId = member?.AccountMemberId ?? DeriveMemberId(accountId, userId);
        var assignments = member is null
            ? Array.Empty<AccountRoleAssignmentRecord>()
            : (await _accounts
                .ListRoleAssignmentsAsync(accountId, member.AccountMemberId, cancellationToken)
                .ConfigureAwait(false)).ToArray();
        var existingRole = assignments.FirstOrDefault(item =>
            item.RevokedAt is null
            && string.Equals(item.Role, role, StringComparison.Ordinal));
        if (existingRole is null && role == AccountRoles.AccountOwner)
        {
            await EnsureOwnerConsentAsync(
                accountId,
                targetMemberId,
                ownerConsentReference,
                cancellationToken).ConfigureAwait(false);
        }

        var memberCreated = false;
        var membershipAccepted = false;
        if (member is null)
        {
            member = await _accounts.AddMemberAsync(
                new AddAccountMemberRequest(actor, accountId, targetMemberId, userId),
                cancellationToken).ConfigureAwait(false);
            memberCreated = true;
            member = await _accounts.AcceptMembershipAsync(
                new AcceptAccountMembershipRequest(actor, accountId, targetMemberId),
                cancellationToken).ConfigureAwait(false);
            membershipAccepted = true;
        }
        else if (member.Status == AccountMemberStatuses.Invited)
        {
            member = await _accounts.AcceptMembershipAsync(
                new AcceptAccountMembershipRequest(actor, accountId, targetMemberId),
                cancellationToken).ConfigureAwait(false);
            membershipAccepted = true;
        }

        AccountRoleAssignmentRecord roleAssignment;
        var roleCreated = false;
        if (existingRole is not null)
        {
            roleAssignment = existingRole;
        }
        else
        {
            roleAssignment = await _accounts.GrantRoleAsync(
                new GrantAccountRoleRequest(
                    actor,
                    accountId,
                    targetMemberId,
                    role,
                    invitationId is null ? "hosted_claim_provisioning" : $"invitation:{invitationId}"),
                cancellationToken).ConfigureAwait(false);
            roleCreated = true;
        }

        var organizationLinked = false;
        if (organizationId is not null)
        {
            organizationLinked = await EnsureOrganizationLinkAsync(
                actor,
                accountId,
                organizationId,
                cancellationToken).ConfigureAwait(false);
        }

        if (_auditSink is not null
            && (memberCreated || membershipAccepted || roleCreated || organizationLinked))
        {
            var metadata = $"{{\"role\":\"{role}\",\"memberCreated\":"
                + (memberCreated ? "true" : "false")
                + ",\"roleCreated\":" + (roleCreated ? "true" : "false")
                + ",\"organizationLinked\":" + (organizationLinked ? "true" : "false")
                + "}";
            var audit = HostedAuditEvents.Create(
                _clock.UtcNow,
                actor,
                "hosted.membership.provisioned",
                "account_member",
                member.AccountMemberId,
                accountId,
                organizationId,
                PlatformAuditOutcomes.Succeeded,
                reason: invitationId,
                metadataJson: metadata);
            await _auditSink.RecordAsync(audit, cancellationToken).ConfigureAwait(false);
        }

        return new HostedMembershipProvisionResult(
            accountId,
            userId,
            member.AccountMemberId,
            member,
            roleAssignment,
            memberCreated,
            membershipAccepted,
            roleCreated,
            organizationLinked,
            invitationId);
    }

    private async Task EnsureOwnerConsentAsync(
        string accountId,
        string newOwnerMemberId,
        string? consentReference,
        CancellationToken cancellationToken)
    {
        var members = await _accounts.ListMembersAsync(accountId, cancellationToken).ConfigureAwait(false);
        var existingOwner = false;
        foreach (var member in members.Where(item =>
                     item.Status == AccountMemberStatuses.Active
                     && item.AccountMemberId != newOwnerMemberId))
        {
            var roles = await _accounts
                .ListRoleAssignmentsAsync(accountId, member.AccountMemberId, cancellationToken)
                .ConfigureAwait(false);
            if (roles.Any(item =>
                    item.RevokedAt is null
                    && item.Role == AccountRoles.AccountOwner))
            {
                existingOwner = true;
                break;
            }
        }

        if (existingOwner && NormalizeOwnerConsentReference(accountId, consentReference) is null)
        {
            throw new HostedIdentityException(
                HostedMembershipErrorCodes.OwnerConsentRequired,
                403,
                "Adding another account owner requires owner consent.");
        }
    }

    private static string? NormalizeOwnerConsentReference(string accountId, string? consentReference)
    {
        var normalized = NormalizeOptionalText(consentReference, 256);
        if (normalized is null)
        {
            return null;
        }

        var prefix = $"{accountId}:";
        if (!normalized.StartsWith(prefix, StringComparison.Ordinal)
            || normalized.Length < prefix.Length + 3)
        {
            throw new HostedIdentityException(
                HostedMembershipErrorCodes.OwnerConsentRequired,
                403,
                "Owner consent must be scoped to the account as '<accountId>:<reference>'.");
        }

        return normalized;
    }

    private async Task<bool> EnsureOrganizationLinkAsync(
        PlatformActor actor,
        string accountId,
        string organizationId,
        CancellationToken cancellationToken)
    {
        var links = await _accounts.ListOrganizationLinksAsync(accountId, cancellationToken)
            .ConfigureAwait(false);
        var matching = links.FirstOrDefault(item => item.OrganizationId == organizationId);
        if (matching is not null)
        {
            if (matching.Status == AccountOrganizationStatuses.Disabled)
            {
                throw new HostedIdentityException(
                    HostedIdentityErrorCodes.OrganizationDisabled,
                    403,
                    "The organization link is disabled.");
            }

            if (matching.Status == AccountOrganizationStatuses.Removed)
            {
                throw new HostedIdentityException(
                    HostedIdentityErrorCodes.OrganizationDisabled,
                    403,
                    "The organization link was removed.");
            }

            return false;
        }

        var hasPrimary = links.Any(item =>
            item.Status == AccountOrganizationStatuses.Active
            && item.Relationship == AccountOrganizationRelationships.Primary);
        try
        {
            await _accounts.LinkOrganizationAsync(
                new LinkOrganizationRequest(
                    actor,
                    accountId,
                    organizationId,
                    hasPrimary
                        ? AccountOrganizationRelationships.Subordinate
                        : AccountOrganizationRelationships.Primary),
                cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (PlatformConflictException conflict)
            when (conflict.Code == "organization_already_linked")
        {
            throw new HostedIdentityException(
                HostedIdentityErrorCodes.CrossTenantDenied,
                403,
                "The organization is linked to another account.");
        }
    }

    private async Task EnsureAccountCanProvisionAsync(
        string accountId,
        CancellationToken cancellationToken)
    {
        var account = await _accounts.GetAccountAsync(accountId, cancellationToken).ConfigureAwait(false);
        if (account.Status == AccountStatuses.Suspended)
        {
            throw new HostedIdentityException(
                HostedIdentityErrorCodes.AccountSuspended,
                403,
                "The account is suspended.");
        }

        if (account.Status is AccountStatuses.Terminating or AccountStatuses.Terminated or AccountStatuses.Deleted)
        {
            throw new HostedIdentityException(
                HostedIdentityErrorCodes.TenantForbidden,
                403,
                "The account cannot accept memberships.");
        }
    }

    private async Task EnsureInviterCanInviteAsync(
        string accountId,
        string inviterMemberId,
        string role,
        CancellationToken cancellationToken)
    {
        var members = await _accounts.ListMembersAsync(accountId, cancellationToken).ConfigureAwait(false);
        var inviter = members.FirstOrDefault(item =>
            item.AccountMemberId == inviterMemberId
            && item.Status == AccountMemberStatuses.Active);
        if (inviter is null)
        {
            throw new HostedIdentityException(
                HostedMembershipErrorCodes.MembershipNotAuthorized,
                403,
                "The inviting account member is not active in this account.");
        }

        var roles = await GetActiveRolesAsync(accountId, inviterMemberId, cancellationToken)
            .ConfigureAwait(false);
        var allowed = role == AccountRoles.AccountOwner
            ? roles.Contains(AccountRoles.AccountOwner, StringComparer.Ordinal)
            : roles.Any(item =>
                item is AccountRoles.AccountOwner or AccountRoles.AccountAdmin);
        if (!allowed)
        {
            throw new HostedIdentityException(
                HostedMembershipErrorCodes.MembershipNotAuthorized,
                403,
                "The inviting member does not have permission for this role.");
        }
    }

    private async Task EnsureActorCanManageInvitationAsync(
        string accountId,
        string actorMemberId,
        CancellationToken cancellationToken)
    {
        var members = await _accounts.ListMembersAsync(accountId, cancellationToken).ConfigureAwait(false);
        var actor = members.FirstOrDefault(item =>
            item.AccountMemberId == actorMemberId
            && item.Status == AccountMemberStatuses.Active);
        if (actor is null)
        {
            throw new HostedIdentityException(
                HostedMembershipErrorCodes.MembershipNotAuthorized,
                403,
                "The account member is not active in this account.");
        }

        var roles = await GetActiveRolesAsync(accountId, actorMemberId, cancellationToken)
            .ConfigureAwait(false);
        if (!roles.Any(item => item is AccountRoles.AccountOwner or AccountRoles.AccountAdmin))
        {
            throw new HostedIdentityException(
                HostedMembershipErrorCodes.MembershipNotAuthorized,
                403,
                "Only an account owner or account admin can revoke invitations.");
        }
    }

    private async Task<IReadOnlyList<string>> GetActiveRolesAsync(
        string accountId,
        string memberId,
        CancellationToken cancellationToken)
    {
        var assignments = await _accounts
            .ListRoleAssignmentsAsync(accountId, memberId, cancellationToken)
            .ConfigureAwait(false);
        return assignments
            .Where(item => item.RevokedAt is null)
            .Select(item => item.Role)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
    }

    private HostedInvitationRecord? GetInvitationRecord(string invitationId)
    {
        lock (_invitationLock)
        {
            return _invitations.TryGetValue(invitationId, out var stored) ? stored.Record : null;
        }
    }

    private StoredInvitation RequireStoredInvitationByTokenHash(string tokenHash)
    {
        lock (_invitationLock)
        {
            if (!_invitationByTokenHash.TryGetValue(tokenHash, out var invitationId)
                || !_invitations.TryGetValue(invitationId, out var stored))
            {
                throw new HostedIdentityException(
                    HostedIdentityErrorCodes.InvitationInvalid,
                    400,
                    "The invitation token is invalid.");
            }

            return stored;
        }
    }

    private HostedInvitationRecord UpdateInvitation(
        string invitationId,
        Func<HostedInvitationRecord, HostedInvitationRecord> update)
    {
        lock (_invitationLock)
        {
            if (!_invitations.TryGetValue(invitationId, out var stored))
            {
                throw new HostedIdentityException(
                    HostedIdentityErrorCodes.InvitationInvalid,
                    404,
                    "The invitation was not found.");
            }

            stored.Record = update(stored.Record);
            return stored.Record;
        }
    }

    private static ValidatedClaims ValidateClaims(HostedUserClaims claims)
    {
        ArgumentNullException.ThrowIfNull(claims);
        if (!claims.EmailVerified)
        {
            throw new HostedIdentityException(
                HostedIdentityErrorCodes.EmailUnverified,
                403,
                "A verified email address is required.");
        }

        var issuer = NormalizeRequiredText(claims.Issuer, 256);
        var subject = NormalizeRequiredText(claims.Subject, 512);
        var email = NormalizeEmail(claims.Email);
        var displayName = NormalizeOptionalText(claims.DisplayName, 200) ?? email;
        return new ValidatedClaims(issuer, subject, email, displayName);
    }

    private static string ValidateRole(string role)
    {
        var normalized = (role ?? string.Empty).Trim();
        if (!AccountRoles.All.Contains(normalized, StringComparer.Ordinal))
        {
            throw new HostedIdentityException(
                HostedIdentityErrorCodes.UnknownRole,
                400,
                "The role must be a Phase 1 account role.");
        }

        return normalized;
    }

    private static string RequireId(string? value, string name)
    {
        try
        {
            return PlatformRules.RequireId(value, name);
        }
        catch (PlatformValidationException ex)
        {
            throw new HostedIdentityException(
                HostedMembershipErrorCodes.InvalidClaims,
                400,
                ex.Message);
        }
    }

    private static string NormalizeRequiredText(string? value, int maxLength)
    {
        var normalized = NormalizeOptionalText(value, maxLength);
        if (normalized is null)
        {
            throw new HostedIdentityException(
                HostedMembershipErrorCodes.InvalidClaims,
                400,
                "Verified identity claims are incomplete.");
        }

        return normalized;
    }

    private static string? NormalizeOptionalText(string? value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var normalized = value.Trim();
        if (normalized.Length > maxLength)
        {
            throw new HostedIdentityException(
                HostedMembershipErrorCodes.InvalidClaims,
                400,
                "A supplied value is too long.");
        }

        return normalized;
    }

    private static string NormalizeEmail(string? email)
    {
        var normalized = (email ?? string.Empty).Trim().ToLowerInvariant();
        if (normalized.Length == 0
            || normalized.Length > 320
            || normalized.Count(character => character == '@') != 1
            || normalized.StartsWith('@')
            || normalized.EndsWith('@')
            || normalized.Any(char.IsWhiteSpace))
        {
            throw new HostedIdentityException(
                HostedIdentityErrorCodes.EmailUnverified,
                403,
                "A valid email address is required.");
        }

        return normalized;
    }

    private static string DeriveMemberId(string accountId, string userId)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes($"{accountId}\n{userId}"));
        return $"amem_{Convert.ToHexString(bytes).ToLowerInvariant()[..24]}";
    }

    private static string CreateToken()
    {
        var bytes = RandomNumberGenerator.GetBytes(32);
        return Convert.ToBase64String(bytes)
            .Replace('+', '-')
            .Replace('/', '_')
            .TrimEnd('=');
    }

    private static string HashToken(string token)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(token));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    private sealed record ValidatedClaims(
        string Issuer,
        string Subject,
        string Email,
        string DisplayName);

    private sealed class StoredInvitation(HostedInvitationRecord record)
    {
        public HostedInvitationRecord Record { get; set; } = record;
    }
}
