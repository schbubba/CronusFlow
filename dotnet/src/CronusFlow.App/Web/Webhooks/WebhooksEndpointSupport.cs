using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using CronusFlow.App.Audit;
using CronusFlow.App.Security;
using CronusFlow.App.Web.SystemApi;
using CronusFlow.Webhooks;

namespace CronusFlow.App.Web.Webhooks;

/// <summary>The organization scope resolved for a webhook management request.</summary>
internal sealed record WebhooksScope(string OrganizationId, RbacPrincipal Principal);

internal static class WebhooksEndpointSupport
{
    public const string IdempotencyHeader = "Idempotency-Key";
    private const int MaxIdempotencyKeyLength = 128;

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    public static bool TryResolveScope(
        HttpContext context,
        RbacService rbac,
        out WebhooksScope scope,
        out IResult? error)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(rbac);
        scope = null!;
        error = null;

        var identity = RbacEndpointSupport.Identity(context);
        if (identity is null)
        {
            error = WebhooksProblems.Unauthorized(context);
            return false;
        }

        var principal = RbacPrincipal.From(identity);
        if (!rbac.IsActive(principal) || !principal.IsUser)
        {
            error = WebhooksProblems.Forbidden(context);
            return false;
        }

        var organizationId = rbac.EffectiveActiveOrganizationId(principal);
        if (organizationId is null
            || !rbac.HasAnyPermission(principal, RbacPermissions.WebhooksManage))
        {
            error = WebhooksProblems.Forbidden(context);
            return false;
        }

        scope = new WebhooksScope(organizationId, principal);
        return true;
    }

    public static IResult? RequireIdempotencyKey(HttpContext context, out string key)
    {
        ArgumentNullException.ThrowIfNull(context);
        key = context.Request.Headers[IdempotencyHeader].ToString();
        if (IsValidIdempotencyKey(key))
        {
            return null;
        }

        key = string.Empty;
        return WebhooksProblems.BadRequest(
            context,
            "webhooks.idempotency-key-required",
            "A valid Idempotency-Key header is required.");
    }

    public static string Fingerprint(HttpRequest request, byte[] body)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(body);
        return IdempotencyStore.Fingerprint(
            request.Method,
            request.Path.Value ?? string.Empty,
            body);
    }

    public static async Task<byte[]> ReadBodyAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        using var buffer = new MemoryStream();
        await context.Request.Body.CopyToAsync(buffer, context.RequestAborted)
            .ConfigureAwait(false);
        return buffer.ToArray();
    }

    public static bool TryParseObject(
        HttpContext context,
        byte[] body,
        bool allowEmpty,
        out JsonElement element,
        out IResult? error)
    {
        element = default;
        error = null;
        if (body.Length == 0)
        {
            if (!allowEmpty)
            {
                error = WebhooksProblems.BadRequest(
                    context,
                    "webhooks.invalid-json",
                    "A JSON object request body is required.");
                return false;
            }

            using var empty = JsonDocument.Parse("{}");
            element = empty.RootElement.Clone();
            return true;
        }

        try
        {
            using var document = JsonDocument.Parse(body);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                error = WebhooksProblems.BadRequest(
                    context,
                    "webhooks.invalid-json",
                    "The request body must be a JSON object.");
                return false;
            }

            element = document.RootElement.Clone();
            return true;
        }
        catch (JsonException)
        {
            error = WebhooksProblems.BadRequest(
                context,
                "webhooks.invalid-json",
                "The request body is not valid JSON.");
            return false;
        }
    }

    public static IResult? TryReplay(
        HttpContext context,
        IWebhooksStore store,
        WebhooksScope scope,
        string key,
        byte[] body)
    {
        var fingerprint = Fingerprint(context.Request, body);
        if (!store.TryGetIdempotency(scope.OrganizationId, key, out var stored))
        {
            return null;
        }

        if (!string.Equals(stored.RequestFingerprint, fingerprint, StringComparison.Ordinal))
        {
            return WebhooksProblems.IdempotencyConflict(context);
        }

        context.Response.Headers["Idempotency-Replayed"] = "true";
        if (!string.IsNullOrWhiteSpace(stored.ResponseLocation))
        {
            context.Response.Headers.Location = stored.ResponseLocation;
        }

        return Results.Text(
            stored.ResponseBody ?? string.Empty,
            stored.ResponseContentType,
            Encoding.UTF8,
            stored.ResponseStatus);
    }

    public static void SaveIdempotency(
        IWebhooksStore store,
        WebhooksScope scope,
        HttpContext context,
        string key,
        byte[] body,
        int status,
        string responseBody,
        string? location = null,
        string? resourceId = null)
    {
        store.SaveIdempotency(new WebhookIdempotencyRecord(
            scope.OrganizationId,
            key,
            Fingerprint(context.Request, body),
            status,
            "application/json; charset=utf-8",
            location,
            responseBody,
            resourceId,
            DateTimeOffset.UtcNow));
    }

    public static string Etag(string id, int version) => $"\"{id}-v{version}\"";

    public static IResult? CheckIfMatch(HttpContext context, string current)
    {
        var header = context.Request.Headers.IfMatch.ToString();
        if (string.IsNullOrWhiteSpace(header))
        {
            return null;
        }

        var candidates = header.Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(value => value.Trim())
            .Select(value => value.StartsWith("W/", StringComparison.Ordinal)
                ? value[2..].Trim()
                : value);
        return candidates.Any(value =>
            value == "*" || string.Equals(value, current, StringComparison.Ordinal))
            ? null
            : WebhooksProblems.PreconditionFailed(context);
    }

    public static T? Deserialize<T>(JsonElement element)
        where T : class =>
        element.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null
            ? null
            : JsonSerializer.Deserialize<T>(element.GetRawText(), JsonOptions);

    public static string Serialize(object value) => JsonSerializer.Serialize(value, JsonOptions);

    public static IResult Json(object value, int statusCode = StatusCodes.Status200OK) =>
        Results.Json(value, JsonOptions, statusCode: statusCode);

    public static async Task<IResult> ExecuteAsync(
        HttpContext context,
        Func<Task<IResult>> action)
    {
        ArgumentNullException.ThrowIfNull(action);
        try
        {
            return await action().ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            var mapped = MapException(context, exception);
            if (mapped is null)
            {
                throw;
            }

            return mapped;
        }
    }

    public static IResult Execute(HttpContext context, Func<IResult> action)
    {
        ArgumentNullException.ThrowIfNull(action);
        try
        {
            return action();
        }
        catch (Exception exception)
        {
            var mapped = MapException(context, exception);
            if (mapped is null)
            {
                throw;
            }

            return mapped;
        }
    }

    private static IResult? MapException(HttpContext context, Exception exception) =>
        exception switch
        {
            WebhookValidationException validation =>
                WebhooksProblems.Validation(context, validation.Message),
            WebhookConflictException conflict =>
                WebhooksProblems.Conflict(context, "webhooks.conflict", conflict.Message),
            WebhookVersionConflictException =>
                WebhooksProblems.PreconditionFailed(context),
            WebhooksVaultException =>
                WebhooksProblems.VaultUnavailable(context),
            AuditUnavailableException =>
                WebhooksProblems.AuditUnavailable(context),
            ArgumentException argument =>
                WebhooksProblems.Validation(context, argument.Message),
            _ => null,
        };

    private static bool IsValidIdempotencyKey(string? value)
    {
        if (string.IsNullOrEmpty(value) || value.Length > MaxIdempotencyKeyLength)
        {
            return false;
        }

        return value.All(character =>
            char.IsAsciiLetterOrDigit(character)
            || character is '.' or '_' or '-' or ':');
    }
}
