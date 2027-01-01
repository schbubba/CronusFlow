namespace StoryForge.Platform;

public sealed class DataExportJobService
{
    private readonly IDataExportJobRepository _jobs;
    private readonly IAccountRepository _accounts;
    private readonly ISupportAccessGrantRepository _grants;
    private readonly IPlatformClock _clock;

    public DataExportJobService(
        IDataExportJobRepository jobs,
        IAccountRepository accounts,
        ISupportAccessGrantRepository grants,
        IPlatformClock clock)
    {
        _jobs = jobs;
        _accounts = accounts;
        _grants = grants;
        _clock = clock;
    }

    public async Task<DataExportJobRecord> CreateAsync(
        CreateDataExportJobRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var actor = PlatformRules.RequireActor(request.Actor);
        if (actor.ActorType is not (PlatformActorTypes.Customer or PlatformActorTypes.PlatformOperator))
        {
            throw new PlatformAccessDeniedException("Only a customer or platform operator can request a data export.");
        }

        var now = _clock.UtcNow;
        var exportId = request.ExportId is null
            ? PlatformRules.NewId("exp")
            : PlatformRules.RequireId(request.ExportId, nameof(request.ExportId));
        var accountId = PlatformRules.RequireId(request.AccountId, nameof(request.AccountId));
        var organizationId = PlatformRules.RequireId(request.OrganizationId, nameof(request.OrganizationId));
        if (request.FormatVersion is < 1 or > 16)
        {
            throw new PlatformValidationException("Export format version is not supported.");
        }

        var account = await _accounts.GetAccountAsync(accountId, cancellationToken).ConfigureAwait(false)
            ?? throw new PlatformNotFoundException("Customer account was not found.");
        if (account.Status is AccountStatuses.Terminating or AccountStatuses.Terminated or AccountStatuses.Deleted)
        {
            throw new PlatformInvalidTransitionException(
                "A data export cannot start for a terminating or terminated account.",
                account.Status,
                AccountStatuses.Active);
        }

        var link = await _accounts.FindActiveOrganizationLinkAsync(accountId, organizationId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new PlatformConflictException(
                "The organization must be actively linked to the account for export.",
                "organization_not_linked");

        string? supportGrantId = null;
        if (request.SupportGrantId is not null)
        {
            supportGrantId = PlatformRules.RequireId(request.SupportGrantId, nameof(request.SupportGrantId));
            if (actor.ActorType != PlatformActorTypes.PlatformOperator)
            {
                throw new PlatformAccessDeniedException("A support grant export requires a platform operator actor.");
            }

            var grant = await _grants.GetGrantAsync(supportGrantId, cancellationToken).ConfigureAwait(false)
                ?? throw new PlatformNotFoundException("Support access grant was not found.");
            if (grant.Status != SupportAccessGrantStatuses.Active
                || grant.AccountId != accountId
                || (grant.OrganizationId is not null && grant.OrganizationId != organizationId)
                || grant.Scope is not (SupportAccessScopes.OrganizationRead or SupportAccessScopes.OrganizationWrite))
            {
                throw new PlatformConflictException(
                    "The support access grant is not active for this organization.",
                    "support_grant_required");
            }
        }

        var job = new DataExportJobRecord(
            exportId,
            accountId,
            organizationId,
            actor.ActorType == PlatformActorTypes.Customer ? actor.ActorId : null,
            actor.ActorType == PlatformActorTypes.PlatformOperator ? actor.ActorId : null,
            supportGrantId,
            DataExportJobStatuses.Queued,
            request.FormatVersion,
            null,
            null,
            null,
            null,
            null,
            now,
            null,
            null,
            null,
            1);
        _ = link;
        var audit = PlatformRules.Audit(
            now,
            actor,
            "data_export.queued",
            "data_export_job",
            exportId,
            accountId: accountId,
            organizationId: organizationId);
        return await _jobs.CreateAsync(job, audit, cancellationToken).ConfigureAwait(false);
    }

    public Task<DataExportJobRecord> StartAsync(
        DataExportJobActionRequest request,
        CancellationToken cancellationToken) =>
        TransitionAsync(
            request,
            [DataExportJobStatuses.Queued],
            DataExportJobStatuses.Running,
            "data_export.started",
            job => job with { StartedAt = _clock.UtcNow },
            cancellationToken);

    public async Task<DataExportJobRecord> CompleteAsync(
        CompleteDataExportJobRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var actor = RequireWorkerActor(request.Actor);
        var now = _clock.UtcNow;
        var exportId = PlatformRules.RequireId(request.ExportId, nameof(request.ExportId));
        var objectKey = PlatformRules.RequireText(request.ObjectKey, nameof(request.ObjectKey), 512);
        if (request.SizeBytes < 0)
        {
            throw new PlatformValidationException("Export size must not be negative.");
        }

        var sha256 = PlatformRules.RequireSha256(request.Sha256);
        if (request.ExpiresAt <= now)
        {
            throw new PlatformValidationException("Export expiry must be in the future.");
        }

        var encryptionKeyRef = PlatformRules.OptionalText(request.EncryptionKeyRef, nameof(request.EncryptionKeyRef), 256);
        var job = await RequireJobAsync(exportId, cancellationToken).ConfigureAwait(false);
        if (job.Status == DataExportJobStatuses.Ready)
        {
            return job;
        }

        EnsureStatus(job.Status, DataExportJobStatuses.Running, DataExportJobStatuses.Ready);
        var updated = job with
        {
            Status = DataExportJobStatuses.Ready,
            ObjectKey = objectKey,
            SizeBytes = request.SizeBytes,
            Sha256 = sha256,
            EncryptionKeyRef = encryptionKeyRef,
            ExpiresAt = request.ExpiresAt,
            CompletedAt = now,
            ErrorCode = null,
        };
        var audit = PlatformRules.Audit(
            now,
            actor,
            "data_export.completed",
            "data_export_job",
            exportId,
            accountId: job.AccountId,
            organizationId: job.OrganizationId,
            metadataJson: $"{{\"sizeBytes\":{request.SizeBytes}}}");
        return await _jobs.UpdateAsync(updated, job.RowVersion, audit, cancellationToken).ConfigureAwait(false);
    }

    public async Task<DataExportJobRecord> FailAsync(
        FailDataExportJobRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var actor = RequireWorkerActor(request.Actor);
        var now = _clock.UtcNow;
        var exportId = PlatformRules.RequireId(request.ExportId, nameof(request.ExportId));
        var errorCode = PlatformRules.RequireErrorCode(request.ErrorCode);
        var job = await RequireJobAsync(exportId, cancellationToken).ConfigureAwait(false);
        if (job.Status == DataExportJobStatuses.Failed)
        {
            return job;
        }

        if (job.Status is not (DataExportJobStatuses.Queued or DataExportJobStatuses.Running))
        {
            throw new PlatformInvalidTransitionException(
                "Only a queued or running export can fail.",
                job.Status,
                DataExportJobStatuses.Failed);
        }

        var updated = job with
        {
            Status = DataExportJobStatuses.Failed,
            ErrorCode = errorCode,
            CompletedAt = now,
        };
        var audit = PlatformRules.Audit(
            now,
            actor,
            "data_export.failed",
            "data_export_job",
            exportId,
            accountId: job.AccountId,
            organizationId: job.OrganizationId,
            outcome: PlatformAuditOutcomes.Failed,
            reason: PlatformRules.OptionalReason(request.Reason));
        return await _jobs.UpdateAsync(updated, job.RowVersion, audit, cancellationToken).ConfigureAwait(false);
    }

    public async Task<DataExportJobRecord> CancelAsync(
        DataExportJobActionRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var actor = PlatformRules.RequireActor(request.Actor);
        var now = _clock.UtcNow;
        var exportId = PlatformRules.RequireId(request.ExportId, nameof(request.ExportId));
        var job = await RequireJobAsync(exportId, cancellationToken).ConfigureAwait(false);
        if (job.Status == DataExportJobStatuses.Cancelled)
        {
            return job;
        }

        if (job.Status is not (DataExportJobStatuses.Queued or DataExportJobStatuses.Running or DataExportJobStatuses.Ready))
        {
            throw new PlatformInvalidTransitionException(
                "Only an open export can be cancelled.",
                job.Status,
                DataExportJobStatuses.Cancelled);
        }

        var updated = job with { Status = DataExportJobStatuses.Cancelled };
        var audit = PlatformRules.Audit(
            now,
            actor,
            "data_export.cancelled",
            "data_export_job",
            exportId,
            accountId: job.AccountId,
            organizationId: job.OrganizationId,
            reason: PlatformRules.OptionalReason(request.Reason));
        return await _jobs.UpdateAsync(updated, job.RowVersion, audit, cancellationToken).ConfigureAwait(false);
    }

    public async Task<DataExportJobRecord> ExpireAsync(
        DataExportJobActionRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var actor = PlatformRules.RequireActor(request.Actor);
        var now = _clock.UtcNow;
        var exportId = PlatformRules.RequireId(request.ExportId, nameof(request.ExportId));
        var job = await RequireJobAsync(exportId, cancellationToken).ConfigureAwait(false);
        if (job.Status == DataExportJobStatuses.Expired)
        {
            return job;
        }

        if (job.Status != DataExportJobStatuses.Ready || job.ExpiresAt is null || now < job.ExpiresAt)
        {
            throw new PlatformInvalidTransitionException(
                "Export is not due for expiry.",
                job.Status,
                DataExportJobStatuses.Expired);
        }

        var updated = job with { Status = DataExportJobStatuses.Expired };
        var audit = PlatformRules.Audit(
            now,
            actor,
            "data_export.expired",
            "data_export_job",
            exportId,
            accountId: job.AccountId,
            organizationId: job.OrganizationId);
        return await _jobs.UpdateAsync(updated, job.RowVersion, audit, cancellationToken).ConfigureAwait(false);
    }

    public Task<DataExportJobRecord> GetAsync(string exportId, CancellationToken cancellationToken) =>
        RequireJobAsync(PlatformRules.RequireId(exportId, nameof(exportId)), cancellationToken);

    private async Task<DataExportJobRecord> TransitionAsync(
        DataExportJobActionRequest request,
        IReadOnlyCollection<string> allowedFrom,
        string targetStatus,
        string auditAction,
        Func<DataExportJobRecord, DataExportJobRecord> update,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var actor = RequireWorkerActor(request.Actor);
        var now = _clock.UtcNow;
        var exportId = PlatformRules.RequireId(request.ExportId, nameof(request.ExportId));
        var job = await RequireJobAsync(exportId, cancellationToken).ConfigureAwait(false);
        if (job.Status == targetStatus)
        {
            return job;
        }

        if (!allowedFrom.Contains(job.Status, StringComparer.Ordinal))
        {
            throw new PlatformInvalidTransitionException(
                $"Export cannot move to {targetStatus}.",
                job.Status,
                targetStatus);
        }

        var updated = update(job) with { Status = targetStatus };
        var audit = PlatformRules.Audit(
            now,
            actor,
            auditAction,
            "data_export_job",
            exportId,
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
            throw new PlatformAccessDeniedException("This export action requires a platform operator or system actor.");
        }

        return required;
    }

    private static void EnsureStatus(string from, string expected, string target)
    {
        if (from != expected)
        {
            throw new PlatformInvalidTransitionException(
                $"Export cannot move to {target} from {from}.",
                from,
                target);
        }
    }

    private async Task<DataExportJobRecord> RequireJobAsync(
        string exportId,
        CancellationToken cancellationToken) =>
        await _jobs.GetExportAsync(exportId, cancellationToken).ConfigureAwait(false)
            ?? throw new PlatformNotFoundException("Data export job was not found.");
}
