using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using StoryForge.Data;

namespace StoryForge.Email.Data;

internal static class EmailSchemaObjects
{
    internal static Task<StoryForgeSchemaValidation> ValidateAsync(
        SqliteConnection connection,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        using var context = EmailModuleDatabase.CreateDbContext(connection.DataSource);
        return StoryForgeSqliteSchemaValidator.ValidateAsync(
            context.GetService<IDesignTimeModel>().Model,
            connection,
            EmailDbContext.SqliteSchemaExtensions,
            cancellationToken);
    }
}
