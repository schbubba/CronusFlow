using StoryForge.Platform;

namespace StoryForge.Tests;

[Collection("EfCorePersistenceSequential")]
public sealed class PlatformDomainTests
{
    [Fact]
    public async Task Operator_bootstrap_platform_roles_and_control_plane_route_authorization()
    {
        using var fixture = new PlatformTestFixture();
        var owner = await fixture.BootstrapOwnerAsync();
        Assert.Equal(PlatformOperatorStatuses.Active, owner.Status);
        Assert.True(owner.MfaRequired);
        var ownerRoles = await fixture.Store.ListActiveRolesAsync("op_owner", CancellationToken.None);
        Assert.Contains(ownerRoles, role => role.Role == PlatformRoles.PlatformOwner);

        var second = await fixture.Admin.BootstrapOperatorAsync(
            new BootstrapOperatorRequest(
                "op_second",
                "https://idp.example/operators",
                "second-subject",
                "Second Operator",
                "second@example.com",
                "op_owner"),
            CancellationToken.None);
        Assert.Equal("op_second", second.OperatorId);
        var secondOwnerRole = (await fixture.Store.ListActiveRolesAsync("op_second", CancellationToken.None))
            .Single(role => role.Role == PlatformRoles.PlatformOwner);
        await fixture.Admin.RevokePlatformRoleAsync(
            new RevokePlatformRoleRequest("op_owner", secondOwnerRole.AssignmentId, "test"),
            CancellationToken.None);

        var denied = await Assert.ThrowsAsync<PlatformAccessDeniedException>(() =>
            fixture.Admin.CreateAccountAsync(
                new CreateCustomerAccountRequest(
                    PlatformActor.Operator("op_second"),
                    "acc_denied",
                    "Denied Account",
                    null,
                    "denied-account",
                    IsolationTiers.Pooled,
                    "us-east-1",
                    "billing@example.com"),
                CancellationToken.None));
        Assert.Equal(PlatformErrorCodes.AccessDenied, denied.Code);

        var tenantDenied = await Assert.ThrowsAsync<PlatformAccessDeniedException>(() =>
            fixture.Admin.CreateAccountAsync(
                new CreateCustomerAccountRequest(
                    PlatformActor.Customer("user_owner"),
                    "acc_tenant",
                    "Tenant Account",
                    null,
                    "tenant-account",
                    IsolationTiers.Pooled,
                    "us-east-1",
                    "billing@example.com"),
                CancellationToken.None));
        Assert.Equal(PlatformErrorCodes.AccessDenied, tenantDenied.Code);

        var invalidRole = await Assert.ThrowsAsync<PlatformValidationException>(() =>
            fixture.Admin.AssignPlatformRoleAsync(
                new AssignPlatformRoleRequest("op_owner", "op_second", AccountRoles.AccountOwner),
                CancellationToken.None));
        Assert.Equal(PlatformErrorCodes.ValidationFailed, invalidRole.Code);

        await fixture.Admin.AssignPlatformRoleAsync(
            new AssignPlatformRoleRequest("op_owner", "op_second", PlatformRoles.PlatformAdmin),
            CancellationToken.None);
        var created = await fixture.Admin.CreateAccountAsync(
            new CreateCustomerAccountRequest(
                PlatformActor.Operator("op_second"),
                "acc_allowed",
                "Allowed Account",
                null,
                "allowed-account",
                IsolationTiers.Pooled,
                "us-east-1",
                "billing@example.com"),
            CancellationToken.None);
        Assert.Equal("acc_allowed", created.AccountId);

        var audit = await fixture.Store.ListAuditEventsAsync(100, CancellationToken.None);
        Assert.Contains(audit, item => item.Action == "platform_operator.bootstrapped" && item.TargetId == "op_owner");
        Assert.Contains(audit, item => item.Action == "platform_role.granted" && item.TargetId == "op_second");
        Assert.Contains(audit, item => item.Action == "platform.authorization.denied" && item.Outcome == PlatformAuditOutcomes.Denied);
        Assert.Contains(audit, item => item.Action == "account.created" && item.AccountId == "acc_allowed");
    }

    [Fact]
    public async Task Account_domain_enforces_membership_roles_links_last_owner_and_row_version()
    {
        using var fixture = new PlatformTestFixture();
        var (account, member, actor) = await fixture.CreateAccountAsync();
        Assert.Equal(AccountStatuses.Pending, account.Status);
        Assert.Equal(1, account.RowVersion);
        Assert.Equal(AccountMemberStatuses.Active, member.Status);
        Assert.NotNull(member.AcceptedAt);

        var ownerRole = await fixture.Admin.GrantAccountRoleAsync(
            new GrantAccountRoleRequest(actor, "acc_demo", "amem_owner", AccountRoles.AccountOwner),
            CancellationToken.None);
        Assert.Equal(AccountRoles.AccountOwner, ownerRole.Role);

        var duplicateRole = await Assert.ThrowsAsync<PlatformConflictException>(() =>
            fixture.Admin.GrantAccountRoleAsync(
                new GrantAccountRoleRequest(actor, "acc_demo", "amem_owner", AccountRoles.AccountOwner),
                CancellationToken.None));
        Assert.Equal(PlatformErrorCodes.Duplicate, duplicateRole.Code);

        var duplicateMember = await Assert.ThrowsAsync<PlatformConflictException>(() =>
            fixture.Admin.AddAccountMemberAsync(
                new AddAccountMemberRequest(actor, "acc_demo", "amem_duplicate", "user_owner"),
                CancellationToken.None));
        Assert.Equal(PlatformErrorCodes.Duplicate, duplicateMember.Code);

        var lastOwner = await Assert.ThrowsAsync<PlatformConflictException>(() =>
            fixture.Admin.RevokeAccountRoleAsync(
                new RevokeAccountRoleRequest(actor, "acc_demo", ownerRole.AssignmentId),
                CancellationToken.None));
        Assert.Equal(PlatformErrorCodes.LastOwner, lastOwner.Code);

        var second = await fixture.AddActiveOwnerAsync("acc_demo", "amem_owner2", "user_owner2");
        var revoked = await fixture.Admin.RevokeAccountRoleAsync(
            new RevokeAccountRoleRequest(actor, "acc_demo", ownerRole.AssignmentId, "handover"),
            CancellationToken.None);
        Assert.NotNull(revoked.RevokedAt);
        var stillOwner = await Assert.ThrowsAsync<PlatformConflictException>(() =>
            fixture.Admin.RevokeAccountRoleAsync(
                new RevokeAccountRoleRequest(actor, "acc_demo", second.Role.AssignmentId),
                CancellationToken.None));
        Assert.Equal(PlatformErrorCodes.LastOwner, stillOwner.Code);

        var updated = await fixture.Admin.UpdateAccountProfileAsync(
            new UpdateAccountProfileRequest(actor, "acc_demo", "Renamed Account", "Renamed Ltd", "new-billing@example.com", 2),
            CancellationToken.None);
        Assert.Equal("Renamed Account", updated.DisplayName);
        Assert.Equal(3, updated.RowVersion);
        var concurrency = await Assert.ThrowsAsync<PlatformConflictException>(() =>
            fixture.Admin.UpdateAccountProfileAsync(
                new UpdateAccountProfileRequest(actor, "acc_demo", "Stale Account", null, "stale@example.com", 2),
                CancellationToken.None));
        Assert.Equal(PlatformErrorCodes.RowVersionConflict, concurrency.Code);

        var primary = await fixture.Admin.LinkOrganizationAsync(
            new LinkOrganizationRequest(actor, "acc_demo", "org_primary", AccountOrganizationRelationships.Primary),
            CancellationToken.None);
        Assert.Equal(AccountOrganizationStatuses.Active, primary.Status);
        var secondPrimary = await Assert.ThrowsAsync<PlatformConflictException>(() =>
            fixture.Admin.LinkOrganizationAsync(
                new LinkOrganizationRequest(actor, "acc_demo", "org_other", AccountOrganizationRelationships.Primary),
                CancellationToken.None));
        Assert.Equal("primary_org_exists", secondPrimary.Code);

        await fixture.Admin.CreateAccountAsync(
            new CreateCustomerAccountRequest(actor, "acc_second", "Second Account", null, "second-account",
                IsolationTiers.Pooled, "us-east-1", "second@example.com"),
            CancellationToken.None);
        var alreadyLinked = await Assert.ThrowsAsync<PlatformConflictException>(() =>
            fixture.Admin.LinkOrganizationAsync(
                new LinkOrganizationRequest(actor, "acc_second", "org_primary", AccountOrganizationRelationships.Primary),
                CancellationToken.None));
        Assert.Equal("organization_already_linked", alreadyLinked.Code);

        var subordinate = await fixture.Admin.LinkOrganizationAsync(
            new LinkOrganizationRequest(actor, "acc_demo", "org_secondary", AccountOrganizationRelationships.Subordinate),
            CancellationToken.None);
        Assert.Equal(AccountOrganizationRelationships.Subordinate, subordinate.Relationship);

        var links = await fixture.Plane.Accounts.ListOrganizationLinksAsync("acc_demo", CancellationToken.None);
        Assert.Equal(2, links.Count);
        var audit = await fixture.Store.ListAuditEventsAsync(100, CancellationToken.None);
        Assert.Contains(audit, item => item.Action == "account.membership_accepted" && item.AccountId == "acc_demo");
        Assert.Contains(audit, item => item.Action == "account.role_granted" && item.AccountId == "acc_demo");
        Assert.Contains(audit, item => item.Action == "account.role_revoked" && item.AccountId == "acc_demo");
        Assert.Contains(audit, item => item.Action == "account.profile_updated" && item.AccountId == "acc_demo");
        Assert.Contains(audit, item => item.Action == "account.organization_linked" && item.AccountId == "acc_demo");
    }

    [Fact]
    public async Task Ownership_transfer_requires_consents_approval_and_preserves_owner_invariant()
    {
        using var fixture = new PlatformTestFixture();
        var (_, _, actor) = await fixture.CreateAccountAsync();
        await fixture.Admin.GrantAccountRoleAsync(
            new GrantAccountRoleRequest(actor, "acc_demo", "amem_owner", AccountRoles.AccountOwner),
            CancellationToken.None);
        var proposed = await fixture.AddActiveOwnerAsync("acc_demo", "amem_new", "user_new");
        // Remove the extra owner role so the target is an active member without an owner role.
        var proposedOwnerRole = proposed.Role;
        var setupOwner2 = await fixture.AddActiveOwnerAsync("acc_demo", "amem_extra", "user_extra");
        await fixture.Admin.RevokeAccountRoleAsync(
            new RevokeAccountRoleRequest(actor, "acc_demo", proposedOwnerRole.AssignmentId),
            CancellationToken.None);
        await fixture.Admin.RevokeAccountRoleAsync(
            new RevokeAccountRoleRequest(actor, "acc_demo", setupOwner2.Role.AssignmentId),
            CancellationToken.None);

        var invalidTarget = await fixture.Admin.AddAccountMemberAsync(
            new AddAccountMemberRequest(actor, "acc_demo", "amem_invited", "user_invited"),
            CancellationToken.None);
        Assert.Equal(AccountMemberStatuses.Invited, invalidTarget.Status);
        var notActive = await Assert.ThrowsAsync<PlatformConflictException>(() =>
            fixture.Plane.Ownership.RequestAsync(
                new RequestOwnershipTransferRequest(
                    PlatformActor.Customer("amem_owner"),
                    "tr_bad",
                    "acc_demo",
                    OwnershipTransferKinds.AccountOwner,
                    null,
                    null,
                    "amem_owner",
                    "user_invited",
                    "amem_invited"),
                CancellationToken.None));
        Assert.Equal("proposed_owner_not_active", notActive.Code);

        var transfer = await fixture.Plane.Ownership.RequestAsync(
            new RequestOwnershipTransferRequest(
                PlatformActor.Customer("amem_owner"),
                "tr_owner",
                "acc_demo",
                OwnershipTransferKinds.AccountOwner,
                null,
                null,
                "amem_owner",
                "user_new",
                "amem_new"),
            CancellationToken.None);
        Assert.Equal(OwnershipTransferStatuses.Requested, transfer.Status);

        var forgedCurrent = await Assert.ThrowsAsync<PlatformAccessDeniedException>(() =>
            fixture.Plane.Ownership.RecordConsentAsync(
                new RecordOwnershipTransferConsentRequest(
                    PlatformActor.Customer("amem_forged"),
                    "tr_owner",
                    TransferConsentKind.CurrentOwner),
                CancellationToken.None));
        Assert.Equal(PlatformErrorCodes.AccessDenied, forgedCurrent.Code);
        var forgedProposed = await Assert.ThrowsAsync<PlatformAccessDeniedException>(() =>
            fixture.Plane.Ownership.RecordConsentAsync(
                new RecordOwnershipTransferConsentRequest(
                    PlatformActor.Customer("amem_forged"),
                    "tr_owner",
                    TransferConsentKind.ProposedOwner),
                CancellationToken.None));
        Assert.Equal(PlatformErrorCodes.AccessDenied, forgedProposed.Code);

        var approveEarly = await Assert.ThrowsAsync<PlatformConflictException>(() =>
            fixture.Plane.Ownership.ApproveAsync(
                new ApproveOwnershipTransferRequest(actor, "tr_owner"),
                CancellationToken.None));
        Assert.Equal("consent_required", approveEarly.Code);
        var completeEarly = await Assert.ThrowsAsync<PlatformInvalidTransitionException>(() =>
            fixture.Plane.Ownership.CompleteAsync(
                new CompleteOwnershipTransferRequest(actor, "tr_owner"),
                CancellationToken.None));
        Assert.Equal(PlatformErrorCodes.InvalidTransition, completeEarly.Code);

        await fixture.Plane.Ownership.RecordConsentAsync(
            new RecordOwnershipTransferConsentRequest(PlatformActor.Customer("amem_owner"), "tr_owner", TransferConsentKind.CurrentOwner),
            CancellationToken.None);
        await fixture.Plane.Ownership.RecordConsentAsync(
            new RecordOwnershipTransferConsentRequest(PlatformActor.Customer("amem_new"), "tr_owner", TransferConsentKind.ProposedOwner),
            CancellationToken.None);
        var consented = await fixture.Plane.Ownership.GetAsync("tr_owner", CancellationToken.None);
        Assert.Equal(OwnershipTransferStatuses.Consented, consented.Status);

        var approved = await fixture.Plane.Ownership.ApproveAsync(
            new ApproveOwnershipTransferRequest(actor, "tr_owner", "verified consent"),
            CancellationToken.None);
        Assert.Equal(OwnershipTransferStatuses.Approved, approved.Status);
        var completed = await fixture.Plane.Ownership.CompleteAsync(
            new CompleteOwnershipTransferRequest(actor, "tr_owner"),
            CancellationToken.None);
        Assert.Equal(OwnershipTransferStatuses.Completed, completed.Status);
        Assert.NotNull(completed.CompletedAt);

        var roles = await fixture.Plane.Accounts.ListRoleAssignmentsAsync("acc_demo", null, CancellationToken.None);
        var activeOwners = roles.Where(item => item.Role == AccountRoles.AccountOwner && item.RevokedAt is null).ToArray();
        Assert.Single(activeOwners);
        Assert.Equal("amem_new", activeOwners[0].AccountMemberId);
        var audit = await fixture.Store.ListAuditEventsAsync(100, CancellationToken.None);
        Assert.Contains(audit, item => item.Action == "ownership_transfer.requested" && item.TargetId == "tr_owner");
        Assert.Contains(audit, item => item.Action == "ownership_transfer.consent_recorded" && item.TargetId == "tr_owner");
        Assert.Contains(audit, item => item.Action == "ownership_transfer.approved" && item.TargetId == "tr_owner");
        Assert.Contains(audit, item => item.Action == "ownership_transfer.completed" && item.TargetId == "tr_owner");
    }

    [Fact]
    public async Task Organization_move_transfers_link_and_refuses_when_deletion_work_is_pending()
    {
        using var fixture = new PlatformTestFixture();
        var (_, _, actor) = await fixture.CreateAccountAsync();
        await fixture.Admin.GrantAccountRoleAsync(
            new GrantAccountRoleRequest(actor, "acc_demo", "amem_owner", AccountRoles.AccountOwner),
            CancellationToken.None);
        await fixture.Admin.CreateAccountAsync(
            new CreateCustomerAccountRequest(actor, "acc_target", "Target Account", null, "target-account",
                IsolationTiers.Pooled, "us-east-1", "target@example.com"),
            CancellationToken.None);
        await fixture.Plane.Lifecycle.TransitionAccountAsync(
            new AccountTransitionRequest("acc_target", TenantLifecycleActions.ActivateAccount, PlatformActor.System("test")),
            CancellationToken.None);
        await fixture.AddActiveOwnerAsync("acc_target", "amem_target", "user_target", CancellationToken.None);
        await fixture.Admin.LinkOrganizationAsync(
            new LinkOrganizationRequest(actor, "acc_demo", "org_move", AccountOrganizationRelationships.Primary),
            CancellationToken.None);
        await fixture.Admin.AddAccountMemberAsync(
            new AddAccountMemberRequest(actor, "acc_demo", "amem_source_member", "user_source_member"),
            CancellationToken.None);
        await fixture.Admin.AcceptAccountMembershipAsync(
            new AcceptAccountMembershipRequest(actor, "acc_demo", "amem_source_member"),
            CancellationToken.None);
        var notOwner = await Assert.ThrowsAsync<PlatformConflictException>(() =>
            fixture.Plane.Ownership.RequestAsync(
                new RequestOwnershipTransferRequest(
                    PlatformActor.Customer("amem_source_member"),
                    "tr_org_not_owner",
                    "acc_demo",
                    OwnershipTransferKinds.OrganizationMove,
                    "org_move",
                    "acc_target",
                    "amem_source_member",
                    null,
                    null,
                    "not owner",
                    "amem_owner"),
                CancellationToken.None));
        Assert.Equal("owner_required", notOwner.Code);

        var pendingDeletion = await fixture.Plane.Deletions.CreateAsync(
            new CreateDeletionJobRequest(actor, "del_pending", "acc_demo", "org_move", DeletionJobKinds.OrganizationHardDelete),
            CancellationToken.None);
        var blocked = await Assert.ThrowsAsync<PlatformConflictException>(() =>
            fixture.Plane.Ownership.RequestAsync(
                new RequestOwnershipTransferRequest(
                    PlatformActor.Customer("amem_owner"),
                    "tr_org_blocked",
                    "acc_demo",
                    OwnershipTransferKinds.OrganizationMove,
                    "org_move",
                    "acc_target",
                    "amem_owner",
                    null,
                    null,
                    "pending move",
                    "amem_owner"),
                CancellationToken.None));
        Assert.Equal("pending_jobs", blocked.Code);

        // Finish the pending deletion job through its contract so the move can proceed.
        await fixture.Plane.Deletions.StartAsync(new DeletionJobActionRequest(actor, "del_pending"), CancellationToken.None);
        await fixture.Plane.Deletions.BeginVerificationAsync(new DeletionJobActionRequest(actor, "del_pending"), CancellationToken.None);
        await fixture.Plane.Deletions.CompleteAsync(
            new CompleteDeletionJobRequest(actor, "del_pending", "certificates/del_pending.json", new string('a', 64)),
            CancellationToken.None);

        var transfer = await fixture.Plane.Ownership.RequestAsync(
            new RequestOwnershipTransferRequest(
                PlatformActor.Customer("amem_owner"),
                "tr_org",
                "acc_demo",
                OwnershipTransferKinds.OrganizationMove,
                "org_move",
                "acc_target",
                "amem_owner",
                null,
                null,
                "customer move",
                "amem_owner"),
            CancellationToken.None);
        Assert.Equal(OwnershipTransferKinds.OrganizationMove, transfer.Kind);
        Assert.Equal("amem_owner", transfer.OrganizationOwnerMemberId);
        await Assert.ThrowsAsync<PlatformAccessDeniedException>(() =>
            fixture.Plane.Ownership.RecordConsentAsync(
                new RecordOwnershipTransferConsentRequest(
                    PlatformActor.Customer("amem_target"),
                    "tr_org",
                    TransferConsentKind.CurrentOwner),
                CancellationToken.None));
        await Assert.ThrowsAsync<PlatformAccessDeniedException>(() =>
            fixture.Plane.Ownership.RecordConsentAsync(
                new RecordOwnershipTransferConsentRequest(
                    PlatformActor.Customer("amem_owner"),
                    "tr_org",
                    TransferConsentKind.TargetAccountOwner),
                CancellationToken.None));
        await Assert.ThrowsAsync<PlatformAccessDeniedException>(() =>
            fixture.Plane.Ownership.RecordConsentAsync(
                new RecordOwnershipTransferConsentRequest(
                    PlatformActor.Customer("amem_target"),
                    "tr_org",
                    TransferConsentKind.OrganizationOwner),
                CancellationToken.None));
        await fixture.Plane.Ownership.RecordConsentAsync(
            new RecordOwnershipTransferConsentRequest(PlatformActor.Customer("amem_owner"), "tr_org", TransferConsentKind.CurrentOwner),
            CancellationToken.None);
        await fixture.Plane.Ownership.RecordConsentAsync(
            new RecordOwnershipTransferConsentRequest(PlatformActor.Customer("amem_owner"), "tr_org", TransferConsentKind.OrganizationOwner),
            CancellationToken.None);
        await fixture.Plane.Ownership.RecordConsentAsync(
            new RecordOwnershipTransferConsentRequest(PlatformActor.Customer("amem_target"), "tr_org", TransferConsentKind.TargetAccountOwner),
            CancellationToken.None);
        await fixture.Plane.Ownership.ApproveAsync(
            new ApproveOwnershipTransferRequest(actor, "tr_org", "runbook complete"),
            CancellationToken.None);
        var completed = await fixture.Plane.Ownership.CompleteAsync(
            new CompleteOwnershipTransferRequest(actor, "tr_org"),
            CancellationToken.None);
        Assert.Equal(OwnershipTransferStatuses.Completed, completed.Status);

        var sourceLinks = await fixture.Plane.Accounts.ListOrganizationLinksAsync("acc_demo", CancellationToken.None);
        Assert.Equal(AccountOrganizationStatuses.Removed, sourceLinks.Single(link => link.OrganizationId == "org_move").Status);
        var targetLinks = await fixture.Plane.Accounts.ListOrganizationLinksAsync("acc_target", CancellationToken.None);
        var moved = targetLinks.Single(link => link.OrganizationId == "org_move");
        Assert.Equal(AccountOrganizationStatuses.Active, moved.Status);
        Assert.Equal(AccountOrganizationRelationships.Primary, moved.Relationship);
    }

    [Fact]
    public async Task Platform_support_role_cannot_mutate_lifecycle_state()
    {
        using var fixture = new PlatformTestFixture();
        var (_, _, _) = await fixture.CreateAccountAsync();
        await fixture.Admin.BootstrapOperatorAsync(
            new BootstrapOperatorRequest(
                "op_support",
                "https://idp.example/operators",
                "support-subject",
                "Support Operator",
                "support@example.com",
                "op_owner"),
            CancellationToken.None);
        var supportRoles = await fixture.Store.ListActiveRolesAsync("op_support", CancellationToken.None);
        var bootstrappedOwnerRole = supportRoles.Single(role => role.Role == PlatformRoles.PlatformOwner);
        await fixture.Admin.RevokePlatformRoleAsync(
            new RevokePlatformRoleRequest("op_owner", bootstrappedOwnerRole.AssignmentId, "support only"),
            CancellationToken.None);
        await fixture.Admin.AssignPlatformRoleAsync(
            new AssignPlatformRoleRequest("op_owner", "op_support", PlatformRoles.PlatformSupport, "support desk"),
            CancellationToken.None);
        var support = PlatformActor.Operator("op_support");
        var deniedAccount = await Assert.ThrowsAsync<PlatformAccessDeniedException>(() =>
            fixture.Admin.TransitionAccountAsync(
                new AccountTransitionRequest("acc_demo", TenantLifecycleActions.ActivateAccount, support),
                CancellationToken.None));
        Assert.Equal(PlatformErrorCodes.AccessDenied, deniedAccount.Code);
        var deniedOrganization = await Assert.ThrowsAsync<PlatformAccessDeniedException>(() =>
            fixture.Admin.TransitionOrganizationAsync(
                new OrganizationTransitionRequest(
                    "acc_demo",
                    "org_support_denied",
                    TenantLifecycleActions.DisableOrganization,
                    support),
                CancellationToken.None));
        Assert.Equal(PlatformErrorCodes.AccessDenied, deniedOrganization.Code);
    }

    [Fact]
    public async Task Lifecycle_transitions_audit_preserve_data_and_refuse_invalid_moves()
    {
        using var fixture = new PlatformTestFixture();
        var (_, _, actor) = await fixture.CreateAccountAsync();
        await fixture.Admin.GrantAccountRoleAsync(
            new GrantAccountRoleRequest(actor, "acc_demo", "amem_owner", AccountRoles.AccountOwner),
            CancellationToken.None);
        await fixture.Admin.LinkOrganizationAsync(
            new LinkOrganizationRequest(actor, "acc_demo", "org_life", AccountOrganizationRelationships.Primary),
            CancellationToken.None);

        var invalid = await Assert.ThrowsAsync<PlatformInvalidTransitionException>(() =>
            fixture.Plane.Lifecycle.TransitionAccountAsync(
                new AccountTransitionRequest("acc_demo", TenantLifecycleActions.ResumeAccount, actor),
                CancellationToken.None));
        Assert.Equal(PlatformErrorCodes.InvalidTransition, invalid.Code);
        Assert.Empty(await fixture.Store.ListAccountEventsAsync("acc_demo", CancellationToken.None));

        var activated = await fixture.Plane.Lifecycle.TransitionAccountAsync(
            new AccountTransitionRequest("acc_demo", TenantLifecycleActions.ActivateAccount, actor),
            CancellationToken.None);
        Assert.True(activated.Changed);
        Assert.Equal(AccountStatuses.Active, activated.ToStatus);
        Assert.Equal(TenantLifecycleEventTypes.AccountActivated, activated.Event!.EventType);
        var afterActivate = await fixture.Plane.Accounts.GetAccountAsync("acc_demo", CancellationToken.None);
        Assert.NotNull(afterActivate.ActivatedAt);

        var eventCount = (await fixture.Store.ListAccountEventsAsync("acc_demo", CancellationToken.None)).Count;
        var repeated = await fixture.Plane.Lifecycle.TransitionAccountAsync(
            new AccountTransitionRequest("acc_demo", TenantLifecycleActions.ActivateAccount, actor),
            CancellationToken.None);
        Assert.False(repeated.Changed);
        Assert.Null(repeated.Event);
        Assert.Equal(eventCount, (await fixture.Store.ListAccountEventsAsync("acc_demo", CancellationToken.None)).Count);

        var membersBefore = await fixture.Plane.Accounts.ListMembersAsync("acc_demo", CancellationToken.None);
        var rolesBefore = await fixture.Plane.Accounts.ListRoleAssignmentsAsync("acc_demo", null, CancellationToken.None);
        var linksBefore = await fixture.Plane.Accounts.ListOrganizationLinksAsync("acc_demo", CancellationToken.None);
        await fixture.Plane.Lifecycle.TransitionAccountAsync(
            new AccountTransitionRequest("acc_demo", TenantLifecycleActions.StartGrace, actor), CancellationToken.None);
        var suspended = await fixture.Plane.Lifecycle.TransitionAccountAsync(
            new AccountTransitionRequest("acc_demo", TenantLifecycleActions.SuspendAccount, actor),
            CancellationToken.None);
        Assert.Equal(AccountStatuses.Suspended, suspended.ToStatus);
        Assert.Equal(membersBefore, await fixture.Plane.Accounts.ListMembersAsync("acc_demo", CancellationToken.None));
        Assert.Equal(rolesBefore, await fixture.Plane.Accounts.ListRoleAssignmentsAsync("acc_demo", null, CancellationToken.None));
        Assert.Equal(linksBefore, await fixture.Plane.Accounts.ListOrganizationLinksAsync("acc_demo", CancellationToken.None));
        var resumed = await fixture.Plane.Lifecycle.TransitionAccountAsync(
            new AccountTransitionRequest("acc_demo", TenantLifecycleActions.ResumeAccount, actor),
            CancellationToken.None);
        Assert.Equal(AccountStatuses.Active, resumed.ToStatus);

        var disabled = await fixture.Plane.Lifecycle.TransitionOrganizationAsync(
            new OrganizationTransitionRequest("acc_demo", "org_life", TenantLifecycleActions.DisableOrganization, actor),
            CancellationToken.None);
        Assert.True(disabled.Changed);
        Assert.Equal(AccountOrganizationStatuses.Disabled, disabled.ToStatus);
        var disableRepeated = await fixture.Plane.Lifecycle.TransitionOrganizationAsync(
            new OrganizationTransitionRequest("acc_demo", "org_life", TenantLifecycleActions.DisableOrganization, actor),
            CancellationToken.None);
        Assert.False(disableRepeated.Changed);
        var enabled = await fixture.Plane.Lifecycle.TransitionOrganizationAsync(
            new OrganizationTransitionRequest("acc_demo", "org_life", TenantLifecycleActions.EnableOrganization, actor),
            CancellationToken.None);
        Assert.Equal(AccountOrganizationStatuses.Active, enabled.ToStatus);

        await fixture.Plane.Lifecycle.TransitionAccountAsync(
            new AccountTransitionRequest("acc_demo", TenantLifecycleActions.RequestTermination, actor), CancellationToken.None);
        var terminated = await fixture.Plane.Lifecycle.TransitionAccountAsync(
            new AccountTransitionRequest("acc_demo", TenantLifecycleActions.CompleteTermination, actor), CancellationToken.None);
        Assert.Equal(AccountStatuses.Terminated, terminated.ToStatus);
        var afterTerminate = await fixture.Plane.Accounts.GetAccountAsync("acc_demo", CancellationToken.None);
        Assert.NotNull(afterTerminate.TerminatedAt);
        await fixture.Plane.Lifecycle.TransitionAccountAsync(
            new AccountTransitionRequest("acc_demo", TenantLifecycleActions.CompleteDeletion, actor), CancellationToken.None);
        var deleted = await fixture.Plane.Lifecycle.TransitionAccountAsync(
            new AccountTransitionRequest("acc_demo", TenantLifecycleActions.ActivateAccount, actor),
            CancellationToken.None).ContinueWith(task => task.Exception?.InnerException, TaskContinuationOptions.ExecuteSynchronously);
        var lifecycleError = Assert.IsType<PlatformInvalidTransitionException>(deleted);
        Assert.Equal(PlatformErrorCodes.InvalidTransition, lifecycleError.Code);
        var deletedAccount = await fixture.Plane.Accounts.GetAccountAsync("acc_demo", CancellationToken.None);
        Assert.Equal(AccountStatuses.Deleted, deletedAccount.Status);

        var audit = await fixture.Store.ListAuditEventsAsync(200, CancellationToken.None);
        Assert.Contains(audit, item => item.Action == TenantLifecycleEventTypes.AccountSuspended && item.AccountId == "acc_demo");
        Assert.Contains(audit, item => item.Action == TenantLifecycleEventTypes.OrganizationDisabled && item.OrganizationId == "org_life");
        Assert.Contains(audit, item => item.Action == TenantLifecycleEventTypes.AccountDeleted && item.AccountId == "acc_demo");
    }

    [Fact]
    public async Task Lifecycle_transition_rolls_back_state_event_and_audit_when_audit_id_conflicts()
    {
        using var fixture = new PlatformTestFixture();
        await fixture.CreateAccountAsync();
        var existingAudit = (await fixture.Store.ListAuditEventsAsync(1, CancellationToken.None)).Single();
        var plan = PlatformRules.GetAccountTransitionPlan(TenantLifecycleActions.ActivateAccount);
        var error = await Assert.ThrowsAsync<PlatformConflictException>(() =>
            fixture.Store.TransitionAccountAsync(
                "acc_demo",
                plan,
                PlatformActor.System("test-rollback"),
                "rollback test",
                "tle_rollback",
                existingAudit.AuditId,
                fixture.Clock.UtcNow,
                CancellationToken.None));
        Assert.Equal(PlatformErrorCodes.Duplicate, error.Code);
        var account = await fixture.Plane.Accounts.GetAccountAsync("acc_demo", CancellationToken.None);
        Assert.Equal(AccountStatuses.Pending, account.Status);
        Assert.Null(account.ActivatedAt);
        Assert.DoesNotContain(
            await fixture.Store.ListAccountEventsAsync("acc_demo", CancellationToken.None),
            item => item.EventId == "tle_rollback");
    }
}
