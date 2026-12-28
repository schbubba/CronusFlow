using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using StoryForge.App.Audit;
using StoryForge.App.Security;
using StoryForge.Conductor.Projects;
using StoryForge.Databases;

namespace StoryForge.App.Web.Databases;

/// <summary>
/// Organization-scoped database connection and saved-query management API.
/// Every route is human-only in the RBAC policy. Verify, schema and test routes
/// use the host read-only query service; unsupported engines return safe
/// adapter_unavailable errors.
/// </summary>
internal static class DatabasesEndpoints
{
    public static void Map(
        WebApplication app,
        DatabasesStore store,
        RbacService rbac,
        ProjectStore projects,
        AuditTrail? audit = null,
        IDatabaseSecretVault? secretVault = null,
        DatabaseHostPolicy? policy = null,
        DatabaseQueryService? queryService = null)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(rbac);
        ArgumentNullException.ThrowIfNull(projects);
        var group = app.MapGroup("/api/organizations/{organizationId}/databases");
        var recorder = new DatabasesAuditRecorder(audit);
        var vault = secretVault ?? new UnavailableDatabaseSecretVault();
        var hostPolicy = policy ?? DatabaseHostPolicy.Empty;
        var pathPolicy = new DatabasePathPolicy(hostPolicy);
        var egressPolicy = new DatabaseEgressPolicy(hostPolicy);
        var resolvedQueryService = queryService
            ?? CreateQueryService(store, rbac, audit, vault, hostPolicy);
        MapConnections(
            group, store, rbac, projects, recorder, vault, pathPolicy, egressPolicy, resolvedQueryService);
        MapQueries(group, store, rbac, projects, recorder, pathPolicy, egressPolicy, resolvedQueryService);
    }

    /// <summary>
    /// Builds the single host query runner so management routes, workflow
    /// steps and reporting providers share one bounded execution path.
    /// </summary>
    internal static DatabaseQueryService CreateQueryService(
        DatabasesStore store,
        RbacService rbac,
        AuditTrail? audit = null,
        IDatabaseSecretVault? secretVault = null,
        DatabaseHostPolicy? policy = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(rbac);
        var vault = secretVault ?? new UnavailableDatabaseSecretVault();
        var hostPolicy = policy ?? DatabaseHostPolicy.Empty;
        return new DatabaseQueryService(
            store,
            rbac,
            new DatabasePathPolicy(hostPolicy),
            new DatabaseEgressPolicy(hostPolicy),
            vault,
            audit,
            [new SqliteDatabaseAdapter()]);
    }

    private static void MapConnections(
        RouteGroupBuilder group,
        DatabasesStore store,
        RbacService rbac,
        ProjectStore projects,
        DatabasesAuditRecorder audit,
        IDatabaseSecretVault vault,
        DatabasePathPolicy pathPolicy,
        DatabaseEgressPolicy egressPolicy,
        DatabaseQueryService queryService)
    {
        _ = projects;
        group.MapGet("/connections", (string organizationId, int? limit, HttpContext context) =>
            DatabasesEndpointSupport.Execute(context, () =>
            {
                if (!DatabasesEndpointSupport.TryResolveScope(
                        context, rbac, organizationId, RbacPermissions.DatabasesRead,
                        out var scope, out var error))
                {
                    return error!;
                }

                var bounded = Math.Clamp(limit ?? 100, 1, 200);
                var items = store.ListConnections(scope.OrganizationId)
                    .Take(bounded)
                    .Select(DatabasesDtoMapper.ToDto)
                    .ToArray();
                return DatabasesEndpointSupport.Json(
                    new DatabaseConnectionListDto(items, items.Length));
            }));

        group.MapGet("/connections/{connectionId}", (
            string organizationId, string connectionId, HttpContext context) =>
            DatabasesEndpointSupport.Execute(context, () =>
            {
                if (!DatabasesEndpointSupport.TryResolveScope(
                        context, rbac, organizationId, RbacPermissions.DatabasesRead,
                        out _, out var error))
                {
                    return error!;
                }

                var record = LoadConnection(store, organizationId, connectionId);
                context.Response.Headers.ETag =
                    DatabasesEndpointSupport.Etag(record.ConnectionId, record.Version);
                return DatabasesEndpointSupport.Json(DatabasesDtoMapper.ToDto(record));
            }));

        group.MapPost("/connections", async (string organizationId, HttpContext context) =>
            await DatabasesEndpointSupport.ExecuteAsync(context, async () =>
            {
                if (!DatabasesEndpointSupport.TryResolveScope(
                        context, rbac, organizationId, RbacPermissions.DatabasesManage,
                        out var scope, out var error))
                {
                    return error!;
                }

                if (DatabasesEndpointSupport.RequireIdempotencyKey(context, out var key)
                    is { } keyError)
                {
                    return keyError;
                }

                var bodyBytes = await DatabasesEndpointSupport.ReadBodyAsync(context)
                    .ConfigureAwait(false);
                if (DatabasesEndpointSupport.TryReplay(context, store, scope, key, bodyBytes)
                    is { } replay)
                {
                    return replay;
                }

                if (!DatabasesEndpointSupport.TryParseObject(
                        context, bodyBytes, allowEmpty: false, out var body, out var parseError))
                {
                    return parseError!;
                }

                DatabasesEndpointSupport.RejectUnknownProperties(
                    body, "name", "engine", "config", "status");
                var name = DatabasesEndpointSupport.RequireString(body, "name");
                var engine = DatabasesEndpointSupport.RequireString(body, "engine")
                    .Trim().ToLowerInvariant();
                if (!DatabaseEngines.IsValid(engine))
                {
                    throw new DatabaseValidationException(
                        "engine must be sqlite, postgresql or sqlserver.",
                        DatabaseErrorCodes.UnsupportedEngine);
                }

                if (!body.TryGetProperty("config", out var configElement)
                    || configElement.ValueKind != JsonValueKind.Object)
                {
                    throw new DatabaseValidationException("config must be a JSON object.");
                }

                var config = DatabaseConnectionConfig.FromJson(configElement, engine);
                await ValidatePolicyForSaveAsync(
                        organizationId, config, pathPolicy, egressPolicy,
                        context.RequestAborted)
                    .ConfigureAwait(false);
                var status = (DatabasesEndpointSupport.OptionalString(body, "status")
                        ?? DatabaseConnectionStatuses.Active)
                    .Trim().ToLowerInvariant();
                if (!DatabaseConnectionStatuses.IsManageable(status))
                {
                    throw new DatabaseValidationException("status must be active or disabled.");
                }

                if (audit.Preflight() is { } unavailable)
                {
                    return unavailable;
                }

                var now = DateTimeOffset.UtcNow;
                var id = DatabaseIds.NewConnectionId();
                var record = new DatabaseConnectionRecord(
                    organizationId,
                    id,
                    name.Trim(),
                    engine,
                    status,
                    config.CanonicalJson,
                    DatabaseEngines.IsNetwork(engine)
                        ? DatabaseSecretReferences.For(organizationId, id)
                        : null,
                    1,
                    null,
                    now,
                    now,
                    null);
                var created = store.CreateConnection(record);
                audit.RecordMandatory(
                    context,
                    DatabasesAuditEvents.ConnectionCreated,
                    DatabasesAuditEvents.DatabaseCategory,
                    "create",
                    "database_connection",
                    created.ConnectionId,
                    ConnectionAuditMetadata(created, "created"),
                    rollback: () => store.RemoveConnectionForRollback(
                        organizationId, created.ConnectionId));
                var dto = DatabasesDtoMapper.ToDto(created);
                var json = DatabasesEndpointSupport.Serialize(dto);
                var location =
                    $"/api/organizations/{organizationId}/databases/connections/{created.ConnectionId}";
                context.Response.Headers.ETag =
                    DatabasesEndpointSupport.Etag(created.ConnectionId, created.Version);
                context.Response.Headers.Location = location;
                DatabasesEndpointSupport.SaveIdempotency(
                    store, scope, context, key, bodyBytes, StatusCodes.Status201Created,
                    json, location, created.ConnectionId);
                return DatabasesEndpointSupport.Json(dto, StatusCodes.Status201Created);
            }));

        group.MapPatch("/connections/{connectionId}", async (
            string organizationId, string connectionId, HttpContext context) =>
            await DatabasesEndpointSupport.ExecuteAsync(context, async () =>
            {
                if (!DatabasesEndpointSupport.TryResolveScope(
                        context, rbac, organizationId, RbacPermissions.DatabasesManage,
                        out var scope, out var error))
                {
                    return error!;
                }

                if (DatabasesEndpointSupport.RequireIdempotencyKey(context, out var key)
                    is { } keyError)
                {
                    return keyError;
                }

                var bodyBytes = await DatabasesEndpointSupport.ReadBodyAsync(context)
                    .ConfigureAwait(false);
                if (DatabasesEndpointSupport.TryReplay(context, store, scope, key, bodyBytes)
                    is { } replay)
                {
                    return replay;
                }

                if (!DatabasesEndpointSupport.TryParseObject(
                        context, bodyBytes, allowEmpty: false, out var body, out var parseError))
                {
                    return parseError!;
                }

                DatabasesEndpointSupport.RejectUnknownProperties(body, "name", "config", "status");
                var current = LoadConnection(store, organizationId, connectionId);
                if (DatabasesEndpointSupport.CheckIfMatch(
                        context,
                        DatabasesEndpointSupport.Etag(current.ConnectionId, current.Version))
                    is { } precondition)
                {
                    return precondition;
                }

                var name = DatabasesEndpointSupport.OptionalString(body, "name");
                if (name is not null)
                {
                    name = name.Trim();
                    if (name.Length is 0 or > DatabaseLimits.MaxNameLength)
                    {
                        throw new DatabaseValidationException(
                            "name must be 1 to 120 printable characters.");
                    }
                }

                string? configJson = null;
                if (body.TryGetProperty("config", out var configElement)
                    && configElement.ValueKind != JsonValueKind.Null)
                {
                    if (configElement.ValueKind != JsonValueKind.Object)
                    {
                        throw new DatabaseValidationException("config must be a JSON object.");
                    }

                    var config = DatabaseConnectionConfig.FromJson(configElement, current.Engine);
                    var currentConfig = DatabaseConnectionConfig.Parse(current.ConfigJson);
                    if (currentConfig.IsSqlite != config.IsSqlite
                        || !string.Equals(currentConfig.TargetId, config.TargetId, StringComparison.Ordinal)
                        || !string.Equals(currentConfig.File, config.File, StringComparison.Ordinal)
                        || !string.Equals(currentConfig.Host, config.Host, StringComparison.Ordinal)
                        || currentConfig.Port != config.Port
                        || !string.Equals(currentConfig.Database, config.Database, StringComparison.Ordinal)
                        || !string.Equals(currentConfig.Username, config.Username, StringComparison.Ordinal)
                        || !string.Equals(currentConfig.TlsServerName, config.TlsServerName, StringComparison.Ordinal))
                    {
                        throw new DatabaseValidationException(
                            "Moving a connection to a different host, file or database requires a new connection id.");
                    }

                    await ValidatePolicyForSaveAsync(
                            organizationId, config, pathPolicy, egressPolicy,
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    configJson = config.CanonicalJson;
                }

                var status = DatabasesEndpointSupport.OptionalString(body, "status");
                if (status is not null)
                {
                    status = status.Trim().ToLowerInvariant();
                    if (!DatabaseConnectionStatuses.IsManageable(status))
                    {
                        throw new DatabaseValidationException("status must be active or disabled.");
                    }
                }

                if (audit.Preflight() is { } unavailable)
                {
                    return unavailable;
                }

                var updated = store.UpdateConnection(
                    organizationId,
                    connectionId,
                    new DatabaseConnectionUpdate(name, configJson, status),
                    current.Version,
                    DateTimeOffset.UtcNow)
                    ?? throw new DatabaseNotFoundException("The connection was not found.");
                var statusChanged = !string.Equals(current.Status, updated.Status, StringComparison.Ordinal);
                if (configJson is not null
                    || updated.Status == DatabaseConnectionStatuses.Disabled)
                {
                    queryService.CancelConnection(organizationId, connectionId);
                }

                var (eventType, action) = statusChanged
                    ? updated.Status == DatabaseConnectionStatuses.Disabled
                        ? (DatabasesAuditEvents.ConnectionDisabled, "disable")
                        : (DatabasesAuditEvents.ConnectionEnabled, "enable")
                    : (DatabasesAuditEvents.ConnectionUpdated, "update");
                audit.RecordMandatory(
                    context,
                    eventType,
                    DatabasesAuditEvents.DatabaseCategory,
                    action,
                    "database_connection",
                    updated.ConnectionId,
                    ConnectionAuditMetadata(updated, action),
                    rollback: () => store.RestoreConnection(current));
                var dto = DatabasesDtoMapper.ToDto(updated);
                var json = DatabasesEndpointSupport.Serialize(dto);
                context.Response.Headers.ETag =
                    DatabasesEndpointSupport.Etag(updated.ConnectionId, updated.Version);
                DatabasesEndpointSupport.SaveIdempotency(
                    store, scope, context, key, bodyBytes, StatusCodes.Status200OK,
                    json, null, updated.ConnectionId);
                return DatabasesEndpointSupport.Json(dto);
            }));

        group.MapDelete("/connections/{connectionId}", async (
            string organizationId, string connectionId, HttpContext context) =>
            await DatabasesEndpointSupport.ExecuteAsync(context, async () =>
            {
                if (!DatabasesEndpointSupport.TryResolveScope(
                        context, rbac, organizationId, RbacPermissions.DatabasesManage,
                        out var scope, out var error))
                {
                    return error!;
                }

                if (DatabasesEndpointSupport.RequireIdempotencyKey(context, out var key)
                    is { } keyError)
                {
                    return keyError;
                }

                var bodyBytes = await DatabasesEndpointSupport.ReadBodyAsync(context)
                    .ConfigureAwait(false);
                if (DatabasesEndpointSupport.TryReplay(context, store, scope, key, bodyBytes)
                    is { } replay)
                {
                    return replay;
                }

                var current = LoadConnection(store, organizationId, connectionId);
                if (DatabasesEndpointSupport.CheckIfMatch(
                        context,
                        DatabasesEndpointSupport.Etag(current.ConnectionId, current.Version))
                    is { } precondition)
                {
                    return precondition;
                }

                if (store.HasPublishedQueriesForConnection(organizationId, connectionId))
                {
                    throw new DatabaseConflictException(
                        "A connection with active published saved queries cannot be deleted.");
                }

                if (audit.Preflight() is { } unavailable)
                {
                    return unavailable;
                }

                string? previousSecret = null;
                if (DatabaseEngines.IsNetwork(current.Engine))
                {
                    previousSecret = await vault.ResolveAsync(
                            organizationId, connectionId, context.RequestAborted)
                        .ConfigureAwait(false);
                    await vault.RemoveAsync(
                            organizationId, connectionId, context.RequestAborted)
                        .ConfigureAwait(false);
                }

                DatabaseConnectionRecord? deleted;
                try
                {
                    deleted = store.DeleteConnection(
                        organizationId, connectionId, current.Version, DateTimeOffset.UtcNow);
                }
                catch
                {
                    await TryRestoreSecretAsync(
                            vault, organizationId, connectionId, previousSecret,
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    throw;
                }

                if (deleted is null)
                {
                    await TryRestoreSecretAsync(
                            vault, organizationId, connectionId, previousSecret,
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    throw new DatabaseNotFoundException("The connection was not found.");
                }

                queryService.CancelConnection(organizationId, connectionId);
                try
                {
                    audit.RecordMandatory(
                        context,
                        DatabasesAuditEvents.ConnectionDeleted,
                        DatabasesAuditEvents.DatabaseCategory,
                        "delete",
                        "database_connection",
                        deleted.ConnectionId,
                        ConnectionAuditMetadata(deleted, "deleted"),
                        rollback: () =>
                        {
                            store.RestoreConnection(current);
                            TryRestoreSecretAsync(
                                    vault, organizationId, connectionId, previousSecret,
                                    CancellationToken.None)
                                .GetAwaiter()
                                .GetResult();
                        });
                }
                catch
                {
                    store.RestoreConnection(current);
                    await TryRestoreSecretAsync(
                            vault, organizationId, connectionId, previousSecret,
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    throw;
                }

                DatabasesEndpointSupport.SaveIdempotency(
                    store, scope, context, key, bodyBytes, StatusCodes.Status204NoContent,
                    string.Empty, null, deleted.ConnectionId);
                return Results.NoContent();
            }));

        group.MapGet("/connections/{connectionId}/secret", async (
            string organizationId, string connectionId, HttpContext context) =>
            await DatabasesEndpointSupport.ExecuteAsync(context, async () =>
            {
                if (!DatabasesEndpointSupport.TryResolveScope(
                        context, rbac, organizationId, RbacPermissions.DatabasesRead,
                        out _, out var error))
                {
                    return error!;
                }

                var current = LoadConnection(store, organizationId, connectionId);
                if (current.Engine == DatabaseEngines.Sqlite)
                {
                    return DatabasesEndpointSupport.Json(new DatabaseSecretStatusDto(
                        organizationId, connectionId, false, false, false, null));
                }

                var status = await vault.GetStatusAsync(
                        organizationId, connectionId, context.RequestAborted)
                    .ConfigureAwait(false);
                return DatabasesEndpointSupport.Json(new DatabaseSecretStatusDto(
                    organizationId,
                    connectionId,
                    status.SecretSet,
                    false,
                    status.RestartRequired,
                    status.Warning));
            }));

        group.MapPut("/connections/{connectionId}/secret", async (
            string organizationId, string connectionId, HttpContext context) =>
            await DatabasesEndpointSupport.ExecuteAsync(context, async () =>
            {
                if (!DatabasesEndpointSupport.TryResolveScope(
                        context, rbac, organizationId, RbacPermissions.DatabasesManage,
                        out var scope, out var error))
                {
                    return error!;
                }

                if (DatabasesEndpointSupport.RequireIdempotencyKey(context, out var key)
                    is { } keyError)
                {
                    return keyError;
                }

                var bodyBytes = await DatabasesEndpointSupport.ReadBodyAsync(context)
                    .ConfigureAwait(false);
                if (DatabasesEndpointSupport.TryReplay(context, store, scope, key, bodyBytes)
                    is { } replay)
                {
                    return replay;
                }

                if (!DatabasesEndpointSupport.TryParseObject(
                        context, bodyBytes, allowEmpty: false, out var body, out var parseError))
                {
                    return parseError!;
                }

                DatabasesEndpointSupport.RejectUnknownProperties(body, "secret");
                var current = LoadConnection(store, organizationId, connectionId);
                if (DatabasesEndpointSupport.CheckIfMatch(
                        context,
                        DatabasesEndpointSupport.Etag(current.ConnectionId, current.Version))
                    is { } precondition)
                {
                    return precondition;
                }

                if (current.Engine == DatabaseEngines.Sqlite)
                {
                    throw new DatabaseValidationException(
                        "SQLite connections do not use a vault secret.");
                }

                var secret = DatabasesEndpointSupport.RequireString(body, "secret");
                if (secret.Length > 4096 || secret.Any(char.IsControl))
                {
                    throw new DatabaseValidationException(
                        "secret must be a printable value of at most 4096 characters.");
                }

                if (audit.Preflight() is { } unavailable)
                {
                    return unavailable;
                }

                var previousSecret = await vault.ResolveAsync(
                        organizationId, connectionId, context.RequestAborted)
                    .ConfigureAwait(false);
                var setStatus = await vault.SetAsync(
                        organizationId, connectionId, secret, context.RequestAborted)
                    .ConfigureAwait(false);
                DatabaseConnectionRecord updated;
                try
                {
                    updated = store.TouchConnection(
                            organizationId, connectionId, current.Version, DateTimeOffset.UtcNow)
                        ?? throw new DatabaseNotFoundException("The connection was not found.");
                }
                catch
                {
                    await TryRestoreSecretAsync(
                            vault, organizationId, connectionId, previousSecret,
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    throw;
                }

                var action = previousSecret is null ? "set" : "rotate";
                try
                {
                    audit.RecordMandatory(
                        context,
                        DatabasesAuditEvents.SecretUpdated,
                        DatabasesAuditEvents.CredentialsCategory,
                        action,
                        "database_connection",
                        connectionId,
                        new
                        {
                            organizationId,
                            connectionId,
                            action,
                            configVersion = updated.Version,
                        },
                        rollback: () =>
                        {
                            store.RestoreConnection(current);
                            TryRestoreSecretAsync(
                                    vault, organizationId, connectionId, previousSecret,
                                    CancellationToken.None)
                                .GetAwaiter()
                                .GetResult();
                        });
                }
                catch
                {
                    await TryRestoreSecretAsync(
                            vault, organizationId, connectionId, previousSecret,
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    store.RestoreConnection(current);
                    throw;
                }

                var dto = new DatabaseSecretStatusDto(
                    organizationId,
                    connectionId,
                    true,
                    false,
                    setStatus.RestartRequired,
                    null);
                var json = DatabasesEndpointSupport.Serialize(dto);
                context.Response.Headers.ETag =
                    DatabasesEndpointSupport.Etag(updated.ConnectionId, updated.Version);
                DatabasesEndpointSupport.SaveIdempotency(
                    store, scope, context, key, bodyBytes, StatusCodes.Status200OK,
                    json, null, connectionId);
                return DatabasesEndpointSupport.Json(dto);
            }));

        group.MapDelete("/connections/{connectionId}/secret", async (
            string organizationId, string connectionId, HttpContext context) =>
            await DatabasesEndpointSupport.ExecuteAsync(context, async () =>
            {
                if (!DatabasesEndpointSupport.TryResolveScope(
                        context, rbac, organizationId, RbacPermissions.DatabasesManage,
                        out var scope, out var error))
                {
                    return error!;
                }

                if (DatabasesEndpointSupport.RequireIdempotencyKey(context, out var key)
                    is { } keyError)
                {
                    return keyError;
                }

                var bodyBytes = await DatabasesEndpointSupport.ReadBodyAsync(context)
                    .ConfigureAwait(false);
                if (DatabasesEndpointSupport.TryReplay(context, store, scope, key, bodyBytes)
                    is { } replay)
                {
                    return replay;
                }

                var current = LoadConnection(store, organizationId, connectionId);
                if (DatabasesEndpointSupport.CheckIfMatch(
                        context,
                        DatabasesEndpointSupport.Etag(current.ConnectionId, current.Version))
                    is { } precondition)
                {
                    return precondition;
                }

                if (current.Engine == DatabaseEngines.Sqlite)
                {
                    throw new DatabaseValidationException(
                        "SQLite connections do not use a vault secret.");
                }

                if (audit.Preflight() is { } unavailable)
                {
                    return unavailable;
                }

                var previousSecret = await vault.ResolveAsync(
                        organizationId, connectionId, context.RequestAborted)
                    .ConfigureAwait(false);
                var removedStatus = await vault.RemoveAsync(
                        organizationId, connectionId, context.RequestAborted)
                    .ConfigureAwait(false);
                DatabaseConnectionRecord updated;
                try
                {
                    updated = store.TouchConnection(
                            organizationId, connectionId, current.Version, DateTimeOffset.UtcNow)
                        ?? throw new DatabaseNotFoundException("The connection was not found.");
                }
                catch
                {
                    await TryRestoreSecretAsync(
                            vault, organizationId, connectionId, previousSecret,
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    throw;
                }

                try
                {
                    audit.RecordMandatory(
                        context,
                        DatabasesAuditEvents.SecretUpdated,
                        DatabasesAuditEvents.CredentialsCategory,
                        "remove",
                        "database_connection",
                        connectionId,
                        new
                        {
                            organizationId,
                            connectionId,
                            action = "remove",
                            configVersion = updated.Version,
                        },
                        rollback: () =>
                        {
                            store.RestoreConnection(current);
                            TryRestoreSecretAsync(
                                    vault, organizationId, connectionId, previousSecret,
                                    CancellationToken.None)
                                .GetAwaiter()
                                .GetResult();
                        });
                }
                catch
                {
                    await TryRestoreSecretAsync(
                            vault, organizationId, connectionId, previousSecret,
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    store.RestoreConnection(current);
                    throw;
                }

                var dto = new DatabaseSecretStatusDto(
                    organizationId,
                    connectionId,
                    false,
                    true,
                    removedStatus.RestartRequired,
                    null);
                var json = DatabasesEndpointSupport.Serialize(dto);
                context.Response.Headers.ETag =
                    DatabasesEndpointSupport.Etag(updated.ConnectionId, updated.Version);
                DatabasesEndpointSupport.SaveIdempotency(
                    store, scope, context, key, bodyBytes, StatusCodes.Status200OK,
                    json, null, connectionId);
                return DatabasesEndpointSupport.Json(dto);
            }));

        group.MapPost("/connections/{connectionId}/verify", async (
            string organizationId, string connectionId, HttpContext context) =>
            await DatabasesEndpointSupport.ExecuteAsync(context, async () =>
            {
                if (!DatabasesEndpointSupport.TryResolveScope(
                        context, rbac, organizationId, RbacPermissions.DatabasesManage,
                        out var scope, out var error))
                {
                    return error!;
                }

                var current = LoadConnection(store, organizationId, connectionId);
                if (audit.Preflight() is { } unavailable)
                {
                    return unavailable;
                }

                try
                {
                    var result = await queryService.VerifyAsync(
                            organizationId, connectionId, scope.Principal,
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    audit.RecordMandatory(
                        context,
                        DatabasesAuditEvents.ConnectionVerified,
                        DatabasesAuditEvents.DatabaseCategory,
                        "verify",
                        "database_connection",
                        connectionId,
                        new
                        {
                            organizationId,
                            connectionId,
                            engine = current.Engine,
                            outcome = "success",
                            errorCode = (string?)null,
                            durationMs = result.DurationMs,
                        });
                    var updated = store.SetConnectionVerified(
                            organizationId, connectionId, DateTimeOffset.UtcNow)
                        ?? throw new DatabaseNotFoundException("The database connection was not found.");
                    context.Response.Headers.ETag =
                        DatabasesEndpointSupport.Etag(updated.ConnectionId, updated.Version);
                    return DatabasesEndpointSupport.Json(new DatabaseConnectionVerificationDto(
                        connectionId, result.Outcome, result.ErrorCode, result.DurationMs));
                }
                catch (DatabaseException exception)
                {
                    audit.RecordMandatory(
                        context,
                        DatabasesAuditEvents.ConnectionVerified,
                        DatabasesAuditEvents.DatabaseCategory,
                        "verify",
                        "database_connection",
                        connectionId,
                        new
                        {
                            organizationId,
                            connectionId,
                            engine = current.Engine,
                            outcome = "failure",
                            errorCode = exception.Code,
                            durationMs = 0,
                        },
                        outcome: "failure",
                        severity: "warning");
                    throw;
                }
            }));

        group.MapGet("/connections/{connectionId}/schema", async (
            string organizationId, string connectionId, HttpContext context) =>
            await DatabasesEndpointSupport.ExecuteAsync(context, async () =>
            {
                if (!DatabasesEndpointSupport.TryResolveScope(
                        context, rbac, organizationId, RbacPermissions.DatabasesRead,
                        out var scope, out var error))
                {
                    return error!;
                }

                var current = LoadConnection(store, organizationId, connectionId);
                if (audit.Preflight() is { } unavailable)
                {
                    return unavailable;
                }

                try
                {
                    var result = await queryService.DiscoverSchemaAsync(
                            organizationId, connectionId, scope.Principal,
                            context.RequestAborted)
                        .ConfigureAwait(false);
                    audit.RecordMandatory(
                        context,
                        DatabasesAuditEvents.SchemaDiscovered,
                        DatabasesAuditEvents.DatabaseCategory,
                        "discover",
                        "database_connection",
                        connectionId,
                        new
                        {
                            organizationId,
                            connectionId,
                            relationCount = result.Relations.Count,
                            columnCount = result.ColumnCount,
                            outcome = "success",
                            errorCode = (string?)null,
                        });
                    return DatabasesEndpointSupport.Json(new DatabaseSchemaDiscoveryDto(
                        result.Relations
                            .Select(relation => new DatabaseSchemaRelationDto(
                                relation.Name,
                                relation.Columns
                                    .Select(column => new DatabaseSchemaColumnDto(
                                        column.Name, column.Type, column.Nullable))
                                    .ToArray()))
                            .ToArray(),
                        result.Truncated));
                }
                catch (DatabaseException exception)
                {
                    audit.RecordMandatory(
                        context,
                        DatabasesAuditEvents.SchemaDiscovered,
                        DatabasesAuditEvents.DatabaseCategory,
                        "discover",
                        "database_connection",
                        connectionId,
                        new
                        {
                            organizationId,
                            connectionId,
                            relationCount = 0,
                            columnCount = 0,
                            outcome = "failure",
                            errorCode = exception.Code,
                        },
                        outcome: "failure",
                        severity: "warning");
                    throw;
                }
            }));
    }

    private static void MapQueries(
        RouteGroupBuilder group,
        DatabasesStore store,
        RbacService rbac,
        ProjectStore projects,
        DatabasesAuditRecorder audit,
        DatabasePathPolicy pathPolicy,
        DatabaseEgressPolicy egressPolicy,
        DatabaseQueryService queryService)
    {
        group.MapGet("/queries", (string organizationId, int? limit, HttpContext context) =>
            DatabasesEndpointSupport.Execute(context, () =>
            {
                if (!DatabasesEndpointSupport.TryResolveScope(
                        context, rbac, organizationId, RbacPermissions.DatabasesRead,
                        out var scope, out var error))
                {
                    return error!;
                }

                var bounded = Math.Clamp(limit ?? 100, 1, 200);
                var items = store.ListQueries(scope.OrganizationId)
                    .Take(bounded)
                    .Select(DatabasesDtoMapper.ToDto)
                    .ToArray();
                return DatabasesEndpointSupport.Json(
                    new DatabaseSavedQueryListDto(items, items.Length));
            }));

        group.MapGet("/queries/{queryId}", (
            string organizationId, string queryId, HttpContext context) =>
            DatabasesEndpointSupport.Execute(context, () =>
            {
                if (!DatabasesEndpointSupport.TryResolveScope(
                        context, rbac, organizationId, RbacPermissions.DatabasesRead,
                        out _, out var error))
                {
                    return error!;
                }

                var query = LoadQuery(store, organizationId, queryId);
                context.Response.Headers.ETag =
                    DatabasesEndpointSupport.Etag(query.QueryId, query.RowVersion);
                return DatabasesEndpointSupport.Json(DatabasesDtoMapper.ToDetail(
                    query, store.ListVersions(organizationId, queryId)));
            }));

        group.MapPost("/queries", async (string organizationId, HttpContext context) =>
            await DatabasesEndpointSupport.ExecuteAsync(context, async () =>
            {
                if (!DatabasesEndpointSupport.TryResolveScope(
                        context, rbac, organizationId, RbacPermissions.DatabasesManage,
                        out var scope, out var error))
                {
                    return error!;
                }

                if (DatabasesEndpointSupport.RequireIdempotencyKey(context, out var key)
                    is { } keyError)
                {
                    return keyError;
                }

                var bodyBytes = await DatabasesEndpointSupport.ReadBodyAsync(context)
                    .ConfigureAwait(false);
                if (DatabasesEndpointSupport.TryReplay(context, store, scope, key, bodyBytes)
                    is { } replay)
                {
                    return replay;
                }

                if (!DatabasesEndpointSupport.TryParseObject(
                        context, bodyBytes, allowEmpty: false, out var body, out var parseError))
                {
                    return parseError!;
                }

                DatabasesEndpointSupport.RejectUnknownProperties(
                    body,
                    "name",
                    "connectionId",
                    "projectId",
                    "sqlText",
                    "parameters",
                    "columns",
                    "allowedUses",
                    "defaultRowLimit",
                    "maxRowLimit",
                    "timeoutSeconds");
                var name = DatabasesEndpointSupport.RequireString(body, "name").Trim();
                var connectionId = DatabasesEndpointSupport.RequireString(body, "connectionId");
                var projectId = ValidateProjectId(
                    projects, organizationId, DatabasesEndpointSupport.OptionalString(body, "projectId"));
                var draft = ReadDraft(body, null);
                if (audit.Preflight() is { } unavailable)
                {
                    return unavailable;
                }

                var now = DateTimeOffset.UtcNow;
                var queryId = DatabaseIds.NewQueryId();
                var created = store.CreateQueryWithDraft(
                    new DatabaseSavedQueryRecord(
                        organizationId,
                        queryId,
                        name,
                        connectionId,
                        DatabaseQueryStatuses.Draft,
                        null,
                        projectId,
                        1,
                        now,
                        now,
                        null),
                    draft,
                    now);
                audit.RecordMandatory(
                    context,
                    DatabasesAuditEvents.QueryCreated,
                    DatabasesAuditEvents.DatabaseCategory,
                    "create",
                    "database_query",
                    created.QueryId,
                    new
                    {
                        organizationId,
                        queryId = created.QueryId,
                        queryVersion = 1,
                        connectionId = created.ConnectionId,
                        allowedUses = DatabaseQueryPolicy.ParseAllowedUses(
                            DatabasesDtoMapper.ParseJson(
                                store.GetVersion(organizationId, queryId, 1)!.AllowedUsesJson)),
                        projectId = created.ProjectId,
                    },
                    rollback: () => store.RemoveQueryForRollback(organizationId, queryId));
                var versions = store.ListVersions(organizationId, queryId);
                var dto = DatabasesDtoMapper.ToDetail(created, versions);
                var json = DatabasesEndpointSupport.Serialize(dto);
                var location =
                    $"/api/organizations/{organizationId}/databases/queries/{created.QueryId}";
                context.Response.Headers.ETag =
                    DatabasesEndpointSupport.Etag(created.QueryId, created.RowVersion);
                context.Response.Headers.Location = location;
                DatabasesEndpointSupport.SaveIdempotency(
                    store, scope, context, key, bodyBytes, StatusCodes.Status201Created,
                    json, location, created.QueryId);
                return DatabasesEndpointSupport.Json(dto, StatusCodes.Status201Created);
            }));

        group.MapPatch("/queries/{queryId}", async (
            string organizationId, string queryId, HttpContext context) =>
            await DatabasesEndpointSupport.ExecuteAsync(context, async () =>
            {
                if (!DatabasesEndpointSupport.TryResolveScope(
                        context, rbac, organizationId, RbacPermissions.DatabasesManage,
                        out var scope, out var error))
                {
                    return error!;
                }

                if (DatabasesEndpointSupport.RequireIdempotencyKey(context, out var key)
                    is { } keyError)
                {
                    return keyError;
                }

                var bodyBytes = await DatabasesEndpointSupport.ReadBodyAsync(context)
                    .ConfigureAwait(false);
                if (DatabasesEndpointSupport.TryReplay(context, store, scope, key, bodyBytes)
                    is { } replay)
                {
                    return replay;
                }

                if (!DatabasesEndpointSupport.TryParseObject(
                        context, bodyBytes, allowEmpty: false, out var body, out var parseError))
                {
                    return parseError!;
                }

                DatabasesEndpointSupport.RejectUnknownProperties(body, "name", "status");
                var current = LoadQuery(store, organizationId, queryId);
                if (DatabasesEndpointSupport.CheckIfMatch(
                        context,
                        DatabasesEndpointSupport.Etag(current.QueryId, current.RowVersion))
                    is { } precondition)
                {
                    return precondition;
                }

                var name = DatabasesEndpointSupport.OptionalString(body, "name");
                var status = DatabasesEndpointSupport.OptionalString(body, "status");
                if ((name is null) == (status is null))
                {
                    throw new DatabaseValidationException(
                        "Provide exactly one of name or status.");
                }

                if (audit.Preflight() is { } unavailable)
                {
                    return unavailable;
                }

                DatabaseSavedQueryRecord updated;
                string action;
                string eventType;
                Action rollback;
                if (name is not null)
                {
                    updated = store.UpdateQueryName(
                            organizationId, queryId, name,
                            current.RowVersion, DateTimeOffset.UtcNow)
                        ?? throw new DatabaseNotFoundException("The saved query was not found.");
                    action = "update";
                    eventType = DatabasesAuditEvents.QueryUpdated;
                    rollback = () => store.RestoreQueryName(
                        organizationId, queryId, current.Name,
                        current.RowVersion, current.UpdatedAt);
                }
                else
                {
                    status = status!.Trim().ToLowerInvariant();
                    if (status != DatabaseQueryStatuses.Archived)
                    {
                        throw new DatabaseValidationException(
                            "status may only be set to archived through this route.");
                    }

                    updated = store.ArchiveQuery(
                            organizationId, queryId,
                            current.RowVersion, DateTimeOffset.UtcNow)
                        ?? throw new DatabaseNotFoundException("The saved query was not found.");
                    action = "archive";
                    eventType = DatabasesAuditEvents.QueryArchived;
                    rollback = () => store.RestoreQueryRowVersion(
                        organizationId, queryId, current.RowVersion,
                        current.Status, current.UpdatedAt);
                }

                audit.RecordMandatory(
                    context,
                    eventType,
                    DatabasesAuditEvents.DatabaseCategory,
                    action,
                    "database_query",
                    queryId,
                    new { organizationId, queryId },
                    rollback: rollback);
                var dto = DatabasesDtoMapper.ToDto(updated);
                var json = DatabasesEndpointSupport.Serialize(dto);
                context.Response.Headers.ETag =
                    DatabasesEndpointSupport.Etag(updated.QueryId, updated.RowVersion);
                DatabasesEndpointSupport.SaveIdempotency(
                    store, scope, context, key, bodyBytes, StatusCodes.Status200OK,
                    json, null, queryId);
                return DatabasesEndpointSupport.Json(dto);
            }));

        group.MapDelete("/queries/{queryId}", async (
            string organizationId, string queryId, HttpContext context) =>
            await DatabasesEndpointSupport.ExecuteAsync(context, async () =>
            {
                if (!DatabasesEndpointSupport.TryResolveScope(
                        context, rbac, organizationId, RbacPermissions.DatabasesManage,
                        out var scope, out var error))
                {
                    return error!;
                }

                if (DatabasesEndpointSupport.RequireIdempotencyKey(context, out var key)
                    is { } keyError)
                {
                    return keyError;
                }

                var bodyBytes = await DatabasesEndpointSupport.ReadBodyAsync(context)
                    .ConfigureAwait(false);
                if (DatabasesEndpointSupport.TryReplay(context, store, scope, key, bodyBytes)
                    is { } replay)
                {
                    return replay;
                }

                var current = LoadQuery(store, organizationId, queryId);
                if (DatabasesEndpointSupport.CheckIfMatch(
                        context,
                        DatabasesEndpointSupport.Etag(current.QueryId, current.RowVersion))
                    is { } precondition)
                {
                    return precondition;
                }

                if (audit.Preflight() is { } unavailable)
                {
                    return unavailable;
                }

                var deleted = store.DeleteQuery(
                        organizationId, queryId, current.RowVersion, DateTimeOffset.UtcNow)
                    ?? throw new DatabaseNotFoundException("The saved query was not found.");
                audit.RecordMandatory(
                    context,
                    DatabasesAuditEvents.QueryDeleted,
                    DatabasesAuditEvents.DatabaseCategory,
                    "delete",
                    "database_query",
                    deleted.QueryId,
                    new { organizationId, queryId = deleted.QueryId },
                    rollback: () => store.RestoreQueryRowVersion(
                        organizationId, queryId, current.RowVersion,
                        current.Status, current.UpdatedAt));
                DatabasesEndpointSupport.SaveIdempotency(
                    store, scope, context, key, bodyBytes, StatusCodes.Status204NoContent,
                    string.Empty, null, deleted.QueryId);
                return Results.NoContent();
            }));

        group.MapPost("/queries/{queryId}/versions", async (
            string organizationId, string queryId, HttpContext context) =>
            await DatabasesEndpointSupport.ExecuteAsync(context, async () =>
            {
                if (!DatabasesEndpointSupport.TryResolveScope(
                        context, rbac, organizationId, RbacPermissions.DatabasesManage,
                        out var scope, out var error))
                {
                    return error!;
                }

                if (DatabasesEndpointSupport.RequireIdempotencyKey(context, out var key)
                    is { } keyError)
                {
                    return keyError;
                }

                var bodyBytes = await DatabasesEndpointSupport.ReadBodyAsync(context)
                    .ConfigureAwait(false);
                if (DatabasesEndpointSupport.TryReplay(context, store, scope, key, bodyBytes)
                    is { } replay)
                {
                    return replay;
                }

                if (!DatabasesEndpointSupport.TryParseObject(
                        context, bodyBytes, allowEmpty: true, out var body, out var parseError))
                {
                    return parseError!;
                }

                DatabasesEndpointSupport.RejectUnknownProperties(body, "connectionId", "projectId");
                var current = LoadQuery(store, organizationId, queryId);
                var connectionId = DatabasesEndpointSupport.OptionalString(body, "connectionId");
                var projectOverride = body.TryGetProperty("projectId", out _);
                var projectId = projectOverride
                    ? ValidateProjectId(
                        projects, organizationId,
                        DatabasesEndpointSupport.OptionalString(body, "projectId"))
                    : null;
                if (audit.Preflight() is { } unavailable)
                {
                    return unavailable;
                }

                var created = store.CreateVersionFromLatest(
                        organizationId, queryId, DateTimeOffset.UtcNow,
                        connectionId, projectId, projectOverride)
                    ?? throw new DatabaseNotFoundException("The saved query was not found.");
                var query = store.GetQuery(organizationId, queryId)!;
                audit.RecordMandatory(
                    context,
                    DatabasesAuditEvents.QueryVersionCreated,
                    DatabasesAuditEvents.DatabaseCategory,
                    "create-version",
                    "database_query",
                    queryId,
                    new
                    {
                        organizationId,
                        queryId,
                        queryVersion = created.Version,
                        connectionId = created.ConnectionId,
                        projectId = created.ProjectId,
                    },
                    rollback: () =>
                    {
                        store.RemoveVersionForRollback(organizationId, queryId, created.Version);
                        store.RestoreQueryRowVersion(
                            organizationId, queryId, current.RowVersion,
                            current.Status, current.UpdatedAt);
                    });
                var dto = DatabasesDtoMapper.ToDto(created, query.RowVersion);
                var json = DatabasesEndpointSupport.Serialize(dto);
                context.Response.Headers.ETag =
                    DatabasesEndpointSupport.Etag(query.QueryId, query.RowVersion);
                DatabasesEndpointSupport.SaveIdempotency(
                    store, scope, context, key, bodyBytes, StatusCodes.Status201Created,
                    json, null, queryId);
                return DatabasesEndpointSupport.Json(dto, StatusCodes.Status201Created);
            }));

        group.MapGet("/queries/{queryId}/versions/{version:int}", (
            string organizationId, string queryId, int version, HttpContext context) =>
            DatabasesEndpointSupport.Execute(context, () =>
            {
                if (!DatabasesEndpointSupport.TryResolveScope(
                        context, rbac, organizationId, RbacPermissions.DatabasesRead,
                        out _, out var error))
                {
                    return error!;
                }

                var query = LoadQuery(store, organizationId, queryId);
                var record = store.GetVersion(organizationId, queryId, version)
                    ?? throw new DatabaseNotFoundException("The saved query version was not found.");
                context.Response.Headers.ETag =
                    DatabasesEndpointSupport.Etag(query.QueryId, query.RowVersion);
                return DatabasesEndpointSupport.Json(
                    DatabasesDtoMapper.ToDto(record, query.RowVersion));
            }));

        group.MapPut("/queries/{queryId}/versions/{version:int}", async (
            string organizationId, string queryId, int version, HttpContext context) =>
            await DatabasesEndpointSupport.ExecuteAsync(context, async () =>
            {
                if (!DatabasesEndpointSupport.TryResolveScope(
                        context, rbac, organizationId, RbacPermissions.DatabasesManage,
                        out var scope, out var error))
                {
                    return error!;
                }

                if (DatabasesEndpointSupport.RequireIdempotencyKey(context, out var key)
                    is { } keyError)
                {
                    return keyError;
                }

                var bodyBytes = await DatabasesEndpointSupport.ReadBodyAsync(context)
                    .ConfigureAwait(false);
                if (DatabasesEndpointSupport.TryReplay(context, store, scope, key, bodyBytes)
                    is { } replay)
                {
                    return replay;
                }

                if (!DatabasesEndpointSupport.TryParseObject(
                        context, bodyBytes, allowEmpty: false, out var body, out var parseError))
                {
                    return parseError!;
                }

                DatabasesEndpointSupport.RejectUnknownProperties(
                    body,
                    "connectionId",
                    "projectId",
                    "sqlText",
                    "parameters",
                    "columns",
                    "allowedUses",
                    "defaultRowLimit",
                    "maxRowLimit",
                    "timeoutSeconds");
                var currentQuery = LoadQuery(store, organizationId, queryId);
                var currentVersion = store.GetVersion(organizationId, queryId, version)
                    ?? throw new DatabaseNotFoundException("The saved query version was not found.");
                if (DatabasesEndpointSupport.CheckIfMatch(
                        context,
                        DatabasesEndpointSupport.Etag(currentQuery.QueryId, currentQuery.RowVersion))
                    is { } precondition)
                {
                    return precondition;
                }

                if (currentVersion.Status != DatabaseQueryVersionStatuses.Draft)
                {
                    throw new DatabaseConflictException(
                        "Only a draft query version can be edited.",
                        DatabaseErrorCodes.QueryBlocked);
                }

                var draft = ReadDraft(body, currentVersion);
                var connectionId = DatabasesEndpointSupport.OptionalString(body, "connectionId");
                var projectOverride = body.TryGetProperty("projectId", out _);
                var projectId = projectOverride
                    ? ValidateProjectId(
                        projects, organizationId,
                        DatabasesEndpointSupport.OptionalString(body, "projectId"))
                    : null;
                if (audit.Preflight() is { } unavailable)
                {
                    return unavailable;
                }

                var updated = store.UpdateDraftVersion(
                        organizationId, queryId, version, draft,
                        currentQuery.RowVersion, DateTimeOffset.UtcNow,
                        connectionId, projectId, projectOverride)
                    ?? throw new DatabaseNotFoundException("The saved query version was not found.");
                var query = store.GetQuery(organizationId, queryId)!;
                audit.RecordMandatory(
                    context,
                    DatabasesAuditEvents.QueryVersionUpdated,
                    DatabasesAuditEvents.DatabaseCategory,
                    "update-version",
                    "database_query",
                    queryId,
                    new
                    {
                        organizationId,
                        queryId,
                        queryVersion = version,
                        connectionId = updated.ConnectionId,
                        projectId = updated.ProjectId,
                    },
                    rollback: () =>
                    {
                        store.RestoreDraftVersion(currentVersion);
                        store.RestoreQueryRowVersion(
                            organizationId, queryId, currentQuery.RowVersion,
                            currentQuery.Status, currentQuery.UpdatedAt);
                    });
                var dto = DatabasesDtoMapper.ToDto(updated, query.RowVersion);
                var json = DatabasesEndpointSupport.Serialize(dto);
                context.Response.Headers.ETag =
                    DatabasesEndpointSupport.Etag(query.QueryId, query.RowVersion);
                DatabasesEndpointSupport.SaveIdempotency(
                    store, scope, context, key, bodyBytes, StatusCodes.Status200OK,
                    json, null, queryId);
                return DatabasesEndpointSupport.Json(dto);
            }));

        group.MapPost("/queries/{queryId}/versions/{version:int}/publish", async (
            string organizationId, string queryId, int version, HttpContext context) =>
            await DatabasesEndpointSupport.ExecuteAsync(context, async () =>
            {
                if (!DatabasesEndpointSupport.TryResolveScope(
                        context, rbac, organizationId, RbacPermissions.DatabasesManage,
                        out var scope, out var error))
                {
                    return error!;
                }

                if (DatabasesEndpointSupport.RequireIdempotencyKey(context, out var key)
                    is { } keyError)
                {
                    return keyError;
                }

                var bodyBytes = await DatabasesEndpointSupport.ReadBodyAsync(context)
                    .ConfigureAwait(false);
                if (DatabasesEndpointSupport.TryReplay(context, store, scope, key, bodyBytes)
                    is { } replay)
                {
                    return replay;
                }

                var currentQuery = LoadQuery(store, organizationId, queryId);
                var currentVersion = store.GetVersion(organizationId, queryId, version)
                    ?? throw new DatabaseNotFoundException("The saved query version was not found.");
                if (DatabasesEndpointSupport.CheckIfMatch(
                        context,
                        DatabasesEndpointSupport.Etag(currentQuery.QueryId, currentQuery.RowVersion))
                    is { } precondition)
                {
                    return precondition;
                }

                if (audit.Preflight() is { } unavailable)
                {
                    return unavailable;
                }

                var published = store.PublishVersion(
                        organizationId, queryId, version,
                        currentQuery.RowVersion, DateTimeOffset.UtcNow)
                    ?? throw new DatabaseNotFoundException("The saved query version was not found.");
                var query = store.GetQuery(organizationId, queryId)!;
                audit.RecordMandatory(
                    context,
                    DatabasesAuditEvents.QueryVersionPublished,
                    DatabasesAuditEvents.DatabaseCategory,
                    "publish",
                    "database_query",
                    queryId,
                    new
                    {
                        organizationId,
                        queryId,
                        queryVersion = version,
                        connectionId = published.ConnectionId,
                        projectId = published.ProjectId,
                        allowedUses = DatabaseQueryPolicy.ParseAllowedUses(
                            DatabasesDtoMapper.ParseJson(published.AllowedUsesJson)),
                    },
                    rollback: () =>
                    {
                        store.RestoreVersionState(
                            organizationId, queryId, version,
                            currentVersion.Status, currentVersion.PublishedAt,
                            currentVersion.ArchivedAt);
                        store.RestoreQueryState(
                            organizationId, queryId, currentQuery.Status,
                            currentQuery.PublishedVersion, currentQuery.RowVersion,
                            currentQuery.UpdatedAt);
                    });
                var dto = DatabasesDtoMapper.ToDto(published, query.RowVersion);
                var json = DatabasesEndpointSupport.Serialize(dto);
                context.Response.Headers.ETag =
                    DatabasesEndpointSupport.Etag(query.QueryId, query.RowVersion);
                DatabasesEndpointSupport.SaveIdempotency(
                    store, scope, context, key, bodyBytes, StatusCodes.Status200OK,
                    json, null, queryId);
                return DatabasesEndpointSupport.Json(dto);
            }));

        group.MapPost("/queries/{queryId}/versions/{version:int}/archive", async (
            string organizationId, string queryId, int version, HttpContext context) =>
            await DatabasesEndpointSupport.ExecuteAsync(context, async () =>
            {
                if (!DatabasesEndpointSupport.TryResolveScope(
                        context, rbac, organizationId, RbacPermissions.DatabasesManage,
                        out var scope, out var error))
                {
                    return error!;
                }

                if (DatabasesEndpointSupport.RequireIdempotencyKey(context, out var key)
                    is { } keyError)
                {
                    return keyError;
                }

                var bodyBytes = await DatabasesEndpointSupport.ReadBodyAsync(context)
                    .ConfigureAwait(false);
                if (DatabasesEndpointSupport.TryReplay(context, store, scope, key, bodyBytes)
                    is { } replay)
                {
                    return replay;
                }

                var currentQuery = LoadQuery(store, organizationId, queryId);
                var currentVersion = store.GetVersion(organizationId, queryId, version)
                    ?? throw new DatabaseNotFoundException("The saved query version was not found.");
                if (DatabasesEndpointSupport.CheckIfMatch(
                        context,
                        DatabasesEndpointSupport.Etag(currentQuery.QueryId, currentQuery.RowVersion))
                    is { } precondition)
                {
                    return precondition;
                }

                if (audit.Preflight() is { } unavailable)
                {
                    return unavailable;
                }

                var archived = store.ArchiveVersion(
                        organizationId, queryId, version,
                        currentQuery.RowVersion, DateTimeOffset.UtcNow)
                    ?? throw new DatabaseNotFoundException("The saved query version was not found.");
                var query = store.GetQuery(organizationId, queryId)!;
                audit.RecordMandatory(
                    context,
                    DatabasesAuditEvents.QueryVersionArchived,
                    DatabasesAuditEvents.DatabaseCategory,
                    "archive",
                    "database_query",
                    queryId,
                    new
                    {
                        organizationId,
                        queryId,
                        queryVersion = version,
                        connectionId = archived.ConnectionId,
                    },
                    rollback: () =>
                    {
                        store.RestoreVersionState(
                            organizationId, queryId, version,
                            currentVersion.Status, currentVersion.PublishedAt,
                            currentVersion.ArchivedAt);
                        store.RestoreQueryState(
                            organizationId, queryId, currentQuery.Status,
                            currentQuery.PublishedVersion, currentQuery.RowVersion,
                            currentQuery.UpdatedAt);
                    });
                var dto = DatabasesDtoMapper.ToDto(archived, query.RowVersion);
                var json = DatabasesEndpointSupport.Serialize(dto);
                context.Response.Headers.ETag =
                    DatabasesEndpointSupport.Etag(query.QueryId, query.RowVersion);
                DatabasesEndpointSupport.SaveIdempotency(
                    store, scope, context, key, bodyBytes, StatusCodes.Status200OK,
                    json, null, queryId);
                return DatabasesEndpointSupport.Json(dto);
            }));

        group.MapPost("/queries/{queryId}/versions/{version:int}/test", async (
            string organizationId, string queryId, int version, HttpContext context) =>
            await DatabasesEndpointSupport.ExecuteAsync(context, async () =>
            {
                if (!DatabasesEndpointSupport.TryResolveScope(
                        context, rbac, organizationId, RbacPermissions.DatabasesManage,
                        out var scope, out var error))
                {
                    return error!;
                }

                var bodyBytes = await DatabasesEndpointSupport.ReadBodyAsync(context)
                    .ConfigureAwait(false);
                if (!DatabasesEndpointSupport.TryParseObject(
                        context, bodyBytes, allowEmpty: true, out var body, out var parseError))
                {
                    return parseError!;
                }

                DatabasesEndpointSupport.RejectUnknownProperties(body, "parameters", "rowLimit");
                var rowLimit = DatabasesEndpointSupport.OptionalInt(body, "rowLimit")
                    ?? DatabaseLimits.MaxPreviewRows;
                if (rowLimit is < 1 or > DatabaseLimits.MaxPreviewRows)
                {
                    throw new DatabaseValidationException("rowLimit must be between 1 and 100.");
                }

                var query = LoadQuery(store, organizationId, queryId);
                var record = store.GetVersion(organizationId, queryId, version)
                    ?? throw new DatabaseNotFoundException("The saved query version was not found.");
                _ = LoadConnection(store, organizationId, record.ConnectionId);
                using var emptyParameters = JsonDocument.Parse("{}");
                var parameterValues = body.TryGetProperty("parameters", out var supplied)
                    && supplied.ValueKind != JsonValueKind.Null
                    ? supplied.Clone()
                    : emptyParameters.RootElement.Clone();
                var result = await queryService.ExecuteAsync(
                        new DatabaseQueryExecutionRequest(
                            organizationId,
                            query.ProjectId,
                            record.ConnectionId,
                            queryId,
                            version,
                            DatabaseQueryExecutionUses.Test,
                            scope.Principal,
                            parameterValues,
                            rowLimit,
                            record.DescriptorHash,
                            RequestId: context.TraceIdentifier),
                        context.RequestAborted)
                    .ConfigureAwait(false);
                return DatabasesEndpointSupport.Json(new DatabaseQueryTestResponseDto(
                    result.Rows,
                    result.Truncated,
                    result.RowCount));
            }));
    }

    private static DatabaseConnectionRecord LoadConnection(
        DatabasesStore store,
        string organizationId,
        string connectionId)
    {
        var record = store.GetConnection(organizationId, connectionId);
        if (record is null || record.Status == DatabaseConnectionStatuses.Deleted)
        {
            throw new DatabaseNotFoundException("The database connection was not found.");
        }

        return record;
    }

    private static DatabaseSavedQueryRecord LoadQuery(
        DatabasesStore store,
        string organizationId,
        string queryId)
    {
        var record = store.GetQuery(organizationId, queryId);
        if (record is null || record.Status == DatabaseQueryStatuses.Deleted)
        {
            throw new DatabaseNotFoundException("The saved query was not found.");
        }

        return record;
    }

    private static string? ValidateProjectId(
        ProjectStore projects,
        string organizationId,
        string? projectId)
    {
        if (projectId is null)
        {
            return null;
        }

        if (!DatabaseIds.IsSafeId(projectId))
        {
            throw new DatabaseValidationException("projectId must be a bounded safe identifier.");
        }

        var project = projects.Get(projectId);
        if (project is null
            || !string.Equals(
                RbacService.EffectiveOrganizationId(project),
                organizationId,
                StringComparison.Ordinal))
        {
            throw new DatabaseValidationException(
                "projectId must reference a project in the active organization.");
        }

        return projectId;
    }

    private static async Task ValidatePolicyForSaveAsync(
        string organizationId,
        DatabaseConnectionConfig config,
        DatabasePathPolicy pathPolicy,
        DatabaseEgressPolicy egressPolicy,
        CancellationToken cancellationToken)
    {
        if (config.IsSqlite)
        {
            _ = pathPolicy.ResolveSqlitePath(organizationId, config);
        }
        else
        {
            _ = await egressPolicy.ResolvePinnedDestinationAsync(
                    organizationId, config.Engine, config, cancellationToken)
                .ConfigureAwait(false);
        }
    }

    private static void ValidatePolicyForReadonlyProbe(
        string organizationId,
        DatabaseConnectionRecord connection,
        DatabasePathPolicy pathPolicy,
        DatabaseEgressPolicy egressPolicy)
    {
        var config = DatabaseConnectionConfig.Parse(connection.ConfigJson);
        if (config.IsSqlite)
        {
            _ = pathPolicy.ResolveSqlitePath(organizationId, config);
        }
        else
        {
            _ = egressPolicy.ValidateTargetConfiguration(
                organizationId, connection.Engine, config);
        }
    }

    private static DatabaseQueryVersionDraft ReadDraft(
        JsonElement body,
        DatabaseQueryVersionRecord? existing)
    {
        string? sqlText;
        if (body.TryGetProperty("sqlText", out var sqlElement))
        {
            if (sqlElement.ValueKind == JsonValueKind.Null)
            {
                sqlText = null;
            }
            else if (sqlElement.ValueKind == JsonValueKind.String)
            {
                sqlText = sqlElement.GetString();
            }
            else
            {
                throw new DatabaseValidationException("sqlText must be a string.");
            }
        }
        else
        {
            sqlText = existing?.SqlText;
        }

        if (string.IsNullOrWhiteSpace(sqlText))
        {
            throw new DatabaseValidationException("sqlText is required.");
        }
        var parameters = ReadRawField(body, "parameters", existing?.ParametersJson, required: true)!;
        var columns = ReadRawField(body, "columns", existing?.ColumnsJson, required: true)!;
        var allowedUses = ReadRawField(body, "allowedUses", existing?.AllowedUsesJson, required: true)!;
        var defaultRowLimit = DatabasesEndpointSupport.OptionalInt(body, "defaultRowLimit")
            ?? existing?.DefaultRowLimit
            ?? DatabaseLimits.DefaultRowLimit;
        var maxRowLimit = DatabasesEndpointSupport.OptionalInt(body, "maxRowLimit")
            ?? existing?.MaxRowLimit
            ?? Math.Max(defaultRowLimit, DatabaseLimits.DefaultRowLimit);
        var timeoutSeconds = DatabasesEndpointSupport.OptionalInt(body, "timeoutSeconds")
            ?? existing?.TimeoutSeconds
            ?? DatabaseLimits.DefaultTimeoutSeconds;
        return new DatabaseQueryVersionDraft(
            sqlText!,
            parameters,
            columns,
            allowedUses,
            defaultRowLimit,
            maxRowLimit,
            timeoutSeconds);
    }

    private static string? ReadRawField(
        JsonElement body,
        string name,
        string? existingJson,
        bool required)
    {
        if (body.TryGetProperty(name, out var element))
        {
            return element.ValueKind == JsonValueKind.Null ? null : element.GetRawText();
        }

        if (existingJson is not null)
        {
            return existingJson;
        }

        if (required)
        {
            throw new DatabaseValidationException($"{name} is required.");
        }

        return null;
    }

    private static object ConnectionAuditMetadata(
        DatabaseConnectionRecord record,
        string action) =>
        new
        {
            organizationId = record.OrganizationId,
            connectionId = record.ConnectionId,
            engine = record.Engine,
            status = record.Status,
            configVersion = record.Version,
            action,
        };

    private static async Task TryRestoreSecretAsync(
        IDatabaseSecretVault vault,
        string organizationId,
        string connectionId,
        string? previousSecret,
        CancellationToken cancellationToken)
    {
        try
        {
            if (previousSecret is null)
            {
                await vault.RemoveAsync(organizationId, connectionId, cancellationToken)
                    .ConfigureAwait(false);
            }
            else
            {
                await vault.SetAsync(organizationId, connectionId, previousSecret, cancellationToken)
                    .ConfigureAwait(false);
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // Rollback is best effort; the original failure is returned.
        }
    }
}
