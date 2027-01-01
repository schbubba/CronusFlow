using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using CronusFlow.Data;

namespace CronusFlow.Reporting.Data;

internal static class ReportingSchemaObjects
{
    internal static Task<CronusFlowSchemaValidation> ValidateCurrentAsync(
        SqliteConnection connection,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        using var context = ReportingModuleDatabase.CreateDbContext(connection.DataSource);
        return CronusFlowSqliteSchemaValidator.ValidateAsync(
            context.GetService<IDesignTimeModel>().Model,
            connection,
            ReportingDbContext.SqliteSchemaExtensions,
            cancellationToken);
    }
}
