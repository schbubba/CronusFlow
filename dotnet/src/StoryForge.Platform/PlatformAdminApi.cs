namespace StoryForge.Platform;

public interface IPlatformHealthQuery
{
    Task<PlatformHealthReport> GetHealthAsync(CancellationToken cancellationToken);
}

public interface IPlatformAuditQuery
{
    Task<IReadOnlyList<PlatformAuditEventRecord>> ListAuditEventsAsync(
        int limit,
        CancellationToken cancellationToken);
}

public sealed record RunProvisioningJobRequest(
    PlatformActor Actor,
    string WorkerId);

public sealed class PlatformAdminApi
{
    private static readonly string[] WriteRoles = [PlatformRoles.PlatformOwner, PlatformRoles.PlatformAdmin];
    private static readonly string[] ReadRoles = PlatformRoles.All;

    private readonly PlatformOperatorService _operators;
    private readonly AccountService _accounts;
    private readonly ITenantLifecycleService _lifecycle;
    private readonly ITenantLifecycleRepository _lifecycleRepository;
    private readonly IProvisioningJobRepository _jobs;
    private readonly IDurableJobRunner _runner;
    private readonly IPlatformHealthQuery _health;
    private readonly IPlatformAuditQuery _audit;
    private readonly OwnershipTransferService _ownership;

    public PlatformAdminApi(
        PlatformOperatorService operators,
        AccountService accounts,
        ITenantLifecycleService lifecycle,
        ITenantLifecycleRepository lifecycleRepository,
        IProvisioningJobRepository jobs,
        IDurableJobRunner runner,
        IPlatformHealthQuery health,
        IPlatformAuditQuery audit,
        OwnershipTransferService ownership)
    {
        _operators = operators;
        _accounts = accounts;
        _lifecycle = lifecycle;
        _lifecycleRepository = lifecycleRepository;
        _jobs = jobs;
        _runner = runner;
        _health = health;
        _audit = audit;
        _ownership = ownership;
    }

    public Task<PlatformHealthReport> GetHealthAsync(CancellationToken cancellationToken) =>
        _health.GetHealthAsync(cancellationToken);

    public Task<PlatformOperatorRecord> BootstrapOperatorAsync(
        BootstrapOperatorRequest request,
        CancellationToken cancellationToken) =>
        _operators.BootstrapOperatorAsync(request, cancellationToken);

    public Task<PlatformRoleAssignmentRecord> AssignPlatformRoleAsync(
        AssignPlatformRoleRequest request,
        CancellationToken cancellationToken) =>
        _operators.AssignRoleAsync(request, cancellationToken);

    public Task<PlatformRoleAssignmentRecord> RevokePlatformRoleAsync(
        RevokePlatformRoleRequest request,
        CancellationToken cancellationToken) =>
        _operators.RevokeRoleAsync(request, cancellationToken);

    public async Task<CustomerAccountRecord> CreateAccountAsync(
        CreateCustomerAccountRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        await AuthorizeAsync(request.Actor, WriteRoles, cancellationToken).ConfigureAwait(false);
        return await _accounts.CreateAccountAsync(request, cancellationToken).ConfigureAwait(false);
    }

    public async Task<CustomerAccountRecord> UpdateAccountProfileAsync(
        UpdateAccountProfileRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        await AuthorizeAsync(request.Actor, WriteRoles, cancellationToken).ConfigureAwait(false);
        return await _accounts.UpdateAccountProfileAsync(request, cancellationToken).ConfigureAwait(false);
    }

    public async Task<CustomerAccountRecord> GetAccountAsync(
        string actorOperatorId,
        string accountId,
        CancellationToken cancellationToken)
    {
        await AuthorizeByIdAsync(actorOperatorId, ReadRoles, cancellationToken).ConfigureAwait(false);
        return await _accounts.GetAccountAsync(accountId, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<CustomerAccountRecord>> ListAccountsAsync(
        string actorOperatorId,
        int limit,
        CancellationToken cancellationToken)
    {
        await AuthorizeByIdAsync(actorOperatorId, ReadRoles, cancellationToken).ConfigureAwait(false);
        return await _accounts.ListAccountsAsync(limit, cancellationToken).ConfigureAwait(false);
    }

    public async Task<AccountMemberRecord> AddAccountMemberAsync(
        AddAccountMemberRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        await AuthorizeAsync(request.Actor, WriteRoles, cancellationToken).ConfigureAwait(false);
        return await _accounts.AddMemberAsync(request, cancellationToken).ConfigureAwait(false);
    }

    public async Task<AccountMemberRecord> AcceptAccountMembershipAsync(
        AcceptAccountMembershipRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        await AuthorizeAsync(request.Actor, WriteRoles, cancellationToken).ConfigureAwait(false);
        return await _accounts.AcceptMembershipAsync(request, cancellationToken).ConfigureAwait(false);
    }

    public async Task<AccountRoleAssignmentRecord> GrantAccountRoleAsync(
        GrantAccountRoleRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        await AuthorizeAsync(request.Actor, WriteRoles, cancellationToken).ConfigureAwait(false);
        return await _accounts.GrantRoleAsync(request, cancellationToken).ConfigureAwait(false);
    }

    public async Task<AccountRoleAssignmentRecord> RevokeAccountRoleAsync(
        RevokeAccountRoleRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        await AuthorizeAsync(request.Actor, WriteRoles, cancellationToken).ConfigureAwait(false);
        return await _accounts.RevokeRoleAsync(request, cancellationToken).ConfigureAwait(false);
    }

    public async Task<AccountOrganizationRecord> LinkOrganizationAsync(
        LinkOrganizationRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        await AuthorizeAsync(request.Actor, WriteRoles, cancellationToken).ConfigureAwait(false);
        return await _accounts.LinkOrganizationAsync(request, cancellationToken).ConfigureAwait(false);
    }

    public async Task<ProvisioningJobRecord> EnqueueCreateAccountAsync(
        EnqueueCreateAccountRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        await AuthorizeAsync(request.Actor, WriteRoles, cancellationToken).ConfigureAwait(false);
        return await _jobs.EnqueueCreateAccountAsync(request, cancellationToken).ConfigureAwait(false);
    }

    public async Task<ProvisioningJobRecord> EnqueueCreateOrganizationAsync(
        EnqueueCreateOrganizationRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        await AuthorizeAsync(request.Actor, WriteRoles, cancellationToken).ConfigureAwait(false);
        return await _jobs.EnqueueCreateOrganizationAsync(request, cancellationToken).ConfigureAwait(false);
    }

    public async Task<ProvisioningJobRecord> EnqueueTransitionAsync(
        EnqueueTransitionJobRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        await AuthorizeAsync(request.Actor, WriteRoles, cancellationToken).ConfigureAwait(false);
        return await _jobs.EnqueueTransitionAsync(request, cancellationToken).ConfigureAwait(false);
    }

    public async Task<ProvisioningJobRecord?> RunNextJobAsync(
        RunProvisioningJobRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        await AuthorizeAsync(request.Actor, WriteRoles, cancellationToken).ConfigureAwait(false);
        return await _runner.RunOnceAsync(request.WorkerId, cancellationToken).ConfigureAwait(false);
    }

    public async Task<ProvisioningJobRecord> GetJobAsync(
        string actorOperatorId,
        string jobId,
        CancellationToken cancellationToken)
    {
        await AuthorizeByIdAsync(actorOperatorId, ReadRoles, cancellationToken).ConfigureAwait(false);
        var id = PlatformRules.RequireId(jobId, nameof(jobId));
        return await _jobs.GetJobAsync(id, cancellationToken).ConfigureAwait(false)
            ?? throw new PlatformNotFoundException("Provisioning job was not found.");
    }

    public async Task<IReadOnlyList<ProvisioningJobRecord>> ListJobsAsync(
        string actorOperatorId,
        int limit,
        CancellationToken cancellationToken)
    {
        await AuthorizeByIdAsync(actorOperatorId, ReadRoles, cancellationToken).ConfigureAwait(false);
        return await _jobs.ListJobsAsync(PlatformOperatorService.NormalizeLimit(limit), cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<TenantLifecycleResult> TransitionAccountAsync(
        AccountTransitionRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        await AuthorizeAsync(request.Actor, WriteRoles, cancellationToken).ConfigureAwait(false);
        return await _lifecycle.TransitionAccountAsync(request, cancellationToken).ConfigureAwait(false);
    }

    public async Task<TenantLifecycleResult> TransitionOrganizationAsync(
        OrganizationTransitionRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        await AuthorizeAsync(request.Actor, WriteRoles, cancellationToken).ConfigureAwait(false);
        return await _lifecycle.TransitionOrganizationAsync(request, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<TenantLifecycleEventRecord>> ListAccountLifecycleEventsAsync(
        string actorOperatorId,
        string accountId,
        CancellationToken cancellationToken)
    {
        await AuthorizeByIdAsync(actorOperatorId, ReadRoles, cancellationToken).ConfigureAwait(false);
        return await _lifecycleRepository.ListAccountEventsAsync(
            PlatformRules.RequireId(accountId, nameof(accountId)),
            cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<TenantLifecycleEventRecord>> ListOrganizationLifecycleEventsAsync(
        string actorOperatorId,
        string organizationId,
        CancellationToken cancellationToken)
    {
        await AuthorizeByIdAsync(actorOperatorId, ReadRoles, cancellationToken).ConfigureAwait(false);
        return await _lifecycleRepository.ListOrganizationEventsAsync(
            PlatformRules.RequireId(organizationId, nameof(organizationId)),
            cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<PlatformAuditEventRecord>> ListAuditEventsAsync(
        string actorOperatorId,
        int limit,
        CancellationToken cancellationToken)
    {
        await AuthorizeByIdAsync(actorOperatorId, ReadRoles, cancellationToken).ConfigureAwait(false);
        return await _audit.ListAuditEventsAsync(PlatformOperatorService.NormalizeLimit(limit), cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<AccountOwnershipTransferRecord> GetOwnershipTransferAsync(
        string actorOperatorId,
        string transferId,
        CancellationToken cancellationToken)
    {
        await AuthorizeByIdAsync(actorOperatorId, ReadRoles, cancellationToken).ConfigureAwait(false);
        return await _ownership.GetAsync(transferId, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<AccountOwnershipTransferRecord>> ListOwnershipTransfersAsync(
        string actorOperatorId,
        string accountId,
        CancellationToken cancellationToken)
    {
        await AuthorizeByIdAsync(actorOperatorId, ReadRoles, cancellationToken).ConfigureAwait(false);
        return await _ownership.ListForAccountAsync(accountId, cancellationToken).ConfigureAwait(false);
    }

    public Task<AccountOwnershipTransferRecord> RequestOwnershipTransferAsync(
        RequestOwnershipTransferRequest request,
        CancellationToken cancellationToken) =>
        _ownership.RequestAsync(request, cancellationToken);

    public Task<AccountOwnershipTransferRecord> RecordOwnershipTransferConsentAsync(
        RecordOwnershipTransferConsentRequest request,
        CancellationToken cancellationToken) =>
        _ownership.RecordConsentAsync(request, cancellationToken);

    public Task<AccountOwnershipTransferRecord> ApproveOwnershipTransferAsync(
        ApproveOwnershipTransferRequest request,
        CancellationToken cancellationToken) =>
        _ownership.ApproveAsync(request, cancellationToken);

    public Task<AccountOwnershipTransferRecord> CompleteOwnershipTransferAsync(
        CompleteOwnershipTransferRequest request,
        CancellationToken cancellationToken) =>
        _ownership.CompleteAsync(request, cancellationToken);

    public Task<AccountOwnershipTransferRecord> CancelOwnershipTransferAsync(
        CancelOwnershipTransferRequest request,
        CancellationToken cancellationToken) =>
        _ownership.CancelAsync(request, cancellationToken);

    private Task AuthorizeAsync(
        PlatformActor? actor,
        IReadOnlyCollection<string> allowedRoles,
        CancellationToken cancellationToken)
    {
        var required = PlatformRules.RequireOperatorActor(actor);
        return _operators.RequireRoleAsync(required.ActorId, allowedRoles, cancellationToken);
    }

    private Task AuthorizeByIdAsync(
        string actorOperatorId,
        IReadOnlyCollection<string> allowedRoles,
        CancellationToken cancellationToken)
    {
        var id = PlatformRules.RequireId(actorOperatorId, nameof(actorOperatorId));
        return _operators.RequireRoleAsync(id, allowedRoles, cancellationToken);
    }
}
