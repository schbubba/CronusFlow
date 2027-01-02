using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace CronusFlow.Organization;

public sealed partial class OrganizationTemplateAdoptionService
    : IOrganizationTemplateAdoptionService
{
    private static readonly JsonSerializerOptions EnvelopeOptions = new(
        OrganizationTemplateRules.JsonOptions)
    {
        PropertyNameCaseInsensitive = true,
    };

    private readonly IOrganizationTemplateRepository _templates;
    private readonly IOrganizationUnitService _units;
    private readonly IOrganizationGovernanceService _governance;
    private readonly IOrganizationTemplateWorkforceTarget? _workforce;
    private readonly IOrganizationTemplateReferenceDirectory? _references;
    private readonly TimeProvider _clock;

    public OrganizationTemplateAdoptionService(
        IOrganizationTemplateRepository templates,
        IOrganizationUnitService units,
        IOrganizationGovernanceService governance,
        IOrganizationTemplateWorkforceTarget? workforce = null,
        IOrganizationTemplateReferenceDirectory? references = null,
        TimeProvider? clock = null)
    {
        _templates = templates ?? throw new ArgumentNullException(nameof(templates));
        _units = units ?? throw new ArgumentNullException(nameof(units));
        _governance = governance ?? throw new ArgumentNullException(nameof(governance));
        _workforce = workforce;
        _references = references;
        _clock = clock ?? TimeProvider.System;
    }

    private async Task ApplyDiffAsync(
        string organizationId,
        string actor,
        OrganizationTemplateVersionRecord toVersion,
        OrganizationTemplateContent fromContent,
        OrganizationTemplateContent toContent,
        List<TemplateCreatedRecord> created,
        CancellationToken cancellationToken)
    {
        var now = _clock.GetUtcNow();
        var today = DateOnly.FromDateTime(now.UtcDateTime);
        var unitIds = await ApplyUnitsAsync(
                organizationId,
                actor,
                toVersion,
                today,
                fromContent,
                toContent,
                created,
                cancellationToken)
            .ConfigureAwait(false);
        var (responsibilityIds, changedResponsibilities) = await ApplyResponsibilitiesAsync(
                organizationId,
                actor,
                toVersion,
                today,
                fromContent,
                toContent,
                created,
                cancellationToken)
            .ConfigureAwait(false);
        await ApplyRolesAsync(
                organizationId,
                actor,
                toVersion,
                fromContent,
                toContent,
                created,
                cancellationToken,
                responsibilityIds,
                changedResponsibilities)
            .ConfigureAwait(false);
        var positionIds = await ApplyWorkforceAsync(
                organizationId,
                actor,
                toVersion,
                today,
                fromContent,
                toContent,
                unitIds,
                created,
                cancellationToken)
            .ConfigureAwait(false);
        await ApplyResponsibilityAssignmentsAsync(
                organizationId,
                actor,
                today,
                toContent,
                unitIds,
                positionIds,
                responsibilityIds,
                created,
                cancellationToken)
            .ConfigureAwait(false);
    }


    private async Task<string> ComputeFingerprintAsync(
        string organizationId,
        string templateVersionId,
        CancellationToken cancellationToken)
    {
        var units = await _units
            .ListAsync(organizationId, true, cancellationToken)
            .ConfigureAwait(false);
        var roles = await _governance
            .ListRolesAsync(organizationId, true, cancellationToken)
            .ConfigureAwait(false);
        var responsibilities = await _governance
            .ListResponsibilitiesAsync(organizationId, true, cancellationToken)
            .ConfigureAwait(false);
        var assignments = await _governance
            .ListResponsibilityAssignmentsAsync(
                organizationId,
                null,
                null,
                false,
                cancellationToken)
            .ConfigureAwait(false);
        var provisioned = _workforce is null
            ? []
            : await _workforce
                .ListProvisionedAsync(organizationId, templateVersionId, cancellationToken)
                .ConfigureAwait(false);
        var state = new
        {
            units = units
                .OrderBy(item => item.UnitId, StringComparer.Ordinal)
                .Select(item => new
                {
                    item.UnitId,
                    item.ParentUnitId,
                    item.UnitType,
                    item.Name,
                    item.Code,
                    item.Status,
                    item.EffectiveFrom,
                    item.EffectiveTo,
                    item.SourceTemplateVersionId,
                    item.SourceTemplateElementKey,
                    item.UpdatedAt,
                    item.RowVersion,
                }),
            roles = roles
                .OrderBy(item => item.OrgRoleId, StringComparer.Ordinal)
                .Select(item => new
                {
                    item.OrgRoleId,
                    item.Code,
                    item.Name,
                    item.Description,
                    item.ScopeKind,
                    item.Status,
                    item.SourceTemplateVersionId,
                    item.SourceTemplateElementKey,
                    item.UpdatedAt,
                    item.RowVersion,
                }),
            responsibilities = responsibilities
                .OrderBy(item => item.ResponsibilityId, StringComparer.Ordinal)
                .Select(item => new
                {
                    item.ResponsibilityId,
                    item.Code,
                    item.Title,
                    item.Description,
                    item.Category,
                    item.Status,
                    item.UpdatedAt,
                    item.RowVersion,
                }),
            assignments = assignments
                .OrderBy(item => item.AssignmentId, StringComparer.Ordinal)
                .Select(item => new
                {
                    item.AssignmentId,
                    item.ResponsibilityId,
                    item.TargetKind,
                    item.OrgRoleId,
                    item.ScopeUnitId,
                    item.PositionId,
                    item.HumanMemberId,
                    item.AgentId,
                    item.EffectiveFrom,
                    item.EffectiveTo,
                    item.Status,
                    item.Source,
                    item.UpdatedAt,
                    item.RowVersion,
                }),
            provisioned = provisioned
                .OrderBy(item => item.Kind, StringComparer.Ordinal)
                .ThenBy(item => item.ElementKey, StringComparer.Ordinal)
                .Select(item => new { item.Kind, item.ElementKey, item.RecordId }),
        };
        var bytes = JsonSerializer.SerializeToUtf8Bytes(state, OrganizationTemplateRules.JsonOptions);
        return Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    }

    private static IReadOnlyList<TemplateDiffEntry> BuildDiff(
        OrganizationTemplateContent from,
        OrganizationTemplateContent to)
    {
        var diff = new List<TemplateDiffEntry>();
        DiffKind(
            diff,
            "unit",
            from.Units,
            to.Units,
            item => item.ElementKey);
        DiffKind(
            diff,
            "job",
            from.Jobs,
            to.Jobs,
            item => item.ElementKey);
        DiffKind(
            diff,
            "position",
            from.Positions,
            to.Positions,
            item => item.ElementKey);
        DiffKind(
            diff,
            "role",
            from.Roles,
            to.Roles,
            item => item.ElementKey);
        DiffKind(
            diff,
            "responsibility",
            from.Responsibilities,
            to.Responsibilities,
            item => item.ElementKey);
        DiffKind(
            diff,
            "workforce_requirement",
            from.WorkforceRequirements,
            to.WorkforceRequirements,
            item => item.RequirementId);
        return diff;
    }

    private static void DiffKind<T>(
        ICollection<TemplateDiffEntry> diff,
        string kind,
        IReadOnlyList<T> from,
        IReadOnlyList<T> to,
        Func<T, string> keySelector)
    {
        var before = from.ToDictionary(
            keySelector,
            item => JsonSerializer.Serialize(item, OrganizationTemplateRules.JsonOptions),
            StringComparer.Ordinal);
        var after = to.ToDictionary(
            keySelector,
            item => JsonSerializer.Serialize(item, OrganizationTemplateRules.JsonOptions),
            StringComparer.Ordinal);
        foreach (var key in before.Keys.Concat(after.Keys).Distinct(StringComparer.Ordinal)
                     .OrderBy(item => item, StringComparer.Ordinal))
        {
            var hasBefore = before.TryGetValue(key, out var beforeJson);
            var hasAfter = after.TryGetValue(key, out var afterJson);
            if (!hasBefore)
            {
                diff.Add(new TemplateDiffEntry(kind, key, "added", "element", null, afterJson));
            }
            else if (!hasAfter)
            {
                diff.Add(new TemplateDiffEntry(kind, key, "removed", "element", beforeJson, null));
            }
            else if (!string.Equals(beforeJson, afterJson, StringComparison.Ordinal))
            {
                diff.Add(new TemplateDiffEntry(kind, key, "changed", "element", beforeJson, afterJson));
            }
        }
    }

    private static IEnumerable<TemplateUnitDefinition> OrderUnits(
        IReadOnlyList<TemplateUnitDefinition> units)
    {
        var byKey = units.ToDictionary(item => item.ElementKey, StringComparer.Ordinal);
        int Depth(TemplateUnitDefinition unit)
        {
            var depth = 0;
            var current = unit;
            var visited = new HashSet<string>(StringComparer.Ordinal);
            while (current.ParentElementKey is not null
                && visited.Add(current.ElementKey)
                && byKey.TryGetValue(current.ParentElementKey, out var parent))
            {
                depth++;
                current = parent;
            }

            return depth;
        }

        return units
            .OrderBy(Depth)
            .ThenBy(item => item.SortOrder)
            .ThenBy(item => item.ElementKey, StringComparer.Ordinal);
    }

    private static IEnumerable<TemplatePositionDefinition> OrderPositions(
        IReadOnlyList<TemplatePositionDefinition> positions)
    {
        var byKey = positions.ToDictionary(item => item.ElementKey, StringComparer.Ordinal);
        int Depth(TemplatePositionDefinition position)
        {
            var depth = 0;
            var current = position;
            var visited = new HashSet<string>(StringComparer.Ordinal);
            while (current.ReportsToElementKey is not null
                && visited.Add(current.ElementKey)
                && byKey.TryGetValue(current.ReportsToElementKey, out var manager))
            {
                depth++;
                current = manager;
            }

            return depth;
        }

        return positions
            .OrderBy(Depth)
            .ThenBy(item => item.ElementKey, StringComparer.Ordinal);
    }

    private static bool SummaryMatchesProposal(string? summaryJson, string proposalId)
    {
        if (string.IsNullOrWhiteSpace(summaryJson))
        {
            return false;
        }

        try
        {
            using var document = JsonDocument.Parse(summaryJson);
            return document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("proposalId", out var property)
                && property.ValueKind == JsonValueKind.String
                && string.Equals(property.GetString(), proposalId, StringComparison.Ordinal);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool SummaryMatchesFingerprint(string? summaryJson, string fingerprint)
    {
        if (string.IsNullOrWhiteSpace(summaryJson))
        {
            return false;
        }

        try
        {
            using var document = JsonDocument.Parse(summaryJson);
            return document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("failedFingerprint", out var property)
                && property.ValueKind == JsonValueKind.String
                && string.Equals(property.GetString(), fingerprint, StringComparison.Ordinal);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static string MakeVersionedCode(string elementKey, int versionNo)
    {
        var suffix = "-v" + versionNo.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var maxBase = Math.Max(1, 64 - suffix.Length);
        var baseCode = elementKey.Length > maxBase
            ? elementKey[..maxBase]
            : elementKey;
        return baseCode + suffix;
    }

    private sealed record ProposalEnvelope(
        IReadOnlyList<TemplateDiffEntry> Diff,
        string Fingerprint);
}
