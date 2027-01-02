using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;

namespace CronusFlow.Data;

public static partial class CronusFlowSqliteSchemaValidator
{
    private static string ExpectedDeleteAction(DeleteBehavior behavior) => behavior switch
    {
        DeleteBehavior.Cascade => "CASCADE",
        DeleteBehavior.SetNull => "SET NULL",
        DeleteBehavior.Restrict => "RESTRICT",
        _ => "NO ACTION",
    };

    private static bool IndexDefinitionMatches(IndexExpectation expected, string? actualSql)
    {
        if (string.IsNullOrWhiteSpace(actualSql))
        {
            return expected.Filter is null
                && expected.Descending.All(item => !item)
                && expected.Collations.All(item => item is null);
        }

        var normalized = Normalize(actualSql);
        var actualFilter = ExtractIndexFilter(normalized);
        if (!string.Equals(
                NormalizeFilter(expected.Filter),
                actualFilter,
                StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var terms = ExtractIndexTerms(normalized);
        if (terms is null || terms.Count != expected.Columns.Length)
        {
            return false;
        }

        for (var index = 0; index < terms.Count; index++)
        {
            var expectedDescending = index < expected.Descending.Length && expected.Descending[index];
            var actualDescending = Regex.IsMatch(terms[index], @"\sDESC\s*$", RegexOptions.IgnoreCase);
            if (expectedDescending != actualDescending)
            {
                return false;
            }

            var expectedCollation = index < expected.Collations.Length ? expected.Collations[index] : null;
            var actualCollation = Regex.Match(
                terms[index],
                @"\bCOLLATE\s+([A-Za-z0-9_]+)",
                RegexOptions.IgnoreCase);
            if (expectedCollation is null)
            {
                if (actualCollation.Success)
                {
                    return false;
                }
            }
            else if (!actualCollation.Success
                     || !string.Equals(
                         actualCollation.Groups[1].Value,
                         expectedCollation,
                         StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return true;
    }

    private static string? ExtractIndexFilter(string normalizedSql)
    {
        var where = Regex.Match(normalizedSql, @"\sWHERE\s(.+)$", RegexOptions.IgnoreCase);
        return where.Success ? NormalizeFilter(where.Groups[1].Value) : null;
    }

    private static List<string>? ExtractIndexTerms(string normalizedSql)
    {
        var on = Regex.Match(normalizedSql, @"\bON\s+[A-Za-z0-9_]+\s*\(", RegexOptions.IgnoreCase);
        if (!on.Success)
        {
            return null;
        }

        var start = on.Index + on.Length;
        var depth = 1;
        var end = -1;
        for (var position = start; position < normalizedSql.Length; position++)
        {
            var character = normalizedSql[position];
            if (character == '(')
            {
                depth++;
            }
            else if (character == ')')
            {
                depth--;
                if (depth == 0)
                {
                    end = position;
                    break;
                }
            }
        }

        if (end < 0)
        {
            return null;
        }

        var terms = new List<string>();
        var current = new System.Text.StringBuilder();
        depth = 0;
        for (var position = start; position < end; position++)
        {
            var character = normalizedSql[position];
            if (character == '(')
            {
                depth++;
            }
            else if (character == ')')
            {
                depth--;
            }

            if (character == ',' && depth == 0)
            {
                terms.Add(current.ToString().Trim());
                current.Clear();
                continue;
            }

            current.Append(character);
        }

        if (current.Length > 0)
        {
            terms.Add(current.ToString().Trim());
        }

        return terms;
    }

    private static string? NormalizeFilter(string? filter)
    {
        if (string.IsNullOrWhiteSpace(filter))
        {
            return null;
        }

        var normalized = Normalize(filter);
        while (normalized.Length > 1 && normalized[0] == '(' && normalized[^1] == ')')
        {
            var depth = 0;
            var wraps = true;
            for (var position = 0; position < normalized.Length; position++)
            {
                if (normalized[position] == '(')
                {
                    depth++;
                }
                else if (normalized[position] == ')')
                {
                    depth--;
                    if (depth == 0 && position < normalized.Length - 1)
                    {
                        wraps = false;
                        break;
                    }
                }
            }

            if (!wraps)
            {
                break;
            }

            normalized = normalized[1..^1].Trim();
        }

        return normalized;
    }

    private static string Normalize(string sql) =>
        Regex.Replace(sql.Replace("\"", string.Empty, StringComparison.Ordinal)
                .Replace("`", string.Empty, StringComparison.Ordinal),
            @"\s+",
            " ").Trim();

    private static string NormalizeIndexSql(string sql) =>
        Normalize(IfNotExistsPattern.Replace(sql, string.Empty)).TrimEnd(';');

    private static string NormalizeType(string type) =>
        Regex.Replace(type.Trim(), @"\s+", string.Empty).ToUpperInvariant();

    private static string? NormalizeDefault(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var normalized = Regex.Replace(value.Trim(), @"\s+", " ");
        while (normalized.Length > 1 && normalized[0] == '(' && normalized[^1] == ')')
        {
            normalized = normalized[1..^1].Trim();
        }

        return normalized;
    }
}
