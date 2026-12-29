using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using StoryForge.App.Audit;
using StoryForge.App.Security;
using StoryForge.App.Web.SystemApi;
using StoryForge.Calendar;
using StoryForge.Calendar.Audit;

namespace StoryForge.App.Web.Calendar;

internal static partial class CalendarEventEndpoints
{
    private static void MapOccurrences(
        WebApplication app,
        ICalendarStore store,
        RbacService rbac,
        CalendarAccessPolicy policy,
        CalendarAuditRecorder audit,
        IdempotencyStore idempotency)
    {
        app.MapPatch("/api/calendar/events/{eventId}/occurrences/{occurrenceKey}",
            async Task<IResult> (string eventId, string occurrenceKey, HttpContext context) =>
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
                var access = policy.AuthorizeEvent(
                    scope.Principal,
                    eventId,
                    CalendarAccessLevel.Write,
                    includeCancelled: true);
                if (!access.IsAllowed)
                {
                    return CalendarEndpointSupport.FromDecision(context, access.Decision);
                }

                if (access.Event is null || access.Calendar is null)
                {
                    return CalendarProblems.NotFound(context);
                }

                var current = access.Event;
                if (current.Status == CalendarEventStatus.Cancelled)
                {
                    return CalendarProblems.Conflict(
                        context,
                        "calendar.event.cancelled",
                        "A cancelled event cannot be updated.");
                }

                var currentEtag = CalendarEndpointSupport.EventEtag(
                    current.EventId,
                    current.Version);
                if (CalendarEndpointSupport.CheckIfMatch(context, currentEtag) is { } precondition)
                {
                    return precondition;
                }

                if (!CalendarRecurrenceExpander.IsOccurrenceKeyInSeries(
                        access.Calendar,
                        current,
                        occurrenceKey))
                {
                    return OccurrenceNotFound(context);
                }

                var input = CalendarRequestParser.ParseOccurrencePatch(json, current.Time);
                var existing = current.Exceptions.FirstOrDefault(exception =>
                    string.Equals(
                        exception.OccurrenceKey,
                        occurrenceKey,
                        StringComparison.Ordinal));
                var exceptionRecord = new CalendarOccurrenceException(
                    current.EventId,
                    occurrenceKey,
                    CalendarOccurrenceExceptionAction.Modified,
                    input.ReplacementTime,
                    input.TitleSpecified ? input.Title : existing?.Title,
                    input.DescriptionSpecified ? input.Description : existing?.Description,
                    input.LocationSpecified ? input.Location : existing?.Location,
                    input.MeetingUrlSpecified ? input.MeetingUrl : existing?.MeetingUrl,
                    input.RemindersSpecified ? input.Reminders : existing?.Reminders);
                var exceptions = current.Exceptions
                    .Where(exception => !string.Equals(
                        exception.OccurrenceKey,
                        occurrenceKey,
                        StringComparison.Ordinal))
                    .Append(exceptionRecord)
                    .ToArray();
                var updated = current with
                {
                    Exceptions = exceptions,
                    Sequence = current.Sequence + 1,
                    Version = current.Version + 1,
                    UpdatedAt = DateTimeOffset.UtcNow,
                };
                if (audit.Preflight(context) is { } unavailable)
                {
                    return unavailable;
                }

                var result = store.UpdateEvent(updated, updated.UpdatedAt);
                var changedFields = OccurrenceChangedFields(existing, exceptionRecord);
                audit.RecordMandatory(
                    context,
                    new CalendarAuditEvent(
                        CalendarAuditEvents.EventUpdated,
                        scope.OrganizationId,
                        "update",
                        "calendar_event",
                        result.EventId,
                        new Dictionary<string, object?>
                        {
                            ["eventId"] = result.EventId,
                            ["calendarId"] = result.CalendarId,
                            ["changeType"] = "occurrence",
                            ["changedFields"] = changedFields.ToArray(),
                            ["version"] = result.Version,
                            ["occurrenceId"] = occurrenceKey,
                        }),
                    rollback: () => store.RestoreEventForRollback(current));
                return CalendarEndpointSupport.Complete(
                    context,
                    idempotency,
                    scopedKey,
                    fingerprint,
                    StatusCodes.Status200OK,
                    CalendarDtoMapper.Event(result),
                    etag: CalendarEndpointSupport.EventEtag(result.EventId, result.Version));
            });
        });

        app.MapDelete("/api/calendar/events/{eventId}/occurrences/{occurrenceKey}",
            async Task<IResult> (string eventId, string occurrenceKey, HttpContext context) =>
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

            return CalendarEndpointSupport.Execute(context, () =>
            {
                var access = policy.AuthorizeEvent(
                    scope.Principal,
                    eventId,
                    CalendarAccessLevel.Write,
                    includeCancelled: true);
                if (!access.IsAllowed)
                {
                    return CalendarEndpointSupport.FromDecision(context, access.Decision);
                }

                if (access.Event is null || access.Calendar is null)
                {
                    return CalendarProblems.NotFound(context);
                }

                var current = access.Event;
                if (current.Status == CalendarEventStatus.Cancelled)
                {
                    return CalendarProblems.Conflict(
                        context,
                        "calendar.event.cancelled",
                        "A cancelled event cannot be updated.");
                }

                var currentEtag = CalendarEndpointSupport.EventEtag(
                    current.EventId,
                    current.Version);
                if (CalendarEndpointSupport.CheckIfMatch(context, currentEtag) is { } precondition)
                {
                    return precondition;
                }

                if (!CalendarRecurrenceExpander.IsOccurrenceKeyInSeries(
                        access.Calendar,
                        current,
                        occurrenceKey))
                {
                    return OccurrenceNotFound(context);
                }

                var existing = current.Exceptions.FirstOrDefault(exception =>
                    string.Equals(
                        exception.OccurrenceKey,
                        occurrenceKey,
                        StringComparison.Ordinal));
                if (existing?.Action == CalendarOccurrenceExceptionAction.Cancelled)
                {
                    return CalendarEndpointSupport.Complete(
                        context,
                        idempotency,
                        scopedKey,
                        fingerprint,
                        StatusCodes.Status200OK,
                        CalendarDtoMapper.Event(current),
                        etag: currentEtag);
                }

                var exceptions = current.Exceptions
                    .Where(exception => !string.Equals(
                        exception.OccurrenceKey,
                        occurrenceKey,
                        StringComparison.Ordinal))
                    .Append(new CalendarOccurrenceException(
                        current.EventId,
                        occurrenceKey,
                        CalendarOccurrenceExceptionAction.Cancelled))
                    .ToArray();
                var updated = current with
                {
                    Exceptions = exceptions,
                    Sequence = current.Sequence + 1,
                    Version = current.Version + 1,
                    UpdatedAt = DateTimeOffset.UtcNow,
                };
                if (audit.Preflight(context) is { } unavailable)
                {
                    return unavailable;
                }

                var result = store.UpdateEvent(updated, updated.UpdatedAt);
                audit.RecordMandatory(
                    context,
                    new CalendarAuditEvent(
                        CalendarAuditEvents.EventCancelled,
                        scope.OrganizationId,
                        "cancel",
                        "calendar_event",
                        result.EventId,
                        new Dictionary<string, object?>
                        {
                            ["eventId"] = result.EventId,
                            ["calendarId"] = result.CalendarId,
                            ["version"] = result.Version,
                            ["occurrenceId"] = occurrenceKey,
                            ["reasonCode"] = "user_requested",
                        }),
                    rollback: () => store.RestoreEventForRollback(current));
                return CalendarEndpointSupport.Complete(
                    context,
                    idempotency,
                    scopedKey,
                    fingerprint,
                    StatusCodes.Status200OK,
                    CalendarDtoMapper.Event(result),
                    etag: CalendarEndpointSupport.EventEtag(result.EventId, result.Version));
            });
        });
    }
}
