namespace CronusFlow.Platform;

public sealed class OwnershipTransferService
{
    private static readonly string[] PlatformAdminRoles = [PlatformRoles.PlatformOwner, PlatformRoles.PlatformAdmin];

    private readonly IAccountRepository _accounts;
    private readonly IOwnershipTransferRepository _transfers;
    private readonly PlatformOperatorService _operators;
    private readonly IPlatformClock _clock;

    public OwnershipTransferService(
        IAccountRepository accounts,
        IOwnershipTransferRepository transfers,
        PlatformOperatorService operators,
        IPlatformClock clock)
    {
        _accounts = accounts;
        _transfers = transfers;
        _operators = operators;
        _clock = clock;
    }

    public async Task<AccountOwnershipTransferRecord> RequestAsync(
        RequestOwnershipTransferRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var actor = PlatformRules.RequireActor(request.Actor);
        var now = _clock.UtcNow;
        var transferId = PlatformRules.RequireId(request.TransferId, nameof(request.TransferId));
        var accountId = PlatformRules.RequireId(request.AccountId, nameof(request.AccountId));
        var kind = PlatformRules.RequireChoice(request.Kind, nameof(request.Kind), OwnershipTransferKinds.All);
        var reason = PlatformRules.OptionalReason(request.Reason);
        var account = await RequireAccountAsync(accountId, cancellationToken).ConfigureAwait(false);
        if (account.Status is AccountStatuses.Terminating or AccountStatuses.Terminated or AccountStatuses.Deleted)
        {
            throw new PlatformInvalidTransitionException(
                "An ownership transfer cannot start for a terminating or terminated account.",
                account.Status,
                AccountStatuses.Active);
        }

        string? organizationId = null;
        string? targetAccountId = null;
        string? currentOwnerMemberId = null;
        string? proposedNewOwnerUserId = null;
        string? proposedNewOwnerMemberId = null;
        string? organizationOwnerMemberId = null;

        if (kind == OwnershipTransferKinds.AccountOwner)
        {
            if (request.OrganizationId is not null || request.TargetAccountId is not null)
            {
                throw new PlatformValidationException("An account owner transfer cannot set organization or target account fields.");
            }

            currentOwnerMemberId = PlatformRules.RequireId(request.CurrentOwnerMemberId, nameof(request.CurrentOwnerMemberId));
            proposedNewOwnerMemberId = PlatformRules.RequireId(
                request.ProposedNewOwnerMemberId,
                nameof(request.ProposedNewOwnerMemberId));
            proposedNewOwnerUserId = PlatformRules.RequireId(
                request.ProposedNewOwnerUserId,
                nameof(request.ProposedNewOwnerUserId));
            if (currentOwnerMemberId == proposedNewOwnerMemberId)
            {
                throw new PlatformValidationException("The proposed new owner must differ from the current owner.");
            }

            var currentMember = await _accounts.GetMemberAsync(currentOwnerMemberId, cancellationToken).ConfigureAwait(false);
            if (currentMember is null
                || currentMember.AccountId != accountId
                || currentMember.Status != AccountMemberStatuses.Active)
            {
                throw new PlatformConflictException("The current owner must be an active member of the account.", "owner_required");
            }

            var currentRoles = await _accounts.ListRoleAssignmentsAsync(accountId, currentOwnerMemberId, cancellationToken)
                .ConfigureAwait(false);
            if (!currentRoles.Any(role =>
                    role.Role == AccountRoles.AccountOwner
                    && role.RevokedAt is null))
            {
                throw new PlatformConflictException("The current owner member must hold the active account_owner role.", "owner_required");
            }

            var proposedMember = await _accounts.GetMemberAsync(proposedNewOwnerMemberId, cancellationToken).ConfigureAwait(false);
            if (proposedMember is null
                || proposedMember.AccountId != accountId
                || proposedMember.Status != AccountMemberStatuses.Active
                || proposedMember.UserId != proposedNewOwnerUserId)
            {
                throw new PlatformConflictException(
                    "The proposed new owner must be an active member of the account with a matching user identity.",
                    "proposed_owner_not_active");
            }

            await AuthorizeRequestActorAsync(actor, currentOwnerMemberId, reason, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            if (request.ProposedNewOwnerUserId is not null || request.ProposedNewOwnerMemberId is not null)
            {
                throw new PlatformValidationException("An organization move cannot set proposed owner fields.");
            }

            organizationId = PlatformRules.RequireId(request.OrganizationId, nameof(request.OrganizationId));
            targetAccountId = PlatformRules.RequireId(request.TargetAccountId, nameof(request.TargetAccountId));
            currentOwnerMemberId = PlatformRules.RequireId(request.CurrentOwnerMemberId, nameof(request.CurrentOwnerMemberId));
            organizationOwnerMemberId = PlatformRules.RequireId(
                request.OrganizationOwnerMemberId,
                nameof(request.OrganizationOwnerMemberId));
            if (targetAccountId == accountId)
            {
                throw new PlatformValidationException("The target account must differ from the source account.");
            }

            var link = await _accounts.FindActiveOrganizationLinkAsync(accountId, organizationId, cancellationToken)
                .ConfigureAwait(false)
                ?? throw new PlatformConflictException("The organization is not actively linked to the source account.", "link_required");
            if (link.Status != AccountOrganizationStatuses.Active)
            {
                throw new PlatformConflictException("The organization is not actively linked to the source account.", "link_required");
            }

            var target = await _accounts.GetAccountAsync(targetAccountId, cancellationToken).ConfigureAwait(false);
            if (target is null || target.Status != AccountStatuses.Active)
            {
                throw new PlatformConflictException("The target account must exist and be active.", "target_account_not_active");
            }

            var ownerMember = await _accounts.GetMemberAsync(currentOwnerMemberId, cancellationToken).ConfigureAwait(false);
            if (ownerMember is null
                || ownerMember.AccountId != accountId
                || ownerMember.Status != AccountMemberStatuses.Active)
            {
                throw new PlatformConflictException("The current owner must be an active member of the source account.", "owner_required");
            }

            var ownerRoles = await _accounts.ListRoleAssignmentsAsync(accountId, currentOwnerMemberId, cancellationToken)
                .ConfigureAwait(false);
            if (!ownerRoles.Any(role =>
                    role.Role == AccountRoles.AccountOwner
                    && role.RevokedAt is null))
            {
                throw new PlatformConflictException(
                    "The source account owner member must hold the active account_owner role.",
                    "owner_required");
            }

            var organizationOwnerMember = await _accounts.GetMemberAsync(organizationOwnerMemberId, cancellationToken)
                .ConfigureAwait(false);
            if (organizationOwnerMember is null
                || organizationOwnerMember.AccountId != accountId
                || organizationOwnerMember.Status != AccountMemberStatuses.Active)
            {
                throw new PlatformConflictException(
                    "The organization owner must be an active member of the source account.",
                    "organization_owner_not_active");
            }

            await AuthorizeRequestActorAsync(actor, currentOwnerMemberId, reason, cancellationToken).ConfigureAwait(false);
        }

        var transfer = new AccountOwnershipTransferRecord(
            transferId,
            accountId,
            kind,
            OwnershipTransferStatuses.Requested,
            organizationId,
            targetAccountId,
            actor.ActorType,
            actor.ActorId,
            currentOwnerMemberId,
            proposedNewOwnerUserId,
            proposedNewOwnerMemberId,
            organizationOwnerMemberId,
            null,
            null,
            null,
            null,
            null,
            reason,
            now,
            now,
            null,
            1);
        var audit = PlatformRules.Audit(
            now,
            actor,
            "ownership_transfer.requested",
            "ownership_transfer",
            transferId,
            accountId: accountId,
            organizationId: organizationId,
            reason: reason,
            metadataJson: $"{{\"kind\":\"{kind}\"}}");
        return await _transfers.CreateAsync(transfer, audit, cancellationToken).ConfigureAwait(false);
    }

    public async Task<AccountOwnershipTransferRecord> RecordConsentAsync(
        RecordOwnershipTransferConsentRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var actor = PlatformRules.RequireActor(request.Actor);
        if (actor.ActorType != PlatformActorTypes.Customer)
        {
            throw new PlatformAccessDeniedException("Ownership consent must come from a customer actor.");
        }

        var transferId = PlatformRules.RequireId(request.TransferId, nameof(request.TransferId));
        var kind = PlatformRules.RequireChoice(request.ConsentKind, nameof(request.ConsentKind), TransferConsentKind.All);
        var transfer = await RequireTransferAsync(transferId, cancellationToken).ConfigureAwait(false);
        if (transfer.Status is OwnershipTransferStatuses.Completed
            or OwnershipTransferStatuses.Cancelled
            or OwnershipTransferStatuses.Rejected)
        {
            throw new PlatformInvalidTransitionException(
                "A closed ownership transfer cannot record consent.",
                transfer.Status,
                OwnershipTransferStatuses.Consented);
        }

        ValidateConsentKind(transfer, kind);
        await AuthorizeConsentActorAsync(transfer, kind, actor, cancellationToken).ConfigureAwait(false);
        if (HasConsent(transfer, kind))
        {
            return transfer;
        }

        var now = _clock.UtcNow;
        var audit = PlatformRules.Audit(
            now,
            actor,
            "ownership_transfer.consent_recorded",
            "ownership_transfer",
            transferId,
            accountId: transfer.AccountId,
            organizationId: transfer.OrganizationId,
            metadataJson: $"{{\"consentKind\":\"{kind}\"}}");
        return await _transfers.RecordConsentAsync(transferId, kind, actor, now, audit, cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<AccountOwnershipTransferRecord> ApproveAsync(
        ApproveOwnershipTransferRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var actor = PlatformRules.RequireOperatorActor(request.Actor);
        await _operators.RequireRoleAsync(actor.ActorId, PlatformAdminRoles, cancellationToken).ConfigureAwait(false);
        var transferId = PlatformRules.RequireId(request.TransferId, nameof(request.TransferId));
        var transfer = await RequireTransferAsync(transferId, cancellationToken).ConfigureAwait(false);
        if (transfer.Status == OwnershipTransferStatuses.Approved)
        {
            return transfer;
        }

        if (transfer.Status is not (OwnershipTransferStatuses.Requested or OwnershipTransferStatuses.Consented))
        {
            throw new PlatformInvalidTransitionException(
                "Only a requested or consented ownership transfer can be approved.",
                transfer.Status,
                OwnershipTransferStatuses.Approved);
        }

        if (!HasRequiredConsents(transfer))
        {
            throw new PlatformConflictException(
                "All required ownership consents must be recorded before approval.",
                "consent_required");
        }

        var now = _clock.UtcNow;
        var note = PlatformRules.OptionalReason(request.Note);
        var audit = PlatformRules.Audit(
            now,
            actor,
            "ownership_transfer.approved",
            "ownership_transfer",
            transferId,
            accountId: transfer.AccountId,
            organizationId: transfer.OrganizationId,
            reason: note);
        return await _transfers.ApproveAsync(transferId, actor.ActorId, now, audit, cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<AccountOwnershipTransferRecord> CompleteAsync(
        CompleteOwnershipTransferRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var actor = PlatformRules.RequireActor(request.Actor);
        var transferId = PlatformRules.RequireId(request.TransferId, nameof(request.TransferId));
        if (actor.ActorType == PlatformActorTypes.PlatformOperator)
        {
            await _operators.RequireRoleAsync(actor.ActorId, PlatformAdminRoles, cancellationToken).ConfigureAwait(false);
        }
        else if (actor.ActorType != PlatformActorTypes.System)
        {
            throw new PlatformAccessDeniedException("Only a platform operator or system actor can complete an ownership transfer.");
        }

        var transfer = await RequireTransferAsync(transferId, cancellationToken).ConfigureAwait(false);
        if (transfer.Status == OwnershipTransferStatuses.Completed)
        {
            return transfer;
        }

        if (transfer.Status != OwnershipTransferStatuses.Approved)
        {
            throw new PlatformInvalidTransitionException(
                "Only an approved ownership transfer can be completed.",
                transfer.Status,
                OwnershipTransferStatuses.Completed);
        }

        if (!HasRequiredConsents(transfer))
        {
            throw new PlatformConflictException(
                "All required ownership consents must be recorded before completion.",
                "consent_required");
        }

        var now = _clock.UtcNow;
        var audit = PlatformRules.Audit(
            now,
            actor,
            "ownership_transfer.completed",
            "ownership_transfer",
            transferId,
            accountId: transfer.AccountId,
            organizationId: transfer.OrganizationId,
            metadataJson: $"{{\"kind\":\"{transfer.Kind}\"}}");
        return await _transfers.CompleteAsync(transferId, actor, now, audit, cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<AccountOwnershipTransferRecord> CancelAsync(
        CancelOwnershipTransferRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var actor = PlatformRules.RequireActor(request.Actor);
        var transferId = PlatformRules.RequireId(request.TransferId, nameof(request.TransferId));
        var reason = PlatformRules.OptionalReason(request.Reason);
        var transfer = await RequireTransferAsync(transferId, cancellationToken).ConfigureAwait(false);
        if (actor.ActorType == PlatformActorTypes.PlatformOperator)
        {
            await _operators.RequireRoleAsync(actor.ActorId, PlatformAdminRoles, cancellationToken).ConfigureAwait(false);
        }
        else if (actor.ActorType == PlatformActorTypes.Customer)
        {
            if (actor.ActorId != transfer.CurrentOwnerMemberId
                && actor.ActorId != transfer.ProposedNewOwnerMemberId
                && actor.ActorId != transfer.OrganizationOwnerMemberId)
            {
                throw new PlatformAccessDeniedException("A customer can only cancel a transfer in which they are a consenting owner.");
            }
        }
        else if (string.IsNullOrWhiteSpace(reason))
        {
            throw new PlatformValidationException("A system cancellation must record a reason.");
        }

        if (transfer.Status is OwnershipTransferStatuses.Completed
            or OwnershipTransferStatuses.Cancelled
            or OwnershipTransferStatuses.Rejected)
        {
            throw new PlatformInvalidTransitionException(
                "A closed ownership transfer cannot be cancelled.",
                transfer.Status,
                OwnershipTransferStatuses.Cancelled);
        }

        var now = _clock.UtcNow;
        var audit = PlatformRules.Audit(
            now,
            actor,
            "ownership_transfer.cancelled",
            "ownership_transfer",
            transferId,
            accountId: transfer.AccountId,
            organizationId: transfer.OrganizationId,
            reason: reason);
        return await _transfers.CloseAsync(
            transferId,
            OwnershipTransferStatuses.Cancelled,
            now,
            reason,
            audit,
            cancellationToken).ConfigureAwait(false);
    }

    public Task<AccountOwnershipTransferRecord> GetAsync(
        string transferId,
        CancellationToken cancellationToken) =>
        RequireTransferAsync(PlatformRules.RequireId(transferId, nameof(transferId)), cancellationToken);

    public Task<IReadOnlyList<AccountOwnershipTransferRecord>> ListForAccountAsync(
        string accountId,
        CancellationToken cancellationToken) =>
        _transfers.ListForAccountAsync(PlatformRules.RequireId(accountId, nameof(accountId)), cancellationToken);

    private async Task AuthorizeRequestActorAsync(
        PlatformActor actor,
        string currentOwnerMemberId,
        string? reason,
        CancellationToken cancellationToken)
    {
        if (actor.ActorType == PlatformActorTypes.Customer)
        {
            if (actor.ActorId != currentOwnerMemberId)
            {
                throw new PlatformAccessDeniedException("A customer can only request a transfer as the current owner.");
            }

            return;
        }

        if (actor.ActorType == PlatformActorTypes.PlatformOperator)
        {
            await _operators.RequireRoleAsync(actor.ActorId, PlatformAdminRoles, cancellationToken).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(reason))
            {
                throw new PlatformValidationException(
                    "A platform-assisted ownership transfer request must record a reason.");
            }

            return;
        }

        if (string.IsNullOrWhiteSpace(reason))
        {
            throw new PlatformValidationException("A system ownership transfer request must record a reason.");
        }
    }

    private async Task AuthorizeConsentActorAsync(
        AccountOwnershipTransferRecord transfer,
        string kind,
        PlatformActor actor,
        CancellationToken cancellationToken)
    {
        switch (kind)
        {
            case TransferConsentKind.CurrentOwner:
                if (actor.ActorId != transfer.CurrentOwnerMemberId)
                {
                    throw new PlatformAccessDeniedException("Only the current owner member can record current_owner consent.");
                }

                await RequireActiveMemberAsync(actor.ActorId, transfer.AccountId, "current owner", cancellationToken)
                    .ConfigureAwait(false);
                await RequireActiveAccountOwnerAsync(transfer.AccountId, actor.ActorId, "current owner", cancellationToken)
                    .ConfigureAwait(false);
                break;
            case TransferConsentKind.ProposedOwner:
                if (actor.ActorId != transfer.ProposedNewOwnerMemberId)
                {
                    throw new PlatformAccessDeniedException("Only the proposed new owner member can record proposed_owner consent.");
                }

                var proposed = await RequireActiveMemberAsync(
                    actor.ActorId,
                    transfer.AccountId,
                    "proposed new owner",
                    cancellationToken).ConfigureAwait(false);
                if (proposed.UserId != transfer.ProposedNewOwnerUserId)
                {
                    throw new PlatformAccessDeniedException("The proposed new owner identity does not match the transfer.");
                }

                break;
            case TransferConsentKind.OrganizationOwner:
                if (actor.ActorId != transfer.OrganizationOwnerMemberId)
                {
                    throw new PlatformAccessDeniedException("Only the recorded organization owner member can record organization_owner consent.");
                }

                await RequireActiveMemberAsync(
                    actor.ActorId,
                    transfer.AccountId,
                    "organization owner",
                    cancellationToken).ConfigureAwait(false);
                break;
            case TransferConsentKind.TargetAccountOwner:
                if (transfer.TargetAccountId is null)
                {
                    throw new PlatformValidationException("This transfer has no target account.");
                }

                await RequireActiveMemberAsync(
                    actor.ActorId,
                    transfer.TargetAccountId,
                    "target account owner",
                    cancellationToken).ConfigureAwait(false);
                await RequireActiveAccountOwnerAsync(
                    transfer.TargetAccountId,
                    actor.ActorId,
                    "target account owner",
                    cancellationToken).ConfigureAwait(false);
                break;
        }
    }

    private async Task<AccountMemberRecord> RequireActiveMemberAsync(
        string? memberId,
        string accountId,
        string roleLabel,
        CancellationToken cancellationToken)
    {
        if (memberId is null)
        {
            throw new PlatformAccessDeniedException($"The {roleLabel} is not recorded for this transfer.");
        }

        var member = await _accounts.GetMemberAsync(memberId, cancellationToken).ConfigureAwait(false);
        if (member is null
            || member.AccountId != accountId
            || member.Status != AccountMemberStatuses.Active)
        {
            throw new PlatformAccessDeniedException(
                $"The {roleLabel} must be an active member of the account for this transfer.");
        }

        return member;
    }

    private async Task RequireActiveAccountOwnerAsync(
        string accountId,
        string memberId,
        string roleLabel,
        CancellationToken cancellationToken)
    {
        var roles = await _accounts.ListRoleAssignmentsAsync(accountId, memberId, cancellationToken)
            .ConfigureAwait(false);
        if (!roles.Any(role => role.Role == AccountRoles.AccountOwner && role.RevokedAt is null))
        {
            throw new PlatformAccessDeniedException(
                $"The {roleLabel} must hold the active account_owner role for this transfer.");
        }
    }

    private async Task<AccountOwnershipTransferRecord> RequireTransferAsync(
        string transferId,
        CancellationToken cancellationToken) =>
        await _transfers.GetTransferAsync(transferId, cancellationToken).ConfigureAwait(false)
            ?? throw new PlatformNotFoundException("Ownership transfer was not found.");

    private async Task<CustomerAccountRecord> RequireAccountAsync(
        string accountId,
        CancellationToken cancellationToken) =>
        await _accounts.GetAccountAsync(accountId, cancellationToken).ConfigureAwait(false)
            ?? throw new PlatformNotFoundException("Customer account was not found.");

    private static void ValidateConsentKind(AccountOwnershipTransferRecord transfer, string kind)
    {
        var valid = transfer.Kind == OwnershipTransferKinds.AccountOwner
            ? kind is TransferConsentKind.CurrentOwner or TransferConsentKind.ProposedOwner
            : kind is TransferConsentKind.CurrentOwner
                or TransferConsentKind.OrganizationOwner
                or TransferConsentKind.TargetAccountOwner;
        if (!valid)
        {
            throw new PlatformValidationException("Consent kind is not valid for this transfer.");
        }
    }

    private static bool HasConsent(AccountOwnershipTransferRecord transfer, string kind) =>
        kind switch
        {
            TransferConsentKind.CurrentOwner => transfer.CurrentOwnerConsentAt is not null,
            TransferConsentKind.ProposedOwner => transfer.ProposedOwnerConsentAt is not null,
            TransferConsentKind.OrganizationOwner => transfer.OrganizationOwnerConsentAt is not null,
            TransferConsentKind.TargetAccountOwner => transfer.TargetAccountOwnerConsentAt is not null,
            _ => false,
        };

    internal static bool HasRequiredConsents(AccountOwnershipTransferRecord transfer)
    {
        if (transfer.Kind == OwnershipTransferKinds.AccountOwner)
        {
            return transfer.CurrentOwnerConsentAt is not null
                && transfer.ProposedOwnerConsentAt is not null;
        }

        return transfer.CurrentOwnerConsentAt is not null
            && transfer.OrganizationOwnerConsentAt is not null
            && transfer.TargetAccountOwnerConsentAt is not null;
    }
}
