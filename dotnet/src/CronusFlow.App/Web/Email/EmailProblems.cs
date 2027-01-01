using System.Text.Json;
using Microsoft.AspNetCore.Http;
using CronusFlow.App.Security;

namespace CronusFlow.App.Web.Email;

internal sealed record EmailProblemDetails(
    string Type,
    string Title,
    int Status,
    string Code,
    string Detail,
    string TraceId);

internal static class EmailProblems
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static IResult Create(
        HttpContext context,
        int status,
        string code,
        string title,
        string detail)
    {
        var type = "https://storyforge.local/problems/"
            + code.Replace('.', '-').Replace('_', '-');
        return Results.Json(
            new EmailProblemDetails(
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
        Create(context, 401, "email.unauthorized", "Unauthorized", "Authentication required.");

    public static IResult Forbidden(HttpContext context) =>
        Create(context, 403, "email.forbidden", "Forbidden",
            "You do not have permission to perform this action.");

    public static IResult NotFound(HttpContext context) =>
        Create(context, 404, "email.not-found", "Not found",
            "The requested email resource was not found.");

    public static IResult Validation(HttpContext context, string detail) =>
        Create(context, 400, "email.validation", "Bad request", detail);

    public static IResult Conflict(HttpContext context, string code, string detail) =>
        Create(context, 409, code, "Conflict", detail);

    public static IResult IdempotencyConflict(HttpContext context) =>
        Conflict(context, "email.idempotency-conflict",
            "The Idempotency-Key was already used with a different request.");

    public static IResult PreconditionFailed(HttpContext context) =>
        Create(context, 412, "email.precondition-failed", "Precondition failed",
            "The resource changed since it was read. Reload and try again.");

    public static IResult VaultUnavailable(HttpContext context) =>
        Create(context, 503, "email.vault-unavailable", "Service unavailable",
            "The credential vault is not available; the email operation was refused.");

    public static IResult AuditUnavailable(HttpContext context) =>
        Create(context, 503, "email.audit-unavailable", "Service unavailable",
            "The audit store is not available; the email operation was refused.");

    public static IResult ProviderUnavailable(HttpContext context, string detail) =>
        Create(context, 503, "email.provider-unavailable", "Service unavailable", detail);
}
