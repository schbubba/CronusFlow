using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace StoryForge.Databases;

internal enum NetworkDriverErrorKind
{
    AuthenticationFailed,
    TlsFailed,
    PermissionDenied,
    ReadOnlyRejected,
    NotFound,
    QueryInvalid,
    Timeout,
    Busy,
    ConnectionFailed,
}

/// <summary>Driver failures are mapped to a small internal kind before they cross the adapter boundary.</summary>
internal sealed class NetworkDriverException : Exception
{
    public NetworkDriverException(NetworkDriverErrorKind kind, Exception? inner = null)
        : base("Database driver failure.", inner)
    {
        Kind = kind;
    }

    public NetworkDriverErrorKind Kind { get; }
}

internal sealed record NetworkParameter(string Name, object? Value);

internal interface INetworkQueryResult : IAsyncDisposable
{
    int FieldCount { get; }

    string GetName(int index);

    bool IsDBNull(int index);

    object? GetValue(int index);

    ValueTask<bool> ReadAsync(CancellationToken cancellationToken);
}

internal interface INetworkQuerySession : IAsyncDisposable
{
    Task<INetworkQueryResult> QueryAsync(
        string sql,
        IReadOnlyList<NetworkParameter> parameters,
        int timeoutSeconds,
        CancellationToken cancellationToken);
}

/// <summary>
/// Opens a new independent session per call. A source may hold a driver-native
/// pool, but disposing one session must not invalidate other sessions. Disposing
/// the source clears any pooled connections owned by that source.
/// </summary>
internal interface INetworkSessionSource : IDisposable
{
    Task<INetworkQuerySession> OpenSessionAsync(
        int openTimeoutSeconds,
        CancellationToken cancellationToken);
}

internal interface INetworkSessionSourceFactory
{
    INetworkSessionSource Create(DatabaseAdapterConnection connection, string secret);
}

internal static class NetworkAdapterSupport
{
    private static readonly Regex IdentifierPattern = new(
        "^[a-z_][a-z0-9_]{0,63}$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public static void ValidateNetworkConfiguration(string engine, DatabaseConnectionConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        if (!DatabaseEngines.IsNetwork(engine)
            || !string.Equals(config.Engine, engine, StringComparison.Ordinal))
        {
            throw new DatabaseException(
                400,
                DatabaseErrorCodes.UnsupportedEngine,
                "The network adapter accepts only its configured network engine.");
        }

        if (string.IsNullOrWhiteSpace(config.Host)
            || config.Port is null or < 1 or > 65535
            || string.IsNullOrWhiteSpace(config.Database)
            || string.IsNullOrWhiteSpace(config.Username))
        {
            throw new DatabaseValidationException(
                "Network database connections require host, port, database and username.");
        }

        if (config.AllowedSchemas.Count == 0
            || config.AllowedSchemas.Count > 50
            || config.AllowedRelations.Count == 0
            || config.AllowedRelations.Count > DatabaseLimits.MaxAllowedTableCount)
        {
            throw new DatabaseValidationException(
                "A network connection needs a bounded schema and relation allowlist.");
        }

        foreach (var relation in config.AllowedRelations)
        {
            var parts = relation.Split('.');
            if (parts.Length != 2
                || !IdentifierPattern.IsMatch(parts[0])
                || !IdentifierPattern.IsMatch(parts[1])
                || !config.AllowedSchemas.Contains(parts[0], StringComparer.OrdinalIgnoreCase))
            {
                throw new DatabaseValidationException(
                    "Each allowed relation must use explicit schema.relation names under an allowed schema.",
                    DatabaseErrorCodes.QueryUnresolved);
            }
        }
    }

    public static Task<DatabaseQueryValidationResult> ValidateQueryAsync(
        string engine,
        DatabaseQueryVersionRecord queryVersion,
        DatabaseConnectionConfig connectionConfig,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(queryVersion);
        ArgumentNullException.ThrowIfNull(connectionConfig);
        cancellationToken.ThrowIfCancellationRequested();
        ValidateNetworkConfiguration(engine, connectionConfig);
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

    public static DatabaseAdapterPinnedTarget RequirePinnedTarget(DatabaseAdapterConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var target = connection.PinnedTarget;
        if (target is null
            || target.Port != connection.Config.Port
            || target.Port is < 1 or > 65535
            || string.IsNullOrWhiteSpace(target.TlsServerName)
            || !IPAddress.TryParse(target.PinnedAddress, out _))
        {
            throw new DatabaseException(
                502,
                DatabaseErrorCodes.PinningUnavailable,
                "The database adapter cannot connect to a pinned destination with TLS hostname validation.");
        }

        return target;
    }

    public static void ValidateExecuteRequest(int rowLimit, long maxBytes, int timeoutSeconds)
    {
        if (rowLimit < 1 || rowLimit > DatabaseLimits.MaxRowLimit)
        {
            throw new DatabaseValidationException("The query row limit is outside the allowed range.");
        }

        if (maxBytes < 1 || maxBytes > DatabaseLimits.MaxResultBytes)
        {
            throw new DatabaseValidationException("The query result byte limit is outside the allowed range.");
        }

        if (timeoutSeconds < DatabaseLimits.MinTimeoutSeconds
            || timeoutSeconds > DatabaseLimits.MaxTimeoutSeconds)
        {
            throw new DatabaseValidationException("The query timeout is outside the allowed range.");
        }
    }

    public static IReadOnlyList<NetworkParameter> BuildParameters(
        IReadOnlyDictionary<string, object?> parameters)
    {
        ArgumentNullException.ThrowIfNull(parameters);
        var result = new List<NetworkParameter>(parameters.Count);
        foreach (var pair in parameters.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            if (!IdentifierPattern.IsMatch(pair.Key))
            {
                throw new DatabaseValidationException(
                    "A query parameter name is not a lower-case identifier.",
                    DatabaseErrorCodes.ParameterInvalid);
            }

            var value = pair.Value;
            switch (value)
            {
                case null:
                    break;
                case string text when text.Length <= DatabaseLimits.MaxParameterTextLength:
                    break;
                case int integer:
                    value = (long)integer;
                    break;
                case long:
                    break;
                case double number when double.IsFinite(number):
                    break;
                case decimal:
                    break;
                case bool:
                    break;
                case DateOnly:
                    break;
                case DateTimeOffset:
                    break;
                default:
                    throw new DatabaseValidationException(
                        "A query parameter value has an unsupported type or size.",
                        DatabaseErrorCodes.ParameterInvalid);
            }

            result.Add(new NetworkParameter(pair.Key, value));
        }

        return result;
    }

    public static async Task<DatabaseAdapterExecutionResult> ReadRowsAsync(
        INetworkQuerySession session,
        string sql,
        IReadOnlyList<NetworkParameter> parameters,
        IReadOnlyList<DatabaseColumnDefinition> columns,
        int rowLimit,
        long maxBytes,
        int timeoutSeconds,
        CancellationToken cancellationToken)
    {
        await using var reader = await session
            .QueryAsync(sql, parameters, timeoutSeconds, cancellationToken)
            .ConfigureAwait(false);
        if (reader.FieldCount != columns.Count)
        {
            throw new DatabaseException(
                502,
                DatabaseErrorCodes.QueryInvalid,
                "The query result does not match its declared columns.");
        }

        for (var index = 0; index < columns.Count; index++)
        {
            if (!string.Equals(
                    reader.GetName(index),
                    columns[index].Name,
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
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            if (rows.Count >= rowLimit)
            {
                truncated = true;
                break;
            }

            var row = new object?[columns.Count];
            for (var index = 0; index < columns.Count; index++)
            {
                var value = reader.IsDBNull(index) ? null : reader.GetValue(index);
                if (value is DBNull)
                {
                    value = null;
                }

                if (value is string text)
                {
                    var textLimit = Math.Min(
                        DatabaseLimits.MaxCellTextLength,
                        columns[index].MaxTextLength);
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

                if (byteCount > maxBytes)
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
    }

    public static Exception MapDriverError(NetworkDriverException exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        return exception.Kind switch
        {
            NetworkDriverErrorKind.AuthenticationFailed =>
                new DatabaseException(
                    502,
                    DatabaseErrorCodes.AuthenticationFailed,
                    "The database rejected the connection credentials."),
            NetworkDriverErrorKind.TlsFailed =>
                new DatabaseException(
                    502,
                    DatabaseErrorCodes.TlsRequired,
                    "The database TLS connection could not be verified."),
            NetworkDriverErrorKind.PermissionDenied =>
                new DatabaseException(
                    400,
                    DatabaseErrorCodes.QueryBlocked,
                    "The database rejected the read-only operation."),
            NetworkDriverErrorKind.ReadOnlyRejected =>
                new DatabaseException(
                    400,
                    DatabaseErrorCodes.QueryBlocked,
                    "The database source is read-only and rejected the operation."),
            NetworkDriverErrorKind.NotFound =>
                new DatabaseException(
                    400,
                    DatabaseErrorCodes.QueryUnresolved,
                    "The database relation could not be resolved."),
            NetworkDriverErrorKind.QueryInvalid =>
                new DatabaseException(
                    400,
                    DatabaseErrorCodes.QueryInvalid,
                    "The database query is not valid for this engine."),
            NetworkDriverErrorKind.Timeout =>
                new TimeoutException("The database operation exceeded its timeout."),
            NetworkDriverErrorKind.Busy =>
                new DatabaseException(
                    503,
                    DatabaseErrorCodes.Busy,
                    "The database source is busy; try again later."),
            _ =>
                new DatabaseException(
                    502,
                    DatabaseErrorCodes.ConnectionUnavailable,
                    "The database connection could not be opened."),
        };
    }

    public static async Task<T> WithDeadlineAsync<T>(
        Func<CancellationToken, Task<T>> action,
        int timeoutSeconds,
        CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));
        try
        {
            return await action(deadline.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested
                                                 && deadline.IsCancellationRequested)
        {
            throw new TimeoutException("The database operation exceeded its timeout.");
        }
    }

    public static string SecretFingerprint(string? secret) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(secret ?? string.Empty)))
            .ToLowerInvariant();

    public static string PoolIdentityHash(DatabaseAdapterConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var identity = string.Join(
            "\u001f",
            connection.OrganizationId ?? string.Empty,
            connection.ConnectionId ?? string.Empty,
            connection.ConfigVersion.ToString(CultureInfo.InvariantCulture),
            connection.Config.Engine,
            connection.Config.Host ?? string.Empty,
            connection.Config.Port?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
            connection.Config.Database ?? string.Empty,
            connection.Config.Username ?? string.Empty);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)))
            .ToLowerInvariant();
    }

    public static string IdentityKey(DatabaseAdapterConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        return string.Join(
            "\u001f",
            connection.OrganizationId ?? string.Empty,
            connection.ConnectionId ?? string.Empty,
            connection.Config.Engine,
            connection.Config.Host ?? string.Empty,
            connection.Config.Port?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
            connection.Config.Database ?? string.Empty,
            connection.Config.Username ?? string.Empty);
    }

    public static string PoolKey(DatabaseAdapterConnection connection, string secret)
    {
        var target = RequirePinnedTarget(connection);
        var source = string.Join(
            "\u001f",
            IdentityKey(connection),
            connection.ConfigVersion.ToString(CultureInfo.InvariantCulture),
            connection.Config.CanonicalJson,
            target.PinnedAddress,
            target.Port.ToString(CultureInfo.InvariantCulture),
            target.TlsServerName,
            SecretFingerprint(secret));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(source)))
            .ToLowerInvariant();
    }
}
