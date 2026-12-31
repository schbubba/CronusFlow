using System.Text;
using Microsoft.Extensions.DependencyInjection;
using StoryForge.App.Audit;
using StoryForge.App.Security;
using StoryForge.App.Workforce;
using StoryForge.App.Web.Settings;
using StoryForge.Core.Organizations;
using StoryForge.Core.Users;
using StoryForge.Data;
using StoryForge.Workforce;
using StoryForge.Workforce.Data;

namespace StoryForge.Tests;

[Collection("EfCorePersistenceSequential")]
public sealed class WorkforceBridgeTests
{
    private static readonly DateTimeOffset Now =
        new(2026, 12, 29, 10, 0, 0, TimeSpan.Zero);

    private static async Task EnsureMigratedAsync(string dataDirectory)
    {
        var coordinator = new StoryForgeSchemaCoordinator(
            new StoryForgeDataOptions(StoryForgeDataProvider.Sqlite, dataDirectory));
        await coordinator.InitializeAsync(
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

    private static AgentRecord CreateAgent(SecurityStore store, string orgId, string name)
    {
        var token = "sf_svc_" + Guid.NewGuid().ToString("N");
        return store.CreateAgent(
            orgId,
            name,
            "Legacy agent",
            "Legacy instructions",
            [RbacRoles.Contributor],
            UserIds.LocalOwner,
            "tok_" + Guid.NewGuid().ToString("N"),
            name + " token",
            token[..11],
            PasswordHash.Hash(token),
            AgentTokenRules.FixedScopes,
            DateTimeOffset.UtcNow.AddDays(1));
    }

    [Fact]
    public async Task Bridge_preview_apply_is_idempotent_preserves_ids_reverts_and_audits()
    {
        using var database = new SqliteTestDatabase("storyforge-workforce-bridge");
        await EnsureMigratedAsync(database.DataDirectory);
        var store = new SecurityStore(Path.Combine(database.DataDirectory, "app.db"));
        var agent = CreateAgent(store, OrganizationIds.LocalOrganization, "legacy-agent");
        var beforeMembers = store.GetOrganizationMembers(OrganizationIds.LocalOrganization);
        var beforeAgent = store.GetAgent(OrganizationIds.LocalOrganization, agent.AgentId);
        var beforeService = store.ListServiceIdentities(OrganizationIds.LocalOrganization);
        var beforeTokens = store.ListServiceIdentityTokens(agent.ServiceIdentityId);

        var auditStore = new AuditStore(Path.Combine(database.DataDirectory, "audit.db"));
        var auditService = new AuditService(auditStore);
        var audit = new AuditTrail(auditService);
        await using var provider = BuildWorkforceProvider(database.DataDirectory);
        using var scope = provider.CreateScope();
        var repositoryMembers = scope.ServiceProvider.GetRequiredService<IWorkforceMemberRepository>();
        var repositoryAgents = scope.ServiceProvider.GetRequiredService<IWorkforceAgentRepository>();
        var bridge = new WorkforceBridgeService(
            store,
            repositoryMembers,
            repositoryAgents,
            audit,
            new FixedClock(Now));

        var preview = await bridge.PreviewAsync(
            OrganizationIds.LocalOrganization,
            "user_local_owner",
            CancellationToken.None);
        Assert.Equal("preview", preview.Mode);
        Assert.True(preview.Created > 0);
        Assert.Contains(
            preview.Items,
            item => item.EntityType == "workforce_agent"
                && item.EntityId == agent.AgentId
                && item.Action == "create");
        Assert.Null(await repositoryMembers.GetMemberAsync(
            OrganizationIds.LocalOrganization,
            preview.Items.Single(item => item.EntityType == "human_member").EntityId,
            CancellationToken.None));
        Assert.Empty(await repositoryAgents.ListAgentsAsync(
            OrganizationIds.LocalOrganization,
            CancellationToken.None));

        var applied = await bridge.ApplyAsync(
            OrganizationIds.LocalOrganization,
            "user_local_owner",
            CancellationToken.None);
        Assert.Equal("apply", applied.Mode);
        Assert.NotNull(applied.RunId);
        Assert.True(applied.Created > 0);
        Assert.Equal(0, applied.Skipped);

        var members = await repositoryMembers.ListMembersAsync(
            OrganizationIds.LocalOrganization,
            true,
            CancellationToken.None);
        var importedMember = Assert.Single(
            members,
            member => member.UserId == UserIds.LocalOwner);
        Assert.Equal(WorkforceMemberStatuses.Active, importedMember.Status);

        var importedAgent = await repositoryAgents.GetAgentAsync(
            OrganizationIds.LocalOrganization,
            agent.AgentId,
            CancellationToken.None);
        Assert.NotNull(importedAgent);
        Assert.Equal(AgentLifecycles.Active, importedAgent!.Lifecycle);
        var bindings = await repositoryAgents.ListBindingsAsync(
            OrganizationIds.LocalOrganization,
            importedAgent.AgentId,
            CancellationToken.None);
        var binding = Assert.Single(bindings);
        Assert.Equal(agent.ServiceIdentityId, binding.ServiceIdentityId);
        Assert.Null(binding.UnboundAt);

        // Security state is untouched: memberships, roles, tokens and agent rows.
        Assert.Equal(beforeMembers.Count, store.GetOrganizationMembers(OrganizationIds.LocalOrganization).Count);
        Assert.Equal(beforeService.Count, store.ListServiceIdentities(OrganizationIds.LocalOrganization).Count);
        Assert.Equal(
            beforeTokens.Count,
            store.ListServiceIdentityTokens(agent.ServiceIdentityId).Count);
        var afterAgent = store.GetAgent(OrganizationIds.LocalOrganization, agent.AgentId);
        Assert.NotNull(afterAgent);
        Assert.Equal(beforeAgent!.Status, afterAgent!.Status);
        Assert.Equal(beforeAgent.CurrentInstructionRevision, afterAgent.CurrentInstructionRevision);
        Assert.Equal(beforeAgent.OrganizationRoles, afterAgent.OrganizationRoles);

        var second = await bridge.ApplyAsync(
            OrganizationIds.LocalOrganization,
            "user_local_owner",
            CancellationToken.None);
        Assert.Equal(0, second.Created);
        Assert.True(second.Skipped > 0);
        Assert.Single(await repositoryMembers.ListMembersAsync(
            OrganizationIds.LocalOrganization,
            true,
            CancellationToken.None));
        Assert.Single(await repositoryAgents.ListAgentsAsync(
            OrganizationIds.LocalOrganization,
            CancellationToken.None));

        // Create a reference so reversal must keep the bridged member row.
        var memberService = new WorkforceMemberService(repositoryMembers, new FixedClock(Now));
        await memberService.AddEngagementAsync(
            new MemberEngagementCreate(
                OrganizationIds.LocalOrganization,
                importedMember.MemberId,
                EngagementTypes.Employee,
                new DateOnly(2026, 1, 1),
                null,
                "Bridged",
                "user_local_owner"),
            CancellationToken.None);

        var reverted = await bridge.RevertAsync(
            applied.RunId,
            "user_local_owner",
            CancellationToken.None);
        Assert.Equal("revert", reverted.Mode);
        Assert.Equal(applied.RunId, reverted.TargetRunId);
        Assert.Contains(
            reverted.Items,
            item => item.EntityType == "human_member"
                && item.EntityId == importedMember.MemberId
                && item.Action == "keep");
        Assert.Null(await repositoryAgents.GetAgentAsync(
            OrganizationIds.LocalOrganization,
            agent.AgentId,
            CancellationToken.None));
        Assert.NotNull(await repositoryMembers.GetMemberAsync(
            OrganizationIds.LocalOrganization,
            importedMember.MemberId,
            CancellationToken.None));

        Assert.Single(auditService.Query(new AuditQuery(EventType: "workforce.bridge.preview")).Items);
        Assert.Equal(2, auditService.Query(new AuditQuery(EventType: "workforce.bridge.apply")).Items.Count);
        Assert.Single(auditService.Query(new AuditQuery(EventType: "workforce.bridge.revert")).Items);
    }

    [Fact]
    public async Task Bridge_creates_binding_for_existing_agent_id_without_recreating_agent()
    {
        using var database = new SqliteTestDatabase("storyforge-workforce-bridge-existing");
        await EnsureMigratedAsync(database.DataDirectory);
        var store = new SecurityStore(Path.Combine(database.DataDirectory, "app.db"));
        var agent = CreateAgent(store, OrganizationIds.LocalOrganization, "existing-agent");
        await using var provider = BuildWorkforceProvider(database.DataDirectory);
        using var scope = provider.CreateScope();
        var members = scope.ServiceProvider.GetRequiredService<IWorkforceMemberRepository>();
        var agents = scope.ServiceProvider.GetRequiredService<IWorkforceAgentRepository>();
        var definition = await agents.CreateDefinitionAsync(
            new AgentDefinitionRecord(
                "agentdef_seed",
                OrganizationIds.LocalOrganization,
                "seed",
                "Seed",
                "Seed definition",
                "1.0.0",
                AgentDefinitionStatuses.Published,
                Now,
                Now,
                1),
            CancellationToken.None);
        await agents.CreateAgentAsync(
            new WorkforceAgentRecord(
                agent.AgentId,
                OrganizationIds.LocalOrganization,
                definition.DefinitionId,
                agent.Name,
                AgentLifecycles.Active,
                1,
                AgentOperationalStatuses.Available,
                null,
                new DateOnly(2026, 1, 1),
                null,
                null,
                Now,
                Now,
                1),
            null,
            CancellationToken.None);

        var auditStore = new AuditStore(Path.Combine(database.DataDirectory, "audit.db"));
        var bridge = new WorkforceBridgeService(
            store,
            members,
            agents,
            new AuditTrail(new AuditService(auditStore)),
            new FixedClock(Now));
        var preview = await bridge.PreviewAsync(
            OrganizationIds.LocalOrganization,
            "user_local_owner",
            CancellationToken.None);
        Assert.Contains(
            preview.Items,
            item => item.EntityType == "workforce_agent"
                && item.EntityId == agent.AgentId
                && item.Action == "skip"
                && item.Reason == "existing_agent_id");
        Assert.Contains(
            preview.Items,
            item => item.EntityType == "agent_service_binding"
                && item.Action == "create");

        var applied = await bridge.ApplyAsync(
            OrganizationIds.LocalOrganization,
            "user_local_owner",
            CancellationToken.None);
        Assert.True(applied.Created > 0);
        var bindings = await agents.ListBindingsAsync(
            OrganizationIds.LocalOrganization,
            agent.AgentId,
            CancellationToken.None);
        var binding = Assert.Single(bindings);
        Assert.Equal(agent.ServiceIdentityId, binding.ServiceIdentityId);
    }

    [Fact]
    public async Task Member_link_unlink_writes_audit_store_events()
    {
        using var database = new SqliteTestDatabase("storyforge-workforce-link-audit-db");
        await EnsureMigratedAsync(database.DataDirectory);
        var auditStore = new AuditStore(Path.Combine(database.DataDirectory, "audit.db"));
        var auditService = new AuditService(auditStore);
        var trail = new AuditTrail(auditService);
        await using var provider = BuildWorkforceProvider(database.DataDirectory);
        using var scope = provider.CreateScope();
        var members = scope.ServiceProvider.GetRequiredService<IWorkforceMemberRepository>();
        var service = new WorkforceMemberService(
            members,
            new FixedClock(Now),
            new WorkforceAuditSink(trail));
        var created = await service.CreateMemberAsync(
            new HumanMemberCreate(
                OrganizationIds.LocalOrganization,
                "Grace",
                "Hopper",
                null,
                null,
                null,
                null,
                null,
                "user_local_owner"),
            CancellationToken.None);
        await service.LinkUserAsync(
            new HumanMemberLinkUser(
                OrganizationIds.LocalOrganization,
                created.Record.MemberId,
                "user_grace",
                1,
                "user_local_owner"),
            CancellationToken.None);
        await service.LinkUserAsync(
            new HumanMemberLinkUser(
                OrganizationIds.LocalOrganization,
                created.Record.MemberId,
                null,
                2,
                "user_local_owner"),
            CancellationToken.None);
        var linked = auditService.Query(new AuditQuery(EventType: "workforce.member.user_linked"));
        var unlinked = auditService.Query(new AuditQuery(EventType: "workforce.member.user_unlinked"));
        var linkedEvent = Assert.Single(linked.Items);
        Assert.Equal(OrganizationIds.LocalOrganization, linkedEvent.Metadata.GetProperty("organizationId").GetString());
        Assert.Single(unlinked.Items);
    }

    [Fact]
    public async Task Cli_bridge_preview_is_read_only_and_prints_json()
    {
        using var database = new SqliteTestDatabase("storyforge-workforce-cli");
        var store = new SecurityStore(Path.Combine(database.DataDirectory, "app.db"));
        var agent = CreateAgent(store, OrganizationIds.LocalOrganization, "cli-agent");
        var output = new StringWriter();
        var error = new StringWriter();

        var exit = await WorkforceCommand.RunAsync(
            ["bridge", "--data", database.DataDirectory, "--agent", agent.AgentId, "--json"],
            output,
            error);

        Assert.Equal(0, exit);
        Assert.Equal(string.Empty, error.ToString());
        var json = output.ToString();
        Assert.Contains("\"mode\":\"preview\"", json, StringComparison.Ordinal);
        Assert.Contains("\"items\"", json, StringComparison.Ordinal);
        Assert.Contains("workforce_agent", json, StringComparison.Ordinal);
        Assert.Contains(agent.AgentId, json, StringComparison.Ordinal);

        await EnsureMigratedAsync(database.DataDirectory);
        await using var provider = BuildWorkforceProvider(database.DataDirectory);
        using var scope = provider.CreateScope();
        var agents = scope.ServiceProvider.GetRequiredService<IWorkforceAgentRepository>();
        Assert.Empty(await agents.ListAgentsAsync(
            OrganizationIds.LocalOrganization,
            CancellationToken.None));
    }

    [Fact]
    public async Task Workforce_database_is_backed_up_and_restored_with_full_instance_backup()
    {
        using var database = new SqliteTestDatabase("storyforge-workforce-backup");
        var data = Path.Combine(database.DataDirectory, "data");
        Directory.CreateDirectory(data);
        _ = new SecurityStore(Path.Combine(data, "app.db"));
        await EnsureMigratedAsync(data);
        await using (var provider = BuildWorkforceProvider(data))
        {
            using var scope = provider.CreateScope();
            var members = new WorkforceMemberService(
                scope.ServiceProvider.GetRequiredService<IWorkforceMemberRepository>(),
                new FixedClock(Now));
            await members.CreateMemberAsync(
                new HumanMemberCreate(
                    OrganizationIds.LocalOrganization,
                    "Grace",
                    "Hopper",
                    null,
                    null,
                    null,
                    null,
                    null,
                    "user_local_owner"),
                CancellationToken.None);
        }

        var passphraseFile = Path.Combine(database.DataDirectory, "passphrase.txt");
        await File.WriteAllTextAsync(passphraseFile, "workforce-backup-test-passphrase-2026");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(
                passphraseFile,
                UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }

        var policy = new BackupPolicy { PassphraseFile = passphraseFile };
        var service = new FullInstanceBackupService(data, policy);
        var backup = await service.CreateAsync(Now.AddMinutes(2));
        var archivePath = Path.Combine(
            service.DestinationDirectory,
            backup.BackupId + FullInstanceBackupService.ArchiveExtension);
        var restored = Path.Combine(database.DataDirectory, "restored");
        var result = FullInstanceBackupService.Restore(archivePath, restored, passphraseFile, policy);
        Assert.True(result.FilesRestored > 0);

        var restoredDb = Path.Combine(restored, WorkforceModuleDatabase.DatabaseFileName);
        Assert.True(File.Exists(restoredDb));
        await using var providerAfter = BuildWorkforceProvider(restored);
        using var scopeAfter = providerAfter.CreateScope();
        var restoredMembers = await scopeAfter.ServiceProvider
            .GetRequiredService<IWorkforceMemberRepository>()
            .ListMembersAsync(OrganizationIds.LocalOrganization, true, CancellationToken.None);
        var member = Assert.Single(restoredMembers);
        Assert.Equal("Grace Hopper", member.DisplayName);
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
