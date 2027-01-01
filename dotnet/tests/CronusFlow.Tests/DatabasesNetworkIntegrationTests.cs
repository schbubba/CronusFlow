using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.RegularExpressions;
using CronusFlow.Databases;

namespace CronusFlow.Tests;

/// <summary>
/// Opt-in local PostgreSQL and SQL Server checks. They are skipped unless the
/// documented CRONUSFLOW_TEST_* variables are set. Passing these locally is
/// required adapter verification; live external acceptance remains separate.
/// </summary>
[Collection("DatabasesNetworkSequential")]
public sealed class DatabasesNetworkIntegrationTests
{
    [PostgresLocalFact]
    public async Task Postgres_local_server_verifies_discovers_executes_and_rejects_bad_credentials()
    {
        var settings = LocalDatabaseSettings.FromEnvironment(
            "CRONUSFLOW_TEST_POSTGRES",
            defaultPort: 5432,
            defaultSchema: "public")!;
        var connection = await BuildConnectionAsync(DatabaseEngines.PostgreSql, settings);
        using var adapter = new PostgresqlDatabaseAdapter();
        await RunReadOnlySmokeAsync(adapter, connection, settings);

        using var wrong = new PostgresqlDatabaseAdapter();
        var error = await Assert.ThrowsAsync<DatabaseException>(() =>
            wrong.VerifyAsync(connection, settings.Password + "-wrong"));
        Assert.Equal(DatabaseErrorCodes.AuthenticationFailed, error.Code);

        var badTls = await BuildConnectionAsync(
            DatabaseEngines.PostgreSql,
            settings,
            tlsServerName: "wrong-" + settings.TlsServerName);
        using var tlsAdapter = new PostgresqlDatabaseAdapter();
        var tlsError = await Assert.ThrowsAsync<DatabaseException>(() =>
            tlsAdapter.VerifyAsync(badTls, settings.Password));
        Assert.Equal(DatabaseErrorCodes.TlsRequired, tlsError.Code);
    }

    [SqlServerLocalFact]
    public async Task Sqlserver_local_server_verifies_discovers_executes_and_rejects_bad_credentials()
    {
        var settings = LocalDatabaseSettings.FromEnvironment(
            "CRONUSFLOW_TEST_SQLSERVER",
            defaultPort: 1433,
            defaultSchema: "dbo")!;
        var connection = await BuildConnectionAsync(DatabaseEngines.SqlServer, settings);
        using var adapter = new SqlServerDatabaseAdapter();
        await RunReadOnlySmokeAsync(adapter, connection, settings);

        using var wrong = new SqlServerDatabaseAdapter();
        var error = await Assert.ThrowsAsync<DatabaseException>(() =>
            wrong.VerifyAsync(connection, settings.Password + "-wrong"));
        Assert.Equal(DatabaseErrorCodes.AuthenticationFailed, error.Code);

        var badTls = await BuildConnectionAsync(
            DatabaseEngines.SqlServer,
            settings,
            tlsServerName: "wrong-" + settings.TlsServerName);
        using var tlsAdapter = new SqlServerDatabaseAdapter();
        var tlsError = await Assert.ThrowsAsync<DatabaseException>(() =>
            tlsAdapter.VerifyAsync(badTls, settings.Password));
        Assert.Equal(DatabaseErrorCodes.TlsRequired, tlsError.Code);
    }

    private static async Task RunReadOnlySmokeAsync(
        IDatabaseAdapter adapter,
        DatabaseAdapterConnection connection,
        LocalDatabaseSettings settings)
    {
        var verification = await adapter.VerifyAsync(connection, settings.Password);
        Assert.Equal(DatabaseAdapterVerifyOutcomes.Verified, verification.Outcome);
        var discovered = await adapter.DiscoverSchemaAsync(connection, settings.Password);
        Assert.False(discovered.Truncated);
        var relation = Assert.Single(
            discovered.Relations,
            item => string.Equals(
                item.Name,
                settings.Relation.ToLowerInvariant(),
                StringComparison.Ordinal));
        Assert.NotEmpty(relation.Columns);
        var column = relation.Columns
            .Select(item => item.Name)
            .FirstOrDefault(name => Regex.IsMatch(name, "^[a-z_][a-z0-9_]{0,63}$"))
            ?? throw new Xunit.Sdk.XunitException(
                "The integration relation needs at least one lower-case identifier column.");
        var result = await adapter.ExecuteAsync(
            new DatabaseAdapterExecutionRequest(
                connection,
                $"SELECT {column} FROM {relation.Name}",
                [new DatabaseColumnDefinition(column, column, "text", "internal", 20000)],
                new Dictionary<string, object?>(),
                RowLimit: 1,
                MaxBytes: 256 * 1024,
                TimeoutSeconds: 5),
            settings.Password);
        Assert.True(result.Rows.Count <= 1);

        var parameterized = await adapter.ExecuteAsync(
            new DatabaseAdapterExecutionRequest(
                connection,
                $"SELECT {column} FROM {relation.Name} WHERE 1 = :one",
                [new DatabaseColumnDefinition(column, column, "text", "internal", 20000)],
                new Dictionary<string, object?> { ["one"] = 1 },
                RowLimit: 1,
                MaxBytes: 256 * 1024,
                TimeoutSeconds: 5),
            settings.Password);
        Assert.True(parameterized.Rows.Count <= 1);
        await AssertWriteRejectedAsync(adapter.Engine, connection, relation.Name, settings);
    }

    private static async Task AssertWriteRejectedAsync(
        string engine,
        DatabaseAdapterConnection connection,
        string relationName,
        LocalDatabaseSettings settings)
    {
        var parts = relationName.Split('.', 2);
        Assert.Equal(2, parts.Length);
        if (engine == DatabaseEngines.PostgreSql)
        {
            var builder = NpgsqlSessionSource.BuildConnectionString(connection, settings.Password);
            var dataSourceBuilder = new Npgsql.NpgsqlDataSourceBuilder(builder.ConnectionString);
            dataSourceBuilder.UseSslClientAuthenticationOptionsCallback(
                NpgsqlSessionSource.TlsOptionsCallback(connection.PinnedTarget!.TlsServerName));
            using var dataSource = dataSourceBuilder.Build();
            await using var raw = await dataSource.OpenConnectionAsync();
            using var command = new Npgsql.NpgsqlCommand(
                $"DELETE FROM \"{parts[0].Replace("\"", "\"\"", StringComparison.Ordinal)}\".\"{parts[1].Replace("\"", "\"\"", StringComparison.Ordinal)}\" WHERE 1 = 0",
                raw);
            await Assert.ThrowsAnyAsync<Npgsql.PostgresException>(() => command.ExecuteNonQueryAsync());
        }
        else
        {
            var builder = SqlServerSessionSource.BuildConnectionString(connection, settings.Password);
            await using var raw = new Microsoft.Data.SqlClient.SqlConnection(builder.ConnectionString);
            await raw.OpenAsync();
            using var command = new Microsoft.Data.SqlClient.SqlCommand(
                $"DELETE FROM [{parts[0].Replace("]", "]]", StringComparison.Ordinal)}].[{parts[1].Replace("]", "]]", StringComparison.Ordinal)}] WHERE 1 = 0",
                raw);
            await Assert.ThrowsAnyAsync<Microsoft.Data.SqlClient.SqlException>(() => command.ExecuteNonQueryAsync());
        }
    }

    private static async Task<DatabaseAdapterConnection> BuildConnectionAsync(
        string engine,
        LocalDatabaseSettings settings,
        string? tlsServerName = null)
    {
        IReadOnlyList<IPAddress> addresses;
        if (IPAddress.TryParse(settings.Host.Trim('[', ']'), out var literal))
        {
            addresses = [literal];
        }
        else
        {
            addresses = await Dns.GetHostAddressesAsync(settings.Host);
        }

        Assert.NotEmpty(addresses);
        var pinned = addresses
            .OrderBy(address => address.AddressFamily == AddressFamily.InterNetwork ? 0 : 1)
            .First();
        var effectiveTlsServerName = tlsServerName ?? settings.TlsServerName;
        var config = DatabaseConnectionConfig.FromJson(
            JsonSerializer.SerializeToElement(new
            {
                host = settings.Host,
                port = settings.Port,
                database = settings.Database,
                username = settings.Username,
                tlsServerName = effectiveTlsServerName,
                allowedSchemas = new[] { settings.Schema },
                allowedRelations = new[] { settings.Relation },
            }),
            engine);

        return new DatabaseAdapterConnection(
            config,
            null,
            new DatabaseAdapterPinnedTarget(
                pinned.ToString(),
                settings.Port,
                effectiveTlsServerName),
            "org_local",
            "dbc_integration",
            1);
    }

    private sealed record LocalDatabaseSettings(
        string Host,
        int Port,
        string Database,
        string Username,
        string Password,
        string TlsServerName,
        string Schema,
        string Relation)
    {
        public static LocalDatabaseSettings? FromEnvironment(
            string prefix,
            int defaultPort,
            string defaultSchema)
        {
            var host = Environment.GetEnvironmentVariable(prefix + "_HOST");
            var database = Environment.GetEnvironmentVariable(prefix + "_DATABASE");
            var username = Environment.GetEnvironmentVariable(prefix + "_USERNAME");
            var password = Environment.GetEnvironmentVariable(prefix + "_PASSWORD");
            if (string.IsNullOrWhiteSpace(host)
                || string.IsNullOrWhiteSpace(database)
                || string.IsNullOrWhiteSpace(username)
                || string.IsNullOrEmpty(password))
            {
                return null;
            }

            var portText = Environment.GetEnvironmentVariable(prefix + "_PORT");
            var port = int.TryParse(portText, out var parsedPort) ? parsedPort : defaultPort;
            var schema = Environment.GetEnvironmentVariable(prefix + "_ALLOWED_SCHEMA");
            schema = string.IsNullOrWhiteSpace(schema) ? defaultSchema : schema.Trim().ToLowerInvariant();
            var relation = Environment.GetEnvironmentVariable(prefix + "_ALLOWED_RELATION");
            relation = string.IsNullOrWhiteSpace(relation)
                ? $"{schema}.items"
                : relation.Trim().ToLowerInvariant();
            var tlsServerName = Environment.GetEnvironmentVariable(prefix + "_TLS_SERVER_NAME");
            if (string.IsNullOrWhiteSpace(tlsServerName))
            {
                tlsServerName = IPAddress.TryParse(host.Trim('[', ']'), out _)
                    ? "localhost"
                    : host.ToLowerInvariant();
            }

            return new LocalDatabaseSettings(
                host.Trim(),
                port,
                database.Trim(),
                username.Trim(),
                password,
                tlsServerName.Trim().ToLowerInvariant(),
                schema,
                relation);
        }
    }

    private sealed class PostgresLocalFactAttribute : FactAttribute
    {
        public PostgresLocalFactAttribute()
        {
            if (LocalDatabaseSettings.FromEnvironment(
                    "CRONUSFLOW_TEST_POSTGRES",
                    defaultPort: 5432,
                    defaultSchema: "public") is null)
            {
                Skip = "Set CRONUSFLOW_TEST_POSTGRES_HOST, _DATABASE, _USERNAME and _PASSWORD to run the local PostgreSQL check.";
            }
        }
    }

    private sealed class SqlServerLocalFactAttribute : FactAttribute
    {
        public SqlServerLocalFactAttribute()
        {
            if (LocalDatabaseSettings.FromEnvironment(
                    "CRONUSFLOW_TEST_SQLSERVER",
                    defaultPort: 1433,
                    defaultSchema: "dbo") is null)
            {
                Skip = "Set CRONUSFLOW_TEST_SQLSERVER_HOST, _DATABASE, _USERNAME and _PASSWORD to run the local SQL Server check.";
            }
        }
    }
}
