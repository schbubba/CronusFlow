using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using CronusFlow.Data;
using CronusFlow.Email;

namespace CronusFlow.Email.Data;

/// <summary>EF Core repository for email.db compatibility operations and read models.</summary>
internal sealed partial class EmailRepository :
    IEmailStore,
    IEmailConnectionRepository,
    IEmailWorkflowRepository,
    IEmailInboundRepository,
    IEmailIdempotencyRepository,
    IEmailReadQueries
{
    private static bool IsUnique(DbUpdateException exception) =>
        exception.InnerException is SqliteException { SqliteErrorCode: 19 };

    private static void RequireScopedId(string? value, string name) =>
        _ = EmailValidation.RequireSafeId(value, name);

    private static EmailConnectionRecord ToConnection(EmailConnectionEntity entity) =>
        new(
            entity.OrganizationId,
            entity.ConnectionId,
            entity.Name,
            entity.ProviderKind,
            entity.Status,
            entity.ConfigJson,
            entity.SecretReference,
            entity.GrantedScopesJson,
            entity.CapabilitiesJson,
            entity.AccountLabel,
            entity.Version,
            entity.VerifiedAt,
            entity.LastVerifiedAt,
            entity.LastErrorCode,
            entity.CreatedAt,
            entity.UpdatedAt,
            entity.RevokedAt);

    private static EmailConnectionEntity ToEntity(EmailConnectionRecord record) =>
        new()
        {
            OrganizationId = record.OrganizationId,
            ConnectionId = record.ConnectionId,
            Name = record.Name,
            ProviderKind = record.ProviderKind,
            Status = record.Status,
            ConfigJson = record.ConfigJson,
            SecretReference = record.SecretReference,
            GrantedScopesJson = record.GrantedScopesJson,
            CapabilitiesJson = record.CapabilitiesJson,
            AccountLabel = record.AccountLabel,
            Version = record.Version,
            VerifiedAt = record.VerifiedAt,
            LastVerifiedAt = record.LastVerifiedAt,
            LastErrorCode = record.LastErrorCode,
            CreatedAt = record.CreatedAt,
            UpdatedAt = record.UpdatedAt,
            RevokedAt = record.RevokedAt,
        };

    private static EmailConnectionGrantRecord ToGrant(EmailConnectionGrantEntity entity)
    {
        var operations = JsonSerializer.Deserialize<string[]>(entity.OperationsJson) ?? [];
        return new EmailConnectionGrantRecord(
            entity.OrganizationId,
            entity.GrantId,
            entity.ConnectionId,
            entity.ProjectId,
            operations,
            entity.Status,
            entity.Version,
            entity.CreatedAt,
            entity.UpdatedAt,
            entity.RevokedAt);
    }

    private static EmailIdempotencyRecord ToIdempotency(EmailIdempotencyEntity entity) =>
        new(
            entity.OrganizationId,
            entity.Route,
            entity.IdempotencyKey,
            entity.RequestFingerprint,
            entity.ResponseStatus,
            entity.ResponseContentType,
            entity.ResponseLocation,
            entity.ResponseBody,
            entity.ResourceId,
            entity.CreatedAt);

    private static string CanonicalConfig(string providerKind, string? configJson)
    {
        if (string.IsNullOrWhiteSpace(configJson))
        {
            throw new EmailValidationException("config is required.");
        }

        try
        {
            using var document = JsonDocument.Parse(configJson);
            return EmailValidation.CanonicalConfigJson(providerKind, document.RootElement);
        }
        catch (JsonException)
        {
            throw new EmailValidationException("config must be valid JSON.");
        }
    }

    private static string NormalizeJsonArray(string? json, string name)
    {
        var value = string.IsNullOrWhiteSpace(json) ? "[]" : json;
        if (Encoding.UTF8.GetByteCount(value) > 4096)
        {
            throw new EmailValidationException($"{name} is too large.");
        }

        try
        {
            using var document = JsonDocument.Parse(value);
            if (document.RootElement.ValueKind != JsonValueKind.Array
                || document.RootElement.EnumerateArray().Any(
                    item => item.ValueKind != JsonValueKind.String))
            {
                throw new EmailValidationException($"{name} must be a JSON string array.");
            }
        }
        catch (JsonException)
        {
            throw new EmailValidationException($"{name} must be valid JSON.");
        }

        return value;
    }

    private static string? NormalizeNullableText(string? value, int maximum, string name)
    {
        if (value is null)
        {
            return null;
        }

        var trimmed = value.Trim();
        if (trimmed.Length < 1 || trimmed.Length > maximum
            || trimmed.Any(char.IsControl))
        {
            throw new EmailValidationException($"{name} must be bounded printable text.");
        }

        return trimmed;
    }

    private static string? NormalizeErrorCode(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var code = value.Trim().ToLowerInvariant();
        if (code.Length > 64
            || code.Any(character => !(char.IsAsciiLetterOrDigit(character)
                || character is '.' or '_' or '-' or ':')))
        {
            throw new EmailValidationException("lastErrorCode must be a safe error code.");
        }

        return code;
    }

    private static string RequireRoute(string? value)
    {
        var route = (value ?? string.Empty).Trim();
        if (route.Length is < 1 or > 256 || route.Any(char.IsControl))
        {
            throw new EmailValidationException("route must be bounded printable text.");
        }

        return route;
    }

    private static string RequireIdempotencyKey(string? value)
    {
        if (string.IsNullOrEmpty(value)
            || value.Length > EmailLimits.MaxIdempotencyKeyLength
            || !value.All(character =>
                char.IsAsciiLetterOrDigit(character)
                || character is '.' or '_' or '-' or ':'))
        {
            throw new EmailValidationException("idempotencyKey is invalid.");
        }

        return value;
    }

    private static string RequireErrorCode(string? value)
    {
        var code = (value ?? string.Empty).Trim().ToLowerInvariant();
        if (code.Length is < 1 or > 64
            || code.Any(character => !(char.IsAsciiLetterOrDigit(character)
                || character is '.' or '_' or '-' or ':')))
        {
            throw new EmailValidationException("errorCode must be a safe error code.");
        }

        return code;
    }

    private static string BoundError(string? value)
    {
        var text = (value ?? "The email operation failed.").Trim();
        if (text.Length is < 1 or > 500 || text.Any(char.IsControl))
        {
            return "The email operation failed.";
        }

        return text;
    }

    private static string? BoundOptional(string? value, int max)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var text = value.Trim();
        if (text.Length > max || text.Any(char.IsControl))
        {
            throw new EmailValidationException("Provider identifier is not valid.");
        }

        return text;
    }

    private static TimeSpan BackoffFor(int attempts)
    {
        var seconds = 30 * Math.Pow(2, Math.Max(0, attempts - 1));
        return TimeSpan.FromSeconds(Math.Min(seconds, 15 * 60));
    }
}
