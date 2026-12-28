using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace StoryForge.Databases;

public sealed record DatabaseParameterDefinition(
    string Name,
    string Type,
    bool Required,
    string? DefaultValue,
    int MaxLength,
    IReadOnlyList<string> AllowedValues);

public sealed record DatabaseColumnDefinition(
    string Name,
    string Label,
    string Type,
    string Sensitivity,
    int MaxTextLength);

public sealed record DatabaseQueryDescriptor(
    IReadOnlyList<DatabaseParameterDefinition> Parameters,
    IReadOnlyList<DatabaseColumnDefinition> Columns,
    IReadOnlyList<string> AllowedUses,
    int DefaultRowLimit,
    int MaxRowLimit,
    int TimeoutSeconds,
    string DescriptorHash);

public sealed record DatabaseQueryValidationResult(
    DatabaseQueryDescriptor Descriptor,
    IReadOnlyList<string> ResolvedRelations);

/// <summary>
/// Read-only saved-query policy. It defines the bounded grammar, allowlisted
/// functions and relation rules; it never opens or executes a database.
/// </summary>
public static partial class DatabaseQueryPolicy
{
    private static readonly Regex IdentifierPattern = new(
        "^[a-z_][a-z0-9_]{0,63}$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly HashSet<string> ForbiddenKeywords = new(
        [
            "INSERT", "UPDATE", "DELETE", "REPLACE", "UPSERT", "MERGE", "CREATE", "ALTER",
            "DROP", "TRUNCATE", "RENAME", "ATTACH", "DETACH", "PRAGMA", "VACUUM", "REINDEX",
            "ANALYZE", "LOAD_EXTENSION", "COPY", "DO", "SET", "CALL", "LISTEN", "NOTIFY",
            "UNLISTEN", "EXEC", "EXECUTE", "USE", "INTO", "OPENROWSET", "OPENQUERY",
            "OPENDATASOURCE", "BULK", "WAITFOR", "GRANT", "REVOKE", "BEGIN", "COMMIT",
            "ROLLBACK", "SAVEPOINT", "RELEASE", "PREPARE", "DEALLOCATE", "DECLARE",
            "CURSOR", "FETCH", "CLOSE", "MEDIUMINT", "XP_CMDSHELL", "SP_EXECUTESQL",
            "OUTFILE", "DUMPFILE", "LOAD_FILE",
        ],
        StringComparer.OrdinalIgnoreCase);

    private static readonly HashSet<string> ReadOnlyKeywords = new(
        [
            "SELECT", "WITH", "RECURSIVE", "AS", "FROM", "JOIN", "INNER", "LEFT", "RIGHT",
            "FULL", "OUTER", "CROSS", "NATURAL", "ON", "USING", "WHERE", "GROUP", "BY",
            "HAVING", "ORDER", "ASC", "DESC", "NULLS", "FIRST", "LAST", "LIMIT", "OFFSET",
            "FETCH", "NEXT", "ROWS", "ONLY", "UNION", "ALL", "EXCEPT", "INTERSECT", "DISTINCT",
            "AND", "OR", "NOT", "IN", "IS", "NULL", "LIKE", "GLOB", "BETWEEN", "EXISTS",
            "CASE", "WHEN", "THEN", "ELSE", "END", "OVER", "PARTITION", "WINDOW", "FILTER",
            "WITHIN", "GROUPS", "RANGE", "UNBOUNDED", "PRECEDING", "FOLLOWING", "CURRENT",
            "ROW", "TRUE", "FALSE", "NULLS", "MATERIALIZED", "VALUES", "INTERVAL",
            "YEAR", "MONTH", "DAY", "HOUR", "MINUTE", "SECOND", "TIME", "ZONE",
            "INTEGER", "INT", "BIGINT", "SMALLINT", "TEXT", "REAL", "NUMERIC", "DECIMAL",
            "BOOLEAN", "DATE", "DATETIME", "TIMESTAMP", "FLOAT", "DOUBLE", "VARCHAR",
        ],
        StringComparer.OrdinalIgnoreCase);

    private static readonly IReadOnlyDictionary<string, HashSet<string>> AllowedFunctions =
        new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase)
        {
            [DatabaseEngines.Sqlite] = new(
                [
                    "abs", "avg", "changes", "char", "coalesce", "count", "date", "datetime",
                    "group_concat", "hex", "ifnull", "iif", "instr", "json_array",
                    "json_extract", "json_object", "julianday", "length", "like", "lower",
                    "ltrim", "max", "min", "nullif", "printf", "quote", "random", "replace",
                    "round", "rtrim", "sign", "strftime", "substr", "substring", "sum", "glob",
                    "time", "total", "trim", "typeof", "unixepoch", "upper",
                    "cast", "row_number", "rank", "dense_rank", "ntile", "lag", "lead",
                    "first_value", "last_value",
                ],
                StringComparer.OrdinalIgnoreCase),
            [DatabaseEngines.PostgreSql] = new(
                [
                    "abs", "avg", "cast", "ceil", "ceiling", "coalesce", "concat", "count",
                    "date_part", "date_trunc", "floor", "greatest", "least", "left", "length",
                    "lower", "ltrim", "max", "min", "nullif", "replace", "right", "round",
                    "row_number", "rank", "dense_rank", "ntile", "lag", "lead", "first_value",
                    "last_value", "substring", "sum", "trim", "upper",
                ],
                StringComparer.OrdinalIgnoreCase),
            [DatabaseEngines.SqlServer] = new(
                [
                    "abs", "avg", "cast", "ceiling", "coalesce", "concat", "count", "dateadd",
                    "datediff", "datepart", "floor", "isnull", "left", "len", "lower", "ltrim",
                    "max", "min", "nullif", "replace", "right", "round", "row_number", "rank",
                    "dense_rank", "ntile", "lag", "lead", "first_value", "last_value",
                    "substring", "sum", "trim", "upper",
                ],
                StringComparer.OrdinalIgnoreCase),
        };

    private static readonly HashSet<string> AlwaysBlockedFunctions = new(
        [
            "load_extension", "readfile", "writefile", "edit", "fts3_tokenizer",
            "pg_read_file", "pg_read_binary_file", "pg_ls_dir", "pg_stat_file", "dblink",
            "lo_import", "lo_export", "pg_sleep", "set_config", "nextval", "setval",
            "pg_advisory_lock", "pg_advisory_xact_lock", "pg_try_advisory_lock",
            "openrowset", "openquery", "opendatasource", "waitfor",
        ],
        StringComparer.OrdinalIgnoreCase);

    public static DatabaseQueryValidationResult Validate(
        string sqlText,
        DatabaseConnectionConfig connection,
        JsonElement parametersJson,
        JsonElement columnsJson,
        JsonElement allowedUsesJson,
        int? defaultRowLimit = null,
        int? maxRowLimit = null,
        int? timeoutSeconds = null)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var descriptor = BuildDescriptor(
            parametersJson,
            columnsJson,
            allowedUsesJson,
            defaultRowLimit,
            maxRowLimit,
            timeoutSeconds);
        var relations = ValidateSql(sqlText, connection, descriptor.Parameters);
        return new DatabaseQueryValidationResult(descriptor, relations);
    }

    public static DatabaseQueryDescriptor BuildDescriptor(
        JsonElement parametersJson,
        JsonElement columnsJson,
        JsonElement allowedUsesJson,
        int? defaultRowLimit = null,
        int? maxRowLimit = null,
        int? timeoutSeconds = null)
    {
        var parameters = ParseParameters(parametersJson);
        var columns = ParseColumns(columnsJson);
        var allowedUses = ParseAllowedUses(allowedUsesJson);
        var defaultRows = defaultRowLimit ?? DatabaseLimits.DefaultRowLimit;
        var maxRows = maxRowLimit ?? Math.Max(defaultRows, DatabaseLimits.DefaultRowLimit);
        var timeout = timeoutSeconds ?? DatabaseLimits.DefaultTimeoutSeconds;
        ValidateLimits(defaultRows, maxRows, timeout);
        ValidateSensitivity(columns, allowedUses);
        var hash = ComputeDescriptorHash(parameters, columns);
        return new DatabaseQueryDescriptor(
            parameters,
            columns,
            allowedUses,
            defaultRows,
            maxRows,
            timeout,
            hash);
    }

    public static IReadOnlyList<DatabaseParameterDefinition> ParseParameters(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Array)
        {
            throw new DatabaseValidationException("parameters must be an array.");
        }

        var list = new List<DatabaseParameterDefinition>();
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in element.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                throw new DatabaseValidationException("Each parameter must be a JSON object.");
            }

            RejectUnknown(item, "name", "type", "required", "defaultValue", "default", "maxLength", "allowedValues");
            var name = RequiredString(item, "name").Trim().ToLowerInvariant();
            if (!IdentifierPattern.IsMatch(name) || !names.Add(name))
            {
                throw new DatabaseValidationException(
                    "Parameter names must be unique lower-case identifiers.");
            }

            var type = RequiredString(item, "type").Trim().ToLowerInvariant();
            if (!DatabaseParameterTypes.All.Contains(type, StringComparer.Ordinal))
            {
                throw new DatabaseValidationException(
                    "Parameter type must be text, integer, number, boolean, date or timestamp.");
            }

            var required = true;
            if (item.TryGetProperty("required", out var requiredElement))
            {
                if (requiredElement.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                {
                    throw new DatabaseValidationException("required must be a boolean.");
                }

                required = requiredElement.GetBoolean();
            }

            string? defaultValue = null;
            var defaultProperty = item.TryGetProperty("defaultValue", out _) ? "defaultValue" : "default";
            if (item.TryGetProperty(defaultProperty, out var defaultElement)
                || item.TryGetProperty("defaultValue", out defaultElement))
            {
                if (defaultElement.ValueKind != JsonValueKind.Null)
                {
                    defaultValue = ScalarToString(defaultElement, "defaultValue");
                }
            }

            var maxLength = DatabaseLimits.MaxParameterTextLength;
            if (item.TryGetProperty("maxLength", out var maxElement))
            {
                if (maxElement.ValueKind != JsonValueKind.Number || !maxElement.TryGetInt32(out maxLength)
                    || maxLength is < 1 or > DatabaseLimits.MaxParameterTextLength)
                {
                    throw new DatabaseValidationException(
                        "maxLength must be between 1 and 500.");
                }
            }

            var allowedValues = new List<string>();
            if (item.TryGetProperty("allowedValues", out var allowedElement)
                && allowedElement.ValueKind != JsonValueKind.Null)
            {
                if (allowedElement.ValueKind != JsonValueKind.Array)
                {
                    throw new DatabaseValidationException("allowedValues must be an array.");
                }

                foreach (var allowed in allowedElement.EnumerateArray())
                {
                    allowedValues.Add(ScalarToString(allowed, "allowedValues"));
                    if (allowedValues.Count > 100)
                    {
                        throw new DatabaseValidationException("allowedValues has too many entries.");
                    }
                }
            }

            if (defaultValue is not null)
            {
                ValidateScalar(defaultValue, type, maxLength, allowedValues);
            }

            list.Add(new DatabaseParameterDefinition(
                name,
                type,
                required,
                defaultValue,
                maxLength,
                allowedValues));
            if (list.Count > DatabaseLimits.MaxParameters)
            {
                throw new DatabaseValidationException("A query may declare at most 20 parameters.");
            }
        }

        return list;
    }

    public static IReadOnlyList<DatabaseColumnDefinition> ParseColumns(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Array)
        {
            throw new DatabaseValidationException("columns must be an array.");
        }

        var list = new List<DatabaseColumnDefinition>();
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in element.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                throw new DatabaseValidationException("Each column must be a JSON object.");
            }

            RejectUnknown(item, "name", "label", "type", "sensitivity", "maxTextLength");
            var name = RequiredString(item, "name").Trim().ToLowerInvariant();
            if (!IdentifierPattern.IsMatch(name) || !names.Add(name))
            {
                throw new DatabaseValidationException(
                    "Column names must be unique lower-case identifiers.");
            }

            var label = RequiredString(item, "label").Trim();
            if (label.Length is 0 or > DatabaseLimits.MaxNameLength)
            {
                throw new DatabaseValidationException("Column label must be 1 to 120 characters.");
            }

            var type = RequiredString(item, "type").Trim().ToLowerInvariant();
            if (type == "timestamp")
            {
                type = DatabaseColumnTypes.DateTime;
            }

            if (!DatabaseColumnTypes.All.Contains(type, StringComparer.Ordinal))
            {
                throw new DatabaseValidationException(
                    "Column type must be text, integer, number, boolean, date or date_time.");
            }

            var sensitivity = RequiredString(item, "sensitivity").Trim().ToLowerInvariant();
            if (!DatabaseSensitivities.All.Contains(sensitivity, StringComparer.Ordinal))
            {
                throw new DatabaseValidationException(
                    "Column sensitivity must be public, internal, confidential or restricted.");
            }

            var maxTextLength = DatabaseLimits.MaxCellTextLength;
            if (item.TryGetProperty("maxTextLength", out var maxElement))
            {
                if (maxElement.ValueKind != JsonValueKind.Number
                    || !maxElement.TryGetInt32(out maxTextLength)
                    || maxTextLength is < 1 or > DatabaseLimits.MaxCellTextLength)
                {
                    throw new DatabaseValidationException(
                        "maxTextLength must be between 1 and 20000.");
                }
            }

            list.Add(new DatabaseColumnDefinition(name, label, type, sensitivity, maxTextLength));
            if (list.Count > DatabaseLimits.MaxColumns)
            {
                throw new DatabaseValidationException("A query may declare at most 50 columns.");
            }
        }

        if (list.Count == 0)
        {
            throw new DatabaseValidationException("columns must contain at least one column.");
        }

        return list;
    }

    public static IReadOnlyList<string> ParseAllowedUses(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Array)
        {
            throw new DatabaseValidationException("allowedUses must be an array.");
        }

        var uses = new List<string>();
        foreach (var item in element.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String)
            {
                throw new DatabaseValidationException("allowedUses must contain strings.");
            }

            var use = (item.GetString() ?? string.Empty).Trim().ToLowerInvariant();
            if (!DatabaseUses.All.Contains(use, StringComparer.Ordinal))
            {
                throw new DatabaseValidationException(
                    "allowedUses may contain only reporting and workflow.");
            }

            if (!uses.Contains(use, StringComparer.Ordinal))
            {
                uses.Add(use);
            }
        }

        return uses;
    }

    internal static bool IsForbiddenKeyword(string value) =>
        ForbiddenKeywords.Contains(value);

    public static IReadOnlyList<string> ValidateSql(
        string sqlText,
        DatabaseConnectionConfig connection,
        IReadOnlyList<DatabaseParameterDefinition> parameters)
    {
        ArgumentNullException.ThrowIfNull(connection);
        if (!connection.IsSqlite)
        {
            return DatabaseNetworkSqlPolicy.Validate(connection, sqlText, parameters);
        }

        return ValidateSqliteSql(sqlText, connection, parameters);
    }

    private static IReadOnlyList<string> ValidateSqliteSql(
        string sqlText,
        DatabaseConnectionConfig connection,
        IReadOnlyList<DatabaseParameterDefinition> parameters)
    {
        if (string.IsNullOrWhiteSpace(sqlText))
        {
            throw new DatabaseValidationException("sqlText is required.", DatabaseErrorCodes.QueryInvalid);
        }

        if (Encoding.UTF8.GetByteCount(sqlText) > DatabaseLimits.MaxSqlBytes)
        {
            throw new DatabaseValidationException(
                "sqlText must be at most 16 KiB UTF-8.",
                DatabaseErrorCodes.QueryInvalid);
        }

        var tokens = Tokenize(sqlText);
        if (tokens.Count == 0)
        {
            throw new DatabaseValidationException("sqlText is empty.", DatabaseErrorCodes.QueryInvalid);
        }

        if (tokens[0].Kind == TokenKind.Word
            && tokens[0].Text.Equals("SELECT", StringComparison.OrdinalIgnoreCase) is false
            && tokens[0].Text.Equals("WITH", StringComparison.OrdinalIgnoreCase) is false)
        {
            throw new DatabaseValidationException(
                "Saved queries must be a single SELECT or WITH statement.",
                DatabaseErrorCodes.QueryInvalid);
        }

        var placeholders = new HashSet<string>(StringComparer.Ordinal);
        var relationIndexes = new List<int>();
        for (var index = 0; index < tokens.Count; index++)
        {
            var token = tokens[index];
            if (token.Kind == TokenKind.Placeholder)
            {
                placeholders.Add(token.Text);
                continue;
            }

            if (token.Kind == TokenKind.Word)
            {
                if (ForbiddenKeywords.Contains(token.Text))
                {
                    throw new DatabaseValidationException(
                        "The query contains a write, DDL or side-effect keyword.",
                        DatabaseErrorCodes.QueryBlocked);
                }

                if (token.Text.Equals("FROM", StringComparison.OrdinalIgnoreCase)
                    || token.Text.Equals("JOIN", StringComparison.OrdinalIgnoreCase))
                {
                    relationIndexes.Add(index);
                }
            }
        }

        var declared = parameters.Select(parameter => parameter.Name).ToHashSet(StringComparer.Ordinal);
        if (!placeholders.SetEquals(declared))
        {
            throw new DatabaseValidationException(
                "Placeholders must match the declared parameters.",
                DatabaseErrorCodes.ParameterInvalid);
        }

        var ctes = CollectCteNames(tokens);
        var relations = ExtractRelations(tokens, relationIndexes, ctes, parameters);
        if (relations.Count == 0)
        {
            throw new DatabaseValidationException(
                "The query must reference an allowlisted relation.",
                DatabaseErrorCodes.QueryUnresolved);
        }

        var allowed = AllowedRelations(connection);
        foreach (var relation in relations)
        {
            if (!allowed.Contains(relation))
            {
                throw new DatabaseValidationException(
                    "The query references a relation that is not allowlisted or cannot be resolved.",
                    DatabaseErrorCodes.QueryUnresolved);
            }
        }

        ValidateFunctions(tokens, connection.Engine, ctes);
        return relations;
    }

    internal static HashSet<string> ExtractCteNames(string sqlText)
    {
        try
        {
            return CollectCteNames(Tokenize(sqlText));
        }
        catch (DatabaseValidationException)
        {
            return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }
    }

    public static bool IsAllowedFunction(string engine, string? functionName)
    {
        if (string.IsNullOrWhiteSpace(functionName)
            || !AllowedFunctions.TryGetValue(engine, out var allowed))
        {
            return false;
        }

        return !AlwaysBlockedFunctions.Contains(functionName) && allowed.Contains(functionName);
    }

    public static void ValidateParameterValues(
        IReadOnlyList<DatabaseParameterDefinition> definitions,
        JsonElement arguments)
    {
        if (arguments.ValueKind != JsonValueKind.Object)
        {
            throw new DatabaseValidationException(
                "Query parameters must be a JSON object.",
                DatabaseErrorCodes.ParameterInvalid);
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in arguments.EnumerateObject())
        {
            seen.Add(property.Name);
        }

        foreach (var definition in definitions)
        {
            var present = arguments.TryGetProperty(definition.Name, out var element)
                && element.ValueKind != JsonValueKind.Null;
            if (!present)
            {
                if (!definition.Required)
                {
                    if (definition.DefaultValue is not null)
                    {
                        ValidateScalar(definition.DefaultValue, definition.Type, definition.MaxLength, definition.AllowedValues);
                    }

                    continue;
                }

                throw new DatabaseValidationException(
                    "A required query parameter is missing.",
                    DatabaseErrorCodes.ParameterInvalid);
            }

            ValidateScalar(
                ScalarToString(element, "parameter"),
                definition.Type,
                definition.MaxLength,
                definition.AllowedValues);
        }

        if (seen.Any(name => !definitions.Any(definition =>
                string.Equals(definition.Name, name, StringComparison.Ordinal))))
        {
            throw new DatabaseValidationException(
                "The query contains an unknown parameter.",
                DatabaseErrorCodes.ParameterInvalid);
        }
    }

    public static string ComputeDescriptorHash(
        IReadOnlyList<DatabaseParameterDefinition> parameters,
        IReadOnlyList<DatabaseColumnDefinition> columns)
    {
        var canonical = new
        {
            parameters = parameters
                .OrderBy(parameter => parameter.Name, StringComparer.Ordinal)
                .Select(parameter => new
                {
                    name = parameter.Name,
                    type = parameter.Type,
                    required = parameter.Required,
                    defaultValue = parameter.DefaultValue,
                    maxLength = parameter.MaxLength,
                    allowedValues = parameter.AllowedValues,
                }),
            columns = columns
                .OrderBy(column => column.Name, StringComparer.Ordinal)
                .Select(column => new
                {
                    name = column.Name,
                    label = column.Label,
                    type = column.Type,
                    sensitivity = column.Sensitivity,
                    maxTextLength = column.MaxTextLength,
                }),
        };
        var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(canonical, DatabaseJson.Options));
        return Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    }
}
