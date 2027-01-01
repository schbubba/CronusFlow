using Microsoft.EntityFrameworkCore;

namespace StoryForge.Platform.Data;

public sealed partial class PlatformStore
{
    public async Task<ProvisioningJobRecord> EnqueueCreateAccountAsync(
        EnqueueCreateAccountRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var actor = PlatformRules.RequireActor(request.Actor);
        var idempotencyKey = PlatformRules.RequireIdempotencyKey(request.IdempotencyKey);
        var accountId = PlatformRules.RequireId(request.AccountId, nameof(request.AccountId));
        var organizationId = PlatformRules.RequireId(request.OrganizationId, nameof(request.OrganizationId));
        var organizationDisplayName = PlatformRules.RequireText(
            request.OrganizationDisplayName,
            nameof(request.OrganizationDisplayName),
            200);
        var displayName = PlatformRules.RequireText(request.DisplayName, nameof(request.DisplayName), 200);
        var legalName = PlatformRules.OptionalText(request.LegalName, nameof(request.LegalName), 300);
        var slug = PlatformRules.RequireSlug(request.Slug);
        var isolationTier = PlatformRules.RequireChoice(request.IsolationTier, nameof(request.IsolationTier), IsolationTiers.All);
        var dataRegion = PlatformRules.RequireRegion(request.DataRegion);
        var email = PlatformRules.RequireEmail(request.BillingContactEmail);
        var ownerUserId = PlatformRules.RequireId(request.OwnerUserId, nameof(request.OwnerUserId));
        var now = _clock.UtcNow;
        using var context = CreateContext();
        var existing = await context.ProvisioningJobs.AsNoTracking()
            .SingleOrDefaultAsync(item => item.IdempotencyKey == idempotencyKey, cancellationToken)
            .ConfigureAwait(false);
        if (existing is not null)
        {
            var matchingAccount = existing.Kind == ProvisioningJobKinds.CreateAccount
                && existing.AccountId == accountId
                && existing.OrganizationId == organizationId
                && existing.OrganizationDisplayName == organizationDisplayName
                ? await context.CustomerAccounts.AsNoTracking()
                    .SingleOrDefaultAsync(item => item.AccountId == accountId, cancellationToken)
                    .ConfigureAwait(false)
                : null;
            var matchingOwner = matchingAccount is not null
                && await context.AccountMembers.AsNoTracking()
                    .AnyAsync(item =>
                        item.AccountId == accountId
                        && item.UserId == ownerUserId
                        && item.Status == AccountMemberStatuses.Active,
                        cancellationToken).ConfigureAwait(false);
            if (matchingAccount is not null
                && matchingOwner
                && matchingAccount.DisplayName == displayName
                && matchingAccount.LegalName == legalName
                && matchingAccount.Slug == slug
                && matchingAccount.IsolationTier == isolationTier
                && matchingAccount.DataRegion == dataRegion
                && matchingAccount.BillingContactEmail == email)
            {
                return ToRecord(existing);
            }

            throw new PlatformConflictException(
                "The idempotency key is already used for a different provisioning request.",
                "idempotency_conflict");
        }

        var jobId = request.JobId is null
            ? PlatformRules.NewId("job")
            : PlatformRules.RequireId(request.JobId, nameof(request.JobId));
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken)
            .ConfigureAwait(false);
        var account = new CustomerAccountEntity
        {
            AccountId = accountId,
            DisplayName = displayName,
            LegalName = legalName,
            Slug = slug,
            Status = AccountStatuses.Pending,
            IsolationTier = isolationTier,
            DataRegion = dataRegion,
            BillingContactEmail = email,
            CreatedAt = now,
            ActivatedAt = null,
            UpdatedAt = now,
            TerminatedAt = null,
            RowVersion = 1,
        };
        var ownerMemberId = PlatformRules.NewId("amem");
        var ownerMember = new AccountMemberEntity
        {
            AccountMemberId = ownerMemberId,
            AccountId = accountId,
            UserId = ownerUserId,
            Status = AccountMemberStatuses.Active,
            CreatedAt = now,
            AcceptedAt = now,
            UpdatedAt = now,
        };
        var ownerRoleId = PlatformRules.NewId("arole");
        var ownerRole = new AccountRoleAssignmentEntity
        {
            AssignmentId = ownerRoleId,
            AccountId = accountId,
            AccountMemberId = ownerMemberId,
            Role = AccountRoles.AccountOwner,
            GrantedByAccountMemberId = null,
            CreatedAt = now,
            RevokedAt = null,
            Reason = "account provisioning",
        };
        var jobEntity = new ProvisioningJobEntity
        {
            JobId = jobId,
            IdempotencyKey = idempotencyKey,
            AccountId = accountId,
            OrganizationId = organizationId,
            OrganizationDisplayName = organizationDisplayName,
            Kind = ProvisioningJobKinds.CreateAccount,
            Status = ProvisioningJobStatuses.Pending,
            Attempt = 0,
            RequestedByOperatorId = actor.ActorType == PlatformActorTypes.PlatformOperator ? actor.ActorId : null,
            RequestedByUserId = actor.ActorType == PlatformActorTypes.Customer ? actor.ActorId : null,
            CurrentStep = null,
            ErrorCode = null,
            ErrorSummary = null,
            LeaseOwner = null,
            LeaseExpiresAt = null,
            AvailableAt = null,
            CreatedAt = now,
            StartedAt = null,
            FinishedAt = null,
            RowVersion = 1,
        };
        context.CustomerAccounts.Add(account);
        context.AccountMembers.Add(ownerMember);
        context.AccountRoleAssignments.Add(ownerRole);
        context.ProvisioningJobs.Add(jobEntity);
        AddAudit(context, PlatformRules.Audit(
            now,
            actor,
            "provisioning_job.enqueued",
            "provisioning_job",
            jobId,
            accountId: accountId,
            organizationId: organizationId,
            metadataJson: $"{{\"kind\":\"{ProvisioningJobKinds.CreateAccount}\"}}"));
        await SaveAsync(
            context,
            cancellationToken,
            "A customer account with this id or slug or provisioning request already exists.")
            .ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return ToRecord(jobEntity);
    }

    public async Task<ProvisioningJobRecord> EnqueueCreateOrganizationAsync(
        EnqueueCreateOrganizationRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var actor = PlatformRules.RequireActor(request.Actor);
        var idempotencyKey = PlatformRules.RequireIdempotencyKey(request.IdempotencyKey);
        var accountId = PlatformRules.RequireId(request.AccountId, nameof(request.AccountId));
        var organizationId = PlatformRules.RequireId(request.OrganizationId, nameof(request.OrganizationId));
        var displayName = PlatformRules.RequireText(request.OrganizationDisplayName, nameof(request.OrganizationDisplayName), 200);
        var now = _clock.UtcNow;
        using var context = CreateContext();
        var existing = await context.ProvisioningJobs.AsNoTracking()
            .SingleOrDefaultAsync(item => item.IdempotencyKey == idempotencyKey, cancellationToken)
            .ConfigureAwait(false);
        if (existing is not null)
        {
            if (existing.Kind == ProvisioningJobKinds.CreateOrganization
                && existing.AccountId == accountId
                && existing.OrganizationId == organizationId
                && existing.OrganizationDisplayName == displayName)
            {
                return ToRecord(existing);
            }

            throw new PlatformConflictException(
                "The idempotency key is already used for a different provisioning request.",
                "idempotency_conflict");
        }

        var account = await context.CustomerAccounts.AsNoTracking()
            .SingleOrDefaultAsync(item => item.AccountId == accountId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new PlatformNotFoundException("Customer account was not found.");
        if (account.Status != AccountStatuses.Active)
        {
            throw new PlatformConflictException(
                "A new organization can only be provisioned under an active account.",
                "account_not_active");
        }

        var orgLinked = await context.AccountOrganizations.AsNoTracking()
            .AnyAsync(item => item.OrganizationId == organizationId && item.Status == AccountOrganizationStatuses.Active,
                cancellationToken).ConfigureAwait(false);
        if (orgLinked)
        {
            throw new PlatformConflictException(
                "The organization is already linked to an active account.",
                "organization_already_linked");
        }

        var jobId = request.JobId is null
            ? PlatformRules.NewId("job")
            : PlatformRules.RequireId(request.JobId, nameof(request.JobId));
        var entity = new ProvisioningJobEntity
        {
            JobId = jobId,
            IdempotencyKey = idempotencyKey,
            AccountId = accountId,
            OrganizationId = organizationId,
            OrganizationDisplayName = displayName,
            Kind = ProvisioningJobKinds.CreateOrganization,
            Status = ProvisioningJobStatuses.Pending,
            Attempt = 0,
            RequestedByOperatorId = actor.ActorType == PlatformActorTypes.PlatformOperator ? actor.ActorId : null,
            RequestedByUserId = actor.ActorType == PlatformActorTypes.Customer ? actor.ActorId : null,
            CreatedAt = now,
            RowVersion = 1,
        };
        context.ProvisioningJobs.Add(entity);
        AddAudit(context, PlatformRules.Audit(
            now,
            actor,
            "provisioning_job.enqueued",
            "provisioning_job",
            jobId,
            accountId: accountId,
            organizationId: organizationId,
            metadataJson: $"{{\"kind\":\"{ProvisioningJobKinds.CreateOrganization}\"}}"));
        await SaveAsync(context, cancellationToken).ConfigureAwait(false);
        return ToRecord(entity);
    }

    public async Task<ProvisioningJobRecord> EnqueueTransitionAsync(
        EnqueueTransitionJobRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var actor = PlatformRules.RequireActor(request.Actor);
        var idempotencyKey = PlatformRules.RequireIdempotencyKey(request.IdempotencyKey);
        var accountId = PlatformRules.RequireId(request.AccountId, nameof(request.AccountId));
        var kind = request.Action switch
        {
            TenantLifecycleActions.SuspendAccount => ProvisioningJobKinds.Suspend,
            TenantLifecycleActions.ResumeAccount => ProvisioningJobKinds.Resume,
            TenantLifecycleActions.RequestTermination => ProvisioningJobKinds.Terminate,
            _ => throw new PlatformValidationException("Only suspend, resume or terminate can be queued as a provisioning job."),
        };
        var now = _clock.UtcNow;
        using var context = CreateContext();
        var existing = await context.ProvisioningJobs.AsNoTracking()
            .SingleOrDefaultAsync(item => item.IdempotencyKey == idempotencyKey, cancellationToken)
            .ConfigureAwait(false);
        if (existing is not null)
        {
            if (existing.Kind == kind && existing.AccountId == accountId)
            {
                return ToRecord(existing);
            }

            throw new PlatformConflictException(
                "The idempotency key is already used for a different provisioning request.",
                "idempotency_conflict");
        }

        _ = await context.CustomerAccounts.AsNoTracking()
            .SingleOrDefaultAsync(item => item.AccountId == accountId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new PlatformNotFoundException("Customer account was not found.");
        var jobId = request.JobId is null
            ? PlatformRules.NewId("job")
            : PlatformRules.RequireId(request.JobId, nameof(request.JobId));
        var entity = new ProvisioningJobEntity
        {
            JobId = jobId,
            IdempotencyKey = idempotencyKey,
            AccountId = accountId,
            Kind = kind,
            Status = ProvisioningJobStatuses.Pending,
            Attempt = 0,
            RequestedByOperatorId = actor.ActorType == PlatformActorTypes.PlatformOperator ? actor.ActorId : null,
            RequestedByUserId = actor.ActorType == PlatformActorTypes.Customer ? actor.ActorId : null,
            CreatedAt = now,
            RowVersion = 1,
        };
        context.ProvisioningJobs.Add(entity);
        AddAudit(context, PlatformRules.Audit(
            now,
            actor,
            "provisioning_job.enqueued",
            "provisioning_job",
            jobId,
            accountId: accountId,
            metadataJson: $"{{\"kind\":\"{kind}\"}}"));
        await SaveAsync(context, cancellationToken).ConfigureAwait(false);
        return ToRecord(entity);
    }

    public async Task<ProvisioningJobRecord?> GetJobAsync(
        string jobId,
        CancellationToken cancellationToken)
    {
        using var context = CreateContext();
        var entity = await context.ProvisioningJobs.AsNoTracking()
            .SingleOrDefaultAsync(item => item.JobId == jobId, cancellationToken)
            .ConfigureAwait(false);
        return entity is null ? null : ToRecord(entity);
    }

    public async Task<ProvisioningJobRecord?> GetByIdempotencyKeyAsync(
        string idempotencyKey,
        CancellationToken cancellationToken)
    {
        using var context = CreateContext();
        var entity = await context.ProvisioningJobs.AsNoTracking()
            .SingleOrDefaultAsync(item => item.IdempotencyKey == idempotencyKey, cancellationToken)
            .ConfigureAwait(false);
        return entity is null ? null : ToRecord(entity);
    }

    public async Task<IReadOnlyList<ProvisioningJobRecord>> ListJobsAsync(
        int limit,
        CancellationToken cancellationToken)
    {
        using var context = CreateContext();
        var rows = await context.ProvisioningJobs.AsNoTracking()
            .OrderBy(item => item.CreatedAt).ThenBy(item => item.JobId)
            .Take(limit)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return rows.Select(ToRecord).ToArray();
    }

    public async Task<ProvisioningJobRecord?> ClaimNextAsync(
        string workerId,
        DateTimeOffset now,
        TimeSpan leaseDuration,
        int maxAttempts,
        CancellationToken cancellationToken)
    {
        _ = maxAttempts;
        using var context = CreateContext();
        var candidates = await context.ProvisioningJobs.AsNoTracking()
            .Where(item =>
                (item.Status == ProvisioningJobStatuses.Pending
                    && (item.AvailableAt == null || item.AvailableAt <= now))
                || (item.Status == ProvisioningJobStatuses.Running
                    && item.LeaseExpiresAt != null
                    && item.LeaseExpiresAt <= now))
            .OrderBy(item => item.CreatedAt).ThenBy(item => item.JobId)
            .Take(10)
            .Select(item => item.JobId)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var leaseExpiresAt = now.Add(leaseDuration);
        foreach (var jobId in candidates)
        {
            var updated = await context.ProvisioningJobs
                .Where(item => item.JobId == jobId
                    && ((item.Status == ProvisioningJobStatuses.Pending
                            && (item.AvailableAt == null || item.AvailableAt <= now))
                        || (item.Status == ProvisioningJobStatuses.Running
                            && item.LeaseExpiresAt != null
                            && item.LeaseExpiresAt <= now)))
                .ExecuteUpdateAsync(
                    setters => setters
                        .SetProperty(item => item.Status, ProvisioningJobStatuses.Running)
                        .SetProperty(item => item.Attempt, item => item.Attempt + 1)
                        .SetProperty(item => item.LeaseOwner, workerId)
                        .SetProperty(item => item.LeaseExpiresAt, leaseExpiresAt)
                        .SetProperty(item => item.StartedAt, item => item.StartedAt ?? now)
                        .SetProperty(item => item.AvailableAt, (DateTimeOffset?)null)
                        .SetProperty(item => item.ErrorCode, (string?)null)
                        .SetProperty(item => item.ErrorSummary, (string?)null)
                        .SetProperty(item => item.RowVersion, item => item.RowVersion + 1),
                    cancellationToken).ConfigureAwait(false);
            if (updated == 1)
            {
                var entity = await context.ProvisioningJobs.AsNoTracking()
                    .SingleAsync(item => item.JobId == jobId, cancellationToken).ConfigureAwait(false);
                return ToRecord(entity);
            }
        }

        return null;
    }

    public async Task<bool> RenewLeaseAsync(
        string jobId,
        string workerId,
        DateTimeOffset now,
        DateTimeOffset leaseExpiresAt,
        CancellationToken cancellationToken)
    {
        _ = now;
        using var context = CreateContext();
        var updated = await context.ProvisioningJobs
            .Where(item => item.JobId == jobId
                && item.Status == ProvisioningJobStatuses.Running
                && item.LeaseOwner == workerId)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(item => item.LeaseExpiresAt, leaseExpiresAt)
                    .SetProperty(item => item.RowVersion, item => item.RowVersion + 1),
                cancellationToken).ConfigureAwait(false);
        return updated == 1;
    }

    public async Task<bool> MarkStepAsync(
        string jobId,
        string workerId,
        string step,
        CancellationToken cancellationToken)
    {
        using var context = CreateContext();
        var updated = await context.ProvisioningJobs
            .Where(item => item.JobId == jobId
                && item.Status == ProvisioningJobStatuses.Running
                && item.LeaseOwner == workerId)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(item => item.CurrentStep, step)
                    .SetProperty(item => item.RowVersion, item => item.RowVersion + 1),
                cancellationToken).ConfigureAwait(false);
        return updated == 1;
    }

    public async Task<ProvisioningJobRecord> CompleteAsync(
        string jobId,
        string workerId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        using var context = CreateContext();
        var entity = await context.ProvisioningJobs
            .SingleOrDefaultAsync(item => item.JobId == jobId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new PlatformNotFoundException("Provisioning job was not found.");
        if (entity.Status == ProvisioningJobStatuses.Succeeded)
        {
            return ToRecord(entity);
        }

        if (entity.Status != ProvisioningJobStatuses.Running || entity.LeaseOwner != workerId)
        {
            throw new PlatformConflictException(
                "The provisioning worker no longer owns the job lease.",
                PlatformErrorCodes.LeaseLost);
        }

        entity.Status = ProvisioningJobStatuses.Succeeded;
        entity.FinishedAt = now;
        entity.LeaseOwner = null;
        entity.LeaseExpiresAt = null;
        entity.AvailableAt = null;
        entity.ErrorCode = null;
        entity.ErrorSummary = null;
        entity.RowVersion += 1;
        AddAudit(context, PlatformRules.Audit(
            now,
            PlatformActor.System(workerId),
            "provisioning_job.succeeded",
            "provisioning_job",
            jobId,
            accountId: entity.AccountId,
            organizationId: entity.OrganizationId,
            metadataJson: $"{{\"kind\":\"{entity.Kind}\"}}"));
        await SaveAsync(context, cancellationToken).ConfigureAwait(false);
        return ToRecord(entity);
    }

    public async Task<ProvisioningJobRecord> FailAsync(
        string jobId,
        string workerId,
        DateTimeOffset now,
        string errorCode,
        string errorSummary,
        DateTimeOffset? retryAt,
        bool terminal,
        CancellationToken cancellationToken)
    {
        using var context = CreateContext();
        var entity = await context.ProvisioningJobs
            .SingleOrDefaultAsync(item => item.JobId == jobId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new PlatformNotFoundException("Provisioning job was not found.");
        if (entity.Status is ProvisioningJobStatuses.Succeeded or ProvisioningJobStatuses.Failed or ProvisioningJobStatuses.Cancelled)
        {
            return ToRecord(entity);
        }

        if (entity.Status != ProvisioningJobStatuses.Running || entity.LeaseOwner != workerId)
        {
            throw new PlatformConflictException(
                "The provisioning worker no longer owns the job lease.",
                PlatformErrorCodes.LeaseLost);
        }

        entity.Status = terminal ? ProvisioningJobStatuses.Failed : ProvisioningJobStatuses.Pending;
        entity.ErrorCode = errorCode;
        entity.ErrorSummary = errorSummary;
        entity.LeaseOwner = null;
        entity.LeaseExpiresAt = null;
        entity.AvailableAt = terminal ? null : retryAt;
        entity.FinishedAt = terminal ? now : null;
        entity.RowVersion += 1;
        AddAudit(context, PlatformRules.Audit(
            now,
            PlatformActor.System(workerId),
            "provisioning_job.failed",
            "provisioning_job",
            jobId,
            accountId: entity.AccountId,
            organizationId: entity.OrganizationId,
            outcome: PlatformAuditOutcomes.Failed,
            metadataJson: $"{{\"terminal\":{(terminal ? "true" : "false")},\"errorCode\":\"{errorCode}\"}}"));
        await SaveAsync(context, cancellationToken).ConfigureAwait(false);
        return ToRecord(entity);
    }

    public async Task<ProvisioningJobRecord> CancelAsync(
        string jobId,
        PlatformActor actor,
        string? reason,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        using var context = CreateContext();
        var entity = await context.ProvisioningJobs
            .SingleOrDefaultAsync(item => item.JobId == jobId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new PlatformNotFoundException("Provisioning job was not found.");
        if (entity.Status == ProvisioningJobStatuses.Cancelled)
        {
            return ToRecord(entity);
        }

        if (entity.Status is ProvisioningJobStatuses.Succeeded or ProvisioningJobStatuses.Failed)
        {
            throw new PlatformInvalidTransitionException(
                "A completed provisioning job cannot be cancelled.",
                entity.Status,
                ProvisioningJobStatuses.Cancelled);
        }

        entity.Status = ProvisioningJobStatuses.Cancelled;
        entity.FinishedAt = now;
        entity.LeaseOwner = null;
        entity.LeaseExpiresAt = null;
        entity.AvailableAt = null;
        entity.RowVersion += 1;
        AddAudit(context, PlatformRules.Audit(
            now,
            actor,
            "provisioning_job.cancelled",
            "provisioning_job",
            jobId,
            accountId: entity.AccountId,
            organizationId: entity.OrganizationId,
            reason: reason));
        await SaveAsync(context, cancellationToken).ConfigureAwait(false);
        return ToRecord(entity);
    }

    public async Task<ProvisioningAccountSnapshot> EnsureAccountReadyAsync(
        ProvisioningJobRecord job,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(job);
        var accountId = PlatformRules.RequireId(job.AccountId, nameof(job.AccountId));
        using var context = CreateContext();
        var account = await context.CustomerAccounts.AsNoTracking()
            .SingleOrDefaultAsync(item => item.AccountId == accountId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new PlatformNotFoundException("Customer account was not found.");
        if (account.Status is not (AccountStatuses.Pending or AccountStatuses.Active))
        {
            throw new PlatformConflictException(
                "The provisioning account is not pending or active.",
                "account_not_provisionable");
        }

        var owner = await FindOwnerAsync(context, accountId, cancellationToken).ConfigureAwait(false);
        var links = await context.AccountOrganizations.AsNoTracking()
            .Where(item => item.AccountId == accountId && item.Status == AccountOrganizationStatuses.Active)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var primary = links.FirstOrDefault(item => item.Relationship == AccountOrganizationRelationships.Primary);
        return new ProvisioningAccountSnapshot(
            account.AccountId,
            account.Status,
            owner.UserId,
            owner.AccountMemberId,
            owner.AssignmentId,
            primary?.OrganizationId,
            job.OrganizationId is not null && links.Any(item => item.OrganizationId == job.OrganizationId));
    }

    public async Task<ProvisioningAccountSnapshot> GetAccountSnapshotAsync(
        string accountId,
        CancellationToken cancellationToken)
    {
        using var context = CreateContext();
        var account = await context.CustomerAccounts.AsNoTracking()
            .SingleOrDefaultAsync(item => item.AccountId == accountId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new PlatformNotFoundException("Customer account was not found.");
        var owner = await FindOwnerAsync(context, accountId, cancellationToken).ConfigureAwait(false);
        var links = await context.AccountOrganizations.AsNoTracking()
            .Where(item => item.AccountId == accountId && item.Status == AccountOrganizationStatuses.Active)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var primary = links.FirstOrDefault(item => item.Relationship == AccountOrganizationRelationships.Primary);
        return new ProvisioningAccountSnapshot(
            account.AccountId,
            account.Status,
            owner.UserId,
            owner.AccountMemberId,
            owner.AssignmentId,
            primary?.OrganizationId,
            links.Count > 0);
    }

    public async Task EnsureOrganizationLinkAsync(
        ProvisioningJobRecord job,
        string ownerUserId,
        CancellationToken cancellationToken)
    {
        _ = ownerUserId;
        ArgumentNullException.ThrowIfNull(job);
        var accountId = PlatformRules.RequireId(job.AccountId, nameof(job.AccountId));
        var organizationId = PlatformRules.RequireId(job.OrganizationId, nameof(job.OrganizationId));
        var now = _clock.UtcNow;
        using var context = CreateContext();
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken)
            .ConfigureAwait(false);
        var active = await context.AccountOrganizations.AsNoTracking()
            .SingleOrDefaultAsync(item =>
                item.AccountId == accountId
                && item.OrganizationId == organizationId
                && item.Status == AccountOrganizationStatuses.Active,
                cancellationToken).ConfigureAwait(false);
        if (active is not null)
        {
            return;
        }

        _ = await context.CustomerAccounts.AsNoTracking()
            .SingleOrDefaultAsync(item => item.AccountId == accountId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new PlatformNotFoundException("Customer account was not found.");
        var hasPrimary = await context.AccountOrganizations.AsNoTracking()
            .AnyAsync(item =>
                item.AccountId == accountId
                && item.Relationship == AccountOrganizationRelationships.Primary
                && item.Status == AccountOrganizationStatuses.Active,
                cancellationToken).ConfigureAwait(false);
        var link = new AccountOrganizationEntity
        {
            AccountOrganizationId = PlatformRules.NewId("aorg"),
            AccountId = accountId,
            OrganizationId = organizationId,
            Relationship = hasPrimary
                ? AccountOrganizationRelationships.Subordinate
                : AccountOrganizationRelationships.Primary,
            Status = AccountOrganizationStatuses.Active,
            CreatedAt = now,
            UpdatedAt = now,
            RowVersion = 1,
        };
        context.AccountOrganizations.Add(link);
        AddAudit(context, PlatformRules.Audit(
            now,
            PlatformActor.System("provisioning"),
            "account.organization_linked",
            "account_organization",
            link.AccountOrganizationId,
            accountId: accountId,
            organizationId: organizationId,
            metadataJson: $"{{\"relationship\":\"{link.Relationship}\"}}"));
        await SaveAsync(context, cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task<(string UserId, string AccountMemberId, string AssignmentId)> FindOwnerAsync(
        PlatformDbContext context,
        string accountId,
        CancellationToken cancellationToken)
    {
        var ownerAssignment = await (
                from assignment in context.AccountRoleAssignments.AsNoTracking()
                join member in context.AccountMembers.AsNoTracking()
                    on assignment.AccountMemberId equals member.AccountMemberId
                where assignment.AccountId == accountId
                    && assignment.Role == AccountRoles.AccountOwner
                    && assignment.RevokedAt == null
                    && member.Status == AccountMemberStatuses.Active
                orderby assignment.CreatedAt, assignment.AssignmentId
                select new { member.UserId, member.AccountMemberId, assignment.AssignmentId })
            .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false)
            ?? throw new PlatformConflictException(
                "The account has no active owner role assignment.",
                "owner_required");
        return (ownerAssignment.UserId, ownerAssignment.AccountMemberId, ownerAssignment.AssignmentId);
    }
}
