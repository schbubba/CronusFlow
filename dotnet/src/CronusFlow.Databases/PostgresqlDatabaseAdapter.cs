using System.Diagnostics;
using System.Globalization;
using System.Net.Security;
using System.Security.Authentication;
using System.Text;
using Npgsql;

namespace CronusFlow.Databases;

/// <summary>
/// Optional read-only PostgreSQL adapter. Connections use the pinned destination
/// address with <c>VerifyFull</c> TLS hostname validation, a read-only session and
/// transaction, and PostgreSQL-parser SQL validation.
/// </summary>
public sealed class PostgresqlDatabaseAdapter : IDatabaseAdapter, IDatabaseAdapterPoolControl, IDisposable
{
    private const string RelationKindSql = """
        SELECT c.relkind::text
        FROM pg_catalog.pg_class c
        JOIN pg_catalog.pg_namespace n ON n.oid = c.relnamespace
        WHERE n.nspname = @schema AND c.relname = @relation
        """;

    private const string ColumnsSql = """
        SELECT a.attname, pg_catalog.format_type(a.atttypid, a.atttypmod), NOT a.attnotnull
        FROM pg_catalog.pg_class c
        JOIN pg_catalog.pg_namespace n ON n.oid = c.relnamespace
        JOIN pg_catalog.pg_attribute a ON a.attrelid = c.oid
        WHERE n.nspname = @schema AND c.relname = @relation
          AND c.relkind IN ('r', 'p')
          AND a.attnum > 0 AND NOT a.attisdropped
        ORDER BY a.attnum
        """;

    private readonly NetworkDatabaseAdapterRunner _runner;

    public PostgresqlDatabaseAdapter()
        : this(new NpgsqlSessionSourceFactory(), TimeProvider.System)
    {
    }

    internal PostgresqlDatabaseAdapter(
        INetworkSessionSourceFactory sourceFactory,
        TimeProvider? timeProvider = null)
    {
        _runner = new NetworkDatabaseAdapterRunner(Engine, sourceFactory, timeProvider);
    }

    public string Engine => DatabaseEngines.PostgreSql;

    public void ValidateConfiguration(DatabaseConnectionConfig config) =>
        _runner.ValidateConfiguration(config);

    public Task<DatabaseQueryValidationResult> ValidateQueryAsync(
        DatabaseQueryVersionRecord queryVersion,
        DatabaseConnectionConfig connectionConfig,
        CancellationToken cancellationToken = default) =>
        _runner.ValidateQueryAsync(queryVersion, connectionConfig, cancellationToken);

    public Task<DatabaseAdapterVerification> VerifyAsync(
        DatabaseAdapterConnection connection,
        string? secret,
        CancellationToken cancellationToken = default) =>
        _runner.VerifyAsync(connection, secret, cancellationToken);

    public Task<DatabaseSchemaDiscovery> DiscoverSchemaAsync(
        DatabaseAdapterConnection connection,
        string? secret,
        CancellationToken cancellationToken = default) =>
        _runner.DiscoverSchemaAsync(connection, secret, ColumnsSql, cancellationToken);

    public Task<DatabaseAdapterExecutionResult> ExecuteAsync(
        DatabaseAdapterExecutionRequest request,
        string? secret,
        CancellationToken cancellationToken = default) =>
        _runner.ExecuteAsync(request, secret, EnsureOrdinaryTablesAsync, cancellationToken);

    public void DisposePools(string organizationId, string connectionId) =>
        _runner.DisposePools(organizationId, connectionId);

    public void DisposePoolsForOrganization(string organizationId) =>
        _runner.DisposePoolsForOrganization(organizationId);

    public void Dispose() => _runner.Dispose();

    private static async Task EnsureOrdinaryTablesAsync(
        INetworkQuerySession session,
        IReadOnlyList<string> relations,
        int timeoutSeconds,
        CancellationToken cancellationToken)
    {
        foreach (var relation in relations)
        {
            var (schema, relationName) = NetworkDatabaseAdapterRunner.SplitRelation(relation);
            await using var reader = await session
                .QueryAsync(
                    RelationKindSql,
                    [
                        new NetworkParameter("schema", schema),
                        new NetworkParameter("relation", relationName),
                    ],
                    timeoutSeconds,
                    cancellationToken)
                .ConfigureAwait(false);
            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
                || reader.IsDBNull(0))
            {
                throw new DatabaseException(
                    400,
                    DatabaseErrorCodes.QueryUnresolved,
                    "The database relation could not be resolved.");
            }

            var kind = Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture);
            if (kind is not ("r" or "p"))
            {
                throw new DatabaseException(
                    400,
                    DatabaseErrorCodes.QueryUnresolved,
                    "Views and non-table relations cannot be queried.");
            }
        }
    }

}

internal sealed class NpgsqlSessionSourceFactory : INetworkSessionSourceFactory
{
    public INetworkSessionSource Create(DatabaseAdapterConnection connection, string secret) =>
        new NpgsqlSessionSource(connection, secret);
}

internal sealed class NpgsqlSessionSource : INetworkSessionSource
{
    private readonly NpgsqlDataSource _dataSource;

    public NpgsqlSessionSource(DatabaseAdapterConnection connection, string secret)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var target = NetworkAdapterSupport.RequirePinnedTarget(connection);
        var builder = BuildConnectionString(connection, secret);
        var dataSourceBuilder = new NpgsqlDataSourceBuilder(builder.ConnectionString);
        dataSourceBuilder.UseSslClientAuthenticationOptionsCallback(
            TlsOptionsCallback(target.TlsServerName));
        _dataSource = dataSourceBuilder.Build();
    }

    internal static NpgsqlConnectionStringBuilder BuildConnectionString(
        DatabaseAdapterConnection connection,
        string secret)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var config = connection.Config;
        var target = NetworkAdapterSupport.RequirePinnedTarget(connection);
        return new NpgsqlConnectionStringBuilder
        {
            Host = target.PinnedAddress,
            Port = target.Port,
            Database = config.Database,
            Username = config.Username,
            Password = secret,
            SslMode = SslMode.VerifyFull,
            Timeout = DatabaseLimits.ConnectionOpenTimeoutSeconds,
            CommandTimeout = DatabaseLimits.MaxTimeoutSeconds,
            MaxPoolSize = 5,
            MinPoolSize = 0,
            ConnectionIdleLifetime = 300,
            ConnectionPruningInterval = 30,
            Pooling = true,
            Options = "-c default_transaction_read_only=on -c search_path=pg_catalog",
            ApplicationName = $"CronusFlow-Databases-{NetworkAdapterSupport.PoolIdentityHash(connection)[..24]}",
        };
    }

    internal static Action<SslClientAuthenticationOptions> TlsOptionsCallback(string tlsServerName) =>
        options => options.TargetHost = tlsServerName;

    public async Task<INetworkQuerySession> OpenSessionAsync(
        int openTimeoutSeconds,
        CancellationToken cancellationToken)
    {
        var connection = _dataSource.CreateConnection();
        try
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            await using (var readOnly = new NpgsqlCommand(
                             "SET SESSION CHARACTERISTICS AS TRANSACTION READ ONLY",
                             connection)
                         {
                             CommandTimeout = openTimeoutSeconds,
                         })
            {
                await readOnly.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await using (var begin = new NpgsqlCommand("BEGIN TRANSACTION READ ONLY", connection)
                         {
                             CommandTimeout = openTimeoutSeconds,
                         })
            {
                await begin.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            return new NpgsqlSession(connection);
        }
        catch (Exception exception)
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw MapDriverException(exception, connectionPhase: true, cancellationToken);
        }
    }

    public void Dispose() => _dataSource.Dispose();

    internal static Exception MapDriverException(
        Exception exception,
        bool connectionPhase,
        CancellationToken cancellationToken)
    {
        if (exception is OperationCanceledException)
        {
            return cancellationToken.IsCancellationRequested
                ? new OperationCanceledException(cancellationToken)
                : new NetworkDriverException(NetworkDriverErrorKind.Timeout);
        }

        if (exception is NetworkDriverException)
        {
            return exception;
        }

        if (exception is TimeoutException)
        {
            return new NetworkDriverException(NetworkDriverErrorKind.Timeout);
        }

        if (exception is PostgresException postgres)
        {
            return new NetworkDriverException(MapSqlState(postgres.SqlState, connectionPhase));
        }

        if (exception is NpgsqlException npgsql)
        {
            if (HasInner<TimeoutException>(npgsql))
            {
                return new NetworkDriverException(NetworkDriverErrorKind.Timeout);
            }

            if (HasInner<AuthenticationException>(npgsql) || HasInner<AuthenticationException>(exception))
            {
                return new NetworkDriverException(NetworkDriverErrorKind.TlsFailed);
            }

            if (npgsql.IsTransient)
            {
                return new NetworkDriverException(NetworkDriverErrorKind.ConnectionFailed);
            }

            return new NetworkDriverException(
                connectionPhase
                    ? NetworkDriverErrorKind.ConnectionFailed
                    : NetworkDriverErrorKind.QueryInvalid);
        }

        if (exception is AuthenticationException)
        {
            return new NetworkDriverException(NetworkDriverErrorKind.TlsFailed);
        }

        return new NetworkDriverException(
            connectionPhase
                ? NetworkDriverErrorKind.ConnectionFailed
                : NetworkDriverErrorKind.QueryInvalid);
    }

    private static NetworkDriverErrorKind MapSqlState(string? state, bool connectionPhase)
    {
        if (string.IsNullOrEmpty(state))
        {
            return connectionPhase
                ? NetworkDriverErrorKind.ConnectionFailed
                : NetworkDriverErrorKind.QueryInvalid;
        }

        if (state is "28P01" or "28000")
        {
            return NetworkDriverErrorKind.AuthenticationFailed;
        }

        if (state == "42501")
        {
            return NetworkDriverErrorKind.PermissionDenied;
        }

        if (state == "25006")
        {
            return NetworkDriverErrorKind.ReadOnlyRejected;
        }

        if (state is "42P01" or "3F000")
        {
            return NetworkDriverErrorKind.NotFound;
        }

        if (state == "57014")
        {
            return NetworkDriverErrorKind.Timeout;
        }

        if (state == "53300")
        {
            return NetworkDriverErrorKind.Busy;
        }

        if (state.StartsWith("08", StringComparison.Ordinal))
        {
            return NetworkDriverErrorKind.ConnectionFailed;
        }

        if (state.StartsWith("42", StringComparison.Ordinal)
            || state.StartsWith("22", StringComparison.Ordinal)
            || state.StartsWith("25", StringComparison.Ordinal))
        {
            return NetworkDriverErrorKind.QueryInvalid;
        }

        return connectionPhase
            ? NetworkDriverErrorKind.ConnectionFailed
            : NetworkDriverErrorKind.QueryInvalid;
    }

    private static bool HasInner<T>(Exception exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current is T)
            {
                return true;
            }
        }

        return false;
    }
}

internal sealed class NpgsqlSession : INetworkQuerySession
{
    private readonly NpgsqlConnection _connection;

    public NpgsqlSession(NpgsqlConnection connection)
    {
        _connection = connection;
    }

    public async Task<INetworkQueryResult> QueryAsync(
        string sql,
        IReadOnlyList<NetworkParameter> parameters,
        int timeoutSeconds,
        CancellationToken cancellationToken)
    {
        NpgsqlCommand? command = null;
        try
        {
            await SetLocalTimeoutAsync("statement_timeout", timeoutSeconds, cancellationToken)
                .ConfigureAwait(false);
            await SetLocalTimeoutAsync("lock_timeout", timeoutSeconds, cancellationToken)
                .ConfigureAwait(false);
            command = new NpgsqlCommand(sql, _connection)
            {
                CommandTimeout = timeoutSeconds,
            };
            foreach (var parameter in parameters)
            {
                command.Parameters.Add(new NpgsqlParameter(parameter.Name, parameter.Value ?? DBNull.Value));
            }

            var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            return new NpgsqlQueryResult(reader, command);
        }
        catch (Exception exception)
        {
            command?.Dispose();
            throw NpgsqlSessionSource.MapDriverException(exception, connectionPhase: false, cancellationToken);
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _connection.DisposeAsync().ConfigureAwait(false);
    }

    private async Task SetLocalTimeoutAsync(
        string setting,
        int timeoutSeconds,
        CancellationToken cancellationToken)
    {
        var milliseconds = (timeoutSeconds * 1000).ToString(CultureInfo.InvariantCulture);
        await using var command = new NpgsqlCommand(
            $"SET LOCAL {setting} = {milliseconds}",
            _connection)
        {
            CommandTimeout = timeoutSeconds,
        };
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}

internal sealed class NpgsqlQueryResult : INetworkQueryResult
{
    private readonly NpgsqlDataReader _reader;
    private readonly NpgsqlCommand _command;

    public NpgsqlQueryResult(NpgsqlDataReader reader, NpgsqlCommand command)
    {
        _reader = reader;
        _command = command;
    }

    public int FieldCount => _reader.FieldCount;

    public string GetName(int index) => _reader.GetName(index);

    public bool IsDBNull(int index)
    {
        try
        {
            return _reader.IsDBNull(index);
        }
        catch (Exception exception)
        {
            throw NpgsqlSessionSource.MapDriverException(
                exception, connectionPhase: false, CancellationToken.None);
        }
    }

    public object? GetValue(int index)
    {
        try
        {
            return _reader.GetValue(index);
        }
        catch (Exception exception)
        {
            throw NpgsqlSessionSource.MapDriverException(
                exception, connectionPhase: false, CancellationToken.None);
        }
    }

    public async ValueTask<bool> ReadAsync(CancellationToken cancellationToken)
    {
        try
        {
            return await _reader.ReadAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            throw NpgsqlSessionSource.MapDriverException(
                exception, connectionPhase: false, cancellationToken);
        }
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            await _reader.DisposeAsync().ConfigureAwait(false);
        }
        finally
        {
            _command.Dispose();
        }
    }
}
