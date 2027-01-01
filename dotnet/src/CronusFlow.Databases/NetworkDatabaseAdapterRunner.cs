using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace CronusFlow.Databases;

/// <summary>
/// Shared orchestration for the optional network adapters: validation, deadlines,
/// bounded schema discovery, execution, error mapping and pool lifecycle.
/// Driver-specific adapters supply only connection/session creation and the
/// engine catalog relation check.
/// </summary>
internal sealed class NetworkDatabaseAdapterRunner : IDisposable
{
    private readonly string _engine;
    private readonly NetworkAdapterPool _pool;

    public NetworkDatabaseAdapterRunner(
        string engine,
        INetworkSessionSourceFactory sourceFactory,
        TimeProvider? timeProvider = null)
    {
        _engine = engine;
        _pool = new NetworkAdapterPool(sourceFactory, timeProvider);
    }

    public void ValidateConfiguration(DatabaseConnectionConfig config) =>
        NetworkAdapterSupport.ValidateNetworkConfiguration(_engine, config);

    public Task<DatabaseQueryValidationResult> ValidateQueryAsync(
        DatabaseQueryVersionRecord queryVersion,
        DatabaseConnectionConfig connectionConfig,
        CancellationToken cancellationToken) =>
        NetworkAdapterSupport.ValidateQueryAsync(_engine, queryVersion, connectionConfig, cancellationToken);

    public async Task<DatabaseAdapterVerification> VerifyAsync(
        DatabaseAdapterConnection connection,
        string? secret,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ValidateConfiguration(connection.Config);
        NetworkAdapterSupport.RequirePinnedTarget(connection);
        RequireSecret(secret);
        var stopwatch = Stopwatch.StartNew();
        try
        {
            await NetworkAdapterSupport.WithDeadlineAsync(
                    async token =>
                    {
                        await using var lease = await _pool
                            .AcquireAsync(connection, secret!, token)
                            .ConfigureAwait(false);
                        await using var reader = await lease.Session
                            .QueryAsync(
                                "SELECT 1",
                                [],
                                DatabaseLimits.VerifyTimeoutSeconds,
                                token)
                            .ConfigureAwait(false);
                        _ = await reader.ReadAsync(token).ConfigureAwait(false);
                        return true;
                    },
                    DatabaseLimits.VerifyTimeoutSeconds,
                    cancellationToken)
                .ConfigureAwait(false);
            return new DatabaseAdapterVerification(
                DatabaseAdapterVerifyOutcomes.Verified,
                (int)Math.Min(int.MaxValue, stopwatch.ElapsedMilliseconds));
        }
        catch (NetworkDriverException exception)
        {
            throw NetworkAdapterSupport.MapDriverError(exception);
        }
        catch (DatabaseException)
        {
            throw;
        }
        catch (TimeoutException)
        {
            throw;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            throw new TimeoutException("The database operation exceeded its timeout.");
        }
        catch (Exception)
        {
            throw new DatabaseException(
                502,
                DatabaseErrorCodes.ConnectionUnavailable,
                "The database connection could not be verified.");
        }
    }

    public async Task<DatabaseSchemaDiscovery> DiscoverSchemaAsync(
        DatabaseAdapterConnection connection,
        string? secret,
        string columnsSql,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(columnsSql);
        ValidateConfiguration(connection.Config);
        NetworkAdapterSupport.RequirePinnedTarget(connection);
        RequireSecret(secret);
        try
        {
            return await NetworkAdapterSupport.WithDeadlineAsync(
                    async token =>
                    {
                        await using var lease = await _pool
                            .AcquireAsync(connection, secret!, token)
                            .ConfigureAwait(false);
                        var discovered = new List<DatabaseSchemaRelation>();
                        var columnCount = 0;
                        var metadataBytes = 0;
                        foreach (var rawRelation in connection.Config.AllowedRelations)
                        {
                            var (schema, relationName) = SplitRelation(rawRelation);
                            var columns = new List<DatabaseSchemaColumn>();
                            await using (var reader = await lease.Session
                                             .QueryAsync(
                                                 columnsSql,
                                                 [
                                                     new NetworkParameter("schema", schema),
                                                     new NetworkParameter("relation", relationName),
                                                 ],
                                                 DatabaseLimits.SchemaTimeoutSeconds,
                                                 token)
                                             .ConfigureAwait(false))
                            {
                                while (await reader.ReadAsync(token).ConfigureAwait(false))
                                {
                                    var name = reader.IsDBNull(0)
                                        ? string.Empty
                                        : Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture) ?? string.Empty;
                                    var type = reader.IsDBNull(1)
                                        ? string.Empty
                                        : Convert.ToString(reader.GetValue(1), CultureInfo.InvariantCulture) ?? string.Empty;
                                    var nullable = !reader.IsDBNull(2) && ToBool(reader.GetValue(2));
                                    if (name.Length == 0)
                                    {
                                        continue;
                                    }

                                    columns.Add(new DatabaseSchemaColumn(name, type, nullable));
                                    columnCount++;
                                    if (columnCount > DatabaseLimits.MaxColumnsDiscovered)
                                    {
                                        throw new DatabaseException(
                                            413,
                                            DatabaseErrorCodes.SchemaLimitExceeded,
                                            "The database schema metadata exceeds the allowed column limit.");
                                    }

                                    metadataBytes += Encoding.UTF8.GetByteCount(name)
                                        + Encoding.UTF8.GetByteCount(type)
                                        + 24;
                                }
                            }

                            if (columns.Count == 0)
                            {
                                continue;
                            }

                            var relation = $"{schema}.{relationName}";
                            discovered.Add(new DatabaseSchemaRelation(relation, columns));
                            if (discovered.Count > DatabaseLimits.MaxRelations)
                            {
                                throw new DatabaseException(
                                    413,
                                    DatabaseErrorCodes.SchemaLimitExceeded,
                                    "The database schema metadata exceeds the allowed relation limit.");
                            }

                            metadataBytes += Encoding.UTF8.GetByteCount(relation) + 32;
                            if (metadataBytes > DatabaseLimits.MaxSchemaMetadataBytes)
                            {
                                throw new DatabaseException(
                                    413,
                                    DatabaseErrorCodes.SchemaLimitExceeded,
                                    "The database schema metadata exceeds the allowed size limit.");
                            }
                        }

                        return new DatabaseSchemaDiscovery(
                            discovered,
                            Truncated: false,
                            columnCount,
                            metadataBytes);
                    },
                    DatabaseLimits.SchemaTimeoutSeconds,
                    cancellationToken)
                .ConfigureAwait(false);
        }
        catch (NetworkDriverException exception)
        {
            throw NetworkAdapterSupport.MapDriverError(exception);
        }
        catch (DatabaseException)
        {
            throw;
        }
        catch (TimeoutException)
        {
            throw;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            throw new TimeoutException("The database operation exceeded its timeout.");
        }
        catch (Exception)
        {
            throw new DatabaseException(
                502,
                DatabaseErrorCodes.ConnectionUnavailable,
                "The database schema could not be discovered.");
        }
    }

    public async Task<DatabaseAdapterExecutionResult> ExecuteAsync(
        DatabaseAdapterExecutionRequest request,
        string? secret,
        Func<INetworkQuerySession, IReadOnlyList<string>, int, CancellationToken, Task> ensureTablesAsync,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Connection);
        ArgumentNullException.ThrowIfNull(request.Columns);
        ArgumentNullException.ThrowIfNull(request.Parameters);
        ArgumentNullException.ThrowIfNull(ensureTablesAsync);
        ValidateConfiguration(request.Connection.Config);
        NetworkAdapterSupport.ValidateExecuteRequest(
            request.RowLimit,
            request.MaxBytes,
            request.TimeoutSeconds);
        NetworkAdapterSupport.RequirePinnedTarget(request.Connection);
        RequireSecret(secret);
        var parameterNames = request.Parameters.Keys.ToArray();
        var sql = DatabaseNetworkSqlPolicy.RewriteForExecution(
            _engine,
            request.SqlText,
            parameterNames);
        var parameters = NetworkAdapterSupport.BuildParameters(request.Parameters);
        var relations = DatabaseNetworkSqlPolicy.ResolveRelations(
            request.Connection.Config,
            request.SqlText,
            parameterNames);
        try
        {
            return await NetworkAdapterSupport.WithDeadlineAsync(
                    async token =>
                    {
                        await using var lease = await _pool
                            .AcquireAsync(request.Connection, secret!, token)
                            .ConfigureAwait(false);
                        await ensureTablesAsync(
                                lease.Session,
                                relations,
                                request.TimeoutSeconds,
                                token)
                            .ConfigureAwait(false);
                        return await NetworkAdapterSupport.ReadRowsAsync(
                                lease.Session,
                                sql,
                                parameters,
                                request.Columns,
                                request.RowLimit,
                                request.MaxBytes,
                                request.TimeoutSeconds,
                                token)
                            .ConfigureAwait(false);
                    },
                    request.TimeoutSeconds,
                    cancellationToken)
                .ConfigureAwait(false);
        }
        catch (NetworkDriverException exception)
        {
            throw NetworkAdapterSupport.MapDriverError(exception);
        }
        catch (DatabaseException)
        {
            throw;
        }
        catch (TimeoutException)
        {
            throw;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            throw new TimeoutException("The database operation exceeded its timeout.");
        }
        catch (Exception)
        {
            throw new DatabaseException(
                502,
                DatabaseErrorCodes.ConnectionUnavailable,
                "The database query failed.");
        }
    }

    public void DisposePools(string organizationId, string connectionId) =>
        _pool.DisposePools(organizationId, connectionId);

    public void DisposePoolsForOrganization(string organizationId) =>
        _pool.DisposePoolsForOrganization(organizationId);

    public void Dispose() => _pool.Dispose();

    internal static (string Schema, string Relation) SplitRelation(string relation)
    {
        var value = relation.ToLowerInvariant();
        var dot = value.IndexOf('.');
        if (dot <= 0 || dot == value.Length - 1 || value.IndexOf('.', dot + 1) >= 0)
        {
            throw new DatabaseException(
                400,
                DatabaseErrorCodes.QueryUnresolved,
                "The database relation could not be resolved.");
        }

        return (value[..dot], value[(dot + 1)..]);
    }

    private static void RequireSecret(string? secret)
    {
        if (string.IsNullOrEmpty(secret))
        {
            throw new DatabaseException(
                409,
                DatabaseErrorCodes.SecretMissing,
                "The database connection secret is missing.");
        }
    }

    private static bool ToBool(object? value) =>
        value switch
        {
            bool flag => flag,
            string text => text.Equals("t", StringComparison.OrdinalIgnoreCase)
                || text.Equals("true", StringComparison.OrdinalIgnoreCase)
                || text == "1",
            long integer => integer != 0,
            int integer => integer != 0,
            short integer => integer != 0,
            byte integer => integer != 0,
            _ => false,
        };
}
