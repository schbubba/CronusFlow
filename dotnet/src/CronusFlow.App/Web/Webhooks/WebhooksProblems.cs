using System.Text.Json;
using Microsoft.AspNetCore.Http;
using CronusFlow.App.Security;

namespace CronusFlow.App.Web.Webhooks;

/// <summary>RFC 9457 problem document for platform webhook route outcomes.</summary>
internal sealed record WebhookProblemDetails(
    string Type,
    string Title,
    int Status,
    string Code,
    string Detail,
    string TraceId);

internal static class WebhooksProblems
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
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        ArgumentException.ThrowIfNullOrWhiteSpace(detail);
        var type = "https://storyforge.local/problems/"
            + code.Replace('.', '-').Replace('_', '-');
        return Results.Json(
            new WebhookProblemDetails(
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
        Create(
            context,
            StatusCodes.Status401Unauthorized,
            "webhooks.unauthorized",
            "Unauthorized",
            "Authentication required.");

    public static IResult Forbidden(HttpContext context) =>
        Create(
            context,
            StatusCodes.Status403Forbidden,
            "webhooks.forbidden",
            "Forbidden",
            "You do not have permission to perform this action.");

    public static IResult NotFound(HttpContext context, string resourceType, string resourceId) =>
        Create(
            context,
            StatusCodes.Status404NotFound,
            "webhooks.not-found",
            "Not found",
            $"{resourceType} '{resourceId}' was not found.");

    public static IResult BadRequest(HttpContext context, string code, string detail) =>
        Create(
            context,
            StatusCodes.Status400BadRequest,
            code,
            "Bad request",
            detail);

    public static IResult Validation(HttpContext context, string detail) =>
        BadRequest(context, "webhooks.validation", detail);

    public static IResult Conflict(HttpContext context, string code, string detail) =>
        Create(
            context,
            StatusCodes.Status409Conflict,
            code,
            "Conflict",
            detail);

    public static IResult IdempotencyConflict(HttpContext context) =>
        Conflict(
            context,
            "webhooks.idempotency-conflict",
            "The Idempotency-Key was already used with a different request.");

    public static IResult PreconditionFailed(HttpContext context) =>
        Create(
            context,
            StatusCodes.Status412PreconditionFailed,
            "webhooks.precondition-failed",
            "Precondition failed",
            "The resource changed since it was read. Reload and try again.");

    public static IResult VaultUnavailable(HttpContext context) =>
        Create(
            context,
            StatusCodes.Status503ServiceUnavailable,
            "webhooks.vault-unavailable",
            "Service unavailable",
            "The credential vault is not available; the webhook operation was refused.");

    public static IResult AuditUnavailable(HttpContext context) =>
        Create(
            context,
            StatusCodes.Status503ServiceUnavailable,
            "webhooks.audit-unavailable",
            "Service unavailable",
            "The audit store is not available; the webhook operation was refused.");
}
