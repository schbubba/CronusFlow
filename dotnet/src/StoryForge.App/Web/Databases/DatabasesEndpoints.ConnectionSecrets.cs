using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using StoryForge.App.Audit;
using StoryForge.App.Security;
using StoryForge.Conductor.Projects;
using StoryForge.Databases;

namespace StoryForge.App.Web.Databases;

internal static partial class DatabasesEndpoints
{
    private static void MapConnectionSecretsAndChecks(
        RouteGroupBuilder group,
        IDatabasesStore store,
        RbacService rbac,
        DatabasesAuditRecorder audit,
        IDatabaseSecretVault vault,
        DatabaseQueryService queryService)
    {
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

                queryService.RetireConnectionPools(organizationId, connectionId);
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

                queryService.RetireConnectionPools(organizationId, connectionId);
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
}
