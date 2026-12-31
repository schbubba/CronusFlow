using StoryForge.Operations;
using StoryForge.Operations.Data;

namespace StoryForge.Tests;

[Collection("EfCorePersistenceSequential")]
public sealed class ResourcesEfCoreRepositoryTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 28, 12, 0, 0, TimeSpan.Zero);
    private static readonly OperationsActor Owner = new("human", "user_a");

    private static string OperationsPath(SqliteTestDatabase database) =>
        Path.Combine(database.DataDirectory, OperationsModuleDatabase.DatabaseFileName);

    private static async Task<string> SeedDatabaseAsync(SqliteTestDatabase database)
    {
        await database.InitializeAsync(OperationsModuleDatabase.CreateDescriptor());
        return OperationsPath(database);
    }

    private static OperationRecord CreateOperation(OperationsStore store)
    {
        var schema = new OperationTypeDefinitionSchema(
            "open",
            ["open", "in_progress", "closed", "cancelled"],
            new Dictionary<string, IReadOnlyList<string>>
            {
                ["open"] = ["in_progress", "closed", "cancelled"],
                ["in_progress"] = ["closed", "cancelled"],
                ["closed"] = [],
                ["cancelled"] = [],
            },
            [new OperationsFieldDefinition("summary", "text", Required: true)],
            [],
            null,
            null,
            null);
        var draft = new OperationTypeDefinitionDraft("engagement", "Engagement", null, schema);
        var created = store.CreateOperationTypeDraft("org_a", draft, Now);
        store.PublishOperationType("org_a", "engagement", created.Version, Now);
        return store.CreateOperation(
            "org_a", "engagement", created.Version, "Op", null, null, null, null,
            System.Text.Json.JsonDocument.Parse("""{"summary":"x"}""").RootElement, Owner, Now);
    }

    [Fact]
    public async Task Calendar_crud_timezone_and_async_contract_round_trip()
    {
        using var database = new SqliteTestDatabase("storyforge-ops-res-calendar");
        var path = await SeedDatabaseAsync(database);
        var repo = new ResourcesRepository(path);
        var legacy = new OperationsStore(path);

        var zone = repo.SetOrganizationTimeZone("org_a", "America/New_York", Owner, Now);
        Assert.True(zone.Changed);
        Assert.Equal("America/New_York", repo.GetOrganizationTimeZone("org_a").TimeZone);
        Assert.Equal("America/New_York", legacy.GetOrganizationTimeZone("org_a").TimeZone);
        Assert.False(repo.SetOrganizationTimeZone("org_a", "America/New_York", Owner, Now.AddSeconds(1)).Changed);

        var created = repo.CreateCalendar(
            "org_a",
            new OperationsCalendarWriteInput(
                "Support", null, false, "America/New_York",
                [new OperationsCalendarWeeklyWindow("mon", "09:00", "17:00")],
                null, null, null),
            Owner,
            Now);
        Assert.True(created.Changed);
        var calendarId = created.Current!.CalendarId;
        Assert.Equal("Support", legacy.GetCalendar("org_a", calendarId)!.Name);
        Assert.Null(repo.GetCalendar("org_b", calendarId));

        var updated = repo.UpdateCalendar(
            "org_a", calendarId,
            new OperationsCalendarWriteInput("Support 2", null, false, null, null, null, null, null),
            created.Current.UpdatedAt, Owner, Now.AddMinutes(1));
        Assert.True(updated!.Changed);
        Assert.Equal("Support 2", updated.Current!.Name);

        var asyncList = await ((IResourcesOperationsRepository)repo)
            .ListCalendarsAsync("org_a", CancellationToken.None);
        Assert.Single(asyncList);
        Assert.Null(await ((IResourcesOperationsRepository)repo)
            .GetCalendarAsync("org_b", calendarId, CancellationToken.None));
        await Assert.ThrowsAsync<OperationCanceledException>(async () =>
            await ((IResourcesOperationsRepository)repo)
                .GetCalendarAsync("org_a", calendarId, new CancellationToken(true)));

        var removed = repo.DeleteCalendar(
            "org_a", calendarId, updated.Current.UpdatedAt, Owner, Now.AddMinutes(2));
        Assert.True(removed!.Changed);
        Assert.Null(legacy.GetCalendar("org_a", calendarId));
    }

    [Fact]
    public async Task Resource_type_resource_and_reservation_lifecycle_preserves_legacy_behavior()
    {
        using var database = new SqliteTestDatabase("storyforge-ops-res-resource");
        var path = await SeedDatabaseAsync(database);
        var repo = new ResourcesRepository(path);
        var legacy = new OperationsStore(path);

        var type = repo.CreateResourceType(
            "org_a",
            new ResourceTypeWriteInput("room", "Room", null, "calendar_time", 1, 1, false, 0, 0, 0),
            Owner, Now).Current!;
        Assert.Equal(type.ResourceTypeId, legacy.GetResourceType("org_a", type.ResourceTypeId)!.ResourceTypeId);

        var weekly = Enumerable.Range(0, 7)
            .Select(index => new OperationsCalendarWeeklyWindow(
                new[] { "mon", "tue", "wed", "thu", "fri", "sat", "sun" }[index],
                "08:00", "18:00"))
            .ToArray();
        var resource = repo.CreateResource(
            "org_a",
            new ResourceWriteInput(
                type.ResourceTypeId, "Room A", null, false, null, "UTC", null, false,
                null, null, false, 1, null, false, weekly, null, null, null, null),
            Owner, Now).Current!;
        Assert.Single(repo.ListResources("org_a"));
        Assert.Single(await ((IResourcesOperationsRepository)repo)
            .ListResourcesAsync("org_a", null, CancellationToken.None));

        var availability = repo.GetResourceAvailability(
            "org_a", resource.ResourceId, Now.AddHours(1), Now.AddHours(3), Now);
        Assert.Equal(1, availability.Capacity);
        Assert.NotEmpty(availability.Windows);
        Assert.All(availability.Windows, item => Assert.Equal(1, item.RemainingCapacity));
        Assert.NotNull(repo.GetResourceAlternatives(
            "org_a", resource.ResourceId, Now.AddHours(1), Now.AddHours(2), 1, Now));

        var held = repo.HoldReservationSet(
            "org_a",
            new ReservationSetCreateInput(
                [new ReservationItemInput(resource.ResourceId, Now.AddHours(1), Now.AddHours(2), 1)],
                HoldMinutes: 30),
            Owner, Now);
        Assert.Equal(OperationsReservationStatuses.Held, held.Status);
        Assert.Equal(held.ReservationSetId, legacy.GetReservationSet("org_a", held.ReservationSetId)!.ReservationSetId);
        var overlay = repo.ListCalendarReservations(
            "org_a", Now.AddHours(1), Now.AddHours(2), Now, limit: 10);
        Assert.Equal(held.ReservationSetId, Assert.Single(overlay).Reservation.ReservationSetId);

        Assert.Throws<OperationsReservationConflictException>(() => repo.HoldReservationSet(
            "org_a",
            new ReservationSetCreateInput(
                [new ReservationItemInput(resource.ResourceId, Now.AddHours(1).AddMinutes(30), Now.AddHours(2).AddMinutes(30), 1)]),
            Owner, Now));
        Assert.Throws<OperationsConflictException>(() => repo.DeleteResource(
            "org_a", resource.ResourceId, null, Now));

        var confirmed = repo.ConfirmReservationSet(
            "org_a", held.ReservationSetId, held.Version, Owner, Now.AddMinutes(1))!;
        Assert.Equal(OperationsReservationStatuses.Confirmed, confirmed.Current!.Status);
        var moved = repo.MoveReservationSet(
            "org_a", held.ReservationSetId,
            Now.AddHours(3), Now.AddHours(4), null,
            confirmed.Current.Version, Owner, Now.AddMinutes(2))!;
        Assert.True(moved.Changed);
        Assert.Equal(Now.AddHours(3), moved.Current!.Items[0].StartAt);
        var cancelled = repo.CancelReservationSet(
            "org_a", held.ReservationSetId, "not_needed",
            moved.Current.Version, Owner, Now.AddMinutes(3))!;
        Assert.Equal(OperationsReservationStatuses.Cancelled, cancelled.Current!.Status);

        var expiring = repo.HoldReservationSet(
            "org_a",
            new ReservationSetCreateInput(
                [new ReservationItemInput(resource.ResourceId, Now.AddHours(5), Now.AddHours(6), 1)],
                HoldMinutes: 1),
            Owner, Now.AddMinutes(4));
        Assert.Equal(1, repo.ExpireReservationHolds("org_a", Now.AddMinutes(6)));
        Assert.Equal(
            OperationsReservationStatuses.Expired,
            legacy.GetReservationSet("org_a", expiring.ReservationSetId)!.Status);
    }

    [Fact]
    public async Task Risk_policy_at_risk_bottleneck_and_evaluation_use_committed_state()
    {
        using var database = new SqliteTestDatabase("storyforge-ops-res-risk");
        var path = await SeedDatabaseAsync(database);
        var repo = new ResourcesRepository(path);
        var legacy = new OperationsStore(path);
        var operation = CreateOperation(legacy);
        var queue = legacy.CreateQueue("org_a", "Queue", null, null, Owner, Now).Current;
        legacy.CreateWorkItem(
            "org_a",
            new WorkItemCreateInput("task", "Task", null, "normal", operation.OperationId, queue.QueueId, Now.AddHours(1), null, null),
            Owner, Now.AddSeconds(1));
        legacy.CreateWorkItem(
            "org_a",
            new WorkItemCreateInput("task", "Overdue", null, "normal", null, queue.QueueId, Now.AddMinutes(-5), null, null),
            Owner, Now.AddSeconds(2));
        legacy.CreateWorkItem(
            "org_a",
            new WorkItemCreateInput("task", "Far", null, "normal", null, queue.QueueId, Now.AddDays(5), null, null),
            Owner, Now.AddSeconds(3));
        var commitment = legacy.CreateCommitment(
            "org_a", operation.OperationId, "delivery", "Review",
            Now.AddHours(1), null, null, "UTC", null, Owner, Now.AddSeconds(4))!.Current;

        var policyResult = repo.UpsertCommitmentRiskPolicy(
            "org_a", null, 7200, false, Owner, Now.AddSeconds(5));
        Assert.True(policyResult.Changed);
        Assert.Single(repo.ListCommitmentRiskPolicies("org_a"));
        Assert.Equal(7200, repo.GetRiskPolicyView("org_a").DefaultPolicy.AtRiskLeadSeconds);

        var atRisk = repo.GetAtRiskView("org_a", Now.AddSeconds(10));
        Assert.Contains(atRisk.Items, item => item.Commitment.CommitmentId == commitment.CommitmentId
            && item.ReasonCode == "deadline_approaching");

        var evaluation = repo.EvaluateCommitmentRisk(Now.AddSeconds(10));
        Assert.True(evaluation.AtRiskEventsRecorded >= 1);
        Assert.True(repo.EvaluateCommitmentRisk(Now.AddSeconds(11)).AtRiskEventsRecorded == 0);

        Assert.NotEmpty(repo.ListCalendarWorkItems("org_a", Now, Now.AddHours(3)));
        Assert.NotEmpty(repo.ListCalendarCommitments("org_a", Now, Now.AddHours(3)));
        Assert.Empty(repo.ListCalendarTriggers("org_a", Now, Now.AddHours(3)));
        var bottlenecks = repo.GetBottleneckView("org_a", Now.AddSeconds(10));
        Assert.Equal(3, bottlenecks.OpenWorkItems);
        Assert.Equal(1, bottlenecks.OverdueWorkItems);
        Assert.Equal(1, bottlenecks.UpcomingDueWorkItems);
        Assert.Single(bottlenecks.Queues);
        Assert.Equal(3, bottlenecks.Queues[0].OpenItems);
        Assert.Equal(1, bottlenecks.Queues[0].OverdueItems);
        Assert.NotNull(await ((IResourcesOperationsRepository)repo)
            .GetBottleneckViewAsync("org_a", Now.AddSeconds(10), CancellationToken.None));
        await Assert.ThrowsAsync<OperationCanceledException>(async () =>
            await ((IResourcesOperationsRepository)repo)
                .EvaluateCommitmentRiskAsync(Now, new CancellationToken(true)));
    }
}
