using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using StoryForge.App.Security;
using StoryForge.App.Web.SystemApi;
using StoryForge.Calendar;
using StoryForge.Calendar.Audit;

namespace StoryForge.App.Web.Calendar;

internal static partial class CalendarConnectionsEndpoints
{
    private static void MapSyncRoutes(
        WebApplication app,
        CalendarConnectionRuntime runtime,
        IdempotencyStore idempotency,
        CalendarSyncWorker worker)
    {
        var store = runtime.Store;
        var rbac = runtime.Rbac;
        var policy = runtime.Policy;
        var audit = runtime.Audit;
        var manualSyncLimiter = new CalendarFeedRateLimiter(60, 1000);

        app.MapPatch("/api/calendar/sync/bindings/{bindingId}",
            async Task<IResult> (string bindingId, HttpContext context) =>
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

            return CalendarEndpointSupport.Execute(context, () =>
            {
                var input = CalendarRequestParser.ParseBindingStatus(json);
                var current = store.GetBinding(scope.OrganizationId, bindingId);
                if (current is null)
                {
                    return CalendarProblems.NotFound(context);
                }

                var connection = store.GetConnection(scope.OrganizationId, current.ConnectionId);
                if (connection is null || !runtime.CanManageConnection(scope, connection))
                {
                    return CalendarProblems.Forbidden(context);
                }

                var calendarDecision = policy.AuthorizeCalendar(
                    scope.Principal,
                    current.CalendarId,
                    CalendarAccessLevel.Manage);
                if (!calendarDecision.IsAllowed)
                {
                    return CalendarEndpointSupport.FromDecision(context, calendarDecision);
                }

                var currentEtag = BindingEtag(current.BindingId, current.Version);
                if (CalendarEndpointSupport.CheckIfMatch(context, currentEtag) is { } precondition)
                {
                    return precondition;
                }

                if (current.Status == CalendarSyncBindingStatus.Disabled
                    && input.Status != "disabled")
                {
                    return CalendarProblems.Conflict(
                        context,
                        "calendar.binding.disabled",
                        "A disabled binding must be re-bound after reconnecting.");
                }

                var target = input.Status switch
                {
                    "active" => CalendarSyncBindingStatus.Active,
                    "paused" => CalendarSyncBindingStatus.Paused,
                    _ => CalendarSyncBindingStatus.Disabled,
                };
                if (current.Status == target)
                {
                    return CalendarEndpointSupport.Complete(
                        context,
                        idempotency,
                        scopedKey,
                        fingerprint,
                        StatusCodes.Status200OK,
                        BindingDto(current),
                        etag: currentEtag);
                }

                if (audit.Preflight(context) is { } unavailable)
                {
                    return unavailable;
                }

                var now = DateTimeOffset.UtcNow;
                var updated = store.UpdateBinding(
                    current with
                    {
                        Status = target,
                        LastErrorCode = target == CalendarSyncBindingStatus.Active
                            ? null
                            : current.LastErrorCode,
                    },
                    current.Version,
                    now);
                audit.RecordMandatory(
                    context,
                    new CalendarAuditEvent(
                        CalendarAuditEvents.ConnectionChanged,
                        scope.OrganizationId,
                        "binding",
                        "calendar_connection",
                        connection.ConnectionId,
                        new Dictionary<string, object?>
                        {
                            ["connectionId"] = connection.ConnectionId,
                            ["changedFields"] = new[] { "status" },
                            ["status"] = input.Status,
                            ["version"] = connection.Version,
                            ["bindingId"] = updated.BindingId,
                            ["calendarId"] = updated.CalendarId,
                        }),
                    rollback: () => store.RestoreBindingForRollback(current));
                return CalendarEndpointSupport.Complete(
                    context,
                    idempotency,
                    scopedKey,
                    fingerprint,
                    StatusCodes.Status200OK,
                    BindingDto(updated),
                    etag: BindingEtag(updated.BindingId, updated.Version));
            });
        });

        app.MapPost("/api/calendar/connections/{connectionId}/sync",
            async Task<IResult> (string connectionId, HttpContext context) =>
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

            var connection = store.GetConnection(scope.OrganizationId, connectionId);
            if (connection is null || !runtime.CanViewConnection(scope, connection))
            {
                return CalendarProblems.NotFound(context);
            }

            if (!runtime.CanManageConnection(scope, connection))
            {
                return CalendarProblems.Forbidden(context);
            }

            if (connection.Status != CalendarConnectionStatus.Connected)
            {
                return CalendarProblems.Conflict(
                    context,
                    "calendar.connection.not-connected",
                    "The connection is not connected.");
            }

            if (!manualSyncLimiter.TryConsume(
                    "token:sync:" + connection.ConnectionId,
                    DateTimeOffset.UtcNow,
                    out var retryAfter))
            {
                context.Response.Headers.RetryAfter = retryAfter.ToString(
                    System.Globalization.CultureInfo.InvariantCulture);
                return CalendarProblems.Create(
                    context,
                    StatusCodes.Status429TooManyRequests,
                    "calendar.sync.rate-limited",
                    "Sync rate limited",
                    "Manual sync was requested too often. Try again later.");
            }

            return await CalendarEndpointSupport.ExecuteAsync(context, async () =>
            {
                var now = DateTimeOffset.UtcNow;
                var skipped = new List<CalendarSyncSkippedDto>();
                var enqueued = 0;
                foreach (var binding in store.ListBindingsForConnection(
                             scope.OrganizationId,
                             connection.ConnectionId))
                {
                    if (binding.Status != CalendarSyncBindingStatus.Active)
                    {
                        continue;
                    }

                    enqueued += runtime.EnqueueForBinding(binding, now, skipped);
                }

                var result = await worker
                    .RunOnceAsync(
                        scope.OrganizationId,
                        now,
                        connection.ConnectionId,
                        context.RequestAborted)
                    .ConfigureAwait(false);
                return Results.Json(
                    new CalendarManualSyncDto(
                        Queued: true,
                        enqueued,
                        result.Succeeded,
                        skipped,
                        result),
                    CalendarEndpointSupport.JsonOptions);
            }).ConfigureAwait(false);
        });

        app.MapGet("/api/calendar/sync/status", (HttpContext context) =>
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
                var now = DateTimeOffset.UtcNow;
                var outbox = store.ListOutbox(scope.OrganizationId, null, 500);
                var conflicts = store.ListConflicts(
                    scope.OrganizationId,
                    CalendarSyncConflictState.Open,
                    500);
                var statuses = new List<CalendarSyncConnectionStatusDto>();
                foreach (var connection in store.ListConnections(scope.OrganizationId, limit: 200))
                {
                    if (!runtime.CanViewConnection(scope, connection))
                    {
                        continue;
                    }

                    var bindings = new List<CalendarSyncBindingStatusDto>();
                    foreach (var binding in store.ListBindingsForConnection(
                                 scope.OrganizationId,
                                 connection.ConnectionId))
                    {
                        var bindingOutbox = outbox
                            .Where(item => string.Equals(
                                item.BindingId,
                                binding.BindingId,
                                StringComparison.Ordinal))
                            .ToArray();
                        var skippedCount = 0;
                        try
                        {
                            var range = store.QueryEventsForRange(
                                scope.OrganizationId,
                                [binding.CalendarId],
                                now.AddYears(-2),
                                now.AddYears(10),
                                includeCancelled: false,
                                limit: 500);
                            skippedCount = range.Events.Count(item =>
                                !CalendarSyncSnapshot.IsSyncable(item));
                        }
                        catch (CalendarValidationException)
                        {
                        }

                        bindings.Add(new CalendarSyncBindingStatusDto(
                            binding.BindingId,
                            binding.CalendarId,
                            DirectionToken(binding.Direction),
                            BindingStatusToken(binding.Status),
                            binding.ExternalCalendarId,
                            binding.LastSuccessAt,
                            binding.LastErrorCode,
                            bindingOutbox.Count(item =>
                                item.Status == CalendarSyncOutboxStatus.Pending
                                || item.Status == CalendarSyncOutboxStatus.Dispatching),
                            bindingOutbox.Count(item =>
                                item.Status == CalendarSyncOutboxStatus.Unknown),
                            bindingOutbox.Count(item =>
                                item.Status == CalendarSyncOutboxStatus.Failed),
                            conflicts.Count(item => string.Equals(
                                item.BindingId,
                                binding.BindingId,
                                StringComparison.Ordinal)),
                            skippedCount,
                            binding.Version));
                    }

                    statuses.Add(new CalendarSyncConnectionStatusDto(
                        connection.ConnectionId,
                        connection.Provider,
                        OwnerTypeToken(connection.OwnerType),
                        ConnectionStatusToken(connection.Status),
                        bindings));
                }

                return Results.Json(
                    new CalendarSyncStatusDto(statuses),
                    CalendarEndpointSupport.JsonOptions);
            });
        });
    }
}
