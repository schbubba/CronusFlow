using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace CronusFlow.Organization;

public sealed partial class OrganizationTemplateAdoptionService
    : IOrganizationTemplateAdoptionService
{

    private async Task<Dictionary<string, string>> ApplyUnitsAsync(
        string organizationId,
        string actor,
        OrganizationTemplateVersionRecord toVersion,
        DateOnly today,
        OrganizationTemplateContent fromContent,
        OrganizationTemplateContent toContent,
        List<TemplateCreatedRecord> created,
        CancellationToken cancellationToken)
    {
        async Task<DateOnly> NextEffectiveDateAsync(
            OrganizationUnitRecord unit,
            CancellationToken token)
        {
            var history = await _units
                .GetHistoryAsync(organizationId, unit.UnitId, token)
                .ConfigureAwait(false);
            var open = history.FirstOrDefault(item => item.ValidTo is null);
            var basis = open?.ValidFrom ?? unit.EffectiveFrom;
            return basis >= today ? basis.AddDays(1) : today;
        }
        var existingUnits = await _units
            .ListAsync(organizationId, true, cancellationToken)
            .ConfigureAwait(false);
        var unitIdByKey = existingUnits
            .Where(item => item.SourceTemplateVersionId == toVersion.TemplateVersionId
                || item.SourceTemplateElementKey is not null)
            .Where(item => item.SourceTemplateElementKey is not null)
            .GroupBy(item => item.SourceTemplateElementKey!, StringComparer.Ordinal)
            .ToDictionary(
                group => group.Key,
                group => group.OrderByDescending(item => item.UpdatedAt).First(),
                StringComparer.Ordinal);
        var existingLinkedFromVersion = existingUnits
            .Where(item => item.SourceTemplateVersionId != null
                && item.SourceTemplateElementKey is not null)
            .GroupBy(item => item.SourceTemplateElementKey!, StringComparer.Ordinal)
            .ToDictionary(
                group => group.Key,
                group => group.OrderByDescending(item => item.UpdatedAt).First(),
                StringComparer.Ordinal);
        var fromUnitKeys = fromContent.Units
            .Select(item => item.ElementKey)
            .ToHashSet(StringComparer.Ordinal);
        var unitIds = existingLinkedFromVersion.ToDictionary(
            item => item.Key,
            item => item.Value.UnitId,
            StringComparer.Ordinal);
        foreach (var unit in OrderUnits(toContent.Units))
        {
            if (!fromUnitKeys.Contains(unit.ElementKey))
            {
                if (unitIds.ContainsKey(unit.ElementKey))
                {
                    // A resumed apply already created this unit before failing later.
                    continue;
                }

                var parentId = unit.ParentElementKey is null
                    ? null
                    : unitIds[unit.ParentElementKey];
                var createdUnit = await _units
                    .CreateAsync(
                        new OrganizationUnitCreate(
                            organizationId,
                            parentId,
                            unit.UnitType,
                            unit.Name,
                            unit.ElementKey,
                            null,
                            today,
                            actor,
                            "Template update proposal",
                            toVersion.TemplateVersionId,
                            unit.ElementKey),
                        cancellationToken)
                    .ConfigureAwait(false);
                unitIds[unit.ElementKey] = createdUnit.Unit.UnitId;
                created.Add(new TemplateCreatedRecord(
                    "unit",
                    unit.ElementKey,
                    createdUnit.Unit.UnitId));
                continue;
            }

            if (!existingLinkedFromVersion.TryGetValue(unit.ElementKey, out var existing))
            {
                if (unitIdByKey.TryGetValue(unit.ElementKey, out var already))
                {
                    existing = already;
                }
                else
                {
                    continue;
                }
            }

            var fromUnit = fromContent.Units.First(item =>
                item.ElementKey == unit.ElementKey);
            var current = existing;
            if (!string.Equals(current.Name, unit.Name, StringComparison.Ordinal)
                || !string.Equals(current.UnitType, unit.UnitType, StringComparison.Ordinal))
            {
                var updated = await _units
                    .UpdateAsync(
                        new OrganizationUnitUpdate(
                            organizationId,
                            current.UnitId,
                            unit.UnitType,
                            unit.Name,
                            current.Code,
                            current.Description,
                            await NextEffectiveDateAsync(current, cancellationToken)
                                .ConfigureAwait(false),
                            actor,
                            current.RowVersion,
                            "Template update proposal"),
                        cancellationToken)
                    .ConfigureAwait(false);
                current = updated.Unit;
                created.Add(new TemplateCreatedRecord(
                    "unit_updated",
                    unit.ElementKey,
                    current.UnitId));
            }

            var fromParentKey = fromUnit.ParentElementKey;
            var toParentKey = unit.ParentElementKey;
            var targetParentUnitId = toParentKey is null ? null : unitIds[toParentKey];
            if (!string.Equals(fromParentKey, toParentKey, StringComparison.Ordinal)
                && !string.Equals(
                    current.ParentUnitId,
                    targetParentUnitId,
                    StringComparison.Ordinal))
            {
                var moved = await _units
                    .MoveAsync(
                        new OrganizationUnitMove(
                            organizationId,
                            current.UnitId,
                            targetParentUnitId,
                            await NextEffectiveDateAsync(current, cancellationToken)
                                .ConfigureAwait(false),
                            actor,
                            current.RowVersion,
                            "Template update proposal"),
                        cancellationToken)
                    .ConfigureAwait(false);
                current = moved.Unit;
                created.Add(new TemplateCreatedRecord(
                    "unit_moved",
                    unit.ElementKey,
                    current.UnitId));
            }

            unitIds[unit.ElementKey] = current.UnitId;
        }
        return unitIds;
    }
}
