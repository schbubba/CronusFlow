namespace StoryForge.Platform;

public sealed class ProvisioningService : IProvisioningJobHandler
{
    private readonly IProvisioningJobRepository _queue;
    private readonly IProvisioningOperations _operations;
    private readonly IOrganizationProvisioningPort _organizations;
    private readonly ITenantLifecycleService _lifecycle;
    private readonly IPlatformClock _clock;

    public ProvisioningService(
        IProvisioningJobRepository queue,
        IProvisioningOperations operations,
        IOrganizationProvisioningPort organizations,
        ITenantLifecycleService lifecycle,
        IPlatformClock clock)
    {
        _queue = queue;
        _operations = operations;
        _organizations = organizations;
        _lifecycle = lifecycle;
        _clock = clock;
    }

    public async Task<ProvisioningJobRecord> ExecuteAsync(
        ProvisioningJobRecord job,
        string workerId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(job);
        var worker = PlatformRules.RequireId(workerId, nameof(workerId));
        switch (job.Kind)
        {
            case ProvisioningJobKinds.CreateAccount:
                await ExecuteCreateAccountAsync(job, worker, cancellationToken).ConfigureAwait(false);
                break;
            case ProvisioningJobKinds.CreateOrganization:
                await ExecuteCreateOrganizationAsync(job, worker, cancellationToken).ConfigureAwait(false);
                break;
            case ProvisioningJobKinds.Suspend:
            case ProvisioningJobKinds.Resume:
            case ProvisioningJobKinds.Terminate:
                await ExecuteTransitionAsync(job, worker, cancellationToken).ConfigureAwait(false);
                break;
            default:
                throw new PlatformValidationException("Provisioning job kind is not supported.");
        }

        return await _queue.CompleteAsync(job.JobId, worker, _clock.UtcNow, cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task ExecuteCreateAccountAsync(
        ProvisioningJobRecord job,
        string workerId,
        CancellationToken cancellationToken)
    {
        var accountId = PlatformRules.RequireId(job.AccountId, nameof(job.AccountId));
        var organizationId = PlatformRules.RequireId(job.OrganizationId, nameof(job.OrganizationId));
        var snapshot = await _operations.EnsureAccountReadyAsync(job, cancellationToken).ConfigureAwait(false);
        await MarkStepAsync(job, workerId, "account_prepared", cancellationToken).ConfigureAwait(false);
        _ = await _organizations.EnsureOrganizationAsync(
            new OrganizationProvisioningRequest(
                organizationId,
                job.OrganizationDisplayName ?? "Organization",
                snapshot.OwnerUserId,
                job.IdempotencyKey),
            cancellationToken).ConfigureAwait(false);
        await MarkStepAsync(job, workerId, "organization_provisioned", cancellationToken).ConfigureAwait(false);
        await _operations.EnsureOrganizationLinkAsync(job, snapshot.OwnerUserId, cancellationToken)
            .ConfigureAwait(false);
        await MarkStepAsync(job, workerId, "organization_linked", cancellationToken).ConfigureAwait(false);
        _ = await _lifecycle.TransitionAccountAsync(
            new AccountTransitionRequest(
                accountId,
                TenantLifecycleActions.ActivateAccount,
                PlatformActor.System("provisioning"),
                $"provisioning:{job.JobId}"),
            cancellationToken).ConfigureAwait(false);
        await MarkStepAsync(job, workerId, "account_activated", cancellationToken).ConfigureAwait(false);
    }

    private async Task ExecuteCreateOrganizationAsync(
        ProvisioningJobRecord job,
        string workerId,
        CancellationToken cancellationToken)
    {
        var accountId = PlatformRules.RequireId(job.AccountId, nameof(job.AccountId));
        var organizationId = PlatformRules.RequireId(job.OrganizationId, nameof(job.OrganizationId));
        var displayName = PlatformRules.RequireText(
            job.OrganizationDisplayName,
            nameof(job.OrganizationDisplayName),
            200);
        var snapshot = await _operations.GetAccountSnapshotAsync(accountId, cancellationToken).ConfigureAwait(false);
        if (snapshot.Status != AccountStatuses.Active)
        {
            throw new PlatformConflictException(
                "A new organization can only be provisioned under an active account.",
                "account_not_active");
        }

        _ = await _organizations.EnsureOrganizationAsync(
            new OrganizationProvisioningRequest(
                organizationId,
                displayName,
                snapshot.OwnerUserId,
                job.IdempotencyKey),
            cancellationToken).ConfigureAwait(false);
        await MarkStepAsync(job, workerId, "organization_provisioned", cancellationToken).ConfigureAwait(false);
        await _operations.EnsureOrganizationLinkAsync(job, snapshot.OwnerUserId, cancellationToken)
            .ConfigureAwait(false);
        await MarkStepAsync(job, workerId, "organization_linked", cancellationToken).ConfigureAwait(false);
    }

    private async Task ExecuteTransitionAsync(
        ProvisioningJobRecord job,
        string workerId,
        CancellationToken cancellationToken)
    {
        var accountId = PlatformRules.RequireId(job.AccountId, nameof(job.AccountId));
        var action = job.Kind switch
        {
            ProvisioningJobKinds.Suspend => TenantLifecycleActions.SuspendAccount,
            ProvisioningJobKinds.Resume => TenantLifecycleActions.ResumeAccount,
            ProvisioningJobKinds.Terminate => TenantLifecycleActions.RequestTermination,
            _ => throw new PlatformValidationException("Provisioning job kind is not supported."),
        };
        var actor = job.RequestedByOperatorId is not null
            ? PlatformActor.Operator(job.RequestedByOperatorId)
            : PlatformActor.System("provisioning");
        _ = await _lifecycle.TransitionAccountAsync(
            new AccountTransitionRequest(accountId, action, actor, $"provisioning:{job.JobId}"),
            cancellationToken).ConfigureAwait(false);
        await MarkStepAsync(job, workerId, "lifecycle_transition_applied", cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task MarkStepAsync(
        ProvisioningJobRecord job,
        string workerId,
        string step,
        CancellationToken cancellationToken)
    {
        var marked = await _queue.MarkStepAsync(job.JobId, workerId, step, cancellationToken).ConfigureAwait(false);
        if (!marked)
        {
            throw new PlatformConflictException(
                "The provisioning worker no longer owns the job lease.",
                PlatformErrorCodes.LeaseLost);
        }
    }
}

public sealed class DurableProvisioningJobRunner : IDurableJobRunner
{
    private readonly IProvisioningJobRepository _queue;
    private readonly IProvisioningJobHandler _handler;
    private readonly IPlatformClock _clock;
    private readonly TimeSpan _leaseDuration;
    private readonly int _maxAttempts;
    private readonly int _retryBaseSeconds;

    public DurableProvisioningJobRunner(
        IProvisioningJobRepository queue,
        IProvisioningJobHandler handler,
        IPlatformClock clock,
        TimeSpan? leaseDuration = null,
        int maxAttempts = PlatformLimits.DefaultJobMaxAttempts,
        int retryBaseSeconds = PlatformLimits.DefaultRetryBaseSeconds)
    {
        if (maxAttempts <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxAttempts));
        }

        if (retryBaseSeconds < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(retryBaseSeconds));
        }

        _queue = queue;
        _handler = handler;
        _clock = clock;
        _leaseDuration = leaseDuration ?? TimeSpan.FromSeconds(PlatformLimits.DefaultLeaseSeconds);
        if (_leaseDuration <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(leaseDuration));
        }

        _maxAttempts = maxAttempts;
        _retryBaseSeconds = retryBaseSeconds;
    }

    public async Task<ProvisioningJobRecord?> RunOnceAsync(
        string workerId,
        CancellationToken cancellationToken)
    {
        var worker = PlatformRules.RequireId(workerId, nameof(workerId));
        var now = _clock.UtcNow;
        var job = await _queue.ClaimNextAsync(worker, now, _leaseDuration, _maxAttempts, cancellationToken)
            .ConfigureAwait(false);
        if (job is null)
        {
            return null;
        }

        try
        {
            return await _handler.ExecuteAsync(job, worker, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            var failedAt = _clock.UtcNow;
            var code = ErrorCodeFor(exception);
            var summary = Truncate(CleanMessage(exception.Message), PlatformLimits.MaxErrorSummaryLength);
            var terminal = job.Attempt >= _maxAttempts
                || exception is PlatformValidationException or PlatformAccessDeniedException;
            DateTimeOffset? retryAt = null;
            if (!terminal)
            {
                var delaySeconds = _retryBaseSeconds * Math.Pow(2, Math.Max(0, job.Attempt - 1));
                retryAt = failedAt.AddSeconds(delaySeconds);
            }

            return await _queue.FailAsync(
                job.JobId,
                worker,
                failedAt,
                code,
                summary,
                retryAt,
                terminal,
                cancellationToken).ConfigureAwait(false);
        }
    }

    private static string ErrorCodeFor(Exception exception) =>
        exception switch
        {
            PlatformValidationException validation => validation.Code,
            PlatformConflictException conflict => conflict.Code,
            PlatformNotFoundException notFound => notFound.Code,
            PlatformAccessDeniedException denied => denied.Code,
            PlatformInvalidTransitionException transition => transition.Code,
            _ => "provisioning_failed",
        };

    private static string CleanMessage(string? message)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            return "Provisioning job failed.";
        }

        var chars = message
            .Where(character => !char.IsControl(character))
            .ToArray();
        var cleaned = new string(chars).Trim();
        return cleaned.Length == 0 ? "Provisioning job failed." : cleaned;
    }

    private static string Truncate(string value, int maxLength) =>
        value.Length <= maxLength ? value : value[..maxLength];
}
