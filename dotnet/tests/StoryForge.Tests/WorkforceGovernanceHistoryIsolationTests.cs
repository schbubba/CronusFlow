using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using StoryForge.App.Audit;
using StoryForge.App.Security;
using StoryForge.App.Web.Settings;
using StoryForge.App.Workforce;
using StoryForge.Conductor.Projects;
using StoryForge.Core.Organizations;
using StoryForge.Core.Users;
using StoryForge.Data;
using StoryForge.Organization;
using StoryForge.Organization.Data;
using StoryForge.Workforce;
using StoryForge.Workforce.Data;

namespace StoryForge.Tests;

[Collection("EfCorePersistenceSequential")]
public sealed class WorkforceGovernanceHistoryIsolationTests
{
    private static readonly DateTimeOffset Now =
        new(2026, 12, 30, 10, 0, 0, TimeSpan.Zero);

    private static async Task MigrateAsync(
        string dataDirectory,
        bool organization,
        bool workforce)
    {
        var descriptors = new List<StoryForgeModuleDatabaseDescriptor>();
        if (organization)
        {
            descriptors.Add(OrganizationModuleDatabase.CreateDescriptor());
        }

        if (workforce)
        {
            descriptors.Add(WorkforceModuleDatabase.CreateDescriptor());
        }

        var coordinator = new StoryForgeMigrationCoordinator(
            new StoryForgeDataOptions(StoryForgeDataProvider.Sqlite, dataDirectory));
        await coordinator.MigrateAsync(descriptors, CancellationToken.None)
            .ConfigureAwait(false);
    }

    private static ServiceProvider BuildWorkforceProvider(string dataDirectory)
    {
        var services = new ServiceCollection();
        services.AddWorkforceData(Path.Combine(
            dataDirectory,
            WorkforceModuleDatabase.DatabaseFileName));
        return services.BuildServiceProvider();
    }

    private static async Task<JobVersionDetail> CreateJobAsync(
        WorkforceFixture wf,
        string organizationId,
        string code,
        DateOnly effectiveFrom)
    {
        var definition = await wf.Jobs.CreateDefinitionAsync(
            new JobDefinitionCreate(organizationId, code, null, "user_owner"),
            CancellationToken.None);
        var version = await wf.Jobs.CreateVersionAsync(
            new JobVersionCreate(
                organizationId,
                definition.Record.JobDefinitionId,
                1,
                "Analyst",
                null,
                "Analyst role",
                null,
                effectiveFrom,
                null,
                ["Analyse data"],
                "user_owner"),
            CancellationToken.None);
        var published = await wf.Jobs.PublishVersionAsync(
            new JobVersionPublish(
                organizationId,
                version.Record.Version.JobVersionId,
                version.Record.Version.RowVersion,
                "user_owner"),
            CancellationToken.None);
        return published.Record;
    }

    private static async Task<HumanMemberRecord> CreateMemberAsync(
        WorkforceFixture wf,
        string organizationId,
        string givenName)
    {
        var result = await wf.Members.CreateMemberAsync(
            new HumanMemberCreate(
                organizationId,
                givenName,
                "Tester",
                null,
                EngagementTypes.Employee,
                new DateOnly(2026, 1, 1),
                null,
                null,
                "user_owner"),
            CancellationToken.None);
        return result.Record;
    }

    private static async Task<PositionRecord> CreatePositionAsync(
        WorkforceFixture wf,
        string organizationId,
        string unitId,
        JobVersionDetail job,
        string code)
    {
        var result = await wf.Positions.CreatePositionAsync(
            new PositionCreate(
                organizationId,
                unitId,
                job.Version.JobDefinitionId,
                job.Version.JobVersionId,
                code,
                null,
                null,
                1,
                null,
                PositionStatuses.Active,
                new DateOnly(2026, 1, 1),
                null,
                null,
                null,
                "user_owner"),
            CancellationToken.None);
        return result.Record;
    }

    [Fact]
    public async Task At_date_reconstruction_tracks_mid_period_transfers_and_manager_changes()
    {
        using var database = new SqliteTestDatabase("storyforge-history-at-date");
        await MigrateAsync(database.DataDirectory, organization: false, workforce: true);
        await using var provider = BuildWorkforceProvider(database.DataDirectory);
        using var scope = provider.CreateScope();
        var wf = new WorkforceFixture(scope.ServiceProvider);
        const string org = "org_alpha";
        wf.Units.Add("unit_a", org, "active");
        wf.Units.Add("unit_b", org, "active");
        var job = await CreateJobAsync(wf, org, "analyst", new DateOnly(2026, 1, 1));
        var ada = await CreateMemberAsync(wf, org, "Ada");
        var bob = await CreateMemberAsync(wf, org, "Bob");
        var carol = await CreateMemberAsync(wf, org, "Carol");
        var worker = await CreatePositionAsync(wf, org, "unit_a", job, "WORKER");
        var worker2 = await CreatePositionAsync(wf, org, "unit_b", job, "WORKER-2");
        var manager1 = await CreatePositionAsync(wf, org, "unit_a", job, "MANAGER-1");
        var manager2 = await CreatePositionAsync(wf, org, "unit_a", job, "MANAGER-2");
        var manager3 = await CreatePositionAsync(wf, org, "unit_b", job, "MANAGER-3");
        _ = bob;
        _ = carol;

        var firstLine = await wf.Positions.AddReportingRelationshipAsync(
            new PositionReportingCreate(
                org,
                worker.PositionId,
                manager1.PositionId,
                PositionReportingRelationshipTypes.Administrative,
                new DateOnly(2026, 1, 1),
                null,
                "user_owner"),
            CancellationToken.None);
        await wf.Positions.AddReportingRelationshipAsync(
            new PositionReportingCreate(
                org,
                worker2.PositionId,
                manager3.PositionId,
                PositionReportingRelationshipTypes.Administrative,
                new DateOnly(2026, 1, 1),
                null,
                "user_owner"),
            CancellationToken.None);
        await wf.Positions.EndReportingRelationshipAsync(
            new PositionReportingEnd(
                org,
                firstLine.Record.PositionReportingId,
                new DateOnly(2026, 4, 1),
                1,
                "user_owner"),
            CancellationToken.None);
        await wf.Positions.AddReportingRelationshipAsync(
            new PositionReportingCreate(
                org,
                worker.PositionId,
                manager2.PositionId,
                PositionReportingRelationshipTypes.Administrative,
                new DateOnly(2026, 4, 1),
                new DateOnly(2026, 5, 1),
                "user_owner"),
            CancellationToken.None);

        var firstAssignment = await wf.Assignments.CreateAssignmentAsync(
            new PositionAssignmentCreate(
                org,
                worker.PositionId,
                ReportingHolderKinds.Human,
                ada.MemberId,
                null,
                PositionAssignmentTypes.Primary,
                new DateOnly(2026, 1, 1),
                null,
                null,
                "user_owner"),
            CancellationToken.None);
        await wf.Assignments.EndAssignmentAsync(
            new PositionAssignmentEnd(
                org,
                firstAssignment.Record.AssignmentId,
                new DateOnly(2026, 5, 1),
                1,
                "user_owner"),
            CancellationToken.None);
        await wf.Assignments.CreateAssignmentAsync(
            new PositionAssignmentCreate(
                org,
                worker2.PositionId,
                ReportingHolderKinds.Human,
                ada.MemberId,
                null,
                PositionAssignmentTypes.Primary,
                new DateOnly(2026, 5, 1),
                null,
                null,
                "user_owner"),
            CancellationToken.None);

        async Task<string?> ResolveManagerAsync(DateOnly date)
        {
            var resolution = await wf.Reporting.ResolveEffectiveReportingAsync(
                org,
                ReportingHolderKinds.Human,
                ada.MemberId,
                null,
                date,
                CancellationToken.None);
            return resolution?.ManagerPositionId;
        }

        Assert.Equal(manager1.PositionId, await ResolveManagerAsync(new DateOnly(2026, 2, 15)));
        Assert.Equal(manager2.PositionId, await ResolveManagerAsync(new DateOnly(2026, 4, 15)));
        Assert.Equal(manager3.PositionId, await ResolveManagerAsync(new DateOnly(2026, 6, 1)));
        Assert.Null(await wf.Reporting.ResolveEffectiveReportingAsync(
            org,
            ReportingHolderKinds.Human,
            ada.MemberId,
            null,
            new DateOnly(2025, 12, 31),
            CancellationToken.None));

        var marchVacancies = await wf.Assignments.ListVacanciesAsync(
            org,
            new DateOnly(2026, 3, 15),
            CancellationToken.None);
        var workerMarch = Assert.Single(
            marchVacancies,
            item => item.PositionId == worker.PositionId);
        var worker2March = Assert.Single(
            marchVacancies,
            item => item.PositionId == worker2.PositionId);
        Assert.False(workerMarch.Vacant);
        Assert.True(worker2March.Vacant);

        var juneVacancies = await wf.Assignments.ListVacanciesAsync(
            org,
            new DateOnly(2026, 6, 1),
            CancellationToken.None);
        Assert.True(Assert.Single(
            juneVacancies,
            item => item.PositionId == worker.PositionId).Vacant);
        Assert.False(Assert.Single(
            juneVacancies,
            item => item.PositionId == worker2.PositionId).Vacant);

        var history = await wf.Assignments.ListAssignmentsAsync(
            org,
            worker.PositionId,
            includeEnded: true,
            CancellationToken.None);
        var ended = Assert.Single(history);
        Assert.Equal(PositionAssignmentStatuses.Ended, ended.Status);
        Assert.Equal(new DateOnly(2026, 5, 1), ended.EndDate);
        var transferred = Assert.Single(
            await wf.Assignments.ListAssignmentsAsync(
                org,
                worker2.PositionId,
                includeEnded: true,
                CancellationToken.None));
        Assert.Equal(new DateOnly(2026, 5, 1), transferred.StartDate);
    }

    [Fact]
    public async Task Cross_organization_commands_and_queries_are_rejected_or_hidden()
    {
        using var database = new SqliteTestDatabase("storyforge-cross-org-workforce");
        await MigrateAsync(database.DataDirectory, organization: true, workforce: true);
        await using var provider = BuildWorkforceProvider(database.DataDirectory);
        using var scope = provider.CreateScope();
        var wf = new WorkforceFixture(scope.ServiceProvider);
        const string org = "org_alpha";
        const string other = "org_beta";
        wf.Units.Add("unit_a", org, "active");
        wf.Units.Add("unit_b", other, "active");
        var job = await CreateJobAsync(wf, org, "analyst", new DateOnly(2026, 1, 1));
        var ada = await CreateMemberAsync(wf, org, "Ada");
        var foreignMember = await CreateMemberAsync(wf, other, "Eve");
        var position = await CreatePositionAsync(wf, org, "unit_a", job, "POS-1");

        var foreignUnit = await Assert.ThrowsAsync<WorkforceValidationException>(() =>
            wf.Positions.CreatePositionAsync(
                new PositionCreate(
                    org,
                    "unit_b",
                    job.Version.JobDefinitionId,
                    job.Version.JobVersionId,
                    "POS-BAD",
                    null,
                    null,
                    1,
                    null,
                    PositionStatuses.Active,
                    new DateOnly(2026, 1, 1),
                    null,
                    null,
                    null,
                    "user_owner"),
                CancellationToken.None));
        Assert.Equal(WorkforceErrorCodes.PositionUnitInvalid, foreignUnit.Code);

        var foreignHolder = await Assert.ThrowsAsync<WorkforceValidationException>(() =>
            wf.Assignments.CreateAssignmentAsync(
                new PositionAssignmentCreate(
                    org,
                    position.PositionId,
                    ReportingHolderKinds.Human,
                    foreignMember.MemberId,
                    null,
                    PositionAssignmentTypes.Primary,
                    new DateOnly(2026, 1, 1),
                    null,
                    null,
                    "user_owner"),
                CancellationToken.None));
        Assert.Equal(WorkforceErrorCodes.AssignmentHolderInvalid, foreignHolder.Code);

        var foreignManager = await Assert.ThrowsAsync<WorkforceValidationException>(() =>
            wf.Reporting.CreateReportingLineAsync(
                new MemberReportingLineCreate(
                    org,
                    ReportingHolderKinds.Human,
                    ada.MemberId,
                    null,
                    ReportingManagerKinds.Human,
                    foreignMember.MemberId,
                    null,
                    null,
                    ReportingLineRelationshipTypes.Administrative,
                    new DateOnly(2026, 1, 1),
                    null,
                    null,
                    "user_owner"),
                CancellationToken.None));
        Assert.Equal(WorkforceErrorCodes.AssignmentHolderInvalid, foreignManager.Code);

        // Queries never return rows owned by another organization.
        Assert.Null(await wf.Members.GetMemberAsync(
            org,
            foreignMember.MemberId,
            CancellationToken.None));
        Assert.Empty(await wf.Assignments.ListAssignmentsAsync(
            org,
            position.PositionId,
            includeEnded: true,
            CancellationToken.None));
        Assert.Null(await wf.Reporting.ResolveEffectiveReportingAsync(
            org,
            ReportingHolderKinds.Human,
            foreignMember.MemberId,
            null,
            new DateOnly(2026, 1, 1),
            CancellationToken.None));
        Assert.Empty(await wf.Positions.ListPositionsAsync(
            other,
            includeClosed: true,
            null,
            null,
            CancellationToken.None));

        // Organization governance rejects holders and units outside its tenant.
        var orgPath = Path.Combine(
            database.DataDirectory,
            OrganizationModuleDatabase.DatabaseFileName);
        await SeedOrganizationAsync(orgPath, org);
        await SeedOrganizationAsync(orgPath, other);
        using var orgContext = OrganizationModuleDatabase.CreateDbContext(orgPath);
        orgContext.UseScope(DataScope.ForOrganization(org));
        var governance = new OrganizationGovernanceService(
            new OrganizationGovernanceRepository(orgContext),
            new StaticWorkforceDirectory(
                members: [(org, ada.MemberId)],
                agents: [],
                positions: [(org, position.PositionId)]),
            new FixedClock(Now));
        var role = await governance.CreateRoleAsync(
            new OrganizationalRoleCreate(
                org,
                "manager",
                "Manager",
                null,
                GovernanceScopeKinds.Organization,
                null,
                null,
                "user_owner"),
            CancellationToken.None);
        var foreignHolderRole = await Assert.ThrowsAsync<OrganizationValidationException>(
            () => governance.CreateRoleAssignmentAsync(
                new OrganizationalRoleAssignmentCreate(
                    org,
                    role.Record.OrgRoleId,
                    GovernanceHolderKinds.Human,
                    foreignMember.MemberId,
                    null,
                    GovernanceScopeKinds.Organization,
                    null,
                    new DateOnly(2026, 1, 1),
                    null,
                    "user_owner"),
                CancellationToken.None));
        Assert.Equal(
            GovernanceErrorCodes.HolderNotFound,
            foreignHolderRole.Code);
        var foreignAuthority = await governance.CreateAuthorityAsync(
            new ApprovalAuthorityCreate(
                org,
                "purchase.approve",
                "Purchase",
                null,
                "business-action",
                true,
                false,
                "user_owner"),
            CancellationToken.None);
        await governance.CreateRoleAsync(
            new OrganizationalRoleCreate(
                org,
                "branch",
                "Branch",
                null,
                GovernanceScopeKinds.Unit,
                null,
                null,
                "user_owner"),
            CancellationToken.None);
        var check = await governance.CheckAuthorityAsync(
            new AuthorityCheckRequest(
                org,
                GovernanceHolderKinds.Human,
                ada.MemberId,
                foreignAuthority.Record.AuthorityCode,
                GovernanceScopeKinds.Unit,
                "unit_b",
                null,
                "user_owner"),
            CancellationToken.None);
        Assert.False(check.Allowed);
        Assert.Equal(GovernanceDecisionReasonCodes.UnitNotFound, check.ReasonCode);
        await Assert.ThrowsAsync<DataScopeException>(() => governance.ListRolesAsync(
            other,
            includeArchived: true,
            CancellationToken.None));
    }

    [Fact]
    public async Task Authority_and_ai_boundary_matrix_uses_explicit_assignments_only()
    {
        using var database = new SqliteTestDatabase("storyforge-authority-matrix");
        await MigrateAsync(database.DataDirectory, organization: true, workforce: false);
        var path = Path.Combine(
            database.DataDirectory,
            OrganizationModuleDatabase.DatabaseFileName);
        await SeedOrganizationAsync(path, "org_alpha");
        await SeedOrganizationAsync(path, "org_beta");
        var parent = await CreateUnitAsync(path, "org_alpha", null, "Parent");
        var child = await CreateUnitAsync(path, "org_alpha", parent, "Child");
        var otherUnit = await CreateUnitAsync(path, "org_beta", null, "Other");
        using var context = OrganizationModuleDatabase.CreateDbContext(path);
        context.UseScope(DataScope.ForOrganization("org_alpha"));
        var directory = new StaticWorkforceDirectory(
            members: [("org_alpha", "member_human"), ("org_alpha", "member_owner")],
            agents: [("org_alpha", "agent_one")],
            positions: []);
        var service = new OrganizationGovernanceService(
            new OrganizationGovernanceRepository(context),
            directory,
            new FixedClock(Now));

        var humanOnlyAuthority = await service.CreateAuthorityAsync(
            new ApprovalAuthorityCreate(
                "org_alpha",
                "hire.approve",
                "Hire",
                null,
                "business-action",
                true,
                false,
                "user_owner"),
            CancellationToken.None);
        var sharedAuthority = await service.CreateAuthorityAsync(
            new ApprovalAuthorityCreate(
                "org_alpha",
                "expense.approve",
                "Expense",
                null,
                "business-action",
                false,
                false,
                "user_owner"),
            CancellationToken.None);
        var inheritedAuthority = await service.CreateAuthorityAsync(
            new ApprovalAuthorityCreate(
                "org_alpha",
                "leave.approve",
                "Leave",
                null,
                "business-action",
                false,
                true,
                "user_owner"),
            CancellationToken.None);
        var orgRole = await service.CreateRoleAsync(
            new OrganizationalRoleCreate(
                "org_alpha",
                "org.role",
                "Org role",
                null,
                GovernanceScopeKinds.Organization,
                null,
                null,
                "user_owner"),
            CancellationToken.None);
        var unitRole = await service.CreateRoleAsync(
            new OrganizationalRoleCreate(
                "org_alpha",
                "unit.role",
                "Unit role",
                null,
                GovernanceScopeKinds.Unit,
                null,
                null,
                "user_owner"),
            CancellationToken.None);
        await service.ReplaceRoleAuthoritiesAsync(
            new OrganizationalRoleAuthoritiesReplace(
                "org_alpha",
                orgRole.Record.OrgRoleId,
                [
                    new RoleAuthorityBinding(humanOnlyAuthority.Record.AuthorityId, null),
                    new RoleAuthorityBinding(sharedAuthority.Record.AuthorityId, null),
                    new RoleAuthorityBinding(inheritedAuthority.Record.AuthorityId, null),
                ],
                "user_owner"),
            CancellationToken.None);
        await service.ReplaceRoleAuthoritiesAsync(
            new OrganizationalRoleAuthoritiesReplace(
                "org_alpha",
                unitRole.Record.OrgRoleId,
                [
                    new RoleAuthorityBinding(sharedAuthority.Record.AuthorityId, null),
                    new RoleAuthorityBinding(inheritedAuthority.Record.AuthorityId, null),
                ],
                "user_owner"),
            CancellationToken.None);

        async Task<GovernanceAuthorityDecision> CheckAsync(
            string actorKind,
            string actorId,
            string authorityCode,
            string targetKind,
            string? targetUnitId) =>
            await service.CheckAuthorityAsync(
                new AuthorityCheckRequest(
                    "org_alpha",
                    actorKind,
                    actorId,
                    authorityCode,
                    targetKind,
                    targetUnitId,
                    null,
                    "user_owner",
                    new DateOnly(2026, 6, 1)),
                CancellationToken.None);

        // Application-role ownership alone grants no business authority.
        var ownerDenied = await CheckAsync(
            GovernanceHolderKinds.Human,
            "member_owner",
            "hire.approve",
            GovernanceScopeKinds.Organization,
            null);
        Assert.False(ownerDenied.Allowed);
        Assert.Equal(GovernanceDecisionReasonCodes.ActorNotAssigned, ownerDenied.ReasonCode);

        await service.CreateRoleAssignmentAsync(
            new OrganizationalRoleAssignmentCreate(
                "org_alpha",
                orgRole.Record.OrgRoleId,
                GovernanceHolderKinds.Human,
                "member_human",
                null,
                GovernanceScopeKinds.Organization,
                null,
                new DateOnly(2026, 1, 1),
                null,
                "user_owner"),
            CancellationToken.None);
        var humanAllowed = await CheckAsync(
            GovernanceHolderKinds.Human,
            "member_human",
            "hire.approve",
            GovernanceScopeKinds.Organization,
            null);
        Assert.True(humanAllowed.Allowed);

        // An organization-scoped role does not grant organization authority at a unit target.
        var orgRoleAtUnit = await CheckAsync(
            GovernanceHolderKinds.Human,
            "member_human",
            "hire.approve",
            GovernanceScopeKinds.Unit,
            parent);
        Assert.False(orgRoleAtUnit.Allowed);
        Assert.Equal(GovernanceDecisionReasonCodes.ScopeNotCovered, orgRoleAtUnit.ReasonCode);

        // Inheritance is explicit per authority and only covers descendant units.
        var parentAssignment = await service.CreateRoleAssignmentAsync(
            new OrganizationalRoleAssignmentCreate(
                "org_alpha",
                unitRole.Record.OrgRoleId,
                GovernanceHolderKinds.Human,
                "member_human",
                null,
                GovernanceScopeKinds.Unit,
                parent,
                new DateOnly(2026, 1, 1),
                null,
                "user_owner"),
            CancellationToken.None);
        Assert.Equal(parent, parentAssignment.Record.ScopeUnitId);
        var inheritanceDenied = await CheckAsync(
            GovernanceHolderKinds.Human,
            "member_human",
            "expense.approve",
            GovernanceScopeKinds.Unit,
            child);
        Assert.False(inheritanceDenied.Allowed);
        var inheritedAllowed = await CheckAsync(
            GovernanceHolderKinds.Human,
            "member_human",
            "leave.approve",
            GovernanceScopeKinds.Unit,
            child);
        Assert.True(inheritedAllowed.Allowed);
        var siblingOrForeign = await CheckAsync(
            GovernanceHolderKinds.Human,
            "member_human",
            "leave.approve",
            GovernanceScopeKinds.Unit,
            otherUnit);
        Assert.False(siblingOrForeign.Allowed);
        Assert.Equal(GovernanceDecisionReasonCodes.UnitNotFound, siblingOrForeign.ReasonCode);

        // An agent never inherits the human's role; it needs its own explicit row.
        var agentInherited = await CheckAsync(
            GovernanceHolderKinds.Agent,
            "agent_one",
            "expense.approve",
            GovernanceScopeKinds.Organization,
            null);
        Assert.False(agentInherited.Allowed);
        Assert.Equal(GovernanceDecisionReasonCodes.ActorNotAssigned, agentInherited.ReasonCode);
        await service.CreateRoleAssignmentAsync(
            new OrganizationalRoleAssignmentCreate(
                "org_alpha",
                orgRole.Record.OrgRoleId,
                GovernanceHolderKinds.Agent,
                null,
                "agent_one",
                GovernanceScopeKinds.Organization,
                null,
                new DateOnly(2026, 1, 1),
                null,
                "user_owner"),
            CancellationToken.None);
        var requiresHuman = await CheckAsync(
            GovernanceHolderKinds.Agent,
            "agent_one",
            "hire.approve",
            GovernanceScopeKinds.Organization,
            null);
        Assert.False(requiresHuman.Allowed);
        Assert.Equal(GovernanceDecisionReasonCodes.RequiresHuman, requiresHuman.ReasonCode);
        var agentSharedAllowed = await CheckAsync(
            GovernanceHolderKinds.Agent,
            "agent_one",
            "expense.approve",
            GovernanceScopeKinds.Organization,
            null);
        Assert.True(agentSharedAllowed.Allowed);
        var agentInheritedAllowed = await CheckAsync(
            GovernanceHolderKinds.Agent,
            "agent_one",
            "leave.approve",
            GovernanceScopeKinds.Organization,
            null);
        Assert.True(agentInheritedAllowed.Allowed);
    }

    [Fact]
    public void Permission_matrix_matches_design_and_route_policy_is_human_only_where_required()
    {
        // Section 9.5 built-in role matrix.
        foreach (var role in RbacRoles.All)
        {
            Assert.Contains(
                RbacPermissions.OrganizationStructureRead,
                RbacCatalog.PermissionsForRole(role));
        }

        foreach (var role in new[]
                 {
                     RbacRoles.Owner,
                     RbacRoles.Administrator,
                     RbacRoles.Manager,
                 })
        {
            Assert.Contains(
                RbacPermissions.WorkforceRead,
                RbacCatalog.PermissionsForRole(role));
        }

        foreach (var role in new[] { RbacRoles.Contributor, RbacRoles.Viewer })
        {
            Assert.DoesNotContain(
                RbacPermissions.WorkforceRead,
                RbacCatalog.PermissionsForRole(role));
        }

        foreach (var permission in new[]
                 {
                     RbacPermissions.WorkforceManage,
                     RbacPermissions.GovernanceManage,
                 })
        {
            Assert.Contains(permission, RbacPermissions.HumanOnly);
            Assert.Contains(
                permission,
                RbacCatalog.PermissionsForRole(RbacRoles.Owner));
            Assert.Contains(
                permission,
                RbacCatalog.PermissionsForRole(RbacRoles.Administrator));
            foreach (var role in new[]
                     {
                         RbacRoles.Manager,
                         RbacRoles.Contributor,
                         RbacRoles.Viewer,
                     })
            {
                Assert.DoesNotContain(
                    permission,
                    RbacCatalog.PermissionsForRole(role));
            }
        }

        Assert.DoesNotContain(
            RbacPermissions.GovernanceManage,
            RbacCatalog.PermissionsForRole(RbacRoles.Manager));
    }

    [Fact]
    public async Task Every_new_workforce_and_governance_route_denies_missing_authentication_and_human_only_agents()
    {
        using var database = new SqliteTestDatabase("storyforge-route-negative-matrix");
        var store = new SecurityStore(Path.Combine(database.DataDirectory, "app.db"));
        var projects = new ProjectStore(Path.Combine(database.DataDirectory, "runs.db"));
        var rbac = new RbacService(store, projects);

        var serviceToken = "sf_svc_" + Guid.NewGuid().ToString("N");
        var service = store.CreateServiceIdentity(
            OrganizationIds.LocalOrganization,
            "route-matrix-service",
            null,
            [RbacRoles.Administrator],
            UserIds.LocalOwner,
            "tok_" + Guid.NewGuid().ToString("N"),
            serviceToken[..11],
            PasswordHash.Hash(serviceToken),
            ["read", "admin"],
            DateTimeOffset.UtcNow.AddDays(1));
        var agentToken = "sf_svc_" + Guid.NewGuid().ToString("N");
        var agent = store.CreateAgent(
            OrganizationIds.LocalOrganization,
            "route-matrix-agent",
            null,
            "Agent instructions",
            [RbacRoles.Administrator],
            UserIds.LocalOwner,
            "tok_" + Guid.NewGuid().ToString("N"),
            "route-matrix-agent token",
            agentToken[..11],
            PasswordHash.Hash(agentToken),
            AgentTokenRules.FixedScopes,
            DateTimeOffset.UtcNow.AddDays(1));
        var serviceIdentity = new AuthIdentity(
            "route-matrix-service",
            ["read", "admin"],
            "service-token",
            null,
            null,
            UserIds.LocalOwner,
            "route-matrix-service",
            RbacPrincipal.ServiceType,
            service.ServiceIdentityId,
            UserIds.LocalOwner);
        var agentIdentity = new AuthIdentity(
            "route-matrix-agent",
            ["read", "agent", "admin"],
            "service-token",
            null,
            null,
            UserIds.LocalOwner,
            "route-matrix-agent",
            RbacPrincipal.ServiceType,
            agent.ServiceIdentityId,
            UserIds.LocalOwner,
            AgentId: agent.AgentId);
        var ownerIdentity = new AuthIdentity(
            "owner",
            ["read", "admin"],
            "session",
            "session",
            null,
            UserIds.LocalOwner,
            "Owner",
            RbacPrincipal.HumanType);
        var viewerAccount = store.CreateUserAccount(
            "Route Viewer",
            "route.viewer",
            "salt",
            "hash");
        store.SetOrganizationMemberRoles(
            OrganizationIds.LocalOrganization,
            viewerAccount.UserId,
            [RbacRoles.Viewer],
            UserIds.LocalOwner);
        var viewerIdentity = new AuthIdentity(
            "viewer",
            ["read", "admin"],
            "session",
            "session",
            null,
            viewerAccount.UserId,
            "Route Viewer",
            RbacPrincipal.HumanType,
            OrganizationId: OrganizationIds.LocalOrganization);
        var restrictedIdentity = new AuthIdentity(
            "restricted",
            ["run"],
            "session",
            "session",
            null,
            viewerAccount.UserId,
            "Route Viewer",
            RbacPrincipal.HumanType,
            OrganizationId: OrganizationIds.LocalOrganization);

        var routes = LoadWorkforceAndGovernanceRouteSource();
        if (routes.Count < 80)
        {
            throw new Xunit.Sdk.XunitException(
                $"Expected every M14 route, found {routes.Count}.");
        }

        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        await using var app = builder.Build();
        app.Use(async (context, next) =>
        {
            context.Items["storivara.identity"] = context.Request.Headers["X-Test-Principal"].ToString() switch
            {
                "service" => serviceIdentity,
                "agent" => agentIdentity,
                "owner" => ownerIdentity,
                "viewer" => viewerIdentity,
                "restricted" => restrictedIdentity,
                _ => null,
            };
            await next(context);
        });
        RbacAccess.UseAuthorization(app, rbac);
        foreach (var route in routes)
        {
            app.MapMethods(
                route.Pattern,
                [route.Method],
                () => Results.Ok(new { ok = true }));
        }

        await app.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        foreach (var route in routes)
        {
            var path = InstantiateOrganizationRoute(route.Pattern);
            using (var anonymous = new HttpRequestMessage(
                       new HttpMethod(route.Method), path))
            {
                using var response = await client.SendAsync(anonymous);
                Assert.True(
                    response.StatusCode is HttpStatusCode.Unauthorized
                        or HttpStatusCode.Forbidden,
                    $"{route.Method} {route.Pattern} allowed anonymous: {(int)response.StatusCode}");
            }

            var viewerAllowed = RbacCatalog.PermissionsForRole(RbacRoles.Viewer)
                .Contains(route.Permission, StringComparer.Ordinal);
            foreach (var (principal, expected) in new[]
                     {
                         ("restricted", HttpStatusCode.Forbidden),
                         ("viewer", viewerAllowed
                             ? HttpStatusCode.OK
                             : HttpStatusCode.Forbidden),
                         ("service", route.HumanOnly
                             ? HttpStatusCode.Forbidden
                             : HttpStatusCode.OK),
                         ("agent", route.HumanOnly
                             ? HttpStatusCode.Forbidden
                             : HttpStatusCode.OK),
                         ("owner", HttpStatusCode.OK),
                     })
            {
                using var request = new HttpRequestMessage(
                    new HttpMethod(route.Method), path);
                request.Headers.Add("X-Test-Principal", principal);
                using var response = await client.SendAsync(request);
                Assert.True(
                    response.StatusCode == expected,
                    $"{route.Method} {route.Pattern} {principal}: "
                    + $"expected {(int)expected}, got {(int)response.StatusCode}");
            }
        }
    }

    [Fact]
    public async Task Mandatory_audit_failure_rolls_back_workforce_and_governance_transactions()
    {
        using var database = new SqliteTestDatabase("storyforge-audit-rollback-suite");
        await MigrateAsync(database.DataDirectory, organization: true, workforce: true);
        await using (var provider = BuildWorkforceProvider(database.DataDirectory))
        using (var scope = provider.CreateScope())
        {
            var sp = scope.ServiceProvider;
            var context = sp.GetRequiredService<WorkforceDbContext>();
            var repository = sp.GetRequiredService<IWorkforceMemberRepository>();
            var service = new WorkforceMemberService(repository, new FixedClock(Now));
            var runner = new WorkforceTransactionRunner(context);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                runner.RunAsync(
                    ct => service.CreateMemberAsync(
                        new HumanMemberCreate(
                            "org_alpha",
                            "Audit",
                            "Failure",
                            null,
                            null,
                            null,
                            null,
                            null,
                            "user_owner"),
                        ct),
                    (_, _) => throw new InvalidOperationException("audit unavailable"),
                    CancellationToken.None));
            Assert.Empty(await repository.ListMembersAsync(
                "org_alpha",
                true,
                CancellationToken.None));
        }

        var organizationPath = Path.Combine(
            database.DataDirectory,
            OrganizationModuleDatabase.DatabaseFileName);
        await SeedOrganizationAsync(organizationPath, "org_alpha");
        using (var context = OrganizationModuleDatabase.CreateDbContext(organizationPath))
        {
            context.UseScope(DataScope.ForOrganization("org_alpha"));
            var repository = new OrganizationGovernanceRepository(context);
            var service = new OrganizationGovernanceService(
                repository,
                new StaticWorkforceDirectory([], [], []),
                new FixedClock(Now));
            var runner = new OrganizationStructureTransactionRunner(context);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                runner.RunAsync(
                    ct => service.CreateRoleAsync(
                        new OrganizationalRoleCreate(
                            "org_alpha",
                            "audit.role",
                            "Audit role",
                            null,
                            GovernanceScopeKinds.Organization,
                            null,
                            null,
                            "user_owner"),
                        ct),
                    (_, _) => throw new InvalidOperationException("audit unavailable"),
                    CancellationToken.None));
            Assert.Empty(await service.ListRolesAsync(
                "org_alpha",
                includeArchived: true,
                CancellationToken.None));
        }
    }

    [Fact]
    public async Task Deterministic_random_commands_preserve_assignment_and_closure_invariants()
    {
        using var database = new SqliteTestDatabase("storyforge-property-invariants");
        await MigrateAsync(database.DataDirectory, organization: true, workforce: true);
        var organizationPath = Path.Combine(
            database.DataDirectory,
            OrganizationModuleDatabase.DatabaseFileName);
        await SeedOrganizationAsync(organizationPath, "org_alpha");
        var root = await CreateUnitAsync(organizationPath, "org_alpha", null, "Root");
        var child = await CreateUnitAsync(organizationPath, "org_alpha", root, "Child");
        var random = new Random(12387);
        var unitIds = new List<string> { root, child };
        await using (var orgContext = OrganizationModuleDatabase.CreateDbContext(organizationPath))
        {
            orgContext.UseScope(DataScope.ForOrganization("org_alpha"));
            var repository = new OrganizationStructureRepository(orgContext);
            var units = new OrganizationUnitService(repository);
            for (var index = 0; index < 12; index++)
            {
                var parent = unitIds[random.Next(unitIds.Count)];
                try
                {
                    var created = await units.CreateAsync(
                        new OrganizationUnitCreate(
                            "org_alpha",
                            parent,
                            OrganizationUnitTypes.Team,
                            $"Unit {index}",
                            $"U{index}",
                            null,
                            new DateOnly(2026, 1, 1),
                            "user_owner"),
                        CancellationToken.None);
                    unitIds.Add(created.Unit.UnitId);
                }
                catch (OrganizationException)
                {
                    // Conflicting names are an allowed random command outcome.
                }

                orgContext.ChangeTracker.Clear();
                var moveSource = unitIds[random.Next(unitIds.Count)];
                var moveParent = unitIds[random.Next(unitIds.Count)];
                var source = await repository.GetUnitAsync(
                    "org_alpha",
                    moveSource,
                    CancellationToken.None);
                if (source is not null)
                {
                    try
                    {
                        await units.MoveAsync(
                            new OrganizationUnitMove(
                                "org_alpha",
                                moveSource,
                                moveParent,
                                new DateOnly(2026, 2, 1),
                                "user_owner",
                                source.RowVersion),
                            CancellationToken.None);
                    }
                    catch (OrganizationException)
                    {
                        // Cycles, stale versions and archives are allowed outcomes.
                    }
                }

                orgContext.ChangeTracker.Clear();
                await AssertClosureInvariantsAsync(repository, organizationPath, "org_alpha");
            }
        }

        await using var provider = BuildWorkforceProvider(database.DataDirectory);
        using var scope = provider.CreateScope();
        var wf = new WorkforceFixture(scope.ServiceProvider);
        wf.Units.Add("unit_a", "org_alpha", "active");
        wf.Units.Add("unit_b", "org_alpha", "active");
        var job = await CreateJobAsync(
            wf,
            "org_alpha",
            "analyst",
            new DateOnly(2026, 1, 1));
        var members = new[]
        {
            await CreateMemberAsync(wf, "org_alpha", "Ada"),
            await CreateMemberAsync(wf, "org_alpha", "Grace"),
            await CreateMemberAsync(wf, "org_alpha", "Linus"),
        };
        var positions = new[]
        {
            await CreatePositionAsync(wf, "org_alpha", "unit_a", job, "P-1"),
            await CreatePositionAsync(wf, "org_alpha", "unit_a", job, "P-2"),
            await CreatePositionAsync(wf, "org_alpha", "unit_b", job, "P-3"),
        };
        var createdAssignmentIds = new List<string>();
        var assignmentRandom = new Random(424242);
        var dates = Enumerable.Range(1, 6)
            .Select(month => new DateOnly(2026, month, 1))
            .ToArray();
        var types = PositionAssignmentTypes.All;
        for (var index = 0; index < 40; index++)
        {
            try
            {
                switch (assignmentRandom.Next(4))
                {
                    case 0:
                    case 1:
                    {
                        var member = members[assignmentRandom.Next(members.Length)];
                        var position = positions[assignmentRandom.Next(positions.Length)];
                        var type = types[assignmentRandom.Next(types.Count)];
                        var start = dates[assignmentRandom.Next(dates.Length)];
                        var status = assignmentRandom.Next(5) == 0
                            ? PositionAssignmentStatuses.Planned
                            : PositionAssignmentStatuses.Active;
                        var created = await wf.Assignments.CreateAssignmentAsync(
                            new PositionAssignmentCreate(
                                "org_alpha",
                                position.PositionId,
                                ReportingHolderKinds.Human,
                                member.MemberId,
                                null,
                                type,
                                start,
                                null,
                                null,
                                "user_owner",
                                Status: status),
                            CancellationToken.None);
                        createdAssignmentIds.Add(created.Record.AssignmentId);
                        break;
                    }
                    case 2 when createdAssignmentIds.Count > 0:
                    {
                        var assignmentId = createdAssignmentIds[
                            assignmentRandom.Next(createdAssignmentIds.Count)];
                        var existing = await wf.Assignments.GetAssignmentAsync(
                            "org_alpha",
                            assignmentId,
                            CancellationToken.None);
                        if (existing is not null
                            && existing.Status == PositionAssignmentStatuses.Planned)
                        {
                            if (assignmentRandom.Next(2) == 0)
                            {
                                await wf.Assignments.ActivateAssignmentAsync(
                                    new PositionAssignmentStatusChange(
                                        "org_alpha",
                                        assignmentId,
                                        existing.RowVersion,
                                        "user_owner"),
                                    CancellationToken.None);
                            }
                            else
                            {
                                await wf.Assignments.CancelAssignmentAsync(
                                    new PositionAssignmentStatusChange(
                                        "org_alpha",
                                        assignmentId,
                                        existing.RowVersion,
                                        "user_owner"),
                                    CancellationToken.None);
                            }
                        }

                        break;
                    }
                    case 3 when createdAssignmentIds.Count > 0:
                    {
                        var assignmentId = createdAssignmentIds[
                            assignmentRandom.Next(createdAssignmentIds.Count)];
                        var existing = await wf.Assignments.GetAssignmentAsync(
                            "org_alpha",
                            assignmentId,
                            CancellationToken.None);
                        if (existing is not null
                            && existing.Status == PositionAssignmentStatuses.Active
                            && existing.AssignmentType != PositionAssignmentTypes.Primary)
                        {
                            var end = existing.StartDate.AddDays(
                                assignmentRandom.Next(1, 120));
                            await wf.Assignments.EndAssignmentAsync(
                                new PositionAssignmentEnd(
                                    "org_alpha",
                                    assignmentId,
                                    end,
                                    existing.RowVersion,
                                    "user_owner"),
                                CancellationToken.None);
                        }

                        break;
                    }
                }
            }
            catch (WorkforceException)
            {
                // Headcount, overlap, date and lifecycle conflicts are expected outcomes.
            }

            await AssertAssignmentInvariantsAsync(wf, positions, dates);
        }

        var all = await wf.Assignments.ListAssignmentsAsync(
            "org_alpha",
            null,
            includeEnded: true,
            CancellationToken.None);
        foreach (var id in createdAssignmentIds)
        {
            Assert.Contains(all, item => item.AssignmentId == id);
        }
    }

    [Fact]
    public async Task Restore_rejects_injected_orphan_logical_ids_in_workforce_and_governance()
    {
        using var database = new SqliteTestDatabase("storyforge-restore-orphans");
        var passphraseFile = Path.Combine(database.DataDirectory, "passphrase.txt");
        await File.WriteAllTextAsync(passphraseFile, "restore-orphan-passphrase-2026");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(
                passphraseFile,
                UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }

        await AssertRestoreRejectsOrphanAsync(
            Path.Combine(database.DataDirectory, "workforce-orphan"),
            passphraseFile,
            inject: data =>
            {
                using var connection = OpenWritable(Path.Combine(
                    data,
                    WorkforceModuleDatabase.DatabaseFileName));
                using var command = connection.CreateCommand();
                command.CommandText = """
                    INSERT INTO human_members (
                        member_id, organization_id, user_id, given_name, family_name,
                        display_name, status, primary_engagement_type,
                        employment_start_date, employment_end_date,
                        created_at, updated_at, row_version)
                    VALUES (
                        'member_orphan', 'org_local', 'user_missing', 'Orphan',
                        'Member', 'Orphan Member', 'active', 'employee',
                        '2026-01-01', NULL, '2026-01-01T00:00:00Z',
                        '2026-01-01T00:00:00Z', 1);
                    """;
                command.ExecuteNonQuery();
            },
            expectedMessage: "member whose login user is missing");

        await AssertRestoreRejectsOrphanAsync(
            Path.Combine(database.DataDirectory, "governance-orphan"),
            passphraseFile,
            seedGovernance: true,
            inject: data =>
            {
                using var connection = OpenWritable(Path.Combine(
                    data,
                    OrganizationModuleDatabase.DatabaseFileName));
                using var command = connection.CreateCommand();
                command.CommandText = """
                    INSERT INTO organizational_role_assignments (
                        assignment_id, organization_id, org_role_id, holder_kind,
                        human_member_id, agent_id, scope_kind, scope_unit_id,
                        effective_from, effective_to, status,
                        assigned_by_principal_id, notes, created_at, updated_at,
                        row_version)
                    VALUES (
                        'role_assign_orphan', 'org_local', 'role_seed', 'human',
                        'member_missing', NULL, 'organization', NULL,
                        '2026-01-01', NULL, 'active', 'user_owner', NULL,
                        '2026-01-01T00:00:00Z', '2026-01-01T00:00:00Z', 1);
                    """;
                command.ExecuteNonQuery();
            },
            expectedMessage: "role assignment whose human member is missing");
    }

    private static async Task AssertRestoreRejectsOrphanAsync(
        string dataDirectory,
        string passphraseFile,
        Action<string> inject,
        string expectedMessage,
        bool seedGovernance = false)
    {
        Directory.CreateDirectory(dataDirectory);
        _ = new SecurityStore(Path.Combine(dataDirectory, "app.db"));
        await MigrateAsync(dataDirectory, organization: true, workforce: true);
        var organizationPath = Path.Combine(
            dataDirectory,
            OrganizationModuleDatabase.DatabaseFileName);
        await SeedOrganizationAsync(organizationPath, OrganizationIds.LocalOrganization);
        if (seedGovernance)
        {
            using var connection = OpenWritable(organizationPath);
            using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO organizational_roles (
                    org_role_id, organization_id, code, name, description,
                    scope_kind, status, created_at, updated_at, row_version)
                VALUES (
                    'role_seed', 'org_local', 'seed.role', 'Seed role', NULL,
                    'organization', 'active', '2026-01-01T00:00:00Z',
                    '2026-01-01T00:00:00Z', 1);
                """;
            command.ExecuteNonQuery();
        }

        inject(dataDirectory);
        SqliteConnection.ClearAllPools();
        var policy = new BackupPolicy { PassphraseFile = passphraseFile };
        var service = new FullInstanceBackupService(dataDirectory, policy);
        var backup = await service.CreateAsync(Now);
        var archive = Path.Combine(
            service.DestinationDirectory,
            backup.BackupId + FullInstanceBackupService.ArchiveExtension);
        var restored = Path.Combine(dataDirectory, "restored");
        var error = Assert.Throws<InvalidDataException>(() =>
            FullInstanceBackupService.Restore(archive, restored, passphraseFile, policy));
        Assert.Contains(expectedMessage, error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.False(Directory.Exists(restored));
    }

    private static SqliteConnection OpenWritable(string path)
    {
        var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = path,
                Pooling = false,
            }.ToString());
        connection.Open();
        using var pragma = connection.CreateCommand();
        pragma.CommandText = "PRAGMA foreign_keys = OFF;";
        pragma.ExecuteNonQuery();
        return connection;
    }

    private static async Task SeedOrganizationAsync(string path, string organizationId)
    {
        using var context = OrganizationModuleDatabase.CreateDbContext(path);
        context.UseScope(DataScope.ForOrganization(organizationId));
        var repository = new OrganizationRepository(context);
        if (await repository.GetAsync(organizationId, CancellationToken.None) is not null)
        {
            return;
        }

        await repository.CreateAsync(
            new StoryForge.Organization.OrganizationRecord(
                organizationId,
                "Organization " + organizationId,
                null,
                null,
                OrganizationKinds.Company,
                OrganizationStatuses.Active,
                null,
                null,
                Now,
                Now,
                1),
            CancellationToken.None);
    }

    private static async Task<string> CreateUnitAsync(
        string path,
        string organizationId,
        string? parentUnitId,
        string name)
    {
        using var context = OrganizationModuleDatabase.CreateDbContext(path);
        context.UseScope(DataScope.ForOrganization(organizationId));
        var repository = new OrganizationStructureRepository(context);
        var unit = await repository.CreateUnitAsync(
            new OrganizationUnitCreate(
                organizationId,
                parentUnitId,
                OrganizationUnitTypes.Department,
                name,
                null,
                null,
                new DateOnly(2026, 1, 1),
                "user_owner"),
            Now,
            CancellationToken.None);
        return unit.UnitId;
    }

    private static async Task AssertClosureInvariantsAsync(
        OrganizationStructureRepository repository,
        string organizationPath,
        string organizationId)
    {
        var units = await repository.ListUnitsAsync(
            organizationId,
            includeArchived: true,
            CancellationToken.None);
        var parents = units.ToDictionary(
            item => item.UnitId,
            item => item.ParentUnitId,
            StringComparer.Ordinal);
        var actual = new HashSet<(string, string, int)>();
        using (var connection = OpenWritable(organizationPath))
        using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                SELECT ancestor_unit_id, descendant_unit_id, depth
                FROM organization_unit_closure
                WHERE organization_id = $org;
                """;
            command.Parameters.AddWithValue("$org", organizationId);
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                actual.Add((
                    reader.GetString(0),
                    reader.GetString(1),
                    reader.GetInt32(2)));
            }
        }
        var expected = new HashSet<(string, string, int)>();
        foreach (var unit in units)
        {
            var current = unit.UnitId;
            var depth = 0;
            while (current is not null)
            {
                expected.Add((current, unit.UnitId, depth));
                current = parents.GetValueOrDefault(current);
                depth++;
                Assert.True(depth <= 19, "Unit closure depth exceeded the design limit.");
            }
        }

        Assert.True(
            expected.SetEquals(actual),
            $"Closure mismatch for {organizationId}: "
            + $"expected {expected.Count}, actual {actual.Count}.");
    }

    private static async Task AssertAssignmentInvariantsAsync(
        WorkforceFixture wf,
        IReadOnlyList<PositionRecord> positions,
        IReadOnlyList<DateOnly> dates)
    {
        var assignments = await wf.Assignments.ListAssignmentsAsync(
            "org_alpha",
            null,
            includeEnded: true,
            CancellationToken.None);
        foreach (var date in dates)
        {
            var vacancies = await wf.Assignments.ListVacanciesAsync(
                "org_alpha",
                date,
                CancellationToken.None);
            foreach (var position in positions)
            {
                var vacancy = Assert.Single(
                    vacancies,
                    item => item.PositionId == position.PositionId);
                var covering = assignments.Count(item =>
                    item.PositionId == position.PositionId
                    && item.Status is PositionAssignmentStatuses.Active
                        or PositionAssignmentStatuses.Ended
                    && item.StartDate <= date
                    && (item.EndDate is null || date < item.EndDate)
                    && PositionAssignmentTypes.FillsVacancy(item.AssignmentType));
                var primary = assignments.Count(item =>
                    item.PositionId == position.PositionId
                    && item.Status is PositionAssignmentStatuses.Active
                        or PositionAssignmentStatuses.Ended
                    && item.AssignmentType == PositionAssignmentTypes.Primary
                    && item.StartDate <= date
                    && (item.EndDate is null || date < item.EndDate));
                Assert.Equal(covering, vacancy.CoveringCount);
                Assert.Equal(covering == 0, vacancy.Vacant);
                Assert.True(
                    primary <= position.Headcount,
                    $"Position {position.PositionId} exceeded headcount on {date}.");
            }
        }
    }

    private static List<(string Method, string Pattern, bool HumanOnly, string Permission)>
        LoadWorkforceAndGovernanceRouteSource()
    {
        var sourcePath = Path.Combine(
            RepositoryRoot(),
            "dotnet",
            "src",
            "StoryForge.App",
            "Security",
            "RbacAuthorization.Workforce.cs");
        var source = File.ReadAllText(sourcePath);
        var regex = new Regex(
            "Route\\(\"(?<method>GET|POST|PUT|PATCH|DELETE)\",\\s*org\\s*\\+\\s*\"(?<suffix>[^\"]+)\"(?<tail>[^;]*)\\);",
            RegexOptions.CultureInvariant);
        var routes = new List<(string Method, string Pattern, bool HumanOnly, string Permission)>();
        foreach (Match match in regex.Matches(source))
        {
            var suffix = match.Groups["suffix"].Value;
            if (suffix.StartsWith("/templates", StringComparison.Ordinal))
            {
                continue;
            }

            if (!suffix.StartsWith("/workforce", StringComparison.Ordinal)
                && !suffix.StartsWith("/organizational-roles", StringComparison.Ordinal)
                && !suffix.StartsWith("/responsibilities", StringComparison.Ordinal)
                && !suffix.StartsWith("/responsibility-assignments", StringComparison.Ordinal)
                && !suffix.StartsWith("/governance", StringComparison.Ordinal))
            {
                continue;
            }

            var method = match.Groups["method"].Value;
            var pattern = "/api/organizations/{organizationId}" + suffix;
            if (!RbacRoutePolicy.TryGetRequirement(method, pattern, out var requirement))
            {
                throw new Xunit.Sdk.XunitException(
                    $"No RBAC requirement is mapped for {method} {pattern}.");
            }

            if (string.IsNullOrWhiteSpace(requirement.Permission))
            {
                throw new Xunit.Sdk.XunitException(
                    $"RBAC requirement for {method} {pattern} has no permission.");
            }

            routes.Add((method, pattern, requirement.HumanOnly, requirement.Permission));
        }

        return routes;
    }

    private static string InstantiateOrganizationRoute(string pattern)
    {
        var path = pattern.Replace(
            "{organizationId}",
            OrganizationIds.LocalOrganization,
            StringComparison.Ordinal);
        return Regex.Replace(path, "\\{[^/]+\\}", "x");
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null
               && !File.Exists(Path.Combine(directory.FullName, "openapi.app.json")))
        {
            directory = directory.Parent;
        }

        Assert.NotNull(directory);
        return directory!.FullName;
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class StaticWorkforceDirectory(
        IEnumerable<(string OrganizationId, string Id)> members,
        IEnumerable<(string OrganizationId, string Id)> agents,
        IEnumerable<(string OrganizationId, string Id)> positions)
        : IOrganizationWorkforceDirectory
    {
        private readonly HashSet<(string, string)> _members = [.. members];
        private readonly HashSet<(string, string)> _agents = [.. agents];
        private readonly HashSet<(string, string)> _positions = [.. positions];

        public Task<bool> MemberExistsAsync(
            string organizationId,
            string memberId,
            CancellationToken cancellationToken) =>
            Task.FromResult(_members.Contains((organizationId, memberId)));

        public Task<bool> AgentExistsAsync(
            string organizationId,
            string agentId,
            CancellationToken cancellationToken) =>
            Task.FromResult(_agents.Contains((organizationId, agentId)));

        public Task<bool> PositionExistsAsync(
            string organizationId,
            string positionId,
            CancellationToken cancellationToken) =>
            Task.FromResult(_positions.Contains((organizationId, positionId)));
    }

    private sealed class FakeUnitDirectory : IWorkforceUnitDirectory
    {
        private readonly Dictionary<string, WorkforceUnitLookup> _units =
            new(StringComparer.Ordinal);

        public void Add(string unitId, string organizationId, string status) =>
            _units[$"{organizationId}:{unitId}"] =
                new WorkforceUnitLookup(unitId, organizationId, status);

        public Task<WorkforceUnitLookup?> GetUnitAsync(
            string organizationId,
            string unitId,
            CancellationToken cancellationToken) =>
            Task.FromResult(_units.GetValueOrDefault($"{organizationId}:{unitId}"));
    }

    private sealed class WorkforceFixture
    {
        public WorkforceFixture(IServiceProvider provider)
        {
            Members = provider.GetRequiredService<IWorkforceMemberService>();
            Agents = provider.GetRequiredService<IWorkforceAgentService>();
            Jobs = provider.GetRequiredService<IWorkforceJobService>();
            var repository = provider.GetRequiredService<IWorkforceMemberRepository>();
            var agentRepository = provider.GetRequiredService<IWorkforceAgentRepository>();
            var positionRepository = provider.GetRequiredService<IWorkforcePositionRepository>();
            var assignmentRepository = provider.GetRequiredService<IWorkforceAssignmentRepository>();
            var reportingRepository = provider.GetRequiredService<IWorkforceReportingRepository>();
            var clock = new FixedClock(Now);
            Positions = new WorkforcePositionService(
                positionRepository,
                Units,
                provider.GetRequiredService<IWorkforceJobRepository>(),
                clock);
            Assignments = new WorkforcePositionAssignmentService(
                assignmentRepository,
                positionRepository,
                repository,
                agentRepository,
                clock);
            Reporting = new WorkforceMemberReportingService(
                reportingRepository,
                positionRepository,
                repository,
                agentRepository,
                clock);
        }

        public IWorkforceMemberService Members { get; }
        public IWorkforceAgentService Agents { get; }
        public IWorkforceJobService Jobs { get; }
        public FakeUnitDirectory Units { get; } = new();
        public IWorkforcePositionService Positions { get; }
        public IWorkforcePositionAssignmentService Assignments { get; }
        public IWorkforceMemberReportingService Reporting { get; }
    }
}
