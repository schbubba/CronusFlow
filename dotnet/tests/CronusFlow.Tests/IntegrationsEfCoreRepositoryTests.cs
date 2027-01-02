using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using CronusFlow.Data;
using CronusFlow.Operations;
using CronusFlow.Operations.Data;

namespace CronusFlow.Tests;

[Collection("EfCorePersistenceSequential")]
public sealed class IntegrationsEfCoreRepositoryTests
{
    private static readonly DateTimeOffset BaseTime =
        new(2026, 12, 28, 10, 0, 0, TimeSpan.Zero);

    private static async Task<(SqliteTestDatabase Database, string Path, IntegrationsRepository Repository)>
        CreateRepositoryAsync(string prefix)
    {
        var database = new SqliteTestDatabase(prefix);
        await database.InitializeAsync(OperationsModuleDatabase.CreateDescriptor());
        var path = Path.Combine(database.DataDirectory, OperationsModuleDatabase.DatabaseFileName);
        return (database, path, new IntegrationsRepository(path));
    }

    private static IntegrationConnectionWriteInput ConnectionInput(
        string name = "Intake hook",
        string? secret = "vault://integrations/intake",
        string? status = null) =>
        new(
            name,
            IntegrationAdapterKinds.Webhook,
            secret,
            status,
            JsonSerializer.SerializeToElement(new { endpointUrl = "https://example.test/hook" }));

    [Fact]
    public async Task Connections_grants_and_endpoints_preserve_scope_validation_conflicts_and_mutations()
    {
        var (database, _, repository) = await CreateRepositoryAsync("ops-int-repo-connections");
        using var _ = database;

        Assert.Throws<OperationsValidationException>(() => repository.CreateConnection(
            "org_a",
            new IntegrationConnectionWriteInput(
                "Raw secret", "webhook", "plain-secret-value", null, null),
            BaseTime));

        var created = repository.CreateConnection("org_a", ConnectionInput(), BaseTime);
        Assert.False(created.Reused);
        Assert.StartsWith("conn_", created.Current.ConnectionId);
        Assert.Equal(1, created.Current.Version);
        Assert.Equal("vault://integrations/intake", created.Current.SecretReference);
        Assert.Null(repository.GetConnection("org_b", created.Current.ConnectionId));
        Assert.Empty(repository.ListConnections("org_b"));

        Assert.Throws<OperationsConflictException>(() =>
            repository.CreateConnection("org_a", ConnectionInput(), BaseTime.AddSeconds(1)));

        Assert.Throws<OperationsPreconditionFailedException>(() => repository.UpdateConnection(
            "org_a", created.Current.ConnectionId,
            new IntegrationConnectionWriteInput("Renamed", null, null, null, null),
            BaseTime.AddMinutes(5), BaseTime.AddMinutes(1)));

        var updated = repository.UpdateConnection(
            "org_a", created.Current.ConnectionId,
            new IntegrationConnectionWriteInput(
                "Renamed hook", null, "vault://integrations/intake-v2", "disabled", null),
            created.Current.UpdatedAt, BaseTime.AddMinutes(1));
        Assert.Equal(2, updated.Current.Version);
        Assert.Equal("disabled", updated.Current.Status);
        Assert.Contains("name", updated.ChangedFields);
        Assert.Contains("secretReference", updated.ChangedFields);

        Assert.Throws<OperationsValidationException>(() => repository.CreateGrant(
            "org_a", created.Current.ConnectionId,
            new IntegrationGrantWriteInput("rule", "rule_1", ["not-allowed"], null),
            BaseTime));

        var grant = repository.CreateGrant(
            "org_a", created.Current.ConnectionId,
            new IntegrationGrantWriteInput(
                "rule", "rule_1", [IntegrationActionOperations.NotificationDeliver], null),
            BaseTime);
        Assert.Equal("active", grant.Current.Status);
        Assert.Null(repository.GetGrant("org_b", grant.Current.GrantId));
        var revoked = repository.UpdateGrant(
            "org_a", grant.Current.GrantId,
            new IntegrationGrantWriteInput(null, null, null, "revoked"),
            grant.Current.UpdatedAt, BaseTime.AddMinutes(2)).Current;
        Assert.Equal("revoked", revoked.Status);
        Assert.Equal(2, revoked.Version);

        var endpoint = repository.CreateEndpoint(
            "org_a",
            new IntegrationEndpointWriteInput(
                created.Current.ConnectionId, "Orders intake", "work_item.create",
                JsonSerializer.SerializeToElement(new { priority = "high", kind = "task" }),
                null, 4096, 30, 120),
            BaseTime).Current;
        Assert.StartsWith("inend_", endpoint.EndpointId);
        Assert.Equal(4096, endpoint.MaxBodyBytes);
        Assert.Equal(30, endpoint.RateLimitPerMinute);
        Assert.Equal(120, endpoint.ReplayWindowSeconds);
        Assert.Single(repository.ListEndpoints("org_a"));
        Assert.Empty(repository.ListEndpoints("org_b"));
        Assert.Null(repository.GetEndpoint("org_b", endpoint.EndpointId));
        Assert.Equal(endpoint.EndpointId, repository.FindInboundEndpoint(endpoint.EndpointId)!.EndpointId);

        Assert.Throws<OperationsConflictException>(() => repository.CreateEndpoint(
            "org_a",
            new IntegrationEndpointWriteInput(
                created.Current.ConnectionId, "Orders intake", "event.record",
                null, null, null, null, null),
            BaseTime.AddSeconds(2)));

        var changed = repository.UpdateEndpoint(
            "org_a", endpoint.EndpointId,
            new IntegrationEndpointWriteInput(
                null, "Orders intake v2", null, null, "disabled", 8192, 40, 300),
            endpoint.UpdatedAt, BaseTime.AddMinutes(3)).Current;
        Assert.Equal(2, changed.Version);
        Assert.Equal("disabled", changed.Status);
        Assert.Equal(8192, changed.MaxBodyBytes);
        Assert.Throws<OperationsValidationException>(() => repository.UpdateEndpoint(
            "org_a", endpoint.EndpointId,
            new IntegrationEndpointWriteInput(
                "conn_other", null, null, null, null, null, null, null),
            changed.UpdatedAt, BaseTime.AddMinutes(4)));

        repository.DeleteConnectionForRollback("org_a", created.Current.ConnectionId);
        Assert.Null(repository.GetConnection("org_a", created.Current.ConnectionId));
        repository.DeleteGrantForRollback("org_a", grant.Current.GrantId);
        Assert.Null(repository.GetGrant("org_a", grant.Current.GrantId));
        repository.DeleteEndpointForRollback("org_a", endpoint.EndpointId);
        Assert.Null(repository.GetEndpoint("org_a", endpoint.EndpointId));
    }

    [Fact]
    public async Task Inbound_events_create_receipts_work_items_events_and_dedupe_duplicates()
    {
        var (database, path, repository) = await CreateRepositoryAsync("ops-int-repo-inbound");
        using var _ = database;
        var connection = repository.CreateConnection("org_a", ConnectionInput(), BaseTime).Current;
        var endpoint = repository.CreateEndpoint(
            "org_a",
            new IntegrationEndpointWriteInput(
                connection.ConnectionId, "Orders intake", "work_item.create",
                JsonSerializer.SerializeToElement(new { priority = "high", kind = "task" }),
                null, null, null, null),
            BaseTime).Current;

        var rejected = repository.RecordInboundRejected(
            "org_a", endpoint, "evt_rejected", "verification.invalid", "hash", 12,
            BaseTime.AddSeconds(1));
        Assert.Equal(IntegrationReceiptStatuses.Rejected, rejected.Status);
        Assert.False(repository.HasInboundReceipt("org_a", endpoint.EndpointId, "evt_rejected"));

        var accepted = repository.AcceptInboundEvent(
            "org_a", endpoint, "evt_1", "payload-hash", 42, "order.created",
            BaseTime.AddSeconds(2));
        Assert.False(accepted.Duplicate);
        Assert.NotNull(accepted.WorkItemId);
        Assert.NotEmpty(accepted.BusinessEventId);
        Assert.True(repository.HasInboundReceipt("org_a", endpoint.EndpointId, "evt_1"));
        Assert.Equal(2, repository.CountInboundRequests("org_a", endpoint.EndpointId, BaseTime));
        Assert.Equal(2, repository.ListReceipts("org_a", endpoint.EndpointId).Count);
        Assert.Null(repository.ListReceipts("org_a", endpoint.EndpointId)
            .Single(item => item.ReceiptId == rejected.ReceiptId).DedupeKey);

        await using (var context = OperationsModuleDatabase.CreateDbContext(path))
        {
            context.UseScope(DataScope.ForOrganization("org_a"));
            var workItem = await context.WorkItems.SingleAsync();
            Assert.Equal("Integration event: order.created", workItem.Title);
            Assert.Equal("high", workItem.Priority);
            Assert.Equal("task", workItem.Kind);
            Assert.Equal("open", workItem.Status);
            Assert.Equal(1, await context.BusinessEvents.CountAsync());
        }

        var duplicate = repository.AcceptInboundEvent(
            "org_a", endpoint, "evt_1", "payload-hash", 42, "order.created",
            BaseTime.AddSeconds(3));
        Assert.True(duplicate.Duplicate);
        Assert.Empty(duplicate.BusinessEventId);
        Assert.Null(duplicate.WorkItemId);
        Assert.Equal(2, repository.ListReceipts("org_a").Count);

        await using (var context = OperationsModuleDatabase.CreateDbContext(path))
        {
            context.UseScope(DataScope.ForOrganization("org_a"));
            var dup = await context.BusinessEventDuplicates.SingleAsync();
            Assert.Equal(1, dup.DuplicateCount);
            Assert.Equal("integration.event.received", dup.EventType);
        }

        Assert.Empty(repository.ListReceipts("org_b"));
        Assert.Equal(0, repository.CountInboundRequests("org_b", endpoint.EndpointId, BaseTime));
    }

    [Fact]
    public async Task Inbound_rate_limit_is_enforced_inside_the_receipt_transaction()
    {
        var (database, _, repository) = await CreateRepositoryAsync("ops-int-repo-rate");
        using var _ = database;
        var connection = repository.CreateConnection("org_a", ConnectionInput(), BaseTime).Current;
        var endpoint = repository.CreateEndpoint(
            "org_a",
            new IntegrationEndpointWriteInput(
                connection.ConnectionId, "Limited intake", "work_item.create",
                JsonSerializer.SerializeToElement(new { priority = "high", kind = "task" }),
                null, null, 1, null),
            BaseTime).Current;

        var rejected = repository.RecordInboundRejected(
            "org_a", endpoint, "evt_rejected_1", "verification.invalid", "hash", 12,
            BaseTime, rateLimitPerMinute: 1);
        Assert.Equal(IntegrationReceiptStatuses.Rejected, rejected.Status);
        Assert.Single(repository.ListReceipts("org_a", endpoint.EndpointId));

        Assert.Throws<OperationsRateLimitedException>(() => repository.RecordInboundRejected(
            "org_a", endpoint, "evt_rejected_2", "verification.invalid", "hash", 12,
            BaseTime.AddSeconds(1), rateLimitPerMinute: 1));
        Assert.Throws<OperationsRateLimitedException>(() => repository.AcceptInboundEvent(
            "org_a", endpoint, "evt_accept_2", "hash", 12, "order.created",
            BaseTime.AddSeconds(2), rateLimitPerMinute: 1));
        Assert.Single(repository.ListReceipts("org_a", endpoint.EndpointId));
    }

    [Fact]
    public async Task Accepted_inbound_duplicate_retry_is_not_rate_limited()
    {
        var (database, _, repository) = await CreateRepositoryAsync("ops-int-repo-rate-dedupe");
        using var _ = database;
        var connection = repository.CreateConnection("org_a", ConnectionInput(), BaseTime).Current;
        var endpoint = repository.CreateEndpoint(
            "org_a",
            new IntegrationEndpointWriteInput(
                connection.ConnectionId, "Limited duplicate intake", "work_item.create",
                JsonSerializer.SerializeToElement(new { priority = "high", kind = "task" }),
                null, null, 1, null),
            BaseTime).Current;

        var accepted = repository.AcceptInboundEvent(
            "org_a", endpoint, "evt_accept_1", "hash", 12, "order.created",
            BaseTime, rateLimitPerMinute: 1);
        Assert.False(accepted.Duplicate);

        var duplicate = repository.AcceptInboundEvent(
            "org_a", endpoint, "evt_accept_1", "hash", 12, "order.created",
            BaseTime.AddSeconds(1), rateLimitPerMinute: 1);
        Assert.True(duplicate.Duplicate);
        Assert.Equal(accepted.ReceiptId, duplicate.ReceiptId);
        Assert.Null(duplicate.WorkItemId);
        Assert.Single(repository.ListReceipts("org_a", endpoint.EndpointId));

        Assert.Throws<OperationsRateLimitedException>(() => repository.AcceptInboundEvent(
            "org_a", endpoint, "evt_accept_2", "hash", 12, "order.created",
            BaseTime.AddSeconds(2), rateLimitPerMinute: 1));
        Assert.Single(repository.ListReceipts("org_a", endpoint.EndpointId));
    }

    [Fact]
    public async Task Actions_claim_retry_unknown_exception_and_resolution_follow_state_machines()
    {
        var (database, _, repository) = await CreateRepositoryAsync("ops-int-repo-actions");
        using var _ = database;
        var connection = repository.CreateConnection("org_a", ConnectionInput(), BaseTime).Current;
        var grant = repository.CreateGrant(
            "org_a", connection.ConnectionId,
            new IntegrationGrantWriteInput(
                "rule", "rule_1", [IntegrationActionOperations.NotificationDeliver], null),
            BaseTime).Current;
        var payload = JsonSerializer.SerializeToElement(new { conditionKey = "overdue" });

        var queued = repository.EnqueueIntegrationAction(
            "org_a",
            new IntegrationActionEnqueueInput(
                connection.ConnectionId, IntegrationActionOperations.NotificationDeliver,
                "rule_1", "notif:1", payload),
            BaseTime.AddSeconds(1));
        Assert.True(queued.Created);
        Assert.Equal(IntegrationActionStatuses.Pending, queued.Action.Status);
        var duplicate = repository.EnqueueIntegrationAction(
            "org_a",
            new IntegrationActionEnqueueInput(
                connection.ConnectionId, IntegrationActionOperations.NotificationDeliver,
                "rule_1", "notif:1", payload),
            BaseTime.AddSeconds(2));
        Assert.False(duplicate.Created);
        Assert.Equal(queued.Action.ActionId, duplicate.Action.ActionId);

        Assert.Throws<OperationsConflictException>(() => repository.EnqueueIntegrationAction(
            "org_a",
            new IntegrationActionEnqueueInput(
                connection.ConnectionId, IntegrationActionOperations.NotificationDeliver,
                "rule_without_grant", "notif:2", payload),
            BaseTime.AddSeconds(3)));

        var claimed = Assert.Single(repository.ClaimDueIntegrationActions(
            "dispatcher", BaseTime.AddSeconds(30), BaseTime.AddSeconds(4)));
        Assert.Equal(IntegrationActionStatuses.Dispatching, claimed.Status);
        Assert.Equal(1, claimed.Attempts);
        Assert.Equal("dispatcher", claimed.LeaseOwner);

        var failed = repository.FailIntegrationAction(
            "org_a", claimed.ActionId, "dispatcher", "provider.rejected",
            "Provider rejected the hook.", 2, TimeSpan.FromSeconds(10), BaseTime.AddSeconds(5));
        Assert.NotNull(failed);
        Assert.False(failed!.Value.Final);
        Assert.Equal(IntegrationActionStatuses.Pending, failed.Value.Action.Status);
        Assert.Equal(BaseTime.AddSeconds(15), failed.Value.Action.NextAttemptAt);

        claimed = Assert.Single(repository.ClaimDueIntegrationActions(
            "dispatcher", BaseTime.AddSeconds(60), BaseTime.AddSeconds(16)));
        Assert.Equal(2, claimed.Attempts);
        var finalFailure = repository.FailIntegrationAction(
            "org_a", claimed.ActionId, "dispatcher", "provider.rejected",
            "Provider rejected the hook.", 2, TimeSpan.Zero, BaseTime.AddSeconds(17));
        Assert.NotNull(finalFailure);
        Assert.True(finalFailure!.Value.Final);
        Assert.Equal(IntegrationActionStatuses.Failed, finalFailure.Value.Action.Status);

        var retried = repository.RetryFailedIntegrationAction(
            "org_a", queued.Action.ActionId, BaseTime.AddSeconds(18))!;
        Assert.Equal(IntegrationActionStatuses.Pending, retried.Status);
        Assert.Equal(0, retried.Attempts);

        claimed = repository.ClaimDueIntegrationActions(
            "dispatcher", BaseTime.AddSeconds(90), BaseTime.AddSeconds(19)).Single();
        var unknown = repository.MarkIntegrationActionUnknown(
            "org_a", claimed.ActionId, "dispatcher", "provider.unknown",
            "Provider timed out after request.", BaseTime.AddSeconds(20));
        Assert.NotNull(unknown);
        Assert.Equal(IntegrationActionStatuses.Unknown, unknown!.Action.Status);
        Assert.Equal("open", unknown.Exception.Status);
        Assert.Equal(claimed.ActionId, unknown.Exception.ActionId);

        Assert.Throws<OperationsConflictException>(() =>
            repository.RetryFailedIntegrationAction("org_a", claimed.ActionId, BaseTime.AddSeconds(21)));
        Assert.Single(repository.ListExceptions("org_a"));
        Assert.Empty(repository.ListExceptions("org_b"));
        Assert.Single(repository.ListActions("org_a", limit: 1));

        var resolved = repository.ResolveIntegrationException(
            "org_a", unknown.Exception.ExceptionId, "Provider confirmed no send.",
            BaseTime.AddSeconds(22));
        Assert.Equal("resolved", resolved.Status);
        Assert.Equal("Provider confirmed no send.", resolved.ResolutionNote);
        await using (var context = OperationsModuleDatabase.CreateDbContext(
            Path.Combine(database.DataDirectory, OperationsModuleDatabase.DatabaseFileName)))
        {
            context.UseScope(DataScope.ForOrganization("org_a"));
            var workItem = await context.WorkItems.SingleAsync(
                item => item.WorkItemId == unknown.Exception.WorkItemId);
            Assert.Equal("done", workItem.Status);
        }

        repository.UpdateGrant(
            "org_a", grant.GrantId,
            new IntegrationGrantWriteInput(null, null, null, "revoked"),
            grant.UpdatedAt, BaseTime.AddSeconds(23));
        Assert.Throws<OperationsConflictException>(() => repository.EnqueueIntegrationAction(
            "org_a",
            new IntegrationActionEnqueueInput(
                connection.ConnectionId, IntegrationActionOperations.NotificationDeliver,
                "rule_1", "notif:3", payload),
            BaseTime.AddSeconds(24)));
    }

    [Fact]
    public async Task Async_contract_round_trips_and_honors_cancellation()
    {
        var (database, _, repository) = await CreateRepositoryAsync("ops-int-repo-async");
        using var _ = database;
        IIntegrationsOperationsRepository contract = repository;

        using (var cancellation = new CancellationTokenSource())
        {
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                contract.ListConnectionsAsync("org_a", cancellation.Token));
        }

        var created = await contract.CreateConnectionAsync(
            "org_a", ConnectionInput(), BaseTime, CancellationToken.None);
        var listed = await contract.ListConnectionsAsync("org_a", CancellationToken.None);
        Assert.Equal(created.Current.ConnectionId, Assert.Single(listed).ConnectionId);
        Assert.Empty(await contract.ListConnectionsAsync("org_b", CancellationToken.None));

        var endpoint = await contract.CreateEndpointAsync(
            "org_a",
            new IntegrationEndpointWriteInput(
                created.Current.ConnectionId, "Async intake", "event.record", null, null, null, null, null),
            BaseTime,
            CancellationToken.None);
        Assert.NotNull(await contract.GetEndpointAsync("org_a", endpoint.Current.EndpointId));
        Assert.Single(await contract.ListEndpointsAsync("org_a"));
    }
}
