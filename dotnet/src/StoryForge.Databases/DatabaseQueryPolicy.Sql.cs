using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace StoryForge.Databases;

public static partial class DatabaseQueryPolicy
{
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
}
