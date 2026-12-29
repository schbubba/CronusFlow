using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using StoryForge.App.Audit;
using StoryForge.App.Security;
using StoryForge.App.Web.SystemApi;
using StoryForge.Email;

namespace StoryForge.App.Web.Email;

internal sealed record EmailScope(string OrganizationId, RbacPrincipal Principal);

internal static class EmailEndpointSupport
{
    public const string IdempotencyHeader = "Idempotency-Key";
    private const int MaxIdempotencyKeyLength = 128;

    public static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    public static bool TryResolveScope(
        HttpContext context,
        RbacService rbac,
        string permission,
        out EmailScope scope,
        out IResult? error)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(rbac);
        scope = null!;
        error = null;
        var identity = RbacEndpointSupport.Identity(context);
        if (identity is null)
        {
            error = EmailProblems.Unauthorized(context);
            return false;
        }

        var principal = RbacPrincipal.From(identity);
        if (!rbac.IsActive(principal) || !principal.IsUser)
        {
            error = EmailProblems.Forbidden(context);
            return false;
        }

        var organizationId = rbac.EffectiveActiveOrganizationId(principal);
        if (organizationId is null
            || !rbac.HasOrganizationPermission(principal, organizationId, permission))
        {
            error = EmailProblems.Forbidden(context);
            return false;
        }

        scope = new EmailScope(organizationId, principal);
        return true;
    }

    public static IResult? RequireIdempotencyKey(HttpContext context, out string key)
    {
        key = context.Request.Headers[IdempotencyHeader].ToString();
        if (!string.IsNullOrEmpty(key) && key.Length <= MaxIdempotencyKeyLength
            && key.All(character =>
                char.IsAsciiLetterOrDigit(character)
                || character is '.' or '_' or '-' or ':'))
        {
            return null;
        }

        key = string.Empty;
        return EmailProblems.Create(
            context,
            400,
            "email.idempotency-key-required",
            "Bad request",
            "A valid Idempotency-Key header is required.");
    }

    public static string RouteKey(HttpRequest request) =>
        $"{request.Method.ToUpperInvariant()} {request.Path.Value ?? string.Empty}";

    public static string Fingerprint(HttpRequest request, byte[] body)
    {
        var prefix = Encoding.UTF8.GetBytes(
            $"{request.Method.ToUpperInvariant()}\n{request.Path.Value ?? string.Empty}\n");
        using var hash = System.Security.Cryptography.SHA256.Create();
        hash.TransformBlock(prefix, 0, prefix.Length, null, 0);
        hash.TransformFinalBlock(body, 0, body.Length);
        return Convert.ToHexString(hash.Hash!).ToLowerInvariant();
    }

    public static async Task<byte[]> ReadBodyAsync(HttpContext context)
    {
        using var buffer = new MemoryStream();
        await context.Request.Body.CopyToAsync(buffer, context.RequestAborted)
            .ConfigureAwait(false);
        if (buffer.Length > 65536)
        {
            throw new EmailValidationException("The request body is too large.");
        }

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
                error = EmailProblems.Validation(context, "A JSON object request body is required.");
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
                error = EmailProblems.Validation(context, "The request body must be a JSON object.");
                return false;
            }

            element = document.RootElement.Clone();
            return true;
        }
        catch (JsonException)
        {
            error = EmailProblems.Validation(context, "The request body is not valid JSON.");
            return false;
        }
    }

    public static IResult? TryReplay(
        HttpContext context,
        IEmailStore store,
        EmailScope scope,
        string key,
        byte[] body)
    {
        var route = RouteKey(context.Request);
        var fingerprint = Fingerprint(context.Request, body);
        if (!store.TryGetIdempotency(scope.OrganizationId, route, key, out var stored))
        {
            return null;
        }

        if (!string.Equals(stored.RequestFingerprint, fingerprint, StringComparison.Ordinal))
        {
            return EmailProblems.IdempotencyConflict(context);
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
        IEmailStore store,
        EmailScope scope,
        HttpContext context,
        string key,
        byte[] body,
        int status,
        string responseBody,
        string? location = null,
        string? resourceId = null)
    {
        store.SaveIdempotency(new EmailIdempotencyRecord(
            scope.OrganizationId,
            RouteKey(context.Request),
            key,
            Fingerprint(context.Request, body),
            status,
            "application/json; charset=utf-8",
            location,
            responseBody,
            resourceId,
            DateTimeOffset.UtcNow));
    }

    public static IResult JsonWithEtag(
        object value,
        string etag,
        int statusCode = StatusCodes.Status200OK,
        string? location = null)
    {
        var result = Results.Json(value, JsonOptions, statusCode: statusCode);
        return new EtagResult(result, etag, location);
    }

    public static string Etag(string id, int version) => $"\"{id}-v{version}\"";

    public static bool IfMatchSatisfied(HttpContext context, string current)
    {
        var header = context.Request.Headers.IfMatch.ToString();
        if (string.IsNullOrWhiteSpace(header))
        {
            return false;
        }

        return header.Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(value => value.Trim())
            .Select(value => value.StartsWith("W/", StringComparison.Ordinal)
                ? value[2..].Trim()
                : value)
            .Any(value => value == "*" || string.Equals(value, current, StringComparison.Ordinal));
    }

    public static async Task<IResult> ExecuteAsync(
        HttpContext context,
        Func<Task<IResult>> action)
    {
        try
        {
            return await action().ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            var mapped = MapException(context, exception);
            if (mapped is not null)
            {
                return mapped;
            }

            throw;
        }
    }

    public static IResult Execute(HttpContext context, Func<IResult> action)
    {
        try
        {
            return action();
        }
        catch (Exception exception)
        {
            var mapped = MapException(context, exception);
            if (mapped is not null)
            {
                return mapped;
            }

            throw;
        }
    }

    private static IResult? MapException(HttpContext context, Exception exception) => exception switch
    {
        EmailValidationException validation => EmailProblems.Validation(context, validation.Message),
        EmailConflictException conflict => EmailProblems.Conflict(
            context, "email.conflict", conflict.Message),
        EmailVersionConflictException => EmailProblems.PreconditionFailed(context),
        EmailNotFoundException => EmailProblems.NotFound(context),
        EmailVaultException => EmailProblems.VaultUnavailable(context),
        EmailAuthorizationException authorization => EmailProblems.Create(
            context, 403, authorization.Code, "Forbidden", authorization.Message),
        EmailStateException state => EmailProblems.Conflict(context, state.Code, state.Message),
        EmailRetentionException retention => EmailProblems.Conflict(
            context, retention.Code, retention.Message),
        AuditUnavailableException => EmailProblems.AuditUnavailable(context),
        ArgumentException argument => EmailProblems.Validation(context, argument.Message),
        _ => null,
    };

    private sealed class EtagResult(IResult inner, string etag, string? location) : IResult
    {
        public async Task ExecuteAsync(HttpContext httpContext)
        {
            httpContext.Response.Headers.ETag = etag;
            if (!string.IsNullOrWhiteSpace(location))
            {
                httpContext.Response.Headers.Location = location;
            }

            await inner.ExecuteAsync(httpContext).ConfigureAwait(false);
        }
    }
}
