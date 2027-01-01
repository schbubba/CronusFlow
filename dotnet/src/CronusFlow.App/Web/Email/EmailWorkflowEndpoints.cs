using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using CronusFlow.App.Security;
using CronusFlow.Email;

namespace CronusFlow.App.Web.Email;

internal sealed record EmailVerifyResultDto(
    bool Success,
    string? ErrorCode,
    string? SafeError,
    string? AccountLabel,
    IReadOnlyList<string> Capabilities);

internal static partial class EmailWorkflowEndpoints
{
    private static readonly string[] DraftFields =
    [
        "projectId", "connectionId", "to", "cc", "bcc", "subject", "bodyText",
        "attachments", "runId", "stepId", "operationId", "workItemId",
    ];

    public static void Map(
        RouteGroupBuilder group,
        IEmailStore store,
        RbacService rbac,
        EmailWorkflowService workflow)
    {
        MapDraftRoutes(group, store, rbac, workflow);
        MapDraftAction(group, store, rbac, context =>
        {
            if (!EmailEndpointSupport.TryResolveScope(
                    context, rbac, RbacPermissions.EmailRead, out var scope, out var error))
            {
                return (null, error);
            }

            return (scope, null);
        }, workflow);
        MapApprovalRoutes(group, store, rbac, workflow);
        MapSendRoutes(group, store, rbac, workflow);
        MapVerifyRoute(group, store, rbac, workflow);
    }

    private static EmailDraftInput ParseDraftInput(JsonElement json)
    {
        RejectUnknown(json, DraftFields);
        if (json.TryGetProperty("bodyHtml", out _) || json.TryGetProperty("body_html", out _))
        {
            throw new EmailValidationException(
                "HTML drafts are not supported in the first slice; use plain bodyText.");
        }

        var projectId = RequiredString(json, "projectId");
        var connectionId = RequiredString(json, "connectionId");
        var to = StringArray(json, "to");
        var cc = StringArray(json, "cc");
        var bcc = StringArray(json, "bcc");
        var subject = RequiredString(json, "subject");
        var bodyText = RequiredString(json, "bodyText");
        var attachments = new List<EmailDraftAttachment>();
        if (json.TryGetProperty("attachments", out var attachmentValue))
        {
            if (attachmentValue.ValueKind == JsonValueKind.Null)
            {
                // no attachments
            }
            else if (attachmentValue.ValueKind != JsonValueKind.Array)
            {
                throw new EmailValidationException("attachments must be an array.");
            }
            else
            {
                foreach (var item in attachmentValue.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object)
                    {
                        throw new EmailValidationException("Each attachment must be an object.");
                    }

                    RejectUnknown(item, "projectId", "artifactId", "version", "fileName",
                        "mediaType", "byteLength", "sha256");
                    attachments.Add(new EmailDraftAttachment(
                        OptionalString(item, "projectId") ?? projectId,
                        RequiredString(item, "artifactId"),
                        RequiredInt(item, "version"),
                        RequiredString(item, "fileName"),
                        RequiredString(item, "mediaType"),
                        RequiredLong(item, "byteLength"),
                        OptionalString(item, "sha256")));
                }
            }
        }

        return new EmailDraftInput(
            projectId,
            connectionId,
            to,
            cc,
            bcc,
            subject,
            bodyText,
            attachments,
            OptionalString(json, "runId"),
            OptionalString(json, "stepId"),
            OptionalString(json, "operationId"),
            OptionalString(json, "workItemId"));
    }

    private static void RejectUnknown(JsonElement json, params string[] allowed)
    {
        if (json.ValueKind != JsonValueKind.Object)
        {
            throw new EmailValidationException("The request body must be a JSON object.");
        }

        foreach (var property in json.EnumerateObject())
        {
            if (!allowed.Contains(property.Name, StringComparer.Ordinal))
            {
                throw new EmailValidationException($"Field '{property.Name}' is not allowed.");
            }
        }
    }

    private static string RequiredString(JsonElement json, string name)
    {
        if (!json.TryGetProperty(name, out var value)
            || value.ValueKind != JsonValueKind.String
            || string.IsNullOrWhiteSpace(value.GetString()))
        {
            throw new EmailValidationException($"{name} is required.");
        }

        return value.GetString()!;
    }

    private static string? OptionalString(JsonElement json, string name)
    {
        if (!json.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (value.ValueKind != JsonValueKind.String)
        {
            throw new EmailValidationException($"{name} must be a string.");
        }

        return string.IsNullOrWhiteSpace(value.GetString()) ? null : value.GetString();
    }

    private static int RequiredInt(JsonElement json, string name)
    {
        if (!json.TryGetProperty(name, out var value)
            || value.ValueKind != JsonValueKind.Number
            || !value.TryGetInt32(out var number))
        {
            throw new EmailValidationException($"{name} must be an integer.");
        }

        return number;
    }

    private static long RequiredLong(JsonElement json, string name)
    {
        if (!json.TryGetProperty(name, out var value)
            || value.ValueKind != JsonValueKind.Number
            || !value.TryGetInt64(out var number))
        {
            throw new EmailValidationException($"{name} must be an integer.");
        }

        return number;
    }

    private static IReadOnlyList<string> StringArray(JsonElement json, string name)
    {
        if (!json.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null)
        {
            return [];
        }

        if (value.ValueKind != JsonValueKind.Array
            || value.EnumerateArray().Any(item => item.ValueKind != JsonValueKind.String))
        {
            throw new EmailValidationException($"{name} must be an array of strings.");
        }

        return value.EnumerateArray().Select(item => item.GetString() ?? string.Empty).ToArray();
    }

    private static int ParseLimit(string? value, int fallback) =>
        int.TryParse(value, out var parsed) ? Math.Clamp(parsed, 1, 100) : fallback;
}
