using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using CronusFlow.Data;

namespace CronusFlow.Operations.Data;

internal static class OperationsSchemaObjects
{
    internal static Task<CronusFlowSchemaValidation> ValidateAsync(
        SqliteConnection connection,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        using var context = OperationsModuleDatabase.CreateDbContext(connection.DataSource);
        return CronusFlowSqliteSchemaValidator.ValidateAsync(
            context.GetService<IDesignTimeModel>().Model,
            connection,
            OperationsDbContext.SqliteSchemaExtensions,
            cancellationToken);
    }
}
