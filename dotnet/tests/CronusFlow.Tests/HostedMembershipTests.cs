using CronusFlow.Identity;
using CronusFlow.Platform;

namespace CronusFlow.Tests;

[Collection("EfCorePersistenceSequential")]
public sealed class HostedMembershipTests
{
    private static readonly PlatformActor SystemActor = PlatformActor.System("hosted-membership-test");

    [Fact]
    public async Task Provision_from_verified_claims_creates_member_role_and_organization_link_idempotently()
    {
        using var fixture = new PlatformTestFixture();
        await fixture.CreateAccountAsync();
        var service = CreateService(fixture);
        var claims = Claims("https://idp.example/customers", "subject-unknown", "new-user@example.com");

        var first = await service.ProvisionFromClaimsAsync(
            claims,
            "acc_demo",
            "org_demo",
            AccountRoles.AccountMember);

        Assert.True(first.MemberCreated);
        Assert.True(first.MembershipAccepted);
        Assert.True(first.RoleCreated);
        Assert.True(first.OrganizationLinked);
        Assert.Equal(HostedUserIds.Derive(claims.Issuer, claims.Subject), first.UserId);
        Assert.Equal(AccountRoles.AccountMember, first.RoleAssignment.Role);
        Assert.Equal(AccountMemberStatuses.Active, first.Member.Status);

        var second = await service.ProvisionFromClaimsAsync(
            claims,
            "acc_demo",
            "org_demo",
            AccountRoles.AccountMember);

        Assert.False(second.MemberCreated);
        Assert.False(second.MembershipAccepted);
        Assert.False(second.RoleCreated);
        Assert.False(second.OrganizationLinked);
        Assert.Equal(first.MemberId, second.MemberId);
        Assert.Equal(first.RoleAssignment.AssignmentId, second.RoleAssignment.AssignmentId);

        var members = await fixture.Plane.Accounts.ListMembersAsync("acc_demo", CancellationToken.None);
        Assert.Single(members, item => item.UserId == first.UserId);
        var links = await fixture.Plane.Accounts.ListOrganizationLinksAsync("acc_demo", CancellationToken.None);
        Assert.Single(links, item => item.OrganizationId == "org_demo"
            && item.Status == AccountOrganizationStatuses.Active);
        var audit = await fixture.Store.ListAuditEventsAsync(100, CancellationToken.None);
        Assert.Contains(audit, item => item.Action == "account.member_added" && item.TargetId == first.MemberId);
        Assert.Contains(audit, item => item.Action == "account.membership_accepted" && item.TargetId == first.MemberId);
        Assert.Contains(audit, item => item.Action == "account.role_granted" && item.TargetId == first.RoleAssignment.AssignmentId);
        Assert.Contains(audit, item => item.Action == "account.organization_linked" && item.OrganizationId == "org_demo");
    }

    [Fact]
    public async Task Provision_rejects_unverified_email_unknown_role_and_non_phase1_roles()
    {
        using var fixture = new PlatformTestFixture();
        await fixture.CreateAccountAsync();
        var service = CreateService(fixture);

        var unverified = await Assert.ThrowsAsync<HostedIdentityException>(() =>
            service.ProvisionFromClaimsAsync(
                Claims("https://idp.example/customers", "subject-1", "user@example.com") with { EmailVerified = false },
                "acc_demo",
                null,
                AccountRoles.AccountMember,
                cancellationToken: CancellationToken.None));
        Assert.Equal(HostedIdentityErrorCodes.EmailUnverified, unverified.Code);

        var platformRole = await Assert.ThrowsAsync<HostedIdentityException>(() =>
            service.ProvisionFromClaimsAsync(
                Claims("https://idp.example/customers", "subject-1", "user@example.com"),
                "acc_demo",
                null,
                PlatformRoles.PlatformOwner,
                cancellationToken: CancellationToken.None));
        Assert.Equal(HostedIdentityErrorCodes.UnknownRole, platformRole.Code);

        var accountRole = await Assert.ThrowsAsync<HostedIdentityException>(() =>
            service.ProvisionFromClaimsAsync(
                Claims("https://idp.example/customers", "subject-1", "user@example.com"),
                "acc_demo",
                null,
                "organization_owner",
                cancellationToken: CancellationToken.None));
        Assert.Equal(HostedIdentityErrorCodes.UnknownRole, accountRole.Code);
    }

    [Fact]
    public async Task Provision_handles_existing_invited_and_active_members_without_duplicates()
    {
        using var fixture = new PlatformTestFixture();
        await fixture.CreateAccountAsync();
        var service = CreateService(fixture);
        var accounts = fixture.Plane.Accounts;

        var invitedClaims = Claims("https://idp.example/customers", "subject-invited", "invited@example.com");
        var invitedUserId = HostedUserIds.Derive(invitedClaims.Issuer, invitedClaims.Subject);
        await accounts.AddMemberAsync(
            new AddAccountMemberRequest(SystemActor, "acc_demo", "amem_invited", invitedUserId),
            CancellationToken.None);

        var invitedResult = await service.ProvisionFromClaimsAsync(
            invitedClaims,
            "acc_demo",
            null,
            AccountRoles.AccountMember);
        Assert.False(invitedResult.MemberCreated);
        Assert.True(invitedResult.MembershipAccepted);
        Assert.Equal("amem_invited", invitedResult.MemberId);
        Assert.Equal(AccountMemberStatuses.Active, invitedResult.Member.Status);

        var activeClaims = Claims("https://idp.example/customers", "subject-active", "active@example.com");
        var activeUserId = HostedUserIds.Derive(activeClaims.Issuer, activeClaims.Subject);
        await accounts.AddMemberAsync(
            new AddAccountMemberRequest(SystemActor, "acc_demo", "amem_active", activeUserId),
            CancellationToken.None);
        await accounts.AcceptMembershipAsync(
            new AcceptAccountMembershipRequest(SystemActor, "acc_demo", "amem_active"),
            CancellationToken.None);

        var activeResult = await service.ProvisionFromClaimsAsync(
            activeClaims,
            "acc_demo",
            null,
            AccountRoles.AccountMember);
        Assert.False(activeResult.MemberCreated);
        Assert.False(activeResult.MembershipAccepted);
        Assert.Equal("amem_active", activeResult.MemberId);
        Assert.True(activeResult.RoleCreated);
    }

    [Fact]
    public async Task Owner_provisioning_requires_owner_consent_and_last_owner_revocation_stays_blocked()
    {
        using var fixture = new PlatformTestFixture();
        await fixture.CreateAccountAsync();
        var service = CreateService(fixture);

        var firstClaims = Claims("https://idp.example/customers", "owner-1", "owner1@example.com");
        var first = await service.ProvisionFromClaimsAsync(
            firstClaims,
            "acc_demo",
            null,
            AccountRoles.AccountOwner);
        Assert.True(first.RoleCreated);

        var lastOwner = await Assert.ThrowsAsync<PlatformConflictException>(() =>
            fixture.Plane.Accounts.RevokeRoleAsync(
                new RevokeAccountRoleRequest(SystemActor, "acc_demo", first.RoleAssignment.AssignmentId, "test"),
                CancellationToken.None));
        Assert.Equal(PlatformErrorCodes.LastOwner, lastOwner.Code);

        var secondClaims = Claims("https://idp.example/customers", "owner-2", "owner2@example.com");
        var missingConsent = await Assert.ThrowsAsync<HostedIdentityException>(() =>
            service.ProvisionFromClaimsAsync(
                secondClaims,
                "acc_demo",
                null,
                AccountRoles.AccountOwner,
                cancellationToken: CancellationToken.None));
        Assert.Equal(HostedMembershipErrorCodes.OwnerConsentRequired, missingConsent.Code);
        var membersAfterFailure = await fixture.Plane.Accounts.ListMembersAsync("acc_demo", CancellationToken.None);
        Assert.DoesNotContain(membersAfterFailure, item =>
            item.UserId == HostedUserIds.Derive(secondClaims.Issuer, secondClaims.Subject));

        var second = await service.ProvisionFromClaimsAsync(
            secondClaims,
            "acc_demo",
            null,
            AccountRoles.AccountOwner,
            ownerConsentReference: "acc_demo:owner-consent-ref",
            cancellationToken: CancellationToken.None);
        Assert.True(second.RoleCreated);
        var firstOwnerRevoke = await fixture.Plane.Accounts.RevokeRoleAsync(
            new RevokeAccountRoleRequest(SystemActor, "acc_demo", first.RoleAssignment.AssignmentId, "handover"),
            CancellationToken.None);
        Assert.NotNull(firstOwnerRevoke.RevokedAt);
        var secondOwnerRevoke = await Assert.ThrowsAsync<PlatformConflictException>(() =>
            fixture.Plane.Accounts.RevokeRoleAsync(
                new RevokeAccountRoleRequest(SystemActor, "acc_demo", second.RoleAssignment.AssignmentId, "test"),
                CancellationToken.None));
        Assert.Equal(PlatformErrorCodes.LastOwner, secondOwnerRevoke.Code);
    }

    [Fact]
    public async Task Invitations_are_idempotent_authorized_and_owner_invites_need_owner_and_consent()
    {
        using var fixture = new PlatformTestFixture();
        await fixture.CreateAccountAsync();
        var service = CreateService(fixture);
        await GrantOwnerAsync(fixture, "acc_demo", "amem_owner");
        await AddActiveMemberWithRoleAsync(fixture, "acc_demo", "amem_admin", "user_admin", AccountRoles.AccountAdmin);

        var ownerInviteMissingConsent = await Assert.ThrowsAsync<HostedIdentityException>(() =>
            service.CreateInvitationAsync(
                new CreateHostedInvitationRequest
                {
                    AccountId = "acc_demo",
                    Email = "next-owner@example.com",
                    Role = AccountRoles.AccountOwner,
                    InvitedByMemberId = "amem_owner",
                },
                CancellationToken.None));
        Assert.Equal(HostedMembershipErrorCodes.OwnerConsentRequired, ownerInviteMissingConsent.Code);

        var adminOwnerInvite = await Assert.ThrowsAsync<HostedIdentityException>(() =>
            service.CreateInvitationAsync(
                new CreateHostedInvitationRequest
                {
                    AccountId = "acc_demo",
                    Email = "next-owner@example.com",
                    Role = AccountRoles.AccountOwner,
                    InvitedByMemberId = "amem_admin",
                    ConsentReference = "acc_demo:owner-consent-ref",
                },
                CancellationToken.None));
        Assert.Equal(HostedMembershipErrorCodes.MembershipNotAuthorized, adminOwnerInvite.Code);

        var ownerInvite = await service.CreateInvitationAsync(
            new CreateHostedInvitationRequest
            {
                AccountId = "acc_demo",
                Email = "Next-Owner@Example.com",
                Role = AccountRoles.AccountOwner,
                InvitedByMemberId = "amem_owner",
                ConsentReference = "acc_demo:owner-consent-ref",
            },
            CancellationToken.None);
        Assert.True(ownerInvite.Created);
        Assert.NotNull(ownerInvite.Token);
        Assert.Equal("next-owner@example.com", ownerInvite.Invitation.Email);

        var duplicate = await service.CreateInvitationAsync(
            new CreateHostedInvitationRequest
            {
                AccountId = "acc_demo",
                Email = "next-owner@example.com",
                Role = AccountRoles.AccountOwner,
                InvitedByMemberId = "amem_owner",
                ConsentReference = "acc_demo:owner-consent-ref",
            },
            CancellationToken.None);
        Assert.False(duplicate.Created);
        Assert.Null(duplicate.Token);
        Assert.Equal(ownerInvite.Invitation.InvitationId, duplicate.Invitation.InvitationId);
        var invitations = await service.ListInvitationsAsync("acc_demo", CancellationToken.None);
        Assert.Single(invitations);

        var memberInvite = await service.CreateInvitationAsync(
            new CreateHostedInvitationRequest
            {
                AccountId = "acc_demo",
                OrganizationId = "org_demo",
                Email = "member@example.com",
                Role = AccountRoles.AccountMember,
                InvitedByMemberId = "amem_admin",
            },
            CancellationToken.None);
        Assert.True(memberInvite.Created);
    }

    [Fact]
    public async Task Invitation_acceptance_provisions_unknown_user_and_rejects_replay()
    {
        using var fixture = new PlatformTestFixture();
        await fixture.CreateAccountAsync();
        var service = CreateService(fixture);
        await GrantOwnerAsync(fixture, "acc_demo", "amem_owner");

        var created = await service.CreateInvitationAsync(
            new CreateHostedInvitationRequest
            {
                AccountId = "acc_demo",
                OrganizationId = "org_demo",
                Email = "new-member@example.com",
                Role = AccountRoles.AccountMember,
                InvitedByMemberId = "amem_owner",
            },
            CancellationToken.None);
        var claims = Claims("https://idp.example/customers", "invitee-1", "new-member@example.com");

        var accepted = await service.AcceptInvitationAsync(created.Token!, claims, CancellationToken.None);

        Assert.True(accepted.MemberCreated);
        Assert.True(accepted.MembershipAccepted);
        Assert.True(accepted.RoleCreated);
        Assert.True(accepted.OrganizationLinked);
        Assert.Equal(created.Invitation.InvitationId, accepted.InvitationId);
        var invitation = await service.GetInvitationAsync(created.Invitation.InvitationId, CancellationToken.None);
        Assert.NotNull(invitation);
        Assert.Equal(HostedInvitationStatuses.Accepted, invitation!.Status);
        Assert.Equal(accepted.UserId, invitation.AcceptedByUserId);

        var replay = await Assert.ThrowsAsync<HostedIdentityException>(() =>
            service.AcceptInvitationAsync(created.Token!, claims, CancellationToken.None));
        Assert.Equal(HostedIdentityErrorCodes.InvitationInvalid, replay.Code);

        var memberships = await service.ListForUserAsync(accepted.UserId, CancellationToken.None);
        var membership = Assert.Single(memberships);
        Assert.Equal("acc_demo", membership.AccountId);
        Assert.Equal("Demo Account", membership.AccountDisplayName);
        Assert.Equal(new[] { AccountRoles.AccountMember }, membership.Roles);
        var organization = Assert.Single(membership.Organizations);
        Assert.Equal("org_demo", organization.OrganizationId);
        Assert.True(organization.IsActive);
        Assert.Empty(organization.Roles);
    }

    [Fact]
    public async Task Invitation_acceptance_reuses_existing_active_member_without_duplicates()
    {
        using var fixture = new PlatformTestFixture();
        await fixture.CreateAccountAsync();
        var service = CreateService(fixture);
        await GrantOwnerAsync(fixture, "acc_demo", "amem_owner");
        var claims = Claims("https://idp.example/customers", "existing-subject", "existing@example.com");
        var userId = HostedUserIds.Derive(claims.Issuer, claims.Subject);
        await fixture.Plane.Accounts.AddMemberAsync(
            new AddAccountMemberRequest(SystemActor, "acc_demo", "amem_existing", userId),
            CancellationToken.None);
        await fixture.Plane.Accounts.AcceptMembershipAsync(
            new AcceptAccountMembershipRequest(SystemActor, "acc_demo", "amem_existing"),
            CancellationToken.None);

        var created = await service.CreateInvitationAsync(
            new CreateHostedInvitationRequest
            {
                AccountId = "acc_demo",
                Email = "existing@example.com",
                Role = AccountRoles.AccountBilling,
                InvitedByMemberId = "amem_owner",
            },
            CancellationToken.None);

        var accepted = await service.AcceptInvitationAsync(created.Token!, claims, CancellationToken.None);

        Assert.False(accepted.MemberCreated);
        Assert.False(accepted.MembershipAccepted);
        Assert.True(accepted.RoleCreated);
        Assert.Equal("amem_existing", accepted.MemberId);
        var members = await fixture.Plane.Accounts.ListMembersAsync("acc_demo", CancellationToken.None);
        Assert.Single(members, item => item.UserId == userId);
    }

    [Fact]
    public async Task Invitation_acceptance_rejects_email_mismatch_unverified_email_and_expiry()
    {
        using var fixture = new PlatformTestFixture();
        await fixture.CreateAccountAsync();
        var service = CreateService(fixture);
        await GrantOwnerAsync(fixture, "acc_demo", "amem_owner");

        var created = await service.CreateInvitationAsync(
            new CreateHostedInvitationRequest
            {
                AccountId = "acc_demo",
                Email = "invited@example.com",
                Role = AccountRoles.AccountMember,
                InvitedByMemberId = "amem_owner",
            },
            CancellationToken.None);

        var mismatch = await Assert.ThrowsAsync<HostedIdentityException>(() =>
            service.AcceptInvitationAsync(
                created.Token!,
                Claims("https://idp.example/customers", "subject-1", "other@example.com"),
                CancellationToken.None));
        Assert.Equal(HostedIdentityErrorCodes.InvitationEmailMismatch, mismatch.Code);

        var unverified = await Assert.ThrowsAsync<HostedIdentityException>(() =>
            service.AcceptInvitationAsync(
                created.Token!,
                Claims("https://idp.example/customers", "subject-1", "invited@example.com") with { EmailVerified = false },
                CancellationToken.None));
        Assert.Equal(HostedIdentityErrorCodes.EmailUnverified, unverified.Code);

        fixture.Clock.Advance(TimeSpan.FromDays(8));
        var expired = await Assert.ThrowsAsync<HostedIdentityException>(() =>
            service.AcceptInvitationAsync(
                created.Token!,
                Claims("https://idp.example/customers", "subject-1", "invited@example.com"),
                CancellationToken.None));
        Assert.Equal(HostedIdentityErrorCodes.InvitationExpired, expired.Code);
        var record = await service.GetInvitationAsync(created.Invitation.InvitationId, CancellationToken.None);
        Assert.NotNull(record);
        Assert.Equal(HostedInvitationStatuses.Expired, record!.Status);
    }

    [Fact]
    public async Task Invitation_revocation_requires_owner_or_admin_and_blocks_acceptance()
    {
        using var fixture = new PlatformTestFixture();
        await fixture.CreateAccountAsync();
        var service = CreateService(fixture);
        await GrantOwnerAsync(fixture, "acc_demo", "amem_owner");
        await AddActiveMemberWithRoleAsync(fixture, "acc_demo", "amem_member", "user_member", AccountRoles.AccountMember);

        var created = await service.CreateInvitationAsync(
            new CreateHostedInvitationRequest
            {
                AccountId = "acc_demo",
                Email = "invited@example.com",
                Role = AccountRoles.AccountMember,
                InvitedByMemberId = "amem_owner",
            },
            CancellationToken.None);

        var unauthorized = await Assert.ThrowsAsync<HostedIdentityException>(() =>
            service.RevokeInvitationAsync(created.Invitation.InvitationId, "amem_member", CancellationToken.None));
        Assert.Equal(HostedMembershipErrorCodes.MembershipNotAuthorized, unauthorized.Code);

        var revoked = await service.RevokeInvitationAsync(
            created.Invitation.InvitationId,
            "amem_owner",
            CancellationToken.None);
        Assert.Equal(HostedInvitationStatuses.Revoked, revoked.Status);
        Assert.Equal("amem_owner", revoked.RevokedByMemberId);
        Assert.NotNull(revoked.RevokedAt);

        var accept = await Assert.ThrowsAsync<HostedIdentityException>(() =>
            service.AcceptInvitationAsync(
                created.Token!,
                Claims("https://idp.example/customers", "subject-1", "invited@example.com"),
                CancellationToken.None));
        Assert.Equal(HostedIdentityErrorCodes.InvitationInvalid, accept.Code);
    }

    private static HostedMembershipService CreateService(PlatformTestFixture fixture) =>
        new(fixture.Plane.Accounts, fixture.Clock);

    private static HostedUserClaims Claims(string issuer, string subject, string email) =>
        new(issuer, subject, email, EmailVerified: true, DisplayName: "Hosted User");

    private static async Task GrantOwnerAsync(PlatformTestFixture fixture, string accountId, string memberId)
    {
        await fixture.Plane.Accounts.GrantRoleAsync(
            new GrantAccountRoleRequest(SystemActor, accountId, memberId, AccountRoles.AccountOwner),
            CancellationToken.None);
    }

    private static async Task AddActiveMemberWithRoleAsync(
        PlatformTestFixture fixture,
        string accountId,
        string memberId,
        string userId,
        string role)
    {
        await fixture.Plane.Accounts.AddMemberAsync(
            new AddAccountMemberRequest(SystemActor, accountId, memberId, userId),
            CancellationToken.None);
        await fixture.Plane.Accounts.AcceptMembershipAsync(
            new AcceptAccountMembershipRequest(SystemActor, accountId, memberId),
            CancellationToken.None);
        await fixture.Plane.Accounts.GrantRoleAsync(
            new GrantAccountRoleRequest(SystemActor, accountId, memberId, role),
            CancellationToken.None);
    }
}
