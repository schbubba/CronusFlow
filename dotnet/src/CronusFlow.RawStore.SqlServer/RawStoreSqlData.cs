using System.Data;
using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.Data.SqlClient;

namespace CronusFlow.RawStore.SqlServer;

internal static class RawStoreSqlData
{
    public static string Quote(string identifier) =>
        "[" + identifier.Replace("]", "]]", StringComparison.Ordinal) + "]";

    public static async Task<List<JsonObject>> ReadRowsAsync(
        SqlConnection connection,
        SqlTransaction transaction,
        string table,
        string whereClause,
        IReadOnlyDictionary<string, object?>? parameters,
        CancellationToken cancellationToken)
    {
        var definition = RawStoreSqlServerCatalogue.Find(table);
        var columns = string.Join(", ", definition.Columns.Select(column => Quote(column.Name)));
        var orderBy = definition.Indexes
            .Single(index => index.Kind == RawStoreIndexKind.PrimaryKey)
            .KeyColumns;
        var orderSql = string.Join(", ", orderBy.Select(column => Quote(column)));
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText =
            $"SELECT {columns} FROM dbo.{Quote(table)} WHERE {whereClause} ORDER BY {orderSql};";
        AddParameters(command, parameters);
        var rows = new List<JsonObject>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var row = new JsonObject();
            for (var index = 0; index < definition.Columns.Length; index++)
            {
                var column = definition.Columns[index];
                row[column.Name] = ToJsonValue(reader, index, column);
            }

            rows.Add(row);
        }

        return rows;
    }

    public static async Task<int> InsertRowsAsync(
        SqlConnection connection,
        SqlTransaction transaction,
        string table,
        IReadOnlyList<JsonObject> rows,
        CancellationToken cancellationToken)
    {
        if (rows.Count == 0)
        {
            return 0;
        }

        var definition = RawStoreSqlServerCatalogue.Find(table);
        var identity = definition.Columns.SingleOrDefault(column => column.Identity);
        if (identity is not null && rows.Any(row => row.ContainsKey(identity.Name)) &&
            !rows.All(row => row.ContainsKey(identity.Name)))
        {
            throw new InvalidOperationException(
                $"Archive rows for '{table}' must all include or all omit identity column '{identity.Name}'.");
        }

        var insertIdentity = identity is not null && rows.All(row => row.ContainsKey(identity.Name));
        if (insertIdentity)
        {
            await ExecuteAsync(
                    connection,
                    transaction,
                    $"SET IDENTITY_INSERT dbo.{Quote(table)} ON;",
                    cancellationToken)
                .ConfigureAwait(false);
        }

        try
        {
            var inserted = 0;
            foreach (var row in rows)
            {
                var columns = definition.Columns
                    .Where(column => row.ContainsKey(column.Name))
                    .ToArray();
                if (columns.Length == 0)
                {
                    throw new InvalidOperationException($"Archive row for '{table}' has no known columns.");
                }

                await using var command = connection.CreateCommand();
                command.Transaction = transaction;
                var names = string.Join(", ", columns.Select(column => Quote(column.Name)));
                var values = string.Join(", ", columns.Select((_, index) => $"@p{index}"));
                command.CommandText =
                    $"INSERT INTO dbo.{Quote(table)} ({names}) VALUES ({values});";
                for (var index = 0; index < columns.Length; index++)
                {
                    var column = columns[index];
                    var node = row[column.Name];
                    command.Parameters.AddWithValue(
                        $"@p{index}",
                        ToSqlValue(node, column) ?? DBNull.Value);
                }

                await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                inserted += 1;
            }

            return inserted;
        }
        finally
        {
            if (insertIdentity)
            {
                await ExecuteAsync(
                        connection,
                        transaction,
                        $"SET IDENTITY_INSERT dbo.{Quote(table)} OFF;",
                        CancellationToken.None)
                    .ConfigureAwait(false);
            }
        }
    }

    public static async Task<int> DeleteRowsAsync(
        SqlConnection connection,
        SqlTransaction transaction,
        string table,
        string whereClause,
        IReadOnlyDictionary<string, object?>? parameters,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"DELETE FROM dbo.{Quote(table)} WHERE {whereClause};";
        AddParameters(command, parameters);
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public static async Task<long> ScalarLongAsync(
        SqlConnection connection,
        SqlTransaction transaction,
        string sql,
        IReadOnlyDictionary<string, object?>? parameters,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        AddParameters(command, parameters);
        var value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return value is null or DBNull ? 0L : Convert.ToInt64(value, System.Globalization.CultureInfo.InvariantCulture);
    }

    public static async Task<int> ExecuteAsync(
        SqlConnection connection,
        SqlTransaction transaction,
        string sql,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static void AddParameters(
        SqlCommand command,
        IReadOnlyDictionary<string, object?>? parameters)
    {
        if (parameters is null)
        {
            return;
        }

        foreach (var pair in parameters)
        {
            command.Parameters.AddWithValue(pair.Key, pair.Value ?? DBNull.Value);
        }
    }

    private static JsonNode? ToJsonValue(
        SqlDataReader reader,
        int index,
        RawStoreColumnDefinition column)
    {
        if (reader.IsDBNull(index))
        {
            return null;
        }

        return column.Storage switch
        {
            RawStoreColumnStorage.Nvarchar or RawStoreColumnStorage.NvarcharMax =>
                JsonValue.Create(reader.GetString(index)),
            RawStoreColumnStorage.Int => JsonValue.Create(reader.GetInt32(index)),
            RawStoreColumnStorage.Bigint => JsonValue.Create(reader.GetInt64(index)),
            RawStoreColumnStorage.Real => JsonValue.Create((double)reader.GetFloat(index)),
            RawStoreColumnStorage.Binary =>
                JsonValue.Create(Convert.ToBase64String((byte[])reader.GetValue(index))),
            _ => throw new InvalidOperationException($"Unsupported column storage for {column.Name}."),
        };
    }

    private static object? ToSqlValue(JsonNode? node, RawStoreColumnDefinition column)
    {
        if (node is null)
        {
            return null;
        }

        var value = node.AsValue();
        var text = node.ToJsonString();
        return column.Storage switch
        {
            RawStoreColumnStorage.Nvarchar or RawStoreColumnStorage.NvarcharMax => value.GetValue<string>(),
            RawStoreColumnStorage.Int => int.Parse(text, NumberStyles.Integer, CultureInfo.InvariantCulture),
            RawStoreColumnStorage.Bigint => long.Parse(text, NumberStyles.Integer, CultureInfo.InvariantCulture),
            RawStoreColumnStorage.Real => float.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture),
            RawStoreColumnStorage.Binary => Convert.FromBase64String(value.GetValue<string>()),
            _ => throw new InvalidOperationException($"Unsupported column storage for {column.Name}."),
        };
    }
}
