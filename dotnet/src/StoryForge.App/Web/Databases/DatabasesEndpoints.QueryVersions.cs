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
    private static void MapQueryVersions(
        RouteGroupBuilder group,
        IDatabasesStore store,
        RbacService rbac,
        ProjectStore projects,
        DatabasesAuditRecorder audit,
        DatabaseQueryService queryService)
    {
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
}
