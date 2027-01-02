using CronusFlow.Identity;
using CronusFlow.Platform;

namespace CronusFlow.Tests;

[Collection("EfCorePersistenceSequential")]
public sealed class TenantResolutionTests
{
    [Fact]
    public async Task Resolves_active_account_membership_and_organization_link_into_immutable_context()
    {
        using var fixture = new PlatformTestFixture();
        var (_, member, actor) = await fixture.CreateAccountAsync();
        await ActivateAsync(fixture, actor, "acc_demo");
        await LinkOrganizationAsync(fixture, actor, "acc_demo", "org_main");
        var service = new TenantResolutionService(fixture.Plane.Accounts, fixture.Clock);

        var context = await service.ResolveAsync(
            new TenantResolutionRequest
            {
                AccountId = "acc_demo",
                OrganizationId = "org_main",
                PrincipalId = "user_owner",
                AccountMemberId = member.AccountMemberId,
                RequestId = "req_fixed",
                JobId = "job_fixed",
            },
            CancellationToken.None);

        Assert.Equal("org_main", context.OrganizationId);
        Assert.Equal("acc_demo", context.AccountId);
        Assert.Equal("user_owner", context.PrincipalId);
        Assert.Equal(HostedPrincipalTypes.CustomerUser, context.PrincipalType);
        Assert.Equal("amem_owner", context.AccountMemberId);
        Assert.Equal("req_fixed", context.RequestId);
        Assert.Equal("job_fixed", context.JobId);
        Assert.Null(context.SupportGrantId);

        var generated = await service.ResolveAsync(
            new TenantResolutionRequest
            {
                AccountId = "acc_demo",
                OrganizationId = "org_main",
                PrincipalId = "user_owner",
            },
            CancellationToken.None);
        Assert.StartsWith("req_", generated.RequestId, StringComparison.Ordinal);
        Assert.Null(generated.JobId);

        var changed = context with { RequestId = "req_other" };
        Assert.Equal("req_fixed", context.RequestId);
        Assert.Equal("req_other", changed.RequestId);
    }

    [Fact]
    public async Task Cross_account_org_links_and_unknown_tenants_fail_closed_with_404()
    {
        using var fixture = new PlatformTestFixture();
        var (_, _, actor) = await fixture.CreateAccountAsync();
        await ActivateAsync(fixture, actor, "acc_demo");
        await LinkOrganizationAsync(fixture, actor, "acc_demo", "org_main");
        var second = await CreateSecondAccountAsync(fixture, actor, "acc_two", "amem_two", "user_two");
        await ActivateAsync(fixture, actor, "acc_two");
        await LinkOrganizationAsync(fixture, actor, "acc_two", "org_two");
        var service = new TenantResolutionService(fixture.Plane.Accounts, fixture.Clock);

        await ExpectAsync(
            () => service.ResolveAsync(Request("acc_missing", "org_main", "user_owner")),
            HostedIdentityErrorCodes.TenantNotFound,
            404);
        await ExpectAsync(
            () => service.ResolveAsync(Request("acc_demo", "org_missing", "user_owner")),
            HostedIdentityErrorCodes.TenantNotFound,
            404);
        await ExpectAsync(
            () => service.ResolveAsync(Request("acc_demo", "org_two", "user_owner")),
            HostedIdentityErrorCodes.TenantNotFound,
            404);
        await ExpectAsync(
            () => service.ResolveAsync(Request("acc_two", "org_main", "user_two")),
            HostedIdentityErrorCodes.TenantNotFound,
            404);

        var resolved = await service.ResolveAsync(
            Request("acc_two", "org_two", "user_two", second.AccountMemberId),
            CancellationToken.None);
        Assert.Equal("org_two", resolved.OrganizationId);
        Assert.Equal("user_two", resolved.PrincipalId);
    }

    [Fact]
    public async Task Missing_non_active_or_mismatched_membership_is_403()
    {
        using var fixture = new PlatformTestFixture();
        var (_, member, actor) = await fixture.CreateAccountAsync();
        await ActivateAsync(fixture, actor, "acc_demo");
        await LinkOrganizationAsync(fixture, actor, "acc_demo", "org_main");
        await fixture.Admin.AddAccountMemberAsync(
            new AddAccountMemberRequest(actor, "acc_demo", "amem_invited", "user_invited"),
            CancellationToken.None);
        var service = new TenantResolutionService(fixture.Plane.Accounts, fixture.Clock);

        await ExpectAsync(
            () => service.ResolveAsync(Request("acc_demo", "org_main", "user_unknown")),
            HostedIdentityErrorCodes.TenantForbidden,
            403);
        await ExpectAsync(
            () => service.ResolveAsync(Request("acc_demo", "org_main", "user_invited")),
            HostedIdentityErrorCodes.TenantForbidden,
            403);
        await ExpectAsync(
            () => service.ResolveAsync(Request("acc_demo", "org_main", "user_owner", "amem_invited")),
            HostedIdentityErrorCodes.TenantForbidden,
            403);
        await ExpectAsync(
            () => service.ResolveAsync(Request("acc_demo", "org_main", "user_owner", "amem_missing")),
            HostedIdentityErrorCodes.TenantForbidden,
            403);
        await ExpectAsync(
            () => service.ResolveAsync(Request("acc_demo", "org_main", "user_other", member.AccountMemberId)),
            HostedIdentityErrorCodes.TenantForbidden,
            403);
        await ExpectAsync(
            () => service.ResolveAsync(Request("acc_demo", "org_main", "user_owner", " ")),
            HostedIdentityErrorCodes.TenantForbidden,
            403);
    }

    [Fact]
    public async Task Account_lifecycle_policy_denies_pending_suspended_and_removed_accounts()
    {
        using var fixture = new PlatformTestFixture();
        var (_, _, actor) = await fixture.CreateAccountAsync();
        await LinkOrganizationAsync(fixture, actor, "acc_demo", "org_main");
        var service = new TenantResolutionService(fixture.Plane.Accounts, fixture.Clock);

        await ExpectAsync(
            () => service.ResolveAsync(Request("acc_demo", "org_main", "user_owner")),
            HostedIdentityErrorCodes.TenantForbidden,
            403);

        await ActivateAsync(fixture, actor, "acc_demo");
        await fixture.Admin.TransitionAccountAsync(
            new AccountTransitionRequest("acc_demo", TenantLifecycleActions.StartGrace, actor),
            CancellationToken.None);
        Assert.Equal(
            "org_main",
            (await service.ResolveAsync(Request("acc_demo", "org_main", "user_owner"))).OrganizationId);

        await fixture.Admin.TransitionAccountAsync(
            new AccountTransitionRequest("acc_demo", TenantLifecycleActions.SuspendAccount, actor),
            CancellationToken.None);
        await ExpectAsync(
            () => service.ResolveAsync(Request("acc_demo", "org_main", "user_owner")),
            HostedIdentityErrorCodes.AccountSuspended,
            403);

        await fixture.Admin.TransitionAccountAsync(
            new AccountTransitionRequest("acc_demo", TenantLifecycleActions.ResumeAccount, actor),
            CancellationToken.None);
        await fixture.Admin.TransitionAccountAsync(
            new AccountTransitionRequest("acc_demo", TenantLifecycleActions.RequestTermination, actor),
            CancellationToken.None);
        await ExpectAsync(
            () => service.ResolveAsync(Request("acc_demo", "org_main", "user_owner")),
            HostedIdentityErrorCodes.TenantNotFound,
            404);

        await fixture.Admin.TransitionAccountAsync(
            new AccountTransitionRequest("acc_demo", TenantLifecycleActions.CompleteTermination, actor),
            CancellationToken.None);
        await ExpectAsync(
            () => service.ResolveAsync(Request("acc_demo", "org_main", "user_owner")),
            HostedIdentityErrorCodes.TenantNotFound,
            404);

        await fixture.Admin.TransitionAccountAsync(
            new AccountTransitionRequest("acc_demo", TenantLifecycleActions.CompleteDeletion, actor),
            CancellationToken.None);
        await ExpectAsync(
            () => service.ResolveAsync(Request("acc_demo", "org_main", "user_owner")),
            HostedIdentityErrorCodes.TenantNotFound,
            404);
    }

    [Fact]
    public async Task Disabled_organization_is_403_and_enable_restores_resolution()
    {
        using var fixture = new PlatformTestFixture();
        var (_, _, actor) = await fixture.CreateAccountAsync();
        await ActivateAsync(fixture, actor, "acc_demo");
        await LinkOrganizationAsync(fixture, actor, "acc_demo", "org_main");
        var service = new TenantResolutionService(fixture.Plane.Accounts, fixture.Clock);

        await fixture.Admin.TransitionOrganizationAsync(
            new OrganizationTransitionRequest(
                "acc_demo",
                "org_main",
                TenantLifecycleActions.DisableOrganization,
                actor),
            CancellationToken.None);
        await ExpectAsync(
            () => service.ResolveAsync(Request("acc_demo", "org_main", "user_owner")),
            HostedIdentityErrorCodes.OrganizationDisabled,
            403);

        await fixture.Admin.TransitionOrganizationAsync(
            new OrganizationTransitionRequest(
                "acc_demo",
                "org_main",
                TenantLifecycleActions.EnableOrganization,
                actor),
            CancellationToken.None);
        var resolved = await service.ResolveAsync(Request("acc_demo", "org_main", "user_owner"));
        Assert.Equal("acc_demo", resolved.AccountId);
    }

    [Fact]
    public async Task Cancellation_is_honored_without_falling_back_to_a_context()
    {
        using var fixture = new PlatformTestFixture();
        var (_, _, actor) = await fixture.CreateAccountAsync();
        await ActivateAsync(fixture, actor, "acc_demo");
        await LinkOrganizationAsync(fixture, actor, "acc_demo", "org_main");
        var service = new TenantResolutionService(fixture.Plane.Accounts, fixture.Clock);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            service.ResolveAsync(Request("acc_demo", "org_main", "user_owner"), cancellation.Token));
    }

    [Fact]
    public void Tenant_context_scope_is_nested_and_restores_the_previous_context()
    {
        TenantContextScope.Clear();
        try
        {
            var outer = Context("req_outer");
            var inner = Context("req_inner");
            using (TenantContextScope.Begin(outer))
            {
                Assert.Same(outer, TenantContextScope.Current);
                using (TenantContextScope.Begin(inner))
                {
                    Assert.Same(inner, TenantContextScope.Current);
                }

                Assert.Same(outer, TenantContextScope.Current);
            }

            Assert.Null(TenantContextScope.Current);
        }
        finally
        {
            TenantContextScope.Clear();
        }
    }

    [Fact]
    public async Task Tenant_context_scope_restores_on_exception_and_cancellation()
    {
        TenantContextScope.Clear();
        try
        {
            var context = Context("req_scope");
            using (TenantContextScope.Begin(context))
            {
                var error = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
                {
                    await Task.Yield();
                    throw new InvalidOperationException("tenant scope failure");
                });
                Assert.Equal("tenant scope failure", error.Message);
                Assert.Same(context, TenantContextScope.Current);

                using var cancellation = new CancellationTokenSource();
                cancellation.Cancel();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                    Task.FromCanceled(cancellation.Token));
                Assert.Same(context, TenantContextScope.Current);
            }

            Assert.Null(TenantContextScope.Current);
        }
        finally
        {
            TenantContextScope.Clear();
        }
    }

    [Fact]
    public void Tenant_context_set_and_clear_contract_carries_ids_for_phase_three()
    {
        TenantContextScope.Clear();
        try
        {
            Assert.Null(TenantContextScope.Current);
            var context = new TenantContext
            {
                OrganizationId = "org_contract",
                AccountId = "acc_contract",
                PrincipalId = "user_contract",
                PrincipalType = HostedPrincipalTypes.SupportSession,
                AccountMemberId = null,
                RequestId = "req_contract",
                JobId = "job_contract",
                SupportGrantId = "sup_contract",
            };

            TenantContextScope.Set(context);
            Assert.Same(context, TenantContextScope.Current);
            Assert.Equal("org_contract", TenantContextScope.Current!.OrganizationId);
            Assert.Equal("acc_contract", TenantContextScope.Current.AccountId);
            Assert.Equal("user_contract", TenantContextScope.Current.PrincipalId);
            Assert.Equal("req_contract", TenantContextScope.Current.RequestId);
            Assert.Equal("job_contract", TenantContextScope.Current.JobId);
            Assert.Equal("sup_contract", TenantContextScope.Current.SupportGrantId);

            TenantContextScope.Clear();
            Assert.Null(TenantContextScope.Current);
        }
        finally
        {
            TenantContextScope.Clear();
        }
    }

    private static TenantResolutionRequest Request(
        string accountId,
        string organizationId,
        string principalId,
        string? memberId = null) =>
        new()
        {
            AccountId = accountId,
            OrganizationId = organizationId,
            PrincipalId = principalId,
            AccountMemberId = memberId,
        };

    private static TenantContext Context(string requestId) =>
        new()
        {
            OrganizationId = "org_main",
            AccountId = "acc_demo",
            PrincipalId = "user_owner",
            PrincipalType = HostedPrincipalTypes.CustomerUser,
            AccountMemberId = "amem_owner",
            RequestId = requestId,
        };

    private static async Task ActivateAsync(
        PlatformTestFixture fixture,
        PlatformActor actor,
        string accountId)
    {
        await fixture.Admin.TransitionAccountAsync(
            new AccountTransitionRequest(accountId, TenantLifecycleActions.ActivateAccount, actor),
            CancellationToken.None);
    }

    private static async Task LinkOrganizationAsync(
        PlatformTestFixture fixture,
        PlatformActor actor,
        string accountId,
        string organizationId)
    {
        await fixture.Admin.LinkOrganizationAsync(
            new LinkOrganizationRequest(
                actor,
                accountId,
                organizationId,
                AccountOrganizationRelationships.Primary),
            CancellationToken.None);
    }

    private static async Task<AccountMemberRecord> CreateSecondAccountAsync(
        PlatformTestFixture fixture,
        PlatformActor actor,
        string accountId,
        string memberId,
        string userId)
    {
        await fixture.Admin.CreateAccountAsync(
            new CreateCustomerAccountRequest(
                actor,
                accountId,
                "Second Account",
                null,
                "second-account",
                IsolationTiers.Pooled,
                "us-east-1",
                "second@example.com"),
            CancellationToken.None);
        await fixture.Admin.AddAccountMemberAsync(
            new AddAccountMemberRequest(actor, accountId, memberId, userId),
            CancellationToken.None);
        await fixture.Admin.AcceptAccountMembershipAsync(
            new AcceptAccountMembershipRequest(actor, accountId, memberId),
            CancellationToken.None);
        var members = await fixture.Plane.Accounts.ListMembersAsync(accountId, CancellationToken.None);
        return members.Single(member => member.AccountMemberId == memberId);
    }

    private static async Task ExpectAsync(
        Func<Task> action,
        string code,
        int statusCode)
    {
        var error = await Assert.ThrowsAsync<HostedIdentityException>(action);
        Assert.Equal(code, error.Code);
        Assert.Equal(statusCode, error.StatusCode);
    }
}
