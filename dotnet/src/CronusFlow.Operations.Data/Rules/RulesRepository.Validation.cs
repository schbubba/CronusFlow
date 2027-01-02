using System.Text.Json;
using CronusFlow.Operations;

namespace CronusFlow.Operations.Data;

internal sealed partial class RulesRepository
{
    private static void RequireOrganization(string organizationId)
    {
        if (string.IsNullOrWhiteSpace(organizationId) || organizationId.Length > 128)
        {
            throw new OperationsValidationException("organizationId is invalid.");
        }
    }

    private static void RequireIdentifier(string? value, string name)
    {
        if (!OperationsDefinitionValidator.IsSafeToken(value, 200))
        {
            throw new OperationsValidationException($"{name} must be a safe identifier.");
        }
    }

    private static string? OptionalIdentifier(string? value, string name)
    {
        var text = value?.Trim();
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        if (!OperationsDefinitionValidator.IsSafeToken(text, 128))
        {
            throw new OperationsValidationException($"{name} must be a safe identifier.");
        }

        return text;
    }

    private static string RequireRunToken(string? value, string name)
    {
        var text = value?.Trim();
        if (!OperationsDefinitionValidator.IsSafeToken(text, 200))
        {
            throw new OperationsValidationException($"{name} is required and must be a safe identifier.");
        }

        return text!;
    }

    private static string? NormalizeRunJson(string? json, string name, bool allowNull)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            if (allowNull)
            {
                return null;
            }

            throw new OperationsValidationException($"{name} must be a JSON object.");
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                throw new OperationsValidationException($"{name} must be a JSON object.");
            }

            return document.RootElement.GetRawText();
        }
        catch (JsonException)
        {
            throw new OperationsValidationException($"{name} must be valid JSON.");
        }
    }

    private static void RequireEventReference(string value, string name)
    {
        if (string.IsNullOrWhiteSpace(value)
            || value.Length > 128
            || value.Any(character => !(char.IsAsciiLetterOrDigit(character)
                || character is '.' or '_' or '-' or ':')))
        {
            throw new OperationsValidationException($"{name} is invalid.");
        }
    }

    private static void RequireEventKey(string value)
    {
        if (string.IsNullOrWhiteSpace(value)
            || value.Length > 256
            || value.Any(character => !(char.IsAsciiLetterOrDigit(character)
                || character is '.' or '_' or '-' or ':')))
        {
            throw new OperationsValidationException("eventKey is invalid.");
        }
    }

    private static string? OptionalEventFilter(string? value, string name)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var clean = value.Trim();
        if (clean.Length > 128
            || clean.Any(character => !(char.IsAsciiLetterOrDigit(character)
                || character is '.' or '_' or '-' or ':')))
        {
            throw new OperationsValidationException($"{name} is invalid.");
        }

        return clean;
    }
}
