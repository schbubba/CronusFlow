using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using StoryForge.Data;
using StoryForge.Workforce;
using StoryForge.Workforce.Data;
using Xunit;

namespace StoryForge.Tests;

[Collection("EfCorePersistenceSequential")]
public sealed class WorkforceServiceTests
{
    private static readonly DateTimeOffset Now =
        new(2026, 12, 29, 10, 0, 0, TimeSpan.Zero);

    private static string DbPath(string dataDirectory) =>
        Path.Combine(dataDirectory, WorkforceModuleDatabase.DatabaseFileName);

    private static async Task<WorkforceScope> OpenScopeAsync(string dataDirectory)
    {
        var coordinator = new StoryForgeMigrationCoordinator(
            new StoryForgeDataOptions(StoryForgeDataProvider.Sqlite, dataDirectory));
        await coordinator.MigrateAsync(
                [WorkforceModuleDatabase.CreateDescriptor()],
                CancellationToken.None)
            .ConfigureAwait(false);
        var path = DbPath(dataDirectory);
        var services = new ServiceCollection();
        services.AddWorkforceData(path);
        var provider = services.BuildServiceProvider();
        var scope = provider.CreateScope();
        var clock = new FixedClock(Now);
        var audit = new RecordingAuditSink();
        var members = new WorkforceMemberService(
            scope.ServiceProvider.GetRequiredService<IWorkforceMemberRepository>(),
            clock,
            audit);
        var agents = new WorkforceAgentService(
            scope.ServiceProvider.GetRequiredService<IWorkforceAgentRepository>(),
            clock);
        var jobs = new WorkforceJobService(
            scope.ServiceProvider.GetRequiredService<IWorkforceJobRepository>(),
            clock);
        return new WorkforceScope(provider, scope, members, agents, jobs, path, audit);
    }

    [Fact]
    public async Task Human_member_links_engagements_contacts_and_tenant_isolation_are_enforced()
    {
        using var database = new SqliteTestDatabase("storyforge-workforce-members");
        await using var wf = await OpenScopeAsync(database.DataDirectory);
        const string org = "org_alpha";
        const string otherOrg = "org_beta";

        var created = await wf.Members.CreateMemberAsync(
            new HumanMemberCreate(
                org,
                "Ada",
                "Lovelace",
                null,
                EngagementTypes.Employee,
                new DateOnly(2026, 1, 1),
                null,
                null,
                "user_owner"),
            CancellationToken.None);
        Assert.Equal("Ada Lovelace", created.Record.DisplayName);
        Assert.Null(created.Record.UserId);
        Assert.Equal("workforce.member.created", created.Event.EventType);

        var linked = await wf.Members.LinkUserAsync(
            new HumanMemberLinkUser(org, created.Record.MemberId, "user_ada", 1, "user_owner"),
            CancellationToken.None);
        Assert.Equal("user_ada", linked.Record.UserId);
        Assert.Equal("link_user", linked.Event.Action);
        Assert.Contains(
            wf.Audit.Events,
            item => item.EventType == "workforce.member.user_linked"
                && item.EntityId == created.Record.MemberId);

        var duplicateLink = await Assert.ThrowsAsync<WorkforceConflictException>(() =>
            wf.Members.CreateMemberAsync(
                new HumanMemberCreate(
                    org,
                    "Ada",
                    "Second",
                    null,
                    null,
                    null,
                    null,
                    "user_ada",
                    "user_owner"),
                CancellationToken.None));
        Assert.Equal(WorkforceErrorCodes.ActiveUserLinkExists, duplicateLink.Code);

        var secondMember = await wf.Members.CreateMemberAsync(
            new HumanMemberCreate(
                org,
                "Bob",
                null,
                null,
                null,
                null,
                null,
                null,
                "user_owner"),
            CancellationToken.None);
        var secondLink = Assert.ThrowsAsync<WorkforceConflictException>(() =>
            wf.Members.LinkUserAsync(
                new HumanMemberLinkUser(
                    org,
                    secondMember.Record.MemberId,
                    "user_ada",
                    1,
                    "user_owner"),
                CancellationToken.None));
        Assert.Equal(WorkforceErrorCodes.ActiveUserLinkExists, (await secondLink).Code);

        // Same user in another organization is a separate member row.
        var other = await wf.Members.CreateMemberAsync(
            new HumanMemberCreate(
                otherOrg,
                "Ada",
                "Lovelace",
                null,
                null,
                null,
                null,
                "user_ada",
                "user_owner"),
            CancellationToken.None);
        Assert.Equal("user_ada", other.Record.UserId);

        var engagement = await wf.Members.AddEngagementAsync(
            new MemberEngagementCreate(
                org,
                created.Record.MemberId,
                EngagementTypes.Contractor,
                new DateOnly(2026, 1, 1),
                null,
                "Engineer",
                "user_owner"),
            CancellationToken.None);
        Assert.Equal(EngagementStatuses.Active, engagement.Record.Status);

        var overlap = await Assert.ThrowsAsync<WorkforceConflictException>(() =>
            wf.Members.AddEngagementAsync(
                new MemberEngagementCreate(
                    org,
                    created.Record.MemberId,
                    EngagementTypes.Contractor,
                    new DateOnly(2026, 6, 1),
                    null,
                    null,
                    "user_owner"),
                CancellationToken.None));
        Assert.Equal(WorkforceErrorCodes.EngagementOverlap, overlap.Code);

        var ended = await wf.Members.EndEngagementAsync(
            new MemberEngagementEnd(
                org,
                engagement.Record.EngagementId,
                new DateOnly(2026, 12, 31),
                "Contract complete",
                1,
                "user_owner"),
            CancellationToken.None);
        Assert.Equal(EngagementStatuses.Ended, ended.Record.Status);
        Assert.Equal(new DateOnly(2026, 12, 31), ended.Record.EndDate);

        var next = await wf.Members.AddEngagementAsync(
            new MemberEngagementCreate(
                org,
                created.Record.MemberId,
                EngagementTypes.Employee,
                new DateOnly(2027, 1, 1),
                null,
                null,
                "user_owner"),
            CancellationToken.None);
        Assert.Equal(EngagementStatuses.Future, next.Record.Status);

        var primaryOne = await wf.Members.AddContactPointAsync(
            new MemberContactPointCreate(
                org,
                created.Record.MemberId,
                ContactPointKinds.WorkEmail,
                "ada@example.test",
                true,
                "user_owner"),
            CancellationToken.None);
        var primaryTwo = await wf.Members.AddContactPointAsync(
            new MemberContactPointCreate(
                org,
                created.Record.MemberId,
                ContactPointKinds.WorkEmail,
                "ada2@example.test",
                true,
                "user_owner"),
            CancellationToken.None);
        var contacts = await wf.Members.ListContactPointsAsync(
            org,
            created.Record.MemberId,
            CancellationToken.None);
        Assert.Equal(2, contacts.Count);
        Assert.False(contacts.Single(c => c.ContactPointId == primaryOne.Record.ContactPointId).IsPrimary);
        Assert.True(contacts.Single(c => c.ContactPointId == primaryTwo.Record.ContactPointId).IsPrimary);

        var memberEnded = await wf.Members.EndMemberAsync(
            new HumanMemberEnd(
                org,
                created.Record.MemberId,
                new DateOnly(2026, 12, 31),
                "Left company",
                2,
                "user_owner"),
            CancellationToken.None);
        Assert.Equal(WorkforceMemberStatuses.Ended, memberEnded.Record.Status);
        var engagementsAfterEnd = await wf.Members.ListEngagementsAsync(
            org,
            created.Record.MemberId,
            CancellationToken.None);
        Assert.DoesNotContain(
            engagementsAfterEnd,
            item => item.Status is EngagementStatuses.Active or EngagementStatuses.Future);
        var futureAfterEnd = engagementsAfterEnd.Single(
            item => item.EngagementId == next.Record.EngagementId);
        Assert.Equal(EngagementStatuses.Cancelled, futureAfterEnd.Status);
        Assert.Null(futureAfterEnd.EndDate);
        Assert.DoesNotContain(
            await wf.Members.ListMembersAsync(org, false, CancellationToken.None),
            member => member.MemberId == created.Record.MemberId);
        Assert.Contains(
            await wf.Members.ListMembersAsync(org, true, CancellationToken.None),
            member => member.MemberId == created.Record.MemberId);

        Assert.Null(await wf.Members.GetMemberAsync(
            otherOrg,
            created.Record.MemberId,
            CancellationToken.None));
        Assert.DoesNotContain(
            await wf.Members.ListMembersAsync(otherOrg, true, CancellationToken.None),
            member => member.OrganizationId == org);
    }

    [Fact]
    public async Task Linking_and_unlinking_member_user_emits_audit_events()
    {
        using var database = new SqliteTestDatabase("storyforge-workforce-link-audit");
        await using var wf = await OpenScopeAsync(database.DataDirectory);
        const string org = "org_alpha";
        var created = await wf.Members.CreateMemberAsync(
            new HumanMemberCreate(
                org,
                "Grace",
                "Hopper",
                null,
                null,
                null,
                null,
                null,
                "user_owner"),
            CancellationToken.None);
        await wf.Members.LinkUserAsync(
            new HumanMemberLinkUser(org, created.Record.MemberId, "user_grace", 1, "user_owner"),
            CancellationToken.None);
        await wf.Members.LinkUserAsync(
            new HumanMemberLinkUser(org, created.Record.MemberId, null, 2, "user_owner"),
            CancellationToken.None);
        Assert.Contains(
            wf.Audit.Events,
            item => item.EventType == "workforce.member.user_linked"
                && item.Action == "link_user"
                && item.ActorPrincipalId == "user_owner");
        Assert.Contains(
            wf.Audit.Events,
            item => item.EventType == "workforce.member.user_unlinked"
                && item.Action == "unlink_user"
                && item.ActorPrincipalId == "user_owner");
    }

    [Fact]
    public async Task Link_user_rolls_back_member_when_audit_sink_fails()
    {
        using var database = new SqliteTestDatabase("storyforge-workforce-link-rollback");
        await EnsureMigratedAsync(database.DataDirectory);
        await using var provider = BuildWorkforceProvider(database.DataDirectory);
        using var scope = provider.CreateScope();
        var repository = scope.ServiceProvider.GetRequiredService<IWorkforceMemberRepository>();
        var clock = new FixedClock(Now);
        var created = await new WorkforceMemberService(repository, clock).CreateMemberAsync(
            new HumanMemberCreate(
                "org_alpha",
                "Ada",
                "Lovelace",
                null,
                null,
                null,
                null,
                null,
                "user_owner"),
            CancellationToken.None);
        var failing = new WorkforceMemberService(repository, clock, new ThrowingAuditSink());
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            failing.LinkUserAsync(
                new HumanMemberLinkUser(
                    "org_alpha",
                    created.Record.MemberId,
                    "user_ada",
                    1,
                    "user_owner"),
                CancellationToken.None));
        var afterFailure = await repository.GetMemberAsync(
            "org_alpha",
            created.Record.MemberId,
            CancellationToken.None);
        Assert.NotNull(afterFailure);
        Assert.Null(afterFailure!.UserId);
        Assert.Equal(3, afterFailure.RowVersion);
        await new WorkforceMemberService(repository, clock).LinkUserAsync(
            new HumanMemberLinkUser(
                "org_alpha",
                created.Record.MemberId,
                "user_ada",
                3,
                "user_owner"),
            CancellationToken.None);
    }

    private static async Task EnsureMigratedAsync(string dataDirectory)
    {
        var coordinator = new StoryForgeMigrationCoordinator(
            new StoryForgeDataOptions(StoryForgeDataProvider.Sqlite, dataDirectory));
        await coordinator.MigrateAsync(
                [WorkforceModuleDatabase.CreateDescriptor()],
                CancellationToken.None)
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

    [Fact]
    public async Task Agents_support_lifecycle_bindings_capabilities_and_replacement()
    {
        using var database = new SqliteTestDatabase("storyforge-workforce-agents");
        await using var wf = await OpenScopeAsync(database.DataDirectory);
        const string org = "org_alpha";

        var definition = await wf.Agents.CreateDefinitionAsync(
            new AgentDefinitionCreate(org, "doc-analyst", "Document analyst", "Analyzes docs", "1.0.0", "user_owner"),
            CancellationToken.None);
        Assert.Equal(AgentDefinitionStatuses.Draft, definition.Record.Status);
        Assert.Equal("1.0.0", definition.Record.DefinitionVersion);

        var missingPurpose = Assert.ThrowsAsync<WorkforceValidationException>(() =>
            wf.Agents.CreateDefinitionAsync(
                new AgentDefinitionCreate(org, "doc-analyst", "Document analyst", " ", "2.0.0", "user_owner"),
                CancellationToken.None));
        Assert.Contains("purpose", (await missingPurpose).Message, StringComparison.OrdinalIgnoreCase);

        var secondVersion = await wf.Agents.CreateDefinitionAsync(
            new AgentDefinitionCreate(org, "doc-analyst", "Document analyst v2", "Analyzes docs", "2.0.0", "user_owner"),
            CancellationToken.None);
        Assert.Equal("2.0.0", secondVersion.Record.DefinitionVersion);
        var duplicateVersion = Assert.ThrowsAsync<WorkforceConflictException>(() =>
            wf.Agents.CreateDefinitionAsync(
                new AgentDefinitionCreate(org, "doc-analyst", "Document analyst", "Analyzes docs", "1.0.0", "user_owner"),
                CancellationToken.None));
        Assert.Equal(WorkforceErrorCodes.AlreadyExists, (await duplicateVersion).Code);

        var draftProvision = Assert.ThrowsAsync<WorkforceConflictException>(() =>
            wf.Agents.ProvisionAgentAsync(
                new AgentProvision(org, definition.Record.DefinitionId, "Analyst", null, null, "user_owner"),
                CancellationToken.None));
        Assert.Contains("published", (await draftProvision).Message, StringComparison.OrdinalIgnoreCase);

        var published = await wf.Agents.PublishDefinitionAsync(
            new AgentDefinitionStatusChange(org, definition.Record.DefinitionId, 1, "user_owner"),
            CancellationToken.None);
        Assert.Equal(AgentDefinitionStatuses.Published, published.Record.Status);

        var agentOne = await wf.Agents.ProvisionAgentAsync(
            new AgentProvision(
                org,
                definition.Record.DefinitionId,
                "Analyst One",
                new DateOnly(2026, 1, 1),
                "agent_security_1",
                "user_owner"),
            CancellationToken.None);
        Assert.Equal(AgentLifecycles.Provisioned, agentOne.Record.Lifecycle);

        var active = await wf.Agents.ActivateAgentAsync(
            new AgentStateChange(org, agentOne.Record.AgentId, 1, "user_owner"),
            CancellationToken.None);
        Assert.Equal(AgentLifecycles.Active, active.Record.Lifecycle);

        var suspended = await wf.Agents.SuspendAgentAsync(
            new AgentStateChange(org, agentOne.Record.AgentId, 2, "user_owner", "Maintenance"),
            CancellationToken.None);
        Assert.Equal(AgentLifecycles.Suspended, suspended.Record.Lifecycle);
        Assert.Equal("Maintenance", suspended.Record.SuspendedReason);

        var resumed = await wf.Agents.ResumeAgentAsync(
            new AgentStateChange(org, agentOne.Record.AgentId, 3, "user_owner"),
            CancellationToken.None);
        Assert.Equal(AgentLifecycles.Active, resumed.Record.Lifecycle);

        var capability = await wf.Agents.AddCapabilityAsync(
            new AgentCapabilityChange(org, agentOne.Record.AgentId, "documents.summarize", "user_owner"),
            CancellationToken.None);
        Assert.Equal("documents.summarize", capability.Record.CapabilityCode);
        Assert.DoesNotContain("documents.summarize", StoryForge.App.Security.RbacPermissions.All);

        var binding = await wf.Agents.BindServiceIdentityAsync(
            new AgentBindServiceIdentity(org, agentOne.Record.AgentId, "svc_legacy", AgentBindingRoles.Execution, "user_owner"),
            CancellationToken.None);
        Assert.Null(binding.Record.UnboundAt);

        var agentTwo = await wf.Agents.ProvisionAgentAsync(
            new AgentProvision(org, definition.Record.DefinitionId, "Analyst Two", null, null, "user_owner"),
            CancellationToken.None);
        await wf.Agents.ActivateAgentAsync(
            new AgentStateChange(org, agentTwo.Record.AgentId, 1, "user_owner"),
            CancellationToken.None);
        var rebound = await wf.Agents.BindServiceIdentityAsync(
            new AgentBindServiceIdentity(org, agentTwo.Record.AgentId, "svc_legacy", AgentBindingRoles.Execution, "user_owner"),
            CancellationToken.None);
        Assert.Null(rebound.Record.UnboundAt);
        var oldBindings = await wf.Agents.ListBindingsAsync(org, agentOne.Record.AgentId, CancellationToken.None);
        Assert.Contains(oldBindings, item => item.BindingId == binding.Record.BindingId && item.UnboundAt is not null);

        var agentThree = await wf.Agents.ProvisionAgentAsync(
            new AgentProvision(org, definition.Record.DefinitionId, "Analyst Three", null, null, "user_owner"),
            CancellationToken.None);
        await wf.Agents.ActivateAgentAsync(
            new AgentStateChange(org, agentThree.Record.AgentId, 1, "user_owner"),
            CancellationToken.None);
        var replaced = await wf.Agents.ReplaceAgentAsync(
            new AgentReplace(org, agentOne.Record.AgentId, agentThree.Record.AgentId, 4, "user_owner", "Upgrade"),
            CancellationToken.None);
        Assert.Equal(AgentLifecycles.Retired, replaced.Record.Lifecycle);
        Assert.Equal(agentThree.Record.AgentId, replaced.Record.SupersededByAgentId);
        var events = await wf.Agents.ListLifecycleEventsAsync(org, agentOne.Record.AgentId, CancellationToken.None);
        Assert.Contains(events, item => item.EventType == AgentLifecycleEventTypes.Suspended);
        Assert.Contains(events, item => item.EventType == AgentLifecycleEventTypes.Replaced && item.Reason == "Upgrade");
        Assert.NotNull(await wf.Agents.GetAgentAsync(org, agentOne.Record.AgentId, CancellationToken.None));

        var bindRetired = Assert.ThrowsAsync<WorkforceConflictException>(() =>
            wf.Agents.BindServiceIdentityAsync(
                new AgentBindServiceIdentity(org, agentOne.Record.AgentId, "svc_other", AgentBindingRoles.Execution, "user_owner"),
                CancellationToken.None));
        Assert.Equal(WorkforceErrorCodes.AgentRetired, (await bindRetired).Code);
        var assignRetired = Assert.ThrowsAsync<WorkforceConflictException>(() =>
            wf.Agents.AssignAgentAsync(
                new AgentAssignmentCreate(org, agentOne.Record.AgentId, AgentAssignmentTargetKinds.Unit, "unit_1", new DateOnly(2026, 1, 1), null, "user_owner"),
                CancellationToken.None));
        Assert.Equal(WorkforceErrorCodes.AgentRetired, (await assignRetired).Code);

        var assignment = await wf.Agents.AssignAgentAsync(
            new AgentAssignmentCreate(org, agentThree.Record.AgentId, AgentAssignmentTargetKinds.Unit, "unit_1", new DateOnly(2026, 1, 1), null, "user_owner"),
            CancellationToken.None);
        Assert.Equal(AgentAssignmentStatuses.Active, assignment.Record.Status);
        var ended = await wf.Agents.EndAssignmentAsync(
            new AgentAssignmentEnd(org, assignment.Record.AgentAssignmentId, new DateOnly(2026, 2, 1), 1, "user_owner"),
            CancellationToken.None);
        Assert.Equal(AgentAssignmentStatuses.Ended, ended.Record.Status);
    }

    [Fact]
    public async Task Job_definitions_have_duties_and_effective_dated_immutable_versions()
    {
        using var database = new SqliteTestDatabase("storyforge-workforce-jobs");
        await using var wf = await OpenScopeAsync(database.DataDirectory);
        const string org = "org_alpha";

        var definition = await wf.Jobs.CreateDefinitionAsync(
            new JobDefinitionCreate(org, "ENG-1", "Engineering", "user_owner"),
            CancellationToken.None);
        var duplicate = Assert.ThrowsAsync<WorkforceConflictException>(() =>
            wf.Jobs.CreateDefinitionAsync(
                new JobDefinitionCreate(org, "ENG-1", null, "user_owner"),
                CancellationToken.None));
        Assert.Equal(WorkforceErrorCodes.AlreadyExists, (await duplicate).Code);

        var versionOne = await wf.Jobs.CreateVersionAsync(
            new JobVersionCreate(
                org,
                definition.Record.JobDefinitionId,
                1,
                "Engineer I",
                "Junior",
                "Builds things",
                "C#",
                new DateOnly(2026, 1, 1),
                null,
                ["Write code", "Review code"],
                "user_owner"),
            CancellationToken.None);
        Assert.Equal(JobVersionStatuses.Draft, versionOne.Record.Version.Status);
        Assert.Equal(2, versionOne.Record.Duties.Count);

        var updated = await wf.Jobs.UpdateDraftVersionAsync(
            new JobVersionUpdateDraft(
                org,
                versionOne.Record.Version.JobVersionId,
                "Engineer I",
                "Junior",
                "Builds reliable things",
                "C#",
                new DateOnly(2026, 1, 1),
                null,
                ["Write code", "Review code", "Document"],
                1,
                "user_owner"),
            CancellationToken.None);
        Assert.Equal(3, updated.Record.Duties.Count);
        Assert.Equal(2, updated.Record.Version.RowVersion);

        var publishedOne = await wf.Jobs.PublishVersionAsync(
            new JobVersionPublish(org, versionOne.Record.Version.JobVersionId, 2, "user_owner"),
            CancellationToken.None);
        Assert.Equal(JobVersionStatuses.Active, publishedOne.Record.Version.Status);

        var immutable = Assert.ThrowsAsync<WorkforceConflictException>(() =>
            wf.Jobs.UpdateDraftVersionAsync(
                new JobVersionUpdateDraft(
                    org,
                    versionOne.Record.Version.JobVersionId,
                    "Changed",
                    null,
                    null,
                    null,
                    new DateOnly(2026, 1, 1),
                    null,
                    ["Changed"],
                    3,
                    "user_owner"),
                CancellationToken.None));
        Assert.Equal(WorkforceErrorCodes.JobPublishedImmutable, (await immutable).Code);

        var versionTwo = await wf.Jobs.CreateVersionAsync(
            new JobVersionCreate(
                org,
                definition.Record.JobDefinitionId,
                2,
                "Engineer II",
                "Senior",
                "Leads delivery",
                "C#",
                new DateOnly(2026, 7, 1),
                null,
                ["Lead code"],
                "user_owner"),
            CancellationToken.None);
        var publishedTwo = await wf.Jobs.PublishVersionAsync(
            new JobVersionPublish(org, versionTwo.Record.Version.JobVersionId, 1, "user_owner"),
            CancellationToken.None);
        Assert.Equal(JobVersionStatuses.Active, publishedTwo.Record.Version.Status);

        var firstNow = await wf.Jobs.GetVersionAsync(
            org,
            versionOne.Record.Version.JobVersionId,
            CancellationToken.None);
        Assert.NotNull(firstNow);
        Assert.Equal(JobVersionStatuses.Retired, firstNow!.Version.Status);
        Assert.Equal(new DateOnly(2026, 6, 30), firstNow.Version.EffectiveTo);

        var atMarch = await wf.Jobs.GetVersionAtDateAsync(
            org,
            definition.Record.JobDefinitionId,
            new DateOnly(2026, 3, 1),
            CancellationToken.None);
        Assert.NotNull(atMarch);
        Assert.Equal(1, atMarch!.Version.VersionNo);
        Assert.Equal(3, atMarch.Duties.Count);

        var atSeptember = await wf.Jobs.GetVersionAtDateAsync(
            org,
            definition.Record.JobDefinitionId,
            new DateOnly(2026, 9, 1),
            CancellationToken.None);
        Assert.NotNull(atSeptember);
        Assert.Equal(2, atSeptember!.Version.VersionNo);

        var ended = await wf.Jobs.EndVersionAsync(
            new JobVersionEnd(org, versionTwo.Record.Version.JobVersionId, new DateOnly(2026, 12, 31), 2, "user_owner"),
            CancellationToken.None);
        Assert.Equal(JobVersionStatuses.Retired, ended.Record.Version.Status);
        Assert.Null(await wf.Jobs.GetVersionAtDateAsync(
            org,
            definition.Record.JobDefinitionId,
            new DateOnly(2027, 1, 1),
            CancellationToken.None));

        var versionThree = await wf.Jobs.CreateVersionAsync(
            new JobVersionCreate(
                org,
                definition.Record.JobDefinitionId,
                3,
                "Engineer III",
                null,
                null,
                null,
                new DateOnly(2026, 9, 1),
                null,
                [],
                "user_owner"),
            CancellationToken.None);
        var overlap = Assert.ThrowsAsync<WorkforceConflictException>(() =>
            wf.Jobs.PublishVersionAsync(
                new JobVersionPublish(
                    org,
                    versionThree.Record.Version.JobVersionId,
                    1,
                    "user_owner"),
                CancellationToken.None));
        Assert.Equal(WorkforceErrorCodes.JobVersionOverlap, (await overlap).Code);

        var archived = await wf.Jobs.ArchiveDefinitionAsync(
            new JobDefinitionStatusChange(org, definition.Record.JobDefinitionId, 1, "user_owner"),
            CancellationToken.None);
        Assert.Equal(JobDefinitionStatuses.Archived, archived.Record.Status);
        var archivedVersion = Assert.ThrowsAsync<WorkforceConflictException>(() =>
            wf.Jobs.CreateVersionAsync(
                new JobVersionCreate(
                    org,
                    definition.Record.JobDefinitionId,
                    4,
                    "Engineer III",
                    null,
                    null,
                    null,
                    new DateOnly(2027, 1, 1),
                    null,
                    [],
                    "user_owner"),
                CancellationToken.None));
        Assert.Equal(WorkforceErrorCodes.JobArchived, (await archivedVersion).Code);
    }

    [Fact]
    public async Task Schema_validates_and_owner_purge_clears_rows_and_restores_append_only_trigger()
    {
        using var database = new SqliteTestDatabase("storyforge-workforce-schema");
        await using var wf = await OpenScopeAsync(database.DataDirectory);
        const string org = "org_alpha";
        var definition = await wf.Agents.CreateDefinitionAsync(
            new AgentDefinitionCreate(org, "schema-agent", "Schema agent", "Schema validation tests", "1.0.0", "user_owner"),
            CancellationToken.None);
        await wf.Agents.PublishDefinitionAsync(
            new AgentDefinitionStatusChange(org, definition.Record.DefinitionId, 1, "user_owner"),
            CancellationToken.None);
        var agent = await wf.Agents.ProvisionAgentAsync(
            new AgentProvision(org, definition.Record.DefinitionId, "Schema Agent", null, null, "user_owner"),
            CancellationToken.None);
        Assert.NotEmpty(await wf.Agents.ListLifecycleEventsAsync(
            org,
            agent.Record.AgentId,
            CancellationToken.None));

        var beforeCheck = await ValidateSchemaAsync(wf.Path);
        Assert.True(beforeCheck.Valid, beforeCheck.Reason);

        await WorkforceModuleDatabase.PurgeAllDataAsync(wf.Path, CancellationToken.None);
        await using (var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = wf.Path,
                Pooling = false,
            }.ToString()))
        {
            await connection.OpenAsync();
            foreach (var table in new[]
                     {
                         "human_members", "member_engagements", "member_contact_points",
                         "agent_definitions", "workforce_agents", "agent_capabilities",
                         "agent_service_bindings", "agent_lifecycle_events",
                         "agent_assignments", "job_definitions",
                         "job_definition_versions", "job_definition_duties",
                         "workforce_bridge_runs", "workforce_bridge_records",
                     })
            {
                using var count = connection.CreateCommand();
                count.CommandText = $"SELECT COUNT(*) FROM {table};";
                Assert.Equal(0L, Convert.ToInt64(await count.ExecuteScalarAsync()));
            }

            using var trigger = connection.CreateCommand();
            trigger.CommandText =
                "SELECT COUNT(*) FROM sqlite_master WHERE type = 'trigger' "
                + "AND name = 'agent_lifecycle_events_no_delete';";
            Assert.Equal(1L, Convert.ToInt64(await trigger.ExecuteScalarAsync()));
        }

        var afterCheck = await ValidateSchemaAsync(wf.Path);
        Assert.True(afterCheck.Valid, afterCheck.Reason);
    }

    private static async Task<StoryForgeLegacyBaselineCheck> ValidateSchemaAsync(string path)
    {
        await using var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = path,
                Pooling = false,
            }.ToString());
        await connection.OpenAsync();
        return await WorkforceSchemaObjects.ValidateAsync(connection, CancellationToken.None);
    }

    private sealed class ThrowingAuditSink : IWorkforceAuditSink
    {
        public Task RecordAsync(
            WorkforceDomainEvent domainEvent,
            CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Audit unavailable.");
    }

    private sealed class RecordingAuditSink : IWorkforceAuditSink
    {
        public List<WorkforceDomainEvent> Events { get; } = [];

        public Task RecordAsync(
            WorkforceDomainEvent domainEvent,
            CancellationToken cancellationToken)
        {
            Events.Add(domainEvent);
            return Task.CompletedTask;
        }
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class WorkforceScope : IAsyncDisposable
    {
        public WorkforceScope(
            ServiceProvider provider,
            IServiceScope scope,
            IWorkforceMemberService members,
            IWorkforceAgentService agents,
            IWorkforceJobService jobs,
            string path,
            RecordingAuditSink audit)
        {
            Provider = provider;
            Scope = scope;
            Members = members;
            Agents = agents;
            Jobs = jobs;
            Path = path;
            Audit = audit;
        }

        public ServiceProvider Provider { get; }
        public IServiceScope Scope { get; }
        public IWorkforceMemberService Members { get; }
        public IWorkforceAgentService Agents { get; }
        public IWorkforceJobService Jobs { get; }
        public string Path { get; }
        public RecordingAuditSink Audit { get; }

        public ValueTask DisposeAsync()
        {
            Scope.Dispose();
            return Provider.DisposeAsync();
        }
    }
}
