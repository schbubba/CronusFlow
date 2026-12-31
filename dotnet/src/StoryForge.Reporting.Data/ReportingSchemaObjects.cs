using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using StoryForge.Data;

namespace StoryForge.Reporting.Data;

internal static class ReportingSchemaObjects
{
    internal static Task<StoryForgeSchemaValidation> ValidateCurrentAsync(
        SqliteConnection connection,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        using var context = ReportingModuleDatabase.CreateDbContext(connection.DataSource);
        return StoryForgeSqliteSchemaValidator.ValidateAsync(
            context.GetService<IDesignTimeModel>().Model,
            connection,
            ReportingDbContext.SqliteSchemaExtensions,
            cancellationToken);
    }
}
