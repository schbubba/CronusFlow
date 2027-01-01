using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using CronusFlow.Data;

namespace CronusFlow.Calendar.Data;

internal static class CalendarSchemaObjects
{
    internal static Task<CronusFlowSchemaValidation> ValidateAsync(
        SqliteConnection connection,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        using var context = CalendarModuleDatabase.CreateDbContext(connection.DataSource);
        return CronusFlowSqliteSchemaValidator.ValidateAsync(
            context.GetService<IDesignTimeModel>().Model,
            connection,
            CalendarDbContext.SqliteSchemaExtensions,
            cancellationToken);
    }
}
