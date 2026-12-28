using System.Diagnostics;
using System.Text.Json;
using StoryForge.App.Audit;
using StoryForge.App.Security;
using StoryForge.Databases;

namespace StoryForge.App.Web.Databases;

internal sealed partial class DatabaseQueryService
{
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
        var sqliteTarget = ResolveTargetPolicy(request.OrganizationId, config);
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
        DatabaseAdapterExecutionResult adapterResult;
        try
        {
            using var lease = await _gates.AcquireAsync(
                    request.OrganizationId,
                    connection.ConnectionId,
                    connection.Version,
                    config.IsSqlite ? DatabaseLimits.MaxSqlitePoolConnections : 5,
                    !config.IsSqlite,
                    TimeSpan.FromSeconds(DatabaseLimits.ConnectionOpenTimeoutSeconds),
                    cancellationToken)
                .ConfigureAwait(false);
            var secret = await ResolveSecretIfNeededAsync(
                    request.OrganizationId,
                    connection,
                    config,
                    lease.CancellationToken)
                .ConfigureAwait(false);
            var adapterConnection = await BuildAdapterConnectionAsync(
                    request.OrganizationId,
                    connection,
                    config,
                    sqliteTarget,
                    lease.CancellationToken)
                .ConfigureAwait(false);
            adapterResult = await adapter.ExecuteAsync(
                    new DatabaseAdapterExecutionRequest(
                        adapterConnection,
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
}
