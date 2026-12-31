using System.Data;
using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace StoryForge.Data;

/// <summary>
/// Validates an initialized SQLite module database against the current EF Core
/// model and its provider-specific schema extensions. It covers tables, columns
/// and their storage/nullability/default shape, primary and alternate keys,
/// check constraints, foreign keys and delete actions, indexes (including
/// filters, ordering, collation and extension SQL) and triggers.
/// </summary>
public static class StoryForgeSqliteSchemaValidator
{
    private static readonly Regex CreateTriggerPattern = new(
        @"^\s*CREATE\s+TRIGGER\s+(?:IF\s+NOT\s+EXISTS\s+)?([A-Za-z0-9_]+)",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex CreateIndexPattern = new(
        @"^\s*CREATE\s+(UNIQUE\s+)?INDEX\s+(?:IF\s+NOT\s+EXISTS\s+)?([A-Za-z0-9_]+)",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex IfNotExistsPattern = new(
        @"\bIF\s+NOT\s+EXISTS\s+",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static async Task<StoryForgeSchemaValidation> ValidateAsync(
        IModel model,
        SqliteConnection connection,
        IEnumerable<string>? extensionStatements,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(connection);
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            var extensionList = (extensionStatements ?? []).Where(item => !string.IsNullOrWhiteSpace(item)).ToArray();
            var expectedTables = new Dictionary<string, EntityTypeExpectations>(StringComparer.Ordinal);
            foreach (var entityType in model.GetEntityTypes())
            {
                var table = entityType.GetTableName();
                if (string.IsNullOrEmpty(table))
                {
                    continue;
                }

                if (!expectedTables.TryGetValue(table, out var expectations))
                {
                    expectations = new EntityTypeExpectations(table);
                    expectedTables[table] = expectations;
                }

                var primaryKey = entityType.FindPrimaryKey();
                if (primaryKey is not null)
                {
                    expectations.PrimaryKey = primaryKey.Properties
                        .Select(property => property.GetColumnName() ?? property.Name)
                        .ToArray();
                }
                else if (entityType.BaseType is null && primaryKey is null)
                {
                    expectations.PrimaryKey ??= [];
                }

                foreach (var property in entityType.GetProperties())
                {
                    var columnName = property.GetColumnName() ?? property.Name;
                    expectations.Columns[columnName] = new ColumnExpectation(
                        columnName,
                        property.GetColumnType(),
                        property.IsNullable,
                        property.GetDefaultValueSql());
                }

                foreach (var key in entityType.GetKeys().Where(key => !key.IsPrimaryKey()))
                {
                    expectations.AlternateKeys.Add(key.Properties
                        .Select(property => property.GetColumnName() ?? property.Name)
                        .ToArray());
                }

                foreach (var check in entityType.GetCheckConstraints())
                {
                    expectations.CheckConstraints.Add(check.Sql);
                }

                foreach (var foreignKey in entityType.GetForeignKeys())
                {
                    var principalTable = foreignKey.PrincipalEntityType.GetTableName();
                    if (string.IsNullOrEmpty(principalTable))
                    {
                        continue;
                    }

                    expectations.ForeignKeys.Add(new ForeignKeyExpectation(
                        foreignKey.Properties.Select(property => property.GetColumnName() ?? property.Name).ToArray(),
                        principalTable,
                        foreignKey.PrincipalKey.Properties.Select(property => property.GetColumnName() ?? property.Name).ToArray(),
                        ExpectedDeleteAction(foreignKey.DeleteBehavior)));
                }

                foreach (var index in entityType.GetIndexes())
                {
                    var name = index.GetDatabaseName();
                    if (string.IsNullOrEmpty(name))
                    {
                        continue;
                    }

                    expectations.Indexes.Add(new IndexExpectation(
                        name,
                        index.IsUnique,
                        index.Properties.Select(property => property.GetColumnName() ?? property.Name).ToArray(),
                        index.GetFilter(),
                        index.IsDescending?.ToArray() ?? [],
                        index.Properties.Select(property => property.GetCollation()).ToArray(),
                        null));
                }
            }

            var expectedExtensions = new ExtensionExpectations();
            foreach (var statement in extensionList)
            {
                var triggerMatch = CreateTriggerPattern.Match(statement);
                if (triggerMatch.Success)
                {
                    expectedExtensions.Triggers[triggerMatch.Groups[1].Value] = statement;
                    continue;
                }

                var indexMatch = CreateIndexPattern.Match(statement);
                if (indexMatch.Success)
                {
                    expectedExtensions.Indexes.Add(new IndexExpectation(
                        indexMatch.Groups[2].Value,
                        indexMatch.Groups[1].Success,
                        [],
                        null,
                        [],
                        [],
                        statement));
                }
            }

            var actualTables = await ReadStringsAsync(
                    connection,
                    "SELECT name FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite_%' ORDER BY name;",
                    cancellationToken)
                .ConfigureAwait(false);
            var expectedTableNames = expectedTables.Keys.OrderBy(item => item, StringComparer.Ordinal).ToArray();
            var missingTables = expectedTableNames.Except(actualTables, StringComparer.Ordinal).ToArray();
            if (missingTables.Length > 0)
            {
                // Extra tables are preserved for non-destructive validation; every
                // table owned by the module model must exist with the current shape.
                return StoryForgeSchemaValidation.Fail(
                    $"The schema table set does not match the model (missing: {string.Join(", ", missingTables)}).");
            }

            foreach (var (table, expectations) in expectedTables)
            {
                var actualColumns = await ReadTableInfoAsync(connection, table, cancellationToken).ConfigureAwait(false);
                var actualByName = actualColumns.ToDictionary(item => item.Name, StringComparer.Ordinal);
                var expectedColumnNames = expectations.Columns.Keys.ToHashSet(StringComparer.Ordinal);
                var actualColumnNames = actualByName.Keys.ToHashSet(StringComparer.Ordinal);
                if (!actualColumnNames.SetEquals(expectedColumnNames))
                {
                    var missing = expectedColumnNames.Except(actualColumnNames, StringComparer.Ordinal).ToArray();
                    var unexpected = actualColumnNames.Except(expectedColumnNames, StringComparer.Ordinal).ToArray();
                    return StoryForgeSchemaValidation.Fail(
                        $"The table columns are missing or changed: {table} (missing: {string.Join(", ", missing)}; unexpected: {string.Join(", ", unexpected)}).");
                }

                foreach (var expectedColumn in expectations.Columns.Values)
                {
                    var actualColumn = actualByName[expectedColumn.Name];
                    if (!string.Equals(
                            NormalizeType(actualColumn.StoreType),
                            NormalizeType(expectedColumn.StoreType),
                            StringComparison.Ordinal))
                    {
                        return StoryForgeSchemaValidation.Fail(
                            $"The column type is missing or changed: {table}.{expectedColumn.Name}.");
                    }

                    if ((actualColumn.NotNull != 0) == expectedColumn.IsNullable)
                    {
                        return StoryForgeSchemaValidation.Fail(
                            $"The column nullability is missing or changed: {table}.{expectedColumn.Name}.");
                    }

                    if (!string.Equals(
                            NormalizeDefault(actualColumn.DefaultValue),
                            NormalizeDefault(expectedColumn.DefaultSql),
                            StringComparison.Ordinal))
                    {
                        return StoryForgeSchemaValidation.Fail(
                            $"The column default is missing or changed: {table}.{expectedColumn.Name}.");
                    }
                }

                if (expectations.PrimaryKey is { Length: > 0 })
                {
                    var actualPrimaryKey = actualColumns
                        .Where(item => item.PrimaryKeyOrder > 0)
                        .OrderBy(item => item.PrimaryKeyOrder)
                        .Select(item => item.Name)
                        .ToArray();
                    if (!actualPrimaryKey.SequenceEqual(expectations.PrimaryKey, StringComparer.Ordinal))
                    {
                        return StoryForgeSchemaValidation.Fail(
                            $"The primary key is missing or changed: {table}.");
                    }
                }

                var tableSql = await ReadSqlAsync(connection, table, cancellationToken).ConfigureAwait(false);
                if (tableSql is null)
                {
                    return StoryForgeSchemaValidation.Fail($"A required table is missing: {table}.");
                }

                var normalizedTableSql = Normalize(tableSql);
                foreach (var checkSql in expectations.CheckConstraints)
                {
                    if (!normalizedTableSql.Contains(Normalize(checkSql), StringComparison.OrdinalIgnoreCase))
                    {
                        return StoryForgeSchemaValidation.Fail(
                            $"A required check constraint is missing or changed: {table}.");
                    }
                }

                var actualForeignKeys = await ReadForeignKeysAsync(connection, table, cancellationToken).ConfigureAwait(false);
                foreach (var foreignKey in expectations.ForeignKeys)
                {
                    var matches = actualForeignKeys.Any(actual =>
                        string.Equals(actual.PrincipalTable, foreignKey.PrincipalTable, StringComparison.Ordinal)
                        && actual.FromColumns.SequenceEqual(foreignKey.FromColumns, StringComparer.Ordinal)
                        && actual.ToColumns.SequenceEqual(foreignKey.ToColumns, StringComparer.Ordinal)
                        && string.Equals(
                            actual.OnDelete.Trim(),
                            foreignKey.OnDelete,
                            StringComparison.OrdinalIgnoreCase));
                    if (!matches)
                    {
                        return StoryForgeSchemaValidation.Fail(
                            $"A required foreign key is missing or changed on table {table}.");
                    }
                }

                var actualIndexes = await ReadIndexesAsync(connection, table, cancellationToken).ConfigureAwait(false);
                foreach (var alternateKey in expectations.AlternateKeys)
                {
                    var hasUniqueIndex = actualIndexes.Any(index =>
                        index.IsUnique
                        && index.Columns.SequenceEqual(alternateKey, StringComparer.Ordinal));
                    if (!hasUniqueIndex)
                    {
                        return StoryForgeSchemaValidation.Fail(
                            $"A required unique key is missing or changed: {table}.");
                    }
                }

                foreach (var expectedIndex in expectations.Indexes)
                {
                    var actual = actualIndexes.SingleOrDefault(index =>
                        string.Equals(index.Name, expectedIndex.Name, StringComparison.Ordinal));
                    if (actual is null || actual.IsUnique != expectedIndex.IsUnique)
                    {
                        return StoryForgeSchemaValidation.Fail(
                            $"A required index is missing or changed: {expectedIndex.Name}.");
                    }

                    if (expectedIndex.Columns.Length > 0
                        && !actual.Columns.SequenceEqual(expectedIndex.Columns, StringComparer.Ordinal))
                    {
                        return StoryForgeSchemaValidation.Fail(
                            $"A required index is missing or changed: {expectedIndex.Name}.");
                    }

                    if (!IndexDefinitionMatches(expectedIndex, actual.Sql))
                    {
                        return StoryForgeSchemaValidation.Fail(
                            $"A required index is missing or changed: {expectedIndex.Name}.");
                    }
                }
            }

            var actualIndexesAll = await ReadSchemaObjectsAsync(connection, "index", cancellationToken).ConfigureAwait(false);
            var actualIndexNames = actualIndexesAll
                .Select(item => item.Name)
                .Where(name => !name.StartsWith("sqlite_", StringComparison.Ordinal))
                .OrderBy(name => name, StringComparer.Ordinal)
                .ToArray();
            var expectedIndexNames = new Dictionary<string, IndexExpectation>(StringComparer.Ordinal);
            foreach (var expectations in expectedTables.Values)
            {
                foreach (var index in expectations.Indexes)
                {
                    expectedIndexNames[index.Name] = index;
                }
            }

            foreach (var index in expectedExtensions.Indexes)
            {
                expectedIndexNames[index.Name] = index;
            }

            var missingIndexes = expectedIndexNames.Keys
                .Except(actualIndexNames, StringComparer.Ordinal)
                .OrderBy(name => name, StringComparer.Ordinal)
                .ToArray();
            var modelTableNames = expectedTables.Keys.ToHashSet(StringComparer.Ordinal);
            var unexpectedIndexes = actualIndexesAll
                .Where(item => !item.Name.StartsWith("sqlite_", StringComparison.Ordinal))
                .Where(item => !expectedIndexNames.ContainsKey(item.Name))
                .Where(item => modelTableNames.Contains(item.Table) || expectedTables.ContainsKey(item.Table))
                .Select(item => item.Name)
                .OrderBy(name => name, StringComparer.Ordinal)
                .ToArray();
            if (missingIndexes.Length > 0 || unexpectedIndexes.Length > 0)
            {
                return StoryForgeSchemaValidation.Fail(
                    $"The schema index set does not match the model (missing: {string.Join(", ", missingIndexes)}; unexpected: {string.Join(", ", unexpectedIndexes)}).");
            }

            foreach (var extensionIndex in expectedExtensions.Indexes)
            {
                var actualSql = await ReadIndexSqlAsync(connection, extensionIndex.Name, cancellationToken)
                    .ConfigureAwait(false);
                if (actualSql is null
                    || !string.Equals(
                        NormalizeIndexSql(actualSql),
                        NormalizeIndexSql(extensionIndex.Sql!),
                        StringComparison.OrdinalIgnoreCase))
                {
                    return StoryForgeSchemaValidation.Fail(
                        $"A required index is missing or changed: {extensionIndex.Name}.");
                }
            }

            var actualTriggersAll = await ReadSchemaObjectsAsync(connection, "trigger", cancellationToken).ConfigureAwait(false);
            var actualTriggers = actualTriggersAll
                .Select(item => item.Name)
                .OrderBy(name => name, StringComparer.Ordinal)
                .ToArray();
            var expectedTriggers = expectedExtensions.Triggers.Keys
                .OrderBy(item => item, StringComparer.Ordinal)
                .ToArray();
            var missingTriggers = expectedTriggers
                .Except(actualTriggers, StringComparer.Ordinal)
                .ToArray();
            var unexpectedTriggers = actualTriggersAll
                .Where(item => !expectedExtensions.Triggers.ContainsKey(item.Name))
                .Where(item => modelTableNames.Contains(item.Table))
                .Select(item => item.Name)
                .OrderBy(name => name, StringComparer.Ordinal)
                .ToArray();
            if (missingTriggers.Length > 0 || unexpectedTriggers.Length > 0)
            {
                return StoryForgeSchemaValidation.Fail(
                    $"The schema trigger set does not match the model (missing: {string.Join(", ", missingTriggers)}; unexpected: {string.Join(", ", unexpectedTriggers)}).");
            }

            foreach (var (triggerName, expectedSql) in expectedExtensions.Triggers)
            {
                var actualSql = await ReadTriggerSqlAsync(connection, triggerName, cancellationToken)
                    .ConfigureAwait(false);
                if (actualSql is null
                    || !string.Equals(
                        Normalize(actualSql).TrimEnd(';'),
                        Normalize(expectedSql).TrimEnd(';'),
                        StringComparison.OrdinalIgnoreCase))
                {
                    return StoryForgeSchemaValidation.Fail(
                        $"A required trigger definition is missing or changed: {triggerName}.");
                }
            }

            return StoryForgeSchemaValidation.Pass();
        }
        catch (SqliteException)
        {
            return StoryForgeSchemaValidation.Fail("The database schema could not be read.");
        }
    }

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

    private static async Task<List<string>> ReadStringsAsync(
        SqliteConnection connection,
        string sql,
        CancellationToken cancellationToken)
    {
        var result = new List<string>();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            result.Add(reader.GetString(0));
        }

        return result;
    }

    private static async Task<List<(string Name, string Table)>> ReadSchemaObjectsAsync(
        SqliteConnection connection,
        string type,
        CancellationToken cancellationToken)
    {
        var result = new List<(string Name, string Table)>();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT name, tbl_name FROM sqlite_master WHERE type = $type ORDER BY name;";
        command.Parameters.AddWithValue("$type", type);
        using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            result.Add((reader.GetString(0), reader.GetString(1)));
        }

        return result;
    }

    private static async Task<List<TableColumn>> ReadTableInfoAsync(
        SqliteConnection connection,
        string table,
        CancellationToken cancellationToken)
    {
        var result = new List<TableColumn>();
        using var command = connection.CreateCommand();
        command.CommandText = $"PRAGMA table_info(\"{table.Replace("\"", "\"\"", StringComparison.Ordinal)}\");";
        using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            result.Add(new TableColumn(
                reader.GetString(1),
                reader.IsDBNull(2) ? string.Empty : reader.GetString(2),
                Convert.ToInt32(reader.GetValue(3), CultureInfo.InvariantCulture),
                Convert.ToInt32(reader.GetValue(5), CultureInfo.InvariantCulture),
                reader.IsDBNull(4) ? null : reader.GetString(4)));
        }

        return result;
    }

    private static async Task<string?> ReadSqlAsync(
        SqliteConnection connection,
        string table,
        CancellationToken cancellationToken)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT sql FROM sqlite_master WHERE type = 'table' AND name = $name;";
        command.Parameters.AddWithValue("$name", table);
        return (await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))?.ToString();
    }

    private static async Task<string?> ReadTriggerSqlAsync(
        SqliteConnection connection,
        string trigger,
        CancellationToken cancellationToken)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT sql FROM sqlite_master WHERE type = 'trigger' AND name = $name;";
        command.Parameters.AddWithValue("$name", trigger);
        return (await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))?.ToString();
    }

    private static async Task<string?> ReadIndexSqlAsync(
        SqliteConnection connection,
        string index,
        CancellationToken cancellationToken)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT sql FROM sqlite_master WHERE type = 'index' AND name = $name;";
        command.Parameters.AddWithValue("$name", index);
        return (await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))?.ToString();
    }

    private static async Task<List<ForeignKeyRow>> ReadForeignKeysAsync(
        SqliteConnection connection,
        string table,
        CancellationToken cancellationToken)
    {
        var rows = new List<(int Id, int Seq, string PrincipalTable, string From, string? To, string OnDelete)>();
        using (var command = connection.CreateCommand())
        {
            command.CommandText = $"PRAGMA foreign_key_list(\"{table.Replace("\"", "\"\"", StringComparison.Ordinal)}\");";
            using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                rows.Add((
                    Convert.ToInt32(reader.GetValue(0), CultureInfo.InvariantCulture),
                    Convert.ToInt32(reader.GetValue(1), CultureInfo.InvariantCulture),
                    reader.GetString(2),
                    reader.GetString(3),
                    reader.IsDBNull(4) ? null : reader.GetString(4),
                    reader.GetString(6)));
            }
        }

        var result = new List<ForeignKeyRow>();
        foreach (var group in rows.GroupBy(row => row.Id))
        {
            var ordered = group.OrderBy(row => row.Seq).ToArray();
            var toColumns = ordered.Select(row => row.To ?? row.From).ToArray();
            result.Add(new ForeignKeyRow(
                ordered[0].PrincipalTable,
                ordered.Select(row => row.From).ToArray(),
                toColumns,
                ordered[0].OnDelete));
        }

        return result;
    }

    private static async Task<List<IndexRow>> ReadIndexesAsync(
        SqliteConnection connection,
        string table,
        CancellationToken cancellationToken)
    {
        var indexes = new List<(string Name, bool Unique)>();
        using (var command = connection.CreateCommand())
        {
            command.CommandText = $"PRAGMA index_list(\"{table.Replace("\"", "\"\"", StringComparison.Ordinal)}\");";
            using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                var name = reader.GetString(1);
                indexes.Add((name, Convert.ToInt64(reader.GetValue(2), CultureInfo.InvariantCulture) != 0));
            }
        }

        var result = new List<IndexRow>();
        foreach (var (name, unique) in indexes)
        {
            var columns = new List<string>();
            using (var command = connection.CreateCommand())
            {
                command.CommandText = $"PRAGMA index_info(\"{name.Replace("\"", "\"\"", StringComparison.Ordinal)}\");";
                using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    columns.Add(reader.IsDBNull(2) ? string.Empty : reader.GetString(2));
                }
            }

            var sql = await ReadIndexSqlAsync(connection, name, cancellationToken).ConfigureAwait(false);
            result.Add(new IndexRow(name, unique, columns.ToArray(), sql));
        }

        return result;
    }

    private sealed class EntityTypeExpectations
    {
        public EntityTypeExpectations(string table)
        {
            Table = table;
        }

        public string Table { get; }
        public Dictionary<string, ColumnExpectation> Columns { get; } = new(StringComparer.Ordinal);
        public string[]? PrimaryKey { get; set; }
        public List<string[]> AlternateKeys { get; } = [];
        public List<string> CheckConstraints { get; } = [];
        public List<ForeignKeyExpectation> ForeignKeys { get; } = [];
        public List<IndexExpectation> Indexes { get; } = [];
    }

    private sealed record ColumnExpectation(
        string Name,
        string StoreType,
        bool IsNullable,
        string? DefaultSql);

    private sealed record TableColumn(
        string Name,
        string StoreType,
        int NotNull,
        int PrimaryKeyOrder,
        string? DefaultValue);

    private sealed record ForeignKeyExpectation(
        string[] FromColumns,
        string PrincipalTable,
        string[] ToColumns,
        string OnDelete);

    private sealed record ForeignKeyRow(
        string PrincipalTable,
        string[] FromColumns,
        string[] ToColumns,
        string OnDelete);

    private sealed record IndexExpectation(
        string Name,
        bool IsUnique,
        string[] Columns,
        string? Filter,
        bool[] Descending,
        string?[] Collations,
        string? Sql);

    private sealed record IndexRow(
        string Name,
        bool IsUnique,
        string[] Columns,
        string? Sql);

    private sealed class ExtensionExpectations
    {
        public Dictionary<string, string> Triggers { get; } = new(StringComparer.Ordinal);
        public List<IndexExpectation> Indexes { get; } = [];
    }
}
