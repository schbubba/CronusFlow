using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using CronusFlow.Data;

namespace CronusFlow.Organization.Data.SqlServer;

internal static partial class OrganizationSqlServerSchemaValidator
{
    private static async Task<CronusFlowSchemaValidation> ValidateRowLevelSecurityAsync(
        SqlConnection connection,
        SqlTransaction? transaction,
        IModel model,
        CancellationToken cancellationToken)
    {
        var functionMatches = false;
        await using (var command = CreateCommand(
            connection,
            transaction,
            """
                SELECT CASE WHEN m.is_schema_bound = 1 THEN 1 ELSE 0 END, m.definition
                FROM sys.objects AS o
                JOIN sys.sql_modules AS m ON m.object_id = o.object_id
                WHERE o.name = @name
                  AND SCHEMA_NAME(o.schema_id) = @schema
                  AND o.type IN ('IF', 'TF');
                """,
            ("@name", OrganizationSqlServerSchemaObjects.PredicateFunctionName),
            ("@schema", SchemaName)))
        {
            await using var reader = await command.ExecuteReaderAsync(cancellationToken)
                .ConfigureAwait(false);
            if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                var isSchemaBound = !reader.IsDBNull(0)
                    && Convert.ToInt32(reader.GetValue(0), System.Globalization.CultureInfo.InvariantCulture) == 1;
                var definition = reader.IsDBNull(1) ? null : reader.GetString(1);
                functionMatches = isSchemaBound
                    && definition is not null
                    && FunctionDefinitionEquals(
                        definition,
                        OrganizationSqlServerSchemaObjects.PredicateFunctionSql);
            }
        }

        if (!functionMatches)
        {
            return CronusFlowSchemaValidation.Fail(
                "The required schema-bound tenant predicate function is missing or changed.");
        }

        var policyEnabled = false;
        await using (var command = CreateCommand(
            connection,
            transaction,
            """
                SELECT is_enabled
                FROM sys.security_policies
                WHERE name = @name AND SCHEMA_NAME(schema_id) = @schema;
                """,
            ("@name", OrganizationSqlServerSchemaObjects.TenantPolicyName),
            ("@schema", SchemaName)))
        {
            var result = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
            policyEnabled = result is not null && Convert.ToBoolean(result, System.Globalization.CultureInfo.InvariantCulture);
        }

        if (!policyEnabled)
        {
            return CronusFlowSchemaValidation.Fail(
                "The required tenant isolation security policy is missing or disabled.");
        }

        var actualPredicates = new HashSet<string>(StringComparer.Ordinal);
        await using (var command = CreateCommand(
            connection,
            transaction,
            """
                SELECT OBJECT_NAME(spr.target_object_id),
                       spr.predicate_type_desc,
                       spr.operation_desc,
                       spr.predicate_definition
                FROM sys.security_predicates AS spr
                JOIN sys.security_policies AS sp ON sp.object_id = spr.object_id
                WHERE sp.name = @name AND SCHEMA_NAME(sp.schema_id) = @schema;
                """,
            ("@name", OrganizationSqlServerSchemaObjects.TenantPolicyName),
            ("@schema", SchemaName)))
        {
            await using var reader = await command.ExecuteReaderAsync(cancellationToken)
                .ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                var table = reader.IsDBNull(0) ? string.Empty : reader.GetString(0);
                var type = reader.IsDBNull(1) ? string.Empty : reader.GetString(1);
                var operation = reader.IsDBNull(2) ? string.Empty : reader.GetString(2);
                var definition = reader.IsDBNull(3) ? string.Empty : reader.GetString(3);
                if (!TenantPredicateEquals(definition))
                {
                    return CronusFlowSchemaValidation.Fail(
                        $"The tenant isolation policy predicate is changed: {table}.");
                }

                actualPredicates.Add(PredicateKey(table, type, operation));
            }
        }

        var modelTables = model.GetEntityTypes()
            .Where(entityType => entityType.GetTableName() is not null)
            .ToArray();
        var tenantTables = modelTables
            .Where(entityType => !OrganizationSqlServerSchemaObjects.NonTenantTables.Contains(
                entityType.GetTableName()!,
                StringComparer.Ordinal))
            .ToArray();
        var missingDirectKey = tenantTables
            .Where(entityType => !entityType.GetProperties().Any(property =>
                !property.IsNullable
                && string.Equals(
                    property.GetColumnName(),
                    "organization_id",
                    StringComparison.OrdinalIgnoreCase)))
            .Select(entityType => entityType.GetTableName()!)
            .OrderBy(table => table, StringComparer.Ordinal)
            .ToArray();
        if (missingDirectKey.Length > 0)
        {
            return CronusFlowSchemaValidation.Fail(
                $"Organization tables lack a direct non-null organization_id column: {string.Join(", ", missingDirectKey)}.");
        }

        var expectedTables = tenantTables
            .Select(entityType => entityType.GetTableName()!)
            .ToHashSet(StringComparer.Ordinal);
        var expectedPredicates = new HashSet<string>(StringComparer.Ordinal);
        foreach (var table in expectedTables)
        {
            expectedPredicates.Add(PredicateKey(table, "FILTER", string.Empty));
            expectedPredicates.Add(PredicateKey(table, "BLOCK", "AFTER INSERT"));
            expectedPredicates.Add(PredicateKey(table, "BLOCK", "AFTER UPDATE"));
        }

        var missing = expectedPredicates.Except(actualPredicates, StringComparer.Ordinal).OrderBy(name => name).ToArray();
        var extra = actualPredicates.Except(expectedPredicates, StringComparer.Ordinal).OrderBy(name => name).ToArray();
        if (missing.Length > 0 || extra.Length > 0)
        {
            return CronusFlowSchemaValidation.Fail(
                $"The tenant isolation policy predicate set does not match the required tables (missing: {string.Join(", ", missing)}; extra: {string.Join(", ", extra)}).");
        }

        return CronusFlowSchemaValidation.Pass();
    }

    private static string PredicateKey(string table, string type, string operation)
    {
        var normalizedType = type.Trim().ToUpperInvariant();
        var normalizedOperation = normalizedType == "FILTER"
            ? string.Empty
            : operation.Trim().ToUpperInvariant();
        return $"{table}|{normalizedType}|{normalizedOperation}";
    }

    private static bool TenantPredicateEquals(string? definition)
    {
        if (string.IsNullOrWhiteSpace(definition))
        {
            return false;
        }

        var normalized = Regex.Replace(
            definition.Replace("[", string.Empty, StringComparison.Ordinal)
                .Replace("]", string.Empty, StringComparison.Ordinal),
            @"\s+",
            string.Empty);
        if (normalized.Length >= 2 && normalized[0] == '(' && normalized[^1] == ')')
        {
            normalized = normalized[1..^1];
        }

        var expected =
            $"dbo.{OrganizationSqlServerSchemaObjects.PredicateFunctionName}(organization_id)";
        return string.Equals(normalized, expected, StringComparison.OrdinalIgnoreCase);
    }
}
