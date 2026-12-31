using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using StoryForge.Data;

namespace StoryForge.Operations.Data;

internal static class OperationsSchemaObjects
{
    internal static Task<StoryForgeSchemaValidation> ValidateAsync(
        SqliteConnection connection,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        using var context = OperationsModuleDatabase.CreateDbContext(connection.DataSource);
        return StoryForgeSqliteSchemaValidator.ValidateAsync(
            context.GetService<IDesignTimeModel>().Model,
            connection,
            OperationsDbContext.SqliteSchemaExtensions,
            cancellationToken);
    }
}
