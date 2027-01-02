using CronusFlow.Identity;
using CronusFlow.Platform;

namespace CronusFlow.Tests;

public sealed class HostedSupportSessionTests
{
    private static async Task<PlatformTestFixture> CreateFixtureWithAccountAsync(
        string grantId = "sup_1",
        string scope = SupportAccessScopes.OrganizationRead,
        DateTimeOffset? grantExpiry = null)
    {
        var fixture = new PlatformTestFixture();
        try
        {
            await fixture.CreateAccountAsync();
            await fixture.Admin.LinkOrganizationAsync(
                new LinkOrganizationRequest(
                    PlatformTestFixture.PlatformOperator("op_owner"),
                    "acc_demo",
                    "org_demo",
                    AccountOrganizationRelationships.Primary),
                CancellationToken.None);
            await fixture.Admin.BootstrapOperatorAsync(
                new BootstrapOperatorRequest(
                    "op_admin",
                    "https://idp.example/operators",
                    "admin-subject",
                    "Admin Operator",
                    "admin@example.com",
                    "op_owner"),
                CancellationToken.None);
            var requested = await fixture.Plane.Support.RequestAsync(
                new RequestSupportAccessRequest(
                    PlatformTestFixture.PlatformOperator("op_owner"),
                    grantId,
                    "acc_demo",
                    scope is SupportAccessScopes.OrganizationRead or SupportAccessScopes.OrganizationWrite
                        ? "org_demo"
                        : null,
                    scope,
                    "Investigate support case 42",
                    ExpiresAt: grantExpiry),
                CancellationToken.None);
            Assert.Equal(SupportAccessGrantStatuses.Requested, requested.Status);
            return fixture;
        }
        catch
        {
            fixture.Dispose();
            throw;
        }
    }

    private static async Task<SupportAccessGrantRecord> ApproveAndActivateAsync(
        PlatformTestFixture fixture,
        string grantId,
        DateTimeOffset expiresAt)
    {
        var approved = await fixture.Plane.Support.ApproveAsync(
            new SupportAccessActionRequest(
                PlatformTestFixture.PlatformOperator("op_admin"),
                grantId,
                "Approved for support case"),
            CancellationToken.None);
        Assert.Equal(SupportAccessGrantStatuses.Approved, approved.Status);
        var activated = await fixture.Plane.Support.ActivateAsync(
            new ActivateSupportAccessRequest(
                PlatformActor.System("support-runner"),
                grantId,
                expiresAt),
            CancellationToken.None);
        Assert.Equal(SupportAccessGrantStatuses.Active, activated.Status);
        return activated;
    }

    [Fact]
    public async Task Issue_requires_active_grant_and_audits_session_binding()
    {
        using var fixture = await CreateFixtureWithAccountAsync();
        var service = new HostedSupportSessionService(fixture.Store, fixture.Store, fixture.Clock);

        var notActive = await Assert.ThrowsAsync<HostedIdentityException>(() =>
            service.IssueAsync("op_owner", "sup_1"));
        Assert.Equal(HostedIdentityErrorCodes.SupportGrantInvalid, notActive.Code);

        var expiry = fixture.Clock.UtcNow.AddHours(2);
        await fixture.Plane.Support.ApproveAsync(
            new SupportAccessActionRequest(
                PlatformTestFixture.PlatformOperator("op_admin"),
                "sup_1"),
            CancellationToken.None);
        var notActivated = await Assert.ThrowsAsync<HostedIdentityException>(() =>
            service.IssueAsync("op_owner", "sup_1"));
        Assert.Equal(HostedIdentityErrorCodes.SupportGrantInvalid, notActivated.Code);

        await fixture.Plane.Support.ActivateAsync(
            new ActivateSupportAccessRequest(
                PlatformActor.System("support-runner"),
                "sup_1",
                expiry),
            CancellationToken.None);

        var issued = await service.IssueAsync("op_owner", "sup_1");
        Assert.StartsWith("cf_sup_", issued.Token);
        Assert.Equal("sup_1", issued.Session.GrantId);
        Assert.Equal("op_owner", issued.Session.OperatorId);
        Assert.Equal("acc_demo", issued.Session.AccountId);
        Assert.Equal("org_demo", issued.Session.OrganizationId);
        Assert.Equal(SupportAccessScopes.OrganizationRead, issued.Session.Scope);
        Assert.Equal("Investigate support case 42", issued.Session.Reason);
        Assert.True(issued.Session.ExpiresAt <= expiry);
        Assert.True(issued.Session.ExpiresAt <= fixture.Clock.UtcNow.AddHours(1));

        var validated = await service.ValidateAsync(issued.Token);
        Assert.Equal(issued.Session.SupportSessionId, validated.SupportSessionId);

        var principal = service.ToPrincipal(validated);
        Assert.Equal(HostedPrincipalTypes.SupportSession, principal.PrincipalType);
        Assert.Empty(principal.AccountRoles);
        Assert.Empty(principal.OrganizationRoles);
        Assert.Equal("sup_1", principal.SupportGrantId);
        Assert.Equal(new[] { "organization_read" }, principal.Scopes);

        var context = await service.ResolveTenantContextAsync(issued.Token, "req_support_1", "job_1");
        Assert.Equal("acc_demo", context.AccountId);
        Assert.Equal("org_demo", context.OrganizationId);
        Assert.Equal("op_owner", context.PrincipalId);
        Assert.Equal(HostedPrincipalTypes.SupportSession, context.PrincipalType);
        Assert.Null(context.AccountMemberId);
        Assert.Equal("req_support_1", context.RequestId);
        Assert.Equal("job_1", context.JobId);
        Assert.Equal("sup_1", context.SupportGrantId);

        var crossOrg = await Assert.ThrowsAsync<HostedIdentityException>(() =>
            service.ValidateForOrganizationAsync(issued.Token, "acc_demo", "org_other"));
        Assert.Equal(HostedIdentityErrorCodes.CrossTenantDenied, crossOrg.Code);
        var crossAccount = await Assert.ThrowsAsync<HostedIdentityException>(() =>
            service.ValidateForOrganizationAsync(issued.Token, "acc_other", "org_demo"));
        Assert.Equal(HostedIdentityErrorCodes.CrossTenantDenied, crossAccount.Code);

        var audit = await fixture.Store.ListAuditEventsAsync(100, CancellationToken.None);
        var issuedAudit = Assert.Single(
            audit,
            item => item.Action == "support_session.issued"
                && item.TargetId == issued.Session.SupportSessionId);
        Assert.Equal(PlatformActorTypes.PlatformOperator, issuedAudit.ActorType);
        Assert.Equal("op_owner", issuedAudit.ActorId);
        Assert.Equal("acc_demo", issuedAudit.AccountId);
        Assert.Equal("org_demo", issuedAudit.OrganizationId);
        Assert.Equal("Investigate support case 42", issuedAudit.Reason);
        Assert.Equal(PlatformAuditOutcomes.Succeeded, issuedAudit.Outcome);

        var revoked = await service.RevokeAsync(issued.Session.SupportSessionId, "op_admin");
        Assert.NotNull(revoked.RevokedAt);
        var afterRevoke = await Assert.ThrowsAsync<HostedIdentityException>(() =>
            service.ValidateAsync(issued.Token));
        Assert.Equal(HostedIdentityErrorCodes.SupportSessionRevoked, afterRevoke.Code);
        Assert.Contains(
            await fixture.Store.ListAuditEventsAsync(100, CancellationToken.None),
            item => item.Action == "support_session.revoked"
                && item.TargetId == issued.Session.SupportSessionId
                && item.ActorId == "op_admin");
    }

    [Fact]
    public async Task Grant_revocation_is_immediate_for_issued_support_sessions()
    {
        using var fixture = await CreateFixtureWithAccountAsync();
        await ApproveAndActivateAsync(fixture, "sup_1", fixture.Clock.UtcNow.AddHours(2));
        var service = new HostedSupportSessionService(fixture.Store, fixture.Store, fixture.Clock);
        var issued = await service.IssueAsync("op_owner", "sup_1");
        Assert.Equal(issued.Session.SupportSessionId, (await service.ValidateAsync(issued.Token)).SupportSessionId);

        var revokedGrant = await fixture.Plane.Support.RevokeAsync(
            new SupportAccessActionRequest(
                PlatformTestFixture.PlatformOperator("op_owner"),
                "sup_1",
                "Customer ended support"),
            CancellationToken.None);
        Assert.Equal(SupportAccessGrantStatuses.Revoked, revokedGrant.Status);

        var denied = await Assert.ThrowsAsync<HostedIdentityException>(() =>
            service.ValidateAsync(issued.Token));
        Assert.Equal(HostedIdentityErrorCodes.SupportSessionRevoked, denied.Code);

        var deniedContext = await Assert.ThrowsAsync<HostedIdentityException>(() =>
            service.ResolveTenantContextAsync(issued.Token, "req_after_grant_revoke"));
        Assert.Equal(HostedIdentityErrorCodes.SupportSessionRevoked, deniedContext.Code);
    }

    [Fact]
    public async Task Support_session_and_grant_expiry_are_immediate()
    {
        using var fixture = await CreateFixtureWithAccountAsync();
        await ApproveAndActivateAsync(fixture, "sup_1", fixture.Clock.UtcNow.AddMinutes(90));
        var service = new HostedSupportSessionService(fixture.Store, fixture.Store, fixture.Clock);
        var issued = await service.IssueAsync("op_owner", "sup_1");
        Assert.NotNull(await service.ValidateAsync(issued.Token));

        fixture.Clock.Advance(TimeSpan.FromMinutes(91));
        var expired = await Assert.ThrowsAsync<HostedIdentityException>(() =>
            service.ValidateAsync(issued.Token));
        Assert.Equal(HostedIdentityErrorCodes.SupportSessionExpired, expired.Code);

        var expiredContext = await Assert.ThrowsAsync<HostedIdentityException>(() =>
            service.ResolveTenantContextAsync(issued.Token, "req_after_expiry"));
        Assert.Equal(HostedIdentityErrorCodes.SupportSessionExpired, expiredContext.Code);
    }

    [Fact]
    public async Task Inactive_or_unknown_operator_and_unknown_tokens_are_denied()
    {
        using var fixture = await CreateFixtureWithAccountAsync();
        await ApproveAndActivateAsync(fixture, "sup_1", fixture.Clock.UtcNow.AddHours(2));
        var service = new HostedSupportSessionService(fixture.Store, fixture.Store, fixture.Clock);

        var missingOperator = await Assert.ThrowsAsync<HostedIdentityException>(() =>
            service.IssueAsync("op_missing", "sup_1"));
        Assert.Equal(HostedIdentityErrorCodes.SupportGrantInvalid, missingOperator.Code);

        var missingToken = await Assert.ThrowsAsync<HostedIdentityException>(() =>
            service.ValidateAsync("cf_sup_not_a_real_token"));
        Assert.Equal(HostedIdentityErrorCodes.SupportGrantInvalid, missingToken.Code);
        Assert.Equal(401, missingToken.StatusCode);

        var missingRevoke = await Assert.ThrowsAsync<HostedIdentityException>(() =>
            service.RevokeByTokenAsync("cf_sup_not_a_real_token", "op_owner"));
        Assert.Equal(HostedIdentityErrorCodes.SupportGrantInvalid, missingRevoke.Code);

        var blankResolve = await service.ResolveTenantContextAsync(
            (await service.IssueAsync("op_owner", "sup_1")).Token,
            requestId: null);
        Assert.StartsWith("req_", blankResolve.RequestId);
    }
}
