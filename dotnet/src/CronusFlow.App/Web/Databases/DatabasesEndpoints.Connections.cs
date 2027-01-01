using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using CronusFlow.App.Audit;
using CronusFlow.App.Security;
using CronusFlow.Conductor.Projects;
using CronusFlow.Databases;

namespace CronusFlow.App.Web.Databases;

internal static partial class DatabasesEndpoints
{
    private static void MapConnections(
        RouteGroupBuilder group,
        IDatabasesStore store,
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
        MapConnectionSecretsAndChecks(group, store, rbac, audit, vault, queryService);
    }
}
