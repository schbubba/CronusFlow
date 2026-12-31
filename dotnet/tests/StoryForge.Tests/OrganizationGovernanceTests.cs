using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using StoryForge.Data;
using SecurityStore = StoryForge.App.Security.SecurityStore;
using StoryForge.Organization;
using StoryForge.Organization.Data;

namespace StoryForge.Tests;

[Collection("EfCorePersistenceSequential")]
public sealed class OrganizationGovernanceTests
{
    private static readonly DateTimeOffset Now =
        new(2026, 12, 29, 10, 0, 0, TimeSpan.Zero);

    private static string DbPath(string dataDirectory) =>
        Path.Combine(dataDirectory, OrganizationModuleDatabase.DatabaseFileName);

    private static async Task EnsureMigratedAsync(string dataDirectory)
    {
        var coordinator = new StoryForgeSchemaCoordinator(
            new StoryForgeDataOptions(StoryForgeDataProvider.Sqlite, dataDirectory));
        await coordinator.InitializeAsync(
                [OrganizationModuleDatabase.CreateDescriptor()],
                CancellationToken.None)
            .ConfigureAwait(false);
    }

    private static async Task SeedOrganizationAsync(string path, string organizationId)
    {
        using var context = OrganizationModuleDatabase.CreateDbContext(path);
        context.UseScope(DataScope.ForOrganization(organizationId));
        var repository = new OrganizationRepository(context);
        await repository.CreateAsync(
                new OrganizationRecord(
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
                CancellationToken.None)
            .ConfigureAwait(false);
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
                CancellationToken.None)
            .ConfigureAwait(false);
        return unit.UnitId;
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class FakeWorkforceDirectory : IOrganizationWorkforceDirectory
    {
        public HashSet<(string OrganizationId, string Id)> Members { get; } = [];

        public HashSet<(string OrganizationId, string Id)> Agents { get; } = [];

        public HashSet<(string OrganizationId, string Id)> Positions { get; } = [];

        public Task<bool> MemberExistsAsync(
            string organizationId,
            string memberId,
            CancellationToken cancellationToken) =>
            Task.FromResult(Members.Contains((organizationId, memberId)));

        public Task<bool> AgentExistsAsync(
            string organizationId,
            string agentId,
            CancellationToken cancellationToken) =>
            Task.FromResult(Agents.Contains((organizationId, agentId)));

        public Task<bool> PositionExistsAsync(
            string organizationId,
            string positionId,
            CancellationToken cancellationToken) =>
            Task.FromResult(Positions.Contains((organizationId, positionId)));
    }

    private sealed class GovernanceFixture : IDisposable
    {
        public GovernanceFixture(string path, string organizationId)
        {
            Directory = new FakeWorkforceDirectory();
            Db = OrganizationModuleDatabase.CreateDbContext(path);
            Db.UseScope(DataScope.ForOrganization(organizationId));
            Repository = new OrganizationGovernanceRepository(Db);
            Service = new OrganizationGovernanceService(
                Repository,
                Directory,
                new FixedClock(Now));
        }

        public FakeWorkforceDirectory Directory { get; }

        public OrganizationDbContext Db { get; }

        public OrganizationGovernanceRepository Repository { get; }

        public OrganizationGovernanceService Service { get; }

        public void Dispose() => Db.Dispose();
    }

    private static async Task<OrganizationalRoleRecord> CreateRoleAsync(
        GovernanceFixture fixture,
        string organizationId,
        string code,
        string scopeKind)
    {
        var created = await fixture.Service.CreateRoleAsync(
            new OrganizationalRoleCreate(
                organizationId,
                code,
                "Role " + code,
                null,
                scopeKind,
                null,
                null,
                "user_owner"),
            CancellationToken.None);
        return created.Record;
    }

    private static async Task<ApprovalAuthorityRecord> CreateAuthorityAsync(
        GovernanceFixture fixture,
        string organizationId,
        string code,
        bool requiresHuman,
        bool includeAncestorUnitScopes = false)
    {
        var created = await fixture.Service.CreateAuthorityAsync(
            new ApprovalAuthorityCreate(
                organizationId,
                code,
                "Authority " + code,
                null,
                "business-action",
                requiresHuman,
                includeAncestorUnitScopes,
                "user_owner"),
            CancellationToken.None);
        return created.Record;
    }

    private static async Task MapAuthoritiesAsync(
        GovernanceFixture fixture,
        string organizationId,
        string roleId,
        params RoleAuthorityBinding[] bindings)
    {
        await fixture.Service.ReplaceRoleAuthoritiesAsync(
            new OrganizationalRoleAuthoritiesReplace(
                organizationId,
                roleId,
                bindings,
                "user_owner"),
            CancellationToken.None);
    }

    private static async Task<OrganizationalRoleAssignmentRecord> AssignRoleAsync(
        GovernanceFixture fixture,
        string organizationId,
        string roleId,
        string holderKind,
        string holderId,
        string scopeKind,
        string? scopeUnitId,
        DateOnly? effectiveFrom = null,
        DateOnly? effectiveTo = null)
    {
        var created = await fixture.Service.CreateRoleAssignmentAsync(
            new OrganizationalRoleAssignmentCreate(
                organizationId,
                roleId,
                holderKind,
                holderKind == GovernanceHolderKinds.Human ? holderId : null,
                holderKind == GovernanceHolderKinds.Agent ? holderId : null,
                scopeKind,
                scopeUnitId,
                effectiveFrom ?? new DateOnly(2026, 1, 1),
                effectiveTo,
                "user_owner"),
            CancellationToken.None);
        return created.Record;
    }

    [Fact]
    public async Task Governance_definitions_mappings_assignments_and_constraints_are_enforced()
    {
        using var database = new SqliteTestDatabase("storyforge-governance-lifecycle");
        await EnsureMigratedAsync(database.DataDirectory);
        var path = DbPath(database.DataDirectory);
        await SeedOrganizationAsync(path, "org_alpha");
        await SeedOrganizationAsync(path, "org_beta");
        var unitAlpha = await CreateUnitAsync(path, "org_alpha", null, "Alpha Operations");
        var unitBeta = await CreateUnitAsync(path, "org_beta", null, "Beta Operations");
        var securityPath = Path.Combine(database.DataDirectory, "app.db");
        _ = new SecurityStore(securityPath);
        SqliteConnection.ClearAllPools();
        var securityHash = SHA256.HashData(File.ReadAllBytes(securityPath));

        string responsibilityId;
        string roleId;
        string unitRoleId;
        string authorityId;
        string assignmentId;
        string responsibilityAssignmentId;
        using (var fixture = new GovernanceFixture(path, "org_alpha"))
        {
            fixture.Directory.Members.Add(("org_alpha", "member_alpha"));
            fixture.Directory.Agents.Add(("org_alpha", "agent_alpha"));
            fixture.Directory.Positions.Add(("org_alpha", "pos_alpha"));

            var responsibility = await fixture.Service.CreateResponsibilityAsync(
                new ResponsibilityDefinitionCreate(
                    "org_alpha",
                    "fin.approve",
                    "Approve finance",
                    "Approve spending",
                    ResponsibilityCategories.Financial,
                    "user_owner"),
                CancellationToken.None);
            responsibilityId = responsibility.Record.ResponsibilityId;
            Assert.Equal(
                GovernanceEventTypes.ResponsibilityCreated,
                responsibility.Event.EventType);
            var duplicateResponsibility = await Assert.ThrowsAsync<OrganizationConflictException>(
                () => fixture.Service.CreateResponsibilityAsync(
                    new ResponsibilityDefinitionCreate(
                        "org_alpha",
                        "fin.approve",
                        "Duplicate",
                        null,
                        ResponsibilityCategories.Financial,
                        "user_owner"),
                    CancellationToken.None));
            Assert.Equal(GovernanceErrorCodes.AlreadyExists, duplicateResponsibility.Code);

            var role = await CreateRoleAsync(
                fixture, "org_alpha", "branch.manager", GovernanceScopeKinds.Organization);
            roleId = role.OrgRoleId;
            var unitRole = await CreateRoleAsync(
                fixture, "org_alpha", "team.lead", GovernanceScopeKinds.Unit);
            unitRoleId = unitRole.OrgRoleId;
            var authority = await CreateAuthorityAsync(
                fixture, "org_alpha", "purchase.approve", requiresHuman: true);
            authorityId = authority.AuthorityId;
            Assert.True(authority.RequiresHuman);
            Assert.False(authority.IncludeAncestorUnitScopes);

            var mapped = await fixture.Service.ReplaceRoleAuthoritiesAsync(
                new OrganizationalRoleAuthoritiesReplace(
                    "org_alpha",
                    roleId,
                    [new RoleAuthorityBinding(authorityId, "{\"limit\":500}")],
                    "user_owner"),
                CancellationToken.None);
            Assert.Single(mapped.Record);
            Assert.Equal("{\"limit\":500}", mapped.Record[0].ConstraintJson);
            var badConstraint = await Assert.ThrowsAsync<OrganizationValidationException>(
                () => fixture.Service.ReplaceRoleAuthoritiesAsync(
                    new OrganizationalRoleAuthoritiesReplace(
                        "org_alpha",
                        roleId,
                        [new RoleAuthorityBinding(authorityId, "not-json")],
                        "user_owner"),
                    CancellationToken.None));
            Assert.Equal(GovernanceErrorCodes.ValidationFailed, badConstraint.Code);
            // Restore the valid mapping after the rejected replacement.
            await MapAuthoritiesAsync(
                fixture, "org_alpha", roleId, new RoleAuthorityBinding(authorityId, "{\"limit\":500}"));

            var roleResponsibilities = await fixture.Service.ReplaceRoleResponsibilitiesAsync(
                new OrganizationalRoleResponsibilitiesReplace(
                    "org_alpha",
                    roleId,
                    [responsibilityId],
                    "user_owner"),
                CancellationToken.None);
            Assert.Single(roleResponsibilities.Record);
            var listedResponsibilities = await fixture.Service.ListRoleResponsibilitiesAsync(
                "org_alpha", roleId, CancellationToken.None);
            Assert.Single(listedResponsibilities);

            var assignment = await AssignRoleAsync(
                fixture,
                "org_alpha",
                roleId,
                GovernanceHolderKinds.Human,
                "member_alpha",
                GovernanceScopeKinds.Organization,
                null);
            assignmentId = assignment.AssignmentId;
            Assert.Equal(RoleAssignmentStatuses.Active, assignment.Status);
            await Assert.ThrowsAsync<OrganizationConflictException>(() =>
                AssignRoleAsync(
                    fixture,
                    "org_alpha",
                    roleId,
                    GovernanceHolderKinds.Human,
                    "member_alpha",
                    GovernanceScopeKinds.Organization,
                    null));
            // Multiple concurrent roles on the same holder are allowed.
            var secondRoleAssignment = await AssignRoleAsync(
                fixture,
                "org_alpha",
                unitRoleId,
                GovernanceHolderKinds.Human,
                "member_alpha",
                GovernanceScopeKinds.Unit,
                unitAlpha);
            Assert.Equal(unitAlpha, secondRoleAssignment.ScopeUnitId);

            // Role scope rule and scope consistency.
            var unitScopeRoleAtOrganization = await Assert.ThrowsAsync<
                OrganizationValidationException>(() =>
                AssignRoleAsync(
                    fixture,
                    "org_alpha",
                    unitRoleId,
                    GovernanceHolderKinds.Human,
                    "member_alpha",
                    GovernanceScopeKinds.Organization,
                    null));
            Assert.Equal(
                GovernanceErrorCodes.ScopeNotAllowed,
                unitScopeRoleAtOrganization.Code);
            var unitScopeWithoutUnit = await Assert.ThrowsAsync<OrganizationValidationException>(
                () => fixture.Service.CreateRoleAssignmentAsync(
                    new OrganizationalRoleAssignmentCreate(
                        "org_alpha",
                        roleId,
                        GovernanceHolderKinds.Human,
                        "member_alpha",
                        null,
                        GovernanceScopeKinds.Unit,
                        null,
                        new DateOnly(2026, 1, 1),
                        null,
                        "user_owner"),
                    CancellationToken.None));
            Assert.Equal(GovernanceErrorCodes.ValidationFailed, unitScopeWithoutUnit.Code);

            // Cross-organization unit and holder rejection before write.
            var crossOrgUnit = await Assert.ThrowsAsync<OrganizationValidationException>(() =>
                AssignRoleAsync(
                    fixture,
                    "org_alpha",
                    roleId,
                    GovernanceHolderKinds.Human,
                    "member_alpha",
                    GovernanceScopeKinds.Unit,
                    unitBeta));
            Assert.Equal(GovernanceErrorCodes.UnitNotFound, crossOrgUnit.Code);
            var crossOrgHolder = await Assert.ThrowsAsync<OrganizationValidationException>(() =>
                AssignRoleAsync(
                    fixture,
                    "org_alpha",
                    roleId,
                    GovernanceHolderKinds.Human,
                    "member_beta",
                    GovernanceScopeKinds.Organization,
                    null));
            Assert.Equal(GovernanceErrorCodes.HolderNotFound, crossOrgHolder.Code);
            var badHolderExclusivity = await Assert.ThrowsAsync<OrganizationValidationException>(
                () => fixture.Service.CreateRoleAssignmentAsync(
                    new OrganizationalRoleAssignmentCreate(
                        "org_alpha",
                        roleId,
                        GovernanceHolderKinds.Human,
                        "member_alpha",
                        "agent_alpha",
                        GovernanceScopeKinds.Organization,
                        null,
                        new DateOnly(2026, 1, 1),
                        null,
                        "user_owner"),
                    CancellationToken.None));
            Assert.Equal(GovernanceErrorCodes.ValidationFailed, badHolderExclusivity.Code);

            // Ending preserves the history row and rejects stale versions.
            var stale = await Assert.ThrowsAsync<OrganizationConflictException>(() =>
                fixture.Service.EndRoleAssignmentAsync(
                    new OrganizationalRoleAssignmentEnd(
                        "org_alpha",
                        assignmentId,
                        new DateOnly(2027, 1, 1),
                        99,
                        "user_owner"),
                    CancellationToken.None));
            Assert.Equal(OrganizationErrorCodes.RowVersionConflict, stale.Code);
            var ended = await fixture.Service.EndRoleAssignmentAsync(
                new OrganizationalRoleAssignmentEnd(
                    "org_alpha",
                    assignmentId,
                    new DateOnly(2027, 1, 1),
                    1,
                    "user_owner"),
                CancellationToken.None);
            Assert.Equal(RoleAssignmentStatuses.Ended, ended.Record.Status);
            Assert.Equal(new DateOnly(2027, 1, 1), ended.Record.EffectiveTo);
            Assert.Equal(2, ended.Record.RowVersion);
            var allAssignments = await fixture.Service.ListRoleAssignmentsAsync(
                "org_alpha", roleId, null, null, includeEnded: true, CancellationToken.None);
            Assert.Contains(allAssignments, item => item.AssignmentId == assignmentId);
            var endedAgain = await Assert.ThrowsAsync<OrganizationConflictException>(() =>
                fixture.Service.EndRoleAssignmentAsync(
                    new OrganizationalRoleAssignmentEnd(
                        "org_alpha",
                        assignmentId,
                        new DateOnly(2027, 2, 1),
                        2,
                        "user_owner"),
                    CancellationToken.None));
            Assert.Equal(GovernanceErrorCodes.Archived, endedAgain.Code);

            // Direct responsibility assignments cover all target kinds.
            var byRole = await fixture.Service.CreateResponsibilityAssignmentAsync(
                new ResponsibilityAssignmentCreate(
                    "org_alpha", responsibilityId,
                    ResponsibilityTargetKinds.OrgRole, roleId, null, null, null, null,
                    new DateOnly(2026, 1, 1), null,
                    ResponsibilitySources.Direct, "user_owner"),
                CancellationToken.None);
            responsibilityAssignmentId = byRole.Record.AssignmentId;
            _ = await fixture.Service.CreateResponsibilityAssignmentAsync(
                new ResponsibilityAssignmentCreate(
                    "org_alpha", responsibilityId,
                    ResponsibilityTargetKinds.Unit, null, unitAlpha, null, null, null,
                    new DateOnly(2026, 1, 1), null,
                    ResponsibilitySources.Direct, "user_owner"),
                CancellationToken.None);
            _ = await fixture.Service.CreateResponsibilityAssignmentAsync(
                new ResponsibilityAssignmentCreate(
                    "org_alpha", responsibilityId,
                    ResponsibilityTargetKinds.Position, null, null, "pos_alpha", null, null,
                    new DateOnly(2026, 1, 1), null,
                    ResponsibilitySources.Template, "user_owner"),
                CancellationToken.None);
            _ = await fixture.Service.CreateResponsibilityAssignmentAsync(
                new ResponsibilityAssignmentCreate(
                    "org_alpha", responsibilityId,
                    ResponsibilityTargetKinds.HumanMember, null, null, null, "member_alpha", null,
                    new DateOnly(2026, 1, 1), null,
                    ResponsibilitySources.Direct, "user_owner"),
                CancellationToken.None);
            _ = await fixture.Service.CreateResponsibilityAssignmentAsync(
                new ResponsibilityAssignmentCreate(
                    "org_alpha", responsibilityId,
                    ResponsibilityTargetKinds.Agent, null, null, null, null, "agent_alpha",
                    new DateOnly(2026, 1, 1), null,
                    ResponsibilitySources.Direct, "user_owner"),
                CancellationToken.None);
            var exactTargetMismatch = await Assert.ThrowsAsync<OrganizationValidationException>(
                () => fixture.Service.CreateResponsibilityAssignmentAsync(
                    new ResponsibilityAssignmentCreate(
                        "org_alpha", responsibilityId,
                        ResponsibilityTargetKinds.Position, null, unitAlpha, null, null, null,
                        new DateOnly(2026, 1, 1), null,
                        ResponsibilitySources.Direct, "user_owner"),
                    CancellationToken.None));
            Assert.Equal(GovernanceErrorCodes.ValidationFailed, exactTargetMismatch.Code);
            var crossOrgResponsibilityTarget =
                await Assert.ThrowsAsync<OrganizationValidationException>(() =>
                    fixture.Service.CreateResponsibilityAssignmentAsync(
                        new ResponsibilityAssignmentCreate(
                            "org_alpha", responsibilityId,
                            ResponsibilityTargetKinds.Unit, null, unitBeta, null, null, null,
                            new DateOnly(2026, 1, 1), null,
                            ResponsibilitySources.Direct, "user_owner"),
                        CancellationToken.None));
            Assert.Equal(
                GovernanceErrorCodes.UnitNotFound,
                crossOrgResponsibilityTarget.Code);
            var endedResponsibility = await fixture.Service.EndResponsibilityAssignmentAsync(
                new ResponsibilityAssignmentEnd(
                    "org_alpha",
                    responsibilityAssignmentId,
                    new DateOnly(2027, 1, 1),
                    1,
                    "user_owner"),
                CancellationToken.None);
            Assert.Equal(
                ResponsibilityAssignmentStatuses.Ended,
                endedResponsibility.Record.Status);
            var allResponsibilityAssignments =
                await fixture.Service.ListResponsibilityAssignmentsAsync(
                    "org_alpha", null, null, includeEnded: true, CancellationToken.None);
            Assert.Equal(5, allResponsibilityAssignments.Count);
            Assert.Contains(
                allResponsibilityAssignments,
                item => item.AssignmentId == responsibilityAssignmentId
                    && item.Status == ResponsibilityAssignmentStatuses.Ended);

            // Archived definitions cannot be mapped or assigned.
            var archivedAuthority = await fixture.Service.ArchiveAuthorityAsync(
                new GovernanceDefinitionArchive("org_alpha", authorityId, 1, "user_owner"),
                CancellationToken.None);
            Assert.Equal(GovernanceStatuses.Archived, archivedAuthority.Record.Status);
            var archivedRole = await fixture.Service.ArchiveRoleAsync(
                new GovernanceDefinitionArchive("org_alpha", roleId, 1, "user_owner"),
                CancellationToken.None);
            Assert.Equal(GovernanceStatuses.Archived, archivedRole.Record.Status);
            var archivedResponsibility = await fixture.Service.ArchiveResponsibilityAsync(
                new GovernanceDefinitionArchive(
                    "org_alpha", responsibilityId, 1, "user_owner"),
                CancellationToken.None);
            Assert.Equal(
                GovernanceStatuses.Archived,
                archivedResponsibility.Record.Status);
        }

        // Organization governance never writes the security store.
        Assert.Equal(
            securityHash,
            SHA256.HashData(File.ReadAllBytes(securityPath)));

        Assert.Equal(2, await OrganizationModuleDatabase.PurgeAllDataAsync(
            path, CancellationToken.None));
        foreach (var table in new[]
                 {
                     "organizations", "organization_units", "responsibility_definitions",
                     "organizational_roles", "approval_authorities",
                     "organizational_role_authorities",
                     "organizational_role_responsibilities",
                     "organizational_role_assignments", "responsibility_assignments",
                 })
        {
            Assert.Equal(0L, CountRows(path, table));
        }
    }

    [Fact]
    public async Task Authority_evaluation_enforces_scopes_inheritance_human_boundary_and_explicit_agent_assignment()
    {
        using var database = new SqliteTestDatabase("storyforge-governance-authority");
        await EnsureMigratedAsync(database.DataDirectory);
        var path = DbPath(database.DataDirectory);
        await SeedOrganizationAsync(path, "org_alpha");
        await SeedOrganizationAsync(path, "org_beta");
        var parentUnit = await CreateUnitAsync(path, "org_alpha", null, "Parent");
        var childUnit = await CreateUnitAsync(path, "org_alpha", parentUnit, "Child");
        var otherOrgUnit = await CreateUnitAsync(path, "org_beta", null, "Other");

        using var fixture = new GovernanceFixture(path, "org_alpha");
        fixture.Directory.Members.Add(("org_alpha", "member_alpha"));
        fixture.Directory.Agents.Add(("org_alpha", "agent_alpha"));

        var orgRole = await CreateRoleAsync(
            fixture, "org_alpha", "org.role", GovernanceScopeKinds.Organization);
        var unitRole = await CreateRoleAsync(
            fixture, "org_alpha", "unit.role", GovernanceScopeKinds.Unit);
        var humanAuthority = await CreateAuthorityAsync(
            fixture, "org_alpha", "purchase.approve", requiresHuman: true);
        var inheritedAuthority = await CreateAuthorityAsync(
            fixture, "org_alpha", "leave.approve", requiresHuman: false,
            includeAncestorUnitScopes: true);
        var exactAuthority = await CreateAuthorityAsync(
            fixture, "org_alpha", "expense.approve", requiresHuman: false,
            includeAncestorUnitScopes: false);

        await MapAuthoritiesAsync(
            fixture,
            "org_alpha",
            orgRole.OrgRoleId,
            new RoleAuthorityBinding(humanAuthority.AuthorityId, "{\"max\":1000}"),
            new RoleAuthorityBinding(inheritedAuthority.AuthorityId, null));
        await MapAuthoritiesAsync(
            fixture,
            "org_alpha",
            unitRole.OrgRoleId,
            new RoleAuthorityBinding(exactAuthority.AuthorityId, null));

        // No governance assignment means no authority, even for an existing member.
        var noAssignment = await fixture.Service.CheckAuthorityAsync(
            new AuthorityCheckRequest(
                "org_alpha",
                GovernanceHolderKinds.Human,
                "member_alpha",
                "purchase.approve",
                GovernanceScopeKinds.Organization,
                null,
                null,
                "user_owner"),
            CancellationToken.None);
        Assert.False(noAssignment.Allowed);
        Assert.Equal(GovernanceDecisionReasonCodes.ActorNotAssigned, noAssignment.ReasonCode);

        var humanOrgAssignment = await AssignRoleAsync(
            fixture,
            "org_alpha",
            orgRole.OrgRoleId,
            GovernanceHolderKinds.Human,
            "member_alpha",
            GovernanceScopeKinds.Organization,
            null);
        var allowedHuman = await fixture.Service.CheckAuthorityAsync(
            new AuthorityCheckRequest(
                "org_alpha",
                GovernanceHolderKinds.Human,
                "member_alpha",
                "purchase.approve",
                GovernanceScopeKinds.Organization,
                null,
                "{\"amount\":250}",
                "user_owner"),
            CancellationToken.None);
        Assert.True(allowedHuman.Allowed);
        Assert.Equal(GovernanceDecisionReasonCodes.Allowed, allowedHuman.ReasonCode);
        Assert.Equal(humanOrgAssignment.AssignmentId, allowedHuman.MatchedAssignmentId);
        Assert.Equal("{\"max\":1000}", allowedHuman.ConstraintJson);
        Assert.Equal("{\"amount\":250}", allowedHuman.ConstraintsJson);

        // Constraints are metadata only and never change the authority decision.
        var overBoundary = await fixture.Service.CheckAuthorityAsync(
            new AuthorityCheckRequest(
                "org_alpha",
                GovernanceHolderKinds.Human,
                "member_alpha",
                "purchase.approve",
                GovernanceScopeKinds.Organization,
                null,
                "{\"amount\":5000}",
                "user_owner"),
            CancellationToken.None);
        Assert.True(overBoundary.Allowed);
        Assert.Equal("{\"amount\":5000}", overBoundary.ConstraintsJson);
        Assert.Contains(
            overBoundary.DecisionTrace,
            line => line.Contains("metadata only", StringComparison.Ordinal));

        // Organization-scoped role does not cover a unit target.
        var orgRoleUnitTarget = await fixture.Service.CheckAuthorityAsync(
            new AuthorityCheckRequest(
                "org_alpha",
                GovernanceHolderKinds.Human,
                "member_alpha",
                "purchase.approve",
                GovernanceScopeKinds.Unit,
                parentUnit,
                null,
                "user_owner"),
            CancellationToken.None);
        Assert.False(orgRoleUnitTarget.Allowed);
        Assert.Equal(GovernanceDecisionReasonCodes.ScopeNotCovered, orgRoleUnitTarget.ReasonCode);

        // Agent with the same role but only a human assignment has no authority.
        var agentWithoutOwnAssignment = await fixture.Service.CheckAuthorityAsync(
            new AuthorityCheckRequest(
                "org_alpha",
                GovernanceHolderKinds.Agent,
                "agent_alpha",
                "leave.approve",
                GovernanceScopeKinds.Organization,
                null,
                null,
                "user_owner"),
            CancellationToken.None);
        Assert.False(agentWithoutOwnAssignment.Allowed);
        Assert.Equal(
            GovernanceDecisionReasonCodes.ActorNotAssigned,
            agentWithoutOwnAssignment.ReasonCode);

        var agentAssignment = await AssignRoleAsync(
            fixture,
            "org_alpha",
            orgRole.OrgRoleId,
            GovernanceHolderKinds.Agent,
            "agent_alpha",
            GovernanceScopeKinds.Organization,
            null);
        var requiresHuman = await fixture.Service.CheckAuthorityAsync(
            new AuthorityCheckRequest(
                "org_alpha",
                GovernanceHolderKinds.Agent,
                "agent_alpha",
                "purchase.approve",
                GovernanceScopeKinds.Organization,
                null,
                null,
                "user_owner"),
            CancellationToken.None);
        Assert.False(requiresHuman.Allowed);
        Assert.Equal(GovernanceDecisionReasonCodes.RequiresHuman, requiresHuman.ReasonCode);
        var agentAllowed = await fixture.Service.CheckAuthorityAsync(
            new AuthorityCheckRequest(
                "org_alpha",
                GovernanceHolderKinds.Agent,
                "agent_alpha",
                "leave.approve",
                GovernanceScopeKinds.Organization,
                null,
                null,
                "user_owner"),
            CancellationToken.None);
        Assert.True(agentAllowed.Allowed);
        Assert.Equal(agentAssignment.AssignmentId, agentAllowed.MatchedAssignmentId);

        // Unit scope: exact unit works, child needs the explicit inheritance flag,
        // organization target is never covered by a unit assignment.
        var unitAssignment = await AssignRoleAsync(
            fixture,
            "org_alpha",
            unitRole.OrgRoleId,
            GovernanceHolderKinds.Human,
            "member_alpha",
            GovernanceScopeKinds.Unit,
            parentUnit);
        var exactUnit = await fixture.Service.CheckAuthorityAsync(
            new AuthorityCheckRequest(
                "org_alpha",
                GovernanceHolderKinds.Human,
                "member_alpha",
                "expense.approve",
                GovernanceScopeKinds.Unit,
                parentUnit,
                null,
                "user_owner"),
            CancellationToken.None);
        Assert.True(exactUnit.Allowed);
        Assert.Equal(unitAssignment.AssignmentId, exactUnit.MatchedAssignmentId);
        var childWithoutInheritance = await fixture.Service.CheckAuthorityAsync(
            new AuthorityCheckRequest(
                "org_alpha",
                GovernanceHolderKinds.Human,
                "member_alpha",
                "expense.approve",
                GovernanceScopeKinds.Unit,
                childUnit,
                null,
                "user_owner"),
            CancellationToken.None);
        Assert.False(childWithoutInheritance.Allowed);
        Assert.Equal(
            GovernanceDecisionReasonCodes.ScopeNotCovered,
            childWithoutInheritance.ReasonCode);
        var unitRoleOrganizationTarget = await fixture.Service.CheckAuthorityAsync(
            new AuthorityCheckRequest(
                "org_alpha",
                GovernanceHolderKinds.Human,
                "member_alpha",
                "expense.approve",
                GovernanceScopeKinds.Organization,
                null,
                null,
                "user_owner"),
            CancellationToken.None);
        Assert.False(unitRoleOrganizationTarget.Allowed);
        Assert.Equal(
            GovernanceDecisionReasonCodes.ScopeNotCovered,
            unitRoleOrganizationTarget.ReasonCode);

        // Inheritance is enabled only on the authority definition.
        await MapAuthoritiesAsync(
            fixture,
            "org_alpha",
            unitRole.OrgRoleId,
            new RoleAuthorityBinding(inheritedAuthority.AuthorityId, null),
            new RoleAuthorityBinding(exactAuthority.AuthorityId, null));
        var childWithInheritance = await fixture.Service.CheckAuthorityAsync(
            new AuthorityCheckRequest(
                "org_alpha",
                GovernanceHolderKinds.Human,
                "member_alpha",
                "leave.approve",
                GovernanceScopeKinds.Unit,
                childUnit,
                null,
                "user_owner"),
            CancellationToken.None);
        Assert.True(childWithInheritance.Allowed);
        Assert.Equal(unitAssignment.AssignmentId, childWithInheritance.MatchedAssignmentId);

        // Missing and cross-organization target units are denied.
        var missingUnit = await fixture.Service.CheckAuthorityAsync(
            new AuthorityCheckRequest(
                "org_alpha",
                GovernanceHolderKinds.Human,
                "member_alpha",
                "leave.approve",
                GovernanceScopeKinds.Unit,
                "unit_missing",
                null,
                "user_owner"),
            CancellationToken.None);
        Assert.False(missingUnit.Allowed);
        Assert.Equal(GovernanceDecisionReasonCodes.UnitNotFound, missingUnit.ReasonCode);
        var crossOrgUnit = await fixture.Service.CheckAuthorityAsync(
            new AuthorityCheckRequest(
                "org_alpha",
                GovernanceHolderKinds.Human,
                "member_alpha",
                "leave.approve",
                GovernanceScopeKinds.Unit,
                otherOrgUnit,
                null,
                "user_owner"),
            CancellationToken.None);
        Assert.False(crossOrgUnit.Allowed);
        Assert.Equal(GovernanceDecisionReasonCodes.UnitNotFound, crossOrgUnit.ReasonCode);

        // Effective dates: ended assignments stop granting after effectiveTo.
        var ended = await fixture.Service.EndRoleAssignmentAsync(
            new OrganizationalRoleAssignmentEnd(
                "org_alpha",
                unitAssignment.AssignmentId,
                new DateOnly(2027, 1, 1),
                1,
                "user_owner"),
            CancellationToken.None);
        Assert.Equal(RoleAssignmentStatuses.Ended, ended.Record.Status);
        var beforeEnd = await fixture.Service.CheckAuthorityAsync(
            new AuthorityCheckRequest(
                "org_alpha",
                GovernanceHolderKinds.Human,
                "member_alpha",
                "expense.approve",
                GovernanceScopeKinds.Unit,
                parentUnit,
                null,
                "user_owner",
                new DateOnly(2026, 12, 31)),
            CancellationToken.None);
        Assert.True(beforeEnd.Allowed);
        var afterEnd = await fixture.Service.CheckAuthorityAsync(
            new AuthorityCheckRequest(
                "org_alpha",
                GovernanceHolderKinds.Human,
                "member_alpha",
                "expense.approve",
                GovernanceScopeKinds.Unit,
                parentUnit,
                null,
                "user_owner",
                new DateOnly(2027, 1, 1)),
            CancellationToken.None);
        Assert.False(afterEnd.Allowed);

        // Unknown and archived authorities deny cleanly.
        var unknown = await fixture.Service.CheckAuthorityAsync(
            new AuthorityCheckRequest(
                "org_alpha",
                GovernanceHolderKinds.Human,
                "member_alpha",
                "unknown.approve",
                GovernanceScopeKinds.Organization,
                null,
                null,
                "user_owner"),
            CancellationToken.None);
        Assert.False(unknown.Allowed);
        Assert.Equal(GovernanceDecisionReasonCodes.AuthorityNotFound, unknown.ReasonCode);
        _ = await fixture.Service.ArchiveAuthorityAsync(
            new GovernanceDefinitionArchive(
                "org_alpha", humanAuthority.AuthorityId, 1, "user_owner"),
            CancellationToken.None);
        var archived = await fixture.Service.CheckAuthorityAsync(
            new AuthorityCheckRequest(
                "org_alpha",
                GovernanceHolderKinds.Human,
                "member_alpha",
                "purchase.approve",
                GovernanceScopeKinds.Organization,
                null,
                null,
                "user_owner"),
            CancellationToken.None);
        Assert.False(archived.Allowed);
        Assert.Equal(GovernanceDecisionReasonCodes.AuthorityInactive, archived.ReasonCode);
    }

    private static long CountRows(string databasePath, string table)
    {
        using var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = databasePath,
                Pooling = false,
            }.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT COUNT(*) FROM {table};";
        return Convert.ToInt64(command.ExecuteScalar());
    }
}
