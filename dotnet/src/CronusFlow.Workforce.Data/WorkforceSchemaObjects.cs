using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using CronusFlow.Data;

namespace CronusFlow.Workforce.Data;

internal static class WorkforceSchemaObjects
{
    internal static Task<CronusFlowSchemaValidation> ValidateAsync(
        SqliteConnection connection,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        using var context = WorkforceModuleDatabase.CreateDbContext(connection.DataSource);
        return CronusFlowSqliteSchemaValidator.ValidateAsync(
            context.GetService<IDesignTimeModel>().Model,
            connection,
            WorkforceDbContext.SqliteSchemaExtensions,
            cancellationToken);
    }
}
