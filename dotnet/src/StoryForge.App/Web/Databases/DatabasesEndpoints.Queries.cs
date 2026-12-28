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
    private static void MapQueries(
        RouteGroupBuilder group,
        IDatabasesStore store,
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
        MapQueryVersions(group, store, rbac, projects, audit, queryService);
    }
}
