namespace StoryForge.Platform;

public sealed class DeletionJobService
{
    private readonly IDeletionJobRepository _jobs;
    private readonly IAccountRepository _accounts;
    private readonly IPlatformClock _clock;

    public DeletionJobService(
        IDeletionJobRepository jobs,
        IAccountRepository accounts,
        IPlatformClock clock)
    {
        _jobs = jobs;
        _accounts = accounts;
        _clock = clock;
    }

    public async Task<DeletionJobRecord> CreateAsync(
        CreateDeletionJobRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var actor = PlatformRules.RequireActor(request.Actor);
        if (actor.ActorType is not (PlatformActorTypes.PlatformOperator or PlatformActorTypes.System))
        {
            throw new PlatformAccessDeniedException("A deletion job requires a platform operator or system actor.");
        }

        var now = _clock.UtcNow;
        var deletionId = request.DeletionId is null
            ? PlatformRules.NewId("del")
            : PlatformRules.RequireId(request.DeletionId, nameof(request.DeletionId));
        var accountId = PlatformRules.RequireId(request.AccountId, nameof(request.AccountId));
        var organizationId = PlatformRules.RequireId(request.OrganizationId, nameof(request.OrganizationId));
        var kind = PlatformRules.RequireChoice(request.Kind, nameof(request.Kind), DeletionJobKinds.All);
        if (request.ScheduledFor is not null && request.ScheduledFor < now)
        {
            throw new PlatformValidationException("Scheduled deletion time must not be in the past.");
        }

        _ = await _accounts.GetAccountAsync(accountId, cancellationToken).ConfigureAwait(false)
            ?? throw new PlatformNotFoundException("Customer account was not found.");
        var links = await _accounts.ListOrganizationLinksAsync(accountId, cancellationToken).ConfigureAwait(false);
        if (!links.Any(link =>
                link.OrganizationId == organizationId
                && link.Status != AccountOrganizationStatuses.Removed))
        {
            throw new PlatformConflictException(
                "The organization must belong to the account for deletion.",
                "organization_not_linked");
        }

        var job = new DeletionJobRecord(
            deletionId,
            accountId,
            organizationId,
            kind,
            DeletionJobStatuses.Queued,
            actor.ActorType,
            actor.ActorId,
            request.ScheduledFor,
            null,
            null,
            null,
            null,
            null,
            1);
        var reason = PlatformRules.OptionalReason(request.Reason);
        var audit = PlatformRules.Audit(
            now,
            actor,
            "deletion_job.queued",
            "deletion_job",
            deletionId,
            accountId: accountId,
            organizationId: organizationId,
            reason: reason,
            metadataJson: $"{{\"kind\":\"{kind}\"}}");
        return await _jobs.CreateAsync(job, audit, cancellationToken).ConfigureAwait(false);
    }

    public Task<DeletionJobRecord> StartAsync(
        DeletionJobActionRequest request,
        CancellationToken cancellationToken) =>
        TransitionAsync(
            request,
            [DeletionJobStatuses.Queued],
            DeletionJobStatuses.Running,
            "deletion_job.started",
            job => job with { StartedAt = _clock.UtcNow, ErrorCode = null },
            cancellationToken);

    public Task<DeletionJobRecord> BeginVerificationAsync(
        DeletionJobActionRequest request,
        CancellationToken cancellationToken) =>
        TransitionAsync(
            request,
            [DeletionJobStatuses.Running],
            DeletionJobStatuses.Verifying,
            "deletion_job.verification_started",
            job => job,
            cancellationToken);

    public async Task<DeletionJobRecord> CompleteAsync(
        CompleteDeletionJobRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var actor = RequireWorkerActor(request.Actor);
        var now = _clock.UtcNow;
        var deletionId = PlatformRules.RequireId(request.DeletionId, nameof(request.DeletionId));
        var certificateKey = PlatformRules.RequireText(
            request.CertificateObjectKey,
            nameof(request.CertificateObjectKey),
            512);
        var certificateSha = PlatformRules.RequireSha256(request.CertificateSha256);
        var job = await RequireJobAsync(deletionId, cancellationToken).ConfigureAwait(false);
        if (job.Status == DeletionJobStatuses.Succeeded)
        {
            return job;
        }

        if (job.Status != DeletionJobStatuses.Verifying)
        {
            throw new PlatformInvalidTransitionException(
                "Only a deletion job in verification can succeed.",
                job.Status,
                DeletionJobStatuses.Succeeded);
        }

        var updated = job with
        {
            Status = DeletionJobStatuses.Succeeded,
            CompletedAt = now,
            CertificateObjectKey = certificateKey,
            CertificateSha256 = certificateSha,
            ErrorCode = null,
        };
        var audit = PlatformRules.Audit(
            now,
            actor,
            "deletion_job.succeeded",
            "deletion_job",
            deletionId,
            accountId: job.AccountId,
            organizationId: job.OrganizationId);
        return await _jobs.UpdateAsync(updated, job.RowVersion, audit, cancellationToken).ConfigureAwait(false);
    }

    public async Task<DeletionJobRecord> FailAsync(
        FailDeletionJobRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var actor = RequireWorkerActor(request.Actor);
        var now = _clock.UtcNow;
        var deletionId = PlatformRules.RequireId(request.DeletionId, nameof(request.DeletionId));
        var errorCode = PlatformRules.RequireErrorCode(request.ErrorCode);
        var job = await RequireJobAsync(deletionId, cancellationToken).ConfigureAwait(false);
        if (job.Status == DeletionJobStatuses.Failed)
        {
            return job;
        }

        if (job.Status is not (DeletionJobStatuses.Queued
            or DeletionJobStatuses.Running
            or DeletionJobStatuses.Verifying))
        {
            throw new PlatformInvalidTransitionException(
                "Only an open deletion job can fail.",
                job.Status,
                DeletionJobStatuses.Failed);
        }

        var updated = job with
        {
            Status = DeletionJobStatuses.Failed,
            CompletedAt = now,
            ErrorCode = errorCode,
        };
        var audit = PlatformRules.Audit(
            now,
            actor,
            "deletion_job.failed",
            "deletion_job",
            deletionId,
            accountId: job.AccountId,
            organizationId: job.OrganizationId,
            outcome: PlatformAuditOutcomes.Failed,
            reason: PlatformRules.OptionalReason(request.Reason));
        return await _jobs.UpdateAsync(updated, job.RowVersion, audit, cancellationToken).ConfigureAwait(false);
    }

    public async Task<DeletionJobRecord> RetryAsync(
        DeletionJobActionRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var actor = RequireWorkerActor(request.Actor);
        var now = _clock.UtcNow;
        var deletionId = PlatformRules.RequireId(request.DeletionId, nameof(request.DeletionId));
        var job = await RequireJobAsync(deletionId, cancellationToken).ConfigureAwait(false);
        if (job.Status == DeletionJobStatuses.Queued)
        {
            return job;
        }

        if (job.Status != DeletionJobStatuses.Failed)
        {
            throw new PlatformInvalidTransitionException(
                "Only a failed deletion job can be retried.",
                job.Status,
                DeletionJobStatuses.Queued);
        }

        var updated = job with
        {
            Status = DeletionJobStatuses.Queued,
            StartedAt = null,
            CompletedAt = null,
            ErrorCode = null,
            CertificateObjectKey = null,
            CertificateSha256 = null,
        };
        var audit = PlatformRules.Audit(
            now,
            actor,
            "deletion_job.retried",
            "deletion_job",
            deletionId,
            accountId: job.AccountId,
            organizationId: job.OrganizationId,
            reason: PlatformRules.OptionalReason(request.Reason));
        return await _jobs.UpdateAsync(updated, job.RowVersion, audit, cancellationToken).ConfigureAwait(false);
    }

    public Task<DeletionJobRecord> GetAsync(string deletionId, CancellationToken cancellationToken) =>
        RequireJobAsync(PlatformRules.RequireId(deletionId, nameof(deletionId)), cancellationToken);

    private async Task<DeletionJobRecord> TransitionAsync(
        DeletionJobActionRequest request,
        IReadOnlyCollection<string> allowedFrom,
        string targetStatus,
        string auditAction,
        Func<DeletionJobRecord, DeletionJobRecord> update,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var actor = RequireWorkerActor(request.Actor);
        var now = _clock.UtcNow;
        var deletionId = PlatformRules.RequireId(request.DeletionId, nameof(request.DeletionId));
        var job = await RequireJobAsync(deletionId, cancellationToken).ConfigureAwait(false);
        if (job.Status == targetStatus)
        {
            return job;
        }

        if (!allowedFrom.Contains(job.Status, StringComparer.Ordinal))
        {
            throw new PlatformInvalidTransitionException(
                $"Deletion job cannot move to {targetStatus}.",
                job.Status,
                targetStatus);
        }

        var updated = update(job) with { Status = targetStatus };
        var audit = PlatformRules.Audit(
            now,
            actor,
            auditAction,
            "deletion_job",
            deletionId,
            accountId: job.AccountId,
            organizationId: job.OrganizationId,
            reason: PlatformRules.OptionalReason(request.Reason));
        return await _jobs.UpdateAsync(updated, job.RowVersion, audit, cancellationToken).ConfigureAwait(false);
    }

    private static PlatformActor RequireWorkerActor(PlatformActor actor)
    {
        var required = PlatformRules.RequireActor(actor);
        if (required.ActorType is not (PlatformActorTypes.PlatformOperator or PlatformActorTypes.System))
        {
            throw new PlatformAccessDeniedException("This deletion action requires a platform operator or system actor.");
        }

        return required;
    }

    private async Task<DeletionJobRecord> RequireJobAsync(
        string deletionId,
        CancellationToken cancellationToken) =>
        await _jobs.GetDeletionAsync(deletionId, cancellationToken).ConfigureAwait(false)
            ?? throw new PlatformNotFoundException("Deletion job was not found.");
}
