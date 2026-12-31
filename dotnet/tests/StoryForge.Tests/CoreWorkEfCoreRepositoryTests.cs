using Microsoft.EntityFrameworkCore;
using StoryForge.Data;
using StoryForge.Operations;
using StoryForge.Operations.Data;

namespace StoryForge.Tests;

[Collection("EfCorePersistenceSequential")]
public sealed class CoreWorkEfCoreRepositoryTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 28, 12, 0, 0, TimeSpan.Zero);
    private static readonly OperationsActor Owner = new("human", "user_owner");

    private static string Prepare(SqliteTestDatabase database)
    {
        var path = Path.Combine(database.DataDirectory, OperationsModuleDatabase.DatabaseFileName);
        database.InitializeAsync(OperationsModuleDatabase.CreateDescriptor()).GetAwaiter().GetResult();
        return path;
    }

    [Fact]
    public async Task Teams_and_queues_round_trip_through_ef_with_membership_and_scope()
    {
        using var database = new SqliteTestDatabase("storyforge-corework-directory");
        var path = Prepare(database);
        var repo = new CoreWorkRepository(path);

        var created = repo.CreateTeam("org_a", "Desk", "Front desk", ["user_b", "user_a"], Owner, Now);
        Assert.True(created.Changed);
        Assert.Equal(["user_a", "user_b"], created.Current.MemberUserIds);
        Assert.Equal(created.Current.TeamId, repo.GetTeam("org_a", created.Current.TeamId)!.TeamId);
        Assert.Null(repo.GetTeam("org_b", created.Current.TeamId));
        Assert.Single(repo.ListTeams("org_a"));

        var updated = repo.UpdateTeam(
            "org_a", created.Current.TeamId, "Front Desk", null, ["user_c"], true, null, Owner, Now.AddMinutes(1));
        Assert.Equal(["name", "memberUserIds"], updated!.ChangedFields);
        Assert.Equal(["user_c"], updated.Current.MemberUserIds);
        Assert.Equal("Front Desk", repo.GetTeam("org_a", created.Current.TeamId)!.Name);

        var disabled = repo.DisableTeam("org_a", created.Current.TeamId, null, Owner, Now.AddMinutes(2));
        Assert.True(disabled!.Changed);
        Assert.Equal(DirectoryStates.Disabled, disabled.Current.Status);

        var queue = repo.CreateQueue("org_a", "Escalations", null, ["user_a"], Owner, Now);
        Assert.Equal(queue.Current.QueueId, repo.GetQueue("org_a", queue.Current.QueueId)!.QueueId);
        Assert.Single(repo.ListQueues("org_a", "active"));

        var asyncTeam = await repo.CreateTeamAsync("org_a", "Async desk", null, ["user_x"], Owner, Now, CancellationToken.None);
        Assert.Equal(["user_x"], (await repo.GetTeamAsync("org_a", asyncTeam.Current.TeamId))!.MemberUserIds);
        Assert.Single(await repo.ListTeamsAsync("org_a", "active"));
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => repo.ListTeamsAsync("org_a", cancellationToken: cancelled.Token));
    }

    [Fact]
    public async Task Work_items_transitions_dependencies_decisions_and_readiness_match_contracts()
    {
        using var database = new SqliteTestDatabase("storyforge-corework-items");
        var path = Prepare(database);
        var repo = new CoreWorkRepository(path);

        var first = repo.CreateWorkItem(
            "org_a",
            new WorkItemCreateInput("task", "Prepare report", null, "high", null, null, null, null, null),
            Owner,
            Now);
        Assert.Equal(WorkItemStates.Open, first.Current.Status);
        Assert.Equal(WorkItemStates.Open, repo.GetWorkItem("org_a", first.Current.WorkItemId)!.Status);
        Assert.Null(repo.GetWorkItem("org_b", first.Current.WorkItemId));

        var assigned = repo.AssignWorkItem(
            "org_a", first.Current.WorkItemId, "person", "user_a", null, first.Current.Version, Owner, Now.AddMinutes(1));
        Assert.Equal(WorkItemStates.Assigned, assigned!.Current.Status);
        Assert.Equal("user_a", assigned.Current.AssigneeId);

        var inProgress = repo.TransitionWorkItem(
            "org_a", first.Current.WorkItemId, WorkItemStates.InProgress, null, null, assigned.Current.Version, Owner, Now.AddMinutes(2));
        Assert.Equal(WorkItemStates.InProgress, inProgress!.Current.Status);

        var second = repo.CreateWorkItem(
            "org_a",
            new WorkItemCreateInput("task", "Dependent", null, null, null, null, null, null, [first.Current.WorkItemId]),
            Owner,
            Now.AddMinutes(3));
        Assert.Single(repo.ListWorkItemDependencies("org_a", second.Current.WorkItemId));

        var decision = repo.CreateWorkItemDecision(
            "org_a", first.Current.WorkItemId, "Approve?", null, null, null, null, inProgress.Current.Version, Owner, Now.AddMinutes(4));
        Assert.Equal(DecisionStatuses.Open, decision!.Decision.Status);
        Assert.Throws<OperationsConflictException>(() => repo.CreateWorkItemDecision(
            "org_a", first.Current.WorkItemId, "Again?", null, null, null, null, decision.CurrentWorkItem.Version, Owner, Now.AddMinutes(5)));

        var recorded = repo.RecordWorkItemDecision(
            "org_a", first.Current.WorkItemId, null, DecisionOutcomes.Approved, "ok", null, decision.CurrentWorkItem.Version, Owner, Now.AddMinutes(6));
        Assert.Equal(DecisionStatuses.Recorded, recorded!.Decision.Status);
        Assert.True(repo.GetWorkItemCompletionReadiness("org_a", first.Current.WorkItemId)!.Ready);
        Assert.False(repo.GetWorkItemCompletionReadiness("org_a", second.Current.WorkItemId)!.Ready);
        Assert.Single(await repo.ListWorkItemDecisionsAsync("org_a", first.Current.WorkItemId));
        Assert.Single(repo.ListOrganizationDecisions("org_a"));

        var completed = repo.CompleteWorkItem(
            "org_a", first.Current.WorkItemId, null, null, Owner, Now.AddMinutes(7));
        Assert.Equal(WorkItemStates.Done, completed!.Current.Status);
        Assert.True(repo.GetWorkItemCompletionReadiness("org_a", second.Current.WorkItemId)!.Ready);

        Assert.Throws<OperationsPreconditionFailedException>(() => repo.UpdateWorkItem(
            "org_a",
            second.Current.WorkItemId,
            new WorkItemUpdateInput(null, "Stale", null, null, null, false, null, false, null, null, false),
            expectedUpdatedAt: null,
            expectedVersion: 0,
            Owner,
            Now.AddMinutes(8)));
    }

    [Fact]
    public async Task Commitments_and_risk_policies_use_ef_queries_and_scopes()
    {
        using var database = new SqliteTestDatabase("storyforge-corework-commitments");
        var path = Prepare(database);
        using (var context = OperationsModuleDatabase.CreateDbContext(path))
        {
            context.UseScope(DataScope.ForOrganization("org_a"));
            context.Operations.Add(new OperationEntity
            {
                OperationId = "opr_1",
                OrganizationId = "org_a",
                OperationTypeKey = "engagement",
                OperationTypeVersion = 1,
                Title = "Engagement",
                State = "open",
                Priority = "normal",
                FieldsJson = "{}",
                CreatedAt = "2026-12-28T12:00:00.0000000+00:00",
                UpdatedAt = "2026-12-28T12:00:00.0000000+00:00",
            });
            await context.SaveChangesAsync();
        }

        var repo = new CoreWorkRepository(path);
        var created = repo.CreateCommitment(
            "org_a", "opr_1", "delivery", "Deliver", Now.AddHours(2), null, null, "UTC", null, Owner, Now);
        Assert.True(created!.Changed);
        Assert.Equal(CommitmentStates.Promised, created.Current.State);
        Assert.Equal(created.Current.CommitmentId, repo.GetCommitment("org_a", "opr_1", created.Current.CommitmentId)!.CommitmentId);
        Assert.Null(repo.GetCommitment("org_b", "opr_1", created.Current.CommitmentId));
        Assert.Single(repo.ListCommitments("org_a", "opr_1"));
        Assert.Single(repo.ListCommitmentsDueBetween("org_a", Now, Now.AddHours(3)));

        var fulfilled = repo.FulfillCommitment(
            "org_a", "opr_1", created.Current.CommitmentId, null, Owner, Now.AddMinutes(5));
        Assert.Equal(CommitmentStates.Fulfilled, fulfilled!.Current.State);
        Assert.Empty(repo.ListOverdueCommitments("org_a", Now.AddDays(1)));

        var policy = repo.UpsertCommitmentRiskPolicy("org_a", null, 3600, true, Owner, Now);
        Assert.True(policy.Changed);
        Assert.Equal(3600, repo.GetRiskPolicyView("org_a").DefaultPolicy.AtRiskLeadSeconds);
        Assert.Single(await repo.ListCommitmentRiskPoliciesAsync("org_a"));
        Assert.Equal(3600, (await repo.GetRiskPolicyViewAsync("org_a")).DefaultPolicy.AtRiskLeadSeconds);
    }
}
