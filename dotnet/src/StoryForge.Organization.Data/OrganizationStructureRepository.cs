using System.Globalization;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using StoryForge.Data;

namespace StoryForge.Organization.Data;

internal sealed class OrganizationStructureRepository :
    IOrganizationUnitRepository,
    IOrganizationRelationshipRepository
{
    private readonly OrganizationDbContext _context;
    private readonly TrustedDataScopeSource _trustedScopes;

    public OrganizationStructureRepository(
        OrganizationDbContext context,
        TrustedDataScopeSource? trustedScopes = null)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
        _trustedScopes = trustedScopes ?? OrganizationModuleDatabase.CreateHostTrustedScopeSource();
    }

    public async Task<OrganizationUnitRecord> CreateUnitAsync(
        OrganizationUnitCreate create,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(create);
        var organizationId = OrganizationRules.RequireOrganizationId(create.OrganizationId);
        var parentUnitId = OrganizationStructureRules.NormalizeParentUnitId(
            create.ParentUnitId);
        var unitType = OrganizationStructureRules.RequireUnitType(create.UnitType);
        var name = OrganizationStructureRules.RequireName(create.Name);
        var code = OrganizationStructureRules.NormalizeCode(create.Code);
        var description = OrganizationStructureRules.NormalizeDescription(
            create.Description);
        var effectiveFrom = OrganizationStructureRules.RequireDate(
            create.EffectiveFrom,
            "effectiveFrom");
        var principalId = OrganizationStructureRules.RequirePrincipalId(
            create.ChangedByPrincipalId);
        var changeReason = OrganizationStructureRules.NormalizeChangeReason(
            create.ChangeReason);
        RequireOrganizationScope(organizationId);
        return await InTransactionAsync(async () =>
        {
            var parentDepth = 0;
            if (parentUnitId is not null)
            {
                var parent = await _context.Units
                    .AsNoTracking()
                    .SingleOrDefaultAsync(
                        item => item.OrganizationId == organizationId
                            && item.UnitId == parentUnitId,
                        cancellationToken)
                    .ConfigureAwait(false)
                    ?? throw new OrganizationNotFoundException(
                        $"Parent unit '{parentUnitId}' was not found.",
                        OrganizationStructureErrorCodes.UnitParentNotFound);
                if (!string.Equals(
                        parent.Status,
                        OrganizationUnitStatuses.Active,
                        StringComparison.Ordinal))
                {
                    throw new OrganizationConflictException(
                        "An archived unit cannot be the parent of a new unit.",
                        OrganizationStructureErrorCodes.UnitArchived);
                }

                var maxDepth = await _context.UnitClosure
                    .AsNoTracking()
                    .Where(item => item.OrganizationId == organizationId
                        && item.DescendantUnitId == parentUnitId)
                    .MaxAsync(item => (int?)item.Depth, cancellationToken)
                    .ConfigureAwait(false);
                parentDepth = (maxDepth ?? 0) + 1;
            }

            if (parentDepth > OrganizationStructureLimits.MaxDepthEdges)
            {
                throw new OrganizationConflictException(
                    "The unit would exceed the maximum hierarchy depth of 20 levels.",
                    OrganizationStructureErrorCodes.UnitDepthExceeded);
            }

            var entity = new OrganizationUnitEntity
            {
                UnitId = OrganizationStructureRules.NewUnitId(),
                OrganizationId = organizationId,
                ParentUnitId = parentUnitId,
                UnitType = unitType,
                Name = name,
                NameNormalized = OrganizationStructureRules.NormalizeName(name),
                Code = code,
                Description = description,
                Status = OrganizationUnitStatuses.Active,
                EffectiveFrom = effectiveFrom,
                EffectiveTo = null,
                CreatedAt = now,
                UpdatedAt = now,
                RowVersion = 1,
            };
            _context.Units.Add(entity);
            await SaveUnitAsync(
                    cancellationToken,
                    "An active sibling unit with this name or code already exists.")
                .ConfigureAwait(false);

            var closure = new List<OrganizationUnitClosureEntity>
            {
                new()
                {
                    OrganizationId = organizationId,
                    AncestorUnitId = entity.UnitId,
                    DescendantUnitId = entity.UnitId,
                    Depth = 0,
                },
            };
            if (parentUnitId is not null)
            {
                var parentAncestors = await _context.UnitClosure
                    .AsNoTracking()
                    .Where(item => item.OrganizationId == organizationId
                        && item.DescendantUnitId == parentUnitId)
                    .Select(item => new { item.AncestorUnitId, item.Depth })
                    .ToListAsync(cancellationToken)
                    .ConfigureAwait(false);
                foreach (var ancestor in parentAncestors)
                {
                    var depth = checked(ancestor.Depth + 1);
                    if (depth > OrganizationStructureLimits.MaxDepthEdges)
                    {
                        throw new OrganizationConflictException(
                            "The unit would exceed the maximum hierarchy depth of 20 levels.",
                            OrganizationStructureErrorCodes.UnitDepthExceeded);
                    }

                    closure.Add(new OrganizationUnitClosureEntity
                    {
                        OrganizationId = organizationId,
                        AncestorUnitId = ancestor.AncestorUnitId,
                        DescendantUnitId = entity.UnitId,
                        Depth = depth,
                    });
                }
            }

            _context.UnitClosure.AddRange(closure);
            _context.UnitHistory.Add(new OrganizationUnitHistoryEntity
            {
                HistoryId = OrganizationStructureRules.NewHistoryId(),
                OrganizationId = organizationId,
                UnitId = entity.UnitId,
                ValidFrom = effectiveFrom,
                ValidTo = null,
                ParentUnitId = parentUnitId,
                UnitType = unitType,
                Name = name,
                Code = code,
                Status = OrganizationUnitStatuses.Active,
                ChangeReason = changeReason,
                ChangedByPrincipalId = principalId,
                RecordedAt = now,
            });
            await _context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return ToRecord(entity);
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task<OrganizationUnitRecord?> UpdateUnitAsync(
        OrganizationUnitUpdate update,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(update);
        var organizationId = OrganizationRules.RequireOrganizationId(update.OrganizationId);
        var unitId = OrganizationStructureRules.RequireUnitId(update.UnitId);
        var unitType = OrganizationStructureRules.RequireUnitType(update.UnitType);
        var name = OrganizationStructureRules.RequireName(update.Name);
        var code = OrganizationStructureRules.NormalizeCode(update.Code);
        var description = OrganizationStructureRules.NormalizeDescription(
            update.Description);
        var effectiveDate = OrganizationStructureRules.RequireDate(
            update.EffectiveFrom,
            "effectiveFrom");
        var principalId = OrganizationStructureRules.RequirePrincipalId(
            update.ChangedByPrincipalId);
        var rowVersion = OrganizationStructureRules.RequireRowVersion(
            update.ExpectedRowVersion,
            "expectedRowVersion");
        var changeReason = OrganizationStructureRules.NormalizeChangeReason(
            update.ChangeReason);
        RequireOrganizationScope(organizationId);
        return await InTransactionAsync(async () =>
        {
            var entity = await _context.Units
                .SingleOrDefaultAsync(
                    item => item.OrganizationId == organizationId && item.UnitId == unitId,
                    cancellationToken)
                .ConfigureAwait(false);
            if (entity is null)
            {
                return null;
            }

            EnsureWritableActive(entity, rowVersion);
            entity.UnitType = unitType;
            entity.Name = name;
            entity.NameNormalized = OrganizationStructureRules.NormalizeName(name);
            entity.Code = code;
            entity.Description = description;
            entity.UpdatedAt = now;
            entity.RowVersion = checked(rowVersion + 1);
            await ApplyHistoryAsync(
                    entity,
                    effectiveDate,
                    now,
                    principalId,
                    changeReason,
                    cancellationToken)
                .ConfigureAwait(false);
            await SaveUnitAsync(
                    cancellationToken,
                    "Another active sibling unit already uses this name or code.")
                .ConfigureAwait(false);
            return ToRecord(entity);
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task<OrganizationUnitRecord?> MoveUnitAsync(
        OrganizationUnitMove move,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(move);
        var organizationId = OrganizationRules.RequireOrganizationId(move.OrganizationId);
        var unitId = OrganizationStructureRules.RequireUnitId(move.UnitId);
        var newParentId = OrganizationStructureRules.NormalizeParentUnitId(
            move.NewParentUnitId);
        var effectiveDate = OrganizationStructureRules.RequireDate(
            move.EffectiveFrom,
            "effectiveFrom");
        var principalId = OrganizationStructureRules.RequirePrincipalId(
            move.ChangedByPrincipalId);
        var rowVersion = OrganizationStructureRules.RequireRowVersion(
            move.ExpectedRowVersion,
            "expectedRowVersion");
        var changeReason = OrganizationStructureRules.NormalizeChangeReason(
            move.ChangeReason);
        RequireOrganizationScope(organizationId);
        return await InTransactionAsync(async () =>
        {
            var entity = await _context.Units
                .SingleOrDefaultAsync(
                    item => item.OrganizationId == organizationId && item.UnitId == unitId,
                    cancellationToken)
                .ConfigureAwait(false);
            if (entity is null)
            {
                return null;
            }

            EnsureWritableActive(entity, rowVersion);
            var closure = await _context.UnitClosure
                .AsNoTracking()
                .Where(item => item.OrganizationId == organizationId)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);
            var subtreeDepths = closure
                .Where(item => item.AncestorUnitId == unitId)
                .ToDictionary(item => item.DescendantUnitId, item => item.Depth, StringComparer.Ordinal);
            if (!subtreeDepths.ContainsKey(unitId))
            {
                subtreeDepths[unitId] = 0;
            }

            var subtreeIds = subtreeDepths.Keys.ToArray();
            List<(string AncestorId, int Depth)> newAncestors = [];
            if (newParentId is not null)
            {
                if (string.Equals(newParentId, unitId, StringComparison.Ordinal)
                    || subtreeDepths.ContainsKey(newParentId))
                {
                    throw new OrganizationConflictException(
                        "A unit cannot be moved into itself or one of its descendants.",
                        OrganizationStructureErrorCodes.UnitCycle);
                }

                var parent = await _context.Units
                    .AsNoTracking()
                    .SingleOrDefaultAsync(
                        item => item.OrganizationId == organizationId
                            && item.UnitId == newParentId,
                        cancellationToken)
                    .ConfigureAwait(false)
                    ?? throw new OrganizationNotFoundException(
                        $"Parent unit '{newParentId}' was not found.",
                        OrganizationStructureErrorCodes.UnitParentNotFound);
                if (!string.Equals(
                        parent.Status,
                        OrganizationUnitStatuses.Active,
                        StringComparison.Ordinal))
                {
                    throw new OrganizationConflictException(
                        "An archived unit cannot be the parent of a move.",
                        OrganizationStructureErrorCodes.UnitArchived);
                }

                newAncestors = closure
                    .Where(item => item.DescendantUnitId == newParentId)
                    .Select(item => (item.AncestorUnitId, item.Depth))
                    .OrderBy(item => item.Depth)
                    .ToList();
                if (!newAncestors.Any(item =>
                        string.Equals(item.AncestorId, newParentId, StringComparison.Ordinal)))
                {
                    newAncestors.Add((newParentId, 0));
                }
            }

            var parentRootDepth = newAncestors.Count == 0
                ? -1
                : newAncestors.Max(item => item.Depth);
            var subtreeMaxDepth = subtreeDepths.Values.Max();
            var newMaxDepth = parentRootDepth < 0
                ? subtreeMaxDepth
                : checked(parentRootDepth + 1 + subtreeMaxDepth);
            if (newMaxDepth > OrganizationStructureLimits.MaxDepthEdges)
            {
                throw new OrganizationConflictException(
                    "The move would exceed the maximum hierarchy depth of 20 levels.",
                    OrganizationStructureErrorCodes.UnitDepthExceeded);
            }

            // Remove closure rows that link the moved subtree to ancestors
            // outside the subtree; internal subtree rows are unchanged.
            var subtreeSet = subtreeIds.ToHashSet(StringComparer.Ordinal);
            var oldOutsideRows = closure
                .Where(item => subtreeSet.Contains(item.DescendantUnitId)
                    && !subtreeSet.Contains(item.AncestorUnitId))
                .ToArray();
            if (oldOutsideRows.Length > 0)
            {
                var oldAncestorIds = oldOutsideRows
                    .Select(item => item.AncestorUnitId)
                    .Distinct(StringComparer.Ordinal)
                    .ToArray();
                await _context.UnitClosure
                    .Where(item => item.OrganizationId == organizationId
                        && oldAncestorIds.Contains(item.AncestorUnitId)
                        && subtreeIds.Contains(item.DescendantUnitId))
                    .ExecuteDeleteAsync(cancellationToken)
                    .ConfigureAwait(false);
            }

            foreach (var ancestor in newAncestors)
            {
                foreach (var (descendantId, depth) in subtreeDepths)
                {
                    var newDepth = checked(ancestor.Depth + 1 + depth);
                    if (newDepth > OrganizationStructureLimits.MaxDepthEdges)
                    {
                        throw new OrganizationConflictException(
                            "The move would exceed the maximum hierarchy depth of 20 levels.",
                            OrganizationStructureErrorCodes.UnitDepthExceeded);
                    }

                    _context.UnitClosure.Add(new OrganizationUnitClosureEntity
                    {
                        OrganizationId = organizationId,
                        AncestorUnitId = ancestor.AncestorId,
                        DescendantUnitId = descendantId,
                        Depth = newDepth,
                    });
                }
            }

            entity.ParentUnitId = newParentId;
            entity.UpdatedAt = now;
            entity.RowVersion = checked(rowVersion + 1);
            await ApplyHistoryAsync(
                    entity,
                    effectiveDate,
                    now,
                    principalId,
                    changeReason,
                    cancellationToken)
                .ConfigureAwait(false);
            await SaveUnitAsync(
                    cancellationToken,
                    "The unit move conflicts with another active unit or concurrent change.")
                .ConfigureAwait(false);
            return ToRecord(entity);
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task<OrganizationUnitRecord?> ArchiveUnitAsync(
        OrganizationUnitArchive archive,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(archive);
        var organizationId = OrganizationRules.RequireOrganizationId(
            archive.OrganizationId);
        var unitId = OrganizationStructureRules.RequireUnitId(archive.UnitId);
        var effectiveTo = OrganizationStructureRules.RequireDate(
            archive.EffectiveFrom,
            "effectiveFrom");
        var principalId = OrganizationStructureRules.RequirePrincipalId(
            archive.ChangedByPrincipalId);
        var rowVersion = OrganizationStructureRules.RequireRowVersion(
            archive.ExpectedRowVersion,
            "expectedRowVersion");
        var changeReason = OrganizationStructureRules.NormalizeChangeReason(
            archive.ChangeReason);
        RequireOrganizationScope(organizationId);
        return await InTransactionAsync(async () =>
        {
            var entity = await _context.Units
                .SingleOrDefaultAsync(
                    item => item.OrganizationId == organizationId && item.UnitId == unitId,
                    cancellationToken)
                .ConfigureAwait(false);
            if (entity is null)
            {
                return null;
            }

            EnsureWritableActive(entity, rowVersion);
            var hasActiveChildren = await _context.Units
                .AsNoTracking()
                .AnyAsync(
                    item => item.OrganizationId == organizationId
                        && item.ParentUnitId == unitId
                        && item.Status == OrganizationUnitStatuses.Active,
                    cancellationToken)
                .ConfigureAwait(false);
            if (hasActiveChildren)
            {
                throw new OrganizationConflictException(
                    "Move or archive the active child units before archiving this unit.",
                    OrganizationStructureErrorCodes.UnitHasChildren);
            }

            if (effectiveTo <= entity.EffectiveFrom)
            {
                throw new OrganizationValidationException(
                    "The archival date must be later than the unit effectiveFrom date.",
                    OrganizationStructureErrorCodes.UnitEffectiveDate);
            }

            entity.Status = OrganizationUnitStatuses.Archived;
            entity.EffectiveTo = effectiveTo;
            entity.UpdatedAt = now;
            entity.RowVersion = checked(rowVersion + 1);
            await ApplyHistoryAsync(
                    entity,
                    effectiveTo,
                    now,
                    principalId,
                    changeReason,
                    cancellationToken)
                .ConfigureAwait(false);
            await SaveUnitAsync(
                    cancellationToken,
                    "The unit archive conflicts with a concurrent change.")
                .ConfigureAwait(false);
            return ToRecord(entity);
        }, cancellationToken).ConfigureAwait(false);
    }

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

    public async Task<OrganizationRelationshipRecord> CreateRelationshipAsync(
        OrganizationRelationshipCreate create,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(create);
        var organizationId = OrganizationRules.RequireOrganizationId(create.OrganizationId);
        var targetId = OrganizationRules.RequireOrganizationId(create.TargetOrganizationId);
        if (string.Equals(organizationId, targetId, StringComparison.Ordinal))
        {
            throw new OrganizationValidationException(
                "An organization cannot have a relationship with itself.",
                OrganizationStructureErrorCodes.RelationshipSelf);
        }

        var relationshipType = OrganizationStructureRules.RequireRelationshipType(
            create.RelationshipType);
        var effectiveFrom = OrganizationStructureRules.RequireDate(
            create.EffectiveFrom,
            "effectiveFrom");
        OrganizationStructureRules.RequireDateOrder(
            effectiveFrom,
            create.EffectiveTo,
            OrganizationStructureErrorCodes.RelationshipEffectiveDate);
        var notes = OrganizationStructureRules.NormalizeNotes(create.Notes);
        RequireOrganizationScope(organizationId);
        return await InTransactionAsync(async () =>
        {
            if (!await TargetOrganizationExistsAsync(targetId, cancellationToken)
                    .ConfigureAwait(false))
            {
                throw new OrganizationNotFoundException(
                    $"Target organization '{targetId}' was not found.",
                    OrganizationStructureErrorCodes.RelationshipTargetNotFound);
            }

            var duplicate = await _context.Relationships
                .AsNoTracking()
                .AnyAsync(
                    item => item.OrganizationId == organizationId
                        && item.TargetOrganizationId == targetId
                        && item.RelationshipType == relationshipType
                        && item.Status == OrganizationRelationshipStatuses.Active,
                    cancellationToken)
                .ConfigureAwait(false);
            if (duplicate)
            {
                throw new OrganizationConflictException(
                    "An active relationship of this type already exists between these organizations.",
                    OrganizationStructureErrorCodes.RelationshipAlreadyExists);
            }

            var entity = new OrganizationRelationshipEntity
            {
                RelationshipId = OrganizationStructureRules.NewRelationshipId(),
                OrganizationId = organizationId,
                TargetOrganizationId = targetId,
                RelationshipType = relationshipType,
                EffectiveFrom = effectiveFrom,
                EffectiveTo = create.EffectiveTo,
                Status = OrganizationRelationshipStatuses.Active,
                Notes = notes,
                CreatedAt = now,
                UpdatedAt = now,
                RowVersion = 1,
            };
            _context.Relationships.Add(entity);
            await SaveRelationshipAsync(
                    cancellationToken,
                    "An active relationship of this type already exists between these organizations.",
                    OrganizationStructureErrorCodes.RelationshipAlreadyExists)
                .ConfigureAwait(false);
            return ToRecord(entity);
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task<OrganizationRelationshipRecord?> EndRelationshipAsync(
        OrganizationRelationshipEnd end,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(end);
        var organizationId = OrganizationRules.RequireOrganizationId(end.OrganizationId);
        var relationshipId = OrganizationStructureRules.RequireRelationshipId(
            end.RelationshipId);
        var effectiveTo = OrganizationStructureRules.RequireDate(
            end.EffectiveTo,
            "effectiveTo");
        var expectedRowVersion = OrganizationStructureRules.RequireRowVersion(
            end.ExpectedRowVersion,
            "rowVersion");

        RequireOrganizationScope(organizationId);
        return await InTransactionAsync(async () =>
        {
            var entity = await _context.Relationships
                .SingleOrDefaultAsync(
                    item => item.OrganizationId == organizationId
                        && item.RelationshipId == relationshipId,
                    cancellationToken)
                .ConfigureAwait(false);
            if (entity is null)
            {
                return null;
            }

            if (!string.Equals(
                    entity.Status,
                    OrganizationRelationshipStatuses.Active,
                    StringComparison.Ordinal))
            {
                throw new OrganizationConflictException(
                    "The relationship has already ended.",
                    OrganizationStructureErrorCodes.RelationshipEnded);
            }

            if (entity.RowVersion != expectedRowVersion)
            {
                throw new OrganizationConflictException(
                    "The relationship changed since it was read.",
                    OrganizationErrorCodes.RowVersionConflict);
            }

            if (effectiveTo <= entity.EffectiveFrom)
            {
                throw new OrganizationValidationException(
                    "effectiveTo must be later than effectiveFrom.",
                    OrganizationStructureErrorCodes.RelationshipEffectiveDate);
            }

            entity.Status = OrganizationRelationshipStatuses.Ended;
            entity.EffectiveTo = effectiveTo;
            entity.UpdatedAt = now;
            entity.RowVersion = checked(entity.RowVersion + 1);
            await SaveRelationshipAsync(
                    cancellationToken,
                    "The relationship changed since it was read.",
                    OrganizationErrorCodes.RowVersionConflict)
                .ConfigureAwait(false);
            return ToRecord(entity);
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task<OrganizationRelationshipRecord?> GetRelationshipAsync(
        string organizationId,
        string relationshipId,
        CancellationToken cancellationToken)
    {
        var org = OrganizationRules.RequireOrganizationId(organizationId);
        var id = OrganizationStructureRules.RequireRelationshipId(relationshipId);
        RequireOrganizationScope(org);
        var entity = await _context.Relationships
            .AsNoTracking()
            .SingleOrDefaultAsync(
                item => item.OrganizationId == org && item.RelationshipId == id,
                cancellationToken)
            .ConfigureAwait(false);
        return entity is null ? null : ToRecord(entity);
    }

    public async Task<IReadOnlyList<OrganizationRelationshipRecord>> ListRelationshipsAsync(
        string organizationId,
        CancellationToken cancellationToken)
    {
        var org = OrganizationRules.RequireOrganizationId(organizationId);
        RequireOrganizationScope(org);
        var rows = await _context.Relationships
            .AsNoTracking()
            .Where(item => item.OrganizationId == org)
            .OrderBy(item => item.CreatedAt)
            .ThenBy(item => item.RelationshipId)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        return rows.Select(ToRecord).ToArray();
    }

    private async Task ApplyHistoryAsync(
        OrganizationUnitEntity entity,
        DateOnly effectiveDate,
        DateTimeOffset now,
        string principalId,
        string? changeReason,
        CancellationToken cancellationToken)
    {
        var open = await _context.UnitHistory
            .SingleOrDefaultAsync(
                item => item.OrganizationId == entity.OrganizationId
                    && item.UnitId == entity.UnitId
                    && item.ValidTo == null,
                cancellationToken)
            .ConfigureAwait(false)
            ?? throw new OrganizationConflictException(
                "The unit history is incomplete.",
                OrganizationStructureErrorCodes.UnitEffectiveDate);
        if (effectiveDate <= open.ValidFrom)
        {
            throw new OrganizationValidationException(
                "The effective date must be later than the current history period.",
                OrganizationStructureErrorCodes.UnitEffectiveDate);
        }

        open.ValidTo = effectiveDate;
        try
        {
            await _context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            _context.ChangeTracker.Clear();
            throw;
        }
        catch (DbUpdateConcurrencyException)
        {
            _context.ChangeTracker.Clear();
            throw new OrganizationConflictException(
                "The unit changed since it was read.",
                OrganizationErrorCodes.RowVersionConflict);
        }
        catch (DbUpdateException exception) when (IsConstraintViolation(exception))
        {
            _context.ChangeTracker.Clear();
            throw new OrganizationConflictException(
                "The unit change conflicts with another unit or concurrent change.",
                OrganizationErrorCodes.Conflict);
        }

        _context.UnitHistory.Add(new OrganizationUnitHistoryEntity
        {
            HistoryId = OrganizationStructureRules.NewHistoryId(),
            OrganizationId = entity.OrganizationId,
            UnitId = entity.UnitId,
            ValidFrom = effectiveDate,
            ValidTo = null,
            ParentUnitId = entity.ParentUnitId,
            UnitType = entity.UnitType,
            Name = entity.Name,
            Code = entity.Code,
            Status = entity.Status,
            ChangeReason = changeReason,
            ChangedByPrincipalId = principalId,
            RecordedAt = now,
        });
    }

    private async Task SaveUnitAsync(
        CancellationToken cancellationToken,
        string uniqueMessage)
    {
        try
        {
            await _context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            _context.ChangeTracker.Clear();
            throw;
        }
        catch (DbUpdateConcurrencyException)
        {
            _context.ChangeTracker.Clear();
            throw new OrganizationConflictException(
                "The unit changed since it was read.",
                OrganizationErrorCodes.RowVersionConflict);
        }
        catch (DbUpdateException exception) when (IsConstraintViolation(exception))
        {
            _context.ChangeTracker.Clear();
            if (exception.InnerException is SqliteException sqlite
                && sqlite.Message.Contains("UNIQUE", StringComparison.OrdinalIgnoreCase))
            {
                throw new OrganizationConflictException(
                    uniqueMessage,
                    OrganizationStructureErrorCodes.UnitAlreadyExists);
            }

            throw new OrganizationValidationException(
                "The unit record violates a schema constraint.");
        }
    }

    private async Task SaveRelationshipAsync(
        CancellationToken cancellationToken,
        string uniqueMessage,
        string uniqueCode)
    {
        try
        {
            await _context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            _context.ChangeTracker.Clear();
            throw;
        }
        catch (DbUpdateConcurrencyException)
        {
            _context.ChangeTracker.Clear();
            throw new OrganizationConflictException(
                "The relationship changed since it was read.",
                OrganizationErrorCodes.RowVersionConflict);
        }
        catch (DbUpdateException exception) when (IsConstraintViolation(exception))
        {
            _context.ChangeTracker.Clear();
            if (exception.InnerException is SqliteException sqlite
                && sqlite.Message.Contains("UNIQUE", StringComparison.OrdinalIgnoreCase))
            {
                throw new OrganizationConflictException(uniqueMessage, uniqueCode);
            }

            if (exception.InnerException is SqliteException
                {
                    SqliteErrorCode: 19,
                    Message: var message,
                }
                && message.Contains("FOREIGN KEY", StringComparison.OrdinalIgnoreCase))
            {
                throw new OrganizationNotFoundException(
                    "The target organization was not found.",
                    OrganizationStructureErrorCodes.RelationshipTargetNotFound);
            }

            throw new OrganizationValidationException(
                "The relationship record violates a schema constraint.");
        }
    }

    private void EnsureWritableActive(
        OrganizationUnitEntity entity,
        int expectedRowVersion)
    {
        if (!string.Equals(
                entity.Status,
                OrganizationUnitStatuses.Active,
                StringComparison.Ordinal))
        {
            throw new OrganizationConflictException(
                "An archived unit cannot be changed.",
                OrganizationStructureErrorCodes.UnitArchived);
        }

        if (entity.RowVersion != expectedRowVersion)
        {
            throw new OrganizationConflictException(
                "The unit changed since it was read.",
                OrganizationErrorCodes.RowVersionConflict);
        }
    }

    private async Task<bool> TargetOrganizationExistsAsync(
        string targetOrganizationId,
        CancellationToken cancellationToken)
    {
        var previousScope = _context.ActiveScope;
        _context.UseScope(_trustedScopes.CreateScope("organization-purge"));
        try
        {
            return await _context.Organizations
                .AsNoTracking()
                .AnyAsync(
                    item => item.OrganizationId == targetOrganizationId
                        && item.Status != OrganizationStatuses.Removed,
                    cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            if (previousScope is not null)
            {
                _context.UseScope(previousScope);
            }
        }
    }

    private async Task<T> InTransactionAsync<T>(
        Func<Task<T>> action,
        CancellationToken cancellationToken)
    {
        if (_context.Database.CurrentTransaction is not null)
        {
            return await action().ConfigureAwait(false);
        }

        await using var transaction = await _context.Database
            .BeginTransactionAsync(cancellationToken)
            .ConfigureAwait(false);
        try
        {
            var result = await action().ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return result;
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            _context.ChangeTracker.Clear();
            throw;
        }
    }

    private void RequireOrganizationScope(string organizationId)
    {
        if (string.IsNullOrWhiteSpace(organizationId))
        {
            throw new OrganizationValidationException("organizationId is required.");
        }

        DataScopeGuard.ValidateOrganizationScope(_context.ActiveScope, organizationId);
    }

    private static bool IsConstraintViolation(DbUpdateException exception) =>
        exception.InnerException is SqliteException { SqliteErrorCode: 19 };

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

    private static OrganizationRelationshipRecord ToRecord(
        OrganizationRelationshipEntity entity) =>
        new(
            entity.RelationshipId,
            entity.OrganizationId,
            entity.TargetOrganizationId,
            entity.RelationshipType,
            entity.EffectiveFrom,
            entity.EffectiveTo,
            entity.Status,
            entity.Notes,
            entity.CreatedAt,
            entity.UpdatedAt,
            entity.RowVersion);
}
