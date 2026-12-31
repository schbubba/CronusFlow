using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using StoryForge.Data;

namespace StoryForge.Organization.Data;

internal static class OrganizationSchemaObjects
{
    internal static Task<StoryForgeSchemaValidation> ValidateAsync(
        SqliteConnection connection,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        using var context = OrganizationModuleDatabase.CreateDbContext(connection.DataSource);
        return StoryForgeSqliteSchemaValidator.ValidateAsync(
            context.GetService<IDesignTimeModel>().Model,
            connection,
            OrganizationDbContext.SqliteSchemaExtensions,
            cancellationToken);
    }
}
