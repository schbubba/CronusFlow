namespace StoryForge.Databases;

/// <summary>
/// Synchronous compatibility contract for existing host and reporting callers.
/// New code should depend on the aggregate repositories, read queries and
/// transaction runner below instead. No EF Core or provider type appears here.
/// </summary>
public interface IDatabasesStore
{
    string DatabasePath { get; }

    int SchemaVersion { get; }

    void Initialize();

    IReadOnlyList<DatabaseMigrationRecord> AppliedMigrations();

    DatabaseConnectionRecord CreateConnection(DatabaseConnectionRecord record);

    DatabaseConnectionRecord? GetConnection(string organizationId, string connectionId);

    IReadOnlyList<DatabaseConnectionRecord> ListConnections(
        string organizationId,
        bool includeDeleted = false);

    IReadOnlyList<DatabaseConnectionRecord> ListAllConnections();

    DatabaseConnectionRecord? UpdateConnection(
        string organizationId,
        string connectionId,
        DatabaseConnectionUpdate update,
        int expectedVersion,
        DateTimeOffset updatedAt);

    DatabaseConnectionRecord? TouchConnection(
        string organizationId,
        string connectionId,
        int expectedVersion,
        DateTimeOffset updatedAt);

    DatabaseConnectionRecord? SetConnectionVerified(
        string organizationId,
        string connectionId,
        DateTimeOffset verifiedAt);

    DatabaseConnectionRecord? DeleteConnection(
        string organizationId,
        string connectionId,
        int expectedVersion,
        DateTimeOffset deletedAt);

    void RestoreConnection(DatabaseConnectionRecord record);

    void RemoveConnectionForRollback(string organizationId, string connectionId);

    bool HasPublishedQueriesForConnection(string organizationId, string connectionId);

    DatabaseSavedQueryRecord CreateQueryWithDraft(
        DatabaseSavedQueryRecord query,
        DatabaseQueryVersionDraft draft,
        DateTimeOffset createdAt);

    DatabaseSavedQueryRecord? GetQuery(string organizationId, string queryId);

    IReadOnlyList<DatabaseSavedQueryRecord> ListQueries(
        string organizationId,
        bool includeDeleted = false);

    DatabaseSavedQueryRecord? UpdateQueryName(
        string organizationId,
        string queryId,
        string name,
        int expectedRowVersion,
        DateTimeOffset updatedAt);

    DatabaseQueryVersionRecord? GetVersion(
        string organizationId,
        string queryId,
        int version);

    IReadOnlyList<DatabaseQueryVersionRecord> ListVersions(
        string organizationId,
        string queryId);

    DatabaseQueryVersionRecord? CreateVersionFromLatest(
        string organizationId,
        string queryId,
        DateTimeOffset createdAt,
        string? overrideConnectionId = null,
        string? overrideProjectId = null,
        bool projectOverrideSpecified = false);

    DatabaseQueryVersionRecord? UpdateDraftVersion(
        string organizationId,
        string queryId,
        int version,
        DatabaseQueryVersionDraft draft,
        int expectedRowVersion,
        DateTimeOffset updatedAt,
        string? connectionId = null,
        string? projectId = null,
        bool projectOverrideSpecified = false);

    void RemoveQueryForRollback(string organizationId, string queryId);

    void RestoreDraftVersion(DatabaseQueryVersionRecord record);

    void RemoveVersionForRollback(string organizationId, string queryId, int version);

    void RestoreQueryRowVersion(
        string organizationId,
        string queryId,
        int rowVersion,
        string status,
        DateTimeOffset updatedAt);

    void RestoreQueryState(
        string organizationId,
        string queryId,
        string status,
        int? publishedVersion,
        int rowVersion,
        DateTimeOffset updatedAt,
        bool preservePublishedVersion = false);

    void RestoreQueryName(
        string organizationId,
        string queryId,
        string name,
        int rowVersion,
        DateTimeOffset updatedAt);

    void RestoreVersionState(
        string organizationId,
        string queryId,
        int version,
        string status,
        DateTimeOffset? publishedAt,
        DateTimeOffset? archivedAt);

    DatabaseSavedQueryRecord? ArchiveQuery(
        string organizationId,
        string queryId,
        int expectedRowVersion,
        DateTimeOffset updatedAt);

    DatabaseSavedQueryRecord? DeleteQuery(
        string organizationId,
        string queryId,
        int expectedRowVersion,
        DateTimeOffset deletedAt);

    DatabaseQueryVersionRecord? PublishVersion(
        string organizationId,
        string queryId,
        int version,
        int expectedRowVersion,
        DateTimeOffset publishedAt);

    DatabaseQueryVersionRecord? ArchiveVersion(
        string organizationId,
        string queryId,
        int version,
        int expectedRowVersion,
        DateTimeOffset archivedAt);

    bool TryGetIdempotency(
        string organizationId,
        string key,
        out DatabaseIdempotencyRecord record);

    void SaveIdempotency(DatabaseIdempotencyRecord record);

    int PurgeIdempotencyBefore(DateTimeOffset cutoff);

    int DisableAllForRestore(DateTimeOffset now);

    int PurgeOrganization(string organizationId);

    int PurgeAllData();
}

/// <summary>Aggregate-oriented asynchronous connection repository contract.</summary>
public interface IDatabasesConnectionRepository
{
    Task<DatabaseConnectionRecord> CreateAsync(
        DatabaseConnectionRecord record,
        CancellationToken cancellationToken);

    Task<DatabaseConnectionRecord?> GetAsync(
        string organizationId,
        string connectionId,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<DatabaseConnectionRecord>> ListAsync(
        string organizationId,
        bool includeDeleted,
        CancellationToken cancellationToken);

    Task<DatabaseConnectionRecord?> UpdateAsync(
        string organizationId,
        string connectionId,
        DatabaseConnectionUpdate update,
        int expectedVersion,
        DateTimeOffset updatedAt,
        CancellationToken cancellationToken);

    Task<DatabaseConnectionRecord?> TouchAsync(
        string organizationId,
        string connectionId,
        int expectedVersion,
        DateTimeOffset updatedAt,
        CancellationToken cancellationToken);

    Task<DatabaseConnectionRecord?> SetVerifiedAsync(
        string organizationId,
        string connectionId,
        DateTimeOffset verifiedAt,
        CancellationToken cancellationToken);

    Task<DatabaseConnectionRecord?> DeleteAsync(
        string organizationId,
        string connectionId,
        int expectedVersion,
        DateTimeOffset deletedAt,
        CancellationToken cancellationToken);

    Task RestoreAsync(
        DatabaseConnectionRecord record,
        CancellationToken cancellationToken);

    Task RemoveForRollbackAsync(
        string organizationId,
        string connectionId,
        CancellationToken cancellationToken);

    Task<bool> HasPublishedQueriesAsync(
        string organizationId,
        string connectionId,
        CancellationToken cancellationToken);

    Task<int> DisableAllForRestoreAsync(
        DateTimeOffset now,
        CancellationToken cancellationToken);
}

/// <summary>Aggregate-oriented asynchronous saved-query/version repository contract.</summary>
public interface IDatabasesSavedQueryRepository
{
    Task<DatabaseSavedQueryRecord> CreateWithDraftAsync(
        DatabaseSavedQueryRecord query,
        DatabaseQueryVersionDraft draft,
        DateTimeOffset createdAt,
        CancellationToken cancellationToken);

    Task<DatabaseSavedQueryRecord?> GetAsync(
        string organizationId,
        string queryId,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<DatabaseSavedQueryRecord>> ListAsync(
        string organizationId,
        bool includeDeleted,
        CancellationToken cancellationToken);

    Task<DatabaseSavedQueryRecord?> UpdateNameAsync(
        string organizationId,
        string queryId,
        string name,
        int expectedRowVersion,
        DateTimeOffset updatedAt,
        CancellationToken cancellationToken);

    Task<DatabaseQueryVersionRecord?> GetVersionAsync(
        string organizationId,
        string queryId,
        int version,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<DatabaseQueryVersionRecord>> ListVersionsAsync(
        string organizationId,
        string queryId,
        CancellationToken cancellationToken);

    Task<DatabaseQueryVersionRecord?> CreateVersionFromLatestAsync(
        string organizationId,
        string queryId,
        DateTimeOffset createdAt,
        string? overrideConnectionId,
        string? overrideProjectId,
        bool projectOverrideSpecified,
        CancellationToken cancellationToken);

    Task<DatabaseQueryVersionRecord?> UpdateDraftVersionAsync(
        string organizationId,
        string queryId,
        int version,
        DatabaseQueryVersionDraft draft,
        int expectedRowVersion,
        DateTimeOffset updatedAt,
        string? connectionId,
        string? projectId,
        bool projectOverrideSpecified,
        CancellationToken cancellationToken);

    Task<DatabaseQueryVersionRecord?> PublishVersionAsync(
        string organizationId,
        string queryId,
        int version,
        int expectedRowVersion,
        DateTimeOffset publishedAt,
        CancellationToken cancellationToken);

    Task<DatabaseQueryVersionRecord?> ArchiveVersionAsync(
        string organizationId,
        string queryId,
        int version,
        int expectedRowVersion,
        DateTimeOffset archivedAt,
        CancellationToken cancellationToken);

    Task<DatabaseSavedQueryRecord?> ArchiveQueryAsync(
        string organizationId,
        string queryId,
        int expectedRowVersion,
        DateTimeOffset updatedAt,
        CancellationToken cancellationToken);

    Task<DatabaseSavedQueryRecord?> DeleteQueryAsync(
        string organizationId,
        string queryId,
        int expectedRowVersion,
        DateTimeOffset deletedAt,
        CancellationToken cancellationToken);

    Task RemoveQueryForRollbackAsync(
        string organizationId,
        string queryId,
        CancellationToken cancellationToken);

    Task RestoreDraftVersionAsync(
        DatabaseQueryVersionRecord record,
        CancellationToken cancellationToken);

    Task RemoveVersionForRollbackAsync(
        string organizationId,
        string queryId,
        int version,
        CancellationToken cancellationToken);

    Task RestoreQueryRowVersionAsync(
        string organizationId,
        string queryId,
        int rowVersion,
        string status,
        DateTimeOffset updatedAt,
        CancellationToken cancellationToken);

    Task RestoreQueryStateAsync(
        string organizationId,
        string queryId,
        string status,
        int? publishedVersion,
        int rowVersion,
        DateTimeOffset updatedAt,
        bool preservePublishedVersion,
        CancellationToken cancellationToken);

    Task RestoreQueryNameAsync(
        string organizationId,
        string queryId,
        string name,
        int rowVersion,
        DateTimeOffset updatedAt,
        CancellationToken cancellationToken);

    Task RestoreVersionStateAsync(
        string organizationId,
        string queryId,
        int version,
        string status,
        DateTimeOffset? publishedAt,
        DateTimeOffset? archivedAt,
        CancellationToken cancellationToken);
}

public interface IDatabasesIdempotencyRepository
{
    Task<DatabaseIdempotencyRecord?> FindAsync(
        string organizationId,
        string key,
        CancellationToken cancellationToken);

    Task SaveAsync(
        DatabaseIdempotencyRecord record,
        CancellationToken cancellationToken);

    Task<int> PurgeBeforeAsync(
        DateTimeOffset cutoff,
        CancellationToken cancellationToken);
}

public interface IDatabasesAdministrationRepository
{
    Task<IReadOnlyList<DatabaseConnectionRecord>> ListAllConnectionsAsync(
        CancellationToken cancellationToken);

    Task<IReadOnlyList<DatabaseMigrationRecord>> AppliedMigrationsAsync(
        CancellationToken cancellationToken);

    Task<int> PurgeOrganizationAsync(
        string organizationId,
        CancellationToken cancellationToken);

    Task<int> PurgeAllDataAsync(CancellationToken cancellationToken);
}

public sealed record DatabasePageRequest(int Limit = 50, int Offset = 0)
{
    public const int MaxLimit = 200;

    public int NormalizedLimit =>
        Limit is < 1 or > MaxLimit
            ? throw new DatabaseValidationException($"limit must be between 1 and {MaxLimit}.")
            : Limit;

    public int NormalizedOffset =>
        Offset < 0
            ? throw new DatabaseValidationException("offset must not be negative.")
            : Offset;
}

public sealed record DatabasePageResult<T>(
    IReadOnlyList<T> Items,
    int Offset,
    int Limit,
    bool HasMore);

public sealed record DatabaseConnectionSummary(
    string OrganizationId,
    string ConnectionId,
    string Name,
    string Engine,
    string Status,
    int Version,
    DateTimeOffset UpdatedAt);

public sealed record DatabaseSavedQuerySummary(
    string OrganizationId,
    string QueryId,
    string Name,
    string ConnectionId,
    string Status,
    int? PublishedVersion,
    string? ProjectId,
    int RowVersion,
    DateTimeOffset UpdatedAt);

public sealed record DatabaseQueryVersionSummary(
    string OrganizationId,
    string QueryId,
    int Version,
    string Status,
    string ConnectionId,
    string? ProjectId,
    DateTimeOffset CreatedAt,
    DateTimeOffset? PublishedAt,
    DateTimeOffset? ArchivedAt);

public sealed record DatabaseConnectionListFilter(bool IncludeDeleted = false);

public sealed record DatabaseSavedQueryListFilter(
    bool IncludeDeleted = false,
    string? ConnectionId = null);

/// <summary>Bounded, deterministic read models for list use cases.</summary>
public interface IDatabasesReadQueries
{
    Task<DatabasePageResult<DatabaseConnectionSummary>> ListConnectionsAsync(
        string organizationId,
        DatabaseConnectionListFilter filter,
        DatabasePageRequest page,
        CancellationToken cancellationToken);

    Task<DatabasePageResult<DatabaseSavedQuerySummary>> ListQueriesAsync(
        string organizationId,
        DatabaseSavedQueryListFilter filter,
        DatabasePageRequest page,
        CancellationToken cancellationToken);

    Task<DatabasePageResult<DatabaseQueryVersionSummary>> ListVersionsAsync(
        string organizationId,
        string queryId,
        DatabasePageRequest page,
        CancellationToken cancellationToken);
}

/// <summary>Module-owned transaction port for multi-aggregate operations.</summary>
public interface IDatabasesTransactionRunner
{
    Task<T> ExecuteAsync<T>(
        Func<CancellationToken, Task<T>> operation,
        CancellationToken cancellationToken);
}
