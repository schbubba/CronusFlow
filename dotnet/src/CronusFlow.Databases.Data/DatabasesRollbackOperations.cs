using System.Data;
using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using CronusFlow.Data;

namespace CronusFlow.Databases.Data;

/// <summary>
/// Reviewed raw SQL allowlist for rollback-only trigger management. Normal
/// repository operations never call this helper. The update runs inside the
/// caller's transaction between dropping and recreating the two strict
/// immutability triggers; a failure rolls back the trigger changes too.
/// </summary>
internal static class DatabasesRollbackOperations
{
    internal const string FileName = "DatabasesRollbackOperations.cs";

    internal static async Task RestoreVersionStateAsync(
        DatabasesDbContext context,
        string organizationId,
        string queryId,
        int version,
        string status,
        DateTimeOffset? publishedAt,
        DateTimeOffset? archivedAt,
        CancellationToken cancellationToken)
    {
        await using var transaction = context.Database.CurrentTransaction is null
            ? await context.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false)
            : null;
        var dbTransaction = context.Database.CurrentTransaction?.GetDbTransaction();
        var connection = context.Database.GetDbConnection();
        if (connection.State != ConnectionState.Open)
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        }

        var isPostgres = string.Equals(
            context.Database.ProviderName,
            "Npgsql.EntityFrameworkCore.PostgreSQL",
            StringComparison.Ordinal);
        var prefix = isPostgres ? "@" : "$";
        await ExecuteAsync(
            connection,
            dbTransaction,
            isPostgres
                ? """
                  DROP TRIGGER IF EXISTS database_saved_query_versions_published_immutable ON database_saved_query_versions;
                  DROP TRIGGER IF EXISTS database_saved_query_versions_archived_immutable ON database_saved_query_versions;
                  """
                : """
                  DROP TRIGGER IF EXISTS database_saved_query_versions_published_immutable;
                  DROP TRIGGER IF EXISTS database_saved_query_versions_archived_immutable;
                  """,
            cancellationToken).ConfigureAwait(false);
        await ExecuteAsync(
            connection,
            dbTransaction,
            $"""
            UPDATE database_saved_query_versions
            SET status = {prefix}status, published_at = {prefix}publishedAt, archived_at = {prefix}archivedAt
            WHERE organization_id = {prefix}organization AND query_id = {prefix}query
              AND version = {prefix}version;
            """,
            cancellationToken,
            ($"{prefix}organization", organizationId),
            ($"{prefix}query", queryId),
            ($"{prefix}version", version),
            ($"{prefix}status", status),
            ($"{prefix}publishedAt", publishedAt is null ? null : DatabaseStoreRules.Timestamp(publishedAt.Value)),
            ($"{prefix}archivedAt", archivedAt is null ? null : DatabaseStoreRules.Timestamp(archivedAt.Value)))
            .ConfigureAwait(false);
        await ExecuteAsync(
            connection,
            dbTransaction,
            isPostgres
                ? DatabasesPostgreSqlSchemaObjects.PublishedImmutableTriggerSql
                    + "\n\n"
                    + DatabasesPostgreSqlSchemaObjects.ArchivedImmutableTriggerSql
                : DatabasesSchemaObjects.PublishedImmutableTriggerSql
                    + ";\n\n"
                    + DatabasesSchemaObjects.ArchivedImmutableTriggerSql
                    + ";",
            cancellationToken).ConfigureAwait(false);
        if (transaction is not null)
        {
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task ExecuteAsync(
        DbConnection connection,
        DbTransaction? transaction,
        string sql,
        CancellationToken cancellationToken,
        params (string Name, object? Value)[] parameters)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            var parameter = command.CreateParameter();
            parameter.ParameterName = name;
            parameter.Value = value ?? DBNull.Value;
            command.Parameters.Add(parameter);
        }

        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}
