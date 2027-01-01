using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using CronusFlow.Data;

namespace CronusFlow.Webhooks.Data;

internal static class WebhooksSchemaObjects
{
    internal static Task<CronusFlowSchemaValidation> ValidateAsync(
        SqliteConnection connection,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        using var context = WebhooksModuleDatabase.CreateDbContext(connection.DataSource);
        return CronusFlowSqliteSchemaValidator.ValidateAsync(
            context.GetService<IDesignTimeModel>().Model,
            connection,
            WebhooksDbContext.SqliteSchemaExtensions,
            cancellationToken);
    }
}
