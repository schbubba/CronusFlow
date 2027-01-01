using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using CronusFlow.Data;
using CronusFlow.Operations;
using CronusFlow.Operations.Data;

namespace CronusFlow.Tests;

[Collection("EfCorePersistenceSequential")]
public sealed class CoreDefinitionsEfCoreRepositoryTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 28, 12, 0, 0, TimeSpan.Zero);
    private static readonly OperationsActor Owner = new("human", "user_owner");

    private static async Task<(SqliteTestDatabase Database, CoreDefinitionsRepository Repository, string Path)> CreateAsync()
    {
        var database = new SqliteTestDatabase("cronusflow-core-defs");
        await database.InitializeAsync(OperationsModuleDatabase.CreateDescriptor());
        var path = Path.Combine(database.DataDirectory, OperationsModuleDatabase.DatabaseFileName);
        return (database, new CoreDefinitionsRepository(path), path);
    }

    private static OperationTypeDefinitionDraft OperationDraft(string typeKey) =>
        new(typeKey, "Engagement", "Operation type",
            new OperationTypeDefinitionSchema(
                "open",
                ["open", "in_progress", "closed", "cancelled"],
                new Dictionary<string, IReadOnlyList<string>>
                {
                    ["open"] = ["in_progress", "closed", "cancelled"],
                    ["in_progress"] = ["closed", "cancelled"],
                    ["closed"] = [],
                    ["cancelled"] = [],
                },
                [
                    new OperationsFieldDefinition("summary", "text", Required: true, Searchable: true),
                ],
                [],
                "statement-of-work",
                "engagement-number",
                "standard"));

    private static RecordTypeDefinitionDraft RecordDraft(string typeKey) =>
        new(typeKey, "Record " + typeKey, null,
            new RecordTypeDefinitionSchema(
                "draft",
                ["draft", "submitted", "archived"],
                new Dictionary<string, IReadOnlyList<string>>
                {
                    ["draft"] = ["submitted"],
                    ["submitted"] = ["archived"],
                    ["archived"] = [],
                },
                [
                    new OperationsFieldDefinition("name", "text", Required: true, Searchable: true),
                ],
                [new OperationsRelationDefinition("client", "party", "one", Required: true)]));

    private static JsonElement Fields(string summary) =>
        JsonSerializer.SerializeToElement(new Dictionary<string, object?> { ["summary"] = summary });

    private static JsonElement RecordFields(string name) =>
        JsonSerializer.SerializeToElement(new Dictionary<string, object?> { ["name"] = name });

    [Fact]
    public async Task Definitions_operations_and_links_round_trip_with_scope_and_errors()
    {
        var (database, repository, path) = await CreateAsync();
        using var _database = database;
        var v1 = repository.CreateOperationTypeDraft("org_a", OperationDraft("engagement"), Now);
        Assert.Equal(1, v1.Version);
        Assert.Throws<OperationsConflictException>(() =>
            repository.CreateOperationTypeDraft("org_a", OperationDraft("engagement"), Now.AddSeconds(1)));
        repository.PublishOperationType("org_a", "engagement", null, Now.AddSeconds(2));
        Assert.Equal(2, repository.CreateOperationTypeDraft("org_a", OperationDraft("engagement"), Now.AddSeconds(3)).Version);
        Assert.Equal(2, repository.ListOperationTypes("org_a").Count);
        Assert.Null(repository.GetOperationType("org_b", "engagement"));

        var party = repository.CreateParty("org_a", "Acme", "organization", null, null, Owner, Now);
        Assert.Equal("Acme", repository.GetParty("org_a", party.PartyId)!.DisplayName);
        Assert.Null(repository.GetParty("org_b", party.PartyId));

        var operation = repository.CreateOperation(
            "org_a", "engagement", null, "First", "Description", "high", null, party.PartyId,
            Fields("hello"), Owner, Now);
        Assert.Equal("open", operation.State);
        Assert.Equal("high", operation.Priority);
        Assert.Null(repository.GetOperation("org_b", operation.OperationId));
        Assert.Single(repository.ListOperations("org_a"));

        var transitioned = repository.TransitionOperation(
            "org_a", operation.OperationId, "in_progress", operation.UpdatedAt, Owner, Now.AddSeconds(1))!;
        Assert.Equal("in_progress", transitioned.NewState);
        Assert.NotNull(transitioned.TimelineId);
        Assert.Throws<OperationsPreconditionFailedException>(() =>
            repository.UpdateOperation(
                "org_a", operation.OperationId,
                new OperationUpdateInput("Second", null, null, null, null, null),
                operation.UpdatedAt, Owner, Now.AddSeconds(2)));

        var updated = repository.UpdateOperation(
            "org_a", operation.OperationId,
            new OperationUpdateInput("Second", null, null, null, null, null),
            transitioned.Current.UpdatedAt, Owner, Now.AddSeconds(3))!;
        Assert.Equal("Second", updated.Current.Title);
        Assert.Contains("title", updated.ChangedFields);

        var link = repository.CreateOperationLink(
            "org_a", operation.OperationId, "project_context", "project", "proj_1", null,
            Owner, Now.AddSeconds(4))!;
        Assert.Single(repository.ListOperationLinks("org_a", operation.OperationId));
        Assert.Throws<OperationsConflictException>(() =>
            repository.CreateOperationLink(
                "org_a", operation.OperationId, "project_context", "project", "proj_1", null,
                Owner, Now.AddSeconds(5)));
        repository.RemoveOperationLink("org_a", operation.OperationId, link.Link.LinkId, "cleanup", Owner, Now.AddSeconds(6));

        var timeline = repository.ListOrganizationTimelinePage("org_a");
        Assert.True(timeline.Items.Count >= 4);
        Assert.All(timeline.Items, item => Assert.Equal("org_a", item.OrganizationId));

        using var context = OperationsModuleDatabase.CreateDbContext(path);
        context.UseScope(DataScope.ForOrganization("org_a"));
        Assert.Equal(1, await context.Operations.CountAsync());
        Assert.Equal(1, await context.Parties.CountAsync());
        Assert.True(await context.OperationTimelines.CountAsync() >= 4);
        Assert.True(await context.BusinessEvents.CountAsync() >= 4);
    }

    [Fact]
    public async Task Records_relations_index_and_parties_preserve_validation_and_restore()
    {
        var (database, repository, path) = await CreateAsync();
        using var _database = database;
        repository.CreateOperationTypeDraft("org_a", OperationDraft("engagement"), Now);
        repository.PublishOperationType("org_a", "engagement", 1, Now);
        repository.CreateRecordTypeDraft("org_a", RecordDraft("note"), Now);
        repository.PublishRecordType("org_a", "note", 1, Now);
        var operation = repository.CreateOperation(
            "org_a", "engagement", 1, "Op", null, null, null, null, Fields("s"), Owner, Now);
        var party = repository.CreateParty("org_a", "Client", "organization", null, null, Owner, Now);

        var created = repository.CreateRecord(
            "org_a", operation.OperationId, "note", null, "draft", RecordFields("Alpha"),
            [new RecordRelationInput("client", "party", party.PartyId)], null, Owner, Now)!;
        Assert.Contains("Alpha", created.Snapshot.Record.FieldsJson);
        Assert.Single(created.Snapshot.Relations);
        Assert.Single(created.Snapshot.Index);
        Assert.Single(repository.ListRecords(
            "org_a", operation.OperationId,
            indexFilters: [new OperationsIndexFilter("name", "Alpha")]));
        Assert.Empty(repository.ListRecords(
            "org_a", operation.OperationId,
            indexFilters: [new OperationsIndexFilter("name", "Missing")]));
        Assert.Null(repository.GetRecord("org_b", operation.OperationId, created.Snapshot.Record.RecordId));

        var changed = repository.UpdateRecord(
            "org_a", operation.OperationId, created.Snapshot.Record.RecordId,
            RecordFields("Beta"), "submitted", null, created.Snapshot.Record.UpdatedAt,
            Owner, Now.AddSeconds(1))!;
        Assert.True(changed.Changed);
        Assert.Contains("state", changed.ChangedFields);
        Assert.Contains("name", changed.ChangedFields);
        Assert.Single(repository.ListRecords(
            "org_a", operation.OperationId,
            indexFilters: [new OperationsIndexFilter("name", "Beta")]));

        repository.RestoreRecord(changed.Previous, changed.TimelineId);
        var restored = repository.GetRecord("org_a", operation.OperationId, created.Snapshot.Record.RecordId)!;
        Assert.Equal("draft", restored.Record.State);
        Assert.Contains("Alpha", restored.Record.FieldsJson);

        var partyUpdated = repository.UpdateParty(
            "org_a", party.PartyId, "Renamed", null, null, null, party.UpdatedAt, Owner, Now.AddSeconds(2))!;
        Assert.Equal("Renamed", partyUpdated.Current.DisplayName);
        Assert.Contains("displayName", partyUpdated.ChangedFields);

        using var context = OperationsModuleDatabase.CreateDbContext(path);
        context.UseScope(DataScope.ForOrganization("org_a"));
        Assert.Equal(1, await context.Records.CountAsync());
        Assert.Equal(1, await context.RecordRelations.CountAsync());
        Assert.Equal(1, await context.RecordIndexes.CountAsync());
    }

    [Fact]
    public async Task Idempotency_and_purge_admin_paths_are_org_scoped_and_counted()
    {
        var (database, repository, path) = await CreateAsync();
        using var _database = database;
        repository.SaveIdempotency(new OperationsIdempotencyRecord(
            "org_a", "key_1", "fingerprint", 201, "application/json", "/orders/1", "{}", "res_1", Now));
        Assert.True(repository.TryGetIdempotency("org_a", "key_1", out var record));
        Assert.Equal("res_1", record.ResourceId);
        Assert.False(repository.TryGetIdempotency("org_b", "key_1", out _));

        repository.CreateOperationTypeDraft("org_a", OperationDraft("engagement"), Now);
        repository.PublishOperationType("org_a", "engagement", 1, Now);
        var operation = repository.CreateOperation(
            "org_a", "engagement", 1, "A", null, null, null, null, Fields("a"), Owner, Now);
        repository.CreateParty("org_a", "P", "person", null, null, Owner, Now);
        repository.CreateParty("org_b", "Q", "person", null, null, Owner, Now);
        repository.SaveIdempotency(new OperationsIdempotencyRecord(
            "org_b", "key_2", "fingerprint", 200, null, null, null, null, Now.AddMinutes(5)));

        Assert.Equal(1, repository.PurgeIdempotencyBefore("org_a", Now.AddSeconds(1)));
        var removed = repository.PurgeOrganization("org_a");
        Assert.True(removed >= 4);
        Assert.Null(repository.GetOperation("org_a", operation.OperationId!));
        Assert.Null(repository.GetParty("org_a", repository.ListParties("org_a").FirstOrDefault()?.PartyId ?? "missing"));
        Assert.Single(repository.ListParties("org_b"));
        Assert.False(repository.TryGetIdempotency("org_a", "key_1", out _));

        Assert.True(repository.PurgeAllData() >= 2);
        Assert.Empty(repository.ListParties("org_b"));
        Assert.False(repository.TryGetIdempotency("org_b", "key_2", out _));

        using var context = OperationsModuleDatabase.CreateDbContext(path);
        context.UseScope(DataScope.ForOrganization("org_a"));
        Assert.Equal(0, await context.Operations.CountAsync());
        Assert.Equal(0, await context.Parties.CountAsync());
    }

    [Fact]
    public async Task Purge_removes_rule_runs_actions_cursors_and_automation_identity_designations()
    {
        var (database, repository, path) = await CreateAsync();
        using var _database = database;
        var timestamp = Now.ToString("O", CultureInfo.InvariantCulture);
        foreach (var org in new[] { "org_a", "org_b" })
        {
            using var context = OperationsModuleDatabase.CreateDbContext(path);
            context.UseScope(DataScope.ForOrganization(org));
            context.AutomationIdentityDesignations.Add(new AutomationIdentityDesignationEntity
            {
                OrganizationId = org,
                ServiceIdentityId = "svc_" + org,
                DesignatedAt = timestamp,
                UpdatedAt = timestamp,
            });
            context.RuleEventCursors.Add(new RuleEventCursorEntity
            {
                OrganizationId = org,
                LastSequence = 3,
                UpdatedAt = timestamp,
            });
            context.RuleRuns.Add(new RuleRunEntity
            {
                RuleRunId = "rr_" + org,
                OrganizationId = org,
                RuleId = "rule_" + org,
                RuleVersion = 1,
                TriggerOrEventKey = "key_" + org,
                StateReadAt = timestamp,
                Status = "succeeded",
                ActionResultsJson = "[]",
                AttemptCount = 1,
                AutomationIdentityId = "svc_" + org,
                CreatedAt = timestamp,
                UpdatedAt = timestamp,
            });
            context.RuleRunActions.Add(new RuleRunActionEntity
            {
                RuleRunActionId = "rra_" + org,
                OrganizationId = org,
                RuleRunId = "rr_" + org,
                ActionIndex = 0,
                ActionKind = "create_work_item",
                Status = "succeeded",
                ResultJson = "{}",
                CreatedAt = timestamp,
                UpdatedAt = timestamp,
            });
            await context.SaveChangesAsync();
        }

        Assert.True(repository.PurgeOrganization("org_a") >= 4);
        using (var context = OperationsModuleDatabase.CreateDbContext(path))
        {
            context.UseScope(DataScope.ForOrganization("org_a"));
            Assert.Equal(0, await context.RuleRuns.CountAsync());
            Assert.Equal(0, await context.RuleRunActions.CountAsync());
            Assert.Equal(0, await context.RuleEventCursors.CountAsync());
            Assert.Equal(0, await context.AutomationIdentityDesignations.CountAsync());
        }

        using (var context = OperationsModuleDatabase.CreateDbContext(path))
        {
            context.UseScope(DataScope.ForOrganization("org_b"));
            Assert.Equal(1, await context.RuleRuns.CountAsync());
            Assert.Equal(1, await context.RuleRunActions.CountAsync());
            Assert.Equal(1, await context.RuleEventCursors.CountAsync());
            Assert.Equal(1, await context.AutomationIdentityDesignations.CountAsync());
        }

        Assert.True(repository.PurgeAllData() >= 4);
        using (var context = OperationsModuleDatabase.CreateDbContext(path))
        {
            context.UseScope(DataScope.ForOrganization("org_b"));
            Assert.Equal(0, await context.RuleRuns.CountAsync());
            Assert.Equal(0, await context.RuleRunActions.CountAsync());
            Assert.Equal(0, await context.RuleEventCursors.CountAsync());
            Assert.Equal(0, await context.AutomationIdentityDesignations.CountAsync());
        }
    }

    [Fact]
    public async Task Async_contracts_round_trip_cancel_and_respect_scope()
    {
        var (database, repository, _) = await CreateAsync();
        using var _database = database;
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            repository.ListPartiesAsync("org_a", cancelled.Token));

        await repository.CreateOperationTypeDraftAsync("org_a", OperationDraft("engagement"), Now);
        await repository.PublishOperationTypeAsync("org_a", "engagement", 1, Now);
        var operation = await repository.CreateOperationAsync(
            "org_a", "engagement", 1, "Async", null, null, null, null, Fields("x"), Owner, Now);
        var loaded = await repository.GetOperationAsync("org_a", operation.OperationId!);
        Assert.Equal("Async", loaded!.Title);
        Assert.Null(await repository.GetOperationAsync("org_b", operation.OperationId!));
        var party = await repository.CreatePartyAsync("org_a", "Async party", "person", null, null, Owner, Now);
        Assert.Single(await repository.ListPartiesAsync("org_a"));
        Assert.Equal(party.PartyId, (await repository.GetPartyAsync("org_a", party.PartyId))!.PartyId);
        Assert.True(await repository.PurgeOrganizationAsync("org_a") >= 1);
        Assert.Equal(0, await repository.PurgeAllDataAsync());
    }
}
