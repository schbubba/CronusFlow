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
    private readonly DatabasesStore _store;
    private readonly RbacService _rbac;
    private readonly DatabasePathPolicy _pathPolicy;
    private readonly DatabaseEgressPolicy _egressPolicy;
    private readonly IDatabaseSecretVault _vault;
    private readonly AuditTrail? _audit;
    private readonly IReadOnlyDictionary<string, IDatabaseAdapter> _adapters;
    private readonly DatabaseExecutionGates _gates = new();

    public DatabaseQueryService(
        DatabasesStore store,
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
        var list = adapters?.ToArray() ?? [new SqliteDatabaseAdapter()];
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
        var target = ResolveTargetPolicy(organizationId, config);
        var adapter = GetAdapter(config);
        var secret = await ResolveSecretIfNeededAsync(
                organizationId,
                connection,
                config,
                cancellationToken)
            .ConfigureAwait(false);
        DatabaseAdapterVerification result;
        try
        {
            result = await adapter.VerifyAsync(
                    new DatabaseAdapterConnection(config, target),
                    secret,
                    cancellationToken)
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
                "The database connection could not be verified.");
        }

        return new DatabaseVerificationResult(
            connectionId,
            result.Outcome,
            null,
            result.DurationMs);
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
        var target = ResolveTargetPolicy(organizationId, config);
        var adapter = GetAdapter(config);
        var secret = await ResolveSecretIfNeededAsync(
                organizationId,
                connection,
                config,
                cancellationToken)
            .ConfigureAwait(false);
        try
        {
            return await adapter.DiscoverSchemaAsync(
                    new DatabaseAdapterConnection(config, target),
                    secret,
                    cancellationToken)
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

    private async Task<DatabaseQueryResult> ExecuteCoreAsync(
        DatabaseQueryExecutionRequest request,
        ExecutionAuditInfo audit,
        Stopwatch stopwatch,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!DatabaseIds.IsSafeOrganizationId(request.OrganizationId)
            || !DatabaseIds.IsSafeId(request.ConnectionId)
            || !DatabaseIds.IsSafeId(request.QueryId)
            || (request.ProjectId is not null && !DatabaseIds.IsSafeId(request.ProjectId)))
        {
            throw new DatabaseValidationException("The database query request identifiers are not valid.");
        }

        var use = request.Use?.Trim().ToLowerInvariant() ?? string.Empty;
        if (!DatabaseQueryExecutionUses.All.Contains(use, StringComparer.Ordinal))
        {
            throw new DatabaseValidationException("The database query use is not valid.");
        }

        RequireExecuteAuthority(request.Principal, request.OrganizationId, use);
        var query = _store.GetQuery(request.OrganizationId, request.QueryId);
        if (query is null || query.Status == DatabaseQueryStatuses.Deleted)
        {
            throw new DatabaseNotFoundException("The saved query was not found.");
        }

        var version = SelectVersion(request, query, use);
        audit.QueryVersion = version.Version;
        if (!string.Equals(version.ConnectionId, request.ConnectionId, StringComparison.Ordinal)
            || !string.Equals(query.ConnectionId, request.ConnectionId, StringComparison.Ordinal))
        {
            throw new DatabasePreconditionFailedException(
                "The saved query is pinned to a different database connection.");
        }

        if (query.ProjectId is not null
            && request.ProjectId is not null
            && !string.Equals(query.ProjectId, request.ProjectId, StringComparison.Ordinal))
        {
            throw new DatabasePreconditionFailedException(
                "The saved query is pinned to a different project scope.");
        }

        var effectiveProjectId = query.ProjectId ?? request.ProjectId;
        audit.ProjectId = effectiveProjectId;
        if (effectiveProjectId is not null)
        {
            RequireProjectScopeAuthority(
                request.Principal,
                request.OrganizationId,
                effectiveProjectId,
                use);
        }

        var connection = LoadActiveConnection(request.OrganizationId, request.ConnectionId);
        var config = ParseConnectionConfig(connection);
        var target = ResolveTargetPolicy(request.OrganizationId, config);
        var adapter = GetAdapter(config);
        var validation = await adapter.ValidateQueryAsync(version, config, cancellationToken)
            .ConfigureAwait(false);
        var descriptor = validation.Descriptor;
        if (!string.Equals(descriptor.DescriptorHash, version.DescriptorHash, StringComparison.Ordinal)
            || (request.ExpectedDescriptorHash is not null
                && !string.Equals(
                    request.ExpectedDescriptorHash,
                    version.DescriptorHash,
                    StringComparison.Ordinal)))
        {
            throw new DatabasePreconditionFailedException(
                "The saved query descriptor no longer matches the pinned version.");
        }

        if (use is DatabaseQueryExecutionUses.Workflow or DatabaseQueryExecutionUses.Reporting
            && !descriptor.AllowedUses.Contains(use, StringComparer.Ordinal))
        {
            throw new DatabaseValidationException(
                "The saved query is not enabled for this use.",
                DatabaseErrorCodes.QueryBlocked);
        }

        if (use == DatabaseQueryExecutionUses.Workflow
            && descriptor.Columns.Any(column =>
                column.Sensitivity is not (DatabaseSensitivities.Public or DatabaseSensitivities.Internal)))
        {
            throw new DatabaseValidationException(
                "Workflow use permits only public and internal columns.",
                DatabaseErrorCodes.QueryBlocked);
        }

        var suppliedParameters = request.Parameters
            ?? EmptyParameters();
        var typedParameters = BuildTypedParameters(descriptor.Parameters, suppliedParameters);
        var rowLimit = EffectiveRowLimit(record: version, request.RowLimit, use);
        var byteLimit = use switch
        {
            DatabaseQueryExecutionUses.Test => DatabaseLimits.MaxPreviewBytes,
            DatabaseQueryExecutionUses.Workflow => DatabaseLimits.MaxWorkflowBytes,
            _ => DatabaseLimits.MaxResultBytes,
        };
        var timeoutSeconds = EffectiveTimeout(version, request.TimeoutSeconds);

        PreflightAudit();
        using var lease = await _gates.AcquireAsync(
                request.OrganizationId,
                connection.ConnectionId,
                connection.Version,
                config.IsSqlite ? DatabaseLimits.MaxSqlitePoolConnections : 5,
                TimeSpan.FromSeconds(DatabaseLimits.ConnectionOpenTimeoutSeconds),
                cancellationToken)
            .ConfigureAwait(false);
        var secret = await ResolveSecretIfNeededAsync(
                request.OrganizationId,
                connection,
                config,
                lease.CancellationToken)
            .ConfigureAwait(false);
        target = ResolveTargetPolicy(request.OrganizationId, config);
        DatabaseAdapterExecutionResult adapterResult;
        try
        {
            adapterResult = await adapter.ExecuteAsync(
                    new DatabaseAdapterExecutionRequest(
                        new DatabaseAdapterConnection(config, target),
                        version.SqlText,
                        descriptor.Columns,
                        typedParameters,
                        rowLimit,
                        byteLimit,
                        timeoutSeconds),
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
                "The database query failed.");
        }

        var projectedRows = ProjectRows(
            adapterResult.Rows,
            descriptor.Columns,
            byteLimit,
            out var byteCount);
        if (projectedRows.Count > rowLimit)
        {
            throw new DatabaseException(
                413,
                DatabaseErrorCodes.ResultTooLarge,
                "The query result exceeds the allowed row limit.");
        }

        return new DatabaseQueryResult(
            request.OrganizationId,
            effectiveProjectId,
            request.QueryId,
            version.Version,
            connection.ConnectionId,
            version.DescriptorHash,
            descriptor,
            projectedRows,
            projectedRows.Count,
            adapterResult.Truncated,
            byteCount,
            (int)Math.Min(int.MaxValue, stopwatch.ElapsedMilliseconds));
    }

    private DatabaseQueryVersionRecord SelectVersion(
        DatabaseQueryExecutionRequest request,
        DatabaseSavedQueryRecord query,
        string use)
    {
        if (use == DatabaseQueryExecutionUses.Test)
        {
            if (query.Status == DatabaseQueryStatuses.Archived)
            {
                throw new DatabaseException(
                    409,
                    DatabaseErrorCodes.Disabled,
                    "The saved query is archived.");
            }

            var requested = request.QueryVersion
                ?? query.PublishedVersion
                ?? _store.ListVersions(request.OrganizationId, request.QueryId)
                    .OrderByDescending(item => item.Version)
                    .FirstOrDefault()?.Version;
            if (requested is null)
            {
                throw new DatabaseNotFoundException("The saved query version was not found.");
            }

            var version = _store.GetVersion(
                    request.OrganizationId,
                    request.QueryId,
                    requested.Value)
                ?? throw new DatabaseNotFoundException("The saved query version was not found.");
            if (version.Status == DatabaseQueryVersionStatuses.Archived)
            {
                throw new DatabaseException(
                    409,
                    DatabaseErrorCodes.Disabled,
                    "The saved query version is archived.");
            }

            return version;
        }

        if (query.Status != DatabaseQueryStatuses.Active
            || query.PublishedVersion is null)
        {
            throw new DatabaseException(
                409,
                DatabaseErrorCodes.Disabled,
                "The saved query is not active.");
        }

        var requestedVersion = request.QueryVersion ?? query.PublishedVersion.Value;
        if (requestedVersion != query.PublishedVersion.Value)
        {
            throw new DatabasePreconditionFailedException(
                "The saved query version is not the active published version.");
        }

        var published = _store.GetVersion(
                request.OrganizationId,
                request.QueryId,
                requestedVersion)
            ?? throw new DatabaseNotFoundException("The saved query version was not found.");
        if (published.Status != DatabaseQueryVersionStatuses.Published)
        {
            throw new DatabasePreconditionFailedException(
                "The saved query version is not published.");
        }

        return published;
    }

    private void RequireHumanOrganizationPermission(
        RbacPrincipal principal,
        string organizationId,
        string permission)
    {
        if (!DatabaseIds.IsSafeOrganizationId(organizationId)
            || !_rbac.IsActive(principal)
            || !principal.IsUser
            || principal.IsAgent
            || !_rbac.CanSeeOrganization(principal, organizationId)
            || !_rbac.HasOrganizationPermission(principal, organizationId, permission))
        {
            throw Forbidden();
        }
    }

    private void RequireExecuteAuthority(
        RbacPrincipal principal,
        string organizationId,
        string use)
    {
        if (!_rbac.IsActive(principal)
            || principal.IsAgent
            || !_rbac.CanSeeOrganization(principal, organizationId)
            || !_rbac.HasOrganizationPermission(
                principal,
                organizationId,
                RbacPermissions.DatabasesExecute))
        {
            throw Forbidden();
        }

        if (use is DatabaseQueryExecutionUses.Test or DatabaseQueryExecutionUses.Reporting
            && !principal.IsUser)
        {
            throw Forbidden();
        }
    }

    private void RequireProjectScopeAuthority(
        RbacPrincipal principal,
        string organizationId,
        string projectId,
        string use)
    {
        var project = _rbac.GetProject(projectId);
        if (project is null
            || !string.Equals(
                RbacService.EffectiveOrganizationId(project),
                organizationId,
                StringComparison.Ordinal))
        {
            throw new DatabaseNotFoundException("The database query project scope was not found.");
        }

        var permission = use switch
        {
            DatabaseQueryExecutionUses.Workflow => RbacPermissions.WorkflowExecute,
            DatabaseQueryExecutionUses.Reporting => RbacPermissions.ReportingGenerate,
            _ => RbacPermissions.ProjectRead,
        };
        if (!_rbac.HasProjectPermission(principal, projectId, permission))
        {
            throw Forbidden();
        }
    }

    private DatabaseConnectionRecord LoadActiveConnection(
        string organizationId,
        string connectionId)
    {
        var record = _store.GetConnection(organizationId, connectionId);
        if (record is null || record.Status == DatabaseConnectionStatuses.Deleted)
        {
            throw new DatabaseNotFoundException("The database connection was not found.");
        }

        if (record.Status != DatabaseConnectionStatuses.Active)
        {
            throw new DatabaseException(
                409,
                DatabaseErrorCodes.Disabled,
                "The database connection is disabled.");
        }

        return record;
    }

    private static DatabaseConnectionConfig ParseConnectionConfig(
        DatabaseConnectionRecord connection)
    {
        var config = DatabaseConnectionConfig.Parse(connection.ConfigJson);
        if (!DatabaseEngines.IsValid(config.Engine))
        {
            throw new DatabaseException(
                400,
                DatabaseErrorCodes.UnsupportedEngine,
                "The database connection engine is not supported.");
        }

        return config;
    }

    private string? ResolveTargetPolicy(
        string organizationId,
        DatabaseConnectionConfig config)
    {
        if (config.IsSqlite)
        {
            return _pathPolicy.ResolveSqlitePath(organizationId, config);
        }

        _egressPolicy.ValidateTargetConfiguration(organizationId, config.Engine, config);
        return null;
    }

    private IDatabaseAdapter GetAdapter(DatabaseConnectionConfig config)
    {
        if (!_adapters.TryGetValue(config.Engine, out var adapter))
        {
            throw new DatabaseException(
                503,
                DatabaseErrorCodes.AdapterUnavailable,
                "The database adapter is not available in this build.");
        }

        adapter.ValidateConfiguration(config);
        return adapter;
    }

    private async Task<string?> ResolveSecretIfNeededAsync(
        string organizationId,
        DatabaseConnectionRecord connection,
        DatabaseConnectionConfig config,
        CancellationToken cancellationToken)
    {
        if (config.IsSqlite)
        {
            return null;
        }

        if (connection.SecretReference is null
            || !DatabaseSecretReferences.IsValidFor(
                connection.SecretReference,
                organizationId,
                connection.ConnectionId))
        {
            throw new DatabaseException(
                409,
                DatabaseErrorCodes.SecretMissing,
                "The database connection has no managed secret reference.");
        }

        try
        {
            return await _vault.ResolveAsync(
                    organizationId,
                    connection.ConnectionId,
                    cancellationToken)
                .ConfigureAwait(false)
                ?? throw new DatabaseException(
                    409,
                    DatabaseErrorCodes.SecretMissing,
                    "The database connection secret is missing.");
        }
        catch (DatabaseVaultException)
        {
            throw new DatabaseException(
                503,
                DatabaseErrorCodes.VaultUnavailable,
                "The credential vault is not available; the database operation was refused.");
        }
    }

    private void PreflightAudit()
    {
        if (_audit is null)
        {
            throw AuditUnavailableError();
        }

        try
        {
            _audit.RequireAvailable();
        }
        catch (AuditUnavailableException)
        {
            throw AuditUnavailableError();
        }
    }

    private void RecordExecutionAudit(
        ExecutionAuditInfo info,
        Stopwatch stopwatch,
        string outcome,
        string? errorCode,
        int rowCount,
        long byteCount,
        bool truncated)
    {
        if (_audit is null)
        {
            throw AuditUnavailableError();
        }

        var metadata = new
        {
            organizationId = Bound(info.OrganizationId, 128),
            projectId = info.ProjectId is null ? null : Bound(info.ProjectId, 128),
            queryId = Bound(info.QueryId, 128),
            queryVersion = info.QueryVersion,
            connectionId = Bound(info.ConnectionId, 128),
            use = info.Use,
            actorClass = info.ActorClass,
            outcome,
            rowCount,
            byteCount,
            durationMs = (int)Math.Min(int.MaxValue, stopwatch.ElapsedMilliseconds),
            truncated,
            errorCode,
        };
        var submission = new AuditEventSubmission(
            AuditContract.SchemaVersion,
            null,
            DatabasesAuditEvents.QueryExecuted,
            DatabasesAuditEvents.DatabaseCategory,
            DateTimeOffset.UtcNow,
            outcome == "success" ? "success" : "failure",
            outcome == "success" ? "info" : "warning",
            new AuditActorRef(
                info.ActorType,
                Bound(info.Principal.Id, 128),
                Bound(info.Principal.Id, 128)),
            null,
            new AuditTargetRef("database_query", Bound(info.QueryId, 128)),
            "execute",
            null,
            JsonSerializer.SerializeToElement(metadata, AuditContract.Json),
            new AuditSourceRef(
                AuditService.HostProducer,
                RequestId: info.RequestId,
                CorrelationId: info.RunId ?? info.RequestId));
        try
        {
            _audit.Record(submission);
        }
        catch (AuditUnavailableException)
        {
            throw AuditUnavailableError();
        }
        catch (Exception)
        {
            throw AuditUnavailableError();
        }
    }

    private static DatabaseException Forbidden() =>
        new(
            403,
            DatabaseErrorCodes.PrincipalDenied,
            "You do not have permission to execute this saved query.");

    private static DatabaseException DeadlineError() =>
        new(
            408,
            DatabaseErrorCodes.Deadline,
            "The database query exceeded its timeout.");

    private static DatabaseException CancelledError() =>
        new(
            408,
            DatabaseErrorCodes.Cancelled,
            "The database query was cancelled.");

    private static DatabaseException AuditUnavailableError() =>
        new(
            503,
            DatabaseErrorCodes.AuditUnavailable,
            "The audit store is not available; the database query was refused.");

    private static string Bound(string? value, int maxLength)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        return value.Length <= maxLength ? value : value[..maxLength];
    }

    private sealed class ExecutionAuditInfo
    {
        public ExecutionAuditInfo(DatabaseQueryExecutionRequest request)
        {
            OrganizationId = request.OrganizationId;
            ProjectId = request.ProjectId;
            QueryId = request.QueryId;
            QueryVersion = request.QueryVersion;
            ConnectionId = request.ConnectionId;
            Use = request.Use;
            RequestId = request.RequestId;
            RunId = request.RunId;
            Principal = request.Principal;
            ActorType = request.Principal.IsUser
                ? "human"
                : request.Principal.IsAgent ? "agent" : "service";
            ActorClass = ActorType;
        }

        public string OrganizationId { get; }

        public string? ProjectId { get; set; }

        public string QueryId { get; }

        public int? QueryVersion { get; set; }

        public string ConnectionId { get; }

        public string Use { get; }

        public string? RequestId { get; }

        public string? RunId { get; }

        public RbacPrincipal Principal { get; }

        public string ActorType { get; }

        public string ActorClass { get; }
    }
}
