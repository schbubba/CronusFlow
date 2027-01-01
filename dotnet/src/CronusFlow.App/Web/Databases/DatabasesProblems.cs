using System.Text.Json;
using Microsoft.AspNetCore.Http;
using CronusFlow.App.Security;
using CronusFlow.Databases;

namespace CronusFlow.App.Web.Databases;

internal sealed record DatabaseProblemDetails(
    string Type,
    string Title,
    int Status,
    string Code,
    string Detail,
    string TraceId);

internal static class DatabasesProblems
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static IResult Create(
        HttpContext context,
        int status,
        string code,
        string title,
        string detail)
    {
        ArgumentNullException.ThrowIfNull(context);
        var type = "https://storyforge.local/problems/"
            + code.Replace('.', '-').Replace('_', '-');
        return Results.Json(
            new DatabaseProblemDetails(
                type,
                title,
                status,
                code,
                detail,
                HostTraceContext.Current ?? context.TraceIdentifier),
            Json,
            "application/problem+json; charset=utf-8",
            status);
    }

    public static IResult Unauthorized(HttpContext context) =>
        Create(context, 401, "database.unauthorized", "Unauthorized", "Authentication required.");

    public static IResult Forbidden(HttpContext context) =>
        Create(context, 403, DatabaseErrorCodes.PrincipalDenied, "Forbidden",
            "You do not have permission to perform this action.");

    public static IResult NotFound(HttpContext context) =>
        Create(context, 404, DatabaseErrorCodes.NotFound, "Not found",
            "The requested database resource was not found.");

    public static IResult Validation(HttpContext context, string detail) =>
        Create(context, 400, DatabaseErrorCodes.ValidationFailed, "Bad request", detail);

    public static IResult Conflict(HttpContext context, string detail) =>
        Create(context, 409, DatabaseErrorCodes.Conflict, "Conflict", detail);

    public static IResult PreconditionFailed(HttpContext context) =>
        Create(context, 412, DatabaseErrorCodes.PreconditionFailed, "Precondition failed",
            "The resource changed since it was read. Reload and try again.");

    public static IResult IdempotencyConflict(HttpContext context) =>
        Create(context, 409, DatabaseErrorCodes.IdempotencyConflict, "Conflict",
            "The Idempotency-Key was already used with a different request.");

    public static IResult VaultUnavailable(HttpContext context) =>
        Create(context, 503, DatabaseErrorCodes.VaultUnavailable, "Service unavailable",
            "The credential vault is not available; the database operation was refused.");

    public static IResult AuditUnavailable(HttpContext context) =>
        Create(context, 503, DatabaseErrorCodes.AuditUnavailable, "Service unavailable",
            "The audit store is not available; the database operation was refused.");

    public static IResult AdapterUnavailable(HttpContext context) =>
        Create(context, 503, DatabaseErrorCodes.AdapterUnavailable, "Service unavailable",
            "The database adapter is not available in this build.");

    public static IResult FromException(HttpContext context, DatabaseException exception)
    {
        var code = exception.Code;
        var title = exception.StatusCode switch
        {
            404 => "Not found",
            408 => "Request timeout",
            409 => "Conflict",
            412 => "Precondition failed",
            413 => "Payload too large",
            503 => "Service unavailable",
            502 => "Bad gateway",
            _ => "Bad request",
        };
        return Create(context, exception.StatusCode, code, title, exception.Message);
    }
}
