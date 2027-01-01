using System.Text.Json;
using Microsoft.AspNetCore.Http;
using CronusFlow.Calendar;
using CronusFlow.Calendar.Audit;

namespace CronusFlow.App.Web.Calendar;

internal static partial class CalendarConnectionsEndpoints
{
    private static string BuildAuthorizationUrl(
        CalendarGoogleOptions options,
        string state,
        string challenge)
    {
        var query = string.Join("&", new[]
        {
            "client_id=" + Uri.EscapeDataString(options.ClientId),
            "redirect_uri=" + Uri.EscapeDataString(options.RedirectUri),
            "response_type=code",
            "scope=" + Uri.EscapeDataString(CalendarGoogleOptions.NarrowScope),
            "state=" + Uri.EscapeDataString(state),
            "code_challenge=" + Uri.EscapeDataString(challenge),
            "code_challenge_method=S256",
            "access_type=offline",
            "prompt=consent",
            "include_granted_scopes=false",
        });
        return options.AuthorizationEndpoint + "?" + query;
    }

    private static async Task<IResult> MarkNeedsReauthForEndpointAsync(
        HttpContext context,
        CalendarAuditRecorder audit,
        CalendarConnectionRuntime runtime,
        CalendarConnectionRecord connection,
        string reason)
    {
        var now = DateTimeOffset.UtcNow;
        var updated = runtime.Store.UpdateConnection(
            connection with { Status = CalendarConnectionStatus.NeedsReauth },
            connection.Version,
            now);
        runtime.Store.StopOutboxForConnection(
            connection.OrganizationId,
            connection.ConnectionId,
            reason,
            now);
        runtime.DisableBindingsForConnection(updated, now, reason);
        audit.RecordMandatory(
            context,
            new CalendarAuditEvent(
                CalendarAuditEvents.ConnectionChanged,
                connection.OrganizationId,
                "reauth",
                "calendar_connection",
                updated.ConnectionId,
                new Dictionary<string, object?>
                {
                    ["connectionId"] = updated.ConnectionId,
                    ["changedFields"] = new[] { "status" },
                    ["status"] = "needs_reauth",
                    ["version"] = updated.Version,
                }));
        await Task.CompletedTask.ConfigureAwait(false);
        return CalendarProblems.Create(
            context,
            StatusCodes.Status409Conflict,
            "calendar.connection.needs-reauth",
            "Re-authorization required",
            "The Google connection needs fresh consent before it can continue.");
    }

    private static async Task CleanupVaultAsync(
        CalendarConnectionRuntime runtime,
        string reference,
        CancellationToken cancellationToken)
    {
        try
        {
            await runtime.Vault.RemoveAsync(reference, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (CalendarVaultException)
        {
        }
    }

    private static CalendarConnectionDto ConnectionDto(CalendarConnectionRecord record) =>
        new(
            record.ConnectionId,
            record.Provider,
            OwnerTypeToken(record.OwnerType),
            record.OwnerUserId,
            ConnectionStatusToken(record.Status),
            ParseScopes(record.GrantedScopesJson),
            record.AccountLabel,
            record.CreatedAt,
            record.UpdatedAt,
            record.RevokedAt,
            record.Version);

    private static CalendarBindingDto BindingDto(CalendarSyncBindingRecord record) =>
        new(
            record.BindingId,
            record.ConnectionId,
            record.CalendarId,
            DirectionToken(record.Direction),
            BindingStatusToken(record.Status),
            record.ExternalCalendarId,
            record.LastSuccessAt,
            record.LastErrorCode,
            record.Version,
            record.CreatedAt,
            record.UpdatedAt);

    private static CalendarSyncConflictDto ConflictDto(CalendarSyncConflictRecord record) =>
        new(
            record.ConflictId,
            record.ConnectionId,
            record.BindingId,
            record.EventId,
            ParseConflictFields(record.FieldsJson),
            record.LocalVersion,
            record.ExternalEtag,
            record.State == CalendarSyncConflictState.Open ? "open" : "resolved",
            record.Version,
            record.CreatedAt,
            record.UpdatedAt);

    private static IReadOnlyList<string> ParseScopes(string json)
    {
        try
        {
            return (JsonSerializer.Deserialize<string[]>(json) ?? [])
                .Where(scope => !string.IsNullOrWhiteSpace(scope))
                .ToArray();
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static IReadOnlyList<string> ParseConflictFields(string json)
    {
        try
        {
            return (JsonSerializer.Deserialize<string[]>(json) ?? [])
                .Where(CalendarSyncSnapshot.SyncFields.Contains)
                .Distinct(StringComparer.Ordinal)
                .ToArray();
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static string OwnerTypeToken(CalendarConnectionOwnerType ownerType) =>
        ownerType == CalendarConnectionOwnerType.Organization ? "organization" : "user";

    private static string ConnectionStatusToken(CalendarConnectionStatus status) =>
        status switch
        {
            CalendarConnectionStatus.Connected => "connected",
            CalendarConnectionStatus.NeedsReauth => "needs_reauth",
            CalendarConnectionStatus.Disabled => "disabled",
            _ => "revoked",
        };

    private static string DirectionToken(CalendarSyncBindingDirection direction) =>
        direction == CalendarSyncBindingDirection.TwoWay ? "two-way" : "outbound";

    private static string BindingStatusToken(CalendarSyncBindingStatus status) =>
        status switch
        {
            CalendarSyncBindingStatus.Active => "active",
            CalendarSyncBindingStatus.Paused => "paused",
            _ => "disabled",
        };

    private static string ConnectionEtag(string connectionId, int version) =>
        $"\"{connectionId}-v{version}\"";

    private static string BindingEtag(string bindingId, int version) =>
        $"\"{bindingId}-v{version}\"";

    private static string ConflictEtag(string conflictId, int version) =>
        $"\"{conflictId}-v{version}\"";
}
