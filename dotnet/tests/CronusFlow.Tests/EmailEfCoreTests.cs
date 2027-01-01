using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using CronusFlow.Data;
using CronusFlow.Email;
using CronusFlow.Email.Data;

namespace CronusFlow.Tests;

[Collection("EfCorePersistenceSequential")]
public sealed class EmailEfCoreTests
{
    private static readonly DateTimeOffset Now =
        new(2026, 12, 28, 12, 0, 0, TimeSpan.Zero);

    private static string EmailPath(SqliteTestDatabase database) =>
        Path.Combine(database.DataDirectory, EmailModuleDatabase.DatabaseFileName);

    [Fact]
    public void Module_contracts_are_ef_free_and_the_context_has_no_migrations()
    {
        var moduleAssembly = typeof(IEmailStore).Assembly;
        var references = moduleAssembly.GetReferencedAssemblies().Select(item => item.Name).ToArray();
        Assert.DoesNotContain("Microsoft.EntityFrameworkCore", references);
        Assert.DoesNotContain("Microsoft.EntityFrameworkCore.Sqlite", references);
        Assert.DoesNotContain("Microsoft.Data.Sqlite", references);
        Assert.DoesNotContain("CronusFlow.Data", references);
        Assert.DoesNotContain("CronusFlow.Email.Data", references);
        Assert.DoesNotContain(
            moduleAssembly.GetTypes(),
            type => typeof(DbContext).IsAssignableFrom(type));

        using var context = EmailModuleDatabase.CreateDbContext(
            Path.Combine(Path.GetTempPath(), "cronusflow-email-model-" + Guid.NewGuid().ToString("N") + ".db"));
        Assert.Empty(context.Database.GetMigrations());
        Assert.Equal(1, EmailModuleDatabase.SchemaVersion);
    }

    [Fact]
    public async Task Fresh_install_creates_the_reviewed_v3_schema_and_descriptor_validates()
    {
        using var database = new SqliteTestDatabase("cronusflow-email-ef-fresh");
        var results = await database.InitializeAsync(EmailModuleDatabase.CreateDescriptor());
        Assert.Equal(CronusFlowSchemaInitializationKind.Created, results[0].Kind);

        var path = EmailPath(database);
        Assert.True(File.Exists(path));
        using (var connection = new CronusFlowSqliteConnectionFactory().Open(path))
        {
            var check = await EmailModuleDatabase.ValidateCurrentSchemaAsync(
                connection, CancellationToken.None);
            Assert.True(check.Valid, check.Reason);
            using var tables = connection.CreateCommand();
            tables.CommandText =
                "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' "
                + "AND name NOT LIKE 'sqlite_%';";
            Assert.Equal(13L, Convert.ToInt64(tables.ExecuteScalar()));
            using var history = connection.CreateCommand();
            history.CommandText =
                "SELECT COUNT(*) FROM storyforge_schema WHERE module_name = 'email' "
                + "AND schema_version = 1 AND provider = 'sqlite';";
            Assert.Equal(1L, Convert.ToInt64(history.ExecuteScalar()));
            using var legacy = connection.CreateCommand();
            legacy.CommandText =
                "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' "
                + "AND name IN ('schema_migrations', '__EFMigrationsHistory');";
            Assert.Equal(0L, Convert.ToInt64(legacy.ExecuteScalar()));
            using var index = connection.CreateCommand();
            index.CommandText =
                "SELECT COUNT(*) FROM sqlite_master WHERE type = 'index' AND name NOT LIKE 'sqlite_%';";
            Assert.Equal(25L, Convert.ToInt64(index.ExecuteScalar()));
        }

        var store = new EmailStore(path);
        Assert.Equal(1, store.SchemaVersion);
        Assert.Equal(EmailLimits.SchemaVersion, store.SchemaVersion);
    }

    [Fact]
    public async Task Existing_current_schema_reopens_idempotently_and_preserves_rows()
    {
        using var database = new SqliteTestDatabase("cronusflow-email-ef-reopen");
        var descriptor = EmailModuleDatabase.CreateDescriptor();
        var fresh = await database.InitializeAsync(descriptor);
        Assert.Equal(CronusFlowSchemaInitializationKind.Created, fresh[0].Kind);
        var path = EmailPath(database);
        var store = new EmailStore(path);
        var connectionId = EmailIds.NewConnectionId();
        _ = store.CreateConnection(Connection("org_alpha", connectionId, "Kept"));
        _ = store.SetGrant("org_alpha", connectionId, "project_1", ["send"], null, Now);
        var fingerprint = new string('a', 64);
        store.SaveIdempotency(new EmailIdempotencyRecord(
            "org_alpha", "POST /api/email/connections", "kept-key", fingerprint,
            201, "application/json", null, "{}", connectionId, Now));

        var rerun = await database.InitializeAsync(descriptor);
        Assert.Equal(CronusFlowSchemaInitializationKind.Current, rerun[0].Kind);

        var reopened = new EmailStore(path);
        var connection = reopened.GetConnection("org_alpha", connectionId);
        Assert.NotNull(connection);
        Assert.Equal("Kept", connection.Name);
        Assert.NotNull(reopened.GetGrant("org_alpha", connectionId, "project_1"));
        Assert.True(reopened.TryGetIdempotency(
            "org_alpha", "POST /api/email/connections", "kept-key", out var stored, Now));
        Assert.Equal(fingerprint, stored.RequestFingerprint);
    }

    [Fact]
    public async Task Unknown_and_newer_schema_fail_closed()
    {
        using var database = new SqliteTestDatabase("cronusflow-email-ef-future");
        var path = EmailPath(database);
        await database.InitializeAsync(EmailModuleDatabase.CreateDescriptor());
        using (var connection = new CronusFlowSqliteConnectionFactory().Open(path))
        using (var command = connection.CreateCommand())
        {
            command.CommandText =
                "UPDATE storyforge_schema SET schema_version = 99 WHERE module_name = 'email';";
            command.ExecuteNonQuery();
        }

        Assert.Throws<CronusFlowSchemaException>(() => new EmailStore(path));
        var newer = await Assert.ThrowsAsync<CronusFlowSchemaException>(() =>
            database.InitializeAsync(EmailModuleDatabase.CreateDescriptor()));
        Assert.Equal("schema_version_newer", newer.Code);

        using var second = new SqliteTestDatabase("cronusflow-email-ef-history");
        await second.InitializeAsync(EmailModuleDatabase.CreateDescriptor());
        using (var connection = new CronusFlowSqliteConnectionFactory().Open(EmailPath(second)))
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "DELETE FROM storyforge_schema WHERE module_name = 'email';";
            command.ExecuteNonQuery();
        }

        var error = await Assert.ThrowsAsync<CronusFlowSchemaException>(() =>
            second.InitializeAsync(EmailModuleDatabase.CreateDescriptor()));
        Assert.Equal("schema_unrecognized", error.Code);
        Assert.Throws<CronusFlowSchemaException>(() => new EmailStore(EmailPath(second)));
    }

    [Fact]
    public async Task Tampered_schema_fails_closed()
    {
        using var database = new SqliteTestDatabase("cronusflow-email-ef-tamper");
        await database.InitializeAsync(EmailModuleDatabase.CreateDescriptor());
        var path = EmailPath(database);
        using (var connection = new CronusFlowSqliteConnectionFactory().Open(path))
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "DROP INDEX email_connections_org_status;";
            command.ExecuteNonQuery();
        }

        using (var connection = new CronusFlowSqliteConnectionFactory().Open(path))
        {
            var check = await EmailModuleDatabase.ValidateCurrentSchemaAsync(
                connection, CancellationToken.None);
            Assert.False(check.Valid);
            Assert.Contains("index", check.Reason, StringComparison.OrdinalIgnoreCase);
        }

        var error = await Assert.ThrowsAsync<CronusFlowSchemaException>(() =>
            database.InitializeAsync(EmailModuleDatabase.CreateDescriptor()));
        Assert.Equal("schema_invalid", error.Code);
    }

    [Fact]
    public async Task Repository_enforces_scoping_concurrency_cancellation_and_transactions()
    {
        using var database = new SqliteTestDatabase("cronusflow-email-ef-transactions");
        await database.InitializeAsync(EmailModuleDatabase.CreateDescriptor());
        var path = EmailPath(database);
        var store = new EmailStore(path);
        var connectionId = EmailIds.NewConnectionId();
        var created = store.CreateConnection(Connection("org_alpha", connectionId, "Scoped"));
        _ = store.UpdateConnection(
            "org_alpha", connectionId, new EmailConnectionUpdate("Renamed", null, null), 1, Now);
        Assert.Throws<EmailVersionConflictException>(() => store.UpdateConnection(
            "org_alpha", connectionId, new EmailConnectionUpdate("Stale", null, null), 1, Now));
        Assert.Throws<EmailConflictException>(() => store.CreateConnection(
            Connection("org_alpha", EmailIds.NewConnectionId(), "renamed")));
        Assert.Null(store.GetConnection("org_other", connectionId));
        Assert.Empty(store.ListConnections("org_other"));

        using (var wrongScope = EmailModuleDatabase.CreateDbContext(path))
        {
            wrongScope.UseScope(DataScope.ForOrganization("org_other"));
            var wrongId = EmailIds.NewConnectionId();
            wrongScope.Connections.Add(new EmailConnectionEntity
            {
                OrganizationId = "org_alpha",
                ConnectionId = wrongId,
                Name = "Wrong scope",
                ProviderKind = EmailProviderKinds.Gmail,
                Status = EmailConnectionStatuses.Pending,
                ConfigJson = "{}",
                SecretReference = EmailSecretReferences.ForConnection(
                    "org_alpha", wrongId),
                GrantedScopesJson = "[]",
                CapabilitiesJson = "[]",
                Version = 1,
                CreatedAt = Now,
                UpdatedAt = Now,
            });
            Assert.Throws<DataScopeException>(() => wrongScope.SaveChanges());
        }

        using (var context = EmailModuleDatabase.CreateDbContext(path))
        {
            context.UseScope(DataScope.ForOrganization("org_alpha"));
            var runner = new EmailTransactionRunner(context);
            await Assert.ThrowsAsync<InvalidOperationException>(() => runner.ExecuteAsync<int>(
                async cancellationToken =>
                {
                    context.Connections.Add(new EmailConnectionEntity
                    {
                        OrganizationId = "org_alpha",
                        ConnectionId = "emc_rollback",
                        Name = "Rollback",
                        ProviderKind = EmailProviderKinds.Gmail,
                        Status = EmailConnectionStatuses.Pending,
                        ConfigJson = "{}",
                        SecretReference = EmailSecretReferences.ForConnection("org_alpha", "emc_rollback"),
                        GrantedScopesJson = "[]",
                        CapabilitiesJson = "[]",
                        Version = 1,
                        CreatedAt = Now,
                        UpdatedAt = Now,
                    });
                    await context.SaveChangesAsync(cancellationToken);
                    throw new InvalidOperationException("rollback");
                },
                CancellationToken.None));
            Assert.Null(store.GetConnection("org_alpha", "emc_rollback"));

            var committed = await runner.ExecuteAsync(
                async cancellationToken =>
                {
                    context.Connections.Add(new EmailConnectionEntity
                    {
                        OrganizationId = "org_alpha",
                        ConnectionId = "emc_commit",
                        Name = "Commit",
                        ProviderKind = EmailProviderKinds.Gmail,
                        Status = EmailConnectionStatuses.Pending,
                        ConfigJson = "{}",
                        SecretReference = EmailSecretReferences.ForConnection("org_alpha", "emc_commit"),
                        GrantedScopesJson = "[]",
                        CapabilitiesJson = "[]",
                        Version = 1,
                        CreatedAt = Now,
                        UpdatedAt = Now,
                    });
                    await context.SaveChangesAsync(cancellationToken);
                    return 1;
                },
                CancellationToken.None);
            Assert.Equal(1, committed);
            Assert.NotNull(store.GetConnection("org_alpha", "emc_commit"));

            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                runner.ExecuteAsync<int>(_ => Task.FromResult(1), cancelled.Token));
        }

        Assert.Equal("Renamed", store.GetConnection("org_alpha", connectionId)!.Name);
        Assert.Equal(created.ConnectionId, connectionId);
    }

    private static EmailConnectionRecord Connection(
        string organizationId, string connectionId, string name) =>
        new(
            organizationId,
            connectionId,
            name,
            EmailProviderKinds.Gmail,
            EmailConnectionStatuses.Pending,
            "{}",
            EmailSecretReferences.ForConnection(organizationId, connectionId),
            "[]",
            "[]",
            null,
            1,
            null,
            null,
            null,
            Now,
            Now,
            null);

    private static EmailDraftRecord Draft(string organizationId, string connectionId, string draftId) =>
        new(
            organizationId,
            draftId,
            "project_1",
            connectionId,
            null,
            null,
            null,
            null,
            EmailDraftStatuses.Draft,
            1,
            new string('a', 64),
            1,
            "user_alpha",
            null,
            Now,
            Now,
            Now.AddDays(30),
            null);

    private static EmailDraftVersionRecord Version(EmailDraftRecord draft) =>
        new(
            draft.OrganizationId,
            draft.DraftId,
            1,
            draft.ConnectionId,
            "sender@example.com",
            null,
            null,
            null,
            null,
            "Subject",
            "Body",
            "[\"to@example.com\"]",
            "[]",
            "[]",
            "[]",
            draft.CurrentContentHash,
            draft.CreatedByUserId,
            null,
            draft.CreatedAt);


}
