using System.Net;
using System.Text.Json;
using CronusFlow.App.Audit;
using CronusFlow.App.Security;
using CronusFlow.App.Web.Databases;
using CronusFlow.Conductor.Projects;
using CronusFlow.Core.Organizations;
using CronusFlow.Core.Users;
using CronusFlow.Databases;

namespace CronusFlow.Tests;

/// <summary>
/// SQL parser tests are CPU-heavy. Run them outside parallel collections so
/// existing timing-sensitive calendar tests do not time out under load.
/// </summary>
[CollectionDefinition("DatabasesNetworkSequential", DisableParallelization = true)]
public sealed class DatabasesNetworkSequentialCollection
{
}

[Collection("DatabasesNetworkSequential")]
public sealed class DatabasesNetworkAdapterTests
{
    private static readonly DateTimeOffset Now =
        new(2026, 12, 28, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Postgresql_policy_accepts_readonly_selects_and_rejects_unsafe_forms()
    {
                var config = NetworkConfig(DatabaseEngines.PostgreSql);
        var valid = DatabaseQueryPolicy.Validate(
            "SELECT id, name FROM public.items WHERE id = :id",
            config,
            Json("[{\"name\":\"id\",\"type\":\"integer\",\"required\":true}]"),
            Json("[{\"name\":\"id\",\"label\":\"ID\",\"type\":\"integer\",\"sensitivity\":\"internal\"}]"),
            Json("[\"reporting\",\"workflow\"]"));
        Assert.Equal(["public.items"], valid.ResolvedRelations);

        ValidSql(
            config,
            "WITH filtered AS (SELECT id FROM public.items) SELECT id FROM filtered WHERE id = :id",
            ["id"]);
        ValidSql(
            config,
            "SELECT count(id) AS total, lower(name) AS name FROM public.items WHERE id = :id GROUP BY name",
            ["id"]);
        ValidSql(
            config,
            "SELECT id, CAST(id AS text) AS label FROM public.items WHERE id = :id",
            ["id"]);
        ValidSql(config, "SELECT count(*) AS total FROM public.items", []);
        ValidSql(
            config,
            "SELECT id FROM public.items WHERE name = 'DELETE -- not a comment' AND id = :id",
            ["id"]);

        BlockedSql(config, "DELETE FROM public.items", [], DatabaseErrorCodes.QueryBlocked);
        BlockedSql(config, "SELECT id FROM public.secret WHERE id = :id", ["id"], DatabaseErrorCodes.QueryUnresolved);
        BlockedSql(config, "SELECT id FROM items WHERE id = :id", ["id"], DatabaseErrorCodes.QueryUnresolved);
        BlockedSql(config, "SELECT id FROM public.items; DELETE FROM public.items", [], DatabaseErrorCodes.QueryBlocked);
        BlockedSql(config, "SELECT id FROM public.items -- hide", [], DatabaseErrorCodes.QueryBlocked);
        BlockedSql(config, "SELECT id FROM public.items /* hide */", [], DatabaseErrorCodes.QueryBlocked);
        BlockedSql(config, "SELECT * FROM public.items", [], DatabaseErrorCodes.QueryBlocked);
        BlockedSql(config, "SELECT id, * FROM public.items", [], DatabaseErrorCodes.QueryBlocked);
        BlockedSql(config, "SELECT DISTINCT ON (id) * FROM public.items", [], DatabaseErrorCodes.QueryBlocked);
        BlockedSql(config, "SELECT items.* FROM public.items", [], DatabaseErrorCodes.QueryBlocked);
        BlockedSql(config, "SELECT pg_read_file('x') AS id FROM public.items", [], DatabaseErrorCodes.QueryBlocked);
        BlockedSql(config, "SELECT id FROM public.items WHERE id = :other", [], DatabaseErrorCodes.ParameterInvalid);
        BlockedSql(config, "SELECT id FROM public.items WHERE id = :id", [], DatabaseErrorCodes.ParameterInvalid);
        BlockedSql(config, "WITH changed AS (DELETE FROM public.items RETURNING id) SELECT id FROM changed", [], DatabaseErrorCodes.QueryBlocked);
        BlockedSql(config, "SELECT id FROM public.items FOR UPDATE", [], DatabaseErrorCodes.QueryBlocked);
    }

    [Fact]
    public void Sqlserver_policy_accepts_readonly_selects_and_rejects_unsafe_forms()
    {
        var config = NetworkConfig(DatabaseEngines.SqlServer);
        var valid = DatabaseQueryPolicy.Validate(
            "SELECT id, name FROM dbo.items WHERE id = :id",
            config,
            Json("[{\"name\":\"id\",\"type\":\"integer\",\"required\":true}]"),
            Json("[{\"name\":\"id\",\"label\":\"ID\",\"type\":\"integer\",\"sensitivity\":\"internal\"}]"),
            Json("[\"reporting\",\"workflow\"]"));
        Assert.Equal(["dbo.items"], valid.ResolvedRelations);

        ValidSql(
            config,
            "WITH filtered AS (SELECT id FROM public.items) SELECT id FROM filtered WHERE id = :id",
            ["id"]);
        ValidSql(
            config,
            "SELECT TOP 5 id, ISNULL(name, 'x') AS name, LEN(name) AS length FROM public.items WHERE id = :id ORDER BY id",
            ["id"]);
        ValidSql(
            config,
            "SELECT id FROM public.items ORDER BY id OFFSET 0 ROWS FETCH NEXT 10 ROWS ONLY",
            []);
        ValidSql(
            config,
            "SELECT CAST(id AS integer) AS id FROM public.items WHERE id = :id",
            ["id"]);
        ValidSql(
            config,
            "SELECT id FROM public.items WHERE name = 'DELETE -- not a comment' AND id = :id",
            ["id"]);

        BlockedSql(config, "DELETE FROM public.items", [], DatabaseErrorCodes.QueryBlocked);
        BlockedSql(config, "SELECT id INTO dbo.temp FROM public.items", [], DatabaseErrorCodes.QueryBlocked);
        BlockedSql(config, "SELECT id FROM public.secret WHERE id = :id", ["id"], DatabaseErrorCodes.QueryUnresolved);
        BlockedSql(config, "SELECT id FROM items WHERE id = :id", ["id"], DatabaseErrorCodes.QueryUnresolved);
        BlockedSql(config, "SELECT id FROM other.public.items WHERE id = :id", ["id"], DatabaseErrorCodes.QueryBlocked);
        BlockedSql(config, "SELECT id FROM public.items; DROP TABLE public.items", [], DatabaseErrorCodes.QueryBlocked);
        BlockedSql(config, "SELECT id FROM public.items -- hide", [], DatabaseErrorCodes.QueryBlocked);
        BlockedSql(config, "SELECT * FROM public.items", [], DatabaseErrorCodes.QueryBlocked);
        BlockedSql(config, "SELECT id, * FROM public.items", [], DatabaseErrorCodes.QueryBlocked);
        BlockedSql(config, "SELECT items.* FROM public.items", [], DatabaseErrorCodes.QueryBlocked);
        BlockedSql(config, "SELECT id FROM public.items WITH (TABLOCKX)", [], DatabaseErrorCodes.QueryBlocked);
        BlockedSql(config, "SELECT dbo.fn(id) AS id FROM public.items", [], DatabaseErrorCodes.QueryBlocked);
        BlockedSql(config, "SELECT CONVERT(integer, id) AS id FROM public.items", [], DatabaseErrorCodes.QueryBlocked);
        BlockedSql(config, "SELECT id FROM public.items CROSS APPLY OPENJSON('[]') AS j", [], DatabaseErrorCodes.QueryBlocked);
        BlockedSql(config, "SELECT id FROM public.items WHERE id = :other", [], DatabaseErrorCodes.ParameterInvalid);
        BlockedSql(config, "SELECT id FROM public.items WHERE id = :id", [], DatabaseErrorCodes.ParameterInvalid);
        BlockedSql(config, "WAITFOR DELAY '00:00:01'", [], DatabaseErrorCodes.QueryBlocked);
        BlockedSql(config, "SELECT NEXT VALUE FOR dbo.seq AS id FROM public.items", [], DatabaseErrorCodes.QueryBlocked);
        BlockedSql(config, "FETCH NEXT FROM open_cursor", [], DatabaseErrorCodes.QueryBlocked);
        BlockedSql(
            config,
            "DECLARE open_cursor CURSOR FOR SELECT id FROM public.items",
            [],
            DatabaseErrorCodes.QueryBlocked);
        BlockedSql(
            config,
            "SELECT id FROM public.items; DECLARE open_cursor CURSOR FOR SELECT id FROM public.items",
            [],
            DatabaseErrorCodes.QueryBlocked);
    }

    [Fact]
    public void Placeholder_rewriting_uses_bound_parameter_names_not_values()
    {
        Assert.Equal(
            "SELECT id FROM public.items WHERE id = @id AND name = @name AND id = @id",
            DatabaseNetworkSqlPolicy.RewriteForExecution(
                DatabaseEngines.PostgreSql,
                "SELECT id FROM public.items WHERE id = :id AND name = :name AND id = :id",
                ["id", "name"]));
        Assert.Equal(
            "SELECT id FROM public.items WHERE id = @id AND name = @name",
            DatabaseNetworkSqlPolicy.RewriteForExecution(
                DatabaseEngines.SqlServer,
                "SELECT id FROM public.items WHERE id = :id AND name = :name",
                ["id", "name"]));
        Assert.Equal(
            "SELECT '[1,2,3]'::json AS id FROM public.items WHERE id = @id",
            DatabaseNetworkSqlPolicy.RewriteForExecution(
                DatabaseEngines.PostgreSql,
                "SELECT '[1,2,3]'::json AS id FROM public.items WHERE id = :id",
                ["id"]));
        var error = Assert.Throws<DatabaseValidationException>(() =>
            DatabaseNetworkSqlPolicy.RewriteForExecution(
                DatabaseEngines.PostgreSql,
                "SELECT id FROM public.items WHERE id = :id",
                ["other"]));
        Assert.Equal(DatabaseErrorCodes.ParameterInvalid, error.Code);
    }

    [Fact]
    public void Driver_connection_strings_are_pinned_tls_and_read_only()
    {
        var pg = NetworkConnection(
            DatabaseEngines.PostgreSql,
            pinned: "1.1.1.1",
            tlsName: "db.example.com");
        var pgBuilder = NpgsqlSessionSource.BuildConnectionString(pg, "pg-secret");
        Assert.Equal("1.1.1.1", pgBuilder.Host);
        Assert.Equal(5432, pgBuilder.Port);
        Assert.Equal("analytics", pgBuilder.Database);
        Assert.Equal("reader", pgBuilder.Username);
        Assert.Equal("pg-secret", pgBuilder.Password);
        Assert.Equal(Npgsql.SslMode.VerifyFull, pgBuilder.SslMode);
        Assert.Equal(5, pgBuilder.MaxPoolSize);
        Assert.Equal(300, pgBuilder.ConnectionIdleLifetime);
        Assert.Equal(5, pgBuilder.Timeout);
        Assert.Contains("default_transaction_read_only=on", pgBuilder.Options);
        Assert.Contains("search_path=pg_catalog", pgBuilder.Options);
        var sslOptions = new System.Net.Security.SslClientAuthenticationOptions();
        NpgsqlSessionSource.TlsOptionsCallback("db.example.com")(sslOptions);
        Assert.Equal("db.example.com", sslOptions.TargetHost);
        Assert.Null(sslOptions.RemoteCertificateValidationCallback);

        var sql = NetworkConnection(
            DatabaseEngines.SqlServer,
            pinned: "1.1.1.1",
            tlsName: "sql.example.com");
        var sqlBuilder = SqlServerSessionSource.BuildConnectionString(sql, "sql-secret");
        Assert.Equal("tcp:1.1.1.1,1433", sqlBuilder.DataSource);
        Assert.Equal("analytics", sqlBuilder.InitialCatalog);
        Assert.Equal("reader", sqlBuilder.UserID);
        Assert.Equal("sql-secret", sqlBuilder.Password);
        Assert.Equal(Microsoft.Data.SqlClient.SqlConnectionEncryptOption.Mandatory, sqlBuilder.Encrypt);
        Assert.False(sqlBuilder.TrustServerCertificate);
        Assert.Equal("sql.example.com", sqlBuilder.HostNameInCertificate);
        Assert.False(sqlBuilder.IntegratedSecurity);
        Assert.Equal(Microsoft.Data.SqlClient.ApplicationIntent.ReadOnly, sqlBuilder.ApplicationIntent);
        Assert.Equal(5, sqlBuilder.MaxPoolSize);
        Assert.Equal(300, sqlBuilder.LoadBalanceTimeout);
        Assert.Equal(5, sqlBuilder.ConnectTimeout);
        Assert.Equal(0, sqlBuilder.ConnectRetryCount);
        Assert.False(sqlBuilder.MultipleActiveResultSets);
        Assert.False(sqlBuilder.PersistSecurityInfo);

        var ipv6 = NetworkConnection(
            DatabaseEngines.SqlServer,
            pinned: "2001:4860:4860::8888",
            tlsName: "sql.example.com");
        Assert.Equal(
            "tcp:[2001:4860:4860::8888],1433",
            SqlServerSessionSource.BuildConnectionString(ipv6, "sql-secret").DataSource);
    }

    [Fact]
    public async Task Postgresql_adapter_verifies_discovers_and_executes_with_bound_parameters()
    {
        var factory = new FakeNetworkFactory();
        using var adapter = new PostgresqlDatabaseAdapter(factory);
        var connection = NetworkConnection(DatabaseEngines.PostgreSql, organizationId: "org_local", connectionId: "dbc_pg");
        var verified = await adapter.VerifyAsync(connection, "pg-secret");
        Assert.Equal(DatabaseAdapterVerifyOutcomes.Verified, verified.Outcome);

        var schema = await adapter.DiscoverSchemaAsync(connection, "pg-secret");
        var relation = Assert.Single(schema.Relations);
        Assert.Equal("public.items", relation.Name);
        Assert.Equal(["id", "name"], relation.Columns.Select(column => column.Name).ToArray());
        Assert.False(relation.Columns[0].Nullable);
        Assert.Equal(2, schema.ColumnCount);
        Assert.False(schema.Truncated);

        var result = await adapter.ExecuteAsync(
            new DatabaseAdapterExecutionRequest(
                connection,
                "SELECT id, name FROM public.items WHERE id = :id",
                [
                    new DatabaseColumnDefinition("id", "ID", "integer", "internal", 20000),
                    new DatabaseColumnDefinition("name", "Name", "text", "internal", 20000),
                ],
                new Dictionary<string, object?> { ["id"] = 2L },
                100,
                256 * 1024,
                10),
            "pg-secret");
        Assert.Equal(3, result.Rows.Count);
        Assert.False(result.Truncated);

        var source = Assert.Single(factory.Created).Source;
        Assert.Equal(3, source.OpenCount);
        var execution = Assert.Single(
            source.Sessions.SelectMany(session => session.Calls),
            call => call.Sql.Contains("FROM public.items", StringComparison.Ordinal));
        Assert.Equal(
            "SELECT id, name FROM public.items WHERE id = @id",
            execution.Sql);
        Assert.DoesNotContain(":id", execution.Sql, StringComparison.Ordinal);
        var bound = Assert.Single(execution.Parameters, parameter => parameter.Name == "id");
        Assert.Equal(2L, bound.Value);
        Assert.Contains(
            source.Sessions.SelectMany(session => session.Calls),
            call => call.Sql.Contains("pg_class", StringComparison.Ordinal));
        Assert.All(
            source.Sessions.SelectMany(session => session.Calls)
                .Where(call => call.Sql.Contains("pg_attribute", StringComparison.Ordinal)),
            call => Assert.Equal(2, call.Parameters.Count));
    }

    [Fact]
    public async Task Sqlserver_adapter_verifies_discovers_and_executes_with_bound_parameters()
    {
        var factory = new FakeNetworkFactory();
        using var adapter = new SqlServerDatabaseAdapter(factory);
        var connection = NetworkConnection(DatabaseEngines.SqlServer, organizationId: "org_local", connectionId: "dbc_sql");
        var verified = await adapter.VerifyAsync(connection, "sql-secret");
        Assert.Equal(DatabaseAdapterVerifyOutcomes.Verified, verified.Outcome);

        var schema = await adapter.DiscoverSchemaAsync(connection, "sql-secret");
        var relation = Assert.Single(schema.Relations);
        Assert.Equal("dbo.items", relation.Name);
        Assert.Equal(["id", "name"], relation.Columns.Select(column => column.Name).ToArray());

        var result = await adapter.ExecuteAsync(
            new DatabaseAdapterExecutionRequest(
                connection,
                "SELECT id, name FROM dbo.items WHERE id = :id",
                [
                    new DatabaseColumnDefinition("id", "ID", "integer", "internal", 20000),
                    new DatabaseColumnDefinition("name", "Name", "text", "internal", 20000),
                ],
                new Dictionary<string, object?> { ["id"] = 2L },
                100,
                256 * 1024,
                10),
            "sql-secret");
        Assert.Equal(3, result.Rows.Count);

        var source = Assert.Single(factory.Created).Source;
        var execution = Assert.Single(
            source.Sessions.SelectMany(session => session.Calls),
            call => call.Sql.Contains("FROM dbo.items", StringComparison.Ordinal));
        Assert.Equal("SELECT id, name FROM dbo.items WHERE id = @id", execution.Sql);
        Assert.Contains(
            source.Sessions.SelectMany(session => session.Calls),
            call => call.Sql.Contains("sys.objects", StringComparison.Ordinal));
        Assert.Contains(
            source.Sessions.SelectMany(session => session.Calls),
            call => call.Sql.Contains("sys.columns", StringComparison.Ordinal));
        Assert.Equal(2L, Assert.Single(execution.Parameters, parameter => parameter.Name == "id").Value);
    }

    [Fact]
    public async Task Adapters_reject_views_and_unresolved_catalog_relations_before_query_execution()
    {
        foreach (var engine in new[] { DatabaseEngines.PostgreSql, DatabaseEngines.SqlServer })
        {
            var viewFactory = new FakeNetworkFactory
            {
                Handler = (session, sql, _) =>
                {
                    if (sql.Contains("relkind", StringComparison.Ordinal))
                    {
                        return Result(["kind"], [["v"]]);
                    }

                    if (sql.Contains("SELECT o.type", StringComparison.Ordinal))
                    {
                        return Result(["type"], [["V"]]);
                    }

                    return FakeNetworkFactory.Default(session, sql, _);
                },
            };
            var viewAdapter = Adapter(engine, viewFactory);
            var viewError = await Assert.ThrowsAsync<DatabaseException>(() =>
                viewAdapter.ExecuteAsync(
                    ExecutionRequest(engine, "SELECT id FROM public.items"),
                    "secret"));
            Assert.Equal(DatabaseErrorCodes.QueryUnresolved, viewError.Code);
            Assert.DoesNotContain("secret", viewError.Message, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("items", viewError.Message, StringComparison.OrdinalIgnoreCase);

            var missingFactory = new FakeNetworkFactory
            {
                Handler = (session, sql, parameters) =>
                {
                    if (sql.Contains("relkind", StringComparison.Ordinal)
                        || sql.Contains("SELECT o.type", StringComparison.Ordinal))
                    {
                        return Result(["kind"], []);
                    }

                    return FakeNetworkFactory.Default(session, sql, parameters);
                },
            };
            var missingAdapter = Adapter(engine, missingFactory);
            var missing = await Assert.ThrowsAsync<DatabaseException>(() =>
                missingAdapter.ExecuteAsync(
                    ExecutionRequest(engine, "SELECT id FROM public.items"),
                    "secret"));
            Assert.Equal(DatabaseErrorCodes.QueryUnresolved, missing.Code);
            var missingSource = Assert.Single(missingFactory.Created).Source;
            Assert.DoesNotContain(
                missingSource.Sessions.SelectMany(session => session.Calls),
                call => call.Sql.Contains("FROM " + Relation(engine), StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task Adapters_fail_closed_without_pinned_target_or_secret_and_map_errors_safely()
    {
        foreach (var engine in new[] { DatabaseEngines.PostgreSql, DatabaseEngines.SqlServer })
        {
            var factory = new FakeNetworkFactory();
            var adapter = Adapter(engine, factory);
            var unpinned = UnpinnedConnection(engine);
            var pinning = await Assert.ThrowsAsync<DatabaseException>(() =>
                adapter.VerifyAsync(unpinned, "secret"));
            Assert.Equal(DatabaseErrorCodes.PinningUnavailable, pinning.Code);
            Assert.Empty(factory.Created);

            var invalidPin = NetworkConnection(engine, pinned: "not-an-ip");
            var invalid = await Assert.ThrowsAsync<DatabaseException>(() =>
                adapter.VerifyAsync(invalidPin, "secret"));
            Assert.Equal(DatabaseErrorCodes.PinningUnavailable, invalid.Code);

            var missingSecret = await Assert.ThrowsAsync<DatabaseException>(() =>
                adapter.VerifyAsync(NetworkConnection(engine), null));
            Assert.Equal(DatabaseErrorCodes.SecretMissing, missingSecret.Code);
            Assert.Empty(factory.Created);

            foreach (var (kind, expectedCode) in new (NetworkDriverErrorKind, string)[]
                     {
                         (NetworkDriverErrorKind.AuthenticationFailed, DatabaseErrorCodes.AuthenticationFailed),
                         (NetworkDriverErrorKind.TlsFailed, DatabaseErrorCodes.TlsRequired),
                         (NetworkDriverErrorKind.PermissionDenied, DatabaseErrorCodes.QueryBlocked),
                         (NetworkDriverErrorKind.ReadOnlyRejected, DatabaseErrorCodes.QueryBlocked),
                         (NetworkDriverErrorKind.NotFound, DatabaseErrorCodes.QueryUnresolved),
                         (NetworkDriverErrorKind.QueryInvalid, DatabaseErrorCodes.QueryInvalid),
                         (NetworkDriverErrorKind.Busy, DatabaseErrorCodes.Busy),
                         (NetworkDriverErrorKind.ConnectionFailed, DatabaseErrorCodes.ConnectionUnavailable),
                     })
            {
                var failingFactory = new FakeNetworkFactory
                {
                    Handler = (_, _, _) => throw new NetworkDriverException(
                        kind,
                        new InvalidOperationException("driver leaked password secret-value")),
                };
                var failing = Adapter(engine, failingFactory);
                var error = await Assert.ThrowsAsync<DatabaseException>(() =>
                    failing.ExecuteAsync(
                        ExecutionRequest(engine, "SELECT id FROM public.items"),
                        "secret-value"));
                Assert.Equal(expectedCode, error.Code);
                Assert.DoesNotContain("secret-value", error.Message, StringComparison.Ordinal);
                Assert.DoesNotContain("driver leaked", error.Message, StringComparison.Ordinal);
                Assert.DoesNotContain(Relation(engine), error.Message, StringComparison.Ordinal);
            }

            var timeoutFactory = new FakeNetworkFactory
            {
                Handler = async (_, _, _) =>
                {
                    await Task.Delay(Timeout.Infinite, CancellationToken.None);
                    return await Result(["id"], [[1]]);
                },
            };
            var timeoutAdapter = Adapter(engine, timeoutFactory);
            var request = ExecutionRequest(engine, "SELECT id FROM public.items") with
            {
                TimeoutSeconds = 1,
            };
            await Assert.ThrowsAsync<TimeoutException>(() =>
                timeoutAdapter.ExecuteAsync(request, "secret"));
        }
    }

    [Fact]
    public async Task Adapters_enforce_caps_and_pool_lifecycle()
    {
        foreach (var engine in new[] { DatabaseEngines.PostgreSql, DatabaseEngines.SqlServer })
        {
            var factory = new FakeNetworkFactory();
            var adapter = Adapter(engine, factory);
            var connection = NetworkConnection(engine, organizationId: "org_local", connectionId: "dbc_pool");
            Assert.Equal(
                DatabaseAdapterVerifyOutcomes.Verified,
                (await adapter.VerifyAsync(connection, "secret")).Outcome);
            Assert.Equal(
                DatabaseAdapterVerifyOutcomes.Verified,
                (await adapter.VerifyAsync(connection, "secret")).Outcome);
            Assert.Single(factory.Created);
            Assert.Equal(2, factory.Created[0].Source.OpenCount);

            Assert.Equal(
                DatabaseAdapterVerifyOutcomes.Verified,
                (await adapter.VerifyAsync(connection, "rotated-secret")).Outcome);
            Assert.Equal(2, factory.Created.Count);
            Assert.True(factory.Created[0].Source.Disposed);
            Assert.False(factory.Created[1].Source.Disposed);

            if (adapter is IDatabaseAdapterPoolControl control)
            {
                control.DisposePools("org_local", "dbc_pool");
                Assert.True(factory.Created[1].Source.Disposed);
                Assert.Equal(
                    DatabaseAdapterVerifyOutcomes.Verified,
                    (await adapter.VerifyAsync(connection, "rotated-secret")).Outcome);
                Assert.Equal(3, factory.Created.Count);
            }

            var rowFactory = new FakeNetworkFactory
            {
                Handler = (session, sql, parameters) =>
                {
                    if (sql.Contains("pg_attribute", StringComparison.Ordinal)
                        || sql.Contains("sys.columns", StringComparison.Ordinal))
                    {
                        return FakeNetworkFactory.Default(session, sql, parameters);
                    }

                    if (sql.Contains("relkind", StringComparison.Ordinal))
                    {
                        return Result(["kind"], [["r"]]);
                    }

                    if (sql.Contains("SELECT o.type", StringComparison.Ordinal))
                    {
                        return Result(["type"], [["U"]]);
                    }

                    if (sql.StartsWith("SELECT 1", StringComparison.Ordinal))
                    {
                        return FakeNetworkFactory.Default(session, sql, parameters);
                    }

                    return Result(["id", "name"], [[1L, "one"], [2L, "two"], [3L, "three"]]);
                },
            };
            var rowAdapter = Adapter(engine, rowFactory);
            var truncated = await rowAdapter.ExecuteAsync(
                ExecutionRequest(engine, "SELECT id, name FROM public.items") with
                {
                    RowLimit = 2,
                },
                "secret");
            Assert.True(truncated.Truncated);
            Assert.Equal(2, truncated.Rows.Count);

            var mismatchFactory = new FakeNetworkFactory
            {
                Handler = (session, sql, parameters) =>
                    sql.Contains("pg_attribute", StringComparison.Ordinal)
                    || sql.Contains("sys.columns", StringComparison.Ordinal)
                        ? FakeNetworkFactory.Default(session, sql, parameters)
                        : sql.Contains("relkind", StringComparison.Ordinal)
                            ? Result(["kind"], [["r"]])
                            : sql.Contains("SELECT o.type", StringComparison.Ordinal)
                                ? Result(["type"], [["U"]])
                                : sql.StartsWith("SELECT 1", StringComparison.Ordinal)
                                    ? FakeNetworkFactory.Default(session, sql, parameters)
                                    : Result(["wrong"], [[1L]]),
            };
            var mismatchAdapter = Adapter(engine, mismatchFactory);
            var mismatch = await Assert.ThrowsAsync<DatabaseException>(() =>
                mismatchAdapter.ExecuteAsync(
                    ExecutionRequest(engine, "SELECT id, name FROM public.items"),
                    "secret"));
            Assert.Equal(DatabaseErrorCodes.QueryInvalid, mismatch.Code);

            var byteFactory = new FakeNetworkFactory
            {
                Handler = (session, sql, parameters) =>
                {
                    if (sql.Contains("pg_attribute", StringComparison.Ordinal)
                        || sql.Contains("sys.columns", StringComparison.Ordinal))
                    {
                        return FakeNetworkFactory.Default(session, sql, parameters);
                    }

                    if (sql.Contains("relkind", StringComparison.Ordinal))
                    {
                        return Result(["kind"], [["r"]]);
                    }

                    if (sql.Contains("SELECT o.type", StringComparison.Ordinal))
                    {
                        return Result(["type"], [["U"]]);
                    }

                    return Result(["id", "name"], [[1L, new string('x', 100)]]);
                },
            };
            var byteAdapter = Adapter(engine, byteFactory);
            var tooLarge = await Assert.ThrowsAsync<DatabaseException>(() =>
                byteAdapter.ExecuteAsync(
                    ExecutionRequest(engine, "SELECT id, name FROM public.items") with
                    {
                        MaxBytes = 20,
                    },
                    "secret"));
            Assert.Equal(DatabaseErrorCodes.ResultTooLarge, tooLarge.Code);

            var schemaFactory = new FakeNetworkFactory
            {
                Handler = (_, sql, _) =>
                {
                    if (sql.Contains("pg_attribute", StringComparison.Ordinal)
                        || sql.Contains("sys.columns", StringComparison.Ordinal))
                    {
                        return Result(
                            ["name", "type", "nullable"],
                            Enumerable.Range(0, DatabaseLimits.MaxColumnsDiscovered + 1)
                                .Select(index => new object?[] { $"col_{index}", "text", true })
                                .ToArray());
                    }

                    return Result(["one"], [[1]]);
                },
            };
            var schemaAdapter = Adapter(engine, schemaFactory);
            var schemaError = await Assert.ThrowsAsync<DatabaseException>(() =>
                schemaAdapter.DiscoverSchemaAsync(connection, "secret"));
            Assert.Equal(DatabaseErrorCodes.SchemaLimitExceeded, schemaError.Code);
        }
    }

    [Fact]
    public async Task Host_runner_pins_revalidates_projects_driver_types_and_disposes_pools()
    {
        using var fx = new HostFixture(DatabaseEngines.PostgreSql);
        var verified = await fx.Service.VerifyAsync(fx.Org, fx.ConnectionId, fx.Owner);
        Assert.Equal(DatabaseAdapterVerifyOutcomes.Verified, verified.Outcome);
        var first = Assert.Single(fx.Factory.Created);
        Assert.NotNull(first.Connection.PinnedTarget);
        Assert.Equal("1.1.1.1", first.Connection.PinnedTarget!.PinnedAddress);
        Assert.Equal(5432, first.Connection.PinnedTarget.Port);
        Assert.Equal("db.example.com", first.Connection.PinnedTarget.TlsServerName);
        Assert.Equal(fx.Org, first.Connection.OrganizationId);
        Assert.Equal(fx.ConnectionId, first.Connection.ConnectionId);
        Assert.Equal(1, first.Connection.ConfigVersion);
        Assert.Equal("vault-secret", first.Secret);

        var queryId = fx.CreatePublishedQuery(
            fx.ConnectionId,
            "dbq_network",
            "SELECT id, name FROM public.items WHERE id = :id",
            [
                new { name = "id", label = "id", type = "integer", sensitivity = "internal" },
                new { name = "name", label = "name", type = "text", sensitivity = "internal" },
            ],
            parameters:
            [
                new { name = "id", type = "integer", required = true },
            ]);
        var result = await fx.Preview(queryId, new { id = 2 });
        Assert.Equal(3, result.RowCount);
        Assert.Equal(1L, result.Rows[0]["id"]);
        Assert.Equal("one", result.Rows[0]["name"]);
        Assert.Equal(2, fx.Factory.Created.Count == 1 ? fx.Factory.Created[0].Source.OpenCount : 0);
        var execution = Assert.Single(
            fx.Factory.Created[0].Source.Sessions.SelectMany(session => session.Calls),
            call => call.Sql.Contains("FROM public.items", StringComparison.Ordinal));
        Assert.Equal("SELECT id, name FROM public.items WHERE id = @id", execution.Sql);
        Assert.Equal(2L, Assert.Single(execution.Parameters, parameter => parameter.Name == "id").Value);

        fx.Answers = [IPAddress.Parse("9.9.9.9")];
        var rebound = await Assert.ThrowsAsync<DatabaseException>(() =>
            fx.Service.VerifyAsync(fx.Org, fx.ConnectionId, fx.Owner));
        Assert.Equal(DatabaseErrorCodes.DestinationBlocked, rebound.Code);
        Assert.Single(fx.Factory.Created);

        fx.Service.CancelConnection(fx.Org, fx.ConnectionId);
        Assert.True(fx.Factory.Created[0].Source.Disposed);

        fx.Answers = [IPAddress.Parse("1.1.1.1")];
        Assert.Equal(
            DatabaseAdapterVerifyOutcomes.Verified,
            (await fx.Service.VerifyAsync(fx.Org, fx.ConnectionId, fx.Owner)).Outcome);
        Assert.Equal(2, fx.Factory.Created.Count);

        var typedQueryId = fx.CreatePublishedQuery(
            fx.ConnectionId,
            "dbq_typed",
            "SELECT id, amount, flag, day, at FROM public.items",
            [
                new { name = "id", label = "id", type = "integer", sensitivity = "internal" },
                new { name = "amount", label = "amount", type = "number", sensitivity = "internal" },
                new { name = "flag", label = "flag", type = "boolean", sensitivity = "internal" },
                new { name = "day", label = "day", type = "date", sensitivity = "internal" },
                new { name = "at", label = "at", type = "date_time", sensitivity = "internal" },
            ]);
        fx.Factory.Handler = (session, sql, parameters) =>
        {
            if (sql.Contains("relkind", StringComparison.Ordinal))
            {
                return Result(["kind"], [["r"]]);
            }

            if (sql.Contains("pg_attribute", StringComparison.Ordinal))
            {
                return FakeNetworkFactory.Default(session, sql, parameters);
            }

            return Result(
                ["id", "amount", "flag", "day", "at"],
                [[2, 2.5f, true, new DateOnly(2026, 12, 28), new DateTimeOffset(2026, 12, 28, 12, 0, 0, TimeSpan.FromHours(2))]]);
        };
        var typed = await fx.Preview(typedQueryId);
        Assert.Equal(2L, typed.Rows[0]["id"]);
        Assert.Equal(2.5m, typed.Rows[0]["amount"]);
        Assert.Equal(true, typed.Rows[0]["flag"]);
        Assert.Equal(new DateOnly(2026, 12, 28), typed.Rows[0]["day"]);
        Assert.Equal(
            new DateTimeOffset(2026, 12, 28, 10, 0, 0, TimeSpan.Zero),
            typed.Rows[0]["at"]);
    }

    [Fact]
    public void Driver_error_mapping_uses_sqlstate_and_tls_error_categories()
    {
        foreach (var (state, expected) in new (string, NetworkDriverErrorKind)[]
                 {
                     ("28P01", NetworkDriverErrorKind.AuthenticationFailed),
                     ("28000", NetworkDriverErrorKind.AuthenticationFailed),
                     ("42501", NetworkDriverErrorKind.PermissionDenied),
                     ("25006", NetworkDriverErrorKind.ReadOnlyRejected),
                     ("42P01", NetworkDriverErrorKind.NotFound),
                     ("57014", NetworkDriverErrorKind.Timeout),
                     ("53300", NetworkDriverErrorKind.Busy),
                     ("08006", NetworkDriverErrorKind.ConnectionFailed),
                     ("42601", NetworkDriverErrorKind.QueryInvalid),
                 })
        {
            var mapped = NpgsqlSessionSource.MapDriverException(
                new Npgsql.PostgresException("driver detail secret", "ERROR", "ERROR", state),
                connectionPhase: false,
                CancellationToken.None);
            var driver = Assert.IsType<NetworkDriverException>(mapped);
            Assert.Equal(expected, driver.Kind);
            Assert.DoesNotContain("secret", driver.Message, StringComparison.Ordinal);
        }

        var tls = Assert.IsType<NetworkDriverException>(
            NpgsqlSessionSource.MapDriverException(
                new System.Security.Authentication.AuthenticationException("secret"),
                connectionPhase: true,
                CancellationToken.None));
        Assert.Equal(NetworkDriverErrorKind.TlsFailed, tls.Kind);
        var sqlTls = Assert.IsType<NetworkDriverException>(
            SqlServerSessionSource.MapDriverException(
                new System.Security.Authentication.AuthenticationException("secret"),
                connectionPhase: true,
                CancellationToken.None));
        Assert.Equal(NetworkDriverErrorKind.TlsFailed, sqlTls.Kind);
        Assert.True(SqlServerSessionSource.IsTlsErrorCode(unchecked((int)0x800B010Fu)));
        Assert.True(SqlServerSessionSource.IsTlsErrorCode(unchecked((int)0x80090325u)));
        Assert.False(SqlServerSessionSource.IsTlsErrorCode(18456));
        var timeout = Assert.IsType<NetworkDriverException>(
            SqlServerSessionSource.MapDriverException(
                new TimeoutException("secret"),
                connectionPhase: false,
                CancellationToken.None));
        Assert.Equal(NetworkDriverErrorKind.Timeout, timeout.Kind);
    }

    [Fact]
    public async Task Network_adapters_satisfy_shared_adapter_contract_and_cancel_and_expire_idle_sources()
    {
        foreach (var engine in new[] { DatabaseEngines.PostgreSql, DatabaseEngines.SqlServer })
        {
            var factory = new FakeNetworkFactory();
            var clock = new MutableTimeProvider(Now);
            IDatabaseAdapter contract = engine == DatabaseEngines.PostgreSql
                ? new PostgresqlDatabaseAdapter(factory, clock)
                : new SqlServerDatabaseAdapter(factory, clock);
            using var adapterDisposable = contract as IDisposable;
            Assert.Equal(engine, contract.Engine);
            var config = NetworkConfig(engine);
            contract.ValidateConfiguration(config);
            var wrongConfig = engine == DatabaseEngines.PostgreSql
                ? NetworkConfig(DatabaseEngines.SqlServer)
                : NetworkConfig(DatabaseEngines.PostgreSql);
            var unsupported = Assert.Throws<DatabaseException>(() =>
                contract.ValidateConfiguration(wrongConfig));
            Assert.Equal(DatabaseErrorCodes.UnsupportedEngine, unsupported.Code);

            var sql = SqlFor(engine, "SELECT id, name FROM public.items WHERE id = :id");
            var version = new DatabaseQueryVersionRecord(
                "org_local",
                "dbq_contract",
                1,
                DatabaseQueryVersionStatuses.Published,
                "dbc_contract",
                null,
                new string('0', 64),
                sql,
                "[{\"name\":\"id\",\"type\":\"integer\",\"required\":true}]",
                "[{\"name\":\"id\",\"label\":\"ID\",\"type\":\"integer\",\"sensitivity\":\"internal\"},{\"name\":\"name\",\"label\":\"Name\",\"type\":\"text\",\"sensitivity\":\"internal\"}]",
                "[\"reporting\",\"workflow\"]",
                100,
                1000,
                10,
                null,
                Now,
                Now,
                null);
            var descriptor = DatabaseQueryPolicy.BuildDescriptor(
                Json("[{\"name\":\"id\",\"type\":\"integer\",\"required\":true}]"),
                Json("[{\"name\":\"id\",\"label\":\"ID\",\"type\":\"integer\",\"sensitivity\":\"internal\"},{\"name\":\"name\",\"label\":\"Name\",\"type\":\"text\",\"sensitivity\":\"internal\"}]"),
                Json("[\"reporting\",\"workflow\"]"),
                100,
                1000,
                10);
            version = version with { DescriptorHash = descriptor.DescriptorHash };
            var validated = await contract.ValidateQueryAsync(version, config);
            Assert.Equal(descriptor.DescriptorHash, validated.Descriptor.DescriptorHash);
            var badRecord = version with
            {
                SqlText = SqlFor(engine, "DELETE FROM public.items"),
                DescriptorHash = new string('a', 64),
            };
            var invalid = await Assert.ThrowsAsync<DatabaseValidationException>(() =>
                contract.ValidateQueryAsync(badRecord, config));
            Assert.Equal(DatabaseErrorCodes.QueryBlocked, invalid.Code);

            var connection = NetworkConnection(engine, organizationId: "org_local", connectionId: "dbc_idle");
            Assert.Equal(
                DatabaseAdapterVerifyOutcomes.Verified,
                (await contract.VerifyAsync(connection, "secret")).Outcome);
            clock.Advance(TimeSpan.FromMinutes(6));
            Assert.Equal(
                DatabaseAdapterVerifyOutcomes.Verified,
                (await contract.VerifyAsync(connection, "secret")).Outcome);
            Assert.Equal(2, factory.Created.Count);
            Assert.True(factory.Created[0].Source.Disposed);

            var cancelledFactory = new FakeNetworkFactory
            {
                Handler = async (_, _, _) =>
                {
                    await Task.Delay(Timeout.Infinite, CancellationToken.None);
                    return await Result(["id"], [[1]]);
                },
            };
            IDatabaseAdapter cancelAdapter = engine == DatabaseEngines.PostgreSql
                ? new PostgresqlDatabaseAdapter(cancelledFactory)
                : new SqlServerDatabaseAdapter(cancelledFactory);
            using var cancelDisposable = cancelAdapter as IDisposable;
            using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                cancelAdapter.ExecuteAsync(
                    ExecutionRequest(engine, "SELECT id FROM public.items") with
                    {
                        TimeoutSeconds = 30,
                    },
                    "secret",
                    cancellation.Token));
        }
    }

    [Fact]
    public async Task Direct_execution_enforces_relation_allowlist_and_rejects_constant_only_select()
    {
        foreach (var engine in new[] { DatabaseEngines.PostgreSql, DatabaseEngines.SqlServer })
        {
            var factory = new FakeNetworkFactory();
            var adapter = Adapter(engine, factory);
            foreach (var sql in new[] { "SELECT id FROM public.secret", "SELECT 1" })
            {
                var error = await Assert.ThrowsAnyAsync<DatabaseException>(() =>
                    adapter.ExecuteAsync(ExecutionRequest(engine, sql), "secret"));
                Assert.Equal(DatabaseErrorCodes.QueryUnresolved, error.Code);
            }

            Assert.Empty(factory.Created);
        }
    }

    [Fact]
    public async Task Sqlserver_accepts_padded_fixed_width_ordinary_table_catalog_type()
    {
        var factory = new FakeNetworkFactory
        {
            Handler = (session, sql, parameters) =>
                sql.Contains("SELECT o.type", StringComparison.Ordinal)
                    ? Result(["type"], [["U "]])
                    : FakeNetworkFactory.Default(session, sql, parameters),
        };
        var adapter = new SqlServerDatabaseAdapter(factory);
        var result = await adapter.ExecuteAsync(
            ExecutionRequest(DatabaseEngines.SqlServer, "SELECT id, name FROM public.items"),
            "secret");
        Assert.Equal(3, result.Rows.Count);
    }

    [Fact]
    public void Sqlserver_session_source_creates_independent_connections_and_clears_pool_on_dispose()
    {
        using var source = new SqlServerSessionSource(
            NetworkConnection(DatabaseEngines.SqlServer),
            "secret");
        using var first = source.CreateConnection();
        using var second = source.CreateConnection();
        Assert.NotSame(first, second);
        Assert.Equal("tcp:1.1.1.1,1433", first.DataSource);
        Assert.Equal(System.Data.ConnectionState.Closed, first.State);
        source.Dispose();
    }

    [Fact]
    public async Task Host_cancel_organization_disposes_network_pools_and_cancels_inflight_verify()
    {
        using var fx = new HostFixture(DatabaseEngines.PostgreSql);
        Assert.Equal(
            DatabaseAdapterVerifyOutcomes.Verified,
            (await fx.Service.VerifyAsync(fx.Org, fx.ConnectionId, fx.Owner)).Outcome);
        Assert.Single(fx.Factory.Created);

        var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        fx.Factory.Handler = async (_, _, _) =>
        {
            started.TrySetResult(true);
            await Task.Delay(Timeout.Infinite, CancellationToken.None);
            return await Result(["value"], [[1]]);
        };
        var inFlight = fx.Service.VerifyAsync(fx.Org, fx.ConnectionId, fx.Owner);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        fx.Service.CancelOrganization(fx.Org);
        var error = await Assert.ThrowsAsync<DatabaseException>(() => inFlight);
        Assert.Equal(DatabaseErrorCodes.Cancelled, error.Code);
        Assert.All(fx.Factory.Created, created => Assert.True(created.Source.Disposed));
    }

    [Fact]
    public async Task Host_secret_rotation_keeps_inflight_verify_and_new_queries_use_new_secret()
    {
        using var fx = new HostFixture(DatabaseEngines.PostgreSql);
        Assert.Equal(
            DatabaseAdapterVerifyOutcomes.Verified,
            (await fx.Service.VerifyAsync(fx.Org, fx.ConnectionId, fx.Owner)).Outcome);
        Assert.Single(fx.Factory.Created);
        var oldSource = fx.Factory.Created[0].Source;

        var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        fx.Factory.Handler = async (session, sql, parameters) =>
        {
            if (session.Secret == "vault-secret")
            {
                started.TrySetResult(true);
                await release.Task;
                return await Result(["value"], [[1]]);
            }

            return await FakeNetworkFactory.Default(session, sql, parameters);
        };
        var inFlight = fx.Service.VerifyAsync(fx.Org, fx.ConnectionId, fx.Owner);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(oldSource.Disposed);

        fx.Vault.Secret = "rotated-secret";
        var current = fx.Store.GetConnection(fx.Org, fx.ConnectionId)!;
        Assert.NotNull(fx.Store.TouchConnection(
            fx.Org,
            fx.ConnectionId,
            current.Version,
            DateTimeOffset.UtcNow));
        fx.Service.RetireConnectionPools(fx.Org, fx.ConnectionId);
        Assert.False(oldSource.Disposed);

        var rotated = await fx.Service.VerifyAsync(fx.Org, fx.ConnectionId, fx.Owner);
        Assert.Equal(DatabaseAdapterVerifyOutcomes.Verified, rotated.Outcome);
        Assert.Equal(2, fx.Factory.Created.Count);
        Assert.Equal("rotated-secret", fx.Factory.Created[1].Secret);
        Assert.False(oldSource.Disposed);
        Assert.False(fx.Factory.Created[1].Source.Disposed);

        release.TrySetResult(true);
        var original = await inFlight;
        Assert.Equal(DatabaseAdapterVerifyOutcomes.Verified, original.Outcome);
        Assert.True(oldSource.Disposed);
        Assert.False(fx.Factory.Created[1].Source.Disposed);
    }

    [Fact]
    public async Task Host_gates_enforce_organization_network_and_hostwide_concurrency()
    {
        var gates = new DatabaseExecutionGates();
        var leases = new List<DatabaseExecutionLease>();
        try
        {
            for (var index = 0; index < 4; index++)
            {
                leases.Add(await gates.AcquireAsync(
                    "org_a",
                    $"dbc_{index}",
                    1,
                    5,
                    isNetwork: true,
                    TimeSpan.FromSeconds(1),
                    CancellationToken.None));
            }

            var busy = await Assert.ThrowsAsync<DatabaseException>(() =>
                gates.AcquireAsync(
                    "org_a",
                    "dbc_extra",
                    1,
                    5,
                    isNetwork: true,
                    TimeSpan.FromMilliseconds(100),
                    CancellationToken.None));
            Assert.Equal(DatabaseErrorCodes.Busy, busy.Code);

            leases.Add(await gates.AcquireAsync(
                "org_b",
                "dbc_other",
                1,
                5,
                isNetwork: true,
                TimeSpan.FromMilliseconds(100),
                CancellationToken.None));
            leases[0].Dispose();
            leases.RemoveAt(0);
            leases.Add(await gates.AcquireAsync(
                "org_a",
                "dbc_extra",
                1,
                5,
                isNetwork: true,
                TimeSpan.FromSeconds(1),
                CancellationToken.None));
        }
        finally
        {
            foreach (var lease in leases)
            {
                lease.Dispose();
            }
        }

        var hostLeases = new List<DatabaseExecutionLease>();
        try
        {
            for (var organization = 0; organization < 4; organization++)
            {
                for (var connection = 0; connection < 4; connection++)
                {
                    hostLeases.Add(await gates.AcquireAsync(
                        $"org_{organization}",
                        $"dbc_{connection}",
                        1,
                        5,
                        isNetwork: true,
                        TimeSpan.FromSeconds(1),
                        CancellationToken.None));
                }
            }

            var busy = await Assert.ThrowsAsync<DatabaseException>(() =>
                gates.AcquireAsync(
                    "org_4",
                    "dbc_0",
                    1,
                    5,
                    isNetwork: true,
                    TimeSpan.FromMilliseconds(100),
                    CancellationToken.None));
            Assert.Equal(DatabaseErrorCodes.Busy, busy.Code);
        }
        finally
        {
            foreach (var lease in hostLeases)
            {
                lease.Dispose();
            }
        }
    }

    [Fact]
    public async Task Host_cancellation_while_waiting_for_secret_or_gate_maps_to_cancelled()
    {
        using var fx = new HostFixture(DatabaseEngines.PostgreSql);
        var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        fx.Vault.ResolveHandler = async token =>
        {
            started.TrySetResult(true);
            await Task.Delay(Timeout.Infinite, token);
            return "vault-secret";
        };
        var inFlight = fx.Service.VerifyAsync(fx.Org, fx.ConnectionId, fx.Owner);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        fx.Service.CancelConnection(fx.Org, fx.ConnectionId);
        var cancelled = await Assert.ThrowsAsync<DatabaseException>(() => inFlight);
        Assert.Equal(DatabaseErrorCodes.Cancelled, cancelled.Code);

        var preCancelled = await Assert.ThrowsAsync<DatabaseException>(() =>
            fx.Service.VerifyAsync(
                fx.Org,
                fx.ConnectionId,
                fx.Owner,
                new CancellationToken(canceled: true)));
        Assert.Equal(DatabaseErrorCodes.Cancelled, preCancelled.Code);
    }

    private sealed class MutableTimeProvider : TimeProvider
    {
        private DateTimeOffset _now;

        public MutableTimeProvider(DateTimeOffset now)
        {
            _now = now;
        }

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan delta) => _now = _now.Add(delta);
    }

    private static IDatabaseAdapter Adapter(string engine, FakeNetworkFactory factory) =>
        engine == DatabaseEngines.PostgreSql
            ? new PostgresqlDatabaseAdapter(factory)
            : new SqlServerDatabaseAdapter(factory);

    private static DatabaseAdapterExecutionRequest ExecutionRequest(string engine, string sql) =>
        new(
            NetworkConnection(engine, organizationId: "org_local", connectionId: "dbc_test"),
            SqlFor(engine, sql),
            [
                new DatabaseColumnDefinition("id", "ID", "integer", "internal", 20000),
                new DatabaseColumnDefinition("name", "Name", "text", "internal", 20000),
            ],
            new Dictionary<string, object?>(),
            100,
            256 * 1024,
            10);

    private static string Relation(string engine) =>
        engine == DatabaseEngines.SqlServer ? "dbo.items" : "public.items";

    private static string SqlFor(string engine, string sql) =>
        engine == DatabaseEngines.SqlServer
            ? sql.Replace("public.", "dbo.", StringComparison.Ordinal)
            : sql;

    private static DatabaseAdapterConnection NetworkConnection(
        string engine,
        string pinned = "1.1.1.1",
        string tlsName = "db.example.com",
        string organizationId = "org_local",
        string connectionId = "dbc_net") =>
        new(
            NetworkConfig(engine),
            null,
            new DatabaseAdapterPinnedTarget(pinned, Port(engine), tlsName),
            organizationId,
            connectionId,
            1);

    private static DatabaseAdapterConnection UnpinnedConnection(string engine) =>
        new(NetworkConfig(engine), null, null, "org_local", "dbc_unpinned", 1);

    private static int Port(string engine) =>
        engine == DatabaseEngines.PostgreSql ? 5432 : 1433;

    private static DatabaseConnectionConfig NetworkConfig(string engine)
    {
        var element = JsonSerializer.SerializeToElement(new
        {
            host = "db.example.com",
            port = Port(engine),
            database = "analytics",
            username = "reader",
            tlsServerName = "db.example.com",
            allowedSchemas = new[] { engine == DatabaseEngines.SqlServer ? "dbo" : "public" },
            allowedRelations = new[] { Relation(engine) },
        });
        return DatabaseConnectionConfig.FromJson(element, engine);
    }

    private static JsonElement Json(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    private static void ValidSql(
        DatabaseConnectionConfig config,
        string sql,
        IReadOnlyList<string> parameterNames)
    {
        var parameters = parameterNames
            .Select(name => new { name, type = "integer", required = true })
            .ToArray();
        var result = DatabaseQueryPolicy.Validate(
            SqlFor(config.Engine, sql),
            config,
            Json(JsonSerializer.Serialize(parameters)),
            Json("[{\"name\":\"id\",\"label\":\"ID\",\"type\":\"integer\",\"sensitivity\":\"internal\"}]"),
            Json("[\"reporting\",\"workflow\"]"));
        Assert.NotEmpty(result.ResolvedRelations);
    }

    private static void BlockedSql(
        DatabaseConnectionConfig config,
        string sql,
        IReadOnlyList<string> parameterNames,
        string code)
    {
        var parameters = parameterNames
            .Select(name => new { name, type = "integer", required = true })
            .ToArray();
        var error = Assert.Throws<DatabaseValidationException>(() =>
            DatabaseQueryPolicy.Validate(
                SqlFor(config.Engine, sql),
                config,
                Json(JsonSerializer.Serialize(parameters)),
                Json("[{\"name\":\"id\",\"label\":\"ID\",\"type\":\"integer\",\"sensitivity\":\"internal\"}]"),
                Json("[\"reporting\",\"workflow\"]")));
        Assert.True(
            error.Code == code,
            $"Expected {code}, got {error.Code} for SQL '{sql}': {error.Message}");
    }

    private static Task<INetworkQueryResult> Result(string[] names, object?[][] rows) =>
        Task.FromResult<INetworkQueryResult>(new FakeNetworkResult(names, rows));

    private sealed class FakeNetworkFactory : INetworkSessionSourceFactory
    {
        public List<(DatabaseAdapterConnection Connection, string Secret, FakeNetworkSource Source)> Created { get; } = [];

        public Func<FakeNetworkSession, string, IReadOnlyList<NetworkParameter>, Task<INetworkQueryResult>> Handler
        {
            get;
            set;
        } = Default;

        public INetworkSessionSource Create(DatabaseAdapterConnection connection, string secret)
        {
            var source = new FakeNetworkSource(connection, secret, this);
            Created.Add((connection, secret, source));
            return source;
        }

        public static Task<INetworkQueryResult> Default(
            FakeNetworkSession session,
            string sql,
            IReadOnlyList<NetworkParameter> parameters)
        {
            _ = parameters;
            if (sql.Equals("SELECT 1", StringComparison.Ordinal))
            {
                return Result(["value"], [[1]]);
            }

            if (sql.Contains("pg_attribute", StringComparison.Ordinal)
                || sql.Contains("sys.columns", StringComparison.Ordinal))
            {
                return Result(
                    ["name", "type", "nullable"],
                    [["id", "integer", false], ["name", "text", false]]);
            }

            if (sql.Contains("relkind", StringComparison.Ordinal))
            {
                return Result(["kind"], [["r"]]);
            }

            if (sql.Contains("SELECT o.type", StringComparison.Ordinal))
            {
                return Result(["type"], [["U"]]);
            }

            return Result(["id", "name"], [[1L, "one"], [2L, "two"], [3L, "three"]]);
        }
    }

    private sealed class FakeNetworkSource : INetworkSessionSource
    {
        private readonly DatabaseAdapterConnection _connection;
        private readonly string _secret;
        private readonly FakeNetworkFactory _factory;

        public FakeNetworkSource(
            DatabaseAdapterConnection connection,
            string secret,
            FakeNetworkFactory factory)
        {
            _connection = connection;
            _secret = secret;
            _factory = factory;
        }

        public int OpenCount { get; private set; }

        public bool Disposed { get; private set; }

        public List<FakeNetworkSession> Sessions { get; } = [];

        public Task<INetworkQuerySession> OpenSessionAsync(
            int openTimeoutSeconds,
            CancellationToken cancellationToken)
        {
            _ = openTimeoutSeconds;
            cancellationToken.ThrowIfCancellationRequested();
            OpenCount++;
            var session = new FakeNetworkSession(_connection, _secret, _factory.Handler);
            Sessions.Add(session);
            return Task.FromResult<INetworkQuerySession>(session);
        }

        public void Dispose() => Disposed = true;

        public override string ToString() => $"{_connection.Config.Engine}:{_secret}";
    }

    private sealed class FakeNetworkSession : INetworkQuerySession
    {
        private readonly Func<FakeNetworkSession, string, IReadOnlyList<NetworkParameter>, Task<INetworkQueryResult>> _handler;

        public FakeNetworkSession(
            DatabaseAdapterConnection connection,
            string secret,
            Func<FakeNetworkSession, string, IReadOnlyList<NetworkParameter>, Task<INetworkQueryResult>> handler)
        {
            Connection = connection;
            Secret = secret;
            _handler = handler;
        }

        public DatabaseAdapterConnection Connection { get; }

        public string Secret { get; }

        public List<(string Sql, IReadOnlyList<NetworkParameter> Parameters, int TimeoutSeconds)> Calls { get; } = [];

        public bool Disposed { get; private set; }

        public async Task<INetworkQueryResult> QueryAsync(
            string sql,
            IReadOnlyList<NetworkParameter> parameters,
            int timeoutSeconds,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Calls.Add((sql, parameters.ToArray(), timeoutSeconds));
            var task = _handler(this, sql, parameters);
            var cancelled = new TaskCompletionSource<bool>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            using var registration = cancellationToken.Register(
                () => cancelled.TrySetResult(true));
            var completed = await Task.WhenAny(task, cancelled.Task).ConfigureAwait(false);
            if (completed == cancelled.Task)
            {
                throw new OperationCanceledException(cancellationToken);
            }

            return await task.ConfigureAwait(false);
        }

        public ValueTask DisposeAsync()
        {
            Disposed = true;
            return ValueTask.CompletedTask;
        }
    }

    private sealed class FakeNetworkResult : INetworkQueryResult
    {
        private readonly string[] _names;
        private readonly object?[][] _rows;
        private int _index = -1;

        public FakeNetworkResult(string[] names, object?[][] rows)
        {
            _names = names;
            _rows = rows;
        }

        public int FieldCount => _names.Length;

        public string GetName(int index) => _names[index];

        public bool IsDBNull(int index) => _rows[_index][index] is null or DBNull;

        public object? GetValue(int index) => _rows[_index][index];

        public ValueTask<bool> ReadAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _index++;
            return new ValueTask<bool>(_index < _rows.Length);
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class FakeVault : IDatabaseSecretVault
    {
        public FakeVault(string secret)
        {
            Secret = secret;
        }

        public string Secret { get; set; }

        public Func<CancellationToken, Task<string?>>? ResolveHandler { get; set; }

        public Task<DatabaseVaultStatus> GetStatusAsync(
            string organizationId,
            string connectionId,
            CancellationToken cancellationToken) =>
            Task.FromResult(new DatabaseVaultStatus(true, false, false, null));

        public Task<DatabaseVaultStatus> SetAsync(
            string organizationId,
            string connectionId,
            string secret,
            CancellationToken cancellationToken) =>
            Task.FromResult(new DatabaseVaultStatus(true, false, false, null));

        public Task<DatabaseVaultStatus> RemoveAsync(
            string organizationId,
            string connectionId,
            CancellationToken cancellationToken) =>
            Task.FromResult(new DatabaseVaultStatus(false, true, false, null));

        public Task<string?> ResolveAsync(
            string organizationId,
            string connectionId,
            CancellationToken cancellationToken) =>
            ResolveHandler?.Invoke(cancellationToken) ?? Task.FromResult<string?>(Secret);
    }

    private sealed class HostFixture : IDisposable
    {
        public HostFixture(string engine)
        {
            Root = Path.Combine(
                Path.GetTempPath(),
                "cronusflow-databases-network-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Root);
            Store = PersistenceTestSupport.CreateDatabasesStore(Path.Combine(Root, "databases.db"));
            Projects = new ProjectStore(Path.Combine(Root, "runs.db"));
            var security = new SecurityStore(Path.Combine(Root, "app.db"));
            Rbac = new RbacService(security, Projects);
            Audit = new AuditTrail(
                new AuditService(new AuditStore(Path.Combine(Root, "audit.db"))));
            Factory = new FakeNetworkFactory();
            var policy = new DatabaseHostPolicy(
                [],
                [
                    new DatabaseNetworkTarget(
                        engine,
                        "db.example.com",
                        Port(engine),
                        ["1.1.1.1", "8.8.8.8"],
                        AllowPrivateNetwork: false,
                        []),
                ]);
            var egress = new DatabaseEgressPolicy(
                policy,
                (_, _) => Task.FromResult<IReadOnlyList<IPAddress>>(Answers));
            Vault = new FakeVault("vault-secret");
            Service = new DatabaseQueryService(
                Store,
                Rbac,
                new DatabasePathPolicy(policy),
                egress,
                Vault,
                Audit,
                [
                    engine == DatabaseEngines.PostgreSql
                        ? new PostgresqlDatabaseAdapter(Factory)
                        : new SqlServerDatabaseAdapter(Factory),
                ]);
            var config = DatabaseConnectionConfig.FromJson(
                Json(JsonSerializer.Serialize(new
                {
                    host = "db.example.com",
                    port = Port(engine),
                    database = "analytics",
                    username = "reader",
                    tlsServerName = "db.example.com",
                    allowedSchemas = new[] { engine == DatabaseEngines.SqlServer ? "dbo" : "public" },
                    allowedRelations = new[] { Relation(engine) },
                })),
                engine);
            ConnectionId = "dbc_network";
            Store.CreateConnection(new DatabaseConnectionRecord(
                Org,
                ConnectionId,
                "Network analytics",
                engine,
                DatabaseConnectionStatuses.Active,
                config.CanonicalJson,
                DatabaseSecretReferences.For(Org, ConnectionId),
                1,
                null,
                Now,
                Now,
                null));
        }

        public string Org => OrganizationIds.LocalOrganization;

        public RbacPrincipal Owner => new(RbacPrincipal.UserType, UserIds.LocalOwner);

        public string Root { get; }

        public string ConnectionId { get; }

        public DatabasesStore Store { get; }

        public ProjectStore Projects { get; }

        public RbacService Rbac { get; }

        public AuditTrail Audit { get; }

        public FakeNetworkFactory Factory { get; }

        public FakeVault Vault { get; }

        public DatabaseQueryService Service { get; }

        public IReadOnlyList<IPAddress> Answers { get; set; } =
            [IPAddress.Parse("1.1.1.1"), IPAddress.Parse("8.8.8.8")];

        public string CreatePublishedQuery(
            string connectionId,
            string queryId,
            string sql,
            object[] columns,
            object[]? parameters = null)
        {
            var draft = new DatabaseQueryVersionDraft(
                sql,
                JsonSerializer.Serialize(parameters ?? []),
                JsonSerializer.Serialize(columns),
                "[\"reporting\",\"workflow\"]",
                100,
                1000,
                10);
            var query = Store.CreateQueryWithDraft(
                new DatabaseSavedQueryRecord(
                    Org,
                    queryId,
                    queryId,
                    connectionId,
                    DatabaseQueryStatuses.Draft,
                    null,
                    null,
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

        public Task<DatabaseQueryResult> Preview(string queryId, object? parameters = null)
        {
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
                    null,
                    ConnectionId,
                    queryId,
                    1,
                    DatabaseQueryExecutionUses.Test,
                    Owner,
                    parameterElement,
                    null,
                    null,
                    null,
                    "test-network"));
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
