namespace StoryForge.Organization;

public sealed class OrganizationUnitService : IOrganizationUnitService
{
    private readonly IOrganizationUnitRepository _repository;
    private readonly IOrganizationUnitArchivePreCheck _archivePreCheck;
    private readonly TimeProvider _clock;

    public OrganizationUnitService(
        IOrganizationUnitRepository repository,
        IOrganizationUnitArchivePreCheck? archivePreCheck = null,
        TimeProvider? clock = null)
    {
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        _archivePreCheck = archivePreCheck
            ?? new AllowAllOrganizationUnitArchivePreCheck();
        _clock = clock ?? TimeProvider.System;
    }

    public async Task<OrganizationUnitChangeResult> CreateAsync(
        OrganizationUnitCreate create,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(create);
        var organizationId = OrganizationRules.RequireOrganizationId(
            create.OrganizationId);
        var parentUnitId = OrganizationStructureRules.NormalizeParentUnitId(
            create.ParentUnitId);
        var unitType = OrganizationStructureRules.RequireUnitType(create.UnitType);
        var name = OrganizationStructureRules.RequireName(create.Name);
        var effectiveFrom = OrganizationStructureRules.RequireDate(
            create.EffectiveFrom,
            "effectiveFrom");
        var principalId = OrganizationStructureRules.RequirePrincipalId(
            create.ChangedByPrincipalId);
        var normalized = create with
        {
            OrganizationId = organizationId,
            ParentUnitId = parentUnitId,
            UnitType = unitType,
            Name = name,
            Code = OrganizationStructureRules.NormalizeCode(create.Code),
            Description = OrganizationStructureRules.NormalizeDescription(
                create.Description),
            EffectiveFrom = effectiveFrom,
            ChangedByPrincipalId = principalId,
            ChangeReason = OrganizationStructureRules.NormalizeChangeReason(
                create.ChangeReason),
        };
        var now = _clock.GetUtcNow();
        var unit = await _repository
            .CreateUnitAsync(normalized, now, cancellationToken)
            .ConfigureAwait(false);
        return new OrganizationUnitChangeResult(
            unit,
            new OrganizationStructureDomainEvent(
                OrganizationStructureEventTypes.UnitCreated,
                unit.OrganizationId,
                "organization_unit",
                unit.UnitId,
                "create",
                now,
                principalId,
                ParentUnitId: unit.ParentUnitId,
                Name: unit.Name,
                EffectiveFrom: unit.EffectiveFrom,
                Code: unit.Code,
                ChangeReason: normalized.ChangeReason));
    }

    public async Task<OrganizationUnitChangeResult> UpdateAsync(
        OrganizationUnitUpdate update,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(update);
        var organizationId = OrganizationRules.RequireOrganizationId(
            update.OrganizationId);
        var unitId = OrganizationStructureRules.RequireUnitId(update.UnitId);
        var unitType = OrganizationStructureRules.RequireUnitType(update.UnitType);
        var name = OrganizationStructureRules.RequireName(update.Name);
        var code = OrganizationStructureRules.NormalizeCode(update.Code);
        var description = OrganizationStructureRules.NormalizeDescription(
            update.Description);
        var effectiveFrom = OrganizationStructureRules.RequireDate(
            update.EffectiveFrom,
            "effectiveFrom");
        var principalId = OrganizationStructureRules.RequirePrincipalId(
            update.ChangedByPrincipalId);
        var rowVersion = OrganizationStructureRules.RequireRowVersion(
            update.ExpectedRowVersion,
            "expectedRowVersion");
        var normalized = update with
        {
            OrganizationId = organizationId,
            UnitId = unitId,
            UnitType = unitType,
            Name = name,
            Code = code,
            Description = description,
            EffectiveFrom = effectiveFrom,
            ChangedByPrincipalId = principalId,
            ExpectedRowVersion = rowVersion,
            ChangeReason = OrganizationStructureRules.NormalizeChangeReason(
                update.ChangeReason),
        };
        var existing = await _repository
            .GetUnitAsync(organizationId, unitId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new OrganizationNotFoundException(
                $"Unit '{unitId}' was not found.",
                OrganizationStructureErrorCodes.UnitNotFound);
        var now = _clock.GetUtcNow();
        var unit = await _repository
            .UpdateUnitAsync(normalized, now, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new OrganizationNotFoundException(
                $"Unit '{unitId}' was not found.",
                OrganizationStructureErrorCodes.UnitNotFound);
        var nameChanged = !string.Equals(
            existing.Name,
            unit.Name,
            StringComparison.Ordinal);
        return new OrganizationUnitChangeResult(
            unit,
            new OrganizationStructureDomainEvent(
                nameChanged
                    ? OrganizationStructureEventTypes.UnitRenamed
                    : OrganizationStructureEventTypes.UnitUpdated,
                unit.OrganizationId,
                "organization_unit",
                unit.UnitId,
                nameChanged ? "rename" : "update",
                now,
                principalId,
                PreviousParentUnitId: existing.ParentUnitId,
                ParentUnitId: unit.ParentUnitId,
                PreviousName: existing.Name,
                Name: unit.Name,
                EffectiveFrom: effectiveFrom,
                Code: unit.Code,
                ChangeReason: normalized.ChangeReason));
    }

    public async Task<OrganizationUnitChangeResult> MoveAsync(
        OrganizationUnitMove move,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(move);
        var organizationId = OrganizationRules.RequireOrganizationId(
            move.OrganizationId);
        var unitId = OrganizationStructureRules.RequireUnitId(move.UnitId);
        var parentUnitId = OrganizationStructureRules.NormalizeParentUnitId(
            move.NewParentUnitId);
        var effectiveFrom = OrganizationStructureRules.RequireDate(
            move.EffectiveFrom,
            "effectiveFrom");
        var principalId = OrganizationStructureRules.RequirePrincipalId(
            move.ChangedByPrincipalId);
        var rowVersion = OrganizationStructureRules.RequireRowVersion(
            move.ExpectedRowVersion,
            "expectedRowVersion");
        var normalized = move with
        {
            OrganizationId = organizationId,
            UnitId = unitId,
            NewParentUnitId = parentUnitId,
            EffectiveFrom = effectiveFrom,
            ChangedByPrincipalId = principalId,
            ExpectedRowVersion = rowVersion,
            ChangeReason = OrganizationStructureRules.NormalizeChangeReason(
                move.ChangeReason),
        };
        var existing = await _repository
            .GetUnitAsync(organizationId, unitId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new OrganizationNotFoundException(
                $"Unit '{unitId}' was not found.",
                OrganizationStructureErrorCodes.UnitNotFound);
        var now = _clock.GetUtcNow();
        var unit = await _repository
            .MoveUnitAsync(normalized, now, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new OrganizationNotFoundException(
                $"Unit '{unitId}' was not found.",
                OrganizationStructureErrorCodes.UnitNotFound);
        return new OrganizationUnitChangeResult(
            unit,
            new OrganizationStructureDomainEvent(
                OrganizationStructureEventTypes.UnitMoved,
                unit.OrganizationId,
                "organization_unit",
                unit.UnitId,
                "move",
                now,
                principalId,
                PreviousParentUnitId: existing.ParentUnitId,
                ParentUnitId: unit.ParentUnitId,
                PreviousName: existing.Name,
                Name: unit.Name,
                EffectiveFrom: effectiveFrom,
                Code: unit.Code,
                ChangeReason: normalized.ChangeReason));
    }

    public async Task<OrganizationUnitChangeResult> ArchiveAsync(
        OrganizationUnitArchive archive,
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
        var normalized = archive with
        {
            OrganizationId = organizationId,
            UnitId = unitId,
            EffectiveFrom = effectiveTo,
            ChangedByPrincipalId = principalId,
            ExpectedRowVersion = rowVersion,
            ChangeReason = OrganizationStructureRules.NormalizeChangeReason(
                archive.ChangeReason),
        };
        var preCheck = await _archivePreCheck
            .CheckAsync(organizationId, unitId, cancellationToken)
            .ConfigureAwait(false);
        if (!preCheck.Allowed || preCheck.OpenPositionCount > 0)
        {
            throw new OrganizationConflictException(
                string.IsNullOrWhiteSpace(preCheck.Reason)
                    ? "The unit has open positions and cannot be archived."
                    : preCheck.Reason,
                OrganizationStructureErrorCodes.UnitHasOpenPositions);
        }

        var existing = await _repository
            .GetUnitAsync(organizationId, unitId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new OrganizationNotFoundException(
                $"Unit '{unitId}' was not found.",
                OrganizationStructureErrorCodes.UnitNotFound);
        var now = _clock.GetUtcNow();
        var unit = await _repository
            .ArchiveUnitAsync(normalized, now, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new OrganizationNotFoundException(
                $"Unit '{unitId}' was not found.",
                OrganizationStructureErrorCodes.UnitNotFound);
        return new OrganizationUnitChangeResult(
            unit,
            new OrganizationStructureDomainEvent(
                OrganizationStructureEventTypes.UnitArchived,
                unit.OrganizationId,
                "organization_unit",
                unit.UnitId,
                "archive",
                now,
                principalId,
                PreviousParentUnitId: existing.ParentUnitId,
                ParentUnitId: unit.ParentUnitId,
                PreviousName: existing.Name,
                Name: unit.Name,
                EffectiveFrom: unit.EffectiveFrom,
                EffectiveTo: unit.EffectiveTo,
                Code: unit.Code,
                ChangeReason: normalized.ChangeReason));
    }

    public Task<OrganizationUnitRecord?> GetAsync(
        string organizationId,
        string unitId,
        CancellationToken cancellationToken) =>
        _repository.GetUnitAsync(
            OrganizationRules.RequireOrganizationId(organizationId),
            OrganizationStructureRules.RequireUnitId(unitId),
            cancellationToken);

    public Task<OrganizationUnitRecord?> GetAtDateAsync(
        string organizationId,
        string unitId,
        DateOnly date,
        CancellationToken cancellationToken) =>
        _repository.GetUnitAtDateAsync(
            OrganizationRules.RequireOrganizationId(organizationId),
            OrganizationStructureRules.RequireUnitId(unitId),
            OrganizationStructureRules.RequireDate(date, "asOf"),
            cancellationToken);

    public async Task<IReadOnlyList<OrganizationUnitRecord>> ListAsync(
        string organizationId,
        bool includeArchived,
        CancellationToken cancellationToken) =>
        await _repository.ListUnitsAsync(
                OrganizationRules.RequireOrganizationId(organizationId),
                includeArchived,
                cancellationToken)
            .ConfigureAwait(false);

    public async Task<IReadOnlyList<OrganizationUnitTreeNode>> GetTreeAsync(
        string organizationId,
        bool includeArchived,
        DateOnly? asOf,
        CancellationToken cancellationToken)
    {
        var org = OrganizationRules.RequireOrganizationId(organizationId);
        IReadOnlyList<OrganizationUnitRecord> units;
        if (asOf is { } date)
        {
            units = await _repository
                .ListUnitsAtDateAsync(org, date, includeArchived, cancellationToken)
                .ConfigureAwait(false);
        }
        else
        {
            units = await _repository
                .ListUnitsAsync(org, includeArchived, cancellationToken)
                .ConfigureAwait(false);
        }

        var byParent = units
            .GroupBy(item => item.ParentUnitId ?? string.Empty, StringComparer.Ordinal)
            .ToDictionary(
                group => group.Key,
                group => group
                    .OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(item => item.UnitId, StringComparer.Ordinal)
                    .ToArray(),
                StringComparer.Ordinal);
        var visited = new HashSet<string>(StringComparer.Ordinal);

        List<OrganizationUnitTreeNode> Build(string parentKey)
        {
            if (!byParent.TryGetValue(parentKey, out var children))
            {
                return [];
            }

            var nodes = new List<OrganizationUnitTreeNode>();
            foreach (var unit in children)
            {
                if (!visited.Add(unit.UnitId))
                {
                    continue;
                }

                nodes.Add(new OrganizationUnitTreeNode(
                    unit,
                    Build(unit.UnitId)));
            }

            return nodes;
        }

        return Build(string.Empty);
    }

    public Task<IReadOnlyList<OrganizationUnitRecord>> GetSubtreeAsync(
        string organizationId,
        string unitId,
        bool includeArchived,
        CancellationToken cancellationToken) =>
        _repository.GetSubtreeAsync(
            OrganizationRules.RequireOrganizationId(organizationId),
            OrganizationStructureRules.RequireUnitId(unitId),
            includeArchived,
            cancellationToken);

    public Task<IReadOnlyList<OrganizationUnitRecord>> GetAncestorsAsync(
        string organizationId,
        string unitId,
        bool includeSelf,
        CancellationToken cancellationToken) =>
        _repository.GetAncestorsAsync(
            OrganizationRules.RequireOrganizationId(organizationId),
            OrganizationStructureRules.RequireUnitId(unitId),
            includeSelf,
            cancellationToken);

    public Task<IReadOnlyList<OrganizationUnitHistoryRecord>> GetHistoryAsync(
        string organizationId,
        string unitId,
        CancellationToken cancellationToken) =>
        _repository.GetHistoryAsync(
            OrganizationRules.RequireOrganizationId(organizationId),
            OrganizationStructureRules.RequireUnitId(unitId),
            cancellationToken);
}

public sealed class OrganizationRelationshipService : IOrganizationRelationshipService
{
    private readonly IOrganizationRelationshipRepository _repository;
    private readonly TimeProvider _clock;

    public OrganizationRelationshipService(
        IOrganizationRelationshipRepository repository,
        TimeProvider? clock = null)
    {
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        _clock = clock ?? TimeProvider.System;
    }

    public async Task<OrganizationRelationshipChangeResult> CreateAsync(
        OrganizationRelationshipCreate create,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(create);
        var organizationId = OrganizationRules.RequireOrganizationId(
            create.OrganizationId);
        var targetOrganizationId = OrganizationRules.RequireOrganizationId(
            create.TargetOrganizationId);
        if (string.Equals(
                organizationId,
                targetOrganizationId,
                StringComparison.Ordinal))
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
        var principalId = OrganizationStructureRules.RequirePrincipalId(
            create.ChangedByPrincipalId);
        var normalized = create with
        {
            OrganizationId = organizationId,
            TargetOrganizationId = targetOrganizationId,
            RelationshipType = relationshipType,
            EffectiveFrom = effectiveFrom,
            ChangedByPrincipalId = principalId,
            Notes = OrganizationStructureRules.NormalizeNotes(create.Notes),
        };
        var now = _clock.GetUtcNow();
        var relationship = await _repository
            .CreateRelationshipAsync(normalized, now, cancellationToken)
            .ConfigureAwait(false);
        return new OrganizationRelationshipChangeResult(
            relationship,
            new OrganizationStructureDomainEvent(
                OrganizationStructureEventTypes.RelationshipAdded,
                relationship.SourceOrganizationId,
                "organization_relationship",
                relationship.RelationshipId,
                "add",
                now,
                principalId,
                EffectiveFrom: relationship.EffectiveFrom,
                EffectiveTo: relationship.EffectiveTo,
                TargetOrganizationId: relationship.TargetOrganizationId,
                RelationshipType: relationship.RelationshipType));
    }

    public async Task<OrganizationRelationshipChangeResult> EndAsync(
        OrganizationRelationshipEnd end,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(end);
        var organizationId = OrganizationRules.RequireOrganizationId(
            end.OrganizationId);
        var relationshipId = OrganizationStructureRules.RequireRelationshipId(
            end.RelationshipId);
        var effectiveTo = OrganizationStructureRules.RequireDate(
            end.EffectiveTo,
            "effectiveTo");
        var expectedRowVersion = OrganizationStructureRules.RequireRowVersion(
            end.ExpectedRowVersion,
            "rowVersion");
        var principalId = OrganizationStructureRules.RequirePrincipalId(
            end.ChangedByPrincipalId);
        var normalized = end with
        {
            OrganizationId = organizationId,
            RelationshipId = relationshipId,
            EffectiveTo = effectiveTo,
            ExpectedRowVersion = expectedRowVersion,
            ChangedByPrincipalId = principalId,
        };
        var now = _clock.GetUtcNow();
        var relationship = await _repository
            .EndRelationshipAsync(normalized, now, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new OrganizationNotFoundException(
                $"Relationship '{relationshipId}' was not found.",
                OrganizationStructureErrorCodes.RelationshipNotFound);
        return new OrganizationRelationshipChangeResult(
            relationship,
            new OrganizationStructureDomainEvent(
                OrganizationStructureEventTypes.RelationshipEnded,
                relationship.SourceOrganizationId,
                "organization_relationship",
                relationship.RelationshipId,
                "end",
                now,
                principalId,
                EffectiveFrom: relationship.EffectiveFrom,
                EffectiveTo: relationship.EffectiveTo,
                TargetOrganizationId: relationship.TargetOrganizationId,
                RelationshipType: relationship.RelationshipType));
    }

    public Task<OrganizationRelationshipRecord?> GetAsync(
        string organizationId,
        string relationshipId,
        CancellationToken cancellationToken) =>
        _repository.GetRelationshipAsync(
            OrganizationRules.RequireOrganizationId(organizationId),
            OrganizationStructureRules.RequireRelationshipId(relationshipId),
            cancellationToken);

    public async Task<IReadOnlyList<OrganizationRelationshipRecord>> ListAsync(
        string organizationId,
        CancellationToken cancellationToken) =>
        await _repository.ListRelationshipsAsync(
                OrganizationRules.RequireOrganizationId(organizationId),
                cancellationToken)
            .ConfigureAwait(false);
}
