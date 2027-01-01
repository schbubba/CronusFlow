using CronusFlow.Platform;

namespace CronusFlow.Tests;

internal sealed class FaultingProvisioningOperations : IProvisioningOperations
{
    private readonly IProvisioningOperations _inner;

    public FaultingProvisioningOperations(IProvisioningOperations inner)
    {
        _inner = inner;
    }

    public int FailEnsureLinkAfterSuccessOnCall { get; set; }

    public int EnsureLinkCalls { get; private set; }

    public Task<ProvisioningAccountSnapshot> EnsureAccountReadyAsync(
        ProvisioningJobRecord job,
        CancellationToken cancellationToken) =>
        _inner.EnsureAccountReadyAsync(job, cancellationToken);

    public Task<ProvisioningAccountSnapshot> GetAccountSnapshotAsync(
        string accountId,
        CancellationToken cancellationToken) =>
        _inner.GetAccountSnapshotAsync(accountId, cancellationToken);

    public async Task EnsureOrganizationLinkAsync(
        ProvisioningJobRecord job,
        string ownerUserId,
        CancellationToken cancellationToken)
    {
        EnsureLinkCalls += 1;
        await _inner.EnsureOrganizationLinkAsync(job, ownerUserId, cancellationToken).ConfigureAwait(false);
        if (FailEnsureLinkAfterSuccessOnCall == EnsureLinkCalls)
        {
            throw new InvalidOperationException("Simulated crash after organization link.");
        }
    }
}

internal sealed class FaultingTenantLifecycleService : ITenantLifecycleService
{
    private readonly ITenantLifecycleService _inner;

    public FaultingTenantLifecycleService(ITenantLifecycleService inner)
    {
        _inner = inner;
    }

    public bool FailAfterFirstAccountTransition { get; set; }

    public int AccountTransitionCalls { get; private set; }

    public async Task<TenantLifecycleResult> TransitionAccountAsync(
        AccountTransitionRequest request,
        CancellationToken cancellationToken)
    {
        AccountTransitionCalls += 1;
        var result = await _inner.TransitionAccountAsync(request, cancellationToken).ConfigureAwait(false);
        if (FailAfterFirstAccountTransition && AccountTransitionCalls == 1)
        {
            throw new InvalidOperationException("Simulated crash after account activation.");
        }

        return result;
    }

    public Task<TenantLifecycleResult> TransitionOrganizationAsync(
        OrganizationTransitionRequest request,
        CancellationToken cancellationToken) =>
        _inner.TransitionOrganizationAsync(request, cancellationToken);
}
