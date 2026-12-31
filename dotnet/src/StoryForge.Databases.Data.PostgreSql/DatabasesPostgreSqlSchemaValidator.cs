using System.Globalization;
using System.Text.RegularExpressions;
using Npgsql;
using StoryForge.Data;
using StoryForge.Data.PostgreSql;
using StoryForge.Databases.Data;

namespace StoryForge.Databases.Data.PostgreSql;

internal static class DatabasesPostgreSqlSchemaValidator
{
    internal static async Task<StoryForgeSchemaValidation> ValidateAsync(
        StoryForgePostgreSqlOptions options,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        await using var connection = new NpgsqlConnection(options.CreateConnectionString());
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        return await ValidateAsync(connection, cancellationToken).ConfigureAwait(false);
    }

    internal static async Task<StoryForgeSchemaValidation> ValidateAsync(
        NpgsqlConnection connection,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            foreach (var (table, columns) in DatabasesPostgreSqlSchemaObjects.RequiredColumns)
            {
                if (!await ExistsAsync(
                        connection,
                        "SELECT COUNT(*) FROM information_schema.tables WHERE table_schema = current_schema() AND table_name = @name;",
                        table,
                        cancellationToken).ConfigureAwait(false))
                {
                    return StoryForgeSchemaValidation.Fail(
                        $"A required table is missing: {table}.");
                }

                var actualColumns = new HashSet<string>(StringComparer.Ordinal);
                await using (var command = connection.CreateCommand())
                {
                    command.CommandText =
                        "SELECT column_name FROM information_schema.columns WHERE table_schema = current_schema() AND table_name = @table;";
                    command.Parameters.AddWithValue("@table", table);
                    await using var reader = await command.ExecuteReaderAsync(cancellationToken)
                        .ConfigureAwait(false);
                    while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                    {
                        actualColumns.Add(reader.GetString(0));
                    }
                }

                foreach (var column in columns)
                {
                    if (!actualColumns.Contains(column))
                    {
                        return StoryForgeSchemaValidation.Fail(
                            $"A required column is missing: {table}.{column}.");
                    }
                }
            }

            foreach (var (index, fragments) in DatabasesPostgreSqlSchemaObjects.RequiredIndexes)
            {
                var definition = await ScalarAsync(
                        connection,
                        "SELECT indexdef FROM pg_indexes WHERE schemaname = current_schema() AND indexname = @name;",
                        index,
                        cancellationToken)
                    .ConfigureAwait(false);
                if (definition is null
                    || fragments.Any(fragment => !Normalize(definition).Contains(
                        Normalize(fragment),
                        StringComparison.OrdinalIgnoreCase)))
                {
                    return StoryForgeSchemaValidation.Fail(
                        $"A required index is missing or changed: {index}.");
                }
            }

            foreach (var trigger in DatabasesPostgreSqlSchemaObjects.RequiredTriggerNames)
            {
                if (!await ExistsAsync(
                        connection,
                        "SELECT COUNT(*) FROM pg_trigger t JOIN pg_class c ON c.oid = t.tgrelid JOIN pg_namespace n ON n.oid = c.relnamespace WHERE n.nspname = current_schema() AND NOT t.tgisinternal AND t.tgname = @name;",
                        trigger,
                        cancellationToken).ConfigureAwait(false))
                {
                    return StoryForgeSchemaValidation.Fail(
                        $"A required trigger is missing or changed: {trigger}.");
                }
            }

            foreach (var function in DatabasesPostgreSqlSchemaObjects.RequiredFunctionNames)
            {
                if (!await ExistsAsync(
                        connection,
                        "SELECT COUNT(*) FROM pg_proc p JOIN pg_namespace n ON n.oid = p.pronamespace WHERE n.nspname = current_schema() AND p.proname = @name;",
                        function,
                        cancellationToken).ConfigureAwait(false))
                {
                    return StoryForgeSchemaValidation.Fail(
                        $"A required trigger function is missing: {function}.");
                }
            }

            return StoryForgeSchemaValidation.Pass();
        }
        catch (PostgresException)
        {
            return StoryForgeSchemaValidation.Fail("The database schema could not be read.");
        }
        catch (NpgsqlException)
        {
            return StoryForgeSchemaValidation.Fail("The database schema could not be read.");
        }
    }

    private static string Normalize(string sql) =>
        Regex.Replace(sql, @"\s+", " ").Trim();

    private static async Task<bool> ExistsAsync(
        NpgsqlConnection connection,
        string sql,
        string name,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.Parameters.AddWithValue("@name", name);
        var count = Convert.ToInt64(
            await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false),
            CultureInfo.InvariantCulture);
        return count > 0;
    }

    private static async Task<string?> ScalarAsync(
        NpgsqlConnection connection,
        string sql,
        string name,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.Parameters.AddWithValue("@name", name);
        return Convert.ToString(
            await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false),
            CultureInfo.InvariantCulture);
    }
}
