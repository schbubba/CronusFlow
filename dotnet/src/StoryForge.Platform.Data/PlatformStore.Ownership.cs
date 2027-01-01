using Microsoft.EntityFrameworkCore;

namespace StoryForge.Platform.Data;

public sealed partial class PlatformStore
{
    public async Task<AccountOwnershipTransferRecord> CreateAsync(
        AccountOwnershipTransferRecord transfer,
        PlatformAuditEventRecord audit,
        CancellationToken cancellationToken)
    {
        using var context = CreateContext();
        if (transfer.Kind == OwnershipTransferKinds.OrganizationMove)
        {
            await EnsureNoPendingOrganizationWorkAsync(
                context,
                transfer.OrganizationId!,
                cancellationToken).ConfigureAwait(false);
        }

        context.OwnershipTransfers.Add(new AccountOwnershipTransferEntity
        {
            TransferId = transfer.TransferId,
            AccountId = transfer.AccountId,
            Kind = transfer.Kind,
            Status = transfer.Status,
            OrganizationId = transfer.OrganizationId,
            TargetAccountId = transfer.TargetAccountId,
            RequestedByActorType = transfer.RequestedByActorType,
            RequestedByActorId = transfer.RequestedByActorId,
            CurrentOwnerMemberId = transfer.CurrentOwnerMemberId,
            ProposedNewOwnerUserId = transfer.ProposedNewOwnerUserId,
            ProposedNewOwnerMemberId = transfer.ProposedNewOwnerMemberId,
            OrganizationOwnerMemberId = transfer.OrganizationOwnerMemberId,
            CurrentOwnerConsentAt = transfer.CurrentOwnerConsentAt,
            ProposedOwnerConsentAt = transfer.ProposedOwnerConsentAt,
            OrganizationOwnerConsentAt = transfer.OrganizationOwnerConsentAt,
            TargetAccountOwnerConsentAt = transfer.TargetAccountOwnerConsentAt,
            ApprovedByOperatorId = transfer.ApprovedByOperatorId,
            Reason = transfer.Reason,
            CreatedAt = transfer.CreatedAt,
            UpdatedAt = transfer.UpdatedAt,
            CompletedAt = transfer.CompletedAt,
            RowVersion = transfer.RowVersion,
        });
        AddAudit(context, audit);
        await SaveAsync(
            context,
            cancellationToken,
            "An ownership transfer with this id already exists.").ConfigureAwait(false);
        return transfer;
    }

    public async Task<AccountOwnershipTransferRecord?> GetTransferAsync(
        string transferId,
        CancellationToken cancellationToken)
    {
        using var context = CreateContext();
        var entity = await context.OwnershipTransfers.AsNoTracking()
            .SingleOrDefaultAsync(item => item.TransferId == transferId, cancellationToken)
            .ConfigureAwait(false);
        return entity is null ? null : ToRecord(entity);
    }

    public async Task<IReadOnlyList<AccountOwnershipTransferRecord>> ListForAccountAsync(
        string accountId,
        CancellationToken cancellationToken)
    {
        using var context = CreateContext();
        var rows = await context.OwnershipTransfers.AsNoTracking()
            .Where(item => item.AccountId == accountId)
            .OrderBy(item => item.CreatedAt).ThenBy(item => item.TransferId)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return rows.Select(ToRecord).ToArray();
    }

    public async Task<AccountOwnershipTransferRecord> RecordConsentAsync(
        string transferId,
        string consentKind,
        PlatformActor actor,
        DateTimeOffset consentedAt,
        PlatformAuditEventRecord audit,
        CancellationToken cancellationToken)
    {
        _ = actor;
        using var context = CreateContext();
        var entity = await context.OwnershipTransfers
            .SingleOrDefaultAsync(item => item.TransferId == transferId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new PlatformNotFoundException("Ownership transfer was not found.");
        if (entity.Status is OwnershipTransferStatuses.Completed
            or OwnershipTransferStatuses.Cancelled
            or OwnershipTransferStatuses.Rejected)
        {
            throw new PlatformInvalidTransitionException(
                "A closed ownership transfer cannot record consent.",
                entity.Status,
                OwnershipTransferStatuses.Consented);
        }

        if (HasConsent(entity, consentKind))
        {
            return ToRecord(entity);
        }

        switch (consentKind)
        {
            case TransferConsentKind.CurrentOwner:
                entity.CurrentOwnerConsentAt = consentedAt;
                break;
            case TransferConsentKind.ProposedOwner:
                entity.ProposedOwnerConsentAt = consentedAt;
                break;
            case TransferConsentKind.OrganizationOwner:
                entity.OrganizationOwnerConsentAt = consentedAt;
                break;
            case TransferConsentKind.TargetAccountOwner:
                entity.TargetAccountOwnerConsentAt = consentedAt;
                break;
            default:
                throw new PlatformValidationException("Consent kind is not valid for this transfer.");
        }

        entity.UpdatedAt = consentedAt;
        entity.RowVersion += 1;
        if (entity.Status == OwnershipTransferStatuses.Requested && HasRequiredConsents(entity))
        {
            entity.Status = OwnershipTransferStatuses.Consented;
        }

        AddAudit(context, audit);
        await SaveAsync(context, cancellationToken).ConfigureAwait(false);
        return ToRecord(entity);
    }

    public async Task<AccountOwnershipTransferRecord> ApproveAsync(
        string transferId,
        string operatorId,
        DateTimeOffset approvedAt,
        PlatformAuditEventRecord audit,
        CancellationToken cancellationToken)
    {
        using var context = CreateContext();
        var entity = await context.OwnershipTransfers
            .SingleOrDefaultAsync(item => item.TransferId == transferId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new PlatformNotFoundException("Ownership transfer was not found.");
        if (entity.Status == OwnershipTransferStatuses.Approved)
        {
            return ToRecord(entity);
        }

        if (entity.Status is not (OwnershipTransferStatuses.Requested or OwnershipTransferStatuses.Consented))
        {
            throw new PlatformInvalidTransitionException(
                "Only a requested or consented ownership transfer can be approved.",
                entity.Status,
                OwnershipTransferStatuses.Approved);
        }

        if (!HasRequiredConsents(entity))
        {
            throw new PlatformConflictException(
                "All required ownership consents must be recorded before approval.",
                "consent_required");
        }

        entity.Status = OwnershipTransferStatuses.Approved;
        entity.ApprovedByOperatorId = operatorId;
        entity.UpdatedAt = approvedAt;
        entity.RowVersion += 1;
        AddAudit(context, audit);
        await SaveAsync(context, cancellationToken).ConfigureAwait(false);
        return ToRecord(entity);
    }

    public async Task<AccountOwnershipTransferRecord> CompleteAsync(
        string transferId,
        PlatformActor actor,
        DateTimeOffset completedAt,
        PlatformAuditEventRecord audit,
        CancellationToken cancellationToken)
    {
        _ = actor;
        using var context = CreateContext();
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken)
            .ConfigureAwait(false);
        var entity = await context.OwnershipTransfers
            .SingleOrDefaultAsync(item => item.TransferId == transferId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new PlatformNotFoundException("Ownership transfer was not found.");
        if (entity.Status == OwnershipTransferStatuses.Completed)
        {
            return ToRecord(entity);
        }

        if (entity.Status != OwnershipTransferStatuses.Approved)
        {
            throw new PlatformInvalidTransitionException(
                "Only an approved ownership transfer can be completed.",
                entity.Status,
                OwnershipTransferStatuses.Completed);
        }

        if (!HasRequiredConsents(entity) || entity.ApprovedByOperatorId is null)
        {
            throw new PlatformConflictException(
                "All required ownership consents and approval are required before completion.",
                "consent_required");
        }

        if (entity.Kind == OwnershipTransferKinds.AccountOwner)
        {
            await CompleteAccountOwnerAsync(context, entity, completedAt, cancellationToken)
                .ConfigureAwait(false);
        }
        else
        {
            await CompleteOrganizationMoveAsync(context, entity, completedAt, cancellationToken)
                .ConfigureAwait(false);
        }

        entity.Status = OwnershipTransferStatuses.Completed;
        entity.CompletedAt = completedAt;
        entity.UpdatedAt = completedAt;
        entity.RowVersion += 1;
        AddAudit(context, audit);
        await SaveAsync(context, cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return ToRecord(entity);
    }

    public async Task<AccountOwnershipTransferRecord> CloseAsync(
        string transferId,
        string terminalStatus,
        DateTimeOffset closedAt,
        string? reason,
        PlatformAuditEventRecord audit,
        CancellationToken cancellationToken)
    {
        using var context = CreateContext();
        var entity = await context.OwnershipTransfers
            .SingleOrDefaultAsync(item => item.TransferId == transferId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new PlatformNotFoundException("Ownership transfer was not found.");
        if (entity.Status is OwnershipTransferStatuses.Completed
            or OwnershipTransferStatuses.Cancelled
            or OwnershipTransferStatuses.Rejected)
        {
            return ToRecord(entity);
        }

        if (terminalStatus is not (OwnershipTransferStatuses.Cancelled or OwnershipTransferStatuses.Rejected))
        {
            throw new PlatformValidationException("Ownership transfer terminal status is not valid.");
        }

        entity.Status = terminalStatus;
        entity.Reason = reason ?? entity.Reason;
        entity.UpdatedAt = closedAt;
        entity.RowVersion += 1;
        AddAudit(context, audit);
        await SaveAsync(context, cancellationToken).ConfigureAwait(false);
        return ToRecord(entity);
    }

    private async Task CompleteAccountOwnerAsync(
        PlatformDbContext context,
        AccountOwnershipTransferEntity entity,
        DateTimeOffset completedAt,
        CancellationToken cancellationToken)
    {
        var currentMemberId = entity.CurrentOwnerMemberId
            ?? throw new PlatformConflictException("The transfer has no current owner member.", "owner_required");
        var proposedMemberId = entity.ProposedNewOwnerMemberId
            ?? throw new PlatformConflictException("The transfer has no proposed owner member.", "owner_required");
        var proposedMember = await context.AccountMembers
            .SingleOrDefaultAsync(item => item.AccountMemberId == proposedMemberId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new PlatformConflictException("The proposed new owner member does not exist.", "owner_required");
        if (proposedMember.AccountId != entity.AccountId
            || proposedMember.Status != AccountMemberStatuses.Active
            || proposedMember.UserId != entity.ProposedNewOwnerUserId)
        {
            throw new PlatformConflictException(
                "The proposed new owner must be an active member of the account.",
                "owner_required");
        }

        var currentAssignments = await context.AccountRoleAssignments
            .Where(item =>
                item.AccountId == entity.AccountId
                && item.AccountMemberId == currentMemberId
                && item.Role == AccountRoles.AccountOwner
                && item.RevokedAt == null)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        if (currentAssignments.Count == 0)
        {
            throw new PlatformConflictException(
                "The current owner no longer has an active account_owner role.",
                "owner_required");
        }

        var proposedOwnerExists = await context.AccountRoleAssignments.AsNoTracking()
            .AnyAsync(item =>
                item.AccountMemberId == proposedMemberId
                && item.Role == AccountRoles.AccountOwner
                && item.RevokedAt == null,
                cancellationToken).ConfigureAwait(false);
        if (!proposedOwnerExists)
        {
            context.AccountRoleAssignments.Add(new AccountRoleAssignmentEntity
            {
                AssignmentId = PlatformRules.NewId("arole"),
                AccountId = entity.AccountId,
                AccountMemberId = proposedMemberId,
                Role = AccountRoles.AccountOwner,
                GrantedByAccountMemberId = currentMemberId,
                CreatedAt = completedAt,
                RevokedAt = null,
                Reason = entity.Reason ?? "ownership transfer",
            });
        }

        foreach (var assignment in currentAssignments)
        {
            assignment.RevokedAt = completedAt;
            assignment.Reason = entity.Reason ?? "ownership transfer";
        }
    }

    private async Task CompleteOrganizationMoveAsync(
        PlatformDbContext context,
        AccountOwnershipTransferEntity entity,
        DateTimeOffset completedAt,
        CancellationToken cancellationToken)
    {
        var organizationId = entity.OrganizationId
            ?? throw new PlatformConflictException("The transfer has no organization.", "link_required");
        var targetAccountId = entity.TargetAccountId
            ?? throw new PlatformConflictException("The transfer has no target account.", "target_account_not_active");
        await EnsureNoPendingOrganizationWorkAsync(context, organizationId, cancellationToken)
            .ConfigureAwait(false);
        var sourceLink = await context.AccountOrganizations
            .SingleOrDefaultAsync(item =>
                item.AccountId == entity.AccountId
                && item.OrganizationId == organizationId
                && item.Status == AccountOrganizationStatuses.Active,
                cancellationToken).ConfigureAwait(false)
            ?? throw new PlatformConflictException(
                "The organization is no longer actively linked to the source account.",
                "link_required");
        var targetAccount = await context.CustomerAccounts.AsNoTracking()
            .SingleOrDefaultAsync(item => item.AccountId == targetAccountId, cancellationToken)
            .ConfigureAwait(false);
        if (targetAccount is null || targetAccount.Status != AccountStatuses.Active)
        {
            throw new PlatformConflictException(
                "The target account must exist and be active.",
                "target_account_not_active");
        }

        var otherActiveLink = await context.AccountOrganizations.AsNoTracking()
            .AnyAsync(item =>
                item.OrganizationId == organizationId
                && item.Status == AccountOrganizationStatuses.Active
                && item.AccountOrganizationId != sourceLink.AccountOrganizationId,
                cancellationToken).ConfigureAwait(false);
        if (otherActiveLink)
        {
            throw new PlatformConflictException(
                "The organization already has another active account link.",
                "organization_already_linked");
        }

        var targetHasPrimary = await context.AccountOrganizations.AsNoTracking()
            .AnyAsync(item =>
                item.AccountId == targetAccountId
                && item.Relationship == AccountOrganizationRelationships.Primary
                && item.Status == AccountOrganizationStatuses.Active,
                cancellationToken).ConfigureAwait(false);
        sourceLink.Status = AccountOrganizationStatuses.Removed;
        sourceLink.UpdatedAt = completedAt;
        sourceLink.RowVersion += 1;
        context.AccountOrganizations.Add(new AccountOrganizationEntity
        {
            AccountOrganizationId = PlatformRules.NewId("aorg"),
            AccountId = targetAccountId,
            OrganizationId = organizationId,
            Relationship = targetHasPrimary
                ? AccountOrganizationRelationships.Subordinate
                : AccountOrganizationRelationships.Primary,
            Status = AccountOrganizationStatuses.Active,
            CreatedAt = completedAt,
            UpdatedAt = completedAt,
            RowVersion = 1,
        });
    }

    private static async Task EnsureNoPendingOrganizationWorkAsync(
        PlatformDbContext context,
        string organizationId,
        CancellationToken cancellationToken)
    {
        var pendingProvisioning = await context.ProvisioningJobs.AsNoTracking()
            .AnyAsync(item =>
                item.OrganizationId == organizationId
                && (item.Status == ProvisioningJobStatuses.Pending
                    || item.Status == ProvisioningJobStatuses.Running),
                cancellationToken).ConfigureAwait(false);
        var pendingDeletion = await context.DeletionJobs.AsNoTracking()
            .AnyAsync(item =>
                item.OrganizationId == organizationId
                && (item.Status == DeletionJobStatuses.Queued
                    || item.Status == DeletionJobStatuses.Running
                    || item.Status == DeletionJobStatuses.Verifying),
                cancellationToken).ConfigureAwait(false);
        if (pendingProvisioning || pendingDeletion)
        {
            throw new PlatformConflictException(
                "The organization has pending provisioning or deletion work.",
                "pending_jobs");
        }
    }

    private static bool HasConsent(AccountOwnershipTransferEntity entity, string kind) =>
        kind switch
        {
            TransferConsentKind.CurrentOwner => entity.CurrentOwnerConsentAt is not null,
            TransferConsentKind.ProposedOwner => entity.ProposedOwnerConsentAt is not null,
            TransferConsentKind.OrganizationOwner => entity.OrganizationOwnerConsentAt is not null,
            TransferConsentKind.TargetAccountOwner => entity.TargetAccountOwnerConsentAt is not null,
            _ => false,
        };

    private static bool HasRequiredConsents(AccountOwnershipTransferEntity entity) =>
        entity.Kind == OwnershipTransferKinds.AccountOwner
            ? entity.CurrentOwnerConsentAt is not null && entity.ProposedOwnerConsentAt is not null
            : entity.CurrentOwnerConsentAt is not null
                && entity.OrganizationOwnerConsentAt is not null
                && entity.TargetAccountOwnerConsentAt is not null;
}
