using CronusFlow.Platform;

namespace CronusFlow.Tests;

[Collection("EfCorePersistenceSequential")]
public sealed class PlatformProvisioningTests
{
    private static EnqueueCreateAccountRequest CreateRequest(
        PlatformActor actor,
        string key,
        string accountId = "acc_prov",
        string slug = "provision-account",
        string orgId = "org_prov") =>
        new(
            actor,
            key,
            null,
            accountId,
            orgId,
            "Provision Organization",
            "Provision Account",
            null,
            slug,
            IsolationTiers.Pooled,
            "us-east-1",
            "billing@example.com",
            "user_prov");

    [Fact]
    public async Task Duplicate_enqueue_is_idempotent_and_runner_provisions_once()
    {
        using var fixture = new PlatformTestFixture();
        await fixture.BootstrapOwnerAsync();
        var actor = PlatformActor.Operator("op_owner");
        var request = CreateRequest(actor, "idem-create-001");

        var first = await fixture.Store.EnqueueCreateAccountAsync(request, CancellationToken.None);
        var second = await fixture.Store.EnqueueCreateAccountAsync(request, CancellationToken.None);
        Assert.Equal(first.JobId, second.JobId);
        Assert.Equal(first.AccountId, second.AccountId);
        Assert.Single(await fixture.Store.ListAccountsAsync(10, CancellationToken.None));
        Assert.Single(await fixture.Store.ListMembersAsync("acc_prov", CancellationToken.None));
        Assert.Single(await fixture.Store.ListRoleAssignmentsAsync("acc_prov", null, CancellationToken.None));
        var enqueueAudit = (await fixture.Store.ListAuditEventsAsync(100, CancellationToken.None))
            .Count(item => item.Action == "provisioning_job.enqueued" && item.TargetId == first.JobId);
        Assert.Equal(1, enqueueAudit);

        var success = await fixture.Admin.RunNextJobAsync(
            new RunProvisioningJobRequest(actor, "worker_1"),
            CancellationToken.None);
        Assert.NotNull(success);
        Assert.Equal(ProvisioningJobStatuses.Succeeded, success.Status);
        Assert.Equal(1, success.Attempt);
        Assert.Single(fixture.OrganizationPort.Organizations);
        Assert.Equal(1, fixture.OrganizationPort.Calls);

        var account = await fixture.Plane.Accounts.GetAccountAsync("acc_prov", CancellationToken.None);
        Assert.Equal(AccountStatuses.Active, account.Status);
        Assert.NotNull(account.ActivatedAt);
        var members = await fixture.Store.ListMembersAsync("acc_prov", CancellationToken.None);
        Assert.Equal(AccountMemberStatuses.Active, Assert.Single(members).Status);
        Assert.Equal("user_prov", members[0].UserId);
        var roles = await fixture.Store.ListRoleAssignmentsAsync("acc_prov", null, CancellationToken.None);
        Assert.Contains(roles, role => role.Role == AccountRoles.AccountOwner && role.RevokedAt is null);
        var link = await fixture.Store.FindActiveOrganizationLinkAsync("acc_prov", "org_prov", CancellationToken.None);
        Assert.NotNull(link);
        Assert.Equal(AccountOrganizationRelationships.Primary, link!.Relationship);
        var events = await fixture.Store.ListAccountEventsAsync("acc_prov", CancellationToken.None);
        Assert.Equal(TenantLifecycleEventTypes.AccountActivated, Assert.Single(events).EventType);

        Assert.Null(await fixture.Admin.RunNextJobAsync(new RunProvisioningJobRequest(actor, "worker_1"), CancellationToken.None));
        Assert.Equal(1, fixture.OrganizationPort.Calls);
        var duplicateAfterSuccess = await fixture.Store.EnqueueCreateAccountAsync(request, CancellationToken.None);
        Assert.Equal(ProvisioningJobStatuses.Succeeded, duplicateAfterSuccess.Status);
        Assert.Single(await fixture.Store.ListAccountsAsync(10, CancellationToken.None));

        var mismatch = await Assert.ThrowsAsync<PlatformConflictException>(() =>
            fixture.Store.EnqueueCreateAccountAsync(
                CreateRequest(actor, "idem-create-001", "acc_other", "other-account", "org_other"),
                CancellationToken.None));
        Assert.Equal("idempotency_conflict", mismatch.Code);
        var payloadMismatch = await Assert.ThrowsAsync<PlatformConflictException>(() =>
            fixture.Store.EnqueueCreateAccountAsync(
                CreateRequest(actor, "idem-create-001") with { DisplayName = "Different Account" },
                CancellationToken.None));
        Assert.Equal("idempotency_conflict", payloadMismatch.Code);
        Assert.Equal("idempotency_conflict", mismatch.Code);

        var audit = await fixture.Store.ListAuditEventsAsync(100, CancellationToken.None);
        Assert.Contains(audit, item => item.Action == "provisioning_job.succeeded" && item.TargetId == first.JobId);
    }

    [Fact]
    public async Task Runner_retries_after_organization_crash_and_waits_for_retry_time()
    {
        using var fixture = new PlatformTestFixture();
        await fixture.BootstrapOwnerAsync();
        var actor = PlatformActor.Operator("op_owner");
        var job = await fixture.Store.EnqueueCreateAccountAsync(
            CreateRequest(actor, "idem-crash-002", "acc_crash", "crash-account", "org_crash"),
            CancellationToken.None);
        fixture.OrganizationPort.ThrowAfterCreateOnCall = 1;

        var failed = await fixture.Plane.Runner.RunOnceAsync("worker_1", CancellationToken.None);
        Assert.NotNull(failed);
        Assert.Equal(ProvisioningJobStatuses.Pending, failed.Status);
        Assert.Equal(1, failed.Attempt);
        Assert.Equal("provisioning_failed", failed.ErrorCode);
        Assert.Contains("Simulated crash", failed.ErrorSummary, StringComparison.Ordinal);
        Assert.Equal(fixture.Clock.UtcNow.AddSeconds(5), failed.AvailableAt);
        Assert.Single(fixture.OrganizationPort.Organizations);
        Assert.Equal(1, fixture.OrganizationPort.Calls);
        var pendingAccount = await fixture.Plane.Accounts.GetAccountAsync("acc_crash", CancellationToken.None);
        Assert.Equal(AccountStatuses.Pending, pendingAccount.Status);
        Assert.Null(await fixture.Store.FindActiveOrganizationLinkAsync("acc_crash", "org_crash", CancellationToken.None));
        Assert.Empty(await fixture.Store.ListAccountEventsAsync("acc_crash", CancellationToken.None));

        Assert.Null(await fixture.Plane.Runner.RunOnceAsync("worker_2", CancellationToken.None));
        fixture.Clock.Advance(TimeSpan.FromSeconds(6));
        var succeeded = await fixture.Plane.Runner.RunOnceAsync("worker_2", CancellationToken.None);
        Assert.NotNull(succeeded);
        Assert.Equal(ProvisioningJobStatuses.Succeeded, succeeded.Status);
        Assert.Equal(2, succeeded.Attempt);
        Assert.Single(fixture.OrganizationPort.Organizations);
        Assert.Equal(2, fixture.OrganizationPort.Calls);
        var activeAccount = await fixture.Plane.Accounts.GetAccountAsync("acc_crash", CancellationToken.None);
        Assert.Equal(AccountStatuses.Active, activeAccount.Status);
        Assert.Single(await fixture.Store.ListAccountEventsAsync("acc_crash", CancellationToken.None));
        Assert.Single(await fixture.Store.ListOrganizationLinksAsync("acc_crash", CancellationToken.None));
        var audit = await fixture.Store.ListAuditEventsAsync(100, CancellationToken.None);
        Assert.Contains(audit, item => item.Action == "provisioning_job.failed" && item.TargetId == job.JobId);
        Assert.Contains(audit, item => item.Action == "provisioning_job.succeeded" && item.TargetId == job.JobId);
    }

    [Fact]
    public async Task Crash_after_link_creation_retries_without_duplicate_link_or_org()
    {
        using var fixture = new PlatformTestFixture();
        await fixture.BootstrapOwnerAsync();
        var actor = PlatformActor.Operator("op_owner");
        var job = await fixture.Store.EnqueueCreateAccountAsync(
            CreateRequest(actor, "idem-link-003", "acc_link", "link-account", "org_link"),
            CancellationToken.None);
        var operations = new FaultingProvisioningOperations(fixture.Store)
        {
            FailEnsureLinkAfterSuccessOnCall = 1,
        };
        var handler = new ProvisioningService(
            fixture.Store,
            operations,
            fixture.OrganizationPort,
            fixture.Plane.Lifecycle,
            fixture.Clock);
        var runner = new DurableProvisioningJobRunner(fixture.Store, handler, fixture.Clock);

        var failed = await runner.RunOnceAsync("worker_1", CancellationToken.None);
        Assert.NotNull(failed);
        Assert.Equal(ProvisioningJobStatuses.Pending, failed.Status);
        Assert.Contains("Simulated crash after organization link", failed.ErrorSummary, StringComparison.Ordinal);
        var linkAfterCrash = await fixture.Store.FindActiveOrganizationLinkAsync("acc_link", "org_link", CancellationToken.None);
        Assert.NotNull(linkAfterCrash);
        Assert.Equal(AccountStatuses.Pending, (await fixture.Plane.Accounts.GetAccountAsync("acc_link", CancellationToken.None)).Status);
        Assert.Empty(await fixture.Store.ListAccountEventsAsync("acc_link", CancellationToken.None));

        fixture.Clock.Advance(TimeSpan.FromSeconds(6));
        var succeeded = await runner.RunOnceAsync("worker_2", CancellationToken.None);
        Assert.NotNull(succeeded);
        Assert.Equal(ProvisioningJobStatuses.Succeeded, succeeded.Status);
        Assert.Equal(job.JobId, succeeded.JobId);
        Assert.Single(await fixture.Store.ListOrganizationLinksAsync("acc_link", CancellationToken.None));
        Assert.Single(fixture.OrganizationPort.Organizations);
        Assert.Single(await fixture.Store.ListAccountEventsAsync("acc_link", CancellationToken.None));
    }

    [Fact]
    public async Task Crash_after_activation_retries_idempotently_without_duplicate_event()
    {
        using var fixture = new PlatformTestFixture();
        await fixture.BootstrapOwnerAsync();
        var actor = PlatformActor.Operator("op_owner");
        await fixture.Store.EnqueueCreateAccountAsync(
            CreateRequest(actor, "idem-act-004", "acc_act", "activation-account", "org_act"),
            CancellationToken.None);
        var lifecycle = new FaultingTenantLifecycleService(fixture.Plane.Lifecycle)
        {
            FailAfterFirstAccountTransition = true,
        };
        var handler = new ProvisioningService(
            fixture.Store,
            fixture.Store,
            fixture.OrganizationPort,
            lifecycle,
            fixture.Clock);
        var runner = new DurableProvisioningJobRunner(fixture.Store, handler, fixture.Clock);

        var failed = await runner.RunOnceAsync("worker_1", CancellationToken.None);
        Assert.NotNull(failed);
        Assert.Equal(ProvisioningJobStatuses.Pending, failed.Status);
        Assert.Contains("Simulated crash after account activation", failed.ErrorSummary, StringComparison.Ordinal);
        Assert.Equal(AccountStatuses.Active, (await fixture.Plane.Accounts.GetAccountAsync("acc_act", CancellationToken.None)).Status);
        Assert.Single(await fixture.Store.ListAccountEventsAsync("acc_act", CancellationToken.None));

        fixture.Clock.Advance(TimeSpan.FromSeconds(6));
        var succeeded = await runner.RunOnceAsync("worker_2", CancellationToken.None);
        Assert.NotNull(succeeded);
        Assert.Equal(ProvisioningJobStatuses.Succeeded, succeeded.Status);
        Assert.Equal(AccountStatuses.Active, (await fixture.Plane.Accounts.GetAccountAsync("acc_act", CancellationToken.None)).Status);
        Assert.Single(await fixture.Store.ListAccountEventsAsync("acc_act", CancellationToken.None));
        Assert.Single(await fixture.Store.ListOrganizationLinksAsync("acc_act", CancellationToken.None));
        Assert.Single(fixture.OrganizationPort.Organizations);
        var audit = await fixture.Store.ListAuditEventsAsync(100, CancellationToken.None);
        Assert.Contains(audit, item => item.Action == "provisioning_job.succeeded" && item.TargetId == succeeded.JobId);
    }

    [Fact]
    public async Task Expired_lease_can_be_reclaimed_by_another_worker_once()
    {
        using var fixture = new PlatformTestFixture();
        await fixture.BootstrapOwnerAsync();
        var actor = PlatformActor.Operator("op_owner");
        await fixture.Store.EnqueueCreateAccountAsync(
            CreateRequest(actor, "idem-lease-005", "acc_lease", "lease-account", "org_lease"),
            CancellationToken.None);
        var claimed = await fixture.Store.ClaimNextAsync(
            "worker_dead",
            fixture.Clock.UtcNow,
            TimeSpan.FromSeconds(60),
            5,
            CancellationToken.None);
        Assert.NotNull(claimed);
        Assert.Equal(ProvisioningJobStatuses.Running, claimed.Status);
        Assert.Equal(1, claimed.Attempt);
        Assert.Null(await fixture.Store.ClaimNextAsync(
            "worker_live",
            fixture.Clock.UtcNow,
            TimeSpan.FromSeconds(60),
            5,
            CancellationToken.None));

        fixture.Clock.Advance(TimeSpan.FromSeconds(61));
        var succeeded = await fixture.Plane.Runner.RunOnceAsync("worker_live", CancellationToken.None);
        Assert.NotNull(succeeded);
        Assert.Equal(ProvisioningJobStatuses.Succeeded, succeeded.Status);
        Assert.Equal(2, succeeded.Attempt);
        Assert.Single(fixture.OrganizationPort.Organizations);
        Assert.Single(await fixture.Store.ListOrganizationLinksAsync("acc_lease", CancellationToken.None));
        Assert.Single(await fixture.Store.ListAccountEventsAsync("acc_lease", CancellationToken.None));
    }

    [Fact]
    public async Task Persistent_failure_stops_at_max_attempts_with_terminal_error_evidence()
    {
        using var fixture = new PlatformTestFixture();
        await fixture.BootstrapOwnerAsync();
        var actor = PlatformActor.Operator("op_owner");
        fixture.OrganizationPort.AlwaysThrow = true;
        var job = await fixture.Store.EnqueueCreateAccountAsync(
            CreateRequest(actor, "idem-fail-006", "acc_fail", "fail-account", "org_fail"),
            CancellationToken.None);
        var runner = new DurableProvisioningJobRunner(
            fixture.Store,
            fixture.Plane.Provisioning,
            fixture.Clock,
            maxAttempts: 2,
            retryBaseSeconds: 5);

        var first = await runner.RunOnceAsync("worker_1", CancellationToken.None);
        Assert.NotNull(first);
        Assert.Equal(ProvisioningJobStatuses.Pending, first.Status);
        Assert.Equal("organization_unavailable", first.ErrorCode);
        Assert.Equal(1, first.Attempt);
        fixture.Clock.Advance(TimeSpan.FromSeconds(6));
        var terminal = await runner.RunOnceAsync("worker_2", CancellationToken.None);
        Assert.NotNull(terminal);
        Assert.Equal(ProvisioningJobStatuses.Failed, terminal.Status);
        Assert.Equal(2, terminal.Attempt);
        Assert.Equal("organization_unavailable", terminal.ErrorCode);
        Assert.NotNull(terminal.FinishedAt);
        fixture.Clock.Advance(TimeSpan.FromMinutes(10));
        Assert.Null(await runner.RunOnceAsync("worker_3", CancellationToken.None));
        Assert.Empty(fixture.OrganizationPort.Organizations);
        var stored = await fixture.Store.GetJobAsync(job.JobId, CancellationToken.None);
        Assert.Equal(ProvisioningJobStatuses.Failed, stored!.Status);
    }

    [Fact]
    public async Task Create_organization_and_transition_jobs_run_through_the_same_queue()
    {
        using var fixture = new PlatformTestFixture();
        await fixture.BootstrapOwnerAsync();
        var actor = PlatformActor.Operator("op_owner");
        await fixture.Store.EnqueueCreateAccountAsync(
            CreateRequest(actor, "idem-base-007", "acc_jobs", "jobs-account", "org_primary_job"),
            CancellationToken.None);
        Assert.NotNull(await fixture.Plane.Runner.RunOnceAsync("worker_1", CancellationToken.None));

        var orgJob = await fixture.Store.EnqueueCreateOrganizationAsync(
            new EnqueueCreateOrganizationRequest(
                actor,
                "idem-org-008",
                null,
                "acc_jobs",
                "org_second_job",
                "Second Organization"),
            CancellationToken.None);
        var orgResult = await fixture.Plane.Runner.RunOnceAsync("worker_1", CancellationToken.None);
        Assert.NotNull(orgResult);
        Assert.Equal(ProvisioningJobStatuses.Succeeded, orgResult.Status);
        Assert.Equal(orgJob.JobId, orgResult.JobId);
        Assert.Equal(2, fixture.OrganizationPort.Organizations.Count);
        var links = await fixture.Store.ListOrganizationLinksAsync("acc_jobs", CancellationToken.None);
        Assert.Contains(links, link => link.OrganizationId == "org_second_job"
            && link.Relationship == AccountOrganizationRelationships.Subordinate
            && link.Status == AccountOrganizationStatuses.Active);
        Assert.Single(await fixture.Store.ListAccountEventsAsync("acc_jobs", CancellationToken.None));

        var suspendJob = await fixture.Store.EnqueueTransitionAsync(
            new EnqueueTransitionJobRequest(actor, "idem-suspend-009", null, "acc_jobs", TenantLifecycleActions.SuspendAccount),
            CancellationToken.None);
        var suspended = await fixture.Plane.Runner.RunOnceAsync("worker_1", CancellationToken.None);
        Assert.NotNull(suspended);
        Assert.Equal(ProvisioningJobStatuses.Succeeded, suspended.Status);
        Assert.Equal(suspendJob.JobId, suspended.JobId);
        Assert.Equal(AccountStatuses.Suspended, (await fixture.Plane.Accounts.GetAccountAsync("acc_jobs", CancellationToken.None)).Status);
        var events = await fixture.Store.ListAccountEventsAsync("acc_jobs", CancellationToken.None);
        Assert.Contains(events, item => item.EventType == TenantLifecycleEventTypes.AccountSuspended
            && item.ActorType == PlatformActorTypes.PlatformOperator
            && item.ActorId == "op_owner");
    }
}
