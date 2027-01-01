using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using CronusFlow.Data;

namespace CronusFlow.Organization.Data.SqlServer;

internal static partial class OrganizationSqlServerSchemaValidator
{
    private static async Task<CronusFlowSchemaValidation?> ValidateTablesAsync(
        SqlConnection connection,
        SqlTransaction? transaction,
        IModel model,
        CancellationToken cancellationToken)
    {
        var expected = model.GetEntityTypes()
            .Select(item => (Schema: item.GetSchema() ?? SchemaName, Table: item.GetTableName()))
            .Where(item => item.Table is not null)
            .Select(item => (item.Schema, Table: item.Table!))
            .ToHashSet();
        var actual = new HashSet<(string Schema, string Table)>();
        await using (var command = CreateCommand(
            connection,
            transaction,
            """
                SELECT s.name, t.name
                FROM sys.tables AS t
                JOIN sys.schemas AS s ON s.schema_id = t.schema_id
                WHERE t.is_ms_shipped = 0;
                """))
        {
            await using var reader = await command.ExecuteReaderAsync(cancellationToken)
                .ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                actual.Add((reader.GetString(0), reader.GetString(1)));
            }
        }

        var missing = expected
            .Except(actual)
            .OrderBy(item => item.Schema, StringComparer.Ordinal)
            .ThenBy(item => item.Table, StringComparer.Ordinal)
            .Select(item => $"{item.Schema}.{item.Table}")
            .ToArray();
        var extra = actual
            .Except(expected)
            .OrderBy(item => item.Schema, StringComparer.Ordinal)
            .ThenBy(item => item.Table, StringComparer.Ordinal)
            .Select(item => $"{item.Schema}.{item.Table}")
            .ToArray();
        if (missing.Length > 0 || extra.Length > 0)
        {
            return CronusFlowSchemaValidation.Fail(
                $"The schema table set does not match the model (missing: {string.Join(", ", missing)}; extra: {string.Join(", ", extra)}).");
        }

        return null;
    }

    private static async Task<CronusFlowSchemaValidation?> ValidateColumnsAsync(
        SqlConnection connection,
        SqlTransaction? transaction,
        IModel model,
        CancellationToken cancellationToken)
    {
        var actual = new Dictionary<(string Table, string Column), ActualColumn>();
        string? databaseCollation = null;
        await using (var command = CreateCommand(
            connection,
            transaction,
            """
                SELECT t.name, c.name, ty.name, c.max_length, c.precision, c.scale,
                       c.is_identity,
                       CONVERT(bigint, ic.seed_value), CONVERT(bigint, ic.increment_value),
                       c.collation_name,
                       c.is_nullable, c.is_computed, cc.is_persisted, cc.definition,
                       CONVERT(sysname, DATABASEPROPERTYEX(DB_NAME(), 'Collation'))
                FROM sys.tables AS t
                JOIN sys.schemas AS s ON s.schema_id = t.schema_id
                JOIN sys.columns AS c ON c.object_id = t.object_id
                JOIN sys.types AS ty ON ty.user_type_id = c.user_type_id
                LEFT JOIN sys.computed_columns AS cc
                    ON cc.object_id = c.object_id AND cc.column_id = c.column_id
                LEFT JOIN sys.identity_columns AS ic
                    ON ic.object_id = c.object_id AND ic.column_id = c.column_id
                WHERE s.name = @schema AND t.is_ms_shipped = 0;
                """,
            ("@schema", SchemaName)))
        {
            await using var reader = await command.ExecuteReaderAsync(cancellationToken)
                .ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                var table = reader.GetString(0);
                var column = reader.GetString(1);
                var typeName = reader.GetString(2);
                var maxLength = reader.GetInt16(3);
                var precision = reader.GetByte(4);
                var scale = reader.GetByte(5);
                var isIdentity = reader.GetBoolean(6);
                var identitySeed = reader.IsDBNull(7) ? (long?)null : reader.GetInt64(7);
                var identityIncrement = reader.IsDBNull(8) ? (long?)null : reader.GetInt64(8);
                var collation = reader.IsDBNull(9) ? null : reader.GetString(9);
                var isNullable = reader.GetBoolean(10);
                var isComputed = reader.GetBoolean(11);
                var isPersisted = !reader.IsDBNull(12) && reader.GetBoolean(12);
                var definition = reader.IsDBNull(13) ? null : reader.GetString(13);
                databaseCollation ??= reader.IsDBNull(14) ? null : reader.GetString(14);
                actual[(table, column)] = new ActualColumn(
                    FormatType(typeName, maxLength, precision, scale),
                    isIdentity,
                    identitySeed,
                    identityIncrement,
                    collation,
                    isNullable,
                    isComputed,
                    isPersisted,
                    definition);
            }
        }

        foreach (var entityType in model.GetEntityTypes())
        {
            var table = entityType.GetTableName();
            if (table is null)
            {
                continue;
            }

            var expectedColumns = entityType.GetProperties()
                .ToDictionary(property => property.GetColumnName(), property => property, StringComparer.Ordinal);
            var actualColumns = actual
                .Where(item => string.Equals(item.Key.Table, table, StringComparison.Ordinal))
                .ToDictionary(item => item.Key.Column, item => item.Value, StringComparer.Ordinal);
            var missing = expectedColumns.Keys
                .Except(actualColumns.Keys, StringComparer.Ordinal)
                .OrderBy(name => name)
                .ToArray();
            var extra = actualColumns.Keys
                .Except(expectedColumns.Keys, StringComparer.Ordinal)
                .OrderBy(name => name)
                .ToArray();
            if (missing.Length > 0 || extra.Length > 0)
            {
                return CronusFlowSchemaValidation.Fail(
                    $"The table columns do not match the model: {table} (missing: {string.Join(", ", missing)}; extra: {string.Join(", ", extra)}).");
            }

            foreach (var (columnName, property) in expectedColumns)
            {
                var actualColumn = actualColumns[columnName];
                var expectedType = NormalizeType(property.GetColumnType());
                if (!string.Equals(actualColumn.Type, expectedType, StringComparison.OrdinalIgnoreCase))
                {
                    return CronusFlowSchemaValidation.Fail(
                        $"The column type is missing or changed: {table}.{columnName}.");
                }

                var expectedIdentity = property.ValueGenerated == ValueGenerated.OnAdd
                    && property.GetDefaultValueSql() is null
                    && property.GetComputedColumnSql() is null;
                if (actualColumn.IsIdentity != expectedIdentity
                    || (expectedIdentity
                        && (actualColumn.IdentitySeed != 1 || actualColumn.IdentityIncrement != 1))
                    || (!expectedIdentity
                        && (actualColumn.IdentitySeed is not null
                            || actualColumn.IdentityIncrement is not null)))
                {
                    return CronusFlowSchemaValidation.Fail(
                        $"The column identity is missing or changed: {table}.{columnName}.");
                }

                var expectedCollation = property.GetCollation() ?? databaseCollation;
                if ((actualColumn.Collation is not null || property.GetCollation() is not null)
                    && (expectedCollation is null
                        || !string.Equals(
                            actualColumn.Collation,
                            expectedCollation,
                            StringComparison.OrdinalIgnoreCase)))
                {
                    return CronusFlowSchemaValidation.Fail(
                        $"The column collation is missing or changed: {table}.{columnName}.");
                }

                var computedSql = property.GetComputedColumnSql();
                if (computedSql is not null)
                {
                    var expectedComputedSql = property.GetCollation() is { } computedCollation
                        && !computedSql.Contains("COLLATE", StringComparison.OrdinalIgnoreCase)
                        ? $"{computedSql} COLLATE {computedCollation}"
                        : computedSql;
                    if (!actualColumn.IsComputed
                        || !actualColumn.IsPersisted
                        || actualColumn.Definition is null
                        || !SqlEquals(actualColumn.Definition, expectedComputedSql))
                    {
                        return CronusFlowSchemaValidation.Fail(
                            $"A required computed column is missing or changed: {table}.{columnName}.");
                    }
                }
                else if (actualColumn.IsComputed)
                {
                    return CronusFlowSchemaValidation.Fail(
                        $"A computed column is missing or changed: {table}.{columnName}.");
                }
                else if (actualColumn.IsNullable != property.IsNullable)
                {
                    return CronusFlowSchemaValidation.Fail(
                        $"The column nullability is missing or changed: {table}.{columnName}.");
                }
            }
        }

        return null;
    }

    private static async Task<CronusFlowSchemaValidation?> ValidateDefaultConstraintsAsync(
        SqlConnection connection,
        SqlTransaction? transaction,
        IModel model,
        CancellationToken cancellationToken)
    {
        var actual = new Dictionary<(string Table, string Column), (string Name, string Definition)>();
        await using (var command = CreateCommand(
            connection,
            transaction,
            """
                SELECT t.name, c.name, dc.name, dc.definition
                FROM sys.default_constraints AS dc
                JOIN sys.columns AS c
                    ON c.object_id = dc.parent_object_id AND c.column_id = dc.parent_column_id
                JOIN sys.tables AS t ON t.object_id = dc.parent_object_id
                JOIN sys.schemas AS s ON s.schema_id = t.schema_id
                WHERE s.name = @schema AND t.is_ms_shipped = 0;
                """,
            ("@schema", SchemaName)))
        {
            await using var reader = await command.ExecuteReaderAsync(cancellationToken)
                .ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                actual[(reader.GetString(0), reader.GetString(1))] = (
                    reader.GetString(2),
                    reader.GetString(3));
            }
        }

        var expected = new Dictionary<(string Table, string Column), string>();
        foreach (var entityType in model.GetEntityTypes())
        {
            var table = entityType.GetTableName();
            if (table is null)
            {
                continue;
            }

            foreach (var property in entityType.GetProperties())
            {
                var defaultSql = property.GetDefaultValueSql();
                if (defaultSql is not null)
                {
                    expected[(table, property.GetColumnName())] = defaultSql;
                }
            }
        }

        foreach (var (key, expectedSql) in expected)
        {
            if (!actual.TryGetValue(key, out var value)
                || !SqlEquals(value.Definition, expectedSql))
            {
                return CronusFlowSchemaValidation.Fail(
                    $"A required default constraint is missing or changed: {key.Table}.{key.Column}.");
            }
        }

        var unexpected = actual.Keys
            .Except(expected.Keys)
            .OrderBy(key => key.Table, StringComparer.Ordinal)
            .ThenBy(key => key.Column, StringComparer.Ordinal)
            .Select(key => $"{key.Table}.{key.Column}")
            .ToArray();
        if (unexpected.Length > 0)
        {
            return CronusFlowSchemaValidation.Fail(
                $"The schema default constraint set does not match the model (unexpected: {string.Join(", ", unexpected)}).");
        }

        return null;
    }
}
