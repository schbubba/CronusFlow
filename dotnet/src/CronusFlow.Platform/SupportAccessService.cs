namespace CronusFlow.Platform;

public sealed class SupportAccessService
{
    private static readonly string[] RequestRoles =
        [PlatformRoles.PlatformOwner, PlatformRoles.PlatformAdmin, PlatformRoles.PlatformSupport];

    private static readonly string[] ApprovalRoles =
        [PlatformRoles.PlatformOwner, PlatformRoles.PlatformAdmin];

    private readonly ISupportAccessGrantRepository _grants;
    private readonly IAccountRepository _accounts;
    private readonly PlatformOperatorService _operators;
    private readonly IPlatformClock _clock;

    public SupportAccessService(
        ISupportAccessGrantRepository grants,
        IAccountRepository accounts,
        PlatformOperatorService operators,
        IPlatformClock clock)
    {
        _grants = grants;
        _accounts = accounts;
        _operators = operators;
        _clock = clock;
    }

    public async Task<SupportAccessGrantRecord> RequestAsync(
        RequestSupportAccessRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var actor = PlatformRules.RequireOperatorActor(request.Actor);
        await _operators.RequireRoleAsync(actor.ActorId, RequestRoles, cancellationToken).ConfigureAwait(false);
        var now = _clock.UtcNow;
        var grantId = request.GrantId is null
            ? PlatformRules.NewId("sup")
            : PlatformRules.RequireId(request.GrantId, nameof(request.GrantId));
        var accountId = PlatformRules.RequireId(request.AccountId, nameof(request.AccountId));
        var scope = PlatformRules.RequireChoice(request.Scope, nameof(request.Scope), SupportAccessScopes.All);
        var reason = PlatformRules.RequireText(request.Reason, "reason", PlatformLimits.MaxReasonLength);
        var account = await _accounts.GetAccountAsync(accountId, cancellationToken).ConfigureAwait(false)
            ?? throw new PlatformNotFoundException("Customer account was not found.");
        if (account.Status == AccountStatuses.Deleted)
        {
            throw new PlatformValidationException("Support access cannot be granted for a deleted account.");
        }

        string? organizationId = null;
        if (scope is SupportAccessScopes.OrganizationRead or SupportAccessScopes.OrganizationWrite)
        {
            organizationId = PlatformRules.RequireId(request.OrganizationId, nameof(request.OrganizationId));
            var links = await _accounts.ListOrganizationLinksAsync(accountId, cancellationToken).ConfigureAwait(false);
            var link = links.FirstOrDefault(item =>
                item.OrganizationId == organizationId
                && item.Status != AccountOrganizationStatuses.Removed);
            if (link is null)
            {
                throw new PlatformConflictException(
                    "The organization must belong to the account scope.",
                    "organization_scope_required");
            }
        }
        else if (request.OrganizationId is not null)
        {
            throw new PlatformValidationException("This support access scope cannot set an organization.");
        }

        string? consentByUserId = null;
        string? consentReference = null;
        if (scope == SupportAccessScopes.OrganizationWrite)
        {
            consentByUserId = PlatformRules.RequireId(
                request.CustomerConsentByUserId,
                nameof(request.CustomerConsentByUserId));
            consentReference = PlatformRules.RequireText(
                request.ConsentReference,
                nameof(request.ConsentReference),
                256);
        }
        else if (request.CustomerConsentByUserId is not null || request.ConsentReference is not null)
        {
            throw new PlatformValidationException("Consent fields are only accepted for organization_write support access.");
        }

        if (request.ExpiresAt is not null && request.ExpiresAt <= now)
        {
            throw new PlatformValidationException("Support access expiry must be in the future.");
        }

        if (request.StartsAt is not null
            && request.ExpiresAt is not null
            && request.ExpiresAt <= request.StartsAt)
        {
            throw new PlatformValidationException("Support access expiry must be after its start time.");
        }

        var grant = new SupportAccessGrantRecord(
            grantId,
            accountId,
            organizationId,
            scope,
            reason,
            actor.ActorId,
            null,
            consentByUserId,
            consentReference,
            SupportAccessGrantStatuses.Requested,
            request.StartsAt,
            request.ExpiresAt,
            now,
            null,
            1);
        var audit = PlatformRules.Audit(
            now,
            actor,
            "support_grant.requested",
            "support_access_grant",
            grantId,
            accountId: accountId,
            organizationId: organizationId,
            reason: reason,
            metadataJson: $"{{\"scope\":\"{scope}\"}}");
        return await _grants.CreateAsync(grant, audit, cancellationToken).ConfigureAwait(false);
    }

    public async Task<SupportAccessGrantRecord> ApproveAsync(
        SupportAccessActionRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var actor = PlatformRules.RequireOperatorActor(request.Actor);
        await _operators.RequireRoleAsync(actor.ActorId, ApprovalRoles, cancellationToken).ConfigureAwait(false);
        var grantId = PlatformRules.RequireId(request.GrantId, nameof(request.GrantId));
        var grant = await RequireGrantAsync(grantId, cancellationToken).ConfigureAwait(false);
        if (grant.Status == SupportAccessGrantStatuses.Approved)
        {
            return grant;
        }

        if (grant.Status != SupportAccessGrantStatuses.Requested)
        {
            throw new PlatformInvalidTransitionException(
                "Only a requested support access grant can be approved.",
                grant.Status,
                SupportAccessGrantStatuses.Approved);
        }

        if (grant.RequestedByOperatorId == actor.ActorId)
        {
            throw new PlatformAccessDeniedException("The support grant requester cannot approve the same grant.");
        }

        var now = _clock.UtcNow;
        var updated = grant with
        {
            Status = SupportAccessGrantStatuses.Approved,
            ApprovedByOperatorId = actor.ActorId,
        };
        var audit = PlatformRules.Audit(
            now,
            actor,
            "support_grant.approved",
            "support_access_grant",
            grantId,
            accountId: grant.AccountId,
            organizationId: grant.OrganizationId,
            reason: PlatformRules.OptionalReason(request.Reason));
        return await _grants.UpdateAsync(updated, grant.RowVersion, audit, cancellationToken).ConfigureAwait(false);
    }

    public async Task<SupportAccessGrantRecord> ActivateAsync(
        ActivateSupportAccessRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var actor = PlatformRules.RequireActor(request.Actor);
        if (actor.ActorType == PlatformActorTypes.PlatformOperator)
        {
            await _operators.RequireRoleAsync(actor.ActorId, RequestRoles, cancellationToken).ConfigureAwait(false);
        }
        else if (actor.ActorType != PlatformActorTypes.System)
        {
            throw new PlatformAccessDeniedException("Only a platform operator or system actor can activate support access.");
        }

        var now = _clock.UtcNow;
        var grantId = PlatformRules.RequireId(request.GrantId, nameof(request.GrantId));
        if (request.ExpiresAt <= now)
        {
            throw new PlatformValidationException("Support access expiry must be in the future.");
        }

        var grant = await RequireGrantAsync(grantId, cancellationToken).ConfigureAwait(false);
        if (grant.Status == SupportAccessGrantStatuses.Active)
        {
            return grant;
        }

        if (grant.Status != SupportAccessGrantStatuses.Approved)
        {
            throw new PlatformInvalidTransitionException(
                "Only an approved support access grant can be activated.",
                grant.Status,
                SupportAccessGrantStatuses.Active);
        }

        var updated = grant with
        {
            Status = SupportAccessGrantStatuses.Active,
            StartsAt = now,
            ExpiresAt = request.ExpiresAt,
        };
        var audit = PlatformRules.Audit(
            now,
            actor,
            "support_grant.activated",
            "support_access_grant",
            grantId,
            accountId: grant.AccountId,
            organizationId: grant.OrganizationId);
        return await _grants.UpdateAsync(updated, grant.RowVersion, audit, cancellationToken).ConfigureAwait(false);
    }

    public async Task<SupportAccessGrantRecord> DenyAsync(
        SupportAccessActionRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var actor = PlatformRules.RequireOperatorActor(request.Actor);
        await _operators.RequireRoleAsync(actor.ActorId, ApprovalRoles, cancellationToken).ConfigureAwait(false);
        var grantId = PlatformRules.RequireId(request.GrantId, nameof(request.GrantId));
        var grant = await RequireGrantAsync(grantId, cancellationToken).ConfigureAwait(false);
        if (grant.Status == SupportAccessGrantStatuses.Denied)
        {
            return grant;
        }

        if (grant.Status != SupportAccessGrantStatuses.Requested)
        {
            throw new PlatformInvalidTransitionException(
                "Only a requested support access grant can be denied.",
                grant.Status,
                SupportAccessGrantStatuses.Denied);
        }

        var now = _clock.UtcNow;
        var updated = grant with { Status = SupportAccessGrantStatuses.Denied };
        var audit = PlatformRules.Audit(
            now,
            actor,
            "support_grant.denied",
            "support_access_grant",
            grantId,
            accountId: grant.AccountId,
            organizationId: grant.OrganizationId,
            reason: PlatformRules.OptionalReason(request.Reason));
        return await _grants.UpdateAsync(updated, grant.RowVersion, audit, cancellationToken).ConfigureAwait(false);
    }

    public async Task<SupportAccessGrantRecord> RecordCustomerDecisionAsync(
        string grantId,
        string userId,
        bool approve,
        string? reason,
        CancellationToken cancellationToken)
    {
        var id = PlatformRules.RequireId(grantId, nameof(grantId));
        var customerId = PlatformRules.RequireId(userId, nameof(userId));
        var grant = await RequireGrantAsync(id, cancellationToken).ConfigureAwait(false);
        await RequireAccountOwnerAsync(grant.AccountId, customerId, cancellationToken)
            .ConfigureAwait(false);
        var now = _clock.UtcNow;
        var actor = PlatformActor.Customer(customerId);

        if (approve)
        {
            if (grant.Status is SupportAccessGrantStatuses.Approved or SupportAccessGrantStatuses.Active)
            {
                return grant;
            }

            if (grant.Status != SupportAccessGrantStatuses.Requested)
            {
                throw new PlatformInvalidTransitionException(
                    "Only a requested support access grant can receive customer consent.",
                    grant.Status,
                    SupportAccessGrantStatuses.Approved);
            }

            if (grant.ExpiresAt is not null && grant.ExpiresAt <= now)
            {
                throw new PlatformValidationException(
                    "The support access request has expired.",
                    "support_request_expired");
            }

            var updated = grant with
            {
                CustomerConsentByUserId = customerId,
                ConsentReference = string.IsNullOrWhiteSpace(grant.ConsentReference)
                    ? $"{grant.AccountId}:support_consent:{grant.GrantId}"
                    : grant.ConsentReference,
            };
            var approvedAudit = PlatformRules.Audit(
                now,
                actor,
                "support_grant.customer_consented",
                "support_access_grant",
                grant.GrantId,
                accountId: grant.AccountId,
                organizationId: grant.OrganizationId,
                reason: PlatformRules.OptionalReason(reason));
            return await _grants.UpdateAsync(
                updated,
                grant.RowVersion,
                approvedAudit,
                cancellationToken).ConfigureAwait(false);
        }

        if (grant.Status == SupportAccessGrantStatuses.Denied)
        {
            return grant;
        }

        if (grant.Status != SupportAccessGrantStatuses.Requested)
        {
            throw new PlatformInvalidTransitionException(
                "Only a requested support access grant can be denied by the customer.",
                grant.Status,
                SupportAccessGrantStatuses.Denied);
        }

        var denied = grant with
        {
            Status = SupportAccessGrantStatuses.Denied,
            CustomerConsentByUserId = customerId,
        };
        var deniedAudit = PlatformRules.Audit(
            now,
            actor,
            "support_grant.customer_denied",
            "support_access_grant",
            grant.GrantId,
            accountId: grant.AccountId,
            organizationId: grant.OrganizationId,
            reason: PlatformRules.OptionalReason(reason));
        return await _grants.UpdateAsync(
            denied,
            grant.RowVersion,
            deniedAudit,
            cancellationToken).ConfigureAwait(false);
    }

    private async Task RequireAccountOwnerAsync(
        string accountId,
        string userId,
        CancellationToken cancellationToken)
    {
        var members = await _accounts.ListMembersAsync(accountId, cancellationToken).ConfigureAwait(false);
        var member = members.FirstOrDefault(item =>
            item.Status == AccountMemberStatuses.Active
            && string.Equals(item.UserId, userId, StringComparison.Ordinal));
        if (member is null)
        {
            throw new PlatformAccessDeniedException(
                "An active account owner is required to decide support access consent.");
        }

        var roles = await _accounts
            .ListRoleAssignmentsAsync(accountId, member.AccountMemberId, cancellationToken)
            .ConfigureAwait(false);
        if (!roles.Any(item => item.RevokedAt is null && item.Role == AccountRoles.AccountOwner))
        {
            throw new PlatformAccessDeniedException(
                "An active account owner is required to decide support access consent.");
        }
    }

    public async Task<SupportAccessGrantRecord> RevokeAsync(
        SupportAccessActionRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var actor = PlatformRules.RequireActor(request.Actor);
        if (actor.ActorType == PlatformActorTypes.PlatformOperator)
        {
            await _operators.RequireRoleAsync(actor.ActorId, RequestRoles, cancellationToken).ConfigureAwait(false);
        }
        else if (actor.ActorType != PlatformActorTypes.System)
        {
            throw new PlatformAccessDeniedException("Only a platform operator or system actor can revoke support access.");
        }

        var grantId = PlatformRules.RequireId(request.GrantId, nameof(request.GrantId));
        var grant = await RequireGrantAsync(grantId, cancellationToken).ConfigureAwait(false);
        if (grant.Status == SupportAccessGrantStatuses.Revoked)
        {
            return grant;
        }

        if (grant.Status is not (SupportAccessGrantStatuses.Requested
            or SupportAccessGrantStatuses.Approved
            or SupportAccessGrantStatuses.Active))
        {
            throw new PlatformInvalidTransitionException(
                "Only an open support access grant can be revoked.",
                grant.Status,
                SupportAccessGrantStatuses.Revoked);
        }

        var now = _clock.UtcNow;
        var updated = grant with
        {
            Status = SupportAccessGrantStatuses.Revoked,
            RevokedAt = now,
        };
        var audit = PlatformRules.Audit(
            now,
            actor,
            "support_grant.revoked",
            "support_access_grant",
            grantId,
            accountId: grant.AccountId,
            organizationId: grant.OrganizationId,
            reason: PlatformRules.OptionalReason(request.Reason));
        return await _grants.UpdateAsync(updated, grant.RowVersion, audit, cancellationToken).ConfigureAwait(false);
    }

    public async Task<SupportAccessGrantRecord> ExpireAsync(
        SupportAccessActionRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var actor = PlatformRules.RequireActor(request.Actor);
        var grantId = PlatformRules.RequireId(request.GrantId, nameof(request.GrantId));
        var grant = await RequireGrantAsync(grantId, cancellationToken).ConfigureAwait(false);
        if (grant.Status == SupportAccessGrantStatuses.Expired)
        {
            return grant;
        }

        if (grant.Status is not (SupportAccessGrantStatuses.Approved or SupportAccessGrantStatuses.Active)
            || grant.ExpiresAt is null
            || _clock.UtcNow < grant.ExpiresAt)
        {
            throw new PlatformInvalidTransitionException(
                "Support access grant is not due for expiry.",
                grant.Status,
                SupportAccessGrantStatuses.Expired);
        }

        var now = _clock.UtcNow;
        var updated = grant with { Status = SupportAccessGrantStatuses.Expired };
        var audit = PlatformRules.Audit(
            now,
            actor,
            "support_grant.expired",
            "support_access_grant",
            grantId,
            accountId: grant.AccountId,
            organizationId: grant.OrganizationId);
        return await _grants.UpdateAsync(updated, grant.RowVersion, audit, cancellationToken).ConfigureAwait(false);
    }

    public Task<SupportAccessGrantRecord> GetAsync(string grantId, CancellationToken cancellationToken) =>
        RequireGrantAsync(PlatformRules.RequireId(grantId, nameof(grantId)), cancellationToken);

    private async Task<SupportAccessGrantRecord> RequireGrantAsync(
        string grantId,
        CancellationToken cancellationToken) =>
        await _grants.GetGrantAsync(grantId, cancellationToken).ConfigureAwait(false)
            ?? throw new PlatformNotFoundException("Support access grant was not found.");
}
