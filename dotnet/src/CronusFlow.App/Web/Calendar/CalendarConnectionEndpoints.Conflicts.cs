using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using CronusFlow.App.Security;
using CronusFlow.App.Web.SystemApi;
using CronusFlow.Calendar;
using CronusFlow.Calendar.Audit;

namespace CronusFlow.App.Web.Calendar;

internal static partial class CalendarConnectionsEndpoints
{
    private static void MapConflictRoutes(
        WebApplication app,
        CalendarConnectionRuntime runtime,
        IdempotencyStore idempotency,
        CalendarSyncWorker worker)
    {
        var store = runtime.Store;
        var rbac = runtime.Rbac;
        var policy = runtime.Policy;
        var audit = runtime.Audit;

        app.MapGet("/api/calendar/sync/conflicts", (HttpContext context) =>
        {
            if (!CalendarEndpointSupport.TryResolveScope(
                    context,
                    rbac,
                    RbacPermissions.CalendarWrite,
                    out var scope,
                    out var error))
            {
                return error!;
            }

            return CalendarEndpointSupport.Execute(context, () =>
            {
                var list = new List<CalendarSyncConflictDto>();
                foreach (var conflict in store.ListConflicts(
                             scope.OrganizationId,
                             CalendarSyncConflictState.Open,
                             200))
                {
                    var binding = store.GetBinding(scope.OrganizationId, conflict.BindingId);
                    var connection = store.GetConnection(scope.OrganizationId, conflict.ConnectionId);
                    if (binding is null
                        || connection is null
                        || !runtime.CanViewConnection(scope, connection)
                        || !policy.AuthorizeCalendar(
                            scope.Principal,
                            binding.CalendarId,
                            CalendarAccessLevel.Read).IsAllowed)
                    {
                        continue;
                    }

                    list.Add(ConflictDto(conflict));
                }

                return Results.Json(
                    new CalendarSyncConflictListDto(list),
                    CalendarEndpointSupport.JsonOptions);
            });
        });

        app.MapPost("/api/calendar/sync/conflicts/{conflictId}/resolve",
            async Task<IResult> (string conflictId, HttpContext context) =>
        {
            if (!CalendarEndpointSupport.TryResolveScope(
                    context,
                    rbac,
                    RbacPermissions.CalendarWrite,
                    out var scope,
                    out var error))
            {
                return error!;
            }

            if (CalendarEndpointSupport.RequireIdempotencyKey(context, out var key) is { } keyError)
            {
                return keyError;
            }

            var (body, bodyError) = await CalendarEndpointSupport.ReadBodyAsync(context);
            if (bodyError is not null)
            {
                return bodyError;
            }

            var scopedKey = CalendarEndpointSupport.ScopedIdempotencyKey(scope, context, key);
            using var gate = await idempotency.LockAsync(scopedKey, context.RequestAborted);
            if (CalendarEndpointSupport.TryReplay(
                    context,
                    idempotency,
                    scopedKey,
                    body!,
                    out var fingerprint) is { } replay)
            {
                return replay;
            }

            if (!CalendarEndpointSupport.TryParseObject(
                    context,
                    body!,
                    allowEmpty: false,
                    out var json,
                    out var parseError))
            {
                return parseError!;
            }

            return await CalendarEndpointSupport.ExecuteAsync(context, async () =>
            {
                var input = CalendarRequestParser.ParseConflictResolve(json);
                var conflict = store.GetConflict(scope.OrganizationId, conflictId);
                if (conflict is null)
                {
                    return CalendarProblems.NotFound(context);
                }

                var binding = store.GetBinding(scope.OrganizationId, conflict.BindingId);
                var connection = store.GetConnection(scope.OrganizationId, conflict.ConnectionId);
                if (binding is null || connection is null
                    || !runtime.CanManageConnection(scope, connection))
                {
                    return CalendarProblems.Forbidden(context);
                }

                var calendarDecision = policy.AuthorizeCalendar(
                    scope.Principal,
                    binding.CalendarId,
                    CalendarAccessLevel.Manage);
                if (!calendarDecision.IsAllowed)
                {
                    return CalendarEndpointSupport.FromDecision(context, calendarDecision);
                }

                var currentEtag = ConflictEtag(conflict.ConflictId, conflict.Version);
                if (CalendarEndpointSupport.CheckIfMatch(context, currentEtag) is { } precondition)
                {
                    return precondition;
                }

                if (conflict.State != CalendarSyncConflictState.Open)
                {
                    return CalendarProblems.Conflict(
                        context,
                        "calendar.conflict.already-resolved",
                        "The conflict is already resolved.");
                }

                if (input.Resolution == "external" && !runtime.TwoWayEnabled)
                {
                    return CalendarProblems.Forbidden(
                        context,
                        "calendar.sync.two-way-disabled",
                        "Two-way Google sync is not enabled on this host.");
                }

                if (audit.Preflight(context) is { } unavailable)
                {
                    return unavailable;
                }

                var now = DateTimeOffset.UtcNow;
                var fields = ParseConflictFields(conflict.FieldsJson);
                var safeFields = fields.Count == 0 ? ["status"] : fields;
                CalendarSyncConflictRecord resolved;
                if (input.Resolution == "local")
                {
                    var calendarEvent = store.GetEvent(
                        scope.OrganizationId,
                        conflict.EventId,
                        includeCancelled: true);
                    if (calendarEvent is null)
                    {
                        return CalendarProblems.NotFound(context);
                    }

                    var mapping = store.GetMappingForEvent(
                        scope.OrganizationId,
                        binding.BindingId,
                        conflict.EventId);
                    if (mapping is not null
                        && (conflict.ExternalEtag is not null
                            || conflict.ExternalHash is not null))
                    {
                        store.UpdateMapping(
                            mapping with
                            {
                                ExternalEtag = conflict.ExternalEtag ?? mapping.ExternalEtag,
                                LastSyncedHash = conflict.ExternalHash ?? mapping.LastSyncedHash,
                                UpdatedAt = now,
                            },
                            mapping.UpdatedAt);
                    }

                    runtime.EnqueueEventForBinding(
                        binding,
                        calendarEvent,
                        now,
                        $"resolve{conflict.Version}");
                    resolved = store.ResolveConflict(
                        scope.OrganizationId,
                        conflict.ConflictId,
                        CalendarSyncConflictState.ResolvedLocal,
                        conflict.Version,
                        now);
                }
                else
                {
                    try
                    {
                        await worker.ApplyExternalResolutionAsync(
                                conflict,
                                now,
                                context.RequestAborted)
                            .ConfigureAwait(false);
                    }
                    catch (ProviderAuthException)
                    {
                        return await MarkNeedsReauthForEndpointAsync(
                                context,
                                audit,
                                runtime,
                                connection,
                                "scope_revoked")
                            .ConfigureAwait(false);
                    }
                    catch (ProviderTransientException)
                    {
                        return CalendarProblems.Create(
                            context,
                            StatusCodes.Status502BadGateway,
                            "calendar.google.unavailable",
                            "Google unavailable",
                            "The external event could not be read for conflict resolution.");
                    }
                    catch (CalendarRequestException exception)
                    {
                        return CalendarProblems.FromException(context, exception);
                    }

                    resolved = store.ResolveConflict(
                        scope.OrganizationId,
                        conflict.ConflictId,
                        CalendarSyncConflictState.ResolvedExternal,
                        conflict.Version,
                        now);
                }

                audit.RecordMandatory(
                    context,
                    new CalendarAuditEvent(
                        CalendarAuditEvents.SyncConflictResolved,
                        scope.OrganizationId,
                        "resolve",
                        "calendar_sync_conflict",
                        resolved.ConflictId,
                        new Dictionary<string, object?>
                        {
                            ["conflictId"] = resolved.ConflictId,
                            ["eventId"] = resolved.EventId,
                            ["resolution"] = input.Resolution,
                            ["fieldsResolved"] = safeFields.ToArray(),
                        }));
                return CalendarEndpointSupport.Complete(
                    context,
                    idempotency,
                    scopedKey,
                    fingerprint,
                    StatusCodes.Status200OK,
                    new CalendarSyncConflictResolvedDto(
                        resolved.ConflictId,
                        resolved.State == CalendarSyncConflictState.ResolvedLocal
                            ? "resolved_local"
                            : "resolved_external",
                        input.Resolution,
                        resolved.EventId,
                        safeFields,
                        resolved.Version),
                    etag: ConflictEtag(resolved.ConflictId, resolved.Version));
            }).ConfigureAwait(false);
        });
    }
}
