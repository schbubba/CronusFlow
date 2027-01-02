using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace CronusFlow.Organization;

public sealed partial class OrganizationTemplateAdoptionService
    : IOrganizationTemplateAdoptionService
{

    private async Task<(Dictionary<string, string> ResponsibilityIds, HashSet<string> ChangedResponsibilities)>
        ApplyResponsibilitiesAsync(
            string organizationId,
            string actor,
            OrganizationTemplateVersionRecord toVersion,
            DateOnly today,
            OrganizationTemplateContent fromContent,
            OrganizationTemplateContent toContent,
            List<TemplateCreatedRecord> created,
            CancellationToken cancellationToken)
    {
        var existingResponsibilities = await _governance
            .ListResponsibilitiesAsync(organizationId, true, cancellationToken)
            .ConfigureAwait(false);
        var responsibilityByKey = existingResponsibilities
            .Where(item => item.SourceTemplateElementKey is not null)
            .GroupBy(item => item.SourceTemplateElementKey!, StringComparer.Ordinal)
            .ToDictionary(
                group => group.Key,
                group => group
                    .OrderByDescending(item => item.Status == GovernanceStatuses.Active)
                    .ThenByDescending(item => item.UpdatedAt)
                    .First(),
                StringComparer.Ordinal);
        var responsibilityIds = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var item in existingResponsibilities.Where(item =>
                     item.Status == GovernanceStatuses.Active))
        {
            var key = item.SourceTemplateElementKey ?? item.Code;
            responsibilityIds.TryAdd(key, item.ResponsibilityId);
        }

        var changedResponsibilities = new HashSet<string>(StringComparer.Ordinal);
        var activeAssignments = (await _governance
                .ListResponsibilityAssignmentsAsync(
                    organizationId,
                    null,
                    null,
                    false,
                    cancellationToken)
                .ConfigureAwait(false))
            .ToList();
        foreach (var responsibility in toContent.Responsibilities)
        {
            var fromResponsibility = fromContent.Responsibilities.FirstOrDefault(item =>
                item.ElementKey == responsibility.ElementKey);
            var changed = fromResponsibility is not null
                && !string.Equals(
                    JsonSerializer.Serialize(fromResponsibility, OrganizationTemplateRules.JsonOptions),
                    JsonSerializer.Serialize(responsibility, OrganizationTemplateRules.JsonOptions),
                    StringComparison.Ordinal);
            var existing = responsibilityByKey.GetValueOrDefault(responsibility.ElementKey)
                ?? existingResponsibilities.FirstOrDefault(item =>
                    item.Status == GovernanceStatuses.Active
                    && string.Equals(
                        item.Code,
                        responsibility.ElementKey,
                        StringComparison.OrdinalIgnoreCase));
            if (fromResponsibility is null)
            {
                if (existing is not null
                    && string.Equals(
                        existing.SourceTemplateVersionId,
                        toVersion.TemplateVersionId,
                        StringComparison.Ordinal))
                {
                    responsibilityIds[responsibility.ElementKey] = existing.ResponsibilityId;
                    continue;
                }

                var result = await _governance
                    .CreateResponsibilityAsync(
                        new ResponsibilityDefinitionCreate(
                            organizationId,
                            responsibility.ElementKey,
                            responsibility.Title,
                            responsibility.Description,
                            responsibility.Category,
                            actor,
                            toVersion.TemplateVersionId,
                            responsibility.ElementKey),
                        cancellationToken)
                    .ConfigureAwait(false);
                responsibilityByKey[responsibility.ElementKey] = result.Record;
                responsibilityIds[responsibility.ElementKey] = result.Record.ResponsibilityId;
                created.Add(new TemplateCreatedRecord(
                    "responsibility",
                    responsibility.ElementKey,
                    result.Record.ResponsibilityId));
                continue;
            }

            if (!changed)
            {
                if (existing is not null)
                {
                    responsibilityIds[responsibility.ElementKey] = existing.ResponsibilityId;
                }

                continue;
            }

            if (existing is not null
                && existing.Status == GovernanceStatuses.Active
                && string.Equals(
                    existing.SourceTemplateVersionId,
                    toVersion.TemplateVersionId,
                    StringComparison.Ordinal)
                && string.Equals(
                    existing.SourceTemplateElementKey,
                    responsibility.ElementKey,
                    StringComparison.Ordinal))
            {
                responsibilityIds[responsibility.ElementKey] = existing.ResponsibilityId;
                changedResponsibilities.Add(responsibility.ElementKey);
                continue;
            }

            if (existing is not null && existing.Status == GovernanceStatuses.Active)
            {
                await _governance
                    .ArchiveResponsibilityAsync(
                        new GovernanceDefinitionArchive(
                            organizationId,
                            existing.ResponsibilityId,
                            existing.RowVersion,
                            actor),
                        cancellationToken)
                    .ConfigureAwait(false);
                foreach (var oldAssignment in activeAssignments
                    .Where(item => string.Equals(
                        item.ResponsibilityId,
                        existing.ResponsibilityId,
                        StringComparison.Ordinal))
                    .ToArray())
                {
                    var effectiveTo = oldAssignment.EffectiveFrom >= today
                        ? oldAssignment.EffectiveFrom.AddDays(1)
                        : today;
                    await _governance
                        .EndResponsibilityAssignmentAsync(
                            new ResponsibilityAssignmentEnd(
                                organizationId,
                                oldAssignment.AssignmentId,
                                effectiveTo,
                                oldAssignment.RowVersion,
                                actor),
                            cancellationToken)
                        .ConfigureAwait(false);
                    activeAssignments.Remove(oldAssignment);
                    created.Add(new TemplateCreatedRecord(
                        "responsibility_assignment_ended",
                        oldAssignment.AssignmentId,
                        oldAssignment.ResponsibilityId));
                }
            }

            var code = existing is null
                ? responsibility.ElementKey
                : MakeVersionedCode(responsibility.ElementKey, toVersion.VersionNo);
            var updatedResponsibility = await _governance
                .CreateResponsibilityAsync(
                    new ResponsibilityDefinitionCreate(
                        organizationId,
                        code,
                        responsibility.Title,
                        responsibility.Description,
                        responsibility.Category,
                        actor,
                        toVersion.TemplateVersionId,
                        responsibility.ElementKey),
                    cancellationToken)
                .ConfigureAwait(false);
            responsibilityByKey[responsibility.ElementKey] = updatedResponsibility.Record;
            responsibilityIds[responsibility.ElementKey] =
                updatedResponsibility.Record.ResponsibilityId;
            changedResponsibilities.Add(responsibility.ElementKey);
            created.Add(new TemplateCreatedRecord(
                "responsibility_updated",
                responsibility.ElementKey,
                updatedResponsibility.Record.ResponsibilityId));
        }
        return (responsibilityIds, changedResponsibilities);
    }

    private async Task ApplyRolesAsync(
        string organizationId,
        string actor,
        OrganizationTemplateVersionRecord toVersion,
        OrganizationTemplateContent fromContent,
        OrganizationTemplateContent toContent,
        List<TemplateCreatedRecord> created,
        CancellationToken cancellationToken,
        Dictionary<string, string> responsibilityIds,
        HashSet<string> changedResponsibilities)
    {
        var existingRoles = await _governance
            .ListRolesAsync(organizationId, true, cancellationToken)
            .ConfigureAwait(false);
        var roleByKey = existingRoles
            .Where(item => item.SourceTemplateElementKey is not null)
            .GroupBy(item => item.SourceTemplateElementKey!, StringComparer.Ordinal)
            .ToDictionary(
                group => group.Key,
                group => group
                    .OrderByDescending(item => item.Status == GovernanceStatuses.Active)
                    .ThenByDescending(item => item.UpdatedAt)
                    .First(),
                StringComparer.Ordinal);
        var authorities = await _governance
            .ListAuthoritiesAsync(organizationId, false, cancellationToken)
            .ConfigureAwait(false);
        var authorityByCode = authorities.ToDictionary(
            item => item.AuthorityCode,
            item => item.AuthorityId,
            StringComparer.OrdinalIgnoreCase);
        var rolesNeedingResponsibilityReplace = new Dictionary<string, string>(
            StringComparer.Ordinal);
        foreach (var role in toContent.Roles)
        {
            var fromRole = fromContent.Roles.FirstOrDefault(item =>
                item.ElementKey == role.ElementKey);
            var changed = fromRole is not null
                && !string.Equals(
                    JsonSerializer.Serialize(fromRole, OrganizationTemplateRules.JsonOptions),
                    JsonSerializer.Serialize(role, OrganizationTemplateRules.JsonOptions),
                    StringComparison.Ordinal);
            var existingRole = roleByKey.GetValueOrDefault(role.ElementKey);
            if (fromRole is null
                && existingRole is not null
                && existingRole.Status == GovernanceStatuses.Active
                && string.Equals(
                    existingRole.SourceTemplateVersionId,
                    toVersion.TemplateVersionId,
                    StringComparison.Ordinal))
            {
                rolesNeedingResponsibilityReplace[role.ElementKey] = existingRole.OrgRoleId;
                if (role.Authorities.Count > 0)
                {
                    await _governance
                        .ReplaceRoleAuthoritiesAsync(
                            new OrganizationalRoleAuthoritiesReplace(
                                organizationId,
                                existingRole.OrgRoleId,
                                role.Authorities
                                    .Select(item => new RoleAuthorityBinding(
                                        authorityByCode[item.AuthorityCode],
                                        item.ConstraintJson))
                                    .ToArray(),
                                actor),
                            cancellationToken)
                        .ConfigureAwait(false);
                }

                continue;
            }

            if (fromRole is not null && !changed)
            {
                continue;
            }

            if (changed
                && existingRole is not null
                && existingRole.Status == GovernanceStatuses.Active
                && string.Equals(
                    existingRole.SourceTemplateVersionId,
                    toVersion.TemplateVersionId,
                    StringComparison.Ordinal))
            {
                rolesNeedingResponsibilityReplace[role.ElementKey] = existingRole.OrgRoleId;
                if (role.Authorities.Count > 0)
                {
                    await _governance
                        .ReplaceRoleAuthoritiesAsync(
                            new OrganizationalRoleAuthoritiesReplace(
                                organizationId,
                                existingRole.OrgRoleId,
                                role.Authorities
                                    .Select(item => new RoleAuthorityBinding(
                                        authorityByCode[item.AuthorityCode],
                                        item.ConstraintJson))
                                    .ToArray(),
                                actor),
                            cancellationToken)
                        .ConfigureAwait(false);
                }

                continue;
            }

            if (changed && existingRole is not null
                && existingRole.Status == GovernanceStatuses.Active)
            {
                await _governance
                    .ArchiveRoleAsync(
                        new GovernanceDefinitionArchive(
                            organizationId,
                            existingRole.OrgRoleId,
                            existingRole.RowVersion,
                            actor),
                        cancellationToken)
                    .ConfigureAwait(false);
            }

            var code = changed
                ? MakeVersionedCode(role.ElementKey, toVersion.VersionNo)
                : role.ElementKey;
            var createdRole = await _governance
                .CreateRoleAsync(
                    new OrganizationalRoleCreate(
                        organizationId,
                        code,
                        role.Name,
                        role.Description,
                        role.ScopeKind,
                        toVersion.TemplateVersionId,
                        role.ElementKey,
                        actor),
                    cancellationToken)
                .ConfigureAwait(false);
            roleByKey[role.ElementKey] = createdRole.Record;
            rolesNeedingResponsibilityReplace[role.ElementKey] = createdRole.Record.OrgRoleId;
            if (role.Authorities.Count > 0)
            {
                await _governance
                    .ReplaceRoleAuthoritiesAsync(
                        new OrganizationalRoleAuthoritiesReplace(
                            organizationId,
                            createdRole.Record.OrgRoleId,
                            role.Authorities
                                .Select(item => new RoleAuthorityBinding(
                                    authorityByCode[item.AuthorityCode],
                                    item.ConstraintJson))
                                .ToArray(),
                            actor),
                        cancellationToken)
                    .ConfigureAwait(false);
            }

            created.Add(new TemplateCreatedRecord(
                changed ? "role_updated" : "role",
                role.ElementKey,
                createdRole.Record.OrgRoleId));
        }

        foreach (var role in toContent.Roles)
        {
            if (rolesNeedingResponsibilityReplace.ContainsKey(role.ElementKey)
                || !roleByKey.TryGetValue(role.ElementKey, out var currentRole)
                || currentRole.Status != GovernanceStatuses.Active)
            {
                continue;
            }

            var fromKeys = fromContent.RoleResponsibilities
                .Where(item => item.RoleElementKey == role.ElementKey)
                .Select(item => item.ResponsibilityElementKey)
                .OrderBy(item => item, StringComparer.Ordinal)
                .ToArray();
            var toKeys = toContent.RoleResponsibilities
                .Where(item => item.RoleElementKey == role.ElementKey)
                .Select(item => item.ResponsibilityElementKey)
                .OrderBy(item => item, StringComparer.Ordinal)
                .ToArray();
            if (fromKeys.SequenceEqual(toKeys, StringComparer.Ordinal)
                && !toKeys.Any(changedResponsibilities.Contains))
            {
                continue;
            }

            rolesNeedingResponsibilityReplace[role.ElementKey] = currentRole.OrgRoleId;
        }

        foreach (var pair in rolesNeedingResponsibilityReplace)
        {
            var ids = toContent.RoleResponsibilities
                .Where(item => item.RoleElementKey == pair.Key)
                .Select(item => responsibilityIds[item.ResponsibilityElementKey])
                .Distinct(StringComparer.Ordinal)
                .ToArray();
            await _governance
                .ReplaceRoleResponsibilitiesAsync(
                    new OrganizationalRoleResponsibilitiesReplace(
                        organizationId,
                        pair.Value,
                        ids,
                        actor),
                    cancellationToken)
                .ConfigureAwait(false);
        }
    }
}
