using System.Globalization;
using System.Text;
using System.Text.Json;
using StoryForge.Databases;

namespace StoryForge.App.Web.Databases;

internal sealed partial class DatabaseQueryService
{
    private static JsonElement EmptyParameters()
    {
        using var document = JsonDocument.Parse("{}");
        return document.RootElement.Clone();
    }

    private static Dictionary<string, object?> BuildTypedParameters(
        IReadOnlyList<DatabaseParameterDefinition> definitions,
        JsonElement supplied)
    {
        DatabaseQueryPolicy.ValidateParameterValues(definitions, supplied);
        var values = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var definition in definitions)
        {
            string? raw = null;
            if (supplied.ValueKind == JsonValueKind.Object
                && supplied.TryGetProperty(definition.Name, out var element)
                && element.ValueKind != JsonValueKind.Null)
            {
                raw = ScalarToString(element);
            }
            else if (definition.DefaultValue is not null)
            {
                raw = definition.DefaultValue;
            }

            values[definition.Name] = raw is null
                ? null
                : ConvertParameter(raw, definition.Type);
        }

        return values;
    }

    private static string ScalarToString(JsonElement element) =>
        element.ValueKind switch
        {
            JsonValueKind.String => element.GetString() ?? string.Empty,
            JsonValueKind.Number => element.GetRawText(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            _ => throw new DatabaseValidationException(
                "A query parameter value must be a scalar.",
                DatabaseErrorCodes.ParameterInvalid),
        };

    private static object ConvertParameter(string raw, string type) =>
        type switch
        {
            DatabaseParameterTypes.Text => raw,
            DatabaseParameterTypes.Integer => long.Parse(
                raw,
                NumberStyles.Integer,
                CultureInfo.InvariantCulture),
            DatabaseParameterTypes.Number => double.Parse(
                raw,
                NumberStyles.Float,
                CultureInfo.InvariantCulture),
            DatabaseParameterTypes.Boolean => raw is "true" or "1",
            DatabaseParameterTypes.Date => DateOnly.ParseExact(
                raw,
                "yyyy-MM-dd",
                CultureInfo.InvariantCulture,
                DateTimeStyles.None),
            DatabaseParameterTypes.Timestamp => DateTimeOffset.Parse(
                raw,
                CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind),
            _ => throw new DatabaseValidationException(
                "A query parameter type is not supported.",
                DatabaseErrorCodes.ParameterInvalid),
        };

    private static int EffectiveRowLimit(
        DatabaseQueryVersionRecord record,
        int? requested,
        string use)
    {
        var rowLimit = requested ?? record.DefaultRowLimit;
        var maximum = use switch
        {
            DatabaseQueryExecutionUses.Test => Math.Min(record.MaxRowLimit, DatabaseLimits.MaxPreviewRows),
            DatabaseQueryExecutionUses.Workflow => Math.Min(record.MaxRowLimit, DatabaseLimits.MaxWorkflowRows),
            _ => Math.Min(record.MaxRowLimit, DatabaseLimits.MaxRowLimit),
        };
        if (rowLimit < DatabaseLimits.MinRowLimit || rowLimit > maximum)
        {
            throw new DatabaseValidationException(
                "rowLimit is outside the allowed range for this query.");
        }

        return rowLimit;
    }

    private static int EffectiveTimeout(
        DatabaseQueryVersionRecord record,
        int? requested)
    {
        if (requested is null)
        {
            return record.TimeoutSeconds;
        }

        if (requested is < DatabaseLimits.MinTimeoutSeconds or > DatabaseLimits.MaxTimeoutSeconds)
        {
            throw new DatabaseValidationException(
                "timeoutSeconds is outside the allowed range.");
        }

        return Math.Min(record.TimeoutSeconds, requested.Value);
    }

    private static IReadOnlyList<IReadOnlyDictionary<string, object?>> ProjectRows(
        IReadOnlyList<IReadOnlyList<object?>> rawRows,
        IReadOnlyList<DatabaseColumnDefinition> columns,
        long maxBytes,
        out long byteCount)
    {
        var projected = new List<IReadOnlyDictionary<string, object?>>(rawRows.Count);
        long bytes = 0;
        foreach (var rawRow in rawRows)
        {
            if (rawRow.Count != columns.Count)
            {
                throw ResultMismatchError();
            }

            var row = new Dictionary<string, object?>(StringComparer.Ordinal);
            for (var index = 0; index < columns.Count; index++)
            {
                var column = columns[index];
                var value = ProjectValue(rawRow[index], column);
                bytes += ValueByteSize(value) + Encoding.UTF8.GetByteCount(column.Name) + 8;
                if (bytes > maxBytes)
                {
                    throw new DatabaseException(
                        413,
                        DatabaseErrorCodes.ResultTooLarge,
                        "The query result exceeds the allowed byte limit.");
                }

                row[column.Name] = value;
            }

            projected.Add(row);
        }

        byteCount = bytes;
        return projected;
    }

    private static object? ProjectValue(object? raw, DatabaseColumnDefinition column)
    {
        if (raw is null or DBNull)
        {
            return null;
        }

        try
        {
            return column.Type switch
            {
                DatabaseColumnTypes.Text => raw is string text
                    ? CheckText(text, column)
                    : throw ResultMismatchError(),
                DatabaseColumnTypes.Integer => raw switch
                {
                    long integer => integer,
                    int integer => (long)integer,
                    short integer => (long)integer,
                    sbyte integer => (long)integer,
                    byte integer => (long)integer,
                    uint integer => (long)integer,
                    ushort integer => (long)integer,
                    decimal integer when integer == decimal.Truncate(integer)
                        && integer >= long.MinValue && integer <= long.MaxValue => (long)integer,
                    _ => throw ResultMismatchError(),
                },
                DatabaseColumnTypes.Number => raw switch
                {
                    long integer => (decimal)integer,
                    int integer => integer,
                    short integer => (decimal)integer,
                    byte integer => (decimal)integer,
                    double number when double.IsFinite(number) => Convert.ToDecimal(number),
                    float number when float.IsFinite(number) => Convert.ToDecimal(number),
                    decimal number => number,
                    _ => throw ResultMismatchError(),
                },
                DatabaseColumnTypes.Boolean => raw switch
                {
                    bool flag => flag,
                    long integer when integer is 0 or 1 => integer == 1,
                    int integer when integer is 0 or 1 => integer == 1,
                    _ => throw ResultMismatchError(),
                },
                DatabaseColumnTypes.Date => raw switch
                {
                    string date => DateOnly.ParseExact(
                        date,
                        "yyyy-MM-dd",
                        CultureInfo.InvariantCulture,
                        DateTimeStyles.None),
                    DateOnly date => date,
                    DateTime timestamp => DateOnly.FromDateTime(timestamp),
                    _ => throw ResultMismatchError(),
                },
                DatabaseColumnTypes.DateTime => raw switch
                {
                    string timestamp => DateTimeOffset.Parse(
                        timestamp,
                        CultureInfo.InvariantCulture,
                        DateTimeStyles.RoundtripKind | DateTimeStyles.AssumeUniversal)
                        .ToUniversalTime(),
                    DateTimeOffset timestamp => timestamp.ToUniversalTime(),
                    DateTime timestamp => new DateTimeOffset(
                        timestamp.Kind == DateTimeKind.Unspecified
                            ? DateTime.SpecifyKind(timestamp, DateTimeKind.Utc)
                            : timestamp.ToUniversalTime()),
                    _ => throw ResultMismatchError(),
                },
                _ => throw ResultMismatchError(),
            };
        }
        catch (DatabaseException)
        {
            throw;
        }
        catch (Exception exception) when (
            exception is FormatException
                or InvalidCastException
                or OverflowException
                or ArgumentException)
        {
            throw ResultMismatchError();
        }
    }

    private static string CheckText(string text, DatabaseColumnDefinition column)
    {
        var limit = Math.Min(DatabaseLimits.MaxCellTextLength, column.MaxTextLength);
        if (text.Length > limit)
        {
            throw new DatabaseException(
                413,
                DatabaseErrorCodes.ResultTooLarge,
                "A query result value exceeds the allowed size.");
        }

        return text;
    }

    private static long ValueByteSize(object? value) =>
        value switch
        {
            null => 4,
            string text => Encoding.UTF8.GetByteCount(text),
            long => 16,
            decimal => 24,
            double => 16,
            bool => 8,
            DateOnly => 12,
            DateTimeOffset => 32,
            _ => 32,
        };

    private static DatabaseException ResultMismatchError() =>
        new(
            502,
            DatabaseErrorCodes.QueryInvalid,
            "The query result does not match its declared columns.");
}
