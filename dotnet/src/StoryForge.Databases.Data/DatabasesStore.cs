using StoryForge.Data;
using StoryForge.Databases.Data;

namespace StoryForge.Databases;

/// <summary>
/// EF Core-backed implementation of the Databases metadata store. This class
/// remains a synchronous compatibility facade for current host/reporting callers;
/// each operation creates a bounded per-operation DbContext and delegates to the
/// asynchronous EF Core repository. New code should consume the module repository
/// contracts directly.
/// </summary>
public sealed class DatabasesStore : IDatabasesStore
{
    private readonly string _databasePath;
    private readonly object _gate = new();
    private readonly TrustedDataScopeSource _trustedScopes =
        DatabasesModuleDatabase.CreateHostTrustedScopeSource();

    public DatabasesStore(string databasePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        _databasePath = Path.GetFullPath(databasePath);
        Directory.CreateDirectory(Path.GetDirectoryName(_databasePath)!);
    }

    public string DatabasePath => _databasePath;

    public int SchemaVersion => DatabaseLimits.SchemaVersion;

    /// <summary>Ensures the database is migrated through the shared coordinator.</summary>
    public void Initialize()
    {
        lock (_gate)
        {
            var directory = Path.GetDirectoryName(_databasePath)
                ?? throw new InvalidOperationException("The database path has no directory.");
            var coordinator = new StoryForgeMigrationCoordinator(
                new StoryForgeDataOptions(StoryForgeDataProvider.Sqlite, directory));
            coordinator.MigrateAsync([DatabasesModuleDatabase.CreateDescriptor()], CancellationToken.None)
                .ConfigureAwait(false)
                .GetAwaiter()
                .GetResult();
        }
    }

    public IReadOnlyList<DatabaseMigrationRecord> AppliedMigrations() =>
        Read(repository => repository.AppliedMigrationsAsync(CancellationToken.None)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult());

    public DatabaseConnectionRecord CreateConnection(DatabaseConnectionRecord record) =>
        Write(repository => repository.CreateAsync(record, CancellationToken.None)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult());

    public DatabaseConnectionRecord? GetConnection(string organizationId, string connectionId) =>
        Read(repository => repository.GetAsync(organizationId, connectionId, CancellationToken.None)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult());

    public IReadOnlyList<DatabaseConnectionRecord> ListConnections(
        string organizationId,
        bool includeDeleted = false) =>
        Read(repository => repository.ListAsync(organizationId, includeDeleted, CancellationToken.None)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult());

    public IReadOnlyList<DatabaseConnectionRecord> ListAllConnections() =>
        Read(repository => repository.ListAllConnectionsAsync(CancellationToken.None)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult());

    public DatabaseConnectionRecord? UpdateConnection(
        string organizationId,
        string connectionId,
        DatabaseConnectionUpdate update,
        int expectedVersion,
        DateTimeOffset updatedAt) =>
        Write(repository => repository.UpdateAsync(
                organizationId,
                connectionId,
                update,
                expectedVersion,
                updatedAt,
                CancellationToken.None)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult());

    public DatabaseConnectionRecord? TouchConnection(
        string organizationId,
        string connectionId,
        int expectedVersion,
        DateTimeOffset updatedAt) =>
        Write(repository => repository.TouchAsync(
                organizationId,
                connectionId,
                expectedVersion,
                updatedAt,
                CancellationToken.None)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult());

    public DatabaseConnectionRecord? SetConnectionVerified(
        string organizationId,
        string connectionId,
        DateTimeOffset verifiedAt) =>
        Write(repository => repository.SetVerifiedAsync(
                organizationId,
                connectionId,
                verifiedAt,
                CancellationToken.None)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult());

    public DatabaseConnectionRecord? DeleteConnection(
        string organizationId,
        string connectionId,
        int expectedVersion,
        DateTimeOffset deletedAt) =>
        Write(repository => repository.DeleteAsync(
                organizationId,
                connectionId,
                expectedVersion,
                deletedAt,
                CancellationToken.None)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult());

    public void RestoreConnection(DatabaseConnectionRecord record) =>
        Write(repository => repository.RestoreAsync(record, CancellationToken.None)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult());

    public void RemoveConnectionForRollback(string organizationId, string connectionId) =>
        Write(repository => repository.RemoveForRollbackAsync(organizationId, connectionId, CancellationToken.None)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult());

    public bool HasPublishedQueriesForConnection(string organizationId, string connectionId) =>
        Read(repository => repository.HasPublishedQueriesAsync(organizationId, connectionId, CancellationToken.None)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult());

    public DatabaseSavedQueryRecord CreateQueryWithDraft(
        DatabaseSavedQueryRecord query,
        DatabaseQueryVersionDraft draft,
        DateTimeOffset createdAt) =>
        Write(repository => repository.CreateWithDraftAsync(query, draft, createdAt, CancellationToken.None)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult());

    public DatabaseSavedQueryRecord? GetQuery(string organizationId, string queryId) =>
        Read(repository => ((IDatabasesSavedQueryRepository)repository)
            .GetAsync(organizationId, queryId, CancellationToken.None)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult());

    public IReadOnlyList<DatabaseSavedQueryRecord> ListQueries(
        string organizationId,
        bool includeDeleted = false) =>
        Read(repository => ((IDatabasesSavedQueryRepository)repository)
            .ListAsync(organizationId, includeDeleted, CancellationToken.None)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult());

    public DatabaseSavedQueryRecord? UpdateQueryName(
        string organizationId,
        string queryId,
        string name,
        int expectedRowVersion,
        DateTimeOffset updatedAt) =>
        Write(repository => repository.UpdateNameAsync(
                organizationId,
                queryId,
                name,
                expectedRowVersion,
                updatedAt,
                CancellationToken.None)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult());

    public DatabaseQueryVersionRecord? GetVersion(
        string organizationId,
        string queryId,
        int version) =>
        Read(repository => repository.GetVersionAsync(organizationId, queryId, version, CancellationToken.None)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult());

    public IReadOnlyList<DatabaseQueryVersionRecord> ListVersions(
        string organizationId,
        string queryId) =>
        Read(repository => repository.ListVersionsAsync(organizationId, queryId, CancellationToken.None)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult());

    public DatabaseQueryVersionRecord? CreateVersionFromLatest(
        string organizationId,
        string queryId,
        DateTimeOffset createdAt,
        string? overrideConnectionId = null,
        string? overrideProjectId = null,
        bool projectOverrideSpecified = false) =>
        Write(repository => repository.CreateVersionFromLatestAsync(
                organizationId,
                queryId,
                createdAt,
                overrideConnectionId,
                overrideProjectId,
                projectOverrideSpecified,
                CancellationToken.None)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult());

    public DatabaseQueryVersionRecord? UpdateDraftVersion(
        string organizationId,
        string queryId,
        int version,
        DatabaseQueryVersionDraft draft,
        int expectedRowVersion,
        DateTimeOffset updatedAt,
        string? connectionId = null,
        string? projectId = null,
        bool projectOverrideSpecified = false) =>
        Write(repository => repository.UpdateDraftVersionAsync(
                organizationId,
                queryId,
                version,
                draft,
                expectedRowVersion,
                updatedAt,
                connectionId,
                projectId,
                projectOverrideSpecified,
                CancellationToken.None)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult());

    public void RemoveQueryForRollback(string organizationId, string queryId) =>
        Write(repository => repository.RemoveQueryForRollbackAsync(organizationId, queryId, CancellationToken.None)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult());

    public void RestoreDraftVersion(DatabaseQueryVersionRecord record) =>
        Write(repository => repository.RestoreDraftVersionAsync(record, CancellationToken.None)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult());

    public void RemoveVersionForRollback(string organizationId, string queryId, int version) =>
        Write(repository => repository.RemoveVersionForRollbackAsync(organizationId, queryId, version, CancellationToken.None)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult());

    public void RestoreQueryRowVersion(
        string organizationId,
        string queryId,
        int rowVersion,
        string status,
        DateTimeOffset updatedAt) =>
        Write(repository => repository.RestoreQueryRowVersionAsync(
                organizationId,
                queryId,
                rowVersion,
                status,
                updatedAt,
                CancellationToken.None)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult());

    public void RestoreQueryState(
        string organizationId,
        string queryId,
        string status,
        int? publishedVersion,
        int rowVersion,
        DateTimeOffset updatedAt,
        bool preservePublishedVersion = false) =>
        Write(repository => repository.RestoreQueryStateAsync(
                organizationId,
                queryId,
                status,
                publishedVersion,
                rowVersion,
                updatedAt,
                preservePublishedVersion,
                CancellationToken.None)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult());

    public void RestoreQueryName(
        string organizationId,
        string queryId,
        string name,
        int rowVersion,
        DateTimeOffset updatedAt) =>
        Write(repository => repository.RestoreQueryNameAsync(
                organizationId,
                queryId,
                name,
                rowVersion,
                updatedAt,
                CancellationToken.None)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult());

    public void RestoreVersionState(
        string organizationId,
        string queryId,
        int version,
        string status,
        DateTimeOffset? publishedAt,
        DateTimeOffset? archivedAt) =>
        Write(repository => repository.RestoreVersionStateAsync(
                organizationId,
                queryId,
                version,
                status,
                publishedAt,
                archivedAt,
                CancellationToken.None)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult());

    public DatabaseSavedQueryRecord? ArchiveQuery(
        string organizationId,
        string queryId,
        int expectedRowVersion,
        DateTimeOffset updatedAt) =>
        Write(repository => repository.ArchiveQueryAsync(
                organizationId,
                queryId,
                expectedRowVersion,
                updatedAt,
                CancellationToken.None)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult());

    public DatabaseSavedQueryRecord? DeleteQuery(
        string organizationId,
        string queryId,
        int expectedRowVersion,
        DateTimeOffset deletedAt) =>
        Write(repository => repository.DeleteQueryAsync(
                organizationId,
                queryId,
                expectedRowVersion,
                deletedAt,
                CancellationToken.None)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult());

    public DatabaseQueryVersionRecord? PublishVersion(
        string organizationId,
        string queryId,
        int version,
        int expectedRowVersion,
        DateTimeOffset publishedAt) =>
        Write(repository => repository.PublishVersionAsync(
                organizationId,
                queryId,
                version,
                expectedRowVersion,
                publishedAt,
                CancellationToken.None)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult());

    public DatabaseQueryVersionRecord? ArchiveVersion(
        string organizationId,
        string queryId,
        int version,
        int expectedRowVersion,
        DateTimeOffset archivedAt) =>
        Write(repository => repository.ArchiveVersionAsync(
                organizationId,
                queryId,
                version,
                expectedRowVersion,
                archivedAt,
                CancellationToken.None)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult());

    public bool TryGetIdempotency(
        string organizationId,
        string key,
        out DatabaseIdempotencyRecord record)
    {
        var stored = Read(repository => repository.FindAsync(organizationId, key, CancellationToken.None)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult());
        if (stored is null)
        {
            record = null!;
            return false;
        }

        record = stored;
        return true;
    }

    public void SaveIdempotency(DatabaseIdempotencyRecord record) =>
        Write(repository => repository.SaveAsync(record, CancellationToken.None)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult());

    public int PurgeIdempotencyBefore(DateTimeOffset cutoff) =>
        Write(repository => repository.PurgeBeforeAsync(cutoff, CancellationToken.None)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult());

    public int DisableAllForRestore(DateTimeOffset now) =>
        Write(repository => repository.DisableAllForRestoreAsync(now, CancellationToken.None)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult());

    public int PurgeOrganization(string organizationId) =>
        Write(repository => repository.PurgeOrganizationAsync(organizationId, CancellationToken.None)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult());

    public int PurgeAllData() =>
        Write(repository => repository.PurgeAllDataAsync(CancellationToken.None)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult());

    private T Read<T>(Func<DatabasesRepository, T> action)
    {
        lock (_gate)
        {
            using var context = DatabasesModuleDatabase.CreateDbContext(_databasePath);
            return action(new DatabasesRepository(context, _trustedScopes));
        }
    }

    private T Write<T>(Func<DatabasesRepository, T> action) => Read(action);

    private void Write(Action<DatabasesRepository> action)
    {
        lock (_gate)
        {
            using var context = DatabasesModuleDatabase.CreateDbContext(_databasePath);
            action(new DatabasesRepository(context, _trustedScopes));
        }
    }
}
