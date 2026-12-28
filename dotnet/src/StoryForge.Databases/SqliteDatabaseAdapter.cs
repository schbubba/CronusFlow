using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using SQLitePCL;

namespace StoryForge.Databases;

/// <summary>
/// Read-only SQLite adapter. Every user statement and schema probe runs on a
/// read-only connection with the mandatory SQLite authorizer installed.
/// </summary>
public sealed class SqliteDatabaseAdapter : IDatabaseAdapter
{
    private const int SqliteOk = 0;
    private const int SqliteDeny = 1;

    private const int ActionSelect = 21;
    private const int ActionRead = 20;
    private const int ActionFunction = 31;
    private const int ActionPragma = 19;
    private const int ActionRecursive = 33;

    private const int ErrorInterrupt = 9;
    private const int ErrorReadOnly = 8;
    private const int ErrorAuth = 23;
    private const int ErrorBusy = 5;
    private const int ErrorLocked = 6;
    private const int ErrorNotADatabase = 26;
    private const int ErrorCorrupt = 11;
    private const int ErrorCantOpen = 14;
    private const int ErrorPerm = 3;

    public string Engine => DatabaseEngines.Sqlite;

    public void ValidateConfiguration(DatabaseConnectionConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        if (!config.IsSqlite || !string.Equals(config.Engine, Engine, StringComparison.Ordinal))
        {
            throw new DatabaseException(
                400,
                DatabaseErrorCodes.UnsupportedEngine,
                "The SQLite adapter accepts only SQLite connections.");
        }

        if (string.IsNullOrWhiteSpace(config.TargetId) || string.IsNullOrWhiteSpace(config.File))
        {
            throw new DatabaseException(
                400,
                DatabaseErrorCodes.PathBlocked,
                "A SQLite connection must select an approved target and relative file.");
        }

        DatabaseConnectionConfig.ValidateSqliteFileSyntax(config.File);
        if (config.AllowedTables.Count == 0
            || config.AllowedTables.Count > DatabaseLimits.MaxAllowedTableCount)
        {
            throw new DatabaseException(
                400,
                DatabaseErrorCodes.ValidationFailed,
                "A SQLite connection needs a bounded relation allowlist.");
        }
    }

    public Task<DatabaseQueryValidationResult> ValidateQueryAsync(
        DatabaseQueryVersionRecord queryVersion,
        DatabaseConnectionConfig connectionConfig,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(queryVersion);
        ArgumentNullException.ThrowIfNull(connectionConfig);
        cancellationToken.ThrowIfCancellationRequested();
        ValidateConfiguration(connectionConfig);
        try
        {
            using var parameters = JsonDocument.Parse(queryVersion.ParametersJson);
            using var columns = JsonDocument.Parse(queryVersion.ColumnsJson);
            using var uses = JsonDocument.Parse(queryVersion.AllowedUsesJson);
            var result = DatabaseQueryPolicy.Validate(
                queryVersion.SqlText,
                connectionConfig,
                parameters.RootElement,
                columns.RootElement,
                uses.RootElement,
                queryVersion.DefaultRowLimit,
                queryVersion.MaxRowLimit,
                queryVersion.TimeoutSeconds);
            if (!string.Equals(
                    result.Descriptor.DescriptorHash,
                    queryVersion.DescriptorHash,
                    StringComparison.Ordinal))
            {
                throw new DatabaseValidationException(
                    "The stored descriptor hash does not match the query descriptor.",
                    DatabaseErrorCodes.QueryInvalid);
            }

            return Task.FromResult(result);
        }
        catch (JsonException)
        {
            throw new DatabaseValidationException(
                "The stored query metadata is not valid JSON.",
                DatabaseErrorCodes.QueryInvalid);
        }
    }

    public Task<DatabaseAdapterVerification> VerifyAsync(
        DatabaseAdapterConnection connection,
        string? secret,
        CancellationToken cancellationToken = default)
    {
        _ = secret;
        ArgumentNullException.ThrowIfNull(connection);
        cancellationToken.ThrowIfCancellationRequested();
        ValidateConfiguration(connection.Config);
        var path = RequirePath(connection);
        var stopwatch = Stopwatch.StartNew();
        using var session = SqliteConnectionSession.Open(
            path,
            connection.Config,
            schemaAccess: true,
            DatabaseLimits.VerifyTimeoutSeconds);
        cancellationToken.ThrowIfCancellationRequested();
        session.Execute(
            cancellationToken,
            db =>
            {
                using var command = db.CreateCommand();
                command.CommandText = "SELECT count(*) FROM sqlite_schema;";
                command.CommandTimeout = DatabaseLimits.VerifyTimeoutSeconds;
                _ = command.ExecuteScalar();
                return 0;
            });
        return Task.FromResult(new DatabaseAdapterVerification(
            DatabaseAdapterVerifyOutcomes.Verified,
            (int)Math.Min(int.MaxValue, stopwatch.ElapsedMilliseconds)));
    }

    public Task<DatabaseSchemaDiscovery> DiscoverSchemaAsync(
        DatabaseAdapterConnection connection,
        string? secret,
        CancellationToken cancellationToken = default)
    {
        _ = secret;
        ArgumentNullException.ThrowIfNull(connection);
        cancellationToken.ThrowIfCancellationRequested();
        ValidateConfiguration(connection.Config);
        var path = RequirePath(connection);
        using var session = SqliteConnectionSession.Open(
            path,
            connection.Config,
            schemaAccess: true,
            DatabaseLimits.SchemaTimeoutSeconds);
        cancellationToken.ThrowIfCancellationRequested();
        var relations = session.Execute(
            cancellationToken,
            db =>
            {
                var discovered = new List<DatabaseSchemaRelation>();
                var columnCount = 0;
                var metadataBytes = 0;
                foreach (var rawRelation in connection.Config.AllowedTables)
                {
                    var relation = rawRelation.ToLowerInvariant();
                    if (!relation.StartsWith("main.", StringComparison.Ordinal))
                    {
                        throw new DatabaseException(
                            400,
                            DatabaseErrorCodes.QueryUnresolved,
                            "The schema allowlist contains an unsupported relation.");
                    }

                    var table = relation["main.".Length..];
                    if (!IsSafeIdentifier(table))
                    {
                        throw new DatabaseException(
                            400,
                            DatabaseErrorCodes.QueryUnresolved,
                            "The schema allowlist contains an unsupported relation.");
                    }

                    using var command = db.CreateCommand();
                    command.CommandText = $"PRAGMA main.table_info(\"{table}\");";
                    command.CommandTimeout = DatabaseLimits.SchemaTimeoutSeconds;
                    using var reader = command.ExecuteReader();
                    var columns = new List<DatabaseSchemaColumn>();
                    while (reader.Read())
                    {
                        var name = reader.IsDBNull(1) ? string.Empty : reader.GetString(1);
                        var type = reader.IsDBNull(2) ? string.Empty : reader.GetString(2);
                        var notNull = !reader.IsDBNull(3) && reader.GetInt64(3) != 0;
                        if (name.Length == 0)
                        {
                            continue;
                        }

                        columns.Add(new DatabaseSchemaColumn(name, type, !notNull));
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

                    if (columns.Count == 0)
                    {
                        continue;
                    }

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

                return (Relations: (IReadOnlyList<DatabaseSchemaRelation>)discovered, ColumnCount: columnCount, MetadataBytes: metadataBytes);
            });
        return Task.FromResult(new DatabaseSchemaDiscovery(
            relations.Relations,
            Truncated: false,
            relations.ColumnCount,
            relations.MetadataBytes));
    }

    public Task<DatabaseAdapterExecutionResult> ExecuteAsync(
        DatabaseAdapterExecutionRequest request,
        string? secret,
        CancellationToken cancellationToken = default)
    {
        _ = secret;
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Connection);
        ArgumentNullException.ThrowIfNull(request.Columns);
        ArgumentNullException.ThrowIfNull(request.Parameters);
        cancellationToken.ThrowIfCancellationRequested();
        ValidateConfiguration(request.Connection.Config);
        if (request.RowLimit < 1 || request.RowLimit > DatabaseLimits.MaxRowLimit)
        {
            throw new DatabaseValidationException("The query row limit is outside the allowed range.");
        }

        if (request.MaxBytes < 1 || request.MaxBytes > DatabaseLimits.MaxResultBytes)
        {
            throw new DatabaseValidationException("The query result byte limit is outside the allowed range.");
        }

        if (request.TimeoutSeconds < DatabaseLimits.MinTimeoutSeconds
            || request.TimeoutSeconds > DatabaseLimits.MaxTimeoutSeconds)
        {
            throw new DatabaseValidationException("The query timeout is outside the allowed range.");
        }

        var path = RequirePath(request.Connection);
        var sql = SingleStatement(request.SqlText);
        var cteNames = DatabaseQueryPolicy.ExtractCteNames(sql);
        using var session = SqliteConnectionSession.Open(
            path,
            request.Connection.Config,
            schemaAccess: false,
            request.TimeoutSeconds,
            cteNames);
        cancellationToken.ThrowIfCancellationRequested();
        var result = session.Execute(
            cancellationToken,
            db =>
            {
                using var command = db.CreateCommand();
                command.CommandText = sql;
                command.CommandTimeout = request.TimeoutSeconds;
                BindParameters(command, request.Parameters);
                using var reader = command.ExecuteReader();
                if (reader.FieldCount != request.Columns.Count)
                {
                    throw new DatabaseException(
                        502,
                        DatabaseErrorCodes.QueryInvalid,
                        "The query result does not match its declared columns.");
                }

                for (var index = 0; index < request.Columns.Count; index++)
                {
                    if (!string.Equals(
                            reader.GetName(index),
                            request.Columns[index].Name,
                            StringComparison.OrdinalIgnoreCase))
                    {
                        throw new DatabaseException(
                            502,
                            DatabaseErrorCodes.QueryInvalid,
                            "The query result does not match its declared columns.");
                    }
                }

                var rows = new List<IReadOnlyList<object?>>();
                var truncated = false;
                long byteCount = 0;
                while (reader.Read())
                {
                    if (rows.Count >= request.RowLimit)
                    {
                        truncated = true;
                        break;
                    }

                    var row = new object?[request.Columns.Count];
                    for (var index = 0; index < request.Columns.Count; index++)
                    {
                        var value = reader.IsDBNull(index) ? null : reader.GetValue(index);
                        if (value is string text)
                        {
                            var textLimit = Math.Min(
                                DatabaseLimits.MaxCellTextLength,
                                request.Columns[index].MaxTextLength);
                            if (text.Length > textLimit)
                            {
                                throw new DatabaseException(
                                    413,
                                    DatabaseErrorCodes.ResultTooLarge,
                                    "A query result value exceeds the allowed size.");
                            }

                            byteCount += Encoding.UTF8.GetByteCount(text);
                        }
                        else if (value is byte[] bytes)
                        {
                            if (bytes.Length > DatabaseLimits.MaxCellTextLength)
                            {
                                throw new DatabaseException(
                                    413,
                                    DatabaseErrorCodes.ResultTooLarge,
                                    "A query result value exceeds the allowed size.");
                            }

                            byteCount += bytes.Length;
                        }
                        else if (value is null)
                        {
                            byteCount += 4;
                        }
                        else
                        {
                            byteCount += 16;
                        }

                        if (byteCount > request.MaxBytes)
                        {
                            throw new DatabaseException(
                                413,
                                DatabaseErrorCodes.ResultTooLarge,
                                "The query result exceeds the allowed byte limit.");
                        }

                        row[index] = value;
                    }

                    rows.Add(row);
                }

                return new DatabaseAdapterExecutionResult(rows, truncated, byteCount);
            });
        return Task.FromResult(result);
    }

    private static string RequirePath(DatabaseAdapterConnection connection)
    {
        if (string.IsNullOrWhiteSpace(connection.SqlitePath))
        {
            throw new DatabaseException(
                400,
                DatabaseErrorCodes.PathBlocked,
                "The SQLite source path is not available.");
        }

        return connection.SqlitePath;
    }

    private static void BindParameters(
        SqliteCommand command,
        IReadOnlyDictionary<string, object?> parameters)
    {
        foreach (var pair in parameters.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            object? value = pair.Value switch
            {
                null => DBNull.Value,
                string text => text,
                long integer => integer,
                int integer => (long)integer,
                double number when double.IsFinite(number) => number,
                decimal number => (double)number,
                bool flag => flag ? 1L : 0L,
                DateOnly date => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                DateTimeOffset timestamp => timestamp.ToUniversalTime()
                    .ToString("yyyy-MM-ddTHH:mm:ss.fffffffZ", CultureInfo.InvariantCulture),
                _ => throw new DatabaseValidationException(
                    "A query parameter value has an unsupported type.",
                    DatabaseErrorCodes.ParameterInvalid),
            };
            command.Parameters.Add(new SqliteParameter($":{pair.Key}", value));
        }
    }

    private static string SingleStatement(string sqlText)
    {
        if (string.IsNullOrWhiteSpace(sqlText))
        {
            throw new DatabaseValidationException(
                "sqlText is required.",
                DatabaseErrorCodes.QueryInvalid);
        }

        var trimmed = sqlText.Trim();
        if (trimmed.EndsWith(';'))
        {
            trimmed = trimmed[..^1].TrimEnd();
        }

        if (trimmed.Contains(';'))
        {
            throw new DatabaseException(
                400,
                DatabaseErrorCodes.QueryBlocked,
                "Multiple statements are not allowed.");
        }

        return trimmed;
    }

    private static bool IsSafeIdentifier(string value)
    {
        if (value.Length is 0 or > 64 || !char.IsAsciiLetterLower(value[0]) && value[0] != '_')
        {
            return false;
        }

        return value.All(character =>
            char.IsAsciiLetterLower(character)
            || char.IsAsciiDigit(character)
            || character == '_');
    }

    private static int AuthorizerCallback(
        object userData,
        int actionCode,
        string arg1,
        string arg2,
        string dbName,
        string triggerOrView)
    {
        var state = (SqliteAuthorizerState)userData;
        return state.Authorize(actionCode, arg1, arg2, dbName);
    }

    private sealed class SqliteAuthorizerState
    {
        private readonly HashSet<string> _allowedRelations;
        private readonly HashSet<string> _cteNames;
        private readonly bool _schemaAccess;

        public SqliteAuthorizerState(
            IEnumerable<string> allowedRelations,
            IReadOnlySet<string>? cteNames,
            bool schemaAccess)
        {
            _allowedRelations = allowedRelations
                .Select(relation => relation.Trim().ToLowerInvariant())
                .ToHashSet(StringComparer.Ordinal);
            _cteNames = cteNames is null
                ? new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                : new HashSet<string>(cteNames, StringComparer.OrdinalIgnoreCase);
            _schemaAccess = schemaAccess;
        }

        public string? DenialCode { get; private set; }

        public int Authorize(int actionCode, string arg1, string arg2, string dbName)
        {
            switch (actionCode)
            {
                case ActionSelect:
                case ActionRecursive:
                    return SqliteOk;
                case ActionRead:
                    return AuthorizeRead(arg1, dbName);
                case ActionFunction:
                    return DatabaseQueryPolicy.IsAllowedFunction(
                        DatabaseEngines.Sqlite,
                        arg2)
                        ? SqliteOk
                        : Deny(DatabaseErrorCodes.QueryBlocked);
                case ActionPragma:
                    if (_schemaAccess
                        && string.Equals(arg1, "table_info", StringComparison.OrdinalIgnoreCase)
                        && (string.IsNullOrEmpty(arg2) || IsAllowedRelation(arg2)))
                    {
                        return SqliteOk;
                    }

                    return Deny(DatabaseErrorCodes.QueryBlocked);
                default:
                    return Deny(DatabaseErrorCodes.QueryBlocked);
            }
        }

        private int AuthorizeRead(string table, string dbName)
        {
            var relation = (table ?? string.Empty).Trim().ToLowerInvariant();
            if (_schemaAccess
                && (string.Equals(dbName, "main", StringComparison.OrdinalIgnoreCase)
                    || string.IsNullOrEmpty(dbName))
                && relation is "sqlite_schema" or "sqlite_master" or "pragma_table_info")
            {
                return SqliteOk;
            }

            var mainDatabase = string.IsNullOrEmpty(dbName)
                || string.Equals(dbName, "main", StringComparison.OrdinalIgnoreCase);
            if (IsAllowedRelation(relation) && mainDatabase)
            {
                return SqliteOk;
            }

            if (_cteNames.Contains(relation) && mainDatabase)
            {
                return SqliteOk;
            }

            return Deny(DatabaseErrorCodes.QueryUnresolved);
        }

        private bool IsAllowedRelation(string relation)
        {
            var value = relation.Trim().ToLowerInvariant();
            if (!value.Contains('.'))
            {
                value = "main." + value;
            }

            return _allowedRelations.Contains(value);
        }

        private int Deny(string code)
        {
            DenialCode ??= code;
            return SqliteDeny;
        }
    }

    /// <summary>
    /// Owns one read-only SQLite connection and its authorizer. Interrupts
    /// registered cancellations safely while the connection is open.
    /// </summary>
    private sealed class SqliteConnectionSession : IDisposable
    {
        private readonly object _handleLock = new();
        private readonly SqliteConnection _connection;
        private bool _disposed;

        private SqliteConnectionSession(SqliteConnection connection, int timeoutSeconds)
        {
            _connection = connection;
            TimeoutSeconds = timeoutSeconds;
        }

        public static SqliteConnectionSession Open(
            string path,
            DatabaseConnectionConfig config,
            bool schemaAccess,
            int timeoutSeconds,
            IReadOnlySet<string>? cteNames = null)
        {
            var builder = new SqliteConnectionStringBuilder
            {
                DataSource = path,
                Mode = SqliteOpenMode.ReadOnly,
                Cache = SqliteCacheMode.Private,
                Pooling = false,
                DefaultTimeout = timeoutSeconds,
            };
            var connection = new SqliteConnection(builder.ToString());
            try
            {
                connection.Open();
                using (var pragma = connection.CreateCommand())
                {
                    pragma.CommandText = "PRAGMA query_only = ON; PRAGMA busy_timeout = 5000;";
                    pragma.CommandTimeout = timeoutSeconds;
                    pragma.ExecuteNonQuery();
                }

                raw.sqlite3_enable_load_extension(connection.Handle, 0);
                var state = new SqliteAuthorizerState(config.AllowedTables, cteNames, schemaAccess);
                var result = raw.sqlite3_set_authorizer(
                    connection.Handle,
                    AuthorizerCallback,
                    state);
                if (result != SqliteOk)
                {
                    throw new DatabaseException(
                        502,
                        DatabaseErrorCodes.ConnectionUnavailable,
                        "The SQLite connection could not be secured.");
                }

                return new SqliteConnectionSession(connection, timeoutSeconds)
                {
                    Authorizer = state,
                };
            }
            catch
            {
                connection.Dispose();
                throw;
            }
        }

        private SqliteAuthorizerState? Authorizer { get; init; }

        private int TimeoutSeconds { get; }

        public T Execute<T>(
            CancellationToken cancellationToken,
            Func<SqliteConnection, T> action)
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(TimeoutSeconds));
            using var registration = timeout.Token.Register(Interrupt);
            try
            {
                return action(_connection);
            }
            catch (SqliteException exception)
            {
                if (Authorizer?.DenialCode is { } denial)
                {
                    throw DenialError(denial);
                }

                if (exception.SqliteErrorCode == ErrorInterrupt
                    || (timeout.IsCancellationRequested && !cancellationToken.IsCancellationRequested))
                {
                    if (cancellationToken.IsCancellationRequested)
                    {
                        throw new OperationCanceledException(cancellationToken);
                    }

                    throw new TimeoutException("The database operation exceeded its timeout.");
                }

                throw MapSqliteException(exception);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
        }

        public void Dispose()
        {
            lock (_handleLock)
            {
                if (_disposed)
                {
                    return;
                }

                _disposed = true;
                _connection.Dispose();
            }
        }

        private void Interrupt()
        {
            lock (_handleLock)
            {
                if (_disposed)
                {
                    return;
                }

                try
                {
                    raw.sqlite3_interrupt(_connection.Handle);
                }
                catch
                {
                    // Connection teardown can race with the timeout timer.
                }
            }
        }

        private static DatabaseException DenialError(string code) =>
            new(
                400,
                code,
                code == DatabaseErrorCodes.QueryUnresolved
                    ? "The query references a relation that is not allowlisted or cannot be resolved."
                    : "The query contains an operation or function that is not allowed.");

        private static DatabaseException MapSqliteException(SqliteException exception)
        {
            var code = exception.SqliteErrorCode;
            if (code == ErrorAuth)
            {
                return new DatabaseException(
                    400,
                    DatabaseErrorCodes.QueryBlocked,
                    "The query contains an operation or function that is not allowed.");
            }

            if (code is ErrorReadOnly)
            {
                return new DatabaseException(
                    400,
                    DatabaseErrorCodes.QueryBlocked,
                    "The database source is read-only and rejected the operation.");
            }

            if (code is ErrorBusy or ErrorLocked)
            {
                return new DatabaseException(
                    503,
                    DatabaseErrorCodes.Busy,
                    "The database source is busy; try again later.");
            }

            if (code is ErrorNotADatabase or ErrorCorrupt or ErrorCantOpen or ErrorPerm)
            {
                return new DatabaseException(
                    502,
                    DatabaseErrorCodes.ConnectionUnavailable,
                    "The database connection could not be opened.");
            }

            if (code == 1)
            {
                return new DatabaseException(
                    400,
                    DatabaseErrorCodes.QueryUnresolved,
                    "The database query could not be resolved.");
            }

            return new DatabaseException(
                502,
                DatabaseErrorCodes.ConnectionUnavailable,
                "The database operation failed.");
        }
    }
}
