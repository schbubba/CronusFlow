namespace CronusFlow.Platform.Data;

/// <summary>
/// Composition helper for the hosted control-plane module. The module has no
/// reference to customer domain modules; organization provisioning is supplied
/// through the <see cref="IOrganizationProvisioningPort"/> contract only.
/// </summary>
public sealed class PlatformControlPlane
{
    public PlatformControlPlane(
        string databasePath,
        IOrganizationProvisioningPort? organizations = null,
        IPlatformClock? clock = null)
    {
        var resolvedClock = clock ?? new SystemPlatformClock();
        Store = new PlatformStore(databasePath, clock: resolvedClock);
        Operators = new PlatformOperatorService(Store, resolvedClock);
        Accounts = new AccountService(Store, resolvedClock);
        Ownership = new OwnershipTransferService(Store, Store, Operators, resolvedClock);
        Lifecycle = new TenantLifecycleService(Store, resolvedClock);
        Support = new SupportAccessService(Store, Store, Operators, resolvedClock);
        Exports = new DataExportJobService(Store, Store, Store, resolvedClock);
        Deletions = new DeletionJobService(Store, Store, resolvedClock);
        Provisioning = new ProvisioningService(
            Store,
            Store,
            organizations ?? new UnavailableOrganizationProvisioningPort(),
            Lifecycle,
            resolvedClock);
        Runner = new DurableProvisioningJobRunner(Store, Provisioning, resolvedClock);
        Admin = new PlatformAdminApi(
            Operators,
            Accounts,
            Lifecycle,
            Store,
            Store,
            Runner,
            Store,
            Store,
            Ownership);
    }

    public PlatformStore Store { get; }

    public PlatformOperatorService Operators { get; }

    public AccountService Accounts { get; }

    public OwnershipTransferService Ownership { get; }

    public TenantLifecycleService Lifecycle { get; }

    public SupportAccessService Support { get; }

    public DataExportJobService Exports { get; }

    public DeletionJobService Deletions { get; }

    public ProvisioningService Provisioning { get; }

    public DurableProvisioningJobRunner Runner { get; }

    public PlatformAdminApi Admin { get; }
}

internal sealed class UnavailableOrganizationProvisioningPort : IOrganizationProvisioningPort
{
    public Task<OrganizationProvisioningResult> EnsureOrganizationAsync(
        OrganizationProvisioningRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        throw new PlatformValidationException(
            "No organization provisioning adapter is registered in this composition.");
    }
}
