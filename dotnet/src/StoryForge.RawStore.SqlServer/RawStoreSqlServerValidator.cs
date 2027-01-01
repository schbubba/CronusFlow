using System.Globalization;
using Microsoft.Data.SqlClient;

namespace StoryForge.RawStore.SqlServer;

internal static class RawStoreSqlServerValidator
{
    public static async Task<string?> ValidateDatabaseAsync(
        SqlConnection connection,
        string databaseName,
        bool isPlatform,
        CancellationToken cancellationToken)
    {
        var module = isPlatform
            ? RawStoreSqlServerSchema.PlatformModuleName
            : RawStoreSqlServerSchema.TenantModuleName;
        var expectedTables = isPlatform
            ? RawStoreSqlServerSchema.PlatformTables
            : RawStoreSqlServerSchema.TenantTables;
        var otherTables = isPlatform
            ? RawStoreSqlServerSchema.TenantTables
            : RawStoreSqlServerSchema.PlatformTables;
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
        var actual = tables.Where(name => !string.Equals(name, "storyforge_schema", StringComparison.Ordinal))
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

        var collationReason = await ValidateCollationsAsync(connection, isPlatform, cancellationToken)
            .ConfigureAwait(false);
        if (collationReason is not null)
        {
            return $"{scope}: {collationReason}";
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
            var orgReason = await ValidateTenantColumnsAsync(connection, expectedTables, cancellationToken)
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
                isPlatform,
                cancellationToken)
            .ConfigureAwait(false);
        if (constraintReason is not null)
        {
            return $"{scope}: {constraintReason}";
        }

        var filteredReason = await ValidateFilteredIndexesAsync(connection, isPlatform, cancellationToken)
            .ConfigureAwait(false);
        if (filteredReason is not null)
        {
            return $"{scope}: {filteredReason}";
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
                "SELECT CASE WHEN OBJECT_ID(N'dbo.storyforge_schema', N'U') IS NULL THEN 0 ELSE 1 END;",
                cancellationToken)
            .ConfigureAwait(false);
        if (exists != 1)
        {
            return "schema ledger dbo.storyforge_schema is missing.";
        }

        var version = await ScalarNullableIntAsync(
                connection,
                "SELECT schema_version FROM dbo.storyforge_schema WHERE module_name = @module;",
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
        bool isPlatform,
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
              AND ty.name IN (N'nvarchar', N'varchar', N'nchar', N'char')
            ORDER BY t.name, c.name;
            """;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var table = reader.GetString(0);
            var column = reader.GetString(1);
            var collation = reader.IsDBNull(2) ? string.Empty : reader.GetString(2);
            var isLoginName = table == "user_logins" && column == "login_name";
            var expected = isLoginName
                ? RawStoreSqlServerSchema.LoginNameCollation
                : RawStoreSqlServerSchema.Bin2Collation;
            if (!string.Equals(collation, expected, StringComparison.Ordinal))
            {
                return $"column {table}.{column} has collation '{collation}', expected '{expected}'.";
            }

            if (isLoginName && !isPlatform)
            {
                return "user_logins must be in the platform database.";
            }
        }

        return null;
    }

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
                ? RawStoreSqlServerSchema.MaxClusteredKeyBytes
                : RawStoreSqlServerSchema.MaxNonclusteredKeyBytes;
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
        string[] expectedTables,
        CancellationToken cancellationToken)
    {
        foreach (var table in expectedTables)
        {
            await using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT c.is_nullable, ty.name, c.max_length, c.collation_name
                FROM sys.tables AS t
                JOIN sys.schemas AS s ON s.schema_id = t.schema_id
                JOIN sys.columns AS c ON c.object_id = t.object_id
                JOIN sys.types AS ty ON ty.user_type_id = c.user_type_id
                WHERE s.name = N'dbo' AND t.name = @table AND c.name = N'organization_id';
                """;
            command.Parameters.AddWithValue("@table", table);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken)
                .ConfigureAwait(false);
            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                return $"tenant table {table} has no organization_id column.";
            }

            if (reader.GetBoolean(0)
                || reader.GetString(1) != "nvarchar"
                || reader.GetInt16(2) != 256
                || reader.IsDBNull(3)
                || reader.GetString(3) != RawStoreSqlServerSchema.Bin2Collation)
            {
                return $"tenant table {table}.organization_id is not nvarchar(128) BIN2 NOT NULL.";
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
                WHERE sm.object_id = OBJECT_ID(N'dbo.fn_storyforge_raw_tenant_predicate');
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
                WHERE sm.object_id = OBJECT_ID(N'dbo.fn_storyforge_raw_tenant_predicate')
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
        bool isPlatform,
        CancellationToken cancellationToken)
    {
        var foreignKeys = await ScalarIntAsync(
                connection,
                """
                SELECT COUNT(*)
                FROM sys.foreign_keys AS fk
                JOIN sys.tables AS t ON t.object_id = fk.parent_object_id
                JOIN sys.schemas AS s ON s.schema_id = t.schema_id
                WHERE s.name = N'dbo' AND t.is_ms_shipped = 0;
                """,
                cancellationToken)
            .ConfigureAwait(false);
        var expectedForeignKeys = isPlatform ? 0 : 29;
        if (foreignKeys != expectedForeignKeys)
        {
            return $"foreign key count is {foreignKeys}, expected {expectedForeignKeys}.";
        }

        var checks = await ScalarIntAsync(
                connection,
                """
                SELECT COUNT(*)
                FROM sys.check_constraints AS c
                JOIN sys.tables AS t ON t.object_id = c.parent_object_id
                JOIN sys.schemas AS s ON s.schema_id = t.schema_id
                WHERE s.name = N'dbo' AND t.is_ms_shipped = 0;
                """,
                cancellationToken)
            .ConfigureAwait(false);
        var expectedChecks = isPlatform ? 2 : 15;
        if (checks != expectedChecks)
        {
            return $"check constraint count is {checks}, expected {expectedChecks}.";
        }

        return null;
    }

    private static async Task<string?> ValidateFilteredIndexesAsync(
        SqlConnection connection,
        bool isPlatform,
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
                  AND i.has_filter = 1
                ORDER BY t.name, i.name;
                """,
                cancellationToken)
            .ConfigureAwait(false);
        var expected = isPlatform
            ? Array.Empty<string>()
            : [
                "organization_invitations.UX_organization_invitations_active",
                "project_artifacts.UX_project_artifacts_run_step_attempt_slot",
                "project_connection_grants.UX_project_connection_grants_active",
                "role_assignments.UX_role_assignments_active",
                "runs.UX_runs_org_request_key",
            ];
        expected = expected.OrderBy(name => name, StringComparer.Ordinal).ToArray();
        return names.SequenceEqual(expected, StringComparer.Ordinal)
            ? null
            : $"filtered indexes are [{string.Join(", ", names)}], expected [{string.Join(", ", expected)}].";
    }

    private static async Task<string?> ValidateIdempotencyKeyAsync(
        SqlConnection connection,
        CancellationToken cancellationToken)
    {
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
        var expected = new[] { "organization_id", "key_version", "key_hash" };
        if (!keyColumns.SequenceEqual(expected, StringComparer.Ordinal))
        {
            return "project_subresource_idempotency key hash index does not match the key width design.";
        }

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
        return surrogate == 1
            ? null
            : "project_subresource_idempotency lacks the bigint identity surrogate primary key.";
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
                  AND p.major_id = OBJECT_ID(N'dbo.storyforge_schema')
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
