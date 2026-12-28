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
public static class DatabaseQueryPolicy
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

    public static IReadOnlyList<string> ValidateSql(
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

    private static IReadOnlySet<string> AllowedRelations(DatabaseConnectionConfig connection)
    {
        if (connection.IsSqlite)
        {
            return connection.AllowedTables
                .Select(table => table.ToLowerInvariant())
                .ToHashSet(StringComparer.Ordinal);
        }

        return connection.AllowedRelations
            .Select(relation => relation.ToLowerInvariant())
            .ToHashSet(StringComparer.Ordinal);
    }

    private static void ValidateFunctions(
        IReadOnlyList<Token> tokens,
        string engine,
        HashSet<string> ctes)
    {
        var allowed = AllowedFunctions[engine];
        for (var index = 0; index < tokens.Count - 1; index++)
        {
            var token = tokens[index];
            if (token.Kind != TokenKind.Word
                || tokens[index + 1].Kind != TokenKind.Symbol
                || tokens[index + 1].Text != "(")
            {
                continue;
            }

            if (ReadOnlyKeywords.Contains(token.Text) || ctes.Contains(token.Text))
            {
                continue;
            }

            if (AlwaysBlockedFunctions.Contains(token.Text)
                || !allowed.Contains(token.Text))
            {
                throw new DatabaseValidationException(
                    "The query calls a function that is not allowlisted.",
                    DatabaseErrorCodes.QueryBlocked);
            }
        }
    }

    private static HashSet<string> CollectCteNames(IReadOnlyList<Token> tokens)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var index = 0; index < tokens.Count; index++)
        {
            if (!IsWord(tokens[index], "WITH"))
            {
                continue;
            }

            var cursor = index + 1;
            if (cursor < tokens.Count && IsWord(tokens[cursor], "RECURSIVE"))
            {
                cursor++;
            }

            while (cursor < tokens.Count)
            {
                if (tokens[cursor].Kind != TokenKind.Word || ReadOnlyKeywords.Contains(tokens[cursor].Text)
                    || ForbiddenKeywords.Contains(tokens[cursor].Text))
                {
                    break;
                }

                var name = tokens[cursor].Text;
                cursor++;
                if (cursor < tokens.Count && IsSymbol(tokens[cursor], "("))
                {
                    cursor = SkipBalanced(tokens, cursor);
                }

                if (cursor >= tokens.Count || !IsWord(tokens[cursor], "AS"))
                {
                    break;
                }

                cursor++;
                if (cursor < tokens.Count
                    && (IsWord(tokens[cursor], "NOT") || IsWord(tokens[cursor], "MATERIALIZED")))
                {
                    if (IsWord(tokens[cursor], "NOT"))
                    {
                        cursor++;
                    }

                    if (cursor < tokens.Count && IsWord(tokens[cursor], "MATERIALIZED"))
                    {
                        cursor++;
                    }
                }

                if (cursor >= tokens.Count || !IsSymbol(tokens[cursor], "("))
                {
                    break;
                }

                cursor = SkipBalanced(tokens, cursor);
                names.Add(name);
                if (cursor < tokens.Count && IsSymbol(tokens[cursor], ","))
                {
                    cursor++;
                    continue;
                }

                break;
            }
        }

        return names;
    }

    private static List<string> ExtractRelations(
        IReadOnlyList<Token> tokens,
        List<int> relationIndexes,
        HashSet<string> ctes,
        IReadOnlyList<DatabaseParameterDefinition> parameters)
    {
        var relations = new List<string>();
        foreach (var keywordIndex in relationIndexes)
        {
            var fromContext = IsWord(tokens[keywordIndex], "FROM");
            var cursor = keywordIndex + 1;
            while (cursor < tokens.Count)
            {
                var relation = ReadRelation(tokens, ref cursor, ctes);
                if (relation is not null)
                {
                    relations.Add(relation);
                }

                if (cursor >= tokens.Count || !IsSymbol(tokens[cursor], ","))
                {
                    SkipAlias(tokens, ref cursor);
                }

                if (!fromContext || cursor >= tokens.Count || !IsSymbol(tokens[cursor], ","))
                {
                    break;
                }

                cursor++;
            }
        }

        return relations;
    }

    private static string? ReadRelation(
        IReadOnlyList<Token> tokens,
        ref int cursor,
        HashSet<string> ctes)
    {
        if (cursor >= tokens.Count)
        {
            return null;
        }

        if (IsSymbol(tokens[cursor], "("))
        {
            cursor = SkipBalanced(tokens, cursor);
            return null;
        }

        if (tokens[cursor].Kind != TokenKind.Word)
        {
            throw new DatabaseValidationException(
                "The query relation cannot be resolved.",
                DatabaseErrorCodes.QueryUnresolved);
        }

        var first = tokens[cursor].Text;
        cursor++;
        string relation;
        if (cursor + 1 < tokens.Count && IsSymbol(tokens[cursor], ".")
            && tokens[cursor + 1].Kind == TokenKind.Word)
        {
            relation = $"{first}.{tokens[cursor + 1].Text}".ToLowerInvariant();
            cursor += 2;
        }
        else
        {
            relation = first.ToLowerInvariant();
        }

        if (!relation.Contains('.') && ctes.Contains(relation))
        {
            return null;
        }

        if (!relation.Contains('.'))
        {
            relation = "main." + relation;
        }

        return relation;
    }

    private static void SkipAlias(IReadOnlyList<Token> tokens, ref int cursor)
    {
        if (cursor < tokens.Count && IsWord(tokens[cursor], "AS"))
        {
            cursor++;
        }

        if (cursor < tokens.Count
            && tokens[cursor].Kind == TokenKind.Word
            && !ReadOnlyKeywords.Contains(tokens[cursor].Text)
            && !ForbiddenKeywords.Contains(tokens[cursor].Text))
        {
            cursor++;
        }
    }

    private static int SkipBalanced(IReadOnlyList<Token> tokens, int openIndex)
    {
        var depth = 0;
        for (var index = openIndex; index < tokens.Count; index++)
        {
            if (IsSymbol(tokens[index], "("))
            {
                depth++;
            }
            else if (IsSymbol(tokens[index], ")"))
            {
                depth--;
                if (depth == 0)
                {
                    return index + 1;
                }
            }
        }

        throw new DatabaseValidationException(
            "The query has unbalanced parentheses.",
            DatabaseErrorCodes.QueryInvalid);
    }

    private static bool IsWord(Token token, string word) =>
        token.Kind == TokenKind.Word
        && string.Equals(token.Text, word, StringComparison.OrdinalIgnoreCase);

    private static bool IsSymbol(Token token, string symbol) =>
        token.Kind == TokenKind.Symbol && token.Text == symbol;

    private enum TokenKind
    {
        Word,
        Number,
        String,
        Placeholder,
        Symbol,
    }

    private sealed record Token(TokenKind Kind, string Text);

    private static List<Token> Tokenize(string sql)
    {
        var tokens = new List<Token>();
        var index = 0;
        var lastSignificant = -1;
        while (index < sql.Length)
        {
            var character = sql[index];
            if (char.IsWhiteSpace(character))
            {
                index++;
                continue;
            }

            if (character == '-' && index + 1 < sql.Length && sql[index + 1] == '-')
            {
                throw new DatabaseValidationException(
                    "SQL comments are not allowed in saved queries.",
                    DatabaseErrorCodes.QueryBlocked);
            }

            if (character == '/' && index + 1 < sql.Length && sql[index + 1] == '=')
            {
                throw new DatabaseValidationException(
                    "SQL comments are not allowed in saved queries.",
                    DatabaseErrorCodes.QueryBlocked);
            }

            if (character == '/' && index + 1 < sql.Length && sql[index + 1] == '*')
            {
                throw new DatabaseValidationException(
                    "SQL comments are not allowed in saved queries.",
                    DatabaseErrorCodes.QueryBlocked);
            }

            if (character == ':')
            {
                if (index + 1 < sql.Length && sql[index + 1] == ':')
                {
                    tokens.Add(new Token(TokenKind.Symbol, "::"));
                    index += 2;
                    lastSignificant = tokens.Count - 1;
                    continue;
                }

                var start = ++index;
                while (index < sql.Length
                       && (char.IsAsciiLetterOrDigit(sql[index]) || sql[index] == '_'))
                {
                    index++;
                }

                if (index == start)
                {
                    throw new DatabaseValidationException(
                        "A placeholder has no name.",
                        DatabaseErrorCodes.ParameterInvalid);
                }

                var name = sql[start..index].ToLowerInvariant();
                if (!IdentifierPattern.IsMatch(name))
                {
                    throw new DatabaseValidationException(
                        "A placeholder name is not a lower-case identifier.",
                        DatabaseErrorCodes.ParameterInvalid);
                }

                tokens.Add(new Token(TokenKind.Placeholder, name));
                lastSignificant = tokens.Count - 1;
                continue;
            }

            if (character == '\'')
            {
                var builder = new StringBuilder();
                index++;
                var closed = false;
                while (index < sql.Length)
                {
                    if (sql[index] == '\'')
                    {
                        if (index + 1 < sql.Length && sql[index + 1] == '\'')
                        {
                            builder.Append('\'');
                            index += 2;
                            continue;
                        }

                        index++;
                        closed = true;
                        break;
                    }

                    builder.Append(sql[index]);
                    index++;
                }

                if (!closed)
                {
                    throw new DatabaseValidationException(
                        "A string literal is not closed.",
                        DatabaseErrorCodes.QueryInvalid);
                }

                tokens.Add(new Token(TokenKind.String, builder.ToString()));
                lastSignificant = tokens.Count - 1;
                continue;
            }

            if (character == '"')
            {
                var start = ++index;
                while (index < sql.Length && sql[index] != '"')
                {
                    if (sql[index] == '\0')
                    {
                        throw new DatabaseValidationException(
                            "A quoted identifier is invalid.",
                            DatabaseErrorCodes.QueryInvalid);
                    }

                    index++;
                }

                if (index >= sql.Length)
                {
                    throw new DatabaseValidationException(
                        "A quoted identifier is not closed.",
                        DatabaseErrorCodes.QueryInvalid);
                }

                var value = sql[start..index];
                index++;
                if (value.Length == 0)
                {
                    throw new DatabaseValidationException(
                        "An empty quoted identifier is not allowed.",
                        DatabaseErrorCodes.QueryInvalid);
                }

                tokens.Add(new Token(TokenKind.Word, value));
                lastSignificant = tokens.Count - 1;
                continue;
            }

            if (char.IsAsciiLetter(character) || character == '_')
            {
                var start = index;
                while (index < sql.Length
                       && (char.IsAsciiLetterOrDigit(sql[index]) || sql[index] == '_'))
                {
                    index++;
                }

                tokens.Add(new Token(TokenKind.Word, sql[start..index]));
                lastSignificant = tokens.Count - 1;
                continue;
            }

            if (char.IsAsciiDigit(character))
            {
                var start = index;
                while (index < sql.Length
                       && (char.IsAsciiLetterOrDigit(sql[index])
                           || sql[index] is '.' or '_'))
                {
                    index++;
                }

                tokens.Add(new Token(TokenKind.Number, sql[start..index]));
                lastSignificant = tokens.Count - 1;
                continue;
            }

            if (character == ';')
            {
                if (sql[(index + 1)..].Trim().Length != 0)
                {
                    throw new DatabaseValidationException(
                        "Multiple statements are not allowed.",
                        DatabaseErrorCodes.QueryBlocked);
                }

                index++;
                continue;
            }

            if ("(),.*+-/%=<>!|&~".Contains(character))
            {
                tokens.Add(new Token(TokenKind.Symbol, character.ToString()));
                lastSignificant = tokens.Count - 1;
                index++;
                continue;
            }

            throw new DatabaseValidationException(
                "The query contains an unsupported character.",
                DatabaseErrorCodes.QueryInvalid);
        }

        _ = lastSignificant;
        for (var tokenIndex = 0; tokenIndex < tokens.Count; tokenIndex++)
        {
            if (tokens[tokenIndex].Kind == TokenKind.Word
                && tokens[tokenIndex].Text.Equals("SELECT", StringComparison.OrdinalIgnoreCase))
            {
                var next = tokenIndex + 1;
                while (next < tokens.Count
                       && tokens[next].Kind == TokenKind.Word
                       && tokens[next].Text is "DISTINCT" or "ALL")
                {
                    next++;
                }

                if (next < tokens.Count && IsSymbol(tokens[next], "*"))
                {
                    throw new DatabaseValidationException(
                        "SELECT * is not allowed; declare explicit columns.",
                        DatabaseErrorCodes.QueryBlocked);
                }
            }

            if (IsSymbol(tokens[tokenIndex], ".") && tokenIndex + 1 < tokens.Count
                && IsSymbol(tokens[tokenIndex + 1], "*"))
            {
                throw new DatabaseValidationException(
                    "Wildcard projections are not allowed; declare explicit columns.",
                    DatabaseErrorCodes.QueryBlocked);
            }
        }

        return tokens;
    }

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
