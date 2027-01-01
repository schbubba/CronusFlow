using Microsoft.EntityFrameworkCore;
using CronusFlow.Data;

namespace CronusFlow.Databases.Data;

internal sealed class DatabasesReadQueries : IDatabasesReadQueries
{
    private readonly DatabasesDbContext _context;

    public DatabasesReadQueries(DatabasesDbContext context)
    {
        _context = context;
    }

    public async Task<DatabasePageResult<DatabaseConnectionSummary>> ListConnectionsAsync(
        string organizationId,
        DatabaseConnectionListFilter filter,
        DatabasePageRequest page,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(filter);
        ArgumentNullException.ThrowIfNull(page);
        var org = DatabaseStoreRules.RequireOrganization(organizationId);
        var limit = page.NormalizedLimit;
        var offset = page.NormalizedOffset;
        _context.UseScope(DataScope.ForOrganization(org));
        var query = _context.Connections.AsNoTracking().Where(item => item.OrganizationId == org);
        if (!filter.IncludeDeleted)
        {
            query = query.Where(item => item.Status != DatabaseConnectionStatuses.Deleted);
        }

        var items = await query
            .OrderByDescending(item => item.UpdatedAt)
            .ThenBy(item => item.ConnectionId)
            .Skip(offset)
            .Take(limit + 1)
            .Select(item => new DatabaseConnectionSummary(
                item.OrganizationId,
                item.ConnectionId,
                item.Name,
                item.Engine,
                item.Status,
                item.Version,
                item.UpdatedAt))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var hasMore = items.Count > limit;
        if (hasMore)
        {
            items.RemoveAt(items.Count - 1);
        }

        return new DatabasePageResult<DatabaseConnectionSummary>(items, offset, limit, hasMore);
    }

    public async Task<DatabasePageResult<DatabaseSavedQuerySummary>> ListQueriesAsync(
        string organizationId,
        DatabaseSavedQueryListFilter filter,
        DatabasePageRequest page,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(filter);
        ArgumentNullException.ThrowIfNull(page);
        var org = DatabaseStoreRules.RequireOrganization(organizationId);
        var connectionId = filter.ConnectionId is null
            ? null
            : DatabaseStoreRules.RequireSafeId(filter.ConnectionId, "connectionId");
        var limit = page.NormalizedLimit;
        var offset = page.NormalizedOffset;
        _context.UseScope(DataScope.ForOrganization(org));
        var query = _context.SavedQueries.AsNoTracking().Where(item => item.OrganizationId == org);
        if (!filter.IncludeDeleted)
        {
            query = query.Where(item => item.Status != DatabaseQueryStatuses.Deleted);
        }

        if (connectionId is not null)
        {
            query = query.Where(item => item.ConnectionId == connectionId);
        }

        var items = await query
            .OrderByDescending(item => item.UpdatedAt)
            .ThenBy(item => item.QueryId)
            .Skip(offset)
            .Take(limit + 1)
            .Select(item => new DatabaseSavedQuerySummary(
                item.OrganizationId,
                item.QueryId,
                item.Name,
                item.ConnectionId,
                item.Status,
                item.PublishedVersion,
                item.ProjectId,
                item.RowVersion,
                item.UpdatedAt))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var hasMore = items.Count > limit;
        if (hasMore)
        {
            items.RemoveAt(items.Count - 1);
        }

        return new DatabasePageResult<DatabaseSavedQuerySummary>(items, offset, limit, hasMore);
    }

    public async Task<DatabasePageResult<DatabaseQueryVersionSummary>> ListVersionsAsync(
        string organizationId,
        string queryId,
        DatabasePageRequest page,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(page);
        var org = DatabaseStoreRules.RequireOrganization(organizationId);
        var query = DatabaseStoreRules.RequireSafeId(queryId, "queryId");
        var limit = page.NormalizedLimit;
        var offset = page.NormalizedOffset;
        _context.UseScope(DataScope.ForOrganization(org));
        var items = await _context.QueryVersions
            .AsNoTracking()
            .Where(item => item.OrganizationId == org && item.QueryId == query)
            .OrderByDescending(item => item.Version)
            .Skip(offset)
            .Take(limit + 1)
            .Select(item => new DatabaseQueryVersionSummary(
                item.OrganizationId,
                item.QueryId,
                item.Version,
                item.Status,
                item.ConnectionId,
                item.ProjectId,
                item.CreatedAt,
                item.PublishedAt,
                item.ArchivedAt))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var hasMore = items.Count > limit;
        if (hasMore)
        {
            items.RemoveAt(items.Count - 1);
        }

        return new DatabasePageResult<DatabaseQueryVersionSummary>(items, offset, limit, hasMore);
    }
}
