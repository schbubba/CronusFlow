using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using StoryForge.Data;
using StoryForge.Webhooks;
using StoryForge.Webhooks.Data;

namespace StoryForge.Tests;

[Collection("EfCorePersistenceSequential")]
public sealed class WebhooksEfCoreTests
{
    private static readonly DateTimeOffset Now =
        new(2026, 12, 28, 12, 0, 0, TimeSpan.Zero);

    private static WebhookSubscriptionRecord Subscription(
        string org = "org_alpha",
        string id = "whs_one",
        string? projectId = null) =>
        new(
            org,
            id,
            "Order hook",
            projectId,
            "https://93.184.216.34/hook",
            ["run.succeeded"],
            1,
            WebhookSecretReferences.ForSubscription(org, id),
            WebhookSubscriptionStatuses.Active,
            1,
            null,
            Now,
            Now,
            null);

    private static WebhookEventRecord Event(string key = "run:run_1:succeeded") =>
        new(
            "wevt_1",
            "org_alpha",
            null,
            "run.succeeded",
            1,
            key,
            "run",
            "run_1",
            "{\"id\":\"wevt_1\"}",
            Now,
            Now,
            Now.AddDays(30));

    private static WebhooksRepository Repository(
        WebhooksDbContext context,
        TrustedDataScopeSource? trusted = null) =>
        new(context, trusted ?? WebhooksModuleDatabase.CreateHostTrustedScopeSource());

    [Fact]
    public void Module_contracts_do_not_leak_ef_or_provider_types()
    {
        PersistenceTestSupport.AssertContractsDoNotLeakEfTypes(
            typeof(IWebhooksStore),
            typeof(IWebhooksSubscriptionRepository),
            typeof(IWebhooksDeliveryRepository),
            typeof(IWebhooksInboundRepository),
            typeof(IWebhooksIdempotencyRepository),
            typeof(IWebhooksReadQueries),
            typeof(IWebhooksTransactionRunner));
        var moduleAssembly = typeof(WebhookSubscriptionRecord).Assembly;
        var references = moduleAssembly.GetReferencedAssemblies().Select(item => item.Name).ToArray();
        Assert.DoesNotContain("Microsoft.EntityFrameworkCore", references);
        Assert.DoesNotContain("Microsoft.EntityFrameworkCore.Sqlite", references);
        Assert.DoesNotContain("Microsoft.Data.Sqlite", references);
        Assert.DoesNotContain("StoryForge.Data", references);
        Assert.DoesNotContain("StoryForge.Webhooks.Data", references);
        Assert.DoesNotContain(
            moduleAssembly.GetTypes(),
            type => typeof(DbContext).IsAssignableFrom(type));
    }

    [Fact]
    public async Task Fresh_initialization_creates_all_tables_indexes_and_version()
    {
        using var database = new SqliteTestDatabase("storyforge-webhooks");
        var descriptor = WebhooksModuleDatabase.CreateDescriptor();
        var results = await database.InitializeAsync(descriptor);
        Assert.Equal(StoryForgeSchemaInitializationKind.Created, results[0].Kind);
        var path = Path.Combine(database.DataDirectory, "webhooks.db");
        using var connection = new StoryForgeSqliteConnectionFactory().Open(path);
        Assert.Equal(9L, Scalar(connection,
            "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name IN ("
            + "'webhook_subscriptions','webhook_inbound_endpoints','webhook_idempotency_keys',"
            + "'webhook_events','webhook_deliveries','webhook_delivery_exceptions',"
            + "'webhook_event_cursors','webhook_inbound_receipts','webhook_inbound_triggers');"));
        Assert.Equal(25L, Scalar(connection,
            "SELECT COUNT(*) FROM sqlite_master WHERE type = 'index' AND name LIKE 'webhook_%';"));
        Assert.Equal(1L, Scalar(connection,
            "SELECT COUNT(*) FROM storyforge_schema WHERE module_name = 'webhooks' "
            + "AND schema_version = 1 AND provider = 'sqlite';"));
        Assert.Equal(0L, Scalar(connection,
            "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' "
            + "AND name IN ('schema_migrations', '__EFMigrationsHistory');"));
        Assert.Equal(1, new WebhookStore(path).SchemaVersion);
        var rerun = await database.InitializeAsync(descriptor);
        Assert.Equal(StoryForgeSchemaInitializationKind.Current, rerun[0].Kind);
    }

    [Fact]
    public async Task Existing_current_database_reopens_idempotently_and_newer_version_fails_closed()
    {
        using var database = new SqliteTestDatabase("storyforge-webhooks-baseline");
        var descriptor = WebhooksModuleDatabase.CreateDescriptor();
        await database.InitializeAsync(descriptor);
        var path = Path.Combine(database.DataDirectory, "webhooks.db");
        var store = PersistenceTestSupport.CreateWebhookStore(path);
        store.CreateSubscription(Subscription());
        var captured = store.CaptureEvent(Event(), Now, 30);
        Assert.True(captured.CreatedEvent);
        store.SaveEventCursor("org_alpha", "operations", 7, Now);

        var rerun = await database.InitializeAsync(descriptor);
        Assert.Equal(StoryForgeSchemaInitializationKind.Current, rerun[0].Kind);
        var reopened = PersistenceTestSupport.CreateWebhookStore(path);
        Assert.Equal(1, reopened.SchemaVersion);
        Assert.Equal("Order hook", reopened.GetSubscription("org_alpha", "whs_one")!.Name);
        Assert.Equal(1, reopened.GetEvent("org_alpha", "wevt_1")!.SchemaVersion);
        Assert.Equal(7, reopened.GetEventCursor("org_alpha", "operations"));

        using (var connection = new StoryForgeSqliteConnectionFactory().Open(path))
        using (var command = connection.CreateCommand())
        {
            command.CommandText =
                "UPDATE storyforge_schema SET schema_version = 99 WHERE module_name = 'webhooks';";
            command.ExecuteNonQuery();
        }

        var error = await Assert.ThrowsAsync<StoryForgeSchemaException>(() =>
            database.InitializeAsync(descriptor));
        Assert.Equal("schema_version_newer", error.Code);
    }

    [Fact]
    public async Task Existing_current_database_reopens_with_all_tables_and_rows()
    {
        using var database = new SqliteTestDatabase("storyforge-webhooks-reopen");
        var descriptor = WebhooksModuleDatabase.CreateDescriptor();
        await database.InitializeAsync(descriptor);
        var path = Path.Combine(database.DataDirectory, "webhooks.db");
        var seed = PersistenceTestSupport.CreateWebhookStore(path);
        seed.CreateSubscription(Subscription());
        seed.SaveEventCursor("org_alpha", "operations", 7, Now);

        var results = await database.InitializeAsync(descriptor);
        Assert.Equal(StoryForgeSchemaInitializationKind.Current, results[0].Kind);

        var reopened = PersistenceTestSupport.CreateWebhookStore(path);
        Assert.Equal("Order hook", reopened.GetSubscription("org_alpha", "whs_one")!.Name);
        Assert.Equal(7, reopened.GetEventCursor("org_alpha", "operations"));
        using var connection = new StoryForgeSqliteConnectionFactory().Open(path);
        Assert.Equal(9L, Scalar(connection,
            "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name IN ("
            + "'webhook_subscriptions','webhook_inbound_endpoints','webhook_idempotency_keys',"
            + "'webhook_events','webhook_deliveries','webhook_delivery_exceptions',"
            + "'webhook_event_cursors','webhook_inbound_receipts','webhook_inbound_triggers');"));
    }

    [Fact]
    public async Task Concurrent_duplicate_capture_returns_the_existing_event_idempotently()
    {
        using var database = new SqliteTestDatabase("storyforge-webhooks-concurrent-capture");
        await database.InitializeAsync(WebhooksModuleDatabase.CreateDescriptor());
        var path = Path.Combine(database.DataDirectory, "webhooks.db");
        var seed = PersistenceTestSupport.CreateWebhookStore(path);
        seed.CreateSubscription(Subscription());

        using var context1 = WebhooksModuleDatabase.CreateDbContext(path);
        using var context2 = WebhooksModuleDatabase.CreateDbContext(path);
        var repo1 = Repository(context1);
        var repo2 = Repository(context2);
        var results = await Task.WhenAll(
            Task.Run(() => repo1.CaptureEventAsync(Event(), Now, 30, CancellationToken.None)),
            Task.Run(() => repo2.CaptureEventAsync(Event(), Now, 30, CancellationToken.None)));

        Assert.Equal(1, results.Count(item => item.CreatedEvent));
        Assert.All(results, item => Assert.Equal("wevt_1", item.Event.EventId));
        using var check = WebhooksModuleDatabase.CreateDbContext(path);
        check.UseScope(DataScope.ForOrganization("org_alpha"));
        Assert.Equal(1, await check.Events.CountAsync());
        Assert.Equal(1, await check.Deliveries.CountAsync());
    }

    [Fact]
    public async Task Schema_and_restore_validation_fail_closed_for_dropped_objects_and_corrupt_files()
    {
        using var database = new SqliteTestDatabase("storyforge-webhooks-schema");
        var descriptor = WebhooksModuleDatabase.CreateDescriptor();
        await database.InitializeAsync(descriptor);
        var path = Path.Combine(database.DataDirectory, "webhooks.db");
        using (var connection = new StoryForgeSqliteConnectionFactory().Open(path))
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "DROP INDEX webhook_inbound_endpoints_endpoint_unique;";
            command.ExecuteNonQuery();
        }

        var invalid = await Assert.ThrowsAsync<StoryForgeSchemaException>(() =>
            database.InitializeAsync(descriptor));
        Assert.Equal("schema_invalid", invalid.Code);

        using var restoreDir = new TempDirectory("storyforge-webhooks-restore");
        var restore = await StoryForgeDatabaseMaintenance.ValidateRestoreAsync(
            descriptor, restoreDir.Path, CancellationToken.None);
        Assert.True(restore.CreatedEmpty);
        var restoredPath = Path.Combine(restoreDir.Path, "webhooks.db");
        Assert.True(File.Exists(restoredPath));
        using (var restoredConnection = new StoryForgeSqliteConnectionFactory().Open(restoredPath))
        using (var command = restoredConnection.CreateCommand())
        {
            command.CommandText =
                "SELECT COUNT(*) FROM storyforge_schema WHERE module_name = 'webhooks' AND schema_version = 1;";
            Assert.Equal(1L, Convert.ToInt64(command.ExecuteScalar()));
        }

        using var corruptDir = new TempDirectory("storyforge-webhooks-corrupt");
        await File.WriteAllBytesAsync(
            Path.Combine(corruptDir.Path, "webhooks.db"),
            "not a sqlite database"u8.ToArray());
        var corrupt = await Assert.ThrowsAsync<StoryForgeSchemaException>(() =>
            StoryForgeDatabaseMaintenance.ValidateRestoreAsync(
                descriptor, corruptDir.Path, CancellationToken.None));
        Assert.Equal("restore_integrity_failed", corrupt.Code);
    }

    [Fact]
    public async Task Repository_contracts_cover_writes_reads_scoping_concurrency_and_cancellation()
    {
        using var database = new SqliteTestDatabase("storyforge-webhooks-repo");
        var descriptor = WebhooksModuleDatabase.CreateDescriptor();
        await database.InitializeAsync(descriptor);
        var path = Path.Combine(database.DataDirectory, "webhooks.db");
        var trusted = WebhooksModuleDatabase.CreateHostTrustedScopeSource();
        using var context = WebhooksModuleDatabase.CreateDbContext(path);
        var repo = Repository(context, trusted);

        var created = await repo.CreateSubscriptionAsync(Subscription(), CancellationToken.None);
        Assert.Equal(1, created.Version);
        await Assert.ThrowsAsync<WebhookConflictException>(() =>
            repo.CreateSubscriptionAsync(Subscription(id: "whs_two") with { Name = "ORDER HOOK" }, CancellationToken.None));
        await Assert.ThrowsAsync<WebhookVersionConflictException>(() =>
            repo.UpdateSubscriptionAsync(
                "org_alpha", "whs_one",
                new WebhookSubscriptionUpdate("Renamed", null, null, null, "disabled"),
                expectedVersion: 99, Now, CancellationToken.None));
        var updated = await repo.UpdateSubscriptionAsync(
            "org_alpha", "whs_one",
            new WebhookSubscriptionUpdate("Renamed", null, null, null, "disabled"),
            expectedVersion: 1, Now.AddMinutes(1), CancellationToken.None);
        Assert.Equal(2, updated!.Version);
        Assert.Null(await repo.GetSubscriptionAsync("org_beta", "whs_one", false, CancellationToken.None));
        Assert.Empty(await repo.ListSubscriptionsAsync("org_beta", CancellationToken.None));

        if (context.Database.CurrentTransaction is not null)
        {
            await context.Database.CurrentTransaction.DisposeAsync();
        }

        using var cancelContext = WebhooksModuleDatabase.CreateDbContext(path);
        var cancelRepo = Repository(cancelContext, trusted);
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            cancelRepo.GetSubscriptionAsync("org_alpha", "whs_one", false, canceled.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            cancelRepo.ListDeliveriesAsync(
                "org_alpha",
                new WebhookDeliveryFilter(),
                canceled.Token));

        using var secondContext = WebhooksModuleDatabase.CreateDbContext(path);
        var secondRepo = Repository(secondContext, trusted);
        var concurrent = await repo.GetSubscriptionAsync(
            "org_alpha", "whs_one", false, CancellationToken.None);
        Assert.NotNull(concurrent);
        var first = await secondRepo.UpdateSubscriptionAsync(
            "org_alpha", "whs_one",
            new WebhookSubscriptionUpdate("First", null, null, null, null),
            expectedVersion: 2, Now.AddMinutes(2), CancellationToken.None);
        Assert.Equal(3, first!.Version);

        using var staleContext = WebhooksModuleDatabase.CreateDbContext(path);
        var staleRepo = Repository(staleContext, trusted);
        var stale = await staleRepo.GetSubscriptionAsync(
            "org_alpha", "whs_one", false, CancellationToken.None);
        Assert.Equal(3, stale!.Version);
        using var freshContext = WebhooksModuleDatabase.CreateDbContext(path);
        var freshRepo = Repository(freshContext, trusted);
        var changed = await freshRepo.UpdateSubscriptionAsync(
            "org_alpha", "whs_one",
            new WebhookSubscriptionUpdate("Second", null, null, null, null),
            expectedVersion: 3, Now.AddMinutes(3), CancellationToken.None);
        Assert.Equal(4, changed!.Version);
        await Assert.ThrowsAsync<WebhookVersionConflictException>(() =>
            staleRepo.UpdateSubscriptionAsync(
                "org_alpha", "whs_one",
                new WebhookSubscriptionUpdate("Stale", null, null, null, null),
                expectedVersion: 3, Now.AddMinutes(4), CancellationToken.None));
    }

    [Fact]
    public void Delivery_listing_uses_bounded_deterministic_paging_and_cursors()
    {
        using var temp = new TempDirectory("storyforge-webhooks-paging");
        var path = Path.Combine(temp.Path, "webhooks.db");
        var store = PersistenceTestSupport.CreateWebhookStore(path);
        store.CreateSubscription(Subscription());
        for (var index = 0; index < 5; index++)
        {
            var eventTime = Now.AddMinutes(index);
            store.CaptureEvent(
                Event(key: $"run:run_{index}:succeeded") with { EventId = $"wevt_{index}" },
                eventTime,
                30);
        }

        var first = store.ListDeliveries(
            "org_alpha",
            new WebhookDeliveryFilter(Limit: 2));
        Assert.Equal(2, first.Items.Count);
        Assert.NotNull(first.NextCursor);
        var second = store.ListDeliveries(
            "org_alpha",
            new WebhookDeliveryFilter(Cursor: first.NextCursor, Limit: 2));
        Assert.Equal(2, second.Items.Count);
        Assert.NotNull(second.NextCursor);
        var third = store.ListDeliveries(
            "org_alpha",
            new WebhookDeliveryFilter(Cursor: second.NextCursor, Limit: 2));
        Assert.Single(third.Items);
        Assert.Null(third.NextCursor);
        var all = first.Items.Concat(second.Items).Concat(third.Items).ToArray();
        Assert.Equal(5, all.Select(item => item.DeliveryId).Distinct().Count());
        Assert.True(all[0].CreatedAt >= all[^1].CreatedAt);
        Assert.Empty(store.ListDeliveries(
            "org_beta",
            new WebhookDeliveryFilter()).Items);
    }

    [Fact]
    public async Task Transaction_runner_commits_and_rolls_back_multi_repository_operations()
    {
        using var database = new SqliteTestDatabase("storyforge-webhooks-tx");
        await database.InitializeAsync(WebhooksModuleDatabase.CreateDescriptor());
        var path = Path.Combine(database.DataDirectory, "webhooks.db");
        var trusted = WebhooksModuleDatabase.CreateHostTrustedScopeSource();

        using (var context = WebhooksModuleDatabase.CreateDbContext(path))
        {
            var repo = Repository(context, trusted);
            var runner = new WebhooksTransactionRunner(context);
            await Assert.ThrowsAsync<InvalidOperationException>(() => runner.ExecuteAsync<bool>(async ct =>
            {
                await repo.CreateSubscriptionAsync(Subscription(id: "whs_tx_rollback"), ct);
                throw new InvalidOperationException("rollback");
            }, CancellationToken.None));
        }

        using (var check = WebhooksModuleDatabase.CreateDbContext(path))
        {
            check.UseScope(DataScope.ForOrganization("org_alpha"));
            Assert.False(await check.Subscriptions.AnyAsync(item => item.SubscriptionId == "whs_tx_rollback"));
        }

        using (var context = WebhooksModuleDatabase.CreateDbContext(path))
        {
            var repo = Repository(context, trusted);
            var runner = new WebhooksTransactionRunner(context);
            var committed = await runner.ExecuteAsync(async ct =>
            {
                await repo.CreateSubscriptionAsync(Subscription(id: "whs_tx_commit"), ct);
                return true;
            }, CancellationToken.None);
            Assert.True(committed);
        }

        using (var check = WebhooksModuleDatabase.CreateDbContext(path))
        {
            check.UseScope(DataScope.ForOrganization("org_alpha"));
            Assert.True(await check.Subscriptions.AnyAsync(item => item.SubscriptionId == "whs_tx_commit"));
        }
    }

    [Fact]
    public void Organization_scoped_writes_and_trusted_purge_preserve_other_organizations()
    {
        using var temp = new TempDirectory("storyforge-webhooks-purge");
        var path = Path.Combine(temp.Path, "webhooks.db");
        var store = PersistenceTestSupport.CreateWebhookStore(path);
        store.CreateSubscription(Subscription("org_alpha", "whs_a"));
        store.CreateSubscription(Subscription("org_beta", "whs_b"));
        store.SaveEventCursor("org_alpha", "operations", 1, Now);
        var removed = store.PurgeOrganization("org_alpha");
        Assert.True(removed >= 2);
        Assert.Null(store.GetSubscription("org_alpha", "whs_a"));
        Assert.NotNull(store.GetSubscription("org_beta", "whs_b"));
        Assert.Equal(0, store.GetEventCursor("org_alpha", "operations"));
        Assert.True(store.PurgeAllData() >= 1);
        Assert.Empty(store.ListSubscriptions("org_beta"));
    }

    [Fact]
    public async Task Diagnostics_redact_secret_values_and_paths()
    {
        using var database = new SqliteTestDatabase("storyforge-webhooks-diagnostics");
        await database.InitializeAsync(WebhooksModuleDatabase.CreateDescriptor());
        var path = Path.Combine(database.DataDirectory, "webhooks.db");
        var collector = new StoryForgeDiagnosticsCollector();
        var builder = new DbContextOptionsBuilder<WebhooksDbContext>();
        StoryForgeDbContextOptions.Apply(
            builder,
            path,
            StoryForgeDataProvider.Sqlite,
            collector);
        using var context = new WebhooksDbContext(builder.Options);
        var repo = Repository(context);
        await repo.CreateSubscriptionAsync(Subscription(), CancellationToken.None);
        var events = collector.Snapshot();
        Assert.NotEmpty(events);
        var serialized = string.Join("|", events.Select(item => $"{item.Operation}:{item.ElapsedMs}:{item.Outcome}"));
        foreach (var forbidden in new[] { "vault://webhooks", "whs_one", "org_alpha", path, "webhook_subscriptions", "INSERT" })
        {
            Assert.DoesNotContain(forbidden, serialized, StringComparison.OrdinalIgnoreCase);
        }
    }

    private static long Scalar(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToInt64(command.ExecuteScalar());
    }
}
