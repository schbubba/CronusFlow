using System.Diagnostics;
using System.Text.Json;
using StoryForge.App.Audit;
using StoryForge.App.Security;
using StoryForge.Databases;

namespace StoryForge.App.Web.Databases;

internal static class DatabaseQueryExecutionUses
{
    public const string Test = "test";
    public const string Workflow = "workflow";
    public const string Reporting = "reporting";

    public static IReadOnlyList<string> All { get; } =
        [Test, Workflow, Reporting];
}

internal sealed record DatabaseVerificationResult(
    string ConnectionId,
    string Outcome,
    string? ErrorCode,
    int DurationMs);

internal sealed record DatabaseQueryExecutionRequest(
    string OrganizationId,
    string? ProjectId,
    string ConnectionId,
    string QueryId,
    int? QueryVersion,
    string Use,
    RbacPrincipal Principal,
    JsonElement? Parameters = null,
    int? RowLimit = null,
    string? ExpectedDescriptorHash = null,
    int? TimeoutSeconds = null,
    string? RequestId = null,
    string? RunId = null);

internal sealed record DatabaseQueryResult(
    string OrganizationId,
    string? ProjectId,
    string QueryId,
    int QueryVersion,
    string ConnectionId,
    string DescriptorHash,
    DatabaseQueryDescriptor Descriptor,
    IReadOnlyList<IReadOnlyDictionary<string, object?>> Rows,
    int RowCount,
    bool Truncated,
    long ByteCount,
    int DurationMs);

/// <summary>
/// The single host execution path for approved saved queries. It composes the
/// connection/version records, RBAC authority, file/egress policy, adapter,
/// caps, cancellation, and mandatory execution audit.
/// </summary>
internal sealed partial class DatabaseQueryService
{
    private readonly IDatabasesStore _store;
    private readonly RbacService _rbac;
    private readonly DatabasePathPolicy _pathPolicy;
    private readonly DatabaseEgressPolicy _egressPolicy;
    private readonly IDatabaseSecretVault _vault;
    private readonly AuditTrail? _audit;
    private readonly IReadOnlyDictionary<string, IDatabaseAdapter> _adapters;
    private readonly DatabaseExecutionGates _gates = new();

    public DatabaseQueryService(
        IDatabasesStore store,
        RbacService rbac,
        DatabasePathPolicy pathPolicy,
        DatabaseEgressPolicy egressPolicy,
        IDatabaseSecretVault vault,
        AuditTrail? audit,
        IEnumerable<IDatabaseAdapter>? adapters = null,
        TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(rbac);
        ArgumentNullException.ThrowIfNull(pathPolicy);
        ArgumentNullException.ThrowIfNull(egressPolicy);
        ArgumentNullException.ThrowIfNull(vault);
        _ = time;
        _store = store;
        _rbac = rbac;
        _pathPolicy = pathPolicy;
        _egressPolicy = egressPolicy;
        _vault = vault;
        _audit = audit;
        var list = adapters?.ToArray()
            ??
            [
                new SqliteDatabaseAdapter(),
                new PostgresqlDatabaseAdapter(),
                new SqlServerDatabaseAdapter(),
            ];
        var dictionary = new Dictionary<string, IDatabaseAdapter>(StringComparer.Ordinal);
        foreach (var adapter in list)
        {
            if (!dictionary.TryAdd(adapter.Engine, adapter))
            {
                throw new ArgumentException("Only one adapter may be registered per engine.", nameof(adapters));
            }
        }

        _adapters = dictionary;
    }

    public void CancelConnection(string organizationId, string connectionId)
    {
        _gates.CancelConnection(organizationId, connectionId);
        DisposeAdapterPools(control => control.DisposePools(organizationId, connectionId));
    }

    public void RetireConnectionPools(string organizationId, string connectionId) =>
        DisposeAdapterPools(control => control.DisposePools(organizationId, connectionId));

    public void CancelOrganization(string organizationId)
    {
        _gates.CancelOrganization(organizationId);
        DisposeAdapterPools(control => control.DisposePoolsForOrganization(organizationId));
    }

    private void DisposeAdapterPools(Action<IDatabaseAdapterPoolControl> dispose)
    {
        foreach (var adapter in _adapters.Values)
        {
            if (adapter is not IDatabaseAdapterPoolControl control)
            {
                continue;
            }

            try
            {
                dispose(control);
            }
            catch
            {
                // Pool cleanup is best effort; active leases still release their gate.
            }
        }
    }

    public async Task<DatabaseVerificationResult> VerifyAsync(
        string organizationId,
        string connectionId,
        RbacPrincipal principal,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(principal);
        RequireHumanOrganizationPermission(
            principal,
            organizationId,
            RbacPermissions.DatabasesManage);
        var connection = LoadActiveConnection(organizationId, connectionId);
        var config = ParseConnectionConfig(connection);
        var sqliteTarget = ResolveTargetPolicy(organizationId, config);
        var adapter = GetAdapter(config);
        try
        {
            using var lease = await _gates.AcquireAsync(
                    organizationId,
                    connection.ConnectionId,
                    connection.Version,
                    config.IsSqlite ? DatabaseLimits.MaxSqlitePoolConnections : 5,
                    !config.IsSqlite,
                    TimeSpan.FromSeconds(DatabaseLimits.ConnectionOpenTimeoutSeconds),
                    cancellationToken)
                .ConfigureAwait(false);
            var secret = await ResolveSecretIfNeededAsync(
                    organizationId,
                    connection,
                    config,
                    lease.CancellationToken)
                .ConfigureAwait(false);
            var adapterConnection = await BuildAdapterConnectionAsync(
                    organizationId,
                    connection,
                    config,
                    sqliteTarget,
                    lease.CancellationToken)
                .ConfigureAwait(false);
            var result = await adapter.VerifyAsync(
                    adapterConnection,
                    secret,
                    lease.CancellationToken)
                .ConfigureAwait(false);
            return new DatabaseVerificationResult(
                connectionId,
                result.Outcome,
                null,
                result.DurationMs);
        }
        catch (DatabaseException)
        {
            throw;
        }
        catch (TimeoutException)
        {
            throw DeadlineError();
        }
        catch (OperationCanceledException)
        {
            throw CancelledError();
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
        string organizationId,
        string connectionId,
        RbacPrincipal principal,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(principal);
        RequireHumanOrganizationPermission(
            principal,
            organizationId,
            RbacPermissions.DatabasesRead);
        var connection = LoadActiveConnection(organizationId, connectionId);
        var config = ParseConnectionConfig(connection);
        var sqliteTarget = ResolveTargetPolicy(organizationId, config);
        var adapter = GetAdapter(config);
        try
        {
            using var lease = await _gates.AcquireAsync(
                    organizationId,
                    connection.ConnectionId,
                    connection.Version,
                    config.IsSqlite ? DatabaseLimits.MaxSqlitePoolConnections : 5,
                    !config.IsSqlite,
                    TimeSpan.FromSeconds(DatabaseLimits.ConnectionOpenTimeoutSeconds),
                    cancellationToken)
                .ConfigureAwait(false);
            var secret = await ResolveSecretIfNeededAsync(
                    organizationId,
                    connection,
                    config,
                    lease.CancellationToken)
                .ConfigureAwait(false);
            var adapterConnection = await BuildAdapterConnectionAsync(
                    organizationId,
                    connection,
                    config,
                    sqliteTarget,
                    lease.CancellationToken)
                .ConfigureAwait(false);
            return await adapter.DiscoverSchemaAsync(
                    adapterConnection,
                    secret,
                    lease.CancellationToken)
                .ConfigureAwait(false);
        }
        catch (DatabaseException)
        {
            throw;
        }
        catch (TimeoutException)
        {
            throw DeadlineError();
        }
        catch (OperationCanceledException)
        {
            throw CancelledError();
        }
        catch (Exception)
        {
            throw new DatabaseException(
                502,
                DatabaseErrorCodes.ConnectionUnavailable,
                "The database schema could not be discovered.");
        }
    }

    public async Task<DatabaseQueryResult> ExecuteAsync(
        DatabaseQueryExecutionRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var audit = new ExecutionAuditInfo(request);
        var stopwatch = Stopwatch.StartNew();
        try
        {
            var result = await ExecuteCoreAsync(request, audit, stopwatch, cancellationToken)
                .ConfigureAwait(false);
            RecordExecutionAudit(
                audit,
                stopwatch,
                outcome: "success",
                errorCode: null,
                rowCount: result.RowCount,
                byteCount: result.ByteCount,
                truncated: result.Truncated);
            return result;
        }
        catch (DatabaseException exception)
        {
            if (_audit is not null && exception.Code != DatabaseErrorCodes.AuditUnavailable)
            {
                RecordExecutionAudit(
                    audit,
                    stopwatch,
                    outcome: "failure",
                    errorCode: exception.Code,
                    rowCount: 0,
                    byteCount: 0,
                    truncated: false);
            }

            throw;
        }
        catch (TimeoutException)
        {
            var safe = DeadlineError();
            if (_audit is not null)
            {
                RecordExecutionAudit(
                    audit,
                    stopwatch,
                    outcome: "failure",
                    errorCode: safe.Code,
                    rowCount: 0,
                    byteCount: 0,
                    truncated: false);
            }

            throw safe;
        }
        catch (OperationCanceledException)
        {
            var safe = CancelledError();
            if (_audit is not null)
            {
                RecordExecutionAudit(
                    audit,
                    stopwatch,
                    outcome: "failure",
                    errorCode: safe.Code,
                    rowCount: 0,
                    byteCount: 0,
                    truncated: false);
            }

            throw safe;
        }
        catch (Exception)
        {
            var safe = new DatabaseException(
                502,
                DatabaseErrorCodes.ConnectionUnavailable,
                "The database query failed.");
            if (_audit is not null)
            {
                RecordExecutionAudit(
                    audit,
                    stopwatch,
                    outcome: "failure",
                    errorCode: safe.Code,
                    rowCount: 0,
                    byteCount: 0,
                    truncated: false);
            }

            throw safe;
        }
    }
}
