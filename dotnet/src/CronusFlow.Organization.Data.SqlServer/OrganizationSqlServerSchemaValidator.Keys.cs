using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using CronusFlow.Data;

namespace CronusFlow.Organization.Data.SqlServer;

internal static partial class OrganizationSqlServerSchemaValidator
{
    private static async Task<CronusFlowSchemaValidation?> ValidateKeysAndIndexesAsync(
        SqlConnection connection,
        SqlTransaction? transaction,
        IModel model,
        CancellationToken cancellationToken)
    {
        var actual = new List<ActualIndex>();
        var rows = new List<(string Table, string Name, bool IsUnique, bool HasFilter, string? Filter, bool IsPrimaryKey, bool IsUniqueConstraint, bool IsDisabled, string Column, int KeyOrdinal, bool IsIncluded, bool IsDescending)>();
        await using (var command = CreateCommand(
            connection,
            transaction,
            """
                SELECT t.name, i.name, i.is_unique, i.has_filter, i.filter_definition,
                       i.is_primary_key, i.is_unique_constraint, i.is_disabled,
                       c.name, ic.key_ordinal, ic.is_included_column, ic.is_descending_key
                FROM sys.tables AS t
                JOIN sys.schemas AS s ON s.schema_id = t.schema_id
                JOIN sys.indexes AS i ON i.object_id = t.object_id
                JOIN sys.index_columns AS ic
                    ON ic.object_id = i.object_id AND ic.index_id = i.index_id
                JOIN sys.columns AS c
                    ON c.object_id = ic.object_id AND c.column_id = ic.column_id
                WHERE s.name = @schema AND t.is_ms_shipped = 0 AND i.name IS NOT NULL AND i.type > 0;
                """,
            ("@schema", SchemaName)))
        {
            await using var reader = await command.ExecuteReaderAsync(cancellationToken)
                .ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                rows.Add((
                    reader.GetString(0),
                    reader.GetString(1),
                    reader.GetBoolean(2),
                    reader.GetBoolean(3),
                    reader.IsDBNull(4) ? null : reader.GetString(4),
                    reader.GetBoolean(5),
                    reader.GetBoolean(6),
                    reader.GetBoolean(7),
                    reader.GetString(8),
                    Convert.ToInt32(reader.GetValue(9), System.Globalization.CultureInfo.InvariantCulture),
                    reader.GetBoolean(10),
                    reader.GetBoolean(11)));
            }
        }

        foreach (var group in rows.GroupBy(row => (row.Table, row.Name)))
        {
            var first = group.First();
            var keyRows = group.Where(row => !row.IsIncluded)
                .OrderBy(row => row.KeyOrdinal)
                .ToArray();
            var includedColumns = group.Where(row => row.IsIncluded)
                .Select(row => row.Column)
                .OrderBy(name => name, StringComparer.Ordinal)
                .ToArray();
            actual.Add(new ActualIndex(
                first.Table,
                first.Name,
                first.IsUnique,
                first.HasFilter,
                first.IsPrimaryKey,
                first.IsUniqueConstraint,
                first.IsDisabled,
                first.Filter,
                keyRows.Select(row => row.Column).ToArray(),
                keyRows.Select(row => row.IsDescending).ToArray(),
                includedColumns));
        }

        var used = new HashSet<(string Table, string Name)>();
        foreach (var entityType in model.GetEntityTypes())
        {
            var table = entityType.GetTableName();
            if (table is null)
            {
                continue;
            }

            var primaryKey = entityType.FindPrimaryKey();
            if (primaryKey is not null)
            {
                var expectedColumns = primaryKey.Properties
                    .Select(property => property.GetColumnName())
                    .ToArray();
                var expectedName = primaryKey.GetName();
                var actualPrimary = actual.SingleOrDefault(index =>
                    index.Table == table && index.IsPrimaryKey);
                if (actualPrimary is null
                    || !actualPrimary.Columns.SequenceEqual(expectedColumns, StringComparer.Ordinal)
                    || !actualPrimary.IsUnique
                    || actualPrimary.HasFilter
                    || actualPrimary.IsDisabled
                    || actualPrimary.Descending.Any(descending => descending)
                    || actualPrimary.IncludedColumns.Length > 0
                    || (expectedName is not null
                        && !string.Equals(actualPrimary.Name, expectedName, StringComparison.Ordinal)))
                {
                    return CronusFlowSchemaValidation.Fail(
                        $"The primary key is missing or changed: {table}.");
                }

                used.Add((actualPrimary.Table, actualPrimary.Name));
            }

            foreach (var key in entityType.GetKeys())
            {
                if (key == primaryKey)
                {
                    continue;
                }

                var expectedColumns = key.Properties
                    .Select(property => property.GetColumnName())
                    .ToArray();
                var expectedName = key.GetName();
                var match = actual.Where(index =>
                        index.Table == table
                        && index.IsUnique
                        && index.IsUniqueConstraint
                        && !index.IsDisabled
                        && !index.IsPrimaryKey
                        && !index.HasFilter
                        && !index.Descending.Any(descending => descending)
                        && index.IncludedColumns.Length == 0
                        && index.Columns.SequenceEqual(expectedColumns, StringComparer.Ordinal)
                        && (expectedName is null
                            || string.Equals(index.Name, expectedName, StringComparison.Ordinal)))
                    .ToArray();
                if (match.Length != 1)
                {
                    return CronusFlowSchemaValidation.Fail(
                        $"A required unique key is missing or changed: {table} ({string.Join(", ", expectedColumns)}).");
                }

                used.Add((match[0].Table, match[0].Name));
            }

            foreach (var index in entityType.GetIndexes())
            {
                var expectedColumns = index.Properties
                    .Select(property => property.GetColumnName())
                    .ToArray();
                var name = index.GetDatabaseName();
                var expectedFilter = index.GetFilter();
                var expectedDescending = new bool[expectedColumns.Length];
                var expectedIncluded = Array.Empty<string>();
                ActualIndex? match;
                if (name is not null)
                {
                    match = actual.SingleOrDefault(item =>
                        item.Table == table && string.Equals(item.Name, name, StringComparison.Ordinal));
                }
                else
                {
                    match = actual.FirstOrDefault(item =>
                        item.Table == table
                        && !used.Contains((item.Table, item.Name))
                        && !item.IsPrimaryKey
                        && item.IsUnique == index.IsUnique
                        && item.Columns.SequenceEqual(expectedColumns, StringComparer.Ordinal)
                        && ((expectedFilter is null && !item.HasFilter)
                            || (expectedFilter is not null && item.HasFilter)));
                }

                if (match is null
                    || match.IsDisabled
                    || match.IsUnique != index.IsUnique
                    || match.Columns.Length != expectedColumns.Length
                    || !match.Columns.SequenceEqual(expectedColumns, StringComparer.Ordinal)
                    || match.Descending.Length != expectedDescending.Length
                    || !match.Descending.SequenceEqual(expectedDescending)
                    || match.IncludedColumns.Length != expectedIncluded.Length
                    || !match.IncludedColumns.SequenceEqual(expectedIncluded, StringComparer.Ordinal)
                    || (expectedFilter is null) != !match.HasFilter
                    || (expectedFilter is not null
                        && !FilterEquals(match.Filter, expectedFilter)))
                {
                    return CronusFlowSchemaValidation.Fail(
                        $"A required index is missing or changed: {table}.{name ?? string.Join(", ", expectedColumns)}.");
                }

                used.Add((match.Table, match.Name));
            }
        }

        var unexpected = actual
            .Where(index => !used.Contains((index.Table, index.Name)))
            .Select(index => $"{index.Table}.{index.Name}")
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();
        if (unexpected.Length > 0)
        {
            return CronusFlowSchemaValidation.Fail(
                $"The schema index set does not match the model (unexpected: {string.Join(", ", unexpected)}).");
        }

        return null;
    }

    private static async Task<CronusFlowSchemaValidation?> ValidateKeyWidthsAsync(
        SqlConnection connection,
        SqlTransaction? transaction,
        CancellationToken cancellationToken)
    {
        await using var command = CreateCommand(
            connection,
            transaction,
            """
                SELECT t.name, i.name, i.type,
                       SUM(CASE WHEN ic.is_included_column = 0 THEN CONVERT(bigint, c.max_length) ELSE 0 END),
                       SUM(CASE WHEN ic.is_included_column = 0 AND c.max_length <= 0 THEN 1 ELSE 0 END)
                FROM sys.tables AS t
                JOIN sys.schemas AS s ON s.schema_id = t.schema_id
                JOIN sys.indexes AS i ON i.object_id = t.object_id
                JOIN sys.index_columns AS ic
                    ON ic.object_id = i.object_id AND ic.index_id = i.index_id
                JOIN sys.columns AS c
                    ON c.object_id = ic.object_id AND c.column_id = ic.column_id
                WHERE s.name = @schema
                  AND t.is_ms_shipped = 0
                  AND i.name IS NOT NULL
                  AND i.type IN (1, 2)
                GROUP BY t.name, i.name, i.type;
                """,
            ("@schema", SchemaName));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken)
            .ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var table = reader.GetString(0);
            var name = reader.GetString(1);
            var indexType = Convert.ToInt32(reader.GetValue(2), System.Globalization.CultureInfo.InvariantCulture);
            var keyBytes = reader.GetInt64(3);
            var invalidColumns = Convert.ToInt32(reader.GetValue(4), System.Globalization.CultureInfo.InvariantCulture);
            var isClustered = indexType == 1;
            var limit = isClustered ? 900 : 1700;
            if (invalidColumns > 0 || keyBytes <= 0 || keyBytes > limit)
            {
                return CronusFlowSchemaValidation.Fail(
                    $"The key length for index '{name}' on table '{table}' exceeds the SQL Server "
                    + $"{(isClustered ? "clustered" : "nonclustered")} limit of {limit} bytes ({keyBytes} bytes).");
            }
        }

        return null;
    }

    private static async Task<CronusFlowSchemaValidation?> ValidateForeignKeysAsync(
        SqlConnection connection,
        SqlTransaction? transaction,
        IModel model,
        CancellationToken cancellationToken)
    {
        var rows = new List<(string Name, string Table, string PrincipalTable, string DeleteAction, string UpdateAction, bool IsDisabled, bool IsNotTrusted, string Column, string PrincipalColumn, int Ordinal)>();
        await using (var command = CreateCommand(
            connection,
            transaction,
            """
                SELECT fk.name, OBJECT_NAME(fk.parent_object_id), OBJECT_NAME(fk.referenced_object_id),
                       fk.delete_referential_action_desc, fk.update_referential_action_desc,
                       fk.is_disabled, fk.is_not_trusted,
                       pc.name, rc.name, fkc.constraint_column_id
                FROM sys.foreign_keys AS fk
                JOIN sys.foreign_key_columns AS fkc ON fkc.constraint_object_id = fk.object_id
                JOIN sys.columns AS pc
                    ON pc.object_id = fkc.parent_object_id AND pc.column_id = fkc.parent_column_id
                JOIN sys.columns AS rc
                    ON rc.object_id = fkc.referenced_object_id AND rc.column_id = fkc.referenced_column_id
                JOIN sys.tables AS t ON t.object_id = fk.parent_object_id
                JOIN sys.schemas AS s ON s.schema_id = t.schema_id
                WHERE s.name = @schema AND t.is_ms_shipped = 0;
                """,
            ("@schema", SchemaName)))
        {
            await using var reader = await command.ExecuteReaderAsync(cancellationToken)
                .ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                rows.Add((
                    reader.GetString(0),
                    reader.GetString(1),
                    reader.GetString(2),
                    reader.GetString(3),
                    reader.GetString(4),
                    reader.GetBoolean(5),
                    reader.GetBoolean(6),
                    reader.GetString(7),
                    reader.GetString(8),
                    Convert.ToInt32(reader.GetValue(9), System.Globalization.CultureInfo.InvariantCulture)));
            }
        }

        var actual = rows.GroupBy(row => row.Name)
            .Select(group =>
            {
                var first = group.First();
                return new ActualForeignKey(
                    first.Name,
                    first.Table,
                    group.OrderBy(row => row.Ordinal).Select(row => row.Column).ToArray(),
                    first.PrincipalTable,
                    group.OrderBy(row => row.Ordinal).Select(row => row.PrincipalColumn).ToArray(),
                    first.DeleteAction.Replace('_', ' '),
                    first.UpdateAction.Replace('_', ' '),
                    first.IsDisabled,
                    first.IsNotTrusted);
            })
            .ToArray();

        var expected = new List<ExpectedForeignKey>();
        foreach (var entityType in model.GetEntityTypes())
        {
            var table = entityType.GetTableName();
            if (table is null)
            {
                continue;
            }

            foreach (var foreignKey in entityType.GetForeignKeys())
            {
                var principalTable = foreignKey.PrincipalEntityType.GetTableName();
                if (principalTable is null)
                {
                    continue;
                }

                expected.Add(new ExpectedForeignKey(
                    foreignKey.GetConstraintName(),
                    table,
                    foreignKey.Properties.Select(property => property.GetColumnName()).ToArray(),
                    principalTable,
                    foreignKey.PrincipalKey.Properties.Select(property => property.GetColumnName()).ToArray(),
                    DeleteAction(foreignKey.DeleteBehavior)));
            }
        }

        var usedForeignKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var expectedKey in expected)
        {
            var match = actual.Where(item =>
                    !usedForeignKeys.Contains(item.Name)
                    && item.Table == expectedKey.Table
                    && item.PrincipalTable == expectedKey.PrincipalTable
                    && item.Columns.SequenceEqual(expectedKey.Columns, StringComparer.Ordinal)
                    && item.PrincipalColumns.SequenceEqual(expectedKey.PrincipalColumns, StringComparer.Ordinal)
                    && string.Equals(item.DeleteAction, expectedKey.DeleteAction, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(item.UpdateAction, "NO ACTION", StringComparison.OrdinalIgnoreCase)
                    && (expectedKey.Name is null
                        || string.Equals(item.Name, expectedKey.Name, StringComparison.Ordinal)))
                .ToArray();
            if (match.Length != 1 || match[0].IsDisabled || match[0].IsNotTrusted)
            {
                return CronusFlowSchemaValidation.Fail(
                    $"A required foreign key is missing or changed: {expectedKey.Name ?? expectedKey.Table} ({string.Join(", ", expectedKey.Columns)}) -> {expectedKey.PrincipalTable}.");
            }

            usedForeignKeys.Add(match[0].Name);
        }

        if (usedForeignKeys.Count != actual.Length)
        {
            return CronusFlowSchemaValidation.Fail(
                "The schema foreign key set does not match the model.");
        }

        return null;
    }

    private static string DeleteAction(DeleteBehavior behavior) => behavior switch
    {
        DeleteBehavior.Cascade => "CASCADE",
        DeleteBehavior.SetNull => "SET NULL",
        _ => "NO ACTION",
    };
}
