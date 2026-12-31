using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using StoryForge.Data;

namespace StoryForge.Organization.Data.SqlServer;

internal static partial class OrganizationSqlServerSchemaValidator
{
    private static async Task<StoryForgeSchemaValidation?> ValidateCheckConstraintsAsync(
        SqlConnection connection,
        SqlTransaction? transaction,
        IModel model,
        CancellationToken cancellationToken)
    {
        var actual = new Dictionary<(string Table, string Name), (string Definition, bool IsDisabled, bool IsNotTrusted)>();
        await using (var command = CreateCommand(
            connection,
            transaction,
            """
                SELECT OBJECT_NAME(cc.parent_object_id), cc.name, cc.definition,
                       cc.is_disabled, cc.is_not_trusted
                FROM sys.check_constraints AS cc
                JOIN sys.tables AS t ON t.object_id = cc.parent_object_id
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
                    reader.GetBoolean(3),
                    reader.GetBoolean(4));
            }
        }

        var expected = new HashSet<(string Table, string Name)>();
        foreach (var entityType in model.GetEntityTypes())
        {
            var table = entityType.GetTableName();
            if (table is null)
            {
                continue;
            }

            foreach (var check in entityType.GetCheckConstraints())
            {
                var name = check.Name;
                if (name is null)
                {
                    continue;
                }

                expected.Add((table, name));
                if (!actual.TryGetValue((table, name), out var value)
                    || value.IsDisabled
                    || value.IsNotTrusted
                    || !SqlEquals(value.Definition, check.Sql))
                {
                    return StoryForgeSchemaValidation.Fail(
                        $"A required check constraint is missing or changed: {table}.{name}.");
                }
            }
        }

        if (actual.Keys.Any(key => !expected.Contains(key)))
        {
            return StoryForgeSchemaValidation.Fail(
                "The schema check constraint set does not match the model.");
        }

        return null;
    }

    private static async Task<StoryForgeSchemaValidation?> ValidateTriggersAsync(
        SqlConnection connection,
        SqlTransaction? transaction,
        CancellationToken cancellationToken)
    {
        var actual = new Dictionary<string, (string Table, bool IsDisabled, string Definition)>(StringComparer.Ordinal);
        await using (var command = CreateCommand(
            connection,
            transaction,
            """
                SELECT tr.name, OBJECT_NAME(tr.parent_id), tr.is_disabled, m.definition
                FROM sys.triggers AS tr
                JOIN sys.sql_modules AS m ON m.object_id = tr.object_id
                JOIN sys.tables AS t ON t.object_id = tr.parent_id
                JOIN sys.schemas AS s ON s.schema_id = t.schema_id
                WHERE s.name = @schema AND t.is_ms_shipped = 0 AND tr.parent_class = 1;
                """,
            ("@schema", SchemaName)))
        {
            await using var reader = await command.ExecuteReaderAsync(cancellationToken)
                .ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                actual[reader.GetString(0)] = (
                    reader.GetString(1),
                    reader.GetBoolean(2),
                    reader.GetString(3));
            }
        }

        var expectedNames = OrganizationSqlServerSchemaObjects.Triggers
            .Select(trigger => trigger.Name)
            .ToHashSet(StringComparer.Ordinal);
        var missing = expectedNames.Except(actual.Keys, StringComparer.Ordinal).OrderBy(name => name).ToArray();
        var extra = actual.Keys.Except(expectedNames, StringComparer.Ordinal).OrderBy(name => name).ToArray();
        if (missing.Length > 0 || extra.Length > 0)
        {
            return StoryForgeSchemaValidation.Fail(
                $"The schema trigger set does not match the required triggers (missing: {string.Join(", ", missing)}; extra: {string.Join(", ", extra)}).");
        }

        foreach (var trigger in OrganizationSqlServerSchemaObjects.Triggers)
        {
            var value = actual[trigger.Name];
            if (value.IsDisabled
                || !string.Equals(value.Table, trigger.Table, StringComparison.Ordinal)
                || !TriggerDefinitionEquals(value.Definition, trigger.Sql))
            {
                return StoryForgeSchemaValidation.Fail(
                    $"A required trigger is missing or changed: {trigger.Name}.");
            }
        }

        return null;
    }
}
