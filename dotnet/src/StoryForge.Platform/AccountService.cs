namespace StoryForge.Platform;

public sealed class AccountService
{
    private readonly IAccountRepository _repository;
    private readonly IPlatformClock _clock;

    public AccountService(IAccountRepository repository, IPlatformClock clock)
    {
        _repository = repository;
        _clock = clock;
    }

    public async Task<CustomerAccountRecord> CreateAccountAsync(
        CreateCustomerAccountRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var actor = PlatformRules.RequireActor(request.Actor);
        var now = _clock.UtcNow;
        var accountId = PlatformRules.RequireId(request.AccountId, nameof(request.AccountId));
        var displayName = PlatformRules.RequireText(request.DisplayName, "displayName", 200);
        var legalName = PlatformRules.OptionalText(request.LegalName, "legalName", 300);
        var slug = PlatformRules.RequireSlug(request.Slug);
        var isolationTier = PlatformRules.RequireChoice(
            request.IsolationTier,
            nameof(request.IsolationTier),
            IsolationTiers.All);
        var dataRegion = PlatformRules.RequireRegion(request.DataRegion);
        var email = PlatformRules.RequireEmail(request.BillingContactEmail);
        var account = new CustomerAccountRecord(
            accountId,
            displayName,
            legalName,
            slug,
            AccountStatuses.Pending,
            isolationTier,
            dataRegion,
            email,
            now,
            null,
            now,
            null,
            1);
        var audit = PlatformRules.Audit(
            now,
            actor,
            "account.created",
            "customer_account",
            accountId,
            accountId: accountId,
            metadataJson: $"{{\"status\":\"pending\",\"dataRegion\":\"{dataRegion}\"}}");
        await _repository.CreateAccountAsync(account, audit, cancellationToken).ConfigureAwait(false);
        return account;
    }

    public async Task<CustomerAccountRecord> UpdateAccountProfileAsync(
        UpdateAccountProfileRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var actor = PlatformRules.RequireActor(request.Actor);
        var accountId = PlatformRules.RequireId(request.AccountId, nameof(request.AccountId));
        if (request.ExpectedRowVersion <= 0)
        {
            throw new PlatformValidationException("Expected row version must be greater than zero.");
        }

        var displayName = PlatformRules.RequireText(request.DisplayName, "displayName", 200);
        var legalName = PlatformRules.OptionalText(request.LegalName, "legalName", 300);
        var email = PlatformRules.RequireEmail(request.BillingContactEmail);
        var now = _clock.UtcNow;
        var audit = PlatformRules.Audit(
            now,
            actor,
            "account.profile_updated",
            "customer_account",
            accountId,
            accountId: accountId);
        return await _repository.UpdateAccountProfileAsync(
            accountId,
            displayName,
            legalName,
            email,
            request.ExpectedRowVersion,
            now,
            audit,
            cancellationToken).ConfigureAwait(false);
    }

    public async Task<CustomerAccountRecord> GetAccountAsync(
        string accountId,
        CancellationToken cancellationToken)
    {
        var id = PlatformRules.RequireId(accountId, nameof(accountId));
        return await _repository.GetAccountAsync(id, cancellationToken).ConfigureAwait(false)
            ?? throw new PlatformNotFoundException("Customer account was not found.");
    }

    public Task<IReadOnlyList<CustomerAccountRecord>> ListAccountsAsync(
        int limit,
        CancellationToken cancellationToken) =>
        _repository.ListAccountsAsync(PlatformOperatorService.NormalizeLimit(limit), cancellationToken);

    public async Task<AccountMemberRecord> AddMemberAsync(
        AddAccountMemberRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var actor = PlatformRules.RequireActor(request.Actor);
        var accountId = PlatformRules.RequireId(request.AccountId, nameof(request.AccountId));
        var account = await RequireAccountAsync(accountId, cancellationToken).ConfigureAwait(false);
        if (account.Status is AccountStatuses.Terminating or AccountStatuses.Terminated or AccountStatuses.Deleted)
        {
            throw new PlatformInvalidTransitionException(
                "A member cannot be added to a terminating or terminated account.",
                account.Status,
                AccountStatuses.Active);
        }

        var memberId = PlatformRules.RequireId(request.AccountMemberId, nameof(request.AccountMemberId));
        var userId = PlatformRules.RequireId(request.UserId, nameof(request.UserId));
        var now = _clock.UtcNow;
        var member = new AccountMemberRecord(
            memberId,
            accountId,
            userId,
            AccountMemberStatuses.Invited,
            now,
            null,
            now);
        var audit = PlatformRules.Audit(
            now,
            actor,
            "account.member_added",
            "account_member",
            memberId,
            accountId: accountId);
        return await _repository.AddMemberAsync(member, audit, cancellationToken).ConfigureAwait(false);
    }

    public async Task<AccountMemberRecord> AcceptMembershipAsync(
        AcceptAccountMembershipRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var actor = PlatformRules.RequireActor(request.Actor);
        var accountId = PlatformRules.RequireId(request.AccountId, nameof(request.AccountId));
        var memberId = PlatformRules.RequireId(request.AccountMemberId, nameof(request.AccountMemberId));
        var member = await _repository.GetMemberAsync(memberId, cancellationToken).ConfigureAwait(false);
        if (member is null || member.AccountId != accountId)
        {
            throw new PlatformNotFoundException("Account member was not found in this account.");
        }

        if (member.Status == AccountMemberStatuses.Active)
        {
            return member;
        }

        if (member.Status != AccountMemberStatuses.Invited)
        {
            throw new PlatformInvalidTransitionException(
                "Only an invited member can accept membership.",
                member.Status,
                AccountMemberStatuses.Active);
        }

        var now = _clock.UtcNow;
        var audit = PlatformRules.Audit(
            now,
            actor,
            "account.membership_accepted",
            "account_member",
            memberId,
            accountId: accountId);
        return await _repository.AcceptMemberAsync(memberId, now, audit, cancellationToken).ConfigureAwait(false);
    }

    public async Task<AccountRoleAssignmentRecord> GrantRoleAsync(
        GrantAccountRoleRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var actor = PlatformRules.RequireActor(request.Actor);
        var accountId = PlatformRules.RequireId(request.AccountId, nameof(request.AccountId));
        var memberId = PlatformRules.RequireId(request.AccountMemberId, nameof(request.AccountMemberId));
        var role = PlatformRules.RequireChoice(request.Role, nameof(request.Role), AccountRoles.All);
        var reason = PlatformRules.OptionalReason(request.Reason);
        _ = await RequireAccountAsync(accountId, cancellationToken).ConfigureAwait(false);
        var member = await _repository.GetMemberAsync(memberId, cancellationToken).ConfigureAwait(false);
        if (member is null || member.AccountId != accountId)
        {
            throw new PlatformNotFoundException("Account member was not found in this account.");
        }

        if (member.Status != AccountMemberStatuses.Active)
        {
            throw new PlatformInvalidTransitionException(
                "Only an active account member can receive an account role.",
                member.Status,
                AccountMemberStatuses.Active);
        }

        var now = _clock.UtcNow;
        var assignment = new AccountRoleAssignmentRecord(
            PlatformRules.NewId("arole"),
            accountId,
            memberId,
            role,
            actor.ActorType == PlatformActorTypes.Customer ? actor.ActorId : null,
            now,
            null,
            reason);
        var audit = PlatformRules.Audit(
            now,
            actor,
            "account.role_granted",
            "account_role_assignment",
            assignment.AssignmentId,
            accountId: accountId,
            reason: reason,
            metadataJson: $"{{\"role\":\"{role}\",\"accountMemberId\":\"{memberId}\"}}");
        return await _repository.GrantRoleAsync(assignment, audit, cancellationToken).ConfigureAwait(false);
    }

    public async Task<AccountRoleAssignmentRecord> RevokeRoleAsync(
        RevokeAccountRoleRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var actor = PlatformRules.RequireActor(request.Actor);
        var accountId = PlatformRules.RequireId(request.AccountId, nameof(request.AccountId));
        var assignmentId = PlatformRules.RequireId(request.AssignmentId, nameof(request.AssignmentId));
        var assignment = await _repository.GetRoleAssignmentAsync(assignmentId, cancellationToken).ConfigureAwait(false);
        if (assignment is null || assignment.AccountId != accountId)
        {
            throw new PlatformNotFoundException("Account role assignment was not found in this account.");
        }

        if (assignment.RevokedAt is not null)
        {
            return assignment;
        }

        var now = _clock.UtcNow;
        var reason = PlatformRules.OptionalReason(request.Reason);
        var audit = PlatformRules.Audit(
            now,
            actor,
            "account.role_revoked",
            "account_role_assignment",
            assignmentId,
            accountId: accountId,
            reason: reason);
        return await _repository.RevokeAccountRoleAsync(
            assignmentId,
            now,
            actor.ActorType == PlatformActorTypes.PlatformOperator ? actor.ActorId : "account-owner",
            reason,
            audit,
            cancellationToken).ConfigureAwait(false);
    }

    public async Task<AccountOrganizationRecord> LinkOrganizationAsync(
        LinkOrganizationRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var actor = PlatformRules.RequireActor(request.Actor);
        var accountId = PlatformRules.RequireId(request.AccountId, nameof(request.AccountId));
        var organizationId = PlatformRules.RequireId(request.OrganizationId, nameof(request.OrganizationId));
        var relationship = PlatformRules.RequireChoice(
            request.Relationship,
            nameof(request.Relationship),
            AccountOrganizationRelationships.All);
        var account = await RequireAccountAsync(accountId, cancellationToken).ConfigureAwait(false);
        if (account.Status is AccountStatuses.Terminated or AccountStatuses.Deleted)
        {
            throw new PlatformInvalidTransitionException(
                "An organization cannot be linked to a terminated account.",
                account.Status,
                AccountStatuses.Active);
        }

        var now = _clock.UtcNow;
        var link = new AccountOrganizationRecord(
            PlatformRules.NewId("aorg"),
            accountId,
            organizationId,
            relationship,
            AccountOrganizationStatuses.Active,
            now,
            now,
            1);
        var audit = PlatformRules.Audit(
            now,
            actor,
            "account.organization_linked",
            "account_organization",
            link.AccountOrganizationId,
            accountId: accountId,
            organizationId: organizationId,
            metadataJson: $"{{\"relationship\":\"{relationship}\"}}");
        return await _repository.LinkOrganizationAsync(link, audit, cancellationToken).ConfigureAwait(false);
    }

    public Task<IReadOnlyList<AccountMemberRecord>> ListMembersAsync(
        string accountId,
        CancellationToken cancellationToken) =>
        _repository.ListMembersAsync(PlatformRules.RequireId(accountId, nameof(accountId)), cancellationToken);

    public Task<IReadOnlyList<AccountRoleAssignmentRecord>> ListRoleAssignmentsAsync(
        string accountId,
        string? accountMemberId,
        CancellationToken cancellationToken) =>
        _repository.ListRoleAssignmentsAsync(
            PlatformRules.RequireId(accountId, nameof(accountId)),
            accountMemberId is null ? null : PlatformRules.RequireId(accountMemberId, nameof(accountMemberId)),
            cancellationToken);

    public Task<IReadOnlyList<AccountOrganizationRecord>> ListOrganizationLinksAsync(
        string accountId,
        CancellationToken cancellationToken) =>
        _repository.ListOrganizationLinksAsync(PlatformRules.RequireId(accountId, nameof(accountId)), cancellationToken);

    public Task<AccountOrganizationRecord?> FindActiveOrganizationLinkAsync(
        string accountId,
        string organizationId,
        CancellationToken cancellationToken) =>
        _repository.FindActiveOrganizationLinkAsync(
            PlatformRules.RequireId(accountId, nameof(accountId)),
            PlatformRules.RequireId(organizationId, nameof(organizationId)),
            cancellationToken);

    private async Task<CustomerAccountRecord> RequireAccountAsync(
        string accountId,
        CancellationToken cancellationToken) =>
        await _repository.GetAccountAsync(accountId, cancellationToken).ConfigureAwait(false)
            ?? throw new PlatformNotFoundException("Customer account was not found.");
}
