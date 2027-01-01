using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace CronusFlow.Organization.Data;

internal sealed partial class OrganizationStructureRepository
{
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
        var sourceTemplateVersionId = string.IsNullOrWhiteSpace(create.SourceTemplateVersionId)
            ? null
            : OrganizationStructureRules.RequireUnitId(
                create.SourceTemplateVersionId.Trim(),
                "sourceTemplateVersionId");
        var sourceTemplateElementKey = string.IsNullOrWhiteSpace(
            create.SourceTemplateElementKey)
            ? null
            : OrganizationStructureRules.RequireUnitId(
                create.SourceTemplateElementKey.Trim(),
                "sourceTemplateElementKey");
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
                SourceTemplateVersionId = sourceTemplateVersionId,
                SourceTemplateElementKey = sourceTemplateElementKey,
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
}
