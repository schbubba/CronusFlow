using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace CronusFlow.Databases;

public static partial class DatabaseQueryPolicy
{
    private static void ValidateLimits(int defaultRowLimit, int maxRowLimit, int timeoutSeconds)
    {
        if (defaultRowLimit is < DatabaseLimits.MinRowLimit or > DatabaseLimits.MaxDefaultRowLimit)
        {
            throw new DatabaseValidationException("defaultRowLimit must be between 1 and 1000.");
        }

        if (maxRowLimit is < DatabaseLimits.MinRowLimit or > DatabaseLimits.MaxRowLimit
            || maxRowLimit < defaultRowLimit)
        {
            throw new DatabaseValidationException(
                "maxRowLimit must be between 1 and 5000 and at least defaultRowLimit.");
        }

        if (timeoutSeconds is < DatabaseLimits.MinTimeoutSeconds or > DatabaseLimits.MaxTimeoutSeconds)
        {
            throw new DatabaseValidationException("timeoutSeconds must be between 1 and 30.");
        }
    }

    private static void ValidateSensitivity(
        IReadOnlyList<DatabaseColumnDefinition> columns,
        IReadOnlyList<string> allowedUses)
    {
        foreach (var column in columns)
        {
            if (column.Sensitivity == DatabaseSensitivities.Restricted
                && allowedUses.Count > 0)
            {
                throw new DatabaseValidationException(
                    "Restricted columns cannot be exposed to workflows or reports.");
            }

            if (column.Sensitivity == DatabaseSensitivities.Confidential
                && allowedUses.Contains(DatabaseUses.Workflow, StringComparer.Ordinal))
            {
                throw new DatabaseValidationException(
                    "Workflow use permits only public and internal columns.");
            }
        }
    }

    private static void ValidateScalar(
        string value,
        string type,
        int maxLength,
        IReadOnlyList<string> allowedValues)
    {
        if (value.Length > maxLength)
        {
            throw new DatabaseValidationException(
                "A parameter value is longer than its declared maximum.",
                DatabaseErrorCodes.ParameterInvalid);
        }

        var valid = type switch
        {
            DatabaseParameterTypes.Text => true,
            DatabaseParameterTypes.Integer => long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out _),
            DatabaseParameterTypes.Number => double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && double.IsFinite(number),
            DatabaseParameterTypes.Boolean => bool.TryParse(value, out _) || value is "0" or "1",
            DatabaseParameterTypes.Date => DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _),
            DatabaseParameterTypes.Timestamp => DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out _),
            _ => false,
        };
        if (!valid)
        {
            throw new DatabaseValidationException(
                "A parameter value does not match its declared type.",
                DatabaseErrorCodes.ParameterInvalid);
        }

        if (allowedValues.Count > 0
            && !allowedValues.Contains(value, StringComparer.Ordinal))
        {
            throw new DatabaseValidationException(
                "A parameter value is not in the declared allowed-values list.",
                DatabaseErrorCodes.ParameterInvalid);
        }
    }

    private static string ScalarToString(JsonElement element, string field)
    {
        return element.ValueKind switch
        {
            JsonValueKind.String => element.GetString() ?? string.Empty,
            JsonValueKind.Number => element.GetRawText(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            _ => throw new DatabaseValidationException(
                $"{field} must be a scalar value.",
                DatabaseErrorCodes.ParameterInvalid),
        };
    }

    private static string RequiredString(JsonElement body, string name)
    {
        if (!body.TryGetProperty(name, out var element)
            || element.ValueKind != JsonValueKind.String)
        {
            throw new DatabaseValidationException($"{name} must be a string.");
        }

        return element.GetString() ?? string.Empty;
    }

    private static void RejectUnknown(JsonElement body, params string[] allowed)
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
}
