using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using StoryForge.App.Audit;
using StoryForge.App.Security;
using StoryForge.Databases;

namespace StoryForge.App.Web.Databases;

internal sealed record DatabasesScope(string OrganizationId, RbacPrincipal Principal);

internal static class DatabasesEndpointSupport
{
    public const string IdempotencyHeader = "Idempotency-Key";
    private const int MaxIdempotencyKeyLength = DatabaseLimits.MaxIdempotencyKeyLength;

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    public static bool TryResolveScope(
        HttpContext context,
        RbacService rbac,
        string organizationId,
        string permission,
        out DatabasesScope scope,
        out IResult? error)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(rbac);
        scope = null!;
        error = null;

        var identity = RbacEndpointSupport.Identity(context);
        if (identity is null)
        {
            error = DatabasesProblems.Unauthorized(context);
            return false;
        }

        var principal = RbacPrincipal.From(identity);
        if (!rbac.IsActive(principal) || !principal.IsUser)
        {
            error = DatabasesProblems.Forbidden(context);
            return false;
        }

        if (!DatabaseIds.IsSafeOrganizationId(organizationId)
            || !rbac.CanSeeOrganization(principal, organizationId))
        {
            error = DatabasesProblems.NotFound(context);
            return false;
        }

        if (!rbac.HasOrganizationPermission(principal, organizationId, permission))
        {
            error = DatabasesProblems.Forbidden(context);
            return false;
        }

        scope = new DatabasesScope(organizationId, principal);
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
        return DatabasesProblems.Create(
            context,
            400,
            DatabaseErrorCodes.IdempotencyKeyRequired,
            "Bad request",
            "A valid Idempotency-Key header is required.");
    }

    public static string Fingerprint(HttpRequest request, byte[] body)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(body);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(Encoding.UTF8.GetBytes(request.Method.ToUpperInvariant()));
        hash.AppendData(new byte[] { 10 });
        hash.AppendData(Encoding.UTF8.GetBytes(request.Path.Value ?? string.Empty));
        hash.AppendData(new byte[] { 10 });
        hash.AppendData(body);
        return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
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
                error = DatabasesProblems.Validation(context, "A JSON object request body is required.");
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
                error = DatabasesProblems.Validation(context, "The request body must be a JSON object.");
                return false;
            }

            element = document.RootElement.Clone();
            return true;
        }
        catch (JsonException)
        {
            error = DatabasesProblems.Validation(context, "The request body is not valid JSON.");
            return false;
        }
    }

    public static IResult? TryReplay(
        HttpContext context,
        IDatabasesStore store,
        DatabasesScope scope,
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
            return DatabasesProblems.IdempotencyConflict(context);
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
        IDatabasesStore store,
        DatabasesScope scope,
        HttpContext context,
        string key,
        byte[] body,
        int status,
        string responseBody,
        string? location = null,
        string? resourceId = null)
    {
        store.SaveIdempotency(new DatabaseIdempotencyRecord(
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
            : DatabasesProblems.PreconditionFailed(context);
    }

    public static string RequireString(JsonElement body, string name)
    {
        var value = OptionalString(body, name);
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new DatabaseValidationException($"{name} is required.");
        }

        return value;
    }

    public static string? OptionalString(JsonElement body, string name)
    {
        if (!body.TryGetProperty(name, out var element)
            || element.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (element.ValueKind != JsonValueKind.String)
        {
            throw new DatabaseValidationException($"{name} must be a string.");
        }

        return element.GetString();
    }

    public static int? OptionalInt(JsonElement body, string name)
    {
        if (!body.TryGetProperty(name, out var element)
            || element.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (element.ValueKind != JsonValueKind.Number || !element.TryGetInt32(out var value))
        {
            throw new DatabaseValidationException($"{name} must be an integer.");
        }

        return value;
    }

    public static void RejectUnknownProperties(JsonElement body, params string[] allowed)
    {
        foreach (var property in body.EnumerateObject())
        {
            if (!allowed.Contains(property.Name, StringComparer.Ordinal))
            {
                throw new DatabaseValidationException(
                    $"Request field '{property.Name}' is not allowed.");
            }
        }
    }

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
            return MapException(context, exception);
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
            return MapException(context, exception);
        }
    }

    private static IResult MapException(HttpContext context, Exception exception) =>
        exception switch
        {
            DatabaseException database => DatabasesProblems.FromException(context, database),
            DatabaseVaultException => DatabasesProblems.VaultUnavailable(context),
            AuditUnavailableException => DatabasesProblems.AuditUnavailable(context),
            ArgumentException argument => DatabasesProblems.Validation(context, argument.Message),
            _ => DatabasesProblems.Create(
                context,
                500,
                DatabaseErrorCodes.InternalError,
                "Internal error",
                "The database operation failed."),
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
