namespace CronusFlow.Platform;

public sealed class TenantLifecycleService : ITenantLifecycleService
{
    private readonly ITenantLifecycleRepository _repository;
    private readonly IPlatformClock _clock;

    public TenantLifecycleService(ITenantLifecycleRepository repository, IPlatformClock clock)
    {
        _repository = repository;
        _clock = clock;
    }

    public async Task<TenantLifecycleResult> TransitionAccountAsync(
        AccountTransitionRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var accountId = PlatformRules.RequireId(request.AccountId, nameof(request.AccountId));
        var action = PlatformRules.RequireChoice(request.Action, nameof(request.Action), TenantLifecycleActions.All);
        if (PlatformRules.IsOrganizationAction(action))
        {
            throw new PlatformValidationException("Organization lifecycle actions require an organization scope.");
        }

        var actor = PlatformRules.RequireActor(request.Actor);
        var reason = PlatformRules.OptionalReason(request.Reason);
        var plan = PlatformRules.GetAccountTransitionPlan(action);
        var now = _clock.UtcNow;
        return await _repository.TransitionAccountAsync(
            accountId,
            plan,
            actor,
            reason,
            PlatformRules.NewId("tle"),
            PlatformRules.NewId("aud"),
            now,
            cancellationToken).ConfigureAwait(false);
    }

    public async Task<TenantLifecycleResult> TransitionOrganizationAsync(
        OrganizationTransitionRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var accountId = PlatformRules.RequireId(request.AccountId, nameof(request.AccountId));
        var organizationId = PlatformRules.RequireId(request.OrganizationId, nameof(request.OrganizationId));
        var action = PlatformRules.RequireChoice(request.Action, nameof(request.Action), TenantLifecycleActions.All);
        if (!PlatformRules.IsOrganizationAction(action))
        {
            throw new PlatformValidationException("Account lifecycle actions require an account scope.");
        }

        var actor = PlatformRules.RequireActor(request.Actor);
        var reason = PlatformRules.OptionalReason(request.Reason);
        var plan = PlatformRules.GetAccountTransitionPlan(action);
        var now = _clock.UtcNow;
        return await _repository.TransitionOrganizationAsync(
            accountId,
            organizationId,
            plan,
            actor,
            reason,
            PlatformRules.NewId("tle"),
            PlatformRules.NewId("aud"),
            now,
            cancellationToken).ConfigureAwait(false);
    }
}
