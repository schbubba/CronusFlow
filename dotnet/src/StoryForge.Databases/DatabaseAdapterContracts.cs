namespace StoryForge.Databases;

/// <summary>Validated connection target passed to an adapter by the host runner.</summary>
public sealed record DatabaseAdapterConnection(
    DatabaseConnectionConfig Config,
    string? SqlitePath = null);

/// <summary>Safe verification outcome returned by an adapter.</summary>
public sealed record DatabaseAdapterVerification(
    string Outcome,
    int DurationMs);

public static class DatabaseAdapterVerifyOutcomes
{
    public const string Verified = "verified";
}

public sealed record DatabaseSchemaColumn(
    string Name,
    string Type,
    bool Nullable);

public sealed record DatabaseSchemaRelation(
    string Name,
    IReadOnlyList<DatabaseSchemaColumn> Columns);

public sealed record DatabaseSchemaDiscovery(
    IReadOnlyList<DatabaseSchemaRelation> Relations,
    bool Truncated,
    int ColumnCount,
    int MetadataBytes);

public sealed record DatabaseAdapterExecutionRequest(
    DatabaseAdapterConnection Connection,
    string SqlText,
    IReadOnlyList<DatabaseColumnDefinition> Columns,
    IReadOnlyDictionary<string, object?> Parameters,
    int RowLimit,
    long MaxBytes,
    int TimeoutSeconds);

public sealed record DatabaseAdapterExecutionResult(
    IReadOnlyList<IReadOnlyList<object?>> Rows,
    bool Truncated,
    long ByteCount);

/// <summary>
/// Provider-neutral read-only database adapter contract. Only the host query
/// runner calls this interface; adapters never audit or format API responses.
/// </summary>
public interface IDatabaseAdapter
{
    string Engine { get; }

    void ValidateConfiguration(DatabaseConnectionConfig config);

    Task<DatabaseQueryValidationResult> ValidateQueryAsync(
        DatabaseQueryVersionRecord queryVersion,
        DatabaseConnectionConfig connectionConfig,
        CancellationToken cancellationToken = default);

    Task<DatabaseAdapterVerification> VerifyAsync(
        DatabaseAdapterConnection connection,
        string? secret,
        CancellationToken cancellationToken = default);

    Task<DatabaseSchemaDiscovery> DiscoverSchemaAsync(
        DatabaseAdapterConnection connection,
        string? secret,
        CancellationToken cancellationToken = default);

    Task<DatabaseAdapterExecutionResult> ExecuteAsync(
        DatabaseAdapterExecutionRequest request,
        string? secret,
        CancellationToken cancellationToken = default);
}
