using Microsoft.EntityFrameworkCore;

namespace CronusFlow.Organization.Data;

internal sealed partial class OrganizationStructureRepository
{
    public async Task<OrganizationUnitRecord?> GetUnitAsync(
        string organizationId,
        string unitId,
        CancellationToken cancellationToken)
    {
        var org = OrganizationRules.RequireOrganizationId(organizationId);
        var id = OrganizationStructureRules.RequireUnitId(unitId);
        RequireOrganizationScope(org);
        var entity = await _context.Units
            .AsNoTracking()
            .SingleOrDefaultAsync(
                item => item.OrganizationId == org && item.UnitId == id,
                cancellationToken)
            .ConfigureAwait(false);
        return entity is null ? null : ToRecord(entity);
    }

    public async Task<IReadOnlyList<OrganizationUnitRecord>> ListUnitsAsync(
        string organizationId,
        bool includeArchived,
        CancellationToken cancellationToken)
    {
        var org = OrganizationRules.RequireOrganizationId(organizationId);
        RequireOrganizationScope(org);
        var query = _context.Units
            .AsNoTracking()
            .Where(item => item.OrganizationId == org);
        if (!includeArchived)
        {
            query = query.Where(item => item.Status == OrganizationUnitStatuses.Active);
        }

        var rows = await query
            .OrderBy(item => item.Name)
            .ThenBy(item => item.UnitId)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        return rows.Select(ToRecord).ToArray();
    }

    public async Task<IReadOnlyList<OrganizationUnitRecord>> GetSubtreeAsync(
        string organizationId,
        string unitId,
        bool includeArchived,
        CancellationToken cancellationToken)
    {
        var org = OrganizationRules.RequireOrganizationId(organizationId);
        var id = OrganizationStructureRules.RequireUnitId(unitId);
        RequireOrganizationScope(org);
        var closure = await _context.UnitClosure
            .AsNoTracking()
            .Where(item => item.OrganizationId == org && item.AncestorUnitId == id)
            .OrderBy(item => item.Depth)
            .ThenBy(item => item.DescendantUnitId)
            .Select(item => new { item.DescendantUnitId, item.Depth })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var ids = closure.Select(item => item.DescendantUnitId).ToArray();
        var units = await _context.Units
            .AsNoTracking()
            .Where(item => item.OrganizationId == org && ids.Contains(item.UnitId))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var byId = units.ToDictionary(item => item.UnitId, StringComparer.Ordinal);
        var result = new List<OrganizationUnitRecord>();
        foreach (var row in closure)
        {
            if (!byId.TryGetValue(row.DescendantUnitId, out var unit))
            {
                continue;
            }

            if (!includeArchived
                && !string.Equals(
                    unit.Status,
                    OrganizationUnitStatuses.Active,
                    StringComparison.Ordinal))
            {
                continue;
            }

            result.Add(ToRecord(unit));
        }

        return result;
    }

    public async Task<IReadOnlyList<OrganizationUnitRecord>> GetAncestorsAsync(
        string organizationId,
        string unitId,
        bool includeSelf,
        CancellationToken cancellationToken)
    {
        var org = OrganizationRules.RequireOrganizationId(organizationId);
        var id = OrganizationStructureRules.RequireUnitId(unitId);
        RequireOrganizationScope(org);
        var closure = await _context.UnitClosure
            .AsNoTracking()
            .Where(item => item.OrganizationId == org
                && item.DescendantUnitId == id
                && (includeSelf || item.AncestorUnitId != id))
            .OrderByDescending(item => item.Depth)
            .Select(item => item.AncestorUnitId)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        if (closure.Count == 0)
        {
            return [];
        }

        var units = await _context.Units
            .AsNoTracking()
            .Where(item => item.OrganizationId == org && closure.Contains(item.UnitId))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var byId = units.ToDictionary(item => item.UnitId, StringComparer.Ordinal);
        return closure
            .Where(byId.ContainsKey)
            .Select(idValue => ToRecord(byId[idValue]))
            .ToArray();
    }

    public async Task<OrganizationUnitRecord?> GetUnitAtDateAsync(
        string organizationId,
        string unitId,
        DateOnly date,
        CancellationToken cancellationToken)
    {
        var org = OrganizationRules.RequireOrganizationId(organizationId);
        var id = OrganizationStructureRules.RequireUnitId(unitId);
        RequireOrganizationScope(org);
        var row = await (
                from history in _context.UnitHistory.AsNoTracking()
                join unit in _context.Units.AsNoTracking()
                    on new { history.OrganizationId, history.UnitId }
                    equals new { unit.OrganizationId, unit.UnitId }
                where history.OrganizationId == org
                    && history.UnitId == id
                    && history.ValidFrom <= date
                    && (history.ValidTo == null || history.ValidTo > date)
                orderby history.ValidFrom descending, history.RecordedAt descending
                select new { history, unit })
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        return row is null ? null : ToSnapshotRecord(row.history, row.unit);
    }

    public async Task<IReadOnlyList<OrganizationUnitRecord>> ListUnitsAtDateAsync(
        string organizationId,
        DateOnly date,
        bool includeArchived,
        CancellationToken cancellationToken)
    {
        var org = OrganizationRules.RequireOrganizationId(organizationId);
        RequireOrganizationScope(org);
        var query =
            from history in _context.UnitHistory.AsNoTracking()
            join unit in _context.Units.AsNoTracking()
                on new { history.OrganizationId, history.UnitId }
                equals new { unit.OrganizationId, unit.UnitId }
            where history.OrganizationId == org
                && history.ValidFrom <= date
                && (history.ValidTo == null || history.ValidTo > date)
            select new { history, unit };
        if (!includeArchived)
        {
            query = query.Where(item => item.history.Status == OrganizationUnitStatuses.Active);
        }

        var rows = await query.ToListAsync(cancellationToken).ConfigureAwait(false);
        return rows.Select(item => ToSnapshotRecord(item.history, item.unit)).ToArray();
    }

    public async Task<IReadOnlyList<OrganizationUnitHistoryRecord>> GetHistoryAsync(
        string organizationId,
        string unitId,
        CancellationToken cancellationToken)
    {
        var org = OrganizationRules.RequireOrganizationId(organizationId);
        var id = OrganizationStructureRules.RequireUnitId(unitId);
        RequireOrganizationScope(org);
        var rows = await _context.UnitHistory
            .AsNoTracking()
            .Where(item => item.OrganizationId == org && item.UnitId == id)
            .OrderBy(item => item.ValidFrom)
            .ThenBy(item => item.RecordedAt)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        return rows.Select(ToHistoryRecord).ToArray();
    }

    private static OrganizationUnitRecord ToRecord(OrganizationUnitEntity entity) =>
        new(
            entity.UnitId,
            entity.OrganizationId,
            entity.ParentUnitId,
            entity.UnitType,
            entity.Name,
            entity.Code,
            entity.Description,
            entity.Status,
            entity.EffectiveFrom,
            entity.EffectiveTo,
            entity.SourceTemplateVersionId,
            entity.SourceTemplateElementKey,
            entity.CreatedAt,
            entity.UpdatedAt,
            entity.RowVersion);

    private static OrganizationUnitRecord ToSnapshotRecord(
        OrganizationUnitHistoryEntity history,
        OrganizationUnitEntity current) =>
        new(
            history.UnitId,
            history.OrganizationId,
            history.ParentUnitId,
            history.UnitType,
            history.Name,
            history.Code,
            current.Description,
            history.Status,
            current.EffectiveFrom,
            string.Equals(
                history.Status,
                OrganizationUnitStatuses.Archived,
                StringComparison.Ordinal)
                ? current.EffectiveTo
                : null,
            current.SourceTemplateVersionId,
            current.SourceTemplateElementKey,
            current.CreatedAt,
            history.RecordedAt,
            current.RowVersion);

    private static OrganizationUnitHistoryRecord ToHistoryRecord(
        OrganizationUnitHistoryEntity entity) =>
        new(
            entity.HistoryId,
            entity.OrganizationId,
            entity.UnitId,
            entity.ValidFrom,
            entity.ValidTo,
            entity.ParentUnitId,
            entity.UnitType,
            entity.Name,
            entity.Code,
            entity.Status,
            entity.ChangeReason,
            entity.ChangedByPrincipalId,
            entity.RecordedAt);
}
