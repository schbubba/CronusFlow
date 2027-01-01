using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.SqlServer.TransactSql.ScriptDom;
using PgSqlParser;
using ScriptTableReference = Microsoft.SqlServer.TransactSql.ScriptDom.TableReference;

namespace CronusFlow.Databases;

/// <summary>
/// Engine-specific read-only SQL validation for the optional network adapters.
/// Saved queries store canonical <c>:name</c> placeholders; each adapter maps
/// those placeholders to its parser spelling for validation and to a driver
/// bound parameter name for execution. No value is ever substituted into SQL.
/// </summary>
internal static class DatabaseNetworkSqlPolicy
{
    private static readonly Regex IdentifierPattern = new(
        "^[a-z_][a-z0-9_]{0,63}$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    internal static IReadOnlyList<string> Validate(
        DatabaseConnectionConfig connection,
        string sqlText,
        IReadOnlyList<DatabaseParameterDefinition> parameters)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(parameters);
        if (connection.IsSqlite)
        {
            throw new DatabaseValidationException(
                "The network SQL policy accepts only network engines.",
                DatabaseErrorCodes.UnsupportedEngine);
        }

        var names = parameters.Select(parameter => parameter.Name).ToHashSet(StringComparer.Ordinal);
        var scan = Scan(connection.Engine, sqlText);
        ValidateCommon(connection.Engine, sqlText, names, scan);
        var parserSql = Rewrite(scan, connection.Engine, parserMapping: true);
        var parsed = Parse(connection.Engine, parserSql);
        EnsureRelationsAllowed(connection, parsed.Relations);
        return parsed.Relations;
    }

    internal static string RewriteForExecution(
        string engine,
        string sqlText,
        IReadOnlyCollection<string> parameterNames)
    {
        ArgumentNullException.ThrowIfNull(parameterNames);
        var names = parameterNames.ToHashSet(StringComparer.Ordinal);
        var scan = Scan(engine, sqlText);
        ValidateCommon(engine, sqlText, names, scan);
        return Rewrite(scan, engine, parserMapping: false);
    }

    internal static IReadOnlyList<string> ResolveRelations(
        DatabaseConnectionConfig connection,
        string sqlText,
        IReadOnlyCollection<string> parameterNames)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(parameterNames);
        if (connection.IsSqlite)
        {
            throw new DatabaseValidationException(
                "The network SQL policy accepts only network engines.",
                DatabaseErrorCodes.UnsupportedEngine);
        }

        var names = parameterNames.ToHashSet(StringComparer.Ordinal);
        var scan = Scan(connection.Engine, sqlText);
        ValidateCommon(connection.Engine, sqlText, names, scan);
        var parserSql = Rewrite(scan, connection.Engine, parserMapping: true);
        var relations = Parse(connection.Engine, parserSql).Relations;
        EnsureRelationsAllowed(connection, relations);
        return relations;
    }

    private static void EnsureRelationsAllowed(
        DatabaseConnectionConfig connection,
        IReadOnlyList<string> relations)
    {
        var allowed = connection.AllowedRelations
            .Select(relation => relation.ToLowerInvariant())
            .ToHashSet(StringComparer.Ordinal);
        foreach (var relation in relations)
        {
            if (!allowed.Contains(relation))
            {
                throw Unresolved(
                    "The query references a relation that is not allowlisted or cannot be resolved.");
            }
        }

        if (relations.Count == 0)
        {
            throw Unresolved("The query must reference an allowlisted relation.");
        }
    }

    private static ParsedSql Parse(string engine, string parserSql)
    {
        if (engine == DatabaseEngines.PostgreSql)
        {
            return ParsePostgresql(parserSql);
        }

        if (engine == DatabaseEngines.SqlServer)
        {
            return ParseSqlServer(parserSql);
        }

        throw new DatabaseValidationException(
            "The database engine is not supported.",
            DatabaseErrorCodes.UnsupportedEngine);
    }

    private static ParsedSql ParsePostgresql(string parserSql)
    {
        var classified = Parser.Classify(parserSql);
        if (classified.Error is not null || classified.Value is null)
        {
            throw Invalid("The query is not valid PostgreSQL syntax.");
        }

        var statements = classified.Value;
        if (statements.Count != 1)
        {
            throw Blocked("Saved queries must be a single SELECT or WITH statement.");
        }

        var info = statements[0];
        if (info.Node is not PgSqlParser.SelectStmt
            || info.IsUtility
            || !info.IsReadOnly
            || info.HasDataModifyingCte
            || info.HasSelectInto
            || info.HasLockingClause
            || info.ExecutesInner
            || info.RunsProgram)
        {
            throw Blocked("The query contains a write, DDL or locking operation.");
        }

        var parsed = Parser.Parse(parserSql);
        if (parsed.Error is not null || parsed.Value is null)
        {
            throw Invalid("The query is not valid PostgreSQL syntax.");
        }

        if (parsed.Value.Stmts.Count != 1)
        {
            throw Blocked("Saved queries must be a single SELECT or WITH statement.");
        }

        if (parsed.Value.Descendants<SelectStmt>().Any(select =>
                QueryShape.GetOutputColumns(select).Any(column => column.IsStar)))
        {
            throw Blocked("Wildcard projections are not allowed; declare explicit columns.");
        }

        var references = parsed.Value.GetReferences();
        var relations = new List<string>();
        foreach (var table in references.Tables)
        {
            if (table.Role != PgSqlParser.TableRole.Read)
            {
                throw Blocked("The query contains a write or DDL relation reference.");
            }

            if (table.IsCte)
            {
                continue;
            }

            if (string.IsNullOrWhiteSpace(table.Schema) || string.IsNullOrWhiteSpace(table.Name))
            {
                throw Unresolved("The query relation cannot be resolved to an allowed schema.");
            }

            var relation = $"{table.Schema}.{table.Name}".ToLowerInvariant();
            if (!relations.Contains(relation, StringComparer.Ordinal))
            {
                relations.Add(relation);
            }
        }

        foreach (var function in references.Functions)
        {
            if (!string.IsNullOrEmpty(function.Schema)
                && !string.Equals(function.Schema, "pg_catalog", StringComparison.OrdinalIgnoreCase))
            {
                throw Blocked("The query calls a function that is not allowlisted.");
            }

            if (!DatabaseQueryPolicy.IsAllowedFunction(DatabaseEngines.PostgreSql, function.Name))
            {
                throw Blocked("The query calls a function that is not allowlisted.");
            }
        }

        return new ParsedSql(relations);
    }

    private static ParsedSql ParseSqlServer(string parserSql)
    {
        var parser = new TSql160Parser(initialQuotedIdentifiers: true);
        TSqlFragment? fragment;
        IList<ParseError> errors;
        using (var reader = new StringReader(parserSql))
        {
            fragment = parser.Parse(reader, out errors);
        }

        if (errors.Count > 0 || fragment is null)
        {
            throw Invalid("The query is not valid SQL Server syntax.");
        }

        if (fragment is not TSqlScript script || script.Batches.Count != 1)
        {
            throw Blocked("Saved queries must be a single SELECT or WITH statement.");
        }

        var statements = script.Batches[0].Statements;
        if (statements.Count != 1 || statements[0] is not SelectStatement select)
        {
            throw Blocked("Saved queries must be a single SELECT or WITH statement.");
        }

        if (select.Into is not null)
        {
            throw Blocked("The query contains a write or DDL operation.");
        }

        var visitor = new SqlServerNetworkSqlVisitor();
        fragment.Accept(visitor);
        if (visitor.ViolationCode is not null)
        {
            throw new DatabaseValidationException(
                "The query contains an operation or function that is not allowed.",
                visitor.ViolationCode);
        }

        var relations = new List<string>();
        foreach (var (schema, name) in visitor.Tables)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                throw Unresolved("The query relation cannot be resolved.");
            }

            if (string.IsNullOrWhiteSpace(schema))
            {
                if (visitor.CteNames.Contains(name))
                {
                    continue;
                }

                throw Unresolved("The query relation must use an explicit allowed schema.");
            }

            var relation = $"{schema}.{name}".ToLowerInvariant();
            if (!relations.Contains(relation, StringComparer.Ordinal))
            {
                relations.Add(relation);
            }
        }

        foreach (var function in visitor.Functions)
        {
            if (!DatabaseQueryPolicy.IsAllowedFunction(DatabaseEngines.SqlServer, function))
            {
                throw Blocked("The query calls a function that is not allowlisted.");
            }
        }

        return new ParsedSql(relations);
    }

    private static void ValidateCommon(
        string engine,
        string sqlText,
        IReadOnlySet<string> parameterNames,
        ScannedSql scan)
    {
        if (string.IsNullOrWhiteSpace(sqlText))
        {
            throw Invalid("sqlText is required.");
        }

        if (Encoding.UTF8.GetByteCount(sqlText) > DatabaseLimits.MaxSqlBytes)
        {
            throw Invalid("sqlText must be at most 16 KiB UTF-8.");
        }

        foreach (var token in scan.Tokens)
        {
            if (token.Kind == SqlTokenKind.Word && DatabaseQueryPolicy.IsForbiddenKeyword(token.Text))
            {
                throw Blocked("The query contains a write, DDL or side-effect keyword.");
            }
        }

        var placeholders = scan.Placeholders
            .Select(placeholder => placeholder.Name)
            .ToHashSet(StringComparer.Ordinal);
        if (!placeholders.SetEquals(parameterNames))
        {
            throw new DatabaseValidationException(
                "Placeholders must match the declared parameters.",
                DatabaseErrorCodes.ParameterInvalid);
        }

        DetectWildcards(scan.Tokens);
        _ = engine;
    }

    private static void DetectWildcards(IReadOnlyList<SqlToken> tokens)
    {
        for (var index = 0; index < tokens.Count; index++)
        {
            var token = tokens[index];
            if (token.Kind == SqlTokenKind.Word
                && string.Equals(token.Text, "SELECT", StringComparison.OrdinalIgnoreCase))
            {
                var next = index + 1;
                while (next < tokens.Count
                       && tokens[next].Kind == SqlTokenKind.Word
                       && (string.Equals(tokens[next].Text, "DISTINCT", StringComparison.OrdinalIgnoreCase)
                           || string.Equals(tokens[next].Text, "ALL", StringComparison.OrdinalIgnoreCase)))
                {
                    next++;
                }

                if (next < tokens.Count && IsSymbol(tokens[next], "*"))
                {
                    throw Blocked("SELECT * is not allowed; declare explicit columns.");
                }
            }

            if (token.Kind == SqlTokenKind.Symbol
                && token.Text == "."
                && index + 1 < tokens.Count
                && IsSymbol(tokens[index + 1], "*"))
            {
                throw Blocked("Wildcard projections are not allowed; declare explicit columns.");
            }
        }
    }

    private static ScannedSql Scan(string engine, string sqlText)
    {
        if (engine is not (DatabaseEngines.PostgreSql or DatabaseEngines.SqlServer))
        {
            throw new DatabaseValidationException(
                "The database engine is not supported.",
                DatabaseErrorCodes.UnsupportedEngine);
        }

        if (sqlText is null)
        {
            throw Invalid("sqlText is required.");
        }

        var tokens = new List<SqlToken>();
        var placeholders = new List<PlaceholderSpan>();
        var index = 0;
        while (index < sqlText.Length)
        {
            var character = sqlText[index];
            if (char.IsWhiteSpace(character))
            {
                index++;
                continue;
            }

            if (char.IsControl(character))
            {
                throw Invalid("The query contains a control character.");
            }

            if (character == '-' && index + 1 < sqlText.Length && sqlText[index + 1] == '-')
            {
                throw Blocked("SQL comments are not allowed in saved queries.");
            }

            if (character == '/' && index + 1 < sqlText.Length && sqlText[index + 1] == '*')
            {
                throw Blocked("SQL comments are not allowed in saved queries.");
            }

            if (character == '\'')
            {
                index = SkipQuoted(sqlText, index, '\'', "string literal");
                tokens.Add(new SqlToken(SqlTokenKind.String, string.Empty));
                continue;
            }

            if (character == '"')
            {
                index = SkipQuoted(sqlText, index, '"', "quoted identifier");
                tokens.Add(new SqlToken(SqlTokenKind.Word, string.Empty));
                continue;
            }

            if (character == '[' && engine == DatabaseEngines.SqlServer)
            {
                index = SkipBracketedIdentifier(sqlText, index);
                tokens.Add(new SqlToken(SqlTokenKind.Word, string.Empty));
                continue;
            }

            if (character == ':')
            {
                if (index + 1 < sqlText.Length && sqlText[index + 1] == ':')
                {
                    tokens.Add(new SqlToken(SqlTokenKind.Symbol, "::"));
                    index += 2;
                    continue;
                }

                var start = index;
                index++;
                var nameStart = index;
                while (index < sqlText.Length
                       && (char.IsAsciiLetterOrDigit(sqlText[index]) || sqlText[index] == '_'))
                {
                    index++;
                }

                if (index == nameStart)
                {
                    throw new DatabaseValidationException(
                        "A placeholder has no name.",
                        DatabaseErrorCodes.ParameterInvalid);
                }

                var name = sqlText[nameStart..index].ToLowerInvariant();
                if (!IdentifierPattern.IsMatch(name))
                {
                    throw new DatabaseValidationException(
                        "A placeholder name is not a lower-case identifier.",
                        DatabaseErrorCodes.ParameterInvalid);
                }

                placeholders.Add(new PlaceholderSpan(start, index - start, name));
                tokens.Add(new SqlToken(SqlTokenKind.Placeholder, name));
                continue;
            }

            if (char.IsAsciiLetter(character) || character == '_')
            {
                var start = index;
                while (index < sqlText.Length
                       && (char.IsAsciiLetterOrDigit(sqlText[index]) || sqlText[index] == '_'))
                {
                    index++;
                }

                tokens.Add(new SqlToken(SqlTokenKind.Word, sqlText[start..index]));
                continue;
            }

            if (char.IsAsciiDigit(character))
            {
                var start = index;
                while (index < sqlText.Length
                       && (char.IsAsciiLetterOrDigit(sqlText[index])
                           || sqlText[index] is '.' or '_'))
                {
                    index++;
                }

                tokens.Add(new SqlToken(SqlTokenKind.Number, sqlText[start..index]));
                continue;
            }

            if (character == ';')
            {
                if (sqlText[(index + 1)..].Trim().Length != 0)
                {
                    throw Blocked("Multiple statements are not allowed.");
                }

                index++;
                continue;
            }

            if (character is '$' or '@' or '?' or '#' or '`' or '\\')
            {
                throw Invalid("The query contains an unsupported character.");
            }

            tokens.Add(new SqlToken(SqlTokenKind.Symbol, character.ToString()));
            index++;
        }

        return new ScannedSql(tokens, placeholders) { Text = sqlText };
    }

    private static int SkipQuoted(string sqlText, int index, char quote, string label)
    {
        index++;
        while (index < sqlText.Length)
        {
            if (sqlText[index] == quote)
            {
                if (index + 1 < sqlText.Length && sqlText[index + 1] == quote)
                {
                    index += 2;
                    continue;
                }

                return index + 1;
            }

            if (sqlText[index] == '\0')
            {
                throw Invalid($"The {label} is invalid.");
            }

            index++;
        }

        throw Invalid($"The {label} is not closed.");
    }

    private static int SkipBracketedIdentifier(string sqlText, int index)
    {
        index++;
        while (index < sqlText.Length)
        {
            if (sqlText[index] == ']')
            {
                if (index + 1 < sqlText.Length && sqlText[index + 1] == ']')
                {
                    index += 2;
                    continue;
                }

                return index + 1;
            }

            if (sqlText[index] == '\0')
            {
                throw Invalid("A bracketed identifier is invalid.");
            }

            index++;
        }

        throw Invalid("A bracketed identifier is not closed.");
    }

    private static string Rewrite(ScannedSql scan, string engine, bool parserMapping)
    {
        if (scan.Placeholders.Count == 0)
        {
            return scan.Text;
        }

        var builder = new StringBuilder(scan.Text.Length + 16);
        var ordinals = parserMapping && engine == DatabaseEngines.PostgreSql
            ? new Dictionary<string, int>(StringComparer.Ordinal)
            : null;
        var last = 0;
        foreach (var placeholder in scan.Placeholders)
        {
            builder.Append(scan.Text, last, placeholder.Start - last);
            if (ordinals is not null)
            {
                if (!ordinals.TryGetValue(placeholder.Name, out var ordinal))
                {
                    ordinal = ordinals.Count + 1;
                    ordinals[placeholder.Name] = ordinal;
                }

                builder.Append('$').Append(ordinal.ToString(CultureInfo.InvariantCulture));
            }
            else
            {
                builder.Append('@').Append(placeholder.Name);
            }

            last = placeholder.Start + placeholder.Length;
        }

        builder.Append(scan.Text, last, scan.Text.Length - last);
        return builder.ToString();
    }

    private static bool IsSymbol(SqlToken token, string symbol) =>
        token.Kind == SqlTokenKind.Symbol && token.Text == symbol;

    private static DatabaseValidationException Invalid(string message) =>
        new(message, DatabaseErrorCodes.QueryInvalid);

    private static DatabaseValidationException Blocked(string message) =>
        new(message, DatabaseErrorCodes.QueryBlocked);

    private static DatabaseValidationException Unresolved(string message) =>
        new(message, DatabaseErrorCodes.QueryUnresolved);

    private enum SqlTokenKind
    {
        Word,
        Number,
        String,
        Symbol,
        Placeholder,
    }

    private sealed record SqlToken(SqlTokenKind Kind, string Text);

    private sealed record PlaceholderSpan(int Start, int Length, string Name);

    private sealed record ScannedSql(
        IReadOnlyList<SqlToken> Tokens,
        IReadOnlyList<PlaceholderSpan> Placeholders)
    {
        public string Text { get; init; } = string.Empty;
    }

    private sealed record ParsedSql(IReadOnlyList<string> Relations);
}
