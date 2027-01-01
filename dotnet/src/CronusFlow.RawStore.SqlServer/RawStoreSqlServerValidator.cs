using System.Globalization;
using Microsoft.Data.SqlClient;

namespace CronusFlow.RawStore.SqlServer;

internal static class RawStoreSqlServerValidator
{
    public static async Task<string?> ValidateDatabaseAsync(
        SqlConnection connection,
        string databaseName,
        bool isPlatform,
        CancellationToken cancellationToken)
    {
        RawStoreSqlServerCatalogue.Validate();
        var definitions = isPlatform
            ? RawStoreSqlServerCatalogue.PlatformTables
            : RawStoreSqlServerCatalogue.TenantTables;
        var expectedTables = definitions.Select(table => table.Name).ToArray();
        var otherTables = isPlatform
            ? RawStoreSqlServerCatalogue.TenantTables.Select(table => table.Name).ToArray()
            : RawStoreSqlServerCatalogue.PlatformTables.Select(table => table.Name).ToArray();
        var module = isPlatform
            ? RawStoreSqlServerSchema.PlatformModuleName
            : RawStoreSqlServerSchema.TenantModuleName;
        var ownerRole = RawStoreSqlServerSchema.OwnerRoleName;
        var platformRole = RawStoreSqlServerSchema.PlatformRoleName;
        var tenantRole = RawStoreSqlServerSchema.TenantRoleName;
        var appRole = isPlatform ? platformRole : tenantRole;
        var crossRole = isPlatform ? tenantRole : platformRole;
        var scope = isPlatform ? "platform" : "tenant";

        var ledgerReason = await ValidateLedgerAsync(connection, module, cancellationToken)
            .ConfigureAwait(false);
        if (ledgerReason is not null)
        {
            return $"{scope}: {ledgerReason}";
        }

        var tables = await ReadStringsAsync(
                connection,
                """
                SELECT t.name
                FROM sys.tables AS t
                JOIN sys.schemas AS s ON s.schema_id = t.schema_id
                WHERE s.name = N'dbo' AND t.is_ms_shipped = 0;
                """,
                cancellationToken)
            .ConfigureAwait(false);
        var actual = tables.Where(name => !string.Equals(name, "cronusflow_schema", StringComparison.Ordinal))
            .ToHashSet(StringComparer.Ordinal);
        var missing = expectedTables.Where(name => !actual.Contains(name)).ToArray();
        if (missing.Length > 0)
        {
            return $"{scope}: missing tables: {string.Join(", ", missing)}.";
        }

        var extra = actual.Where(name =>
                !expectedTables.Contains(name, StringComparer.Ordinal)
                || otherTables.Contains(name, StringComparer.Ordinal))
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();
        if (extra.Length > 0)
        {
            return $"{scope}: unexpected tables in database '{databaseName}': {string.Join(", ", extra)}.";
        }

        var identifierReason = await ValidateIdentifierLengthsAsync(connection, cancellationToken)
            .ConfigureAwait(false);
        if (identifierReason is not null)
        {
            return $"{scope}: {identifierReason}";
        }

        var collationReason = await ValidateCollationsAsync(connection, definitions, cancellationToken)
            .ConfigureAwait(false);
        if (collationReason is not null)
        {
            return $"{scope}: {collationReason}";
        }

        var columnReason = await ValidateColumnsAsync(connection, definitions, cancellationToken)
            .ConfigureAwait(false);
        if (columnReason is not null)
        {
            return $"{scope}: {columnReason}";
        }

        var indexReason = await ValidateIndexesAsync(
                connection,
                isPlatform,
                expectedTables,
                cancellationToken)
            .ConfigureAwait(false);
        if (indexReason is not null)
        {
            return $"{scope}: {indexReason}";
        }

        if (!isPlatform)
        {
            var orgReason = await ValidateTenantColumnsAsync(connection, definitions, cancellationToken)
                .ConfigureAwait(false);
            if (orgReason is not null)
            {
                return $"{scope}: {orgReason}";
            }

            var rlsReason = await ValidateRlsAsync(connection, expectedTables, cancellationToken)
                .ConfigureAwait(false);
            if (rlsReason is not null)
            {
                return $"{scope}: {rlsReason}";
            }

            var idempotencyReason = await ValidateIdempotencyKeyAsync(connection, cancellationToken)
                .ConfigureAwait(false);
            if (idempotencyReason is not null)
            {
                return $"{scope}: {idempotencyReason}";
            }
        }

        var constraintReason = await ValidateConstraintsAsync(
                connection,
                definitions,
                cancellationToken)
            .ConfigureAwait(false);
        if (constraintReason is not null)
        {
            return $"{scope}: {constraintReason}";
        }

        var filteredReason = await ValidateFilteredIndexesAsync(connection, definitions, cancellationToken)
            .ConfigureAwait(false);
        if (filteredReason is not null)
        {
            return $"{scope}: {filteredReason}";
        }

        var indexDefinitionReason = await ValidateIndexDefinitionsAsync(connection, definitions, cancellationToken)
            .ConfigureAwait(false);
        if (indexDefinitionReason is not null)
        {
            return $"{scope}: {indexDefinitionReason}";
        }

        var roleReason = await ValidateRolesAsync(
                connection,
                isPlatform,
                appRole,
                crossRole,
                expectedTables,
                ownerRole,
                platformRole,
                tenantRole,
                cancellationToken)
            .ConfigureAwait(false);
        return roleReason is null ? null : $"{scope}: {roleReason}";
    }

    private static async Task<string?> ValidateLedgerAsync(
        SqlConnection connection,
        string module,
        CancellationToken cancellationToken)
    {
        var exists = await ScalarIntAsync(
                connection,
                "SELECT CASE WHEN OBJECT_ID(N'dbo.cronusflow_schema', N'U') IS NULL THEN 0 ELSE 1 END;",
                cancellationToken)
            .ConfigureAwait(false);
        if (exists != 1)
        {
            return "schema ledger dbo.cronusflow_schema is missing.";
        }

        var version = await ScalarNullableIntAsync(
                connection,
                "SELECT schema_version FROM dbo.cronusflow_schema WHERE module_name = @module;",
                ("@module", module),
                cancellationToken)
            .ConfigureAwait(false);
        if (version is null)
        {
            return $"schema ledger has no row for module '{module}'.";
        }

        if (version != RawStoreSqlServerSchema.SchemaVersion)
        {
            return $"schema ledger version {version} is not {RawStoreSqlServerSchema.SchemaVersion}.";
        }

        return null;
    }

    private static async Task<string?> ValidateIdentifierLengthsAsync(
        SqlConnection connection,
        CancellationToken cancellationToken)
    {
        var tooLong = await ScalarIntAsync(
                connection,
                $"""
                SELECT COUNT(*)
                FROM (
                    SELECT name FROM sys.tables
                    UNION ALL SELECT name FROM sys.columns
                    UNION ALL SELECT name FROM sys.indexes
                    UNION ALL SELECT name FROM sys.database_principals
                ) AS identifiers
                WHERE LEN(name) > {RawStoreSqlServerSchema.IdentifierMaxLength};
                """,
                cancellationToken)
            .ConfigureAwait(false);
        return tooLong == 0
            ? null
            : $"identifiers exceed {RawStoreSqlServerSchema.IdentifierMaxLength} characters.";
    }

    private static async Task<string?> ValidateCollationsAsync(
        SqlConnection connection,
        RawStoreTableDefinition[] definitions,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT t.name, c.name, c.collation_name
            FROM sys.tables AS t
            JOIN sys.schemas AS s ON s.schema_id = t.schema_id
            JOIN sys.columns AS c ON c.object_id = t.object_id
            JOIN sys.types AS ty ON ty.user_type_id = c.user_type_id
            WHERE s.name = N'dbo' AND t.is_ms_shipped = 0
              AND t.name <> N'cronusflow_schema'
              AND ty.name IN (N'nvarchar', N'varchar', N'nchar', N'char')
            ORDER BY t.name, c.name;
            """;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var table = reader.GetString(0);
            var column = reader.GetString(1);
            var collation = reader.IsDBNull(2) ? string.Empty : reader.GetString(2);
            var definition = definitions
                .SingleOrDefault(item => string.Equals(item.Name, table, StringComparison.Ordinal))
                ?.Columns.SingleOrDefault(item => item.IsText && string.Equals(item.Name, column, StringComparison.Ordinal));
            if (definition is null)
            {
                return $"unexpected text column {table}.{column}.";
            }

            var expected = definition.CollationSql;
            if (!string.Equals(collation, expected, StringComparison.Ordinal))
            {
                return $"column {table}.{column} has collation '{collation}', expected '{expected}'.";
            }
        }

        return null;
    }

    private static async Task<string?> ValidateColumnsAsync(
        SqlConnection connection,
        RawStoreTableDefinition[] definitions,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT t.name, c.name, ty.name, c.max_length, c.is_nullable, c.is_identity,
                   dc.name, dc.definition
            FROM sys.tables AS t
            JOIN sys.schemas AS s ON s.schema_id = t.schema_id
            JOIN sys.columns AS c ON c.object_id = t.object_id
            JOIN sys.types AS ty ON ty.user_type_id = c.user_type_id
            LEFT JOIN sys.default_constraints AS dc ON dc.parent_object_id = c.object_id
                AND dc.parent_column_id = c.column_id
            WHERE s.name = N'dbo' AND t.is_ms_shipped = 0
              AND t.name <> N'cronusflow_schema'
            ORDER BY t.name, c.column_id;
            """;
        var actual = new Dictionary<string, List<(string Name, string TypeName, short MaxLength, bool Nullable, bool Identity, string? DefaultName, string? DefaultDefinition)>>(StringComparer.Ordinal);
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                var table = reader.GetString(0);
                if (!actual.TryGetValue(table, out var columns))
                {
                    columns = [];
                    actual[table] = columns;
                }

                columns.Add((
                    reader.GetString(1),
                    reader.GetString(2),
                    reader.GetInt16(3),
                    reader.GetBoolean(4),
                    reader.GetBoolean(5),
                    reader.IsDBNull(6) ? null : reader.GetString(6),
                    reader.IsDBNull(7) ? null : reader.GetString(7)));
            }
        }

        foreach (var definition in definitions)
        {
            if (!actual.TryGetValue(definition.Name, out var columns))
            {
                continue;
            }

            if (columns.Count != definition.Columns.Length)
            {
                return $"table {definition.Name} has {columns.Count} columns, expected {definition.Columns.Length}.";
            }

            for (var index = 0; index < definition.Columns.Length; index++)
            {
                var expected = definition.Columns[index];
                var got = columns[index];
                if (!string.Equals(got.Name, expected.Name, StringComparison.Ordinal))
                {
                    return $"column {index + 1} of {definition.Name} is {got.Name}, expected {expected.Name}.";
                }

                var expectedType = ExpectedTypeName(expected.Storage);
                var expectedMaxLength = ExpectedMaxLength(expected);
                if (!string.Equals(got.TypeName, expectedType, StringComparison.Ordinal)
                    || got.MaxLength != expectedMaxLength)
                {
                    return $"column {definition.Name}.{expected.Name} type is {got.TypeName}({got.MaxLength}), expected {expectedType}({expectedMaxLength}).";
                }

                if (got.Nullable != expected.Nullable)
                {
                    return $"column {definition.Name}.{expected.Name} nullable is {got.Nullable}, expected {expected.Nullable}.";
                }

                if (got.Identity != expected.Identity)
                {
                    return $"column {definition.Name}.{expected.Name} identity is {got.Identity}, expected {expected.Identity}.";
                }

                if (!string.Equals(got.DefaultName, expected.DefaultName, StringComparison.Ordinal))
                {
                    return $"column {definition.Name}.{expected.Name} default constraint is {got.DefaultName ?? "missing"}, expected {expected.DefaultName ?? "none"}.";
                }

                if (expected.DefaultExpression is not null
                    && (got.DefaultDefinition is null
                        || RawStoreSqlExpression.Normalize(got.DefaultDefinition)
                            != RawStoreSqlExpression.Normalize(expected.DefaultExpression)))
                {
                    return $"column {definition.Name}.{expected.Name} default constraint expression does not match the catalogue.";
                }
            }
        }

        return null;
    }

    private static string ExpectedTypeName(RawStoreColumnStorage storage) => storage switch
    {
        RawStoreColumnStorage.Nvarchar or RawStoreColumnStorage.NvarcharMax => "nvarchar",
        RawStoreColumnStorage.Int => "int",
        RawStoreColumnStorage.Bigint => "bigint",
        RawStoreColumnStorage.Binary => "binary",
        RawStoreColumnStorage.Real => "real",
        _ => throw new InvalidOperationException($"Unsupported column storage {storage}."),
    };

    private static short ExpectedMaxLength(RawStoreColumnDefinition column) => column.Storage switch
    {
        RawStoreColumnStorage.Nvarchar => (short)(column.Length * 2),
        RawStoreColumnStorage.NvarcharMax => -1,
        RawStoreColumnStorage.Int => 4,
        RawStoreColumnStorage.Bigint => 8,
        RawStoreColumnStorage.Binary => (short)column.Length,
        RawStoreColumnStorage.Real => 4,
        _ => throw new InvalidOperationException($"Unsupported column storage {column.Storage}."),
    };

    private static async Task<string?> ValidateIndexesAsync(
        SqlConnection connection,
        bool isPlatform,
        string[] expectedTables,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT t.name, i.name, i.type_desc, i.is_primary_key,
                   CAST(SUM(CASE WHEN c.max_length < 0 THEN 1000000 ELSE c.max_length END) AS bigint)
            FROM sys.tables AS t
            JOIN sys.schemas AS s ON s.schema_id = t.schema_id
            JOIN sys.indexes AS i ON i.object_id = t.object_id
            JOIN sys.index_columns AS ic ON ic.object_id = i.object_id
                AND ic.index_id = i.index_id AND ic.is_included_column = 0
            JOIN sys.columns AS c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
            WHERE s.name = N'dbo' AND t.is_ms_shipped = 0 AND i.index_id > 0
            GROUP BY t.name, i.name, i.type_desc, i.is_primary_key
            ORDER BY t.name, i.name;
            """;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var table = reader.GetString(0);
            var index = reader.GetString(1);
            var type = reader.GetString(2);
            var isPrimaryKey = reader.GetBoolean(3);
            var width = Convert.ToInt32(reader.GetInt64(4), CultureInfo.InvariantCulture);
            var clustered = isPrimaryKey || type.Contains("CLUSTERED", StringComparison.Ordinal)
                && !type.Contains("NONCLUSTERED", StringComparison.Ordinal);
            var limit = clustered
                ? RawStoreTableDefinition.ClusteredKeyLimitBytes
                : RawStoreTableDefinition.NonclusteredKeyLimitBytes;
            if (width > limit)
            {
                return $"index {table}.{index} key width {width} exceeds {limit} bytes.";
            }
        }

        await reader.CloseAsync().ConfigureAwait(false);

        if (!isPlatform)
        {
            foreach (var table in expectedTables)
            {
                var staff = await ScalarIntAsync(
                        connection,
                        $"""
                        SELECT COUNT(*)
                        FROM sys.indexes AS i
                        JOIN sys.index_columns AS ic ON ic.object_id = i.object_id
                            AND ic.index_id = i.index_id AND ic.key_ordinal = 1
                        JOIN sys.columns AS c ON c.object_id = ic.object_id
                            AND c.column_id = ic.column_id
                        WHERE i.object_id = OBJECT_ID(N'dbo.{table}')
                          AND i.index_id > 0 AND c.name = N'organization_id';
                        """,
                        cancellationToken)
                    .ConfigureAwait(false);
                if (staff == 0)
                {
                    return $"tenant table {table} has no organization-leading index.";
                }
            }
        }

        return null;
    }

    private static async Task<string?> ValidateTenantColumnsAsync(
        SqlConnection connection,
        RawStoreTableDefinition[] definitions,
        CancellationToken cancellationToken)
    {
        foreach (var definition in definitions)
        {
            var expected = definition.Column("organization_id");
            await using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT c.is_nullable, ty.name, c.max_length, c.collation_name
                FROM sys.tables AS t
                JOIN sys.schemas AS s ON s.schema_id = t.schema_id
                JOIN sys.columns AS c ON c.object_id = t.object_id
                JOIN sys.types AS ty ON ty.user_type_id = c.user_type_id
                WHERE s.name = N'dbo' AND t.name = @table AND c.name = N'organization_id';
                """;
            command.Parameters.AddWithValue("@table", definition.Name);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken)
                .ConfigureAwait(false);
            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                return $"tenant table {definition.Name} has no organization_id column.";
            }

            if (reader.GetBoolean(0) != expected.Nullable
                || reader.GetString(1) != ExpectedTypeName(expected.Storage)
                || reader.GetInt16(2) != ExpectedMaxLength(expected)
                || reader.IsDBNull(3)
                || reader.GetString(3) != expected.CollationSql)
            {
                return $"tenant table {definition.Name}.organization_id is not nvarchar(128) BIN2 NOT NULL.";
            }
        }

        return null;
    }

    private static async Task<string?> ValidateRlsAsync(
        SqlConnection connection,
        string[] expectedTables,
        CancellationToken cancellationToken)
    {
        var functionBound = await ScalarNullableIntAsync(
                connection,
                """
                SELECT sm.is_schema_bound
                FROM sys.sql_modules AS sm
                WHERE sm.object_id = OBJECT_ID(N'dbo.fn_cronusflow_raw_tenant_predicate');
                """,
                cancellationToken)
            .ConfigureAwait(false);
        if (functionBound != 1)
        {
            return "tenant predicate function is missing or not schema-bound.";
        }

        var predicateBody = await ScalarNullableIntAsync(
                connection,
                """
                SELECT COUNT(*)
                FROM sys.sql_modules AS sm
                WHERE sm.object_id = OBJECT_ID(N'dbo.fn_cronusflow_raw_tenant_predicate')
                  AND sm.definition LIKE N'%SESSION_CONTEXT(N''organization_id'')%'
                  AND sm.definition LIKE N'%Latin1_General_100_BIN2%';
                """,
                cancellationToken)
            .ConfigureAwait(false);
        if (predicateBody != 1)
        {
            return "tenant predicate function does not compare organization_id with BIN2 against SESSION_CONTEXT.";
        }

        var policyEnabled = await ScalarNullableIntAsync(
                connection,
                """
                SELECT is_enabled
                FROM sys.security_policies
                WHERE name = N'RawStoreTenantIsolationPolicy';
                """,
                cancellationToken)
            .ConfigureAwait(false);
        if (policyEnabled != 1)
        {
            return "tenant security policy is missing or disabled.";
        }

        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT t.name, sp.predicate_type, COUNT(*) AS predicate_count
            FROM sys.security_policies AS p
            JOIN sys.security_predicates AS sp ON sp.object_id = p.object_id
            JOIN sys.tables AS t ON t.object_id = sp.target_object_id
            WHERE p.name = N'RawStoreTenantIsolationPolicy'
            GROUP BY t.name, sp.predicate_type;
            """;
        var counts = new Dictionary<string, (int Filters, int Blocks)>(StringComparer.Ordinal);
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken)
                         .ConfigureAwait(false))
        {
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                var table = reader.GetString(0);
                var predicateType = reader.GetInt32(1);
                var count = reader.GetInt32(2);
                (int Filters, int Blocks) current = counts.TryGetValue(table, out var existing)
                    ? existing
                    : (0, 0);
                counts[table] = predicateType == 0
                    ? (current.Filters + count, current.Blocks)
                    : (current.Filters, current.Blocks + count);
            }
        }

        foreach (var table in expectedTables)
        {
            if (!counts.TryGetValue(table, out var perTable)
                || perTable.Filters != 1
                || perTable.Blocks != 2)
            {
                return $"tenant table {table} does not have one filter and two block predicates.";
            }
        }

        var extra = counts.Keys.Where(name => !expectedTables.Contains(name, StringComparer.Ordinal)).ToArray();
        return extra.Length == 0
            ? null
            : $"security policy references unexpected tables: {string.Join(", ", extra)}.";
    }

    private static async Task<string?> ValidateConstraintsAsync(
        SqlConnection connection,
        RawStoreTableDefinition[] definitions,
        CancellationToken cancellationToken)
    {
        var actualForeignKeys = new Dictionary<string, ActualForeignKey>(StringComparer.Ordinal);
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                SELECT tp.name, fk.name, tr.name, cp.name, cr.name
                FROM sys.foreign_keys AS fk
                JOIN sys.tables AS tp ON tp.object_id = fk.parent_object_id
                JOIN sys.schemas AS sp ON sp.schema_id = tp.schema_id
                JOIN sys.tables AS tr ON tr.object_id = fk.referenced_object_id
                JOIN sys.schemas AS sr ON sr.schema_id = tr.schema_id
                JOIN sys.foreign_key_columns AS fkc ON fkc.constraint_object_id = fk.object_id
                JOIN sys.columns AS cp ON cp.object_id = fkc.parent_object_id
                    AND cp.column_id = fkc.parent_column_id
                JOIN sys.columns AS cr ON cr.object_id = fkc.referenced_object_id
                    AND cr.column_id = fkc.referenced_column_id
                WHERE sp.name = N'dbo' AND sr.name = N'dbo' AND tp.is_ms_shipped = 0
                ORDER BY tp.name, fk.name, fkc.constraint_column_id;
                """;
            await using var reader = await command.ExecuteReaderAsync(cancellationToken)
                .ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                var key = $"{reader.GetString(0)}.{reader.GetString(1)}";
                if (!actualForeignKeys.TryGetValue(key, out var foreignKey))
                {
                    foreignKey = new ActualForeignKey(reader.GetString(2));
                    actualForeignKeys[key] = foreignKey;
                }

                foreignKey.Columns.Add(reader.GetString(3));
                foreignKey.ReferenceColumns.Add(reader.GetString(4));
            }
        }

        var expectedForeignKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var table in definitions)
        {
            foreach (var expected in table.ForeignKeys)
            {
                var key = $"{table.Name}.{expected.Name}";
                expectedForeignKeys.Add(key);
                if (!actualForeignKeys.TryGetValue(key, out var foreignKey))
                {
                    return $"foreign key constraint {key} is missing.";
                }

                if (!string.Equals(foreignKey.ReferenceTable, expected.ReferenceTable, StringComparison.Ordinal)
                    || !foreignKey.Columns.SequenceEqual(expected.Columns, StringComparer.Ordinal)
                    || !foreignKey.ReferenceColumns.SequenceEqual(expected.ReferenceColumns, StringComparer.Ordinal))
                {
                    return $"foreign key constraint {key} does not match the catalogue.";
                }
            }
        }

        var extraForeignKeys = actualForeignKeys.Keys
            .Where(key => !expectedForeignKeys.Contains(key))
            .OrderBy(key => key, StringComparer.Ordinal)
            .ToArray();
        if (extraForeignKeys.Length > 0)
        {
            return $"unexpected foreign key constraints: {string.Join(", ", extraForeignKeys)}.";
        }

        var actualChecks = new Dictionary<string, string>(StringComparer.Ordinal);
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                SELECT t.name, c.name, c.definition
                FROM sys.check_constraints AS c
                JOIN sys.tables AS t ON t.object_id = c.parent_object_id
                JOIN sys.schemas AS s ON s.schema_id = t.schema_id
                WHERE s.name = N'dbo' AND t.is_ms_shipped = 0
                ORDER BY t.name, c.name;
                """;
            await using var reader = await command.ExecuteReaderAsync(cancellationToken)
                .ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                actualChecks[$"{reader.GetString(0)}.{reader.GetString(1)}"] = reader.GetString(2);
            }
        }

        var expectedChecks = new HashSet<string>(StringComparer.Ordinal);
        foreach (var table in definitions)
        {
            foreach (var expected in table.Checks)
            {
                var key = $"{table.Name}.{expected.Name}";
                expectedChecks.Add(key);
                if (!actualChecks.TryGetValue(key, out var definition))
                {
                    return $"check constraint {key} is missing.";
                }

                if (RawStoreSqlExpression.Normalize(definition) != RawStoreSqlExpression.Normalize(expected.Expression))
                {
                    return $"check constraint {key} definition does not match the catalogue.";
                }
            }
        }

        var extraChecks = actualChecks.Keys
            .Where(key => !expectedChecks.Contains(key))
            .OrderBy(key => key, StringComparer.Ordinal)
            .ToArray();
        return extraChecks.Length == 0
            ? null
            : $"unexpected check constraints: {string.Join(", ", extraChecks)}.";
    }

    private static async Task<string?> ValidateFilteredIndexesAsync(
        SqlConnection connection,
        RawStoreTableDefinition[] definitions,
        CancellationToken cancellationToken)
    {
        var names = await ReadStringsAsync(
                connection,
                """
                SELECT t.name + N'.' + i.name
                FROM sys.indexes AS i
                JOIN sys.tables AS t ON t.object_id = i.object_id
                JOIN sys.schemas AS s ON s.schema_id = t.schema_id
                WHERE s.name = N'dbo' AND t.is_ms_shipped = 0
                  AND t.name <> N'cronusflow_schema'
                  AND i.has_filter = 1
                ORDER BY t.name, i.name;
                """,
                cancellationToken)
            .ConfigureAwait(false);
        var expected = definitions
            .SelectMany(table => table.Indexes
                .Where(index => index.Filter is not null)
                .Select(index => $"{table.Name}.{index.Name}"))
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();
        return names.SequenceEqual(expected, StringComparer.Ordinal)
            ? null
            : $"filtered indexes are [{string.Join(", ", names)}], expected [{string.Join(", ", expected)}].";
    }

    private static async Task<string?> ValidateIdempotencyKeyAsync(
        SqlConnection connection,
        CancellationToken cancellationToken)
    {
        var table = RawStoreSqlServerCatalogue.Find("project_subresource_idempotency");
        var expectedIndex = table.Index("UX_project_subresource_idempotency_key");
        var keyColumns = await ReadStringsAsync(
                connection,
                """
                SELECT c.name
                FROM sys.indexes AS i
                JOIN sys.index_columns AS ic ON ic.object_id = i.object_id
                    AND ic.index_id = i.index_id AND ic.is_included_column = 0
                JOIN sys.columns AS c ON c.object_id = ic.object_id
                    AND c.column_id = ic.column_id
                WHERE i.object_id = OBJECT_ID(N'dbo.project_subresource_idempotency')
                  AND i.name = N'UX_project_subresource_idempotency_key'
                ORDER BY ic.key_ordinal;
                """,
                cancellationToken)
            .ConfigureAwait(false);
        if (!keyColumns.SequenceEqual(expectedIndex.KeyColumns, StringComparer.Ordinal))
        {
            return "project_subresource_idempotency key hash index does not match the key width design.";
        }

        var expectedSurrogate = table.Column("idempotency_row_id");
        var expectedIsSurrogate = expectedSurrogate.Identity
            && expectedSurrogate.Storage == RawStoreColumnStorage.Bigint
            && table.Index("PK_project_subresource_idempotency").KeyColumns[0] == expectedSurrogate.Name;
        var surrogate = await ScalarNullableIntAsync(
                connection,
                """
                SELECT CASE WHEN c.is_identity = 1 AND ty.name = N'bigint'
                    AND EXISTS (
                        SELECT 1 FROM sys.index_columns AS ic
                        JOIN sys.indexes AS i ON i.object_id = ic.object_id
                            AND i.index_id = ic.index_id
                        WHERE ic.object_id = c.object_id AND ic.column_id = c.column_id
                          AND i.is_primary_key = 1 AND ic.key_ordinal = 1)
                    THEN 1 ELSE 0 END
                FROM sys.tables AS t
                JOIN sys.columns AS c ON c.object_id = t.object_id
                JOIN sys.types AS ty ON ty.user_type_id = c.user_type_id
                WHERE t.name = N'project_subresource_idempotency'
                  AND c.name = N'idempotency_row_id';
                """,
                cancellationToken)
            .ConfigureAwait(false);
        return surrogate == 1 && expectedIsSurrogate
            ? null
            : "project_subresource_idempotency lacks the bigint identity surrogate primary key.";
    }

    private static async Task<string?> ValidateIndexDefinitionsAsync(
        SqlConnection connection,
        RawStoreTableDefinition[] definitions,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT t.name, i.name, i.type_desc, i.is_primary_key, i.is_unique, i.has_filter,
                   i.filter_definition, c.name, ic.is_descending_key
            FROM sys.tables AS t
            JOIN sys.schemas AS s ON s.schema_id = t.schema_id
            JOIN sys.indexes AS i ON i.object_id = t.object_id
            JOIN sys.index_columns AS ic ON ic.object_id = i.object_id
                AND ic.index_id = i.index_id AND ic.is_included_column = 0
            JOIN sys.columns AS c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
            WHERE s.name = N'dbo' AND t.is_ms_shipped = 0
              AND t.name <> N'cronusflow_schema' AND i.index_id > 0
            ORDER BY t.name, i.name, ic.key_ordinal;
            """;
        var actual = new Dictionary<string, Dictionary<string, ActualIndex>>(StringComparer.Ordinal);
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                var tableName = reader.GetString(0);
                var indexName = reader.GetString(1);
                if (!actual.TryGetValue(tableName, out var byIndex))
                {
                    byIndex = new Dictionary<string, ActualIndex>(StringComparer.Ordinal);
                    actual[tableName] = byIndex;
                }

                if (!byIndex.TryGetValue(indexName, out var index))
                {
                    index = new ActualIndex(
                        reader.GetString(2),
                        reader.GetBoolean(3),
                        reader.GetBoolean(4),
                        reader.GetBoolean(5),
                        reader.IsDBNull(6) ? null : reader.GetString(6),
                        []);
                    byIndex[indexName] = index;
                }

                index.Columns.Add((reader.GetString(7), reader.GetBoolean(8)));
            }
        }

        var includedColumns = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        await using (var includedCommand = connection.CreateCommand())
        {
            includedCommand.CommandText = """
                SELECT t.name, i.name, c.name
                FROM sys.tables AS t
                JOIN sys.schemas AS s ON s.schema_id = t.schema_id
                JOIN sys.indexes AS i ON i.object_id = t.object_id
                JOIN sys.index_columns AS ic ON ic.object_id = i.object_id
                    AND ic.index_id = i.index_id AND ic.is_included_column = 1
                JOIN sys.columns AS c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
                WHERE s.name = N'dbo' AND t.is_ms_shipped = 0
                  AND t.name <> N'cronusflow_schema' AND i.index_id > 0
                ORDER BY t.name, i.name, ic.index_column_id;
                """;
            await using var includedReader = await includedCommand.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await includedReader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                var key = $"{includedReader.GetString(0)}.{includedReader.GetString(1)}";
                if (!includedColumns.TryGetValue(key, out var columns))
                {
                    columns = [];
                    includedColumns[key] = columns;
                }

                columns.Add(includedReader.GetString(2));
            }
        }

        var unexpectedIncluded = includedColumns
            .Where(pair => pair.Value.Count > 0)
            .OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .ToArray();
        if (unexpectedIncluded.Length > 0)
        {
            return $"indexes have unexpected included columns: {string.Join(", ", unexpectedIncluded.Select(pair => $"{pair.Key} ({string.Join(", ", pair.Value)})"))}.";
        }

        foreach (var table in definitions)
        {
            var actualIndexes = actual.TryGetValue(table.Name, out var byIndex)
                ? byIndex
                : new Dictionary<string, ActualIndex>(StringComparer.Ordinal);
            foreach (var expected in table.Indexes)
            {
                if (!actualIndexes.TryGetValue(expected.Name, out var index))
                {
                    return $"missing index {table.Name}.{expected.Name}.";
                }

                var clustered = index.TypeDesc.Contains("CLUSTERED", StringComparison.Ordinal)
                    && !index.TypeDesc.Contains("NONCLUSTERED", StringComparison.Ordinal);
                if (clustered != expected.IsClustered)
                {
                    return $"index {table.Name}.{expected.Name} clustering does not match the catalogue.";
                }

                if (index.IsPrimaryKey != (expected.Kind == RawStoreIndexKind.PrimaryKey))
                {
                    return $"index {table.Name}.{expected.Name} primary key flag does not match the catalogue.";
                }

                if (index.IsUnique != expected.IsUnique)
                {
                    return $"index {table.Name}.{expected.Name} uniqueness does not match the catalogue.";
                }

                if (index.HasFilter != (expected.Filter is not null))
                {
                    return $"index {table.Name}.{expected.Name} filter flag does not match the catalogue.";
                }

                if (expected.Filter is not null
                    && (index.FilterDefinition is null
                        || RawStoreSqlExpression.Normalize(index.FilterDefinition)
                            != RawStoreSqlExpression.Normalize(expected.Filter)))
                {
                    return $"filtered index {table.Name}.{expected.Name} predicate does not match the catalogue.";
                }

                var expectedColumns = expected.Columns
                    .Select(column => (column.Name, column.Descending))
                    .ToArray();
                if (!index.Columns.SequenceEqual(expectedColumns))
                {
                    return $"index {table.Name}.{expected.Name} key columns do not match the catalogue.";
                }
            }

            var unexpected = actualIndexes.Keys
                .Where(name => table.Indexes.All(index => !string.Equals(index.Name, name, StringComparison.Ordinal)))
                .OrderBy(name => name, StringComparer.Ordinal)
                .ToArray();
            if (unexpected.Length > 0)
            {
                return $"unexpected indexes on {table.Name}: {string.Join(", ", unexpected)}.";
            }
        }

        return null;
    }

    private sealed class ActualIndex(
        string typeDesc,
        bool isPrimaryKey,
        bool isUnique,
        bool hasFilter,
        string? filterDefinition,
        List<(string Name, bool Descending)> columns)
    {
        public string TypeDesc { get; } = typeDesc;

        public bool IsPrimaryKey { get; } = isPrimaryKey;

        public bool IsUnique { get; } = isUnique;

        public bool HasFilter { get; } = hasFilter;

        public string? FilterDefinition { get; } = filterDefinition;

        public List<(string Name, bool Descending)> Columns { get; } = columns;
    }

    private sealed class ActualForeignKey(string referenceTable)
    {
        public string ReferenceTable { get; } = referenceTable;

        public List<string> Columns { get; } = [];

        public List<string> ReferenceColumns { get; } = [];
    }

    private static async Task<string?> ValidateRolesAsync(
        SqlConnection connection,
        bool isPlatform,
        string appRole,
        string crossRole,
        string[] expectedTables,
        string ownerRole,
        string platformRole,
        string tenantRole,
        CancellationToken cancellationToken)
    {
        var roles = await ReadStringsAsync(
                connection,
                """
                SELECT name FROM sys.database_principals WHERE type = N'R';
                """,
                cancellationToken)
            .ConfigureAwait(false);
        foreach (var role in new[] { ownerRole, platformRole, tenantRole })
        {
            if (!roles.Contains(role, StringComparer.Ordinal))
            {
                return $"role {role} is missing.";
            }
        }

        var ledgerDenied = await ScalarIntAsync(
                connection,
                """
                SELECT COUNT(*)
                FROM sys.database_permissions AS p
                JOIN sys.database_principals AS grantee ON grantee.principal_id = p.grantee_principal_id
                WHERE grantee.name = @role AND p.class = 1
                  AND p.major_id = OBJECT_ID(N'dbo.cronusflow_schema')
                  AND p.state = N'D'
                  AND p.permission_name IN (N'SELECT', N'INSERT', N'UPDATE', N'DELETE');
                """,
                ("@role", appRole),
                cancellationToken)
            .ConfigureAwait(false);
        if (ledgerDenied != 4)
        {
            return $"role {appRole} does not deny all DML on the schema ledger.";
        }

        var expectedGrantCount = expectedTables.Length * 4;
        var grantCount = await ScalarIntAsync(
                connection,
                """
                SELECT COUNT(*)
                FROM sys.database_permissions AS p
                JOIN sys.database_principals AS grantee ON grantee.principal_id = p.grantee_principal_id
                WHERE grantee.name = @role AND p.class = 1 AND p.minor_id = 0
                  AND p.state = N'G'
                  AND p.permission_name IN (N'SELECT', N'INSERT', N'UPDATE', N'DELETE');
                """,
                ("@role", appRole),
                cancellationToken)
            .ConfigureAwait(false);
        if (grantCount != expectedGrantCount)
        {
            return $"role {appRole} has {grantCount} table grants, expected {expectedGrantCount}.";
        }

        var tableGrantCount = await ScalarIntAsync(
                connection,
                """
                SELECT COUNT(DISTINCT p.major_id)
                FROM sys.database_permissions AS p
                JOIN sys.database_principals AS grantee ON grantee.principal_id = p.grantee_principal_id
                JOIN sys.tables AS t ON t.object_id = p.major_id
                WHERE grantee.name = @role AND p.class = 1 AND p.minor_id = 0
                  AND p.state = N'G'
                  AND p.permission_name IN (N'SELECT', N'INSERT', N'UPDATE', N'DELETE');
                """,
                ("@role", appRole),
                cancellationToken)
            .ConfigureAwait(false);
        if (tableGrantCount != expectedTables.Length)
        {
            return $"role {appRole} can access {tableGrantCount} tables, expected {expectedTables.Length}.";
        }

        var databaseGrants = await ScalarIntAsync(
                connection,
                """
                SELECT COUNT(*)
                FROM sys.database_permissions AS p
                JOIN sys.database_principals AS grantee ON grantee.principal_id = p.grantee_principal_id
                WHERE grantee.name = @role AND p.class = 0 AND p.state = N'G';
                """,
                ("@role", appRole),
                cancellationToken)
            .ConfigureAwait(false);
        if (databaseGrants != 0)
        {
            return $"role {appRole} has {databaseGrants} database-level grants, expected 0.";
        }

        var crossDenied = await ScalarIntAsync(
                connection,
                """
                SELECT COUNT(*)
                FROM sys.database_permissions AS p
                JOIN sys.database_principals AS grantee ON grantee.principal_id = p.grantee_principal_id
                WHERE grantee.name = @role AND p.class = 3 AND p.state = N'D'
                  AND p.permission_name IN (N'SELECT', N'INSERT', N'UPDATE', N'DELETE');
                """,
                ("@role", crossRole),
                cancellationToken)
            .ConfigureAwait(false);
        if (crossDenied < 4)
        {
            return $"cross-database role {crossRole} is not denied DML in the {scopeName(isPlatform)} database.";
        }

        var ownerControl = await ScalarIntAsync(
                connection,
                """
                SELECT COUNT(*)
                FROM sys.database_permissions AS p
                JOIN sys.database_principals AS grantee ON grantee.principal_id = p.grantee_principal_id
                WHERE grantee.name = @role AND p.class = 0 AND p.state = N'G'
                  AND p.permission_name = N'CONTROL';
                """,
                ("@role", ownerRole),
                cancellationToken)
            .ConfigureAwait(false);
        return ownerControl == 1
            ? null
            : $"owner/migration role {ownerRole} lacks database CONTROL.";
    }

    private static string scopeName(bool isPlatform) => isPlatform ? "platform" : "tenant";

    private static async Task<int> ScalarIntAsync(
        SqlConnection connection,
        string sql,
        CancellationToken cancellationToken)
    {
        var value = await ScalarNullableIntAsync(connection, sql, cancellationToken)
            .ConfigureAwait(false);
        return value ?? 0;
    }

    private static async Task<int> ScalarIntAsync(
        SqlConnection connection,
        string sql,
        (string Name, string Value) parameter,
        CancellationToken cancellationToken)
    {
        var value = await ScalarNullableIntAsync(connection, sql, parameter, cancellationToken)
            .ConfigureAwait(false);
        return value ?? 0;
    }

    private static async Task<int?> ScalarNullableIntAsync(
        SqlConnection connection,
        string sql,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        var value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return value is null or DBNull
            ? null
            : Convert.ToInt32(value, CultureInfo.InvariantCulture);
    }

    private static async Task<int?> ScalarNullableIntAsync(
        SqlConnection connection,
        string sql,
        (string Name, string Value) parameter,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.Parameters.AddWithValue(parameter.Name, parameter.Value);
        var value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return value is null or DBNull
            ? null
            : Convert.ToInt32(value, CultureInfo.InvariantCulture);
    }

    private static async Task<List<string>> ReadStringsAsync(
        SqlConnection connection,
        string sql,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var values = new List<string>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            values.Add(reader.GetString(0));
        }

        return values;
    }
}
