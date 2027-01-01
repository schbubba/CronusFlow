using System.Text;

namespace CronusFlow.RawStore.SqlServer;

/// <summary>
/// Canonicalizes the small SQL predicate/expression subset used by catalogue
/// defaults, check constraints and filtered-index predicates. It parses AND/OR
/// precedence and parentheses into a stable tree, so expressions with the same
/// tokens but different grouping do not compare equal. Identifiers, brackets
/// and SQL Server's IN-to-OR rewrite are normalized without losing grouping.
/// </summary>
internal static class RawStoreSqlExpression
{
    public static string Normalize(string expression)
    {
        var parser = new Parser(Tokenize(expression), expression);
        var normalized = parser.ParseOr();
        if (!parser.AtEnd)
        {
            throw new InvalidOperationException(
                $"Unexpected token '{parser.CurrentValue}' in SQL expression '{expression}'.");
        }

        return normalized;
    }

    private readonly record struct Token(string Kind, string Value);

    private static List<Token> Tokenize(string expression)
    {
        var tokens = new List<Token>();
        var index = 0;
        while (index < expression.Length)
        {
            var character = expression[index];
            if (char.IsWhiteSpace(character))
            {
                index++;
                continue;
            }

            if (character == '[')
            {
                var end = expression.IndexOf(']', index + 1);
                if (end < 0)
                {
                    throw new InvalidOperationException($"Unterminated bracket identifier in SQL expression '{expression}'.");
                }

                tokens.Add(new Token("Identifier", expression[(index + 1)..end].ToLowerInvariant()));
                index = end + 1;
                continue;
            }

            if ((character is 'N' or 'n') && index + 1 < expression.Length && expression[index + 1] == '\'')
            {
                var (literal, next) = ReadString(expression, index + 1);
                tokens.Add(new Token("Literal", "n" + literal));
                index = next;
                continue;
            }

            if (character == '\'')
            {
                var (literal, next) = ReadString(expression, index);
                tokens.Add(new Token("Literal", literal));
                index = next;
                continue;
            }

            if (char.IsDigit(character))
            {
                var start = index;
                while (index < expression.Length && char.IsDigit(expression[index]))
                {
                    index++;
                }

                tokens.Add(new Token("Number", expression[start..index]));
                continue;
            }

            if (char.IsLetter(character) || character == '_')
            {
                var start = index;
                while (index < expression.Length
                    && (char.IsLetterOrDigit(expression[index]) || expression[index] == '_'))
                {
                    index++;
                }

                tokens.Add(new Token("Identifier", expression[start..index].ToLowerInvariant()));
                continue;
            }

            if (character == '<' && index + 1 < expression.Length && expression[index + 1] == '>')
            {
                tokens.Add(new Token("Operator", "<>"));
                index += 2;
                continue;
            }

            if ((character == '<' || character == '>' || character == '!')
                && index + 1 < expression.Length
                && expression[index + 1] == '=')
            {
                tokens.Add(new Token(
                    "Operator",
                    character == '!' ? "<>" : expression[index..(index + 2)]));
                index += 2;
                continue;
            }

            if (character is '=' or '<' or '>' or '+' or '-' or '*' or '/')
            {
                tokens.Add(new Token("Operator", character.ToString()));
                index++;
                continue;
            }

            if (character is '(' or ')' or ',')
            {
                tokens.Add(new Token("Punctuation", character.ToString()));
                index++;
                continue;
            }

            throw new InvalidOperationException(
                $"Unsupported character '{character}' in SQL expression '{expression}'.");
        }

        return tokens;
    }

    private static (string Literal, int Next) ReadString(string expression, int start)
    {
        var builder = new StringBuilder();
        builder.Append('\'');
        var index = start + 1;
        while (index < expression.Length)
        {
            var character = expression[index];
            builder.Append(character);
            if (character == '\'')
            {
                if (index + 1 < expression.Length && expression[index + 1] == '\'')
                {
                    builder.Append('\'');
                    index += 2;
                    continue;
                }

                return (builder.ToString(), index + 1);
            }

            index++;
        }

        throw new InvalidOperationException($"Unterminated string literal in SQL expression '{expression}'.");
    }

    private sealed class Parser(List<Token> tokens, string expression)
    {
        private int _position;

        public bool AtEnd => _position >= tokens.Count;

        private Token Current => tokens[_position];

        public string CurrentValue => AtEnd ? "<end>" : Current.Value;

        public string ParseOr()
        {
            var terms = new List<string> { ParseAnd() };
            while (IsKeyword("or"))
            {
                _position++;
                terms.Add(ParseAnd());
            }

            return Combine("OR", terms);
        }

        private string ParseAnd()
        {
            var terms = new List<string> { ParseNot() };
            while (IsKeyword("and"))
            {
                _position++;
                terms.Add(ParseNot());
            }

            return Combine("AND", terms);
        }

        private string ParseNot()
        {
            if (IsKeyword("not"))
            {
                _position++;
                return $"NOT({ParseNot()})";
            }

            return ParsePrimary();
        }

        private string ParsePrimary()
        {
            if (PeekPunctuation("("))
            {
                _position++;
                var inner = ParseOr();
                ExpectPunctuation(")");
                return inner;
            }

            return ParsePredicate();
        }

        private string ParsePredicate()
        {
            var left = ParseOperand();
            if (AtEnd || PeekPunctuation(")") || PeekPunctuation(","))
            {
                return left;
            }

            if (!AtEnd && Current.Kind == "Operator")
            {
                var operation = Current.Value;
                _position++;
                var right = ParseOperand();
                return $"cmp({operation},{left},{right})";
            }

            if (IsKeyword("is"))
            {
                _position++;
                var negated = false;
                if (IsKeyword("not"))
                {
                    negated = true;
                    _position++;
                }

                ExpectKeyword("null");
                return (negated ? "isnotnull(" : "isnull(") + left + ")";
            }

            if (IsKeyword("in"))
            {
                _position++;
                ExpectPunctuation("(");
                var comparisons = new List<string>();
                while (true)
                {
                    var value = ParseOperand();
                    comparisons.Add($"cmp(=,{left},{value})");
                    if (PeekPunctuation(","))
                    {
                        _position++;
                        continue;
                    }

                    break;
                }

                ExpectPunctuation(")");
                return Combine("OR", comparisons);
            }

            return left;
        }

        private string ParseOperand()
        {
            if (AtEnd)
            {
                throw new InvalidOperationException($"Unexpected end of SQL expression '{expression}'.");
            }

            if (PeekPunctuation("("))
            {
                _position++;
                var inner = ParseOperand();
                ExpectPunctuation(")");
                return inner;
            }

            var token = tokens[_position];
            _position++;
            if (token.Kind == "Identifier")
            {
                if (PeekPunctuation("("))
                {
                    _position++;
                    var arguments = new List<string>();
                    if (!PeekPunctuation(")"))
                    {
                        while (true)
                        {
                            arguments.Add(ParseOperand());
                            if (PeekPunctuation(","))
                            {
                                _position++;
                                continue;
                            }

                            break;
                        }
                    }

                    ExpectPunctuation(")");
                    return $"{token.Value}({string.Join(",", arguments)})";
                }

                return token.Value;
            }

            if (token.Kind is "Literal" or "Number")
            {
                return token.Value;
            }

            throw new InvalidOperationException(
                $"Unexpected token '{token.Value}' in SQL expression '{expression}'.");
        }

        private string Combine(string operation, List<string> terms)
        {
            var flattened = new List<string>();
            foreach (var term in terms)
            {
                AddFlattened(flattened, term, operation);
            }

            if (flattened.Count == 1)
            {
                return flattened[0];
            }

            flattened.Sort(StringComparer.Ordinal);
            return $"{operation}({string.Join(",", flattened)})";
        }

        private static void AddFlattened(List<string> target, string term, string operation)
        {
            var prefix = operation + "(";
            if (!term.StartsWith(prefix, StringComparison.Ordinal) || !term.EndsWith(")", StringComparison.Ordinal))
            {
                target.Add(term);
                return;
            }

            foreach (var part in SplitTopLevel(term[prefix.Length..^1]))
            {
                target.Add(part);
            }
        }

        private static IEnumerable<string> SplitTopLevel(string text)
        {
            var parts = new List<string>();
            var start = 0;
            var depth = 0;
            var inQuote = false;
            for (var index = 0; index < text.Length; index++)
            {
                var character = text[index];
                if (character == '\'')
                {
                    if (inQuote && index + 1 < text.Length && text[index + 1] == '\'')
                    {
                        index++;
                        continue;
                    }

                    inQuote = !inQuote;
                    continue;
                }

                if (inQuote)
                {
                    continue;
                }

                if (character == '(')
                {
                    depth++;
                }
                else if (character == ')')
                {
                    depth--;
                }
                else if (character == ',' && depth == 0)
                {
                    parts.Add(text[start..index]);
                    start = index + 1;
                }
            }

            parts.Add(text[start..]);
            return parts;
        }

        private bool IsKeyword(string keyword) =>
            !AtEnd
            && tokens[_position].Kind == "Identifier"
            && string.Equals(tokens[_position].Value, keyword, StringComparison.Ordinal);

        private bool PeekPunctuation(string punctuation) =>
            !AtEnd
            && tokens[_position].Kind == "Punctuation"
            && string.Equals(tokens[_position].Value, punctuation, StringComparison.Ordinal);

        private void ExpectPunctuation(string punctuation)
        {
            if (!PeekPunctuation(punctuation))
            {
                throw new InvalidOperationException(
                    $"Expected '{punctuation}' but found '{CurrentValue}' in SQL expression '{expression}'.");
            }

            _position++;
        }

        private void ExpectKeyword(string keyword)
        {
            if (!IsKeyword(keyword))
            {
                throw new InvalidOperationException(
                    $"Expected '{keyword}' but found '{CurrentValue}' in SQL expression '{expression}'.");
            }

            _position++;
        }
    }
}
