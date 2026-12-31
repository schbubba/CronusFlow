using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using StoryForge.Data;

namespace StoryForge.Workforce.Data;

internal static class WorkforceSchemaObjects
{
    internal static Task<StoryForgeSchemaValidation> ValidateAsync(
        SqliteConnection connection,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        using var context = WorkforceModuleDatabase.CreateDbContext(connection.DataSource);
        return StoryForgeSqliteSchemaValidator.ValidateAsync(
            context.GetService<IDesignTimeModel>().Model,
            connection,
            WorkforceDbContext.SqliteSchemaExtensions,
            cancellationToken);
    }
}
