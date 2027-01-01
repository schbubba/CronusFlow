using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using CronusFlow.Data;

namespace CronusFlow.Databases.Data;

internal static class DatabasesSchemaObjects
{
    internal static string PublishedImmutableTriggerSql =>
        TriggerStatement("CREATE TRIGGER database_saved_query_versions_published_immutable");

    internal static string ArchivedImmutableTriggerSql =>
        TriggerStatement("CREATE TRIGGER database_saved_query_versions_archived_immutable");

    internal static string PublishedDeleteTriggerSql =>
        TriggerStatement("CREATE TRIGGER database_saved_query_versions_published_delete");

    internal static string PublishedRetargetTriggerSql =>
        TriggerStatement("CREATE TRIGGER database_saved_queries_published_retarget");

    internal static Task<CronusFlowSchemaValidation> ValidateAsync(
        SqliteConnection connection,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        using var context = DatabasesModuleDatabase.CreateDbContext(connection.DataSource);
        return CronusFlowSqliteSchemaValidator.ValidateAsync(
            context.GetService<IDesignTimeModel>().Model,
            connection,
            DatabasesDbContext.SqliteSchemaExtensions,
            cancellationToken);
    }

    private static string TriggerStatement(string prefix)
    {
        var statement = DatabasesDbContext.SqliteSchemaExtensions.FirstOrDefault(
            item => item.StartsWith(prefix, StringComparison.Ordinal));
        return statement
            ?? throw new InvalidOperationException($"The schema trigger '{prefix}' is missing.");
    }
}
