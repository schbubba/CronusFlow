using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Security.Authentication;
using System.Text;
using Microsoft.Data.SqlClient;

namespace CronusFlow.Databases;

/// <summary>
/// Optional read-only SQL Server adapter. Connections use the pinned destination
/// address with mandatory TLS hostname validation, <c>ApplicationIntent=ReadOnly</c>,
/// and T-SQL ScriptDom validation. The configured login must be read-only.
/// </summary>
public sealed class SqlServerDatabaseAdapter : IDatabaseAdapter, IDatabaseAdapterPoolControl, IDisposable
{
    private const string RelationTypeSql = """
        SELECT o.type
        FROM sys.objects AS o
        JOIN sys.schemas AS s ON s.schema_id = o.schema_id
        WHERE s.name = @schema AND o.name = @relation
        """;

    private const string ColumnsSql = """
        SELECT c.name, TYPE_NAME(c.user_type_id), c.is_nullable
        FROM sys.columns AS c
        JOIN sys.objects AS o ON o.object_id = c.object_id
        JOIN sys.schemas AS s ON s.schema_id = o.schema_id
        WHERE s.name = @schema AND o.name = @relation AND o.type = 'U'
        ORDER BY c.column_id
        """;

    private readonly NetworkDatabaseAdapterRunner _runner;

    public SqlServerDatabaseAdapter()
        : this(new SqlServerSessionSourceFactory(), TimeProvider.System)
    {
    }

    internal SqlServerDatabaseAdapter(
        INetworkSessionSourceFactory sourceFactory,
        TimeProvider? timeProvider = null)
    {
        _runner = new NetworkDatabaseAdapterRunner(Engine, sourceFactory, timeProvider);
    }

    public string Engine => DatabaseEngines.SqlServer;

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
                    RelationTypeSql,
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

            var type = Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture)?.Trim();
            if (!string.Equals(type, "U", StringComparison.OrdinalIgnoreCase))
            {
                throw new DatabaseException(
                    400,
                    DatabaseErrorCodes.QueryUnresolved,
                    "Views and non-table relations cannot be queried.");
            }
        }
    }
}

internal sealed class SqlServerSessionSourceFactory : INetworkSessionSourceFactory
{
    public INetworkSessionSource Create(DatabaseAdapterConnection connection, string secret) =>
        new SqlServerSessionSource(connection, secret);
}

internal sealed class SqlServerSessionSource : INetworkSessionSource
{
    private readonly string _connectionString;

    public SqlServerSessionSource(DatabaseAdapterConnection connection, string secret)
    {
        ArgumentNullException.ThrowIfNull(connection);
        _connectionString = BuildConnectionString(connection, secret).ConnectionString;
    }

    internal static SqlConnectionStringBuilder BuildConnectionString(
        DatabaseAdapterConnection connection,
        string secret)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var config = connection.Config;
        var target = NetworkAdapterSupport.RequirePinnedTarget(connection);
        var address = target.PinnedAddress.Contains(':', StringComparison.Ordinal)
            ? $"[{target.PinnedAddress}]"
            : target.PinnedAddress;
        return new SqlConnectionStringBuilder
        {
            DataSource = $"tcp:{address},{target.Port.ToString(CultureInfo.InvariantCulture)}",
            InitialCatalog = config.Database,
            UserID = config.Username,
            Password = secret,
            Encrypt = SqlConnectionEncryptOption.Mandatory,
            TrustServerCertificate = false,
            HostNameInCertificate = target.TlsServerName,
            IntegratedSecurity = false,
            ApplicationIntent = ApplicationIntent.ReadOnly,
            ConnectTimeout = DatabaseLimits.ConnectionOpenTimeoutSeconds,
            MaxPoolSize = 5,
            LoadBalanceTimeout = 300,
            ConnectRetryCount = 0,
            MultipleActiveResultSets = false,
            PersistSecurityInfo = false,
            Pooling = true,
            ApplicationName = $"CronusFlow-Databases-{NetworkAdapterSupport.PoolIdentityHash(connection)[..24]}",
        };
    }

    public async Task<INetworkQuerySession> OpenSessionAsync(
        int openTimeoutSeconds,
        CancellationToken cancellationToken)
    {
        var connectionString = new SqlConnectionStringBuilder(_connectionString)
        {
            ConnectTimeout = openTimeoutSeconds,
        }.ConnectionString;
        var connection = new SqlConnection(connectionString);
        try
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            return new SqlServerSession(connection);
        }
        catch (Exception exception)
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw MapDriverException(exception, connectionPhase: true, cancellationToken);
        }
    }

    public void Dispose()
    {
        using var connection = CreateConnection();
        SqlConnection.ClearPool(connection);
    }

    internal SqlConnection CreateConnection() => new(_connectionString);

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

        if (exception is SqlException sql)
        {
            if (HasInner<TimeoutException>(sql))
            {
                return new NetworkDriverException(NetworkDriverErrorKind.Timeout);
            }

            if (IsTlsFailure(sql))
            {
                return new NetworkDriverException(NetworkDriverErrorKind.TlsFailed);
            }

            return new NetworkDriverException(MapSqlNumber(sql.Number, connectionPhase));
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

    private static NetworkDriverErrorKind MapSqlNumber(int number, bool connectionPhase) =>
        number switch
        {
            18456 or 18452 or 18470 or 18487 or 18488 => NetworkDriverErrorKind.AuthenticationFailed,
            229 or 230 => NetworkDriverErrorKind.PermissionDenied,
            3906 or 3908 => NetworkDriverErrorKind.ReadOnlyRejected,
            208 or 207 => NetworkDriverErrorKind.NotFound,
            -2 or 1222 => NetworkDriverErrorKind.Timeout,
            1205 or 10928 or 10929 or 40197 or 40501 or 40540 or 40549 or 40550
                or 40551 or 40552 or 40553 or 49918 or 49919 or 49920 => NetworkDriverErrorKind.Busy,
            4060 or 53 or 64 or 10053 or 10054 or 10060 => NetworkDriverErrorKind.ConnectionFailed,
            _ when connectionPhase => NetworkDriverErrorKind.ConnectionFailed,
            _ => NetworkDriverErrorKind.QueryInvalid,
        };

    private static bool IsTlsFailure(SqlException exception)
    {
        if (IsTlsErrorCode(exception.Number))
        {
            return true;
        }

        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current is AuthenticationException)
            {
                return true;
            }

            if (current is Win32Exception win32 && IsTlsErrorCode(win32.NativeErrorCode))
            {
                return true;
            }
        }

        return false;
    }

    internal static bool IsTlsErrorCode(int code)
    {
        var value = unchecked((uint)code);
        return (value >= 0x800B0100 && value <= 0x800B011F)
            || (value >= 0x80090300 && value <= 0x8009035F);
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

internal sealed class SqlServerSession : INetworkQuerySession
{
    private readonly SqlConnection _connection;

    public SqlServerSession(SqlConnection connection)
    {
        _connection = connection;
    }

    public async Task<INetworkQueryResult> QueryAsync(
        string sql,
        IReadOnlyList<NetworkParameter> parameters,
        int timeoutSeconds,
        CancellationToken cancellationToken)
    {
        SqlCommand? command = null;
        try
        {
            await using (var lockTimeout = new SqlCommand(
                             $"SET LOCK_TIMEOUT {(timeoutSeconds * 1000).ToString(CultureInfo.InvariantCulture)}",
                             _connection)
                         {
                             CommandTimeout = timeoutSeconds,
                         })
            {
                await lockTimeout.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            command = new SqlCommand(sql, _connection)
            {
                CommandTimeout = timeoutSeconds,
            };
            foreach (var parameter in parameters)
            {
                command.Parameters.Add(new SqlParameter(
                    "@" + parameter.Name,
                    parameter.Value ?? DBNull.Value));
            }

            var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            return new SqlServerQueryResult(reader, command);
        }
        catch (Exception exception)
        {
            command?.Dispose();
            throw SqlServerSessionSource.MapDriverException(exception, connectionPhase: false, cancellationToken);
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _connection.DisposeAsync().ConfigureAwait(false);
    }
}

internal sealed class SqlServerQueryResult : INetworkQueryResult
{
    private readonly SqlDataReader _reader;
    private readonly SqlCommand _command;

    public SqlServerQueryResult(SqlDataReader reader, SqlCommand command)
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
            throw SqlServerSessionSource.MapDriverException(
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
            throw SqlServerSessionSource.MapDriverException(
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
            throw SqlServerSessionSource.MapDriverException(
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
