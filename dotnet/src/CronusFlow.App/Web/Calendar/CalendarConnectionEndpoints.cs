using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using CronusFlow.App.Security;
using CronusFlow.App.Web.SystemApi;
using CronusFlow.Calendar;
using CronusFlow.Calendar.Audit;

namespace CronusFlow.App.Web.Calendar;

internal sealed record CalendarConnectionDto(
    string ConnectionId,
    string Provider,
    string OwnerType,
    string OwnerUserId,
    string Status,
    IReadOnlyList<string> GrantedScopes,
    string? AccountLabel,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? RevokedAt,
    int Version);

internal sealed record CalendarConnectionListDto(
    IReadOnlyList<CalendarConnectionDto> Connections);

internal sealed record GoogleConnectionStartDto(
    string AuthorizationUrl,
    string State,
    string CodeChallenge,
    string CodeChallengeMethod,
    IReadOnlyList<string> Scopes,
    string ConsentText,
    string ReturnRoute);

internal sealed record GoogleConnectionCallbackDto(
    CalendarConnectionDto Connection,
    string ReturnRoute);

internal sealed record CalendarBindingDto(
    string BindingId,
    string ConnectionId,
    string CalendarId,
    string Direction,
    string Status,
    string ExternalCalendarId,
    DateTimeOffset? LastSuccessAt,
    string? LastErrorCode,
    int Version,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

internal sealed record CalendarBindingListDto(
    IReadOnlyList<CalendarBindingDto> Bindings);

internal sealed record CalendarSyncBindingStatusDto(
    string BindingId,
    string CalendarId,
    string Direction,
    string Status,
    string ExternalCalendarId,
    DateTimeOffset? LastSuccessAt,
    string? LastErrorCode,
    int PendingCount,
    int UnknownCount,
    int FailedCount,
    int ConflictCount,
    int SkippedUnsupportedCount,
    int Version);

internal sealed record CalendarSyncConnectionStatusDto(
    string ConnectionId,
    string Provider,
    string OwnerType,
    string Status,
    IReadOnlyList<CalendarSyncBindingStatusDto> Bindings);

internal sealed record CalendarSyncStatusDto(
    IReadOnlyList<CalendarSyncConnectionStatusDto> Connections);

internal sealed record CalendarSyncConflictDto(
    string ConflictId,
    string ConnectionId,
    string BindingId,
    string EventId,
    IReadOnlyList<string> Fields,
    int LocalVersion,
    string? ExternalEtag,
    string State,
    int Version,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

internal sealed record CalendarSyncConflictListDto(
    IReadOnlyList<CalendarSyncConflictDto> Conflicts);

internal sealed record CalendarSyncConflictResolvedDto(
    string ConflictId,
    string State,
    string Resolution,
    string EventId,
    IReadOnlyList<string> FieldsResolved,
    int Version);

internal sealed record CalendarManualSyncDto(
    bool Queued,
    int Enqueued,
    int Processed,
    IReadOnlyList<CalendarSyncSkippedDto> Skipped,
    CalendarSyncRunResult Result);

/// <summary>
/// Google OAuth connection lifecycle, app-created secondary calendar binding,
/// sync status, manual sync and conflict resolution routes. No token, code or
/// event content appears in any response or audit metadata.
/// </summary>
internal static partial class CalendarConnectionsEndpoints
{
    private const string ConsentText =
        "CronusFlow will create and use a dedicated secondary Google calendar for the selected CronusFlow calendar. "
        + "Only selected native single and all-day CronusFlow events sync. "
        + "Disconnecting stops future sync but does not delete copies already stored in Google Calendar.";

    public static void Map(
        WebApplication app,
        CalendarConnectionRuntime runtime)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(runtime);
        var store = runtime.Store;
        var rbac = runtime.Rbac;
        var audit = runtime.Audit;
        var idempotency = new IdempotencyStore();
        var worker = new CalendarSyncWorker(runtime);

        app.MapPost("/api/calendar/connections/google/start",
            async Task<IResult> (HttpContext context) =>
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

            if (!runtime.IsGoogleConfigured)
            {
                return CalendarProblems.Create(
                    context,
                    StatusCodes.Status503ServiceUnavailable,
                    "calendar.google.not-configured",
                    "Google Calendar not configured",
                    "Google Calendar connection is not configured on this host.");
            }

            var (body, bodyError) = await CalendarEndpointSupport.ReadBodyAsync(context);
            if (bodyError is not null)
            {
                return bodyError;
            }

            if (!CalendarEndpointSupport.TryParseObject(
                    context,
                    body!,
                    allowEmpty: true,
                    out var json,
                    out var parseError))
            {
                return parseError!;
            }

            return CalendarEndpointSupport.Execute(context, () =>
            {
                var input = CalendarRequestParser.ParseGoogleConnectionStart(json);
                if (input.OwnerType == CalendarConnectionOwnerType.Organization
                    && !runtime.HasOrganizationPermission(
                        scope,
                        RbacPermissions.CalendarConnectionsManage))
                {
                    return CalendarProblems.Forbidden(
                        context,
                        "calendar.connections.forbidden",
                        "Organization calendar connections require calendar.connections.manage.");
                }

                var state = runtime.OAuthStates.Issue(
                    scope.Principal.Id,
                    scope.OrganizationId,
                    input.OwnerType,
                    input.ReturnRoute,
                    runtime.Options.RedirectUri,
                    DateTimeOffset.UtcNow,
                    runtime.Options.StateLifetime);
                var challenge = CalendarOAuthStateStore.CodeChallenge(state.CodeVerifier);
                var url = BuildAuthorizationUrl(runtime.Options, state.State, challenge);
                return Results.Json(
                    new GoogleConnectionStartDto(
                        url,
                        state.State,
                        challenge,
                        "S256",
                        runtime.Options.RequestedScopes,
                        ConsentText,
                        state.ReturnRoute),
                    CalendarEndpointSupport.JsonOptions);
            });
        });

        app.MapGet("/api/calendar/connections/google/callback",
            async Task<IResult> (HttpContext context) =>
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

            if (!runtime.IsGoogleConfigured)
            {
                return CalendarProblems.Create(
                    context,
                    StatusCodes.Status503ServiceUnavailable,
                    "calendar.google.not-configured",
                    "Google Calendar not configured",
                    "Google Calendar connection is not configured on this host.");
            }

            var cancellationToken = context.RequestAborted;
            var errorCode = context.Request.Query["error"].FirstOrDefault();
            var code = context.Request.Query["code"].FirstOrDefault();
            var state = context.Request.Query["state"].FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(errorCode))
            {
                return CalendarProblems.Create(
                    context,
                    StatusCodes.Status400BadRequest,
                    "calendar.oauth.consent-denied",
                    "Consent not granted",
                    "Google authorization was not granted.");
            }

            if (string.IsNullOrWhiteSpace(code)
                || !runtime.OAuthStates.TryConsume(
                    state,
                    scope.Principal.Id,
                    scope.OrganizationId,
                    DateTimeOffset.UtcNow,
                    out var stateEntry)
                || stateEntry is null)
            {
                return CalendarProblems.Create(
                    context,
                    StatusCodes.Status400BadRequest,
                    "calendar.oauth.invalid-state",
                    "Invalid OAuth state",
                    "The OAuth state is invalid, expired or already used.");
            }

            if (stateEntry.OwnerType == CalendarConnectionOwnerType.Organization
                && !runtime.HasOrganizationPermission(
                    scope,
                    RbacPermissions.CalendarConnectionsManage))
            {
                return CalendarProblems.Forbidden(
                    context,
                    "calendar.connections.forbidden",
                    "Organization calendar connections require calendar.connections.manage.");
            }

            ProviderToken token;
            try
            {
                token = await runtime.Provider
                    .ExchangeAuthorizationCodeAsync(
                        code,
                        stateEntry.CodeVerifier,
                        stateEntry.RedirectUri,
                        cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (ProviderScopeException)
            {
                return CalendarProblems.Create(
                    context,
                    StatusCodes.Status400BadRequest,
                    "calendar.oauth.scope-not-approved",
                    "Scope not approved",
                    "The granted Google scope is not the approved calendar.app.created scope.");
            }
            catch (ProviderAuthException)
            {
                return CalendarProblems.Create(
                    context,
                    StatusCodes.Status400BadRequest,
                    "calendar.oauth.exchange-failed",
                    "OAuth exchange failed",
                    "The authorization code could not be exchanged.");
            }
            catch (ProviderTransientException)
            {
                return CalendarProblems.Create(
                    context,
                    StatusCodes.Status502BadGateway,
                    "calendar.google.unavailable",
                    "Google unavailable",
                    "The Google OAuth endpoint could not be reached.");
            }

            try
            {
                CalendarConnectionRuntime.ValidateGrantedScopes(token.Scopes);
            }
            catch (ProviderScopeException)
            {
                return CalendarProblems.Create(
                    context,
                    StatusCodes.Status400BadRequest,
                    "calendar.oauth.scope-not-approved",
                    "Scope not approved",
                    "The granted Google scope is not the approved calendar.app.created scope.");
            }

            if (audit.Preflight(context) is { } unavailable)
            {
                return unavailable;
            }

            var now = DateTimeOffset.UtcNow;
            var connectionId = CalendarIds.NewConnection();
            string reference;
            try
            {
                var secretJson = JsonSerializer.Serialize(
                    new CalendarOAuthSecret(token.AccessToken, token.RefreshToken, token.ExpiresAt),
                    CalendarEndpointSupport.JsonOptions);
                reference = await runtime.Vault
                    .StoreAsync(
                        scope.OrganizationId,
                        connectionId,
                        secretJson,
                        cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (CalendarVaultException)
            {
                return CalendarProblems.Create(
                    context,
                    StatusCodes.Status502BadGateway,
                    "calendar.vault.unavailable",
                    "Credential vault unavailable",
                    "The connection credential could not be stored securely.");
            }

            CalendarConnectionRecord connection;
            try
            {
                connection = store.CreateConnection(new CalendarConnectionRecord(
                    connectionId,
                    scope.OrganizationId,
                    stateEntry.UserId,
                    stateEntry.OwnerType,
                    "google",
                    CalendarConnectionStatus.Connected,
                    reference,
                    JsonSerializer.Serialize(
                        token.Scopes,
                        CalendarEndpointSupport.JsonOptions),
                    AccountLabel: null,
                    Version: 1,
                    CreatedAt: now,
                    UpdatedAt: now,
                    RevokedAt: null));
            }
            catch
            {
                await CleanupVaultAsync(runtime, reference, cancellationToken)
                    .ConfigureAwait(false);
                throw;
            }

            audit.RecordMandatory(
                context,
                new CalendarAuditEvent(
                    CalendarAuditEvents.ConnectionConnected,
                    scope.OrganizationId,
                    "connect",
                    "calendar_connection",
                    connection.ConnectionId,
                    new Dictionary<string, object?>
                    {
                        ["connectionId"] = connection.ConnectionId,
                        ["provider"] = connection.Provider,
                        ["ownerType"] = OwnerTypeToken(connection.OwnerType),
                        ["scopeCount"] = token.Scopes.Count,
                    }),
                rollback: () =>
                {
                    try
                    {
                        store.RevokeConnection(
                            connection.OrganizationId,
                            connection.ConnectionId,
                            connection.Version,
                            DateTimeOffset.UtcNow);
                    }
                    catch (Exception)
                    {
                    }

                    try
                    {
                        runtime.Vault.RemoveAsync(reference, CancellationToken.None)
                            .GetAwaiter()
                            .GetResult();
                    }
                    catch (Exception)
                    {
                    }
                });
            return Results.Json(
                new GoogleConnectionCallbackDto(ConnectionDto(connection), stateEntry.ReturnRoute),
                CalendarEndpointSupport.JsonOptions);
        });

        app.MapGet("/api/calendar/connections", (HttpContext context) =>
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
                var connections = store.ListConnections(scope.OrganizationId, limit: 200)
                    .Where(connection => runtime.CanViewConnection(scope, connection))
                    .Select(ConnectionDto)
                    .ToArray();
                return Results.Json(
                    new CalendarConnectionListDto(connections),
                    CalendarEndpointSupport.JsonOptions);
            });
        });

        app.MapPatch("/api/calendar/connections/{connectionId}",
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

            return CalendarEndpointSupport.Execute(context, () =>
            {
                var input = CalendarRequestParser.ParseConnectionStatus(json);
                var current = store.GetConnection(scope.OrganizationId, connectionId);
                if (current is null)
                {
                    return CalendarProblems.NotFound(context);
                }

                if (!runtime.CanDisableConnection(scope, current))
                {
                    return CalendarProblems.Forbidden(context);
                }

                var currentEtag = ConnectionEtag(current.ConnectionId, current.Version);
                if (CalendarEndpointSupport.CheckIfMatch(context, currentEtag) is { } precondition)
                {
                    return precondition;
                }

                if (current.Status == CalendarConnectionStatus.Revoked)
                {
                    return CalendarProblems.Conflict(
                        context,
                        "calendar.connection.revoked",
                        "The connection is revoked.");
                }

                if (current.Status == CalendarConnectionStatus.Disabled)
                {
                    return CalendarEndpointSupport.Complete(
                        context,
                        idempotency,
                        scopedKey,
                        fingerprint,
                        StatusCodes.Status200OK,
                        ConnectionDto(current),
                        etag: currentEtag);
                }

                if (audit.Preflight(context) is { } unavailable)
                {
                    return unavailable;
                }

                var now = DateTimeOffset.UtcNow;
                var previousBindings = store.ListBindingsForConnection(
                    scope.OrganizationId,
                    current.ConnectionId);
                store.UpdateConnection(
                    current with { Status = CalendarConnectionStatus.Disabled },
                    current.Version,
                    now);
                store.StopOutboxForConnection(
                    scope.OrganizationId,
                    current.ConnectionId,
                    "connection_disabled",
                    now);
                var updatedBindings = runtime.DisableBindingsForConnection(
                    current with { Version = current.Version + 1 },
                    now,
                    "connection_disabled");
                var updated = store.GetConnection(scope.OrganizationId, current.ConnectionId)!;
                audit.RecordMandatory(
                    context,
                    new CalendarAuditEvent(
                        CalendarAuditEvents.ConnectionChanged,
                        scope.OrganizationId,
                        "disable",
                        "calendar_connection",
                        updated.ConnectionId,
                        new Dictionary<string, object?>
                        {
                            ["connectionId"] = updated.ConnectionId,
                            ["changedFields"] = new[] { "status" },
                            ["status"] = "disabled",
                            ["version"] = updated.Version,
                        }),
                    rollback: () =>
                    {
                        store.RestoreConnectionForRollback(current);
                        foreach (var binding in previousBindings)
                        {
                            store.RestoreBindingForRollback(binding);
                        }

                        _ = updatedBindings;
                    });
                return CalendarEndpointSupport.Complete(
                    context,
                    idempotency,
                    scopedKey,
                    fingerprint,
                    StatusCodes.Status200OK,
                    ConnectionDto(updated),
                    etag: ConnectionEtag(updated.ConnectionId, updated.Version));
            });
        });

        app.MapDelete("/api/calendar/connections/{connectionId}",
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

            var current = store.GetConnection(scope.OrganizationId, connectionId);
            if (current is null)
            {
                return CalendarProblems.NotFound(context);
            }

            if (!runtime.CanManageConnection(scope, current)
                && !runtime.HasOrganizationPermission(
                    scope,
                    RbacPermissions.CalendarConnectionsManage))
            {
                return CalendarProblems.Forbidden(context);
            }

            var currentEtag = ConnectionEtag(current.ConnectionId, current.Version);
            if (CalendarEndpointSupport.CheckIfMatch(context, currentEtag) is { } precondition)
            {
                return precondition;
            }

            if (current.Status == CalendarConnectionStatus.Revoked)
            {
                return CalendarEndpointSupport.Complete(
                    context,
                    idempotency,
                    scopedKey,
                    fingerprint,
                    StatusCodes.Status200OK,
                    ConnectionDto(current),
                    etag: currentEtag);
            }

            if (audit.Preflight(context) is { } unavailable)
            {
                return unavailable;
            }

            var cancellationToken = context.RequestAborted;
            var remoteRevokeAttempted = false;
            if (!string.IsNullOrWhiteSpace(current.SecretReference))
            {
                try
                {
                    var secret = await runtime
                        .ResolveSecretAsync(current, cancellationToken)
                        .ConfigureAwait(false);
                    var token = !string.IsNullOrWhiteSpace(secret.RefreshToken)
                        ? secret.RefreshToken!
                        : secret.AccessToken;
                    remoteRevokeAttempted = true;
                    try
                    {
                        await runtime.Provider
                            .RevokeTokenAsync(token, cancellationToken)
                            .ConfigureAwait(false);
                    }
                    catch (ProviderTransientException)
                    {
                    }
                }
                catch (CalendarVaultException)
                {
                    return CalendarProblems.Create(
                        context,
                        StatusCodes.Status502BadGateway,
                        "calendar.vault.unavailable",
                        "Credential vault unavailable",
                        "The connection credential could not be resolved for cleanup.");
                }

                try
                {
                    await runtime.Vault
                        .RemoveAsync(current.SecretReference, cancellationToken)
                        .ConfigureAwait(false);
                }
                catch (CalendarVaultException)
                {
                    return CalendarProblems.Create(
                        context,
                        StatusCodes.Status502BadGateway,
                        "calendar.vault.unavailable",
                        "Credential vault unavailable",
                        "The connection credential could not be removed.");
                }
            }

            return CalendarEndpointSupport.Execute(context, () =>
            {
                var now = DateTimeOffset.UtcNow;
                var updated = store.RevokeConnection(
                    scope.OrganizationId,
                    current.ConnectionId,
                    current.Version,
                    now);
                store.StopOutboxForConnection(
                    scope.OrganizationId,
                    current.ConnectionId,
                    "user_requested",
                    now);
                runtime.DisableBindingsForConnection(updated, now, "connection_disabled");
                var reason = string.Equals(
                        current.OwnerUserId,
                        scope.Principal.Id,
                        StringComparison.Ordinal)
                    && current.OwnerType == CalendarConnectionOwnerType.User
                    ? "user_requested"
                    : "admin_requested";
                audit.RecordMandatory(
                    context,
                    new CalendarAuditEvent(
                        CalendarAuditEvents.ConnectionDisconnected,
                        scope.OrganizationId,
                        "disconnect",
                        "calendar_connection",
                        updated.ConnectionId,
                        new Dictionary<string, object?>
                        {
                            ["connectionId"] = updated.ConnectionId,
                            ["provider"] = updated.Provider,
                            ["remoteRevokeAttempted"] = remoteRevokeAttempted,
                            ["reasonCode"] = reason,
                        }));
                return CalendarEndpointSupport.Complete(
                    context,
                    idempotency,
                    scopedKey,
                    fingerprint,
                    StatusCodes.Status200OK,
                    ConnectionDto(updated),
                    etag: ConnectionEtag(updated.ConnectionId, updated.Version));
            });
        });

        MapBindingRoutes(app, runtime, idempotency);
        MapSyncRoutes(app, runtime, idempotency, worker);
        MapConflictRoutes(app, runtime, idempotency, worker);
    }
}
