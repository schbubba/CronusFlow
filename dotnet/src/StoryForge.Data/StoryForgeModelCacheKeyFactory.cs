using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;

namespace StoryForge.Data;

/// <summary>
/// Keeps metadata models separate when the same module context is used with
/// different database providers in one process, such as SQLite and SQL Server.
/// </summary>
internal sealed class StoryForgeModelCacheKeyFactory : IModelCacheKeyFactory
{
    public object Create(DbContext context, bool designTime)
    {
        ArgumentNullException.ThrowIfNull(context);
        var provider = context.GetService<IDatabaseProvider>().Name;
        return (context.GetType(), provider, designTime);
    }
}
