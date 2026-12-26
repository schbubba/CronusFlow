using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using StoryForge.App.Security;
using StoryForge.App.Web.SystemApi;
using StoryForge.Calendar;
using StoryForge.Calendar.Audit;

namespace StoryForge.App.Web.Calendar;

internal static partial class CalendarConnectionsEndpoints
{
    private static void MapBindingRoutes(
        WebApplication app,
        CalendarConnectionRuntime runtime,
        IdempotencyStore idempotency)
    {
        var store = runtime.Store;
        var rbac = runtime.Rbac;
        var policy = runtime.Policy;
        var audit = runtime.Audit;

        app.MapPost("/api/calendar/connections/{connectionId}/bindings",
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
                var input = CalendarRequestParser.ParseConnectionBind(json);
                var connection = store.GetConnection(scope.OrganizationId, connectionId);
                if (connection is null)
                {
                    return CalendarProblems.NotFound(context);
                }

                if (!runtime.CanManageConnection(scope, connection))
                {
                    return CalendarProblems.Forbidden(context);
                }

                var calendarDecision = policy.AuthorizeCalendar(
                    scope.Principal,
                    input.CalendarId,
                    CalendarAccessLevel.Manage);
                if (!calendarDecision.IsAllowed)
                {
                    return CalendarEndpointSupport.FromDecision(context, calendarDecision);
                }

                var calendar = store.GetCalendar(scope.OrganizationId, input.CalendarId);
                if (calendar is null || calendar.Status != CalendarStatus.Active)
                {
                    return CalendarProblems.NotFound(context);
                }

                if (connection.Status != CalendarConnectionStatus.Connected)
                {
                    return CalendarProblems.Conflict(
                        context,
                        "calendar.connection.not-connected",
                        "The connection is not connected.");
                }

                if (store.ListBindingsForConnection(scope.OrganizationId, connectionId)
                    .Any(binding => string.Equals(
                        binding.CalendarId,
                        input.CalendarId,
                        StringComparison.Ordinal)))
                {
                    return CalendarProblems.Conflict(
                        context,
                        "calendar.binding.conflict",
                        "The connection is already bound to this calendar.");
                }

                if (audit.Preflight(context) is { } unavailable)
                {
                    return unavailable;
                }

                var cancellationToken = context.RequestAborted;
                CalendarOAuthSecret secret;
                try
                {
                    secret = await runtime
                        .ResolveAccessTokenAsync(connection, cancellationToken)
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
                catch (CalendarVaultException)
                {
                    return await MarkNeedsReauthForEndpointAsync(
                            context,
                            audit,
                            runtime,
                            connection,
                            "owner_removed")
                        .ConfigureAwait(false);
                }
                catch (ProviderTransientException)
                {
                    return CalendarProblems.Create(
                        context,
                        StatusCodes.Status502BadGateway,
                        "calendar.google.unavailable",
                        "Google unavailable",
                        "The Google Calendar endpoint could not be reached.");
                }

                ProviderCalendar secondary;
                try
                {
                    secondary = await runtime.Provider
                        .CreateSecondaryCalendarAsync(
                            secret.AccessToken,
                            $"StoryForge - {calendar.Name}",
                            cancellationToken)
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
                        "The dedicated Google calendar could not be created.");
                }
                catch (ProviderValidationException)
                {
                    return CalendarProblems.Create(
                        context,
                        StatusCodes.Status502BadGateway,
                        "calendar.google.invalid-response",
                        "Google invalid response",
                        "Google returned an invalid calendar response.");
                }

                var now = DateTimeOffset.UtcNow;
                var direction = runtime.TwoWayEnabled
                    ? CalendarSyncBindingDirection.TwoWay
                    : CalendarSyncBindingDirection.Outbound;
                var binding = store.CreateBinding(new CalendarSyncBindingRecord(
                    CalendarIds.NewSyncBinding(),
                    scope.OrganizationId,
                    connection.ConnectionId,
                    calendar.CalendarId,
                    direction,
                    CalendarSyncBindingStatus.Active,
                    secondary.ExternalCalendarId,
                    SyncToken: null,
                    ChannelMetadataJson: null,
                    LastSuccessAt: null,
                    LastErrorCode: null,
                    Version: 1,
                    CreatedAt: now,
                    UpdatedAt: now));
                audit.RecordMandatory(
                    context,
                    new CalendarAuditEvent(
                        CalendarAuditEvents.ConnectionChanged,
                        scope.OrganizationId,
                        "bind",
                        "calendar_connection",
                        connection.ConnectionId,
                        new Dictionary<string, object?>
                        {
                            ["connectionId"] = connection.ConnectionId,
                            ["changedFields"] = new[] { "binding" },
                            ["status"] = "connected",
                            ["version"] = connection.Version,
                            ["bindingId"] = binding.BindingId,
                            ["calendarId"] = binding.CalendarId,
                        }),
                    rollback: () =>
                    {
                        try
                        {
                            store.UpdateBinding(
                                binding with
                                {
                                    Status = CalendarSyncBindingStatus.Disabled,
                                    LastErrorCode = "audit_unavailable",
                                },
                                binding.Version,
                                DateTimeOffset.UtcNow);
                        }
                        catch (Exception)
                        {
                        }
                    });
                return CalendarEndpointSupport.Complete(
                    context,
                    idempotency,
                    scopedKey,
                    fingerprint,
                    StatusCodes.Status201Created,
                    BindingDto(binding),
                    etag: BindingEtag(binding.BindingId, binding.Version));
            }).ConfigureAwait(false);
        });

        app.MapGet("/api/calendar/connections/{connectionId}/bindings",
            (string connectionId, HttpContext context) =>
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
                var connection = store.GetConnection(scope.OrganizationId, connectionId);
                if (connection is null || !runtime.CanViewConnection(scope, connection))
                {
                    return CalendarProblems.NotFound(context);
                }

                var bindings = store.ListBindingsForConnection(scope.OrganizationId, connectionId)
                    .Select(BindingDto)
                    .ToArray();
                return Results.Json(
                    new CalendarBindingListDto(bindings),
                    CalendarEndpointSupport.JsonOptions);
            });
        });
    }
}
