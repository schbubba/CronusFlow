using System.Net;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using CronusFlow.App.Security;
using CronusFlow.App.Web.Databases;
using CronusFlow.Databases;

namespace CronusFlow.Tests;

[Collection("EfCorePersistenceSequential")]
public sealed class DatabasesFoundationTests
{
    private static readonly DateTimeOffset Now =
        new(2026, 12, 27, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Connection_metadata_round_trips_and_is_org_scoped()
    {
        using var temp = new TempDirectory();
        var store = PersistenceTestSupport.CreateDatabasesStore(Path.Combine(temp.Path, "databases.db"));
        Assert.Equal(1, store.SchemaVersion);

        var connection = store.CreateConnection(ConnectionRecord("org_alpha", "dbc_alpha"));
        var loaded = store.GetConnection("org_alpha", "dbc_alpha");
        Assert.NotNull(loaded);
        Assert.Equal(connection.Name, loaded!.Name);
        Assert.Null(loaded.SecretReference);
        Assert.Null(store.GetConnection("org_beta", "dbc_alpha"));
        Assert.Empty(store.ListConnections("org_beta"));

        var updated = store.UpdateConnection(
            "org_alpha",
            "dbc_alpha",
            new DatabaseConnectionUpdate(Name: "Renamed", Status: DatabaseConnectionStatuses.Disabled),
            expectedVersion: 1,
            Now.AddMinutes(1));
        Assert.NotNull(updated);
        Assert.Equal("Renamed", updated!.Name);
        Assert.Equal(DatabaseConnectionStatuses.Disabled, updated.Status);
        Assert.Equal(2, updated.Version);
        Assert.Throws<DatabasePreconditionFailedException>(() => store.UpdateConnection(
            "org_alpha",
            "dbc_alpha",
            new DatabaseConnectionUpdate(Status: DatabaseConnectionStatuses.Active),
            expectedVersion: 1,
            Now.AddMinutes(2)));

        var network = store.CreateConnection(new DatabaseConnectionRecord(
            "org_alpha",
            "dbc_net",
            "Analytics",
            DatabaseEngines.PostgreSql,
            DatabaseConnectionStatuses.Active,
            NetworkConfig().CanonicalJson,
            DatabaseSecretReferences.For("org_alpha", "dbc_net"),
            1,
            null,
            Now,
            Now,
            null));
        Assert.Equal(
            "vault://databases/org_alpha/dbc_net",
            network.SecretReference);
        Assert.True(store.HasPublishedQueriesForConnection("org_alpha", "dbc_alpha") is false);

        Assert.Equal(2, store.PurgeOrganization("org_alpha"));
        Assert.Null(store.GetConnection("org_alpha", "dbc_alpha"));
    }

    [Fact]
    public void Published_query_versions_are_immutable_and_purge_removes_history()
    {
        using var temp = new TempDirectory();
        var store = PersistenceTestSupport.CreateDatabasesStore(Path.Combine(temp.Path, "databases.db"));
        store.CreateConnection(ConnectionRecord("org_alpha", "dbc_alpha"));
        var query = CreatePublishedQuery(store, "org_alpha", "dbc_alpha", "dbq_alpha");
        Assert.Equal(1, query.PublishedVersion);
        var version = store.GetVersion("org_alpha", "dbq_alpha", 1)!;
        Assert.Equal(DatabaseQueryVersionStatuses.Published, version.Status);
        Assert.Equal(64, version.DescriptorHash.Length);

        Assert.Throws<DatabaseConflictException>(() => store.UpdateDraftVersion(
            "org_alpha",
            "dbq_alpha",
            1,
            DraftFor("SELECT id FROM items WHERE id = :id", includeIdColumn: true, includeNameColumn: false),
            expectedRowVersion: 2,
            Now.AddMinutes(1)));

        using (var connection = OpenStore(store))
        {
            using var update = connection.CreateCommand();
            update.CommandText = "UPDATE database_saved_query_versions SET sql_text = 'SELECT id FROM other' WHERE organization_id = 'org_alpha' AND query_id = 'dbq_alpha' AND version = 1;";
            Assert.Throws<SqliteException>(() => update.ExecuteNonQuery());

            using var delete = connection.CreateCommand();
            delete.CommandText = "DELETE FROM database_saved_query_versions WHERE organization_id = 'org_alpha' AND query_id = 'dbq_alpha' AND version = 1;";
            Assert.Throws<SqliteException>(() => delete.ExecuteNonQuery());

            using var retarget = connection.CreateCommand();
            retarget.CommandText = "UPDATE database_saved_queries SET connection_id = 'dbc_other' WHERE organization_id = 'org_alpha' AND query_id = 'dbq_alpha';";
            Assert.Throws<SqliteException>(() => retarget.ExecuteNonQuery());

            using var unPublish = connection.CreateCommand();
            unPublish.CommandText = "UPDATE database_saved_query_versions SET status = 'draft', published_at = NULL WHERE organization_id = 'org_alpha' AND query_id = 'dbq_alpha' AND version = 1;";
            Assert.Throws<SqliteException>(() => unPublish.ExecuteNonQuery());
        }

        Assert.Throws<DatabasePreconditionFailedException>(() => store.PublishVersion(
            "org_alpha", "dbq_alpha", 1, expectedRowVersion: 1, Now.AddMinutes(2)));

        var second = store.CreateVersionFromLatest("org_alpha", "dbq_alpha", Now.AddMinutes(2));
        Assert.NotNull(second);
        Assert.Equal(2, second!.Version);
        Assert.Equal(3, store.GetQuery("org_alpha", "dbq_alpha")!.RowVersion);
        var archived = store.ArchiveVersion(
            "org_alpha", "dbq_alpha", 1, expectedRowVersion: 3, Now.AddMinutes(3));
        Assert.NotNull(archived);
        Assert.Equal(DatabaseQueryVersionStatuses.Archived, archived!.Status);
        Assert.Equal(DatabaseQueryStatuses.Archived, store.GetQuery("org_alpha", "dbq_alpha")!.Status);
        Assert.Throws<DatabaseConflictException>(() => store.DeleteQuery(
            "org_alpha", "dbq_alpha", 4, Now.AddMinutes(4)));

        Assert.True(store.PurgeOrganization("org_alpha") >= 3);
        Assert.Null(store.GetQuery("org_alpha", "dbq_alpha"));
        Assert.Empty(store.ListVersions("org_alpha", "dbq_alpha"));
    }

    [Fact]
    public void Sql_policy_rejects_unsafe_queries_and_accepts_bounded_selects()
    {
        var config = SqliteConfig();
        var parameters = Json("[{\"name\":\"id\",\"type\":\"integer\",\"required\":true}]");
        var columns = Json("[{\"name\":\"id\",\"label\":\"ID\",\"type\":\"integer\",\"sensitivity\":\"internal\"},{\"name\":\"name\",\"label\":\"Name\",\"type\":\"text\",\"sensitivity\":\"internal\"}]");
        var uses = Json("[\"reporting\",\"workflow\"]");

        var valid = DatabaseQueryPolicy.Validate(
            "SELECT id, name FROM items WHERE id = :id",
            config,
            parameters,
            columns,
            uses);
        Assert.NotNull(valid.Descriptor.DescriptorHash);
        Assert.NotEmpty(valid.ResolvedRelations);
        DatabaseQueryPolicy.Validate(
            "WITH ids AS (SELECT id FROM items) SELECT id FROM ids WHERE id = :id",
            config,
            parameters,
            Json("[{\"name\":\"id\",\"label\":\"ID\",\"type\":\"integer\",\"sensitivity\":\"internal\"}]"),
            uses);
        DatabaseQueryPolicy.Validate(
            "SELECT i.id, o.name FROM items i JOIN other o ON i.id = o.id WHERE i.id = :id",
            config,
            parameters,
            columns,
            uses);
        DatabaseQueryPolicy.Validate(
            "SELECT id FROM items, other WHERE id = :id",
            config,
            parameters,
            Json("[{\"name\":\"id\",\"label\":\"ID\",\"type\":\"integer\",\"sensitivity\":\"internal\"}]"),
            uses);

        AssertBlocked("SELECT id FROM items; DELETE FROM items", config, parameters, columns, uses, DatabaseErrorCodes.QueryBlocked);
        AssertBlocked("DELETE FROM items", config, parameters, columns, uses, DatabaseErrorCodes.QueryInvalid);
        AssertBlocked("CREATE TABLE x (id INTEGER)", config, parameters, columns, uses, DatabaseErrorCodes.QueryInvalid);
        AssertBlocked("SELECT * FROM items", config, parameters, columns, uses, DatabaseErrorCodes.QueryBlocked);
        AssertBlocked("SELECT id FROM items -- hide", config, parameters, columns, uses, DatabaseErrorCodes.QueryBlocked);
        AssertBlocked("SELECT load_extension('x') FROM items", config, parameters, columns, uses, DatabaseErrorCodes.QueryBlocked);
        AssertBlocked("SELECT id FROM secret WHERE id = :id", config, parameters, columns, uses, DatabaseErrorCodes.QueryUnresolved);
        AssertBlocked("SELECT id FROM items WHERE id = :other", config, parameters, columns, uses, DatabaseErrorCodes.ParameterInvalid);

        using (var document = JsonDocument.Parse("{}"))
        {
            var definitions = DatabaseQueryPolicy.BuildDescriptor(
                parameters, columns, uses).Parameters;
            Assert.Throws<DatabaseValidationException>(() =>
                DatabaseQueryPolicy.ValidateParameterValues(definitions, document.RootElement));
        }

        using (var document = JsonDocument.Parse("{\"id\":\"not-an-int\"}"))
        {
            var definitions = DatabaseQueryPolicy.BuildDescriptor(
                parameters, columns, uses).Parameters;
            Assert.Throws<DatabaseValidationException>(() =>
                DatabaseQueryPolicy.ValidateParameterValues(definitions, document.RootElement));
        }

        using (var document = JsonDocument.Parse("{\"id\":7}"))
        {
            var definitions = DatabaseQueryPolicy.BuildDescriptor(
                parameters, columns, uses).Parameters;
            DatabaseQueryPolicy.ValidateParameterValues(definitions, document.RootElement);
        }

        var confidential = Json("[{\"name\":\"id\",\"label\":\"ID\",\"type\":\"integer\",\"sensitivity\":\"confidential\"}]");
        Assert.Throws<DatabaseValidationException>(() => DatabaseQueryPolicy.BuildDescriptor(
            parameters, confidential, uses));
        var restricted = Json("[{\"name\":\"id\",\"label\":\"ID\",\"type\":\"integer\",\"sensitivity\":\"restricted\"}]");
        Assert.Throws<DatabaseValidationException>(() => DatabaseQueryPolicy.BuildDescriptor(
            parameters, restricted, Json("[\"reporting\"]")));
    }

    [Fact]
    public void Sqlite_config_and_network_config_are_closed_and_validate_targets()
    {
        Assert.Throws<DatabaseValidationException>(() => DatabaseConnectionConfig.FromJson(
            Json("{\"targetId\":\"target\",\"file\":\"../escape.db\",\"allowedTables\":[\"main.items\"]}"),
            "sqlite"));
        Assert.Throws<DatabaseValidationException>(() => DatabaseConnectionConfig.FromJson(
            Json("{\"targetId\":\"target\",\"file\":\"app.db\",\"allowedTables\":[\"main.items\"]}"),
            "sqlite"));
        Assert.Throws<DatabaseValidationException>(() => DatabaseConnectionConfig.FromJson(
            Json("{\"targetId\":\"target\",\"file\":\"items.txt\",\"allowedTables\":[\"main.items\"]}"),
            "sqlite"));
        Assert.Throws<DatabaseValidationException>(() => DatabaseConnectionConfig.FromJson(
            Json("{\"targetId\":\"target\",\"file\":\"items.db\",\"allowedTables\":[\"*\"]}"),
            "sqlite"));

        Assert.Throws<DatabaseValidationException>(() => DatabaseConnectionConfig.FromJson(
            Json("{\"host\":\"db.example.com\",\"port\":5432,\"database\":\"analytics\",\"username\":\"reader\",\"allowedSchemas\":[\"public\"],\"allowedRelations\":[\"public.items\"],\"sslmode\":\"disable\"}"),
            "postgresql"));
        Assert.Throws<DatabaseValidationException>(() => DatabaseConnectionConfig.FromJson(
            Json("{\"host\":\"*.example.com\",\"port\":5432,\"database\":\"analytics\",\"username\":\"reader\",\"allowedSchemas\":[\"public\"],\"allowedRelations\":[\"public.items\"]}"),
            "postgresql"));
        Assert.Throws<DatabaseValidationException>(() => DatabaseConnectionConfig.FromJson(
            Json("{\"host\":\"db.example.com\",\"port\":5432,\"database\":\"analytics\",\"username\":\"reader\",\"allowedSchemas\":[\"public\"],\"allowedRelations\":[\"private.items\"]}"),
            "postgresql"));

        using var temp = new TempDirectory();
        var root = Path.Combine(temp.Path, "sqlite-root");
        Directory.CreateDirectory(root);
        var file = Path.Combine(root, "sample.db");
        File.WriteAllText(file, "sentinel-data");
        var pathPolicy = new DatabasePathPolicy(new DatabaseHostPolicy(
            [new DatabaseSqliteTarget("target_local", "org_local", root)],
            []));
        Assert.Equal(
            Path.GetFullPath(file),
            pathPolicy.ResolveSqlitePath("org_local", SqliteConfig()));
        var denied = Assert.Throws<DatabaseException>(() =>
            pathPolicy.ResolveSqlitePath("org_other", SqliteConfig()));
        Assert.Equal(DatabaseErrorCodes.PathBlocked, denied.Code);
        File.WriteAllText(Path.Combine(root, "app.db"), "internal");
        var internalDenied = Assert.Throws<DatabaseValidationException>(() =>
            WithSqliteFile("app.db"));
        Assert.Equal(DatabaseErrorCodes.PathBlocked, internalDenied.Code);
        var missingConfig = WithSqliteFile("missing.db");
        Assert.Throws<DatabaseException>(() =>
            pathPolicy.ResolveSqlitePath("org_local", missingConfig));

        var link = Path.Combine(root, "link.db");
        try
        {
            File.CreateSymbolicLink(link, file);
        }
        catch (Exception)
        {
            link = string.Empty;
        }

        if (link.Length > 0)
        {
            var linkDenied = Assert.Throws<DatabaseException>(() =>
                pathPolicy.ResolveSqlitePath("org_local", WithSqliteFile("link.db")));
            Assert.Equal(DatabaseErrorCodes.PathBlocked, linkDenied.Code);
        }
    }

    [Fact]
    public async Task Egress_classifier_and_policy_fail_closed_and_revalidate_dns()
    {
        Assert.Equal(DatabaseAddressClass.Blocked, DatabaseAddressClassifier.Classify(IPAddress.Loopback));
        Assert.Equal(DatabaseAddressClass.Blocked, DatabaseAddressClassifier.Classify(IPAddress.Parse("169.254.169.254")));
        Assert.Equal(DatabaseAddressClass.Blocked, DatabaseAddressClassifier.Classify(IPAddress.Parse("::ffff:1.1.1.1")));
        Assert.Equal(DatabaseAddressClass.Blocked, DatabaseAddressClassifier.Classify(IPAddress.Parse("fe80::1")));
        Assert.Equal(DatabaseAddressClass.Blocked, DatabaseAddressClassifier.Classify(IPAddress.Parse("fd00:ec2::254")));
        Assert.Equal(DatabaseAddressClass.Blocked, DatabaseAddressClassifier.Classify(IPAddress.Parse("192.0.2.1")));
        Assert.Equal(DatabaseAddressClass.Private, DatabaseAddressClassifier.Classify(IPAddress.Parse("10.0.0.5")));
        Assert.Equal(DatabaseAddressClass.Private, DatabaseAddressClassifier.Classify(IPAddress.Parse("fd00::1")));
        Assert.Equal(DatabaseAddressClass.Public, DatabaseAddressClassifier.Classify(IPAddress.Parse("1.1.1.1")));

        var target = new DatabaseNetworkTarget(
            DatabaseEngines.PostgreSql,
            "db.example.com",
            5432,
            ["1.1.1.1", "8.8.8.8"],
            AllowPrivateNetwork: false,
            []);
        var policy = new DatabaseHostPolicy([], [target]);
        IReadOnlyList<IPAddress> answers = [IPAddress.Parse("1.1.1.1"), IPAddress.Parse("8.8.8.8")];
        var egress = new DatabaseEgressPolicy(
            policy,
            (_, _) => Task.FromResult(answers));
        var pinned = await egress.ResolvePinnedDestinationAsync(
            "org_local", DatabaseEngines.PostgreSql, NetworkConfig(), CancellationToken.None);
        Assert.Equal("1.1.1.1", pinned.PinnedAddress.ToString());
        Assert.Equal("db.example.com", pinned.TlsServerName);

        answers = [IPAddress.Parse("1.1.1.1"), IPAddress.Parse("9.9.9.9")];
        var rebound = await Assert.ThrowsAsync<DatabaseException>(() =>
            egress.ResolvePinnedDestinationAsync(
                "org_local", DatabaseEngines.PostgreSql, NetworkConfig(), CancellationToken.None));
        Assert.Equal(DatabaseErrorCodes.DestinationBlocked, rebound.Code);

        answers = [IPAddress.Parse("10.0.0.5")];
        var privateBlocked = await Assert.ThrowsAsync<DatabaseException>(() =>
            egress.ResolvePinnedDestinationAsync(
                "org_local", DatabaseEngines.PostgreSql, NetworkConfig(), CancellationToken.None));
        Assert.Equal(DatabaseErrorCodes.DestinationBlocked, privateBlocked.Code);

        var privateAllowed = new DatabaseHostPolicy(
            [],
            [new DatabaseNetworkTarget(
                DatabaseEngines.PostgreSql,
                "db.example.com",
                5432,
                ["10.0.0.5"],
                AllowPrivateNetwork: true,
                ["10.0.0.0/8"])]);
        var privateEgress = new DatabaseEgressPolicy(
            privateAllowed,
            (_, _) => Task.FromResult<IReadOnlyList<IPAddress>>([IPAddress.Parse("10.0.0.5")]));
        var privatePinned = await privateEgress.ResolvePinnedDestinationAsync(
            "org_local", DatabaseEngines.PostgreSql, NetworkConfig(), CancellationToken.None);
        Assert.Equal("10.0.0.5", privatePinned.PinnedAddress.ToString());

        var loopbackTarget = new DatabaseHostPolicy(
            [],
            [new DatabaseNetworkTarget(
                DatabaseEngines.PostgreSql,
                "db.example.com",
                5432,
                ["127.0.0.1"],
                AllowPrivateNetwork: true,
                ["127.0.0.0/8"])]);
        var loopbackEgress = new DatabaseEgressPolicy(
            loopbackTarget,
            (_, _) => Task.FromResult<IReadOnlyList<IPAddress>>([IPAddress.Loopback]));
        var loopback = await Assert.ThrowsAsync<DatabaseException>(() =>
            loopbackEgress.ResolvePinnedDestinationAsync(
                "org_local", DatabaseEngines.PostgreSql, NetworkConfig(), CancellationToken.None));
        Assert.Equal(DatabaseErrorCodes.DestinationBlocked, loopback.Code);

        var literalPolicy = new DatabaseHostPolicy(
            [],
            [new DatabaseNetworkTarget(
                DatabaseEngines.PostgreSql,
                "1.1.1.1",
                5432,
                ["1.1.1.1"],
                AllowPrivateNetwork: false,
                [])]);
        var literalEgress = new DatabaseEgressPolicy(literalPolicy);
        using var document = JsonDocument.Parse(
            "{\"host\":\"1.1.1.1\",\"port\":5432,\"database\":\"analytics\",\"username\":\"reader\",\"allowedSchemas\":[\"public\"],\"allowedRelations\":[\"public.items\"]}");
        var literalConfig = DatabaseConnectionConfig.FromJson(document.RootElement, "postgresql");
        var literalPinned = await literalEgress.ResolvePinnedDestinationAsync(
            "org_local", DatabaseEngines.PostgreSql, literalConfig, CancellationToken.None);
        Assert.Equal("1.1.1.1", literalPinned.PinnedAddress.ToString());

        var connector = new UnsupportedPinnedConnector();
        var pinning = Assert.Throws<DatabaseException>(() =>
            egress.ConnectPinned(pinned, connector, CancellationToken.None));
        Assert.Equal(DatabaseErrorCodes.PinningUnavailable, pinning.Code);
    }

    [Fact]
    public void Idempotency_records_replay_and_expire()
    {
        using var temp = new TempDirectory();
        var store = PersistenceTestSupport.CreateDatabasesStore(Path.Combine(temp.Path, "databases.db"));
        Assert.False(store.TryGetIdempotency("org_alpha", "key-1", out _));
        store.SaveIdempotency(new DatabaseIdempotencyRecord(
            "org_alpha",
            "key-1",
            new string('a', 64),
            201,
            "application/json; charset=utf-8",
            null,
            "{\"ok\":true}",
            "dbc_alpha",
            Now));
        Assert.True(store.TryGetIdempotency("org_alpha", "key-1", out var stored));
        Assert.Equal("{\"ok\":true}", stored.ResponseBody);
        Assert.False(store.TryGetIdempotency("org_beta", "key-1", out _));
        Assert.Equal(1, store.PurgeIdempotencyBefore(Now.AddHours(1)));
        Assert.False(store.TryGetIdempotency("org_alpha", "key-1", out _));
    }

    [Fact]
    public void Audit_redaction_marks_sql_and_parameter_fields_sensitive()
    {
        Assert.True(CronusFlow.App.Audit.AuditRedaction.IsSensitiveKey("sqlText"));
        Assert.True(CronusFlow.App.Audit.AuditRedaction.IsSensitiveKey("parameterValues"));
        Assert.True(CronusFlow.App.Audit.AuditRedaction.IsSensitiveKey("secret"));
        Assert.False(CronusFlow.App.Audit.AuditRedaction.IsSensitiveKey("queryVersion"));
        Assert.Contains("databases", CronusFlow.App.Audit.AuditContract.Categories);
    }

    [Fact]
    public void Rbac_roles_and_route_policy_match_database_foundation()
    {
        Assert.Contains(RbacPermissions.DatabasesRead, RbacCatalog.PermissionsForRole(RbacRoles.Owner));
        Assert.Contains(RbacPermissions.DatabasesManage, RbacCatalog.PermissionsForRole(RbacRoles.Administrator));
        Assert.DoesNotContain(RbacPermissions.DatabasesManage, RbacCatalog.PermissionsForRole(RbacRoles.Manager));
        Assert.Contains(RbacPermissions.DatabasesRead, RbacCatalog.PermissionsForRole(RbacRoles.Contributor));
        Assert.Contains(RbacPermissions.DatabasesExecute, RbacCatalog.PermissionsForRole(RbacRoles.Manager));
        Assert.DoesNotContain(RbacPermissions.DatabasesRead, RbacCatalog.PermissionsForRole(RbacRoles.Viewer));
        Assert.DoesNotContain(RbacPermissions.DatabasesExecute, RbacCatalog.PermissionsForRole(RbacRoles.Viewer));
        Assert.False(RbacPermissions.ProjectScoped.Contains(RbacPermissions.DatabasesRead));
        Assert.False(RbacPermissions.ProjectScoped.Contains(RbacPermissions.DatabasesExecute));

        foreach (var (method, pattern, permission) in new[]
                 {
                     ("GET", "/api/organizations/{organizationId}/databases/connections", RbacPermissions.DatabasesRead),
                     ("POST", "/api/organizations/{organizationId}/databases/connections", RbacPermissions.DatabasesManage),
                     ("PUT", "/api/organizations/{organizationId}/databases/connections/{connectionId}/secret", RbacPermissions.DatabasesManage),
                     ("GET", "/api/organizations/{organizationId}/databases/queries/{queryId}/versions/{version:int}", RbacPermissions.DatabasesRead),
                     ("POST", "/api/organizations/{organizationId}/databases/queries/{queryId}/versions/{version:int}/publish", RbacPermissions.DatabasesManage),
                 })
        {
            Assert.True(RbacRoutePolicy.TryGetRequirement(method, pattern, out var requirement));
            Assert.Equal(permission, requirement.Permission);
            Assert.True(requirement.HumanOnly);
            Assert.Equal(RbacScopeKind.Organization, requirement.Kind);
        }

        Assert.False(RbacRoutePolicy.TryGetRequirement(
            "POST", "/api/organizations/{organizationId}/databases/queries/execute", out _));
    }

    [Fact]
    public void Store_rollback_restores_a_just_published_draft_with_strict_triggers()
    {
        using var temp = new TempDirectory();
        var store = PersistenceTestSupport.CreateDatabasesStore(Path.Combine(temp.Path, "databases.db"));
        store.CreateConnection(ConnectionRecord("org_alpha", "dbc_alpha"));
        _ = CreatePublishedQuery(store, "org_alpha", "dbc_alpha", "dbq_rollback");
        Assert.Equal(
            DatabaseQueryVersionStatuses.Published,
            store.GetVersion("org_alpha", "dbq_rollback", 1)!.Status);

        store.RestoreVersionState(
            "org_alpha", "dbq_rollback", 1,
            DatabaseQueryVersionStatuses.Draft, publishedAt: null, archivedAt: null);
        store.RestoreQueryState(
            "org_alpha", "dbq_rollback", DatabaseQueryStatuses.Draft,
            publishedVersion: null, rowVersion: 1, Now);
        Assert.Equal(
            DatabaseQueryVersionStatuses.Draft,
            store.GetVersion("org_alpha", "dbq_rollback", 1)!.Status);
        Assert.Equal(DatabaseQueryStatuses.Draft, store.GetQuery("org_alpha", "dbq_rollback")!.Status);
        using var connection = OpenStore(store);
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'trigger' AND name IN ('database_saved_query_versions_published_immutable', 'database_saved_query_versions_archived_immutable');";
        Assert.Equal(2, Convert.ToInt64(command.ExecuteScalar()));
    }

    [Fact]
    public void Restore_disables_all_non_deleted_connections_and_clears_verification()
    {
        using var temp = new TempDirectory();
        var store = PersistenceTestSupport.CreateDatabasesStore(Path.Combine(temp.Path, "databases.db"));
        store.CreateConnection(ConnectionRecord("org_alpha", "dbc_active"));
        store.CreateConnection(ConnectionRecord("org_alpha", "dbc_disabled_verified") with { Name = "Disabled analytics" });
        store.SetConnectionVerified("org_alpha", "dbc_active", Now);
        store.SetConnectionVerified("org_alpha", "dbc_disabled_verified", Now);
        using (var connection = OpenStore(store))
        {
            using var command = connection.CreateCommand();
            command.CommandText = "UPDATE database_connections SET status = 'disabled' WHERE connection_id = 'dbc_disabled_verified';";
            command.ExecuteNonQuery();
        }

        var changed = store.DisableAllForRestore(Now.AddMinutes(5));
        Assert.Equal(2, changed);
        foreach (var id in new[] { "dbc_active", "dbc_disabled_verified" })
        {
            var record = store.GetConnection("org_alpha", id)!;
            Assert.Equal(DatabaseConnectionStatuses.Disabled, record.Status);
            Assert.Null(record.VerifiedAt);
            Assert.Equal(2, record.Version);
        }

        Assert.Equal(0, store.DisableAllForRestore(Now.AddMinutes(6)));
    }

    [Fact]
    public void Connection_configuration_and_secret_rotations_clear_verification()
    {
        using var temp = new TempDirectory();
        var store = PersistenceTestSupport.CreateDatabasesStore(Path.Combine(temp.Path, "databases.db"));
        store.CreateConnection(ConnectionRecord("org_alpha", "dbc_verify"));
        store.SetConnectionVerified("org_alpha", "dbc_verify", Now);
        var renamed = store.UpdateConnection(
            "org_alpha",
            "dbc_verify",
            new DatabaseConnectionUpdate(Name: "Renamed only"),
            expectedVersion: 1,
            Now.AddMinutes(1));
        Assert.NotNull(renamed!.VerifiedAt);
        var disabled = store.UpdateConnection(
            "org_alpha",
            "dbc_verify",
            new DatabaseConnectionUpdate(Status: DatabaseConnectionStatuses.Disabled),
            expectedVersion: 2,
            Now.AddMinutes(2));
        Assert.Null(disabled!.VerifiedAt);
        store.SetConnectionVerified("org_alpha", "dbc_verify", Now.AddMinutes(3));
        var touched = store.TouchConnection("org_alpha", "dbc_verify", 3, Now.AddMinutes(4));
        Assert.Null(touched!.VerifiedAt);
    }

    private static DatabaseConnectionRecord ConnectionRecord(string organizationId, string connectionId) =>
        new(
            organizationId,
            connectionId,
            "Local analytics",
            DatabaseEngines.Sqlite,
            DatabaseConnectionStatuses.Active,
            SqliteConfig().CanonicalJson,
            null,
            1,
            null,
            Now,
            Now,
            null);

    private static DatabaseSavedQueryRecord CreatePublishedQuery(
        DatabasesStore store,
        string organizationId,
        string connectionId,
        string queryId)
    {
        var query = store.CreateQueryWithDraft(
            new DatabaseSavedQueryRecord(
                organizationId,
                queryId,
                "Items",
                connectionId,
                DatabaseQueryStatuses.Draft,
                null,
                null,
                1,
                Now,
                Now,
                null),
            DraftFor("SELECT id, name FROM items WHERE id = :id", true, true),
            Now);
        var published = store.PublishVersion(
            organizationId, queryId, 1, query.RowVersion, Now.AddSeconds(1));
        Assert.NotNull(published);
        return store.GetQuery(organizationId, queryId)!;
    }

    private static DatabaseQueryVersionDraft DraftFor(
        string sql,
        bool includeIdColumn,
        bool includeNameColumn)
    {
        var columns = new List<object>();
        if (includeIdColumn)
        {
            columns.Add(new { name = "id", label = "ID", type = "integer", sensitivity = "internal" });
        }

        if (includeNameColumn)
        {
            columns.Add(new { name = "name", label = "Name", type = "text", sensitivity = "internal" });
        }

        return new DatabaseQueryVersionDraft(
            sql,
            "[{\"name\":\"id\",\"type\":\"integer\",\"required\":true}]",
            JsonSerializer.Serialize(columns),
            "[\"reporting\",\"workflow\"]",
            100,
            1000,
            10);
    }

    private static DatabaseConnectionConfig SqliteConfig() =>
        DatabaseConnectionConfig.FromJson(
            Json("{\"targetId\":\"target_local\",\"file\":\"sample.db\",\"allowedTables\":[\"main.items\",\"main.other\"]}"),
            "sqlite");

    private static DatabaseConnectionConfig WithSqliteFile(string file)
    {
        using var document = JsonDocument.Parse(
            JsonSerializer.Serialize(new
            {
                targetId = "target_local",
                file,
                allowedTables = new[] { "main.items", "main.other" },
            }));
        return DatabaseConnectionConfig.FromJson(document.RootElement, "sqlite");
    }

    private static DatabaseConnectionConfig NetworkConfig() =>
        DatabaseConnectionConfig.FromJson(
            Json("{\"host\":\"db.example.com\",\"port\":5432,\"database\":\"analytics\",\"username\":\"reader\",\"allowedSchemas\":[\"public\"],\"allowedRelations\":[\"public.items\"]}"),
            "postgresql");

    private static JsonElement Json(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    private static void AssertBlocked(
        string sql,
        DatabaseConnectionConfig config,
        JsonElement parameters,
        JsonElement columns,
        JsonElement uses,
        string code)
    {
        var exception = Assert.Throws<DatabaseValidationException>(() =>
            DatabaseQueryPolicy.Validate(sql, config, parameters, columns, uses));
        Assert.Equal(code, exception.Code);
    }

    private static SqliteConnection OpenStore(DatabasesStore store)
    {
        var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = store.DatabasePath,
                Pooling = false,
            }.ToString());
        connection.Open();
        return connection;
    }

    private sealed class UnsupportedPinnedConnector : IDatabasePinnedConnector
    {
        public bool SupportsPinnedConnections => false;

        public Task<Stream> ConnectPinnedAsync(
            DatabasePinnedDestination destination,
            CancellationToken cancellationToken) =>
            throw new InvalidOperationException("must not connect");
    }

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "cronusflow-databases-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            try
            {
                Directory.Delete(Path, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }
}
