using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using StoryForge.Data;
using StoryForge.Email;
using StoryForge.Email.Data;
using StoryForge.Email.Data.Migrations;

namespace StoryForge.Tests;

[Collection("EfCorePersistenceSequential")]
public sealed class EmailEfCoreTests
{
    private static readonly DateTimeOffset Now =
        new(2026, 12, 28, 12, 0, 0, TimeSpan.Zero);

    private static string EmailPath(SqliteTestDatabase database) =>
        Path.Combine(database.DataDirectory, EmailModuleDatabase.DatabaseFileName);

    [Fact]
    public void Module_contracts_are_ef_free_and_the_context_owns_three_migrations()
    {
        var moduleAssembly = typeof(IEmailStore).Assembly;
        var references = moduleAssembly.GetReferencedAssemblies().Select(item => item.Name).ToArray();
        Assert.DoesNotContain("Microsoft.EntityFrameworkCore", references);
        Assert.DoesNotContain("Microsoft.EntityFrameworkCore.Sqlite", references);
        Assert.DoesNotContain("Microsoft.Data.Sqlite", references);
        Assert.DoesNotContain("StoryForge.Data", references);
        Assert.DoesNotContain("StoryForge.Email.Data", references);
        Assert.DoesNotContain(
            moduleAssembly.GetTypes(),
            type => typeof(DbContext).IsAssignableFrom(type));

        using var context = EmailModuleDatabase.CreateDbContext(
            Path.Combine(Path.GetTempPath(), "storyforge-email-model-" + Guid.NewGuid().ToString("N") + ".db"));
        Assert.Equal(
            [
                EmailModuleDatabase.InitialMigrationId,
                EmailModuleDatabase.DraftsApprovalsOutboxMigrationId,
                EmailModuleDatabase.InboundIngestionMigrationId,
            ],
            context.Database.GetMigrations().ToArray());
        Assert.Equal(EmailModuleDatabase.LatestMigrationId, EmailModuleDatabase.InboundIngestionMigrationId);
    }

    [Fact]
    public async Task Fresh_install_creates_the_reviewed_v3_schema_and_descriptor_validates()
    {
        using var database = new SqliteTestDatabase("storyforge-email-ef-fresh");
        var results = await database.MigrateAsync(EmailModuleDatabase.CreateDescriptor());
        Assert.Equal(StoryForgeMigrationResultKind.Fresh, results[0].Kind);
        Assert.Null(results[0].BackupPath);

        var path = EmailPath(database);
        Assert.True(File.Exists(path));
        using (var connection = new StoryForgeSqliteConnectionFactory().Open(path))
        {
            var check = await EmailModuleDatabase.ValidateCurrentSchemaAsync(
                connection, CancellationToken.None);
            Assert.True(check.Valid, check.Reason);
            using var tables = connection.CreateCommand();
            tables.CommandText =
                "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' "
                + "AND name NOT LIKE 'sqlite_%' AND name <> '__EFMigrationsHistory';";
            Assert.Equal(13L, Convert.ToInt64(tables.ExecuteScalar()));
            using var history = connection.CreateCommand();
            history.CommandText = "SELECT COUNT(*) FROM \"__EFMigrationsHistory\";";
            Assert.Equal(3L, Convert.ToInt64(history.ExecuteScalar()));
            using var index = connection.CreateCommand();
            index.CommandText =
                "SELECT COUNT(*) FROM sqlite_master WHERE type = 'index' AND name NOT LIKE 'sqlite_%';";
            Assert.Equal(20L, Convert.ToInt64(index.ExecuteScalar()));
        }

        var store = new EmailStore(path);
        Assert.Equal(EmailLimits.SchemaVersion, store.SchemaVersion);
        var applied = store.AppliedMigrations();
        Assert.Equal([1, 2, 3], applied.Select(item => item.Version).ToArray());
        Assert.Equal(EmailModuleDatabase.SupportedLegacyVersionNames, applied.Select(item => item.Name).ToArray());
    }

    [Fact]
    public async Task Legacy_v1_v2_v3_baselines_adopt_and_upgrade_preserving_rows()
    {
        foreach (var version in new[] { 1, 2, 3 })
        {
            using var database = new SqliteTestDatabase($"storyforge-email-ef-legacy-v{version}");
            var descriptor = EmailModuleDatabase.CreateDescriptor();
            var fresh = await database.MigrateAsync(descriptor);
            Assert.Equal(StoryForgeMigrationResultKind.Fresh, fresh[0].Kind);
            var path = EmailPath(database);
            var store = new EmailStore(path);
            var connectionId = EmailIds.NewConnectionId();
            _ = store.CreateConnection(Connection("org_alpha", connectionId, "Legacy"));
            _ = store.SetGrant("org_alpha", connectionId, "project_1", ["send"], null, Now);
            var fingerprint = new string('a', 64);
            store.SaveIdempotency(new EmailIdempotencyRecord(
                "org_alpha", "POST /api/email/connections", "legacy-key", fingerprint,
                201, "application/json", null, "{}", connectionId, Now));
            if (version == 2)
            {
                var draft = Draft("org_alpha", connectionId, EmailIds.NewDraftId());
                var versionRecord = Version(draft);
                _ = store.CreateDraft(draft, versionRecord);
            }

            Downgrade(path, version);
            var results = await database.MigrateAsync(descriptor);
            if (version == 3)
            {
                Assert.Equal(StoryForgeMigrationResultKind.Baseline, results[0].Kind);
                Assert.Null(results[0].BackupPath);
            }
            else
            {
                Assert.Equal(StoryForgeMigrationResultKind.Upgraded, results[0].Kind);
                Assert.NotNull(results[0].BackupPath);
                Assert.True(File.Exists(results[0].BackupPath));
            }

            var upgraded = new EmailStore(path);
            Assert.Equal(EmailLimits.SchemaVersion, upgraded.SchemaVersion);
            var connection = upgraded.GetConnection("org_alpha", connectionId);
            Assert.NotNull(connection);
            Assert.Equal("Legacy", connection.Name);
            Assert.NotNull(upgraded.GetGrant("org_alpha", connectionId, "project_1"));
            Assert.True(upgraded.TryGetIdempotency(
                "org_alpha", "POST /api/email/connections", "legacy-key", out var stored, Now));
            Assert.Equal(fingerprint, stored.RequestFingerprint);
            Assert.Equal([1, 2, 3], upgraded.AppliedMigrations().Select(item => item.Version).ToArray());
        }
    }

    [Fact]
    public async Task Unknown_and_newer_history_fail_closed()
    {
        using var database = new SqliteTestDatabase("storyforge-email-ef-future");
        var path = EmailPath(database);
        await database.MigrateAsync(EmailModuleDatabase.CreateDescriptor());
        using (var connection = new StoryForgeSqliteConnectionFactory().Open(path))
        using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                INSERT INTO schema_migrations (version, name, applied_at)
                VALUES (99, 'future_schema', '2026-12-28T00:00:00.0000000+00:00');
                """;
            command.ExecuteNonQuery();
        }

        var newer = Assert.Throws<EmailSchemaVersionException>(() => new EmailStore(path));
        Assert.Contains("99", newer.Message, StringComparison.Ordinal);

        using var second = new SqliteTestDatabase("storyforge-email-ef-history");
        await second.MigrateAsync(EmailModuleDatabase.CreateDescriptor());
        using (var connection = new StoryForgeSqliteConnectionFactory().Open(EmailPath(second)))
        using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
                VALUES ('20990101000000_Unknown', '99.0.0');
                """;
            command.ExecuteNonQuery();
        }

        var error = await Assert.ThrowsAsync<StoryForgeMigrationException>(() =>
            second.MigrateAsync(EmailModuleDatabase.CreateDescriptor()));
        Assert.Equal("migration_history_unknown", error.Code);
        Assert.Throws<EmailSchemaVersionException>(() => new EmailStore(EmailPath(second)));
    }

    [Fact]
    public async Task Tampered_schema_fails_closed()
    {
        using var database = new SqliteTestDatabase("storyforge-email-ef-tamper");
        await database.MigrateAsync(EmailModuleDatabase.CreateDescriptor());
        var path = EmailPath(database);
        using (var connection = new StoryForgeSqliteConnectionFactory().Open(path))
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "DROP INDEX email_connections_org_status;";
            command.ExecuteNonQuery();
        }

        using (var connection = new StoryForgeSqliteConnectionFactory().Open(path))
        {
            var check = await EmailModuleDatabase.ValidateCurrentSchemaAsync(
                connection, CancellationToken.None);
            Assert.False(check.Valid);
            Assert.Contains("index", check.Reason, StringComparison.OrdinalIgnoreCase);
        }

        var error = await Assert.ThrowsAsync<StoryForgeMigrationException>(() =>
            database.MigrateAsync(EmailModuleDatabase.CreateDescriptor()));
        Assert.Equal("migration_schema_invalid", error.Code);
    }

    [Fact]
    public async Task Repository_enforces_scoping_concurrency_cancellation_and_transactions()
    {
        using var database = new SqliteTestDatabase("storyforge-email-ef-transactions");
        await database.MigrateAsync(EmailModuleDatabase.CreateDescriptor());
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

    private static void Downgrade(string path, int targetVersion)
    {
        using var connection = new SqliteConnection($"Data Source={path};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        var sql = "PRAGMA foreign_keys = OFF;\nDROP TABLE \"__EFMigrationsHistory\";\n";
        if (targetVersion < 3)
        {
            sql += """
                DROP TABLE email_trigger_jobs;
                DROP TABLE email_inbound_receipts;
                DROP TABLE email_inbound_cursors;
                DROP TABLE email_inbound_bindings;
                """;
        }

        if (targetVersion < 2)
        {
            sql += """
                DROP TABLE email_send_exceptions;
                DROP TABLE email_send_outbox;
                DROP TABLE email_draft_approvals;
                DROP TABLE email_draft_versions;
                DROP TABLE email_drafts;
                """;
        }

        sql += $"DELETE FROM schema_migrations WHERE version > {targetVersion};\n";
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }
}
