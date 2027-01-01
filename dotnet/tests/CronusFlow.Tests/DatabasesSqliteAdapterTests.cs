using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using CronusFlow.App.Audit;
using CronusFlow.App.Security;
using CronusFlow.App.Web.Databases;
using CronusFlow.Conductor.Projects;
using CronusFlow.Core.Organizations;
using CronusFlow.Core.Users;
using CronusFlow.Databases;

namespace CronusFlow.Tests;

[Collection("EfCorePersistenceSequential")]
public sealed class DatabasesSqliteAdapterTests
{
    private static readonly DateTimeOffset Now =
        new(2026, 12, 28, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Verify_schema_and_execution_are_readonly_and_deny_hidden_view_relations()
    {
        using var fx = new Fixture();
        var connectionId = fx.CreateConnection();
        var before = HashFile(fx.SourcePath);

        var verify = await fx.Service.VerifyAsync(fx.Org, connectionId, fx.Owner);
        Assert.Equal(DatabaseAdapterVerifyOutcomes.Verified, verify.Outcome);

        var schema = await fx.Service.DiscoverSchemaAsync(fx.Org, connectionId, fx.Owner);
        Assert.False(schema.Truncated);
        Assert.Equal(3, schema.Relations.Count);
        Assert.DoesNotContain(schema.Relations, relation => relation.Name == "main.secret");
        var items = Assert.Single(schema.Relations, relation => relation.Name == "main.items");
        Assert.Equal(["id", "name"], items.Columns.Select(column => column.Name).ToArray());
        Assert.True(schema.ColumnCount >= 5);
        Assert.True(schema.MetadataBytes > 0);

        var itemsQuery = fx.CreatePublishedQuery(
            connectionId,
            "dbq_items",
            "SELECT id, name FROM items ORDER BY id",
            columns:
            [
                Column("id", "integer"),
                Column("name", "text"),
            ]);
        var result = await fx.Preview(itemsQuery);
        Assert.False(result.Truncated);
        Assert.Equal(3, result.RowCount);
        Assert.Equal(1L, result.Rows[0]["id"]);
        Assert.Equal("one", result.Rows[0]["name"]);
        Assert.Equal(3L, result.Rows[2]["id"]);
        Assert.Equal("O'Reilly", result.Rows[2]["name"]);

        var leakyQuery = fx.CreatePublishedQuery(
            connectionId,
            "dbq_leaky_view",
            "SELECT id FROM leaky_view ORDER BY id",
            columns: [Column("id", "integer")]);
        var leak = await AssertDatabaseError(
            () => fx.Preview(leakyQuery),
            DatabaseErrorCodes.QueryUnresolved);
        Assert.DoesNotContain("secret-value", leak.Message);

        Assert.Equal(before, HashFile(fx.SourcePath));
        Assert.Equal(
            ["sample.db"],
            Directory.GetFiles(fx.SqliteRoot).Select(path => Path.GetFileName(path)!).ToArray());
    }

    [Fact]
    public async Task Authorizer_denies_writes_pragmas_attach_extensions_functions_and_other_relations()
    {
        using var fx = new Fixture();
        var before = HashFile(fx.SourcePath);
        var adapter = new SqliteDatabaseAdapter();
        var config = Config(["main.items", "main.leaky_view"]);
        var target = new DatabaseAdapterConnection(config, fx.SourcePath);

        foreach (var (sql, expectedCode) in new (string, string)[]
                 {
                     ("SELECT id FROM secret", DatabaseErrorCodes.QueryUnresolved),
                     ("SELECT id FROM leaky_view", DatabaseErrorCodes.QueryUnresolved),
                     ("WITH hidden AS (SELECT id FROM secret) SELECT id FROM hidden", DatabaseErrorCodes.QueryUnresolved),
                     ("SELECT id FROM (SELECT id FROM secret)", DatabaseErrorCodes.QueryUnresolved),
                     ("SELECT id FROM items WHERE id IN (SELECT id FROM secret)", DatabaseErrorCodes.QueryUnresolved),
                     ("DELETE FROM items", DatabaseErrorCodes.QueryBlocked),
                     ("UPDATE items SET name = 'changed'", DatabaseErrorCodes.QueryBlocked),
                     ("INSERT INTO items (id, name) VALUES (99, 'new')", DatabaseErrorCodes.QueryBlocked),
                     ("CREATE TABLE evil (id INTEGER)", DatabaseErrorCodes.QueryBlocked),
                     ("DROP TABLE items", DatabaseErrorCodes.QueryBlocked),
                     ("PRAGMA table_info(items)", DatabaseErrorCodes.QueryBlocked),
                     ("ATTACH DATABASE 'other.db' AS other", DatabaseErrorCodes.QueryBlocked),
                     ("DETACH DATABASE main", DatabaseErrorCodes.QueryBlocked),
                     ("SELECT load_extension('x') FROM items", DatabaseErrorCodes.QueryBlocked),
                     ("SELECT randomblob(16) FROM items", DatabaseErrorCodes.QueryBlocked),
                 })
        {
            var error = await Assert.ThrowsAsync<DatabaseException>(() =>
                adapter.ExecuteAsync(
                    new DatabaseAdapterExecutionRequest(
                        target,
                        sql,
                        [new DatabaseColumnDefinition("id", "ID", "integer", "internal", 20000)],
                        new Dictionary<string, object?>(),
                        100,
                        256 * 1024,
                        10),
                    null));
            Assert.True(
                error.Code == expectedCode
                || (sql.Contains("randomblob", StringComparison.Ordinal)
                    && error.Code == DatabaseErrorCodes.QueryBlocked),
                $"Unexpected error code '{error.Code}' for SQL '{sql}'.");
        }

        var errorMulti = await Assert.ThrowsAsync<DatabaseException>(() =>
            adapter.ExecuteAsync(
                new DatabaseAdapterExecutionRequest(
                    target,
                    "SELECT id FROM items; DELETE FROM items",
                    [new DatabaseColumnDefinition("id", "ID", "integer", "internal", 20000)],
                    new Dictionary<string, object?>(),
                    100,
                    256 * 1024,
                    10),
                null));
        Assert.Equal(DatabaseErrorCodes.QueryBlocked, errorMulti.Code);

        var bound = await adapter.ExecuteAsync(
            new DatabaseAdapterExecutionRequest(
                target,
                "SELECT id, name FROM items WHERE id = :id",
                [
                    new DatabaseColumnDefinition("id", "ID", "integer", "internal", 20000),
                    new DatabaseColumnDefinition("name", "Name", "text", "internal", 20000),
                ],
                new Dictionary<string, object?> { ["id"] = 2L },
                100,
                256 * 1024,
                10),
            null);
        Assert.Single(bound.Rows);
        Assert.Equal(2L, bound.Rows[0][0]);
        Assert.Equal("two", bound.Rows[0][1]);
        Assert.Equal(before, HashFile(fx.SourcePath));
        Assert.False(File.Exists(Path.Combine(fx.SqliteRoot, "other.db")));
    }

    [Fact]
    public async Task Parameters_are_typed_bound_and_injection_is_rejected()
    {
        using var fx = new Fixture();
        var connectionId = fx.CreateConnection();
        var byName = fx.CreatePublishedQuery(
            connectionId,
            "dbq_by_name",
            "SELECT id, name FROM items WHERE name = :name ORDER BY id",
            columns:
            [
                Column("id", "integer"),
                Column("name", "text"),
            ],
            parameters:
            [
                new { name = "name", type = "text", required = true, maxLength = 100 },
            ]);

        var found = await fx.Preview(byName, new { name = "O'Reilly" });
        Assert.Single(found.Rows);
        Assert.Equal(3L, found.Rows[0]["id"]);

        var injection = await fx.Preview(byName, new { name = "x' OR 1=1 --" });
        Assert.Empty(injection.Rows);

        await AssertDatabaseError(
            () => fx.Preview(byName, new { }),
            DatabaseErrorCodes.ParameterInvalid);
        await AssertDatabaseError(
            () => fx.Preview(byName, new { name = "one", extra = "x" }),
            DatabaseErrorCodes.ParameterInvalid);
        await AssertDatabaseError(
            () => fx.Preview(byName, new { name = new[] { "one" } }),
            DatabaseErrorCodes.ParameterInvalid);

        var byId = fx.CreatePublishedQuery(
            connectionId,
            "dbq_by_id",
            "SELECT id, name FROM items WHERE id = :id ORDER BY id",
            columns:
            [
                Column("id", "integer"),
                Column("name", "text"),
            ],
            parameters:
            [
                new { name = "id", type = "integer", required = true },
            ]);
        await AssertDatabaseError(
            () => fx.Preview(byId, new { id = "7 OR 1=1" }),
            DatabaseErrorCodes.ParameterInvalid);
        await AssertDatabaseError(
            () => fx.Preview(byId, new { id = "x' OR 1=1 --" }),
            DatabaseErrorCodes.ParameterInvalid);
        var typed = await fx.Preview(byId, new { id = 2 });
        Assert.Single(typed.Rows);
        Assert.Equal("two", typed.Rows[0]["name"]);

        var defaulted = fx.CreatePublishedQuery(
            connectionId,
            "dbq_default",
            "SELECT id, name FROM items WHERE name = :name ORDER BY id",
            columns:
            [
                Column("id", "integer"),
                Column("name", "text"),
            ],
            parameters:
            [
                new
                {
                    name = "name",
                    type = "text",
                    required = false,
                    defaultValue = "O'Reilly",
                    maxLength = 100,
                },
            ]);
        var byDefault = await fx.Preview(defaulted);
        Assert.Single(byDefault.Rows);
        Assert.Equal(3L, byDefault.Rows[0]["id"]);
    }

    [Fact]
    public async Task Broken_sqlite_source_fails_with_sanitized_error()
    {
        using var fx = new Fixture();
        File.WriteAllText(fx.SourcePath, "this is not a sqlite database");
        var connectionId = fx.CreateConnection();
        var verify = await AssertDatabaseError(
            () => fx.Service.VerifyAsync(fx.Org, connectionId, fx.Owner),
            DatabaseErrorCodes.ConnectionUnavailable);
        Assert.DoesNotContain(fx.SourcePath, verify.Message);
        Assert.DoesNotContain("not a sqlite", verify.Message);

        var queryId = fx.CreatePublishedQuery(
            connectionId,
            "dbq_broken",
            "SELECT id FROM items ORDER BY id",
            columns: [Column("id", "integer")]);
        var execute = await AssertDatabaseError(
            () => fx.Preview(queryId),
            DatabaseErrorCodes.ConnectionUnavailable);
        Assert.DoesNotContain(fx.SourcePath, execute.Message);
        Assert.DoesNotContain("SELECT", execute.Message);
    }

    [Fact]
    public async Task Caps_truncate_rows_and_fail_closed_on_bytes_cells_and_schema_limits()
    {
        using var fx = new Fixture(seed: connection =>
        {
            SeedDefault(connection);
            using var create = connection.CreateCommand();
            var wideColumns = string.Join(
                ",",
                Enumerable.Range(0, 501).Select(index => $"col_{index} TEXT"));
            create.CommandText =
                "CREATE TABLE big_rows (id INTEGER PRIMARY KEY, big TEXT NOT NULL);"
                + "CREATE TABLE huge_rows (id INTEGER PRIMARY KEY, big TEXT NOT NULL);"
                + $"CREATE TABLE wide ({wideColumns});";
            create.ExecuteNonQuery();

            using var insert = connection.CreateCommand();
            insert.CommandText = "INSERT INTO big_rows (id, big) VALUES ($id, $big);";
            var id = insert.Parameters.Add("$id", SqliteType.Integer);
            var big = insert.Parameters.Add("$big", SqliteType.Text);
            for (var row = 0; row < 60; row++)
            {
                id.Value = row;
                big.Value = new string('x', 5000);
                insert.ExecuteNonQuery();
            }

            using var huge = connection.CreateCommand();
            huge.CommandText = "INSERT INTO huge_rows (id, big) VALUES (1, $big);";
            huge.Parameters.AddWithValue("$big", new string('y', DatabaseLimits.MaxCellTextLength + 1));
            huge.ExecuteNonQuery();
        });
        var connectionId = fx.CreateConnection(allowedTables:
        [
            "main.items",
            "main.big_rows",
            "main.huge_rows",
            "main.wide",
        ]);

        var rowQuery = fx.CreatePublishedQuery(
            connectionId,
            "dbq_row_cap",
            "SELECT id, name FROM items ORDER BY id",
            columns:
            [
                Column("id", "integer"),
                Column("name", "text"),
            ]);
        var truncated = await fx.Preview(rowQuery, rowLimit: 2);
        Assert.True(truncated.Truncated);
        Assert.Equal(2, truncated.RowCount);
        Assert.Equal([1L, 2L], truncated.Rows.Select(row => (long)row["id"]!).ToArray());
        await AssertDatabaseError(
            () => fx.Preview(rowQuery, rowLimit: DatabaseLimits.MaxPreviewRows + 1),
            DatabaseErrorCodes.ValidationFailed);

        var byteQuery = fx.CreatePublishedQuery(
            connectionId,
            "dbq_byte_cap",
            "SELECT id, big FROM big_rows ORDER BY id",
            columns:
            [
                Column("id", "integer"),
                Column("big", "text", maxTextLength: 20000),
            ]);
        await AssertDatabaseError(
            () => fx.Preview(byteQuery),
            DatabaseErrorCodes.ResultTooLarge);

        var cellQuery = fx.CreatePublishedQuery(
            connectionId,
            "dbq_cell_cap",
            "SELECT id, big FROM huge_rows ORDER BY id",
            columns:
            [
                Column("id", "integer"),
                Column("big", "text", maxTextLength: 20000),
            ]);
        await AssertDatabaseError(
            () => fx.Preview(cellQuery),
            DatabaseErrorCodes.ResultTooLarge);

        var wideConnection = fx.CreateConnection("dbc_wide", ["main.wide"]);
        await AssertDatabaseError(
            () => fx.Service.DiscoverSchemaAsync(fx.Org, wideConnection, fx.Owner),
            DatabaseErrorCodes.SchemaLimitExceeded);
    }

    [Fact]
    public async Task Timeout_cancellation_and_connection_gates_are_bounded_and_safe()
    {
        using var fx = new Fixture();
        var connectionId = fx.CreateConnection();
        var heavy = fx.CreatePublishedQuery(
            connectionId,
            "dbq_heavy",
            "WITH RECURSIVE cnt(x) AS (SELECT id FROM items UNION ALL SELECT x + 1 FROM cnt WHERE x < 100000000) SELECT count(*) AS total FROM cnt",
            columns: [Column("total", "integer")],
            timeoutSeconds: 1);
        var stopwatch = Stopwatch.StartNew();
        await AssertDatabaseError(
            () => fx.Preview(heavy),
            DatabaseErrorCodes.Deadline);
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(10));

        var itemsQuery = fx.CreatePublishedQuery(
            connectionId,
            "dbq_cancel",
            "SELECT id, name FROM items ORDER BY id",
            columns:
            [
                Column("id", "integer"),
                Column("name", "text"),
            ]);
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await AssertDatabaseError(
            () => fx.Preview(itemsQuery, cancellationToken: cancelled.Token),
            DatabaseErrorCodes.Cancelled);

        var gates = new DatabaseExecutionGates();
        using var first = await gates.AcquireAsync(
            fx.Org, "dbc_gate", 1, 2, isNetwork: false, TimeSpan.FromSeconds(1), CancellationToken.None);
        using var second = await gates.AcquireAsync(
            fx.Org, "dbc_gate", 1, 2, isNetwork: false, TimeSpan.FromSeconds(1), CancellationToken.None);
        var busy = await Assert.ThrowsAsync<DatabaseException>(() =>
            gates.AcquireAsync(
                fx.Org, "dbc_gate", 1, 2, isNetwork: false, TimeSpan.FromMilliseconds(50), CancellationToken.None));
        Assert.Equal(DatabaseErrorCodes.Busy, busy.Code);
        gates.CancelConnection(fx.Org, "dbc_gate");
        Assert.True(first.CancellationToken.IsCancellationRequested);
        Assert.True(second.CancellationToken.IsCancellationRequested);
        using var afterCancel = await gates.AcquireAsync(
            fx.Org, "dbc_gate", 1, 2, isNetwork: false, TimeSpan.FromSeconds(1), CancellationToken.None);
        Assert.False(afterCancel.CancellationToken.IsCancellationRequested);
    }

    [Fact]
    public async Task Pinning_scope_lifecycle_and_descriptor_hash_are_enforced()
    {
        using var fx = new Fixture();
        var connectionId = fx.CreateConnection();
        var otherConnectionId = fx.CreateConnection("dbc_other");
        var project = fx.Projects.CreateInOrganization(
            "Database project", null, null, UserIds.LocalOwner, fx.Org);
        var otherProject = fx.Projects.CreateInOrganization(
            "Other database project", null, null, UserIds.LocalOwner, fx.Org);
        var queryId = fx.CreatePublishedQuery(
            connectionId,
            "dbq_pinned",
            "SELECT id, name FROM items ORDER BY id",
            columns:
            [
                Column("id", "integer"),
                Column("name", "text"),
            ],
            projectId: project.ProjectId);

        await AssertDatabaseError(
            () => fx.Preview(queryId, connectionId: otherConnectionId),
            DatabaseErrorCodes.PreconditionFailed);
        await AssertDatabaseError(
            () => fx.Preview(queryId, projectId: otherProject.ProjectId),
            DatabaseErrorCodes.PreconditionFailed);
        await AssertDatabaseError(
            () => fx.Preview(queryId, expectedHash: new string('0', 64)),
            DatabaseErrorCodes.PreconditionFailed);
        await AssertDatabaseError(
            () => fx.Preview(queryId, version: 2),
            DatabaseErrorCodes.NotFound);
        var ok = await fx.Preview(queryId);
        Assert.Equal(3, ok.RowCount);

        var query = fx.Store.GetQuery(fx.Org, queryId)!;
        _ = fx.Store.ArchiveVersion(fx.Org, queryId, 1, query.RowVersion, Now.AddMinutes(1));
        await AssertDatabaseError(
            () => fx.Preview(queryId),
            DatabaseErrorCodes.Disabled);

        var restored = fx.CreatePublishedQuery(
            connectionId,
            "dbq_lifecycle",
            "SELECT id, name FROM items ORDER BY id",
            columns:
            [
                Column("id", "integer"),
                Column("name", "text"),
            ]);
        _ = fx.Store.DisableAllForRestore(Now.AddMinutes(2));
        await AssertDatabaseError(
            () => fx.Preview(restored),
            DatabaseErrorCodes.Disabled);
        var connection = fx.Store.GetConnection(fx.Org, connectionId)!;
        _ = fx.Store.UpdateConnection(
            fx.Org,
            connectionId,
            new DatabaseConnectionUpdate(Status: DatabaseConnectionStatuses.Active),
            connection.Version,
            Now.AddMinutes(3));
        var enabled = await fx.Preview(restored);
        Assert.Equal(3, enabled.RowCount);

        _ = fx.Store.PurgeOrganization(fx.Org);
        await AssertDatabaseError(
            () => fx.Preview(restored),
            DatabaseErrorCodes.NotFound);
    }

    [Fact]
    public async Task Audit_records_only_safe_execution_metadata_and_fails_closed()
    {
        using var fx = new Fixture();
        var connectionId = fx.CreateConnection();
        var queryId = fx.CreatePublishedQuery(
            connectionId,
            "dbq_audit",
            "SELECT id, name FROM items ORDER BY id",
            columns:
            [
                Column("id", "integer"),
                Column("name", "text"),
            ]);
        var result = await fx.Preview(queryId);
        Assert.Equal(3, result.RowCount);

        var events = fx.Audit.Service.Query(new AuditQuery(
            Category: DatabasesAuditEvents.DatabaseCategory,
            EventType: DatabasesAuditEvents.QueryExecuted,
            Limit: 50));
        var success = events.Items.Last(item => item.Outcome == "success");
        var metadata = success.Metadata.GetRawText();
        Assert.Contains(queryId, metadata);
        Assert.Contains("\"rowCount\":3", metadata);
        Assert.Contains("\"queryVersion\":1", metadata);
        Assert.Contains("\"use\":\"test\"", metadata);
        Assert.Contains("\"actorClass\":\"human\"", metadata);
        Assert.DoesNotContain("SELECT id, name", metadata);
        Assert.DoesNotContain("O'Reilly", metadata);
        Assert.DoesNotContain("sample.db", metadata);
        Assert.DoesNotContain("parameters", metadata);
        Assert.DoesNotContain("values", metadata);
        Assert.Equal("human", success.Actor.Type);

        using (var metadataDb = new SqliteConnection(
                   $"Data Source={fx.Store.DatabasePath};Pooling=False"))
        {
            metadataDb.Open();
            using var tableCommand = metadataDb.CreateCommand();
            tableCommand.CommandText =
                "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND lower(name) LIKE '%result%';";
            Assert.Equal(0L, Convert.ToInt64(tableCommand.ExecuteScalar()));
            using var versionCommand = metadataDb.CreateCommand();
            versionCommand.CommandText = "SELECT COUNT(*) FROM database_saved_query_versions;";
            Assert.Equal(1L, Convert.ToInt64(versionCommand.ExecuteScalar()));
        }

        Assert.DoesNotContain(
            "O'Reilly",
            System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(fx.Store.DatabasePath)));

        using var noAudit = new Fixture(auditAvailable: false);
        var noAuditConnection = noAudit.CreateConnection();
        var noAuditQuery = noAudit.CreatePublishedQuery(
            noAuditConnection,
            "dbq_no_audit",
            "SELECT id FROM items ORDER BY id",
            columns: [Column("id", "integer")]);
        await AssertDatabaseError(
            () => noAudit.Preview(noAuditQuery),
            DatabaseErrorCodes.AuditUnavailable);
    }

    [Fact]
    public async Task Sqlite_adapter_satisfies_shared_adapter_contract()
    {
        using var fx = new Fixture();
        var config = Config(["main.items"]);
        IDatabaseAdapter adapter = new SqliteDatabaseAdapter();
        Assert.Equal(DatabaseEngines.Sqlite, adapter.Engine);
        adapter.ValidateConfiguration(config);
        var unsupported = Assert.Throws<DatabaseException>(() =>
            adapter.ValidateConfiguration(NetworkConfig()));
        Assert.Equal(DatabaseErrorCodes.UnsupportedEngine, unsupported.Code);

        var connectionId = fx.CreateConnection(allowedTables: ["main.items"]);
        var queryId = fx.CreatePublishedQuery(
            connectionId,
            "dbq_contract",
            "SELECT id, name FROM items ORDER BY id",
            columns:
            [
                Column("id", "integer"),
                Column("name", "text"),
            ]);
        var version = fx.Store.GetVersion(fx.Org, queryId, 1)!;
        var validated = await adapter.ValidateQueryAsync(version, config);
        Assert.NotEmpty(validated.ResolvedRelations);
        Assert.Equal(version.DescriptorHash, validated.Descriptor.DescriptorHash);

        var badRecord = version with
        {
            SqlText = "DELETE FROM items",
            DescriptorHash = new string('a', 64),
        };
        var invalid = await Assert.ThrowsAsync<DatabaseValidationException>(() =>
            adapter.ValidateQueryAsync(badRecord, config));
        Assert.Equal(DatabaseErrorCodes.QueryInvalid, invalid.Code);

        var target = new DatabaseAdapterConnection(config, fx.SourcePath);
        var verified = await adapter.VerifyAsync(target, null);
        Assert.Equal(DatabaseAdapterVerifyOutcomes.Verified, verified.Outcome);
        var schema = await adapter.DiscoverSchemaAsync(target, null);
        var relation = Assert.Single(schema.Relations);
        Assert.Equal("main.items", relation.Name);
        var executed = await adapter.ExecuteAsync(
            new DatabaseAdapterExecutionRequest(
                target,
                version.SqlText,
                validated.Descriptor.Columns,
                new Dictionary<string, object?>(),
                100,
                256 * 1024,
                10),
            null);
        Assert.Equal(3, executed.Rows.Count);
        Assert.False(executed.Truncated);
    }

    private static void SeedDefault(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE items (id INTEGER PRIMARY KEY, name TEXT NOT NULL);
            INSERT INTO items (id, name) VALUES (1, 'one'), (2, 'two'), (3, 'O''Reilly');
            CREATE TABLE secret (id INTEGER PRIMARY KEY, value TEXT NOT NULL);
            INSERT INTO secret (id, value) VALUES (99, 'secret-value');
            CREATE VIEW safe_view AS SELECT id, name FROM items;
            CREATE VIEW leaky_view AS SELECT id, value FROM secret;
            """;
        command.ExecuteNonQuery();
    }

    private static object Column(
        string name,
        string type,
        string sensitivity = "internal",
        int? maxTextLength = null) =>
        maxTextLength is null
            ? new { name, label = name, type, sensitivity }
            : new { name, label = name, type, sensitivity, maxTextLength };

    private static DatabaseConnectionConfig Config(IReadOnlyList<string> allowedTables)
    {
        var element = JsonSerializer.SerializeToElement(new
        {
            targetId = "target_local",
            file = "sample.db",
            allowedTables,
        });
        return DatabaseConnectionConfig.FromJson(element, DatabaseEngines.Sqlite);
    }

    private static DatabaseConnectionConfig NetworkConfig()
    {
        var element = JsonSerializer.SerializeToElement(new
        {
            host = "1.1.1.1",
            port = 5432,
            database = "analytics",
            username = "reader",
            allowedSchemas = new[] { "public" },
            allowedRelations = new[] { "public.items" },
        });
        return DatabaseConnectionConfig.FromJson(element, DatabaseEngines.PostgreSql);
    }

    private static async Task<DatabaseException> AssertDatabaseError(
        Func<Task> action,
        string code)
    {
        var exception = await Assert.ThrowsAnyAsync<DatabaseException>(action);
        Assert.True(
            exception.Code == code,
            $"Expected error code {code}, got {exception.Code}: {exception.Message}\n{exception.StackTrace}");
        return exception;
    }

    private static string HashFile(string path) =>
        Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    private sealed class Fixture : IDisposable
    {
        public Fixture(
            bool auditAvailable = true,
            Action<SqliteConnection>? seed = null)
        {
            Root = Path.Combine(
                Path.GetTempPath(),
                "cronusflow-databases-1161-" + Guid.NewGuid().ToString("N"));
            SqliteRoot = Path.Combine(Root, "sources");
            Directory.CreateDirectory(SqliteRoot);
            SourcePath = Path.Combine(SqliteRoot, "sample.db");
            using (var source = new SqliteConnection($"Data Source={SourcePath};Pooling=False"))
            {
                source.Open();
                (seed ?? SeedDefault)(source);
            }

            Store = PersistenceTestSupport.CreateDatabasesStore(Path.Combine(Root, "databases.db"));
            Projects = new ProjectStore(Path.Combine(Root, "runs.db"));
            var security = new SecurityStore(Path.Combine(Root, "app.db"));
            Rbac = new RbacService(security, Projects);
            Audit = auditAvailable
                ? new AuditTrail(new AuditService(new AuditStore(Path.Combine(Root, "audit.db"))))
                : new AuditTrail(null);
            Policy = new DatabaseHostPolicy(
                [new DatabaseSqliteTarget("target_local", Org, SqliteRoot)],
                []);
            var pathPolicy = new DatabasePathPolicy(Policy);
            Service = new DatabaseQueryService(
                Store,
                Rbac,
                pathPolicy,
                new DatabaseEgressPolicy(Policy),
                new UnavailableDatabaseSecretVault(),
                Audit,
                [new SqliteDatabaseAdapter()]);
        }

        public string Org => OrganizationIds.LocalOrganization;

        public RbacPrincipal Owner => new(RbacPrincipal.UserType, UserIds.LocalOwner);

        public string Root { get; }

        public string SqliteRoot { get; }

        public string SourcePath { get; }

        public DatabasesStore Store { get; }

        public ProjectStore Projects { get; }

        public RbacService Rbac { get; }

        public AuditTrail Audit { get; }

        public DatabaseHostPolicy Policy { get; }

        public DatabaseQueryService Service { get; }

        public string CreateConnection(
            string connectionId = "dbc_items",
            IReadOnlyList<string>? allowedTables = null)
        {
            var config = Config(allowedTables ??
            [
                "main.items",
                "main.safe_view",
                "main.leaky_view",
            ]);
            Store.CreateConnection(new DatabaseConnectionRecord(
                Org,
                connectionId,
                connectionId,
                DatabaseEngines.Sqlite,
                DatabaseConnectionStatuses.Active,
                config.CanonicalJson,
                null,
                1,
                null,
                Now,
                Now,
                null));
            return connectionId;
        }

        public string CreatePublishedQuery(
            string connectionId,
            string queryId,
            string sql,
            object[] columns,
            object[]? parameters = null,
            string[]? allowedUses = null,
            int defaultRowLimit = 100,
            int maxRowLimit = 1000,
            int timeoutSeconds = 10,
            string? projectId = null)
        {
            var draft = new DatabaseQueryVersionDraft(
                sql,
                JsonSerializer.Serialize(parameters ?? []),
                JsonSerializer.Serialize(columns),
                JsonSerializer.Serialize(allowedUses ?? ["reporting", "workflow"]),
                defaultRowLimit,
                maxRowLimit,
                timeoutSeconds);
            var query = Store.CreateQueryWithDraft(
                new DatabaseSavedQueryRecord(
                    Org,
                    queryId,
                    queryId,
                    connectionId,
                    DatabaseQueryStatuses.Draft,
                    null,
                    projectId,
                    1,
                    Now,
                    Now,
                    null),
                draft,
                Now);
            var published = Store.PublishVersion(
                Org, queryId, 1, query.RowVersion, Now.AddSeconds(1));
            Assert.NotNull(published);
            return queryId;
        }

        public Task<DatabaseQueryResult> Preview(
            string queryId,
            object? parameters = null,
            int? rowLimit = null,
            int? version = 1,
            string? connectionId = null,
            string? projectId = null,
            string? expectedHash = null,
            int? timeoutSeconds = null,
            CancellationToken cancellationToken = default)
        {
            var query = Store.GetQuery(Org, queryId);
            JsonElement parameterElement;
            using (var document = parameters is null
                       ? JsonDocument.Parse("{}")
                       : JsonDocument.Parse(JsonSerializer.Serialize(parameters)))
            {
                parameterElement = document.RootElement.Clone();
            }

            return Service.ExecuteAsync(
                new DatabaseQueryExecutionRequest(
                    Org,
                    projectId ?? query?.ProjectId,
                    connectionId ?? query?.ConnectionId ?? "dbc_items",
                    queryId,
                    version,
                    DatabaseQueryExecutionUses.Test,
                    Owner,
                    parameterElement,
                    rowLimit,
                    expectedHash,
                    timeoutSeconds,
                    RequestId: "test-preview"),
                cancellationToken);
        }

        public void Dispose()
        {
            try
            {
                Directory.Delete(Root, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }
}
